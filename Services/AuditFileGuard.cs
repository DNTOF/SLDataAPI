// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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
        string? normalized = TryNormalizePath(path);
        if (string.IsNullOrEmpty(normalized))
            return;

        StringComparison cmp = DefaultComparison;
        lock (RegistryLock)
        {
            for (int i = 0; i < RegisteredPaths.Count; i++)
            {
                if (string.Equals(RegisteredPaths[i], normalized, cmp))
                    return;
            }
            RegisteredPaths.Add(normalized!);
        }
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
        string? normalized = TryNormalizePath(directoryPath);
        if (string.IsNullOrEmpty(normalized))
            return;

        StringComparison cmp = DefaultComparison;
        lock (RegistryLock)
        {
            for (int i = 0; i < RegisteredDirectories.Count; i++)
            {
                if (string.Equals(RegisteredDirectories[i], normalized, cmp))
                    return;
            }
            RegisteredDirectories.Add(normalized!);
        }
    }

    /// <summary>清空已注册的受保护文件路径与受保护目录（插件重载或单元测试隔离时调用）。</summary>
    public static void ClearRegisteredPaths()
    {
        lock (RegistryLock)
        {
            RegisteredPaths.Clear();
            RegisteredDirectories.Clear();
        }
    }

    /// <summary>
    /// 在单次加锁内原子替换全部已注册受保护文件路径与受保护目录，
    /// 避免热重载先清空再逐条注册期间出现并发未受保护窗口。
    /// </summary>
    public static void ReplaceRegistrations(IEnumerable<string?>? paths, IEnumerable<string?>? directories)
    {
        StringComparison cmp = DefaultComparison;
        var nextPaths = new List<string>();
        if (paths != null)
        {
            foreach (string? raw in paths)
            {
                string? norm = TryNormalizePath(raw);
                if (string.IsNullOrEmpty(norm))
                    continue;
                bool exists = false;
                for (int i = 0; i < nextPaths.Count; i++)
                {
                    if (string.Equals(nextPaths[i], norm, cmp)) { exists = true; break; }
                }
                if (!exists)
                    nextPaths.Add(norm!);
            }
        }

        var nextDirs = new List<string>();
        if (directories != null)
        {
            foreach (string? rawDir in directories)
            {
                string? norm = TryNormalizePath(rawDir);
                if (string.IsNullOrEmpty(norm))
                    continue;
                bool exists = false;
                for (int i = 0; i < nextDirs.Count; i++)
                {
                    if (string.Equals(nextDirs[i], norm, cmp)) { exists = true; break; }
                }
                if (!exists)
                    nextDirs.Add(norm!);
            }
        }

        lock (RegistryLock)
        {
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
            // 同时保护已注册自定义路径的临时/备份/轮转变体（如 custom-term.jsonl.tmp / .bak / .1）
            if (normalized.Length > reg.Length + 1 &&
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
