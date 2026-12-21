// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;

namespace SLDataAPI.Services;

/// <summary>
/// FileRoot 路径沙箱（纯 IO 逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
/// HTTP POST /control/files/* 与 WS call 共用同一实现，保证两条传输的越界判定完全一致：
///   1. 拒绝含 ':' 的相对路径（NTFS 备用数据流 / 盘符注入）；
///   2. 规范化后必须仍在 FileRoot 内（防 ".." 穿越、绝对路径拼接出界；Windows 忽略大小写，Linux/Unix 严格区分大小写）；
///   3. FileRoot 之下：按完整路径 <c>full</c> 逐级前缀校验每一级路径分量，不得是重解析点（符号链接 / 目录联接 junction），
///      防止在根内放一个指向根外的链接绕过前缀判定。FileRoot 本身允许是链接（由服主配置）。
/// </summary>
public static class FileSandbox
{
    private static readonly HashSet<string> WindowsReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>按当前运行时平台选择默认路径比较语义：Windows 忽略大小写，Linux/Unix 严格区分大小写。</summary>
    public static StringComparison DefaultPathComparison =>
        PathPermissionHardener.IsWindowsPlatform()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>
    /// 把相对路径解析为根目录内的绝对路径；越界 / 非法路径 / 根目录不存在 / 经过链接时抛异常。
    /// 错误信息不回显完整绝对路径（会直达客户端）。
    /// </summary>
    public static string Resolve(string root, string? relPath, bool rejectReparsePoints = true)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException(Localization.FileRootNotConfigured);

        if (root.IndexOf('\0') >= 0)
            throw new InvalidOperationException(Localization.T("FileRoot 含非法空字节", "FileRoot contains an invalid null byte"));

        string fullRoot;
        try { fullRoot = Path.GetFullPath(root.Trim()); }
        catch (Exception ex) { throw new InvalidOperationException(Localization.F("FileRoot 非法: {0}", "Invalid FileRoot: {0}", ErrorMessageSanitizer.SanitizeException(ex))); }

        if (!Directory.Exists(fullRoot))
            throw new InvalidOperationException(Localization.F("FileRoot 目录不存在（{0}）",
                "FileRoot directory does not exist ({0})",
                Path.GetFileName(fullRoot.TrimEnd(Path.DirectorySeparatorChar))));

        string rawRel = relPath ?? "";
        if (rawRel.IndexOf('\0') >= 0)
            throw new ArgumentException(Localization.T("路径含非法空字节", "Path contains an invalid null byte"));

        // 拒绝 UNC / Windows 设备路径前缀（\\server\share、//server/share、\\?\...、\\.\...）
        if (rawRel.Length >= 2 &&
            (rawRel[0] == '\\' || rawRel[0] == '/') &&
            (rawRel[1] == '\\' || rawRel[1] == '/'))
            throw new ArgumentException(Localization.T("不允许使用 UNC 或网络路径", "UNC or network paths are not allowed"));

        // X-09：拒绝含冒号的相对路径（Windows 盘符外的 ":" 即 NTFS 备用数据流）
        if (rawRel.IndexOf(':') >= 0)
            throw new ArgumentException(Localization.T("路径含非法字符 ':'", "Path contains an invalid character ':'"));

        // 统一分隔符后去掉首尾斜杠，避免 ".." 或绝对路径被 Combine 拼接出界
        string rel = rawRel.Replace('\\', '/').Trim('/');
        ValidateRelativeSegments(rel);
        string full;
        try { full = Path.GetFullPath(Path.Combine(fullRoot, rel)); }
        catch (Exception ex) { throw new ArgumentException(Localization.F("路径非法: {0}", "Invalid path: {0}", ErrorMessageSanitizer.SanitizeException(ex))); }

        StringComparison cmp = DefaultPathComparison;
        string rootTrim = TrimTrailingSeparatorPreservingRoot(fullRoot, Path.DirectorySeparatorChar);
        if (!IsInside(rootTrim, full, cmp, Path.DirectorySeparatorChar))
            throw new ArgumentException(Localization.T("路径越界：不允许访问 FileRoot 之外的目录",
                "Path escapes the sandbox: access outside FileRoot is not allowed"));

        if (rejectReparsePoints)
            EnsureNoReparsePoints(rootTrim, full, cmp);

        // Windows 8.3 短目录名防护（如 SLDATA~1/config.yml）：仅检查相对路径各段，不误伤宿主 FileRoot 本身
        if (AuditFileGuard.HasWindowsShortNameSegment(rel))
            throw new ProtectedAuditFileException(Localization.ProtectedAuditFileForbidden);

        // 审计与插件自身文件守卫：受保护文件/目录对所有非 root 文件操作一律 403 forbidden
        AuditFileGuard.EnsureAllowedForNonRoot(full);

        return full;
    }

    /// <summary>full 是否等于 root 或位于 root 之下（按当前平台选择大小写比较语义）。</summary>
    public static bool IsInside(string rootNoTrailingSep, string full) =>
        IsInside(rootNoTrailingSep, full, DefaultPathComparison, Path.DirectorySeparatorChar);

    /// <summary>
    /// 纯逻辑：判断 <paramref name="full"/> 是否等于 <paramref name="rootNoTrailingSep"/> 或位于其子树内。
    /// 可显式传入 <paramref name="comparison"/> 与 <paramref name="directorySeparator"/>，供跨平台单元测试覆盖 Linux 大小写敏感与 Windows 大小写不敏感场景。
    /// </summary>
    public static bool IsInside(
        string rootNoTrailingSep,
        string full,
        StringComparison comparison,
        char? directorySeparator = null)
    {
        if (string.IsNullOrEmpty(rootNoTrailingSep) || string.IsNullOrEmpty(full))
            return false;

        char sep = directorySeparator ?? Path.DirectorySeparatorChar;
        string normRoot = TrimTrailingSeparatorPreservingRoot(rootNoTrailingSep, sep);
        string normFull = TrimTrailingSeparatorPreservingRoot(full, sep);

        if (string.Equals(normFull, normRoot, comparison))
            return true;

        string prefix = normRoot[normRoot.Length - 1] == sep
            ? normRoot
            : normRoot + sep;

        return normFull.StartsWith(prefix, comparison);
    }

    /// <summary>
    /// 纯逻辑：按完整路径 <paramref name="full"/> 计算从沙箱根 <paramref name="rootNoTrailingSep"/> 下一级
    /// 到目标自身的所有逐级前缀路径（越界时抛出 <see cref="ArgumentException"/>）。
    /// </summary>
    public static IReadOnlyList<string> BuildReparseCheckPrefixes(
        string rootNoTrailingSep,
        string full,
        StringComparison comparison,
        char? directorySeparator = null)
    {
        char sep = directorySeparator ?? Path.DirectorySeparatorChar;
        if (!IsInside(rootNoTrailingSep, full, comparison, sep))
            throw new ArgumentException(Localization.T("路径越界：不允许访问 FileRoot 之外的目录",
                "Path escapes the sandbox: access outside FileRoot is not allowed"));

        string normRoot = TrimTrailingSeparatorPreservingRoot(rootNoTrailingSep, sep);
        string normFull = TrimTrailingSeparatorPreservingRoot(full, sep);

        if (string.Equals(normFull, normRoot, comparison))
            return Array.Empty<string>();

        int startIndex = normRoot[normRoot.Length - 1] == sep
            ? normRoot.Length
            : normRoot.Length + 1;

        var prefixes = new List<string>();
        int idx = startIndex;
        while (idx < normFull.Length)
        {
            while (idx < normFull.Length && normFull[idx] == sep)
                idx++;
            if (idx >= normFull.Length)
                break;

            int nextSep = normFull.IndexOf(sep, idx);
            if (nextSep < 0)
            {
                prefixes.Add(normFull);
                break;
            }

            prefixes.Add(normFull.Substring(0, nextSep));
            idx = nextSep + 1;
        }

        return prefixes;
    }

    /// <summary>
    /// 校验相对路径各段不包含 Windows 保留设备名（CON/PRN/AUX/NUL/COM1-9/LPT1-9，含扩展名变体）
    /// 或段尾点号/空格（防 Windows 路径规范化静默裁剪造成后缀或受保护文件名绕过）。
    /// </summary>
    public static void ValidateRelativeSegments(string? normalizedRelativePath)
    {
        if (string.IsNullOrEmpty(normalizedRelativePath))
            return;

        string[] segs = normalizedRelativePath!.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segs.Length; i++)
        {
            string seg = segs[i];
            if (seg == "." || seg == "..")
                continue;

            char last = seg[seg.Length - 1];
            if (last == '.' || last == ' ')
                throw new ArgumentException(Localization.T(
                    "路径段不得以点号或空格结尾",
                    "Path segments must not end with a dot or space"));

            int firstDot = seg.IndexOf('.');
            string stem = firstDot >= 0 ? seg.Substring(0, firstDot) : seg;
            if (WindowsReservedDeviceNames.Contains(stem))
                throw new ArgumentException(Localization.T(
                    "路径不得使用系统保留设备名",
                    "Path must not use a reserved device name"));
        }
    }

    /// <summary>
    /// 自 root 的下一级起按完整路径 <paramref name="full"/> 逐级前缀检查：任何一级是重解析点（symlink / junction）即拒绝。
    /// 不存在的分量（新建文件 / 目录）跳过——其父级已逐级校验过。
    /// </summary>
    public static void EnsureNoReparsePoints(string rootNoTrailingSep, string full) =>
        EnsureNoReparsePoints(rootNoTrailingSep, full, DefaultPathComparison);

    /// <summary>使用显式路径比较语义逐级前缀检查重解析点/符号链接。</summary>
    public static void EnsureNoReparsePoints(string rootNoTrailingSep, string full, StringComparison comparison)
    {
        IReadOnlyList<string> prefixes = BuildReparseCheckPrefixes(
            rootNoTrailingSep, full, comparison, Path.DirectorySeparatorChar);

        bool isUnix = !PathPermissionHardener.IsWindowsPlatform();
        for (int i = 0; i < prefixes.Count; i++)
        {
            string current = prefixes[i];

            // Unix 下优先以 readlink 无跟随探测（可同时捕获悬空符号链接与目录符号链接）
            if (isUnix && PathPermissionHardener.IsSymbolicLinkOrReparsePoint(current))
                throw new InvalidOperationException(Localization.SymlinkForbidden);

            FileAttributes attrs;
            try
            {
                if (!File.Exists(current) && !Directory.Exists(current))
                {
                    // 悬空链接：File/Directory.Exists 均为 false，但 GetAttributes 仍能读到链接本身；
                    // 仅 FileNotFoundException / DirectoryNotFoundException 视为路径不存在，其余异常 fail-closed 拒绝
                    try { attrs = File.GetAttributes(current); }
                    catch (FileNotFoundException) { return; }
                    catch (DirectoryNotFoundException) { return; }
                }
                else
                {
                    attrs = File.GetAttributes(current);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(Localization.F("路径不可访问: {0}", "Path is not accessible: {0}",
                    ErrorMessageSanitizer.SanitizeException(ex)));
            }

            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(Localization.SymlinkForbidden);
        }
    }

    private static string TrimTrailingSeparatorPreservingRoot(string path, char sep)
    {
        if (string.IsNullOrEmpty(path))
            return "";

        // 保留 POSIX 根目录 "/" 或 Windows 盘符根目录 "C:\"
        string trimmed = path.TrimEnd(sep);
        if (trimmed.Length == 0)
            return sep.ToString();
        if (trimmed.Length == 2 && trimmed[1] == ':')
            return trimmed + sep;
        return trimmed;
    }
}
