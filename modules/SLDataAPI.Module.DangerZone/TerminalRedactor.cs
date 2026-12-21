// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SLDataAPI.Services;

/// <summary>
/// 远程终端审计日志的敏感参数脱敏与输入分行缓冲（纯逻辑，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 覆盖形态：
///   - SLDataAPI API Key 明文（<c>sld_live_*</c>、<c>sld_duty_*</c>、<c>sld_root_*</c>）
///   - URL 用户信息口令（<c>scheme://user:password</c> 形式的 URL userinfo，遮盖冒号后的口令段）
///   - <c>Authorization</c> 头与 <c>Bearer</c> 令牌
///   - JSON 字符串字段（password / passwd / pwd / token / secret / apikey / api_key / key / authorization 等）
///   - curl 风格 <c>-u user:pass</c>、<c>--user user:pass</c>、<c>--user=user:pass</c>（遮盖首个冒号后的部分）
///   - 长参数 <c>--password x</c>、<c>--password=x</c>、<c>--token x</c>、<c>--secret x</c>、<c>--api-key x</c>、<c>--key x</c> 等
///   - PowerShell 风格单横线命名参数（大小写不敏感，含空格与冒号写法）：<c>-Password</c>、<c>-Token</c>、<c>-ApiKey</c>、<c>-Secret</c>、<c>-AccessToken</c>、<c>-Credential</c> 等（不遮盖开关参数或以 <c>-</c> 开头的值）
///   - Windows 工具风格 <c>/p:xxx</c> 与 <c>/password:xxx</c>（大小写不敏感）
///   - 键值赋值 <c>password=</c>、<c>passwd=</c>、<c>pwd=</c>、<c>token=</c>、<c>secret=</c>、<c>apikey=</c>、<c>api_key=</c>、<c>key=</c>（含环境变量与 URL 查询串前缀）
///   - MySQL / CLI 短参数 <c>-p x</c> 与紧凑写法 <c>-pxxx</c>（仅小写独立选项，不破坏普通命令文本如 <c>pwd</c>、<c>mkdir -p</c>、<c>-P 3306</c>、<c>Get-ChildItem -Path C:\x</c>）
/// </summary>
public static class TerminalRedactor
{
    public const string Mask = "***";
    public const string ApiKeyMask = "sld_***";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex ApiKeyRegex = new Regex(
        "sld_(?:live|duty|root)_[A-Za-z0-9_-]+",
        RegexOptions.Compiled,
        RegexTimeout);

    // URL userinfo：scheme://user:password\x40host -> scheme://user:***\x40host（严格限制在 authority 段内，不跨越 / ? # 空白或引号）
    private static readonly Regex UrlUserInfoRegex = new Regex(
        "([A-Za-z][A-Za-z0-9+.-]*://[^\\s/?#\\x40:\"'<>]*:)([^\\s/?#\"';,&|})<>]+)(\\x40(?=[A-Za-z0-9\\[.-]))",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex JsonSecretFieldRegex = new Regex(
        "(?i)(\"(?:password|passwd|pwd|token|secret|apikey|api_key|key|authorization|verify_token|control_token|webdav_password)\"\\s*:\\s*)\"(?:\\\\.|[^\"\\\\])*\"",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex AuthQuotedWholeRegex = new Regex(
        "(?i)\\b(Authorization\\s*[:=]\\s*)(?:\"[^\"]*\"|'[^']*')",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex AuthHeaderValueRegex = new Regex(
        "(?i)\\b(Authorization\\s*[:=]\\s*(?:(?:Bearer|Basic|Token|Digest)\\s+)?)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|})]+)",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex BearerTokenRegex = new Regex(
        "(?i)\\b(Bearer[ \\t]+)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|})]+)",
        RegexOptions.Compiled,
        RegexTimeout);

    // curl 风格 -u user:pass / --user user:pass / --user=user:pass：仅遮盖首个冒号之后的部分（排除 URL 参数如 -u https://...）
    private static readonly Regex CurlUserDoubleQuotedRegex = new Regex(
        "(?:^|(?<=[\\s;|&({]))((?:-u[ \\t]+|(?i:--user)(?:[ \\t]+|=))\"(?![A-Za-z][A-Za-z0-9+.-]*://)[^\":\\r\\n]*:)(?:\\\\.|[^\"\\\\])+([\"])",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex CurlUserSingleQuotedRegex = new Regex(
        "(?:^|(?<=[\\s;|&({]))((?:-u[ \\t]+|(?i:--user)(?:[ \\t]+|=))'(?![A-Za-z][A-Za-z0-9+.-]*://)[^':\\r\\n]*:)[^']+(['])",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex CurlUserUnquotedRegex = new Regex(
        "(?:^|(?<=[\\s;|&({]))((?:-u[ \\t]+|(?i:--user)(?:[ \\t]+|=))(?![A-Za-z][A-Za-z0-9+.-]*://)(?:[^\\s\"';,&|}:-][^\\s\"';,&|}:]*)?:)[^\\s\"';,&|})]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex LongFlagEqualsRegex = new Regex(
        "(?i)(?<![A-Za-z0-9_-])(--(?:password|passwd|pwd|token|access[-_]token|auth[-_]token|refresh[-_]token|secret|client[-_]secret|apikey|api[-_]key|secret[-_]key|private[-_]key|credential|key)=)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|]+)",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex LongFlagSpaceRegex = new Regex(
        "(?i)(?<![A-Za-z0-9_-])(--(?:password|passwd|pwd|token|access[-_]token|auth[-_]token|refresh[-_]token|secret|client[-_]secret|apikey|api[-_]key|secret[-_]key|private[-_]key|credential|key)[ \\t]+)(?:\"[^\"]*\"|'[^']*'|[^\\s\"'-][^\\s\"';,&|]*)",
        RegexOptions.Compiled,
        RegexTimeout);

    // PowerShell 单横线命名参数（大小写不敏感）：-Password:x 与 -Password x（不遮盖无值开关或以 '-' 开头的后续选项）
    private static readonly Regex PowerShellParamColonRegex = new Regex(
        "(?i)(?:^|(?<=[\\s;|&({\"']))(-(?:password|passwd|token|apikey|api_key|accesstoken|access_token|authtoken|auth_token|refreshtoken|refresh_token|secret|clientsecret|client_secret|secretkey|secret_key|privatekey|private_key|credential):)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|})-][^\\s\"';,&|})]*)",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex PowerShellParamSpaceRegex = new Regex(
        "(?i)(?:^|(?<=[\\s;|&({\"']))(-(?:password|passwd|token|apikey|api_key|accesstoken|access_token|authtoken|auth_token|refreshtoken|refresh_token|secret|clientsecret|client_secret|secretkey|secret_key|privatekey|private_key|credential)[ \\t]+)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|})-][^\\s\"';,&|})]*)",
        RegexOptions.Compiled,
        RegexTimeout);

    // Windows 工具风格：/p:xxx 与 /password:xxx（大小写不敏感）
    private static readonly Regex WindowsSlashPasswordRegex = new Regex(
        "(?i)(?:^|(?<=[\\s;|&({\"']))(/(?:password|p):)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|})]+)",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex KeyValueEqualsRegex = new Regex(
        "(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9_]*_)?(?:password|pgpassword|passwd|pwd|token|secret|apikey|api_key|key)=)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|]+)",
        RegexOptions.Compiled,
        RegexTimeout);

    // MySQL 紧凑风格 -pxxx（仅小写 -p，排除 -password / -passwd / -path 等完整命名参数，紧跟非空白且非 '-' 的值）
    private static readonly Regex ShortDashPAttachedRegex = new Regex(
        "(?:^|(?<=[\\s;|&(]))(-p)(?!(?i:assword|asswd|ath)(?:[\\s:=]|$))(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|-][^\\s\"';,&|]*)",
        RegexOptions.Compiled,
        RegexTimeout);

    // 短参数 -p x（排除 mkdir -p / rmdir -p 这类目录创建标志，避免误伤普通目录路径）
    private static readonly Regex ShortDashPSpacedRegex = new Regex(
        "(?:^|(?<=[\\s;|&(]))(-p[ \\t]+)(?:\"[^\"]*\"|'[^']*'|[^\\s\"'-][^\\s\"';,&|]*)",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly HashSet<string> NonPasswordDashPCommands =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mkdir",
            "rmdir",
        };

    /// <summary>对命令或输入行执行敏感信息脱敏；异常时保守截断或返回掩码，绝不抛异常。</summary>
    public static string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return input ?? "";

        try
        {
            string s = ApiKeyRegex.Replace(input!, ApiKeyMask);
            s = UrlUserInfoRegex.Replace(s, "$1***$3");
            s = JsonSecretFieldRegex.Replace(s, "$1\"***\"");
            s = AuthQuotedWholeRegex.Replace(s, "$1\"***\"");
            s = AuthHeaderValueRegex.Replace(s, "$1***");
            s = BearerTokenRegex.Replace(s, "$1***");
            s = CurlUserDoubleQuotedRegex.Replace(s, "$1***$2");
            s = CurlUserSingleQuotedRegex.Replace(s, "$1***$2");
            s = CurlUserUnquotedRegex.Replace(s, "$1***");
            s = LongFlagEqualsRegex.Replace(s, "$1***");
            s = LongFlagSpaceRegex.Replace(s, "$1***");
            s = PowerShellParamColonRegex.Replace(s, "$1***");
            s = PowerShellParamSpaceRegex.Replace(s, "$1***");
            s = WindowsSlashPasswordRegex.Replace(s, "$1***");
            s = KeyValueEqualsRegex.Replace(s, "$1***");
            s = ShortDashPAttachedRegex.Replace(s, "$1***");
            s = ShortDashPSpacedRegex.Replace(s, match =>
            {
                if (IsPrecededByNonPasswordCommand(s, match.Index))
                    return match.Value;
                return match.Groups[1].Value + Mask;
            });
            return s;
        }
        catch
        {
            return "[redacted]";
        }
    }

    /// <summary>
    /// 净化审计写入的 key_id：只保留 Key 的名称/ID，绝不允许把 sld_live_/sld_duty_/sld_root_ 密钥明文写进审计文件。
    /// </summary>
    public static string SanitizeKeyId(string? keyId)
    {
        if (string.IsNullOrWhiteSpace(keyId))
            return "";
        string trimmed = keyId!.Trim();
        string scrubbed = ApiKeyRegex.Replace(trimmed, ApiKeyMask);
        if (scrubbed.Length > 128)
            scrubbed = scrubbed.Substring(0, 128);
        return scrubbed;
    }

    /// <summary>
    /// 检查当前简单命令段的首个命令词是否属于 <c>mkdir</c> / <c>rmdir</c>（其 <c>-p</c> 为创建父目录）。
    /// </summary>
    private static bool IsPrecededByNonPasswordCommand(string text, int flagIndex)
    {
        int segStart = flagIndex;
        while (segStart > 0)
        {
            char prev = text[segStart - 1];
            if (prev == ';' || prev == '|' || prev == '&' || prev == '\n' || prev == '\r' || prev == '(')
                break;
            segStart--;
        }

        while (segStart < flagIndex && char.IsWhiteSpace(text[segStart]))
            segStart++;

        int wordEnd = segStart;
        while (wordEnd < flagIndex && !char.IsWhiteSpace(text[wordEnd]))
            wordEnd++;

        if (wordEnd <= segStart)
            return false;

        string cmdToken = text.Substring(segStart, wordEnd - segStart).Trim('"', '\'');
        int slash = Math.Max(cmdToken.LastIndexOf('/'), cmdToken.LastIndexOf('\\'));
        if (slash >= 0 && slash + 1 < cmdToken.Length)
            cmdToken = cmdToken.Substring(slash + 1);

        return NonPasswordDashPCommands.Contains(cmdToken);
    }
}

/// <summary>
/// WebSocket 交互终端输入流的分行缓冲器（纯逻辑）：
/// 客户端可能将一行命令拆成多个帧发送（例如先发 <c>mysql -p</c> 再发密码与换行），
/// 按换行聚合完整行后再脱敏写入审计日志，既匹配“逐行记录输入”的审计语义，也防止分帧绕过脱敏。
/// </summary>
public sealed class TerminalInputLineBuffer
{
    public const int DefaultMaxLineChars = 16384;

    private readonly StringBuilder _buffer = new StringBuilder();
    private readonly int _maxLineChars;
    private bool _pendingCr;

    public TerminalInputLineBuffer(int maxLineChars = DefaultMaxLineChars)
    {
        _maxLineChars = maxLineChars > 0 ? maxLineChars : DefaultMaxLineChars;
    }

    /// <summary>追加一段输入文本，返回本次完成的全部输入行（不含行尾 CR/LF）。</summary>
    public IReadOnlyList<string> Append(string? data)
    {
        if (string.IsNullOrEmpty(data))
            return Array.Empty<string>();

        var lines = new List<string>();
        foreach (char c in data!)
        {
            if (_pendingCr)
            {
                _pendingCr = false;
                if (c == '\n')
                    continue;
            }

            if (c == '\r')
            {
                lines.Add(_buffer.ToString());
                _buffer.Clear();
                _pendingCr = true;
                continue;
            }

            if (c == '\n')
            {
                lines.Add(_buffer.ToString());
                _buffer.Clear();
                continue;
            }

            if (_buffer.Length < _maxLineChars)
            {
                _buffer.Append(c);
            }
            else
            {
                lines.Add(_buffer.ToString());
                _buffer.Clear();
                _buffer.Append(c);
            }
        }

        return lines;
    }

    /// <summary>会话结束或关闭 stdin 时刷出残余未换行输入（为空则返回 null）。</summary>
    public string? FlushRemainder()
    {
        _pendingCr = false;
        if (_buffer.Length == 0)
            return null;
        string rem = _buffer.ToString();
        _buffer.Clear();
        return rem;
    }
}
