// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

namespace SLDataAPI.Installer;

/// <summary>安装路径守卫：只允许写入已确认的 LabAPI 插件/配置目录，拒绝穿越与符号链接。</summary>
public static class PathGuard
{
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool IsSafeScopeName(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope) || scope.Length > 32)
            return false;
        if (string.Equals(scope, "global", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (char c in scope)
        {
            if (c < '0' || c > '9')
                return false;
        }
        return scope[0] != '0' || scope.Length == 1;
    }

    public static string NormalizeScope(string scope)
    {
        if (!IsSafeScopeName(scope))
            throw new InstallerException("作用域只能是 global 或纯数字端口，例如 7777。");
        return string.Equals(scope, "global", StringComparison.OrdinalIgnoreCase) ? "global" : scope;
    }

    public static string GetFullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InstallerException("路径为空。");
        if (path.IndexOf('\0') >= 0)
            throw new InstallerException("路径包含非法字符。");
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex)
        {
            throw new InstallerException("路径无法规范化。", ex);
        }
    }

    public static bool IsUnderRoot(string rootFull, string candidateFull)
    {
        string root = TrimSlash(rootFull);
        string candidate = TrimSlash(candidateFull);
        if (string.Equals(root, candidate, PathComparison))
            return true;
        string prefix = root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, PathComparison);
    }

    public static void EnsureUnderRoot(string rootFull, string candidateFull, string label)
    {
        if (!IsUnderRoot(rootFull, candidateFull))
            throw new InstallerException($"{label} 超出允许的 LabAPI 目录。");
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            var attr = File.GetAttributes(path);
            return (attr & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>从 root 到 target 的每一级都不得是符号链接或重解析点。</summary>
    public static void EnsureNoReparsePoints(string rootFull, string targetFull)
    {
        string root = GetFullPath(rootFull);
        string target = GetFullPath(targetFull);
        EnsureUnderRoot(root, target, "目标路径");

        if (IsReparsePoint(root))
            throw new InstallerException("LabAPI 根目录是符号链接或重解析点，已拒绝写入。");

        string relative = Path.GetRelativePath(root, target);
        if (relative == ".")
            return;
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InstallerException("目标路径逃出 LabAPI 根目录。");

        string current = root;
        foreach (string part in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "." || part == "..")
                throw new InstallerException("目标路径包含非法段。");
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) && IsReparsePoint(current))
                throw new InstallerException("路径上存在符号链接或重解析点，已拒绝写入。");
        }
    }

    public static void EnsureSafeFileName(string fileName)
    {
        if (!ComponentCatalog.IsSafeAssetFileName(fileName))
            throw new InstallerException("目标文件名不合法。");
    }

    public static string CombineUnder(string rootFull, params string[] parts)
    {
        string current = GetFullPath(rootFull);
        foreach (string part in parts)
        {
            if (string.IsNullOrWhiteSpace(part) || part.IndexOf('\0') >= 0)
                throw new InstallerException("路径段为空或非法。");
            if (part.Contains("..") || part.Contains('/') || part.Contains('\\') || Path.IsPathRooted(part))
                throw new InstallerException("路径段包含穿越字符。");
            current = Path.GetFullPath(Path.Combine(current, part));
            EnsureUnderRoot(rootFull, current, "拼接路径");
        }
        return current;
    }

    private static string TrimSlash(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
