// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace SLDataAPI.Services;

/// <summary>
/// 非 root 文件路径尝试访问受保护审计文件时抛出的异常（由控制面统一映射为 HTTP 403 <c>forbidden</c>）。
/// </summary>
public sealed class ProtectedAuditFileException : UnauthorizedAccessException
{
    public ProtectedAuditFileException(string message) : base(message)
    {
    }
}

/// <summary>
/// 受保护审计、凭证、插件自身与录音文件守卫（纯逻辑，仅依赖 BCL + Localization，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 保护范围（在所有非 root 文件/日志路径上强制拦截，仅限 root-only 的 <c>/control/danger/files/*</c> 与 <c>/control/danger/audit/*</c> 可读）：
///   1. 已注册的受保护文件路径（三类审计日志、SLDataAPI.dll 自身、TLS 证书/密钥文件、ip-bans.json 等）及其 <c>.tmp</c>/<c>.bak</c>/轮转后缀变体；
///   2. 已注册的受保护目录（SLDataAPI 配置与数据目录、语音录音目录 <c>VoiceRecords</c>、回放目录 <c>Replays</c>、插件暂存目录等）本身及其下的任意子路径；
///   3. 文件名前缀模式：<c>control_log*</c>、<c>terminal-audit*</c>、<c>danger-audit*</c>、<c>danger-upload-index*</c>、
///      <c>voice_round_*</c>、<c>replay_round_*</c>、<c>apikey.config*</c>、<c>apikey_once_*</c>、<c>ip-bans.json*</c>、<c>sld_tls.*</c>
///      （含轮转 / <c>.tmp</c> / <c>.bak</c> 变体；Windows 大小写不敏感，并拦截 Windows 8.3 短文件名）。
/// </summary>
public static class AuditFileGuard
{
    private static readonly object RegistryLock = new object();
    private static readonly List<string> RegisteredPaths = new List<string>();
    private static readonly List<string> RegisteredDirectories = new List<string>();
    private static readonly List<string> StickyAuditPaths = new List<string>();

    private static readonly System.Text.RegularExpressions.Regex ShortNamePattern =
        new System.Text.RegularExpressions.Regex("~[0-9]", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly string[] ProtectedNamePrefixes =
    {
        "control_log",
        "terminal-audit",
        "danger-audit",
        "danger-upload-index",
        "voice_round_",
        "replay_round_",
        "apikey.config",
        "apikey_once_",
        "ip-bans.json",
        "sld_tls.",
    };

    /// <summary>注册一个受保护的审计文件路径（插件启用时调用，支持自定义路径）。</summary>
    public static void RegisterProtectedPath(string? path)
    {
        AddNormalizedAndRealPath(RegisteredPaths, path);
    }

    /// <summary>注册历史自定义审计文件路径：在热重载 ReplaceRegistrations 时继续保持保护，直至进程停用 ClearRegisteredPaths。</summary>
    public static void RegisterStickyAuditPath(string? path)
    {
        AddNormalizedAndRealPath(StickyAuditPaths, path);
        AddNormalizedAndRealPath(RegisteredPaths, path);
    }

    /// <summary>批量注册受保护审计文件路径。</summary>
    public static void RegisterProtectedPaths(IEnumerable<string?>? paths)
    {
        if (paths == null)
            return;
        foreach (string? p in paths)
            RegisterProtectedPath(p);
    }

    /// <summary>注册一个受保护目录（如语音录音目录或回放目录）：该目录本身及其下任意路径均对非 root 路径受保护。</summary>
    public static void RegisterProtectedDirectory(string? directoryPath)
    {
        AddNormalizedAndRealPath(RegisteredDirectories, directoryPath);
    }

    /// <summary>清空已注册的受保护文件路径与受保护目录（插件重载或单元测试隔离时调用）。</summary>
    public static void ClearRegisteredPaths()
    {
        lock (RegistryLock)
        {
            RegisteredPaths.Clear();
            RegisteredDirectories.Clear();
            StickyAuditPaths.Clear();
        }
    }

    /// <summary>
    /// 在单次加锁内原子替换全部已注册受保护文件路径与受保护目录，
    /// 避免热重载先清空再逐条注册期间出现并发未受保护窗口。
    /// 历史通过 <see cref="RegisterStickyAuditPath"/> 登记的自定义审计文件路径会被保留。
    /// </summary>
    public static void ReplaceRegistrations(IEnumerable<string?>? paths, IEnumerable<string?>? directories)
    {
        StringComparison cmp = DefaultComparison;
        var nextPaths = new List<string>();
        if (paths != null)
        {
            foreach (string? raw in paths)
                AppendNormalizedAndReal(nextPaths, raw, cmp);
        }

        var nextDirs = new List<string>();
        if (directories != null)
        {
            foreach (string? rawDir in directories)
                AppendNormalizedAndReal(nextDirs, rawDir, cmp);
        }

        lock (RegistryLock)
        {
            for (int i = 0; i < StickyAuditPaths.Count; i++)
                AppendUnique(nextPaths, StickyAuditPaths[i], cmp);

            RegisteredPaths.Clear();
            RegisteredPaths.AddRange(nextPaths);
            RegisteredDirectories.Clear();
            RegisteredDirectories.AddRange(nextDirs);
        }
    }

    /// <summary>
    /// Windows 语义下检查相对路径的任一段是否包含 8.3 短文件名特征（<c>~数字</c>），
    /// 防止通过受保护目录的 8.3 短名（如 <c>SLDATA~1/config.yml</c>）绕过目录守卫。
    /// </summary>
    public static bool HasWindowsShortNameSegment(string? relativePath, bool? caseInsensitive = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;
        if (GetComparison(caseInsensitive) != StringComparison.OrdinalIgnoreCase)
            return false;

        string[] parts = relativePath!.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (ShortNamePattern.IsMatch(parts[i]))
                return true;
        }
        return false;
    }

    /// <summary>返回当前已注册的受保护审计文件路径快照。</summary>
    public static IReadOnlyList<string> GetRegisteredPaths()
    {
        lock (RegistryLock)
            return RegisteredPaths.ToArray();
    }

    /// <summary>返回当前已注册的受保护目录快照。</summary>
    public static IReadOnlyList<string> GetRegisteredDirectories()
    {
        lock (RegistryLock)
            return RegisteredDirectories.ToArray();
    }

    /// <summary>判断文件名是否命中受保护审计/危险区索引/录音/回放文件模式。</summary>
    public static bool MatchesAuditFileName(string? fileName, bool? caseInsensitive = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        string name = fileName!.Trim();
        StringComparison cmp = GetComparison(caseInsensitive);
        foreach (string prefix in ProtectedNamePrefixes)
        {
            if (name.StartsWith(prefix, cmp))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 判断目标路径是否为受保护文件或目录（命中已注册文件路径或其后缀变体、位于已注册受保护目录内，或文件名命中受保护模式）。
    /// </summary>
    public static bool IsProtected(string? fullPath, bool? caseInsensitive = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        string trimmed = fullPath!.Trim();
        string normalized = TryNormalizePath(trimmed) ?? trimmed;
        string? resolvedReal = TryResolveRealPath(normalized);

        if (IsCandidateProtected(normalized, caseInsensitive))
            return true;

        if (!string.IsNullOrEmpty(resolvedReal) &&
            !string.Equals(resolvedReal, normalized, GetComparison(caseInsensitive)) &&
            IsCandidateProtected(resolvedReal!, caseInsensitive))
            return true;

        return false;
    }

    private static bool IsCandidateProtected(string normalized, bool? caseInsensitive)
    {
        string name = ExtractFileName(normalized);
        if (MatchesAuditFileName(name, caseInsensitive))
            return true;

        // Windows 8.3 短文件名（如 CONTRO~1.JSO）可绕过前缀判断：Windows 语义下，非 root 路径上一律把含 "~数字" 的文件名按受保护处理
        // （代价：受限文件根下文件名含 "~数字" 的合法文件在 Windows 上不可访问）。
        if (GetComparison(caseInsensitive) == StringComparison.OrdinalIgnoreCase && ShortNamePattern.IsMatch(name))
            return true;

        StringComparison cmp = GetComparison(caseInsensitive);
        string[] pathSnapshot;
        string[] dirSnapshot;
        lock (RegistryLock)
        {
            pathSnapshot = RegisteredPaths.ToArray();
            dirSnapshot = RegisteredDirectories.ToArray();
        }

        foreach (string reg in pathSnapshot)
        {
            if (string.Equals(normalized, reg, cmp))
                return true;
            // 同时保护已注册自定义路径的临时/备份/轮转变体（含单末尾点号如 custom-term.jsonl. 及 .tmp / .bak / .1）
            if (normalized.Length >= reg.Length + 1 &&
                normalized[reg.Length] == '.' &&
                normalized.StartsWith(reg, cmp))
                return true;
        }

        foreach (string regDir in dirSnapshot)
        {
            if (IsInsideDirectory(normalized, regDir, cmp))
                return true;
        }

        return false;
    }

    /// <summary>若目标路径属于受保护审计文件，立即抛出 <see cref="ProtectedAuditFileException"/>（不泄露路径或内容）。</summary>
    public static void EnsureAllowedForNonRoot(string? fullPath, bool? caseInsensitive = null)
    {
        if (IsProtected(fullPath, caseInsensitive))
            throw new ProtectedAuditFileException(Localization.ProtectedAuditFileForbidden);
    }

    /// <summary>过滤掉列表中所有受保护审计文件（供非 root 文件/日志列表复用与单测）。</summary>
    public static IEnumerable<string> FilterAllowedPaths(IEnumerable<string>? paths, bool? caseInsensitive = null)
    {
        if (paths == null)
            yield break;

        foreach (string p in paths)
        {
            if (!IsProtected(p, caseInsensitive))
                yield return p;
        }
    }

    private static StringComparison DefaultComparison =>
        Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparison GetComparison(bool? caseInsensitive) =>
        (caseInsensitive ?? (Path.DirectorySeparatorChar == '\\'))
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static bool IsInsideDirectory(string normalizedPath, string normalizedDir, StringComparison cmp)
    {
        if (string.IsNullOrEmpty(normalizedDir))
            return false;
        if (string.Equals(normalizedPath, normalizedDir, cmp))
            return true;

        char last = normalizedDir[normalizedDir.Length - 1];
        if (last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar)
            return normalizedPath.StartsWith(normalizedDir, cmp);

        return normalizedPath.Length > normalizedDir.Length &&
               (normalizedPath[normalizedDir.Length] == Path.DirectorySeparatorChar ||
                normalizedPath[normalizedDir.Length] == Path.AltDirectorySeparatorChar) &&
               normalizedPath.StartsWith(normalizedDir, cmp);
    }

    private static string ExtractFileName(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0)
            return "";
        int slash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
    }

    private static void AddNormalizedAndRealPath(List<string> target, string? rawPath)
    {
        StringComparison cmp = DefaultComparison;
        var items = new List<string>(2);
        AppendNormalizedAndReal(items, rawPath, cmp);
        if (items.Count == 0)
            return;

        lock (RegistryLock)
        {
            for (int i = 0; i < items.Count; i++)
                AppendUnique(target, items[i], cmp);
        }
    }

    private static void AppendNormalizedAndReal(List<string> target, string? rawPath, StringComparison cmp)
    {
        string? norm = TryNormalizePath(rawPath);
        if (string.IsNullOrEmpty(norm))
            return;
        AppendUnique(target, norm!, cmp);

        string? real = TryResolveRealPath(norm!);
        if (!string.IsNullOrEmpty(real))
            AppendUnique(target, real!, cmp);
    }

    private static void AppendUnique(List<string> target, string value, StringComparison cmp)
    {
        for (int i = 0; i < target.Count; i++)
        {
            if (string.Equals(target[i], value, cmp))
                return;
        }
        target.Add(value);
    }

    /// <summary>
    /// 尽力将可能经过符号链接祖先的路径解析为规范真实路径（用于防止符号链接 FileRoot 绕过目录守卫）。
    /// 对不存在的目标逐级向上找到最近的已存在祖先解析真实路径后再拼回相对后缀。
    /// </summary>
    public static string? TryResolveRealPath(string? normalizedPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath))
            return null;

        try
        {
            string probe = normalizedPath!;
            var suffixParts = new Stack<string>();
            while (!string.IsNullOrEmpty(probe) && !File.Exists(probe) && !Directory.Exists(probe))
            {
                string? parent = Path.GetDirectoryName(probe);
                string leaf = Path.GetFileName(probe);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.Ordinal))
                    return null;
                suffixParts.Push(leaf);
                probe = parent!;
            }

            string? realBase = TryResolveExistingRealPath(probe);
            if (string.IsNullOrEmpty(realBase))
                return null;

            string combined = realBase!;
            while (suffixParts.Count > 0)
                combined = Path.Combine(combined, suffixParts.Pop());

            return TryNormalizePath(combined);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryResolveExistingRealPath(string existingPath)
    {
        if (Path.DirectorySeparatorChar != '\\')
        {
            try
            {
                IntPtr ptr = NativeRealpath(existingPath, IntPtr.Zero);
                if (ptr != IntPtr.Zero)
                {
                    try
                    {
                        return Marshal.PtrToStringAnsi(ptr);
                    }
                    finally
                    {
                        NativeFree(ptr);
                    }
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch { }
        }
        return null;
    }

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    private static extern IntPtr NativeRealpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolvedPath);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void NativeFree(IntPtr ptr);

    private static string? TryNormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            string full = Path.GetFullPath(path!.Trim());
            string? root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.Ordinal))
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full;
        }
        catch
        {
            return null;
        }
    }
}
