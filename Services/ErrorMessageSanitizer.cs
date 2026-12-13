// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SLDataAPI.Services;

/// <summary>
/// 客户端错误响应路径脱敏（纯逻辑，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
/// 防止异常消息（如 <see cref="System.IO.IOException"/>、<see cref="UnauthorizedAccessException"/>）
/// 向远程客户端泄露宿主绝对路径、用户名或目录结构：
///   - 识别引号内与非引号内的 Windows 盘符路径、设备路径（<c>\\?\</c>）、UNC 路径、<c>file://</c> URI 与 Unix 绝对路径；
///   - 替换为末级文件名（目录或根路径替换为 <c>&lt;path&gt;</c>）；
///   - 保留正常的 HTTP/WS URL、SLDataAPI 接口路由（如 <c>/control/...</c>、<c>/ws/...</c>）及普通文案。
/// </summary>
public static class ErrorMessageSanitizer
{
    public const string GenericPathPlaceholder = "<path>";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    // 匹配引号包裹的候选路径（允许包含空格，覆盖 "SCP Secret Laboratory" 等默认目录）
    private static readonly Regex QuotedTextRegex = new Regex(
        @"(?<q>['""])(?<body>[^'""\r\n]{2,1024})\k<q>",
        RegexOptions.Compiled,
        RegexTimeout);

    // 匹配非引号 file:// URI
    private static readonly Regex FileUriRegex = new Regex(
        @"file://[^\s'""<>)\]},;]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    // 匹配非引号 Windows 盘符/设备路径（允许中间反斜杠目录段含少量空格，如 C:\Program Files\SCP Secret Laboratory\config.yml）
    private static readonly Regex WindowsBackslashPathRegex = new Regex(
        @"(?:\\\\[?.]\\|(?<![A-Za-z0-9_]))[A-Za-z]:\\(?:[^\s\\/:*?""<>|\r\n]+(?: [^\s\\/:*?""<>|\r\n]+){0,4}\\)*[^\s\\/:*?""<>|,\r\n;)\]}]*",
        RegexOptions.Compiled,
        RegexTimeout);

    // 匹配非引号正斜杠 Windows 盘符路径（如 C:/Users/admin/config.yml；排除 https:// 等 URL 协议头）
    private static readonly Regex WindowsForwardSlashPathRegex = new Regex(
        @"(?<![A-Za-z0-9_])[A-Za-z]:/(?!/)[^\s'""<>|,\r\n;)\]}]*",
        RegexOptions.Compiled,
        RegexTimeout);

    // 匹配非引号 UNC 路径（如 \\fileserver\share\dir\file.yml）
    private static readonly Regex UncPathRegex = new Regex(
        @"\\\\[^\s\\/'""<>|,\r\n;)\]}]+\\[^\s\\/'""<>|,\r\n;)\]}]+(?:\\[^\s'""<>|,\r\n;)\]}]*)*",
        RegexOptions.Compiled,
        RegexTimeout);

    // 匹配非引号 Unix 绝对路径（至少两段如 /srv/data/a.yml，或已知系统根段如 /etc/passwd、/home/u）
    // 负向后行断言排除 URL（https://...）及相对路径（a/b/c）
    private static readonly Regex UnixAbsolutePathRegex = new Regex(
        @"(?<![A-Za-z0-9_.:/\-])/(?:(?:[A-Za-z0-9._~@+\-]+/)+[A-Za-z0-9._~@+\-]*|(?:etc|home|root|var|tmp|srv|opt|usr|proc|sys|dev|mnt|run|boot|lib|lib64|bin|sbin|Users|Volumes|private|Applications)(?![A-Za-z0-9._~@+\-/]))",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly HashSet<string> KnownUnixTopDirs = new HashSet<string>(StringComparer.Ordinal)
    {
        "etc", "home", "root", "var", "tmp", "srv", "opt", "usr",
        "proc", "sys", "dev", "mnt", "run", "boot", "lib", "lib64",
        "bin", "sbin", "Users", "Volumes", "private", "Applications",
    };

    private static readonly string[] AllowedApiRoutePrefixes =
    {
        "/control/",
        "/ws/",
        "/plugins/adapted",
    };

    private static readonly HashSet<string> AllowedExactApiRoutes = new HashSet<string>(StringComparer.Ordinal)
    {
        "/control",
        "/get_sl_data",
        "/get_hitbox_stats",
        "/plugins/adapted",
        "/status",
        "/health",
    };

    /// <summary>对将要返回给客户端的错误消息进行绝对路径脱敏。</summary>
    public static string SanitizeForClient(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return "";

        string text = message!;

        // 快速短路：既不含路径分隔符也不含盘符冒号，不可能包含绝对路径
        if (text.IndexOf('/') < 0 && text.IndexOf('\\') < 0)
            return text;

        try
        {
            // 1. 先处理引号内路径（支持带空格的目录名，如 'C:\Users\Admin\SCP Secret Laboratory\config.yml'）
            text = QuotedTextRegex.Replace(text, m =>
            {
                string quote = m.Groups["q"].Value;
                string body = m.Groups["body"].Value;
                if (TrySanitizeAbsolutePathToken(body, allowSingleSegmentKnownUnixDir: true, out string replacement))
                    return quote + replacement + quote;
                return m.Value;
            });

            // 2. 处理非引号 file:// URI
            if (text.IndexOf("file://", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                text = FileUriRegex.Replace(text, m => SanitizeUnquotedMatch(m.Value, allowSingleSegmentKnownUnixDir: true));
            }

            // 3. 处理非引号 Windows 反斜杠路径、UNC 路径与正斜杠盘符路径
            if (text.IndexOf('\\') >= 0)
            {
                text = WindowsBackslashPathRegex.Replace(text, m => SanitizeUnquotedMatch(m.Value, allowSingleSegmentKnownUnixDir: false));
                text = UncPathRegex.Replace(text, m => SanitizeUnquotedMatch(m.Value, allowSingleSegmentKnownUnixDir: false));
            }

            if (text.IndexOf(":/", StringComparison.Ordinal) >= 0)
            {
                text = WindowsForwardSlashPathRegex.Replace(text, m => SanitizeUnquotedMatch(m.Value, allowSingleSegmentKnownUnixDir: false));
            }

            // 4. 处理非引号 Unix 绝对路径
            if (text.IndexOf('/') >= 0)
            {
                text = UnixAbsolutePathRegex.Replace(text, m => SanitizeUnquotedMatch(m.Value, allowSingleSegmentKnownUnixDir: true));
            }

            return text;
        }
        catch (RegexMatchTimeoutException)
        {
            return Localization.InternalError;
        }
    }

    /// <summary>提取并脱敏异常消息，供返回给远程客户端使用。</summary>
    public static string SanitizeException(Exception? ex, string? fallback = null)
    {
        if (ex == null)
            return fallback ?? Localization.InternalError;

        string sanitized = SanitizeForClient(ex.Message);
        return string.IsNullOrWhiteSpace(sanitized)
            ? (fallback ?? Localization.InternalError)
            : sanitized;
    }

    private static string SanitizeUnquotedMatch(string raw, bool allowSingleSegmentKnownUnixDir)
    {
        // 剥离尾随句号/中文标点（如 "Could not find /etc/passwd." 的句末 "."）
        int end = raw.Length;
        while (end > 0 && IsTrailingSentencePunctuation(raw[end - 1]))
            end--;

        string core = raw.Substring(0, end);
        string suffix = raw.Substring(end);

        if (TrySanitizeAbsolutePathToken(core, allowSingleSegmentKnownUnixDir, out string replacement))
            return replacement + suffix;

        return raw;
    }

    private static bool IsTrailingSentencePunctuation(char c) =>
        c == '.' || c == '。' || c == '，' || c == '；' || c == '：' || c == '）' || c == '】' || c == '》';

    internal static bool TrySanitizeAbsolutePathToken(
        string token,
        bool allowSingleSegmentKnownUnixDir,
        out string replacement)
    {
        replacement = "";
        if (string.IsNullOrWhiteSpace(token))
            return false;

        string trimmed = token.Trim();
        if (IsAllowedNonFileToken(trimmed))
            return false;

        // 1) file:// URI
        if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            string rest = trimmed.Substring("file://".Length);
            replacement = ExtractSafeLeaf(rest, isUnixSingleSegmentOpaque: true);
            return true;
        }

        // 2) Windows 设备前缀 \\?\ 或 \\.\ + 盘符路径，或常规 C:\ / C:/
        if (IsWindowsDrivePath(trimmed))
        {
            replacement = ExtractSafeLeaf(trimmed, isUnixSingleSegmentOpaque: false);
            return true;
        }

        // 3) Windows UNC 路径 \\server\share...
        if (IsUncPath(trimmed))
        {
            replacement = ExtractSafeLeaf(trimmed, isUnixSingleSegmentOpaque: true);
            return true;
        }

        // 4) Unix 绝对路径
        if (trimmed.StartsWith("/", StringComparison.Ordinal))
        {
            if (IsAllowedApiRoute(trimmed))
                return false;

            string[] parts = trimmed.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return false;

            if (parts.Length == 1)
            {
                if (!allowSingleSegmentKnownUnixDir || !KnownUnixTopDirs.Contains(parts[0]))
                    return false;
                replacement = GenericPathPlaceholder;
                return true;
            }

            // 两段及以上绝对路径（如 /etc/passwd、/home/user/config.yml）
            replacement = ExtractSafeLeaf(trimmed, isUnixSingleSegmentOpaque: true);
            return true;
        }

        return false;
    }

    private static bool IsAllowedNonFileToken(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("wss://", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedApiRoute(string s)
    {
        if (AllowedExactApiRoutes.Contains(s))
            return true;

        for (int i = 0; i < AllowedApiRoutePrefixes.Length; i++)
        {
            if (s.StartsWith(AllowedApiRoutePrefixes[i], StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool IsWindowsDrivePath(string s)
    {
        int idx = 0;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            s.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            idx = 4;
        }

        return s.Length >= idx + 3 &&
               IsAsciiLetter(s[idx]) &&
               s[idx + 1] == ':' &&
               (s[idx + 2] == '\\' || s[idx + 2] == '/');
    }

    private static bool IsUncPath(string s)
    {
        if (!s.StartsWith(@"\\", StringComparison.Ordinal) || s.Length < 5)
            return false;
        if (s[2] == '?' || s[2] == '.' || s[2] == '\\')
            return false;
        int sep = s.IndexOf('\\', 3);
        return sep > 3 && sep + 1 < s.Length;
    }

    private static string ExtractSafeLeaf(string path, bool isUnixSingleSegmentOpaque)
    {
        if (string.IsNullOrWhiteSpace(path))
            return GenericPathPlaceholder;

        string p = path.Trim();
        // 目录路径（以斜杠结尾）一律返回通用占位，不暴露目录名
        if (p.EndsWith("/", StringComparison.Ordinal) || p.EndsWith("\\", StringComparison.Ordinal))
            return GenericPathPlaceholder;

        // 剥离驱动器前缀，避免 "C:" 误判为文件名
        string body = p;
        if (body.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            body.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            body = body.Substring(4);
        }
        if (body.Length >= 2 && IsAsciiLetter(body[0]) && body[1] == ':')
            body = body.Substring(2);

        string[] parts = body.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return GenericPathPlaceholder;

        if (isUnixSingleSegmentOpaque && parts.Length == 1)
            return GenericPathPlaceholder;

        // UNC 仅有 \\server\share（两段）时不含文件名，返回通用占位
        if (IsUncPath(p) && parts.Length <= 2)
            return GenericPathPlaceholder;

        string leaf = parts[parts.Length - 1];
        if (string.IsNullOrWhiteSpace(leaf) || leaf == "." || leaf == ".." || leaf.IndexOf(':') >= 0 || leaf.Length > 128)
            return GenericPathPlaceholder;

        return leaf;
    }

    private static bool IsAsciiLetter(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
}
