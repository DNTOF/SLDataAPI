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
///   - SLDataAPI API Key 明文（<c>sld_live_*</c>、<c>sld_duty_*</c>）
///   - <c>Authorization</c> 头与 <c>Bearer</c> 令牌
///   - JSON 字符串字段（password / passwd / pwd / token / secret / apikey / api_key / key / authorization 等）
///   - 长参数 <c>--password x</c>、<c>--password=x</c>、<c>--token x</c>、<c>--secret x</c>、<c>--api-key x</c>、<c>--key x</c> 等
///   - 键值赋值 <c>password=</c>、<c>passwd=</c>、<c>pwd=</c>、<c>token=</c>、<c>secret=</c>、<c>apikey=</c>、<c>api_key=</c>、<c>key=</c>（含环境变量与 URL 查询串前缀）
///   - MySQL / CLI 短参数 <c>-p x</c> 与紧凑写法 <c>-pxxx</c>（仅小写独立选项，不破坏普通命令文本如 <c>pwd</c>、<c>mkdir -p</c>、<c>-P 3306</c>、<c>app-prod</c>）
/// </summary>
public static class TerminalRedactor
{
    public const string Mask = "***";
    public const string ApiKeyMask = "sld_***";

    private static readonly Regex ApiKeyRegex = new Regex(
        "sld_(?:live|duty)_[A-Za-z0-9_-]+",
        RegexOptions.Compiled);

    private static readonly Regex JsonSecretFieldRegex = new Regex(
        "(?i)(\"(?:password|passwd|pwd|token|secret|apikey|api_key|key|authorization|verify_token|control_token|webdav_password)\"\\s*:\\s*)\"(?:\\\\.|[^\"\\\\])*\"",
        RegexOptions.Compiled);

    private static readonly Regex AuthQuotedWholeRegex = new Regex(
        "(?i)\\b(Authorization\\s*[:=]\\s*)(?:\"[^\"]*\"|'[^']*')",
        RegexOptions.Compiled);

    private static readonly Regex AuthHeaderValueRegex = new Regex(
        "(?i)\\b(Authorization\\s*[:=]\\s*(?:(?:Bearer|Basic|Token|Digest)\\s+)?)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|})]+)",
        RegexOptions.Compiled);

    private static readonly Regex BearerTokenRegex = new Regex(
        "(?i)\\b(Bearer[ \\t]+)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|})]+)",
        RegexOptions.Compiled);

    private static readonly Regex LongFlagEqualsRegex = new Regex(
        "(?i)(?<![A-Za-z0-9_-])(--(?:password|passwd|pwd|token|access[-_]token|auth[-_]token|refresh[-_]token|secret|client[-_]secret|apikey|api[-_]key|secret[-_]key|private[-_]key|key)=)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|]+)",
        RegexOptions.Compiled);

    private static readonly Regex LongFlagSpaceRegex = new Regex(
        "(?i)(?<![A-Za-z0-9_-])(--(?:password|passwd|pwd|token|access[-_]token|auth[-_]token|refresh[-_]token|secret|client[-_]secret|apikey|api[-_]key|secret[-_]key|private[-_]key|key)[ \\t]+)(?:\"[^\"]*\"|'[^']*'|[^\\s\"'-][^\\s\"';,&|]*)",
        RegexOptions.Compiled);

    private static readonly Regex KeyValueEqualsRegex = new Regex(
        "(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9_]*_)?(?:password|pgpassword|passwd|pwd|token|secret|apikey|api_key|key)=)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|]+)",
        RegexOptions.Compiled);

    // MySQL 紧凑风格 -pxxx（仅小写 -p，前面必须是行首或空白/分隔符，且紧跟非空白且非 '-' 的值）
    private static readonly Regex ShortDashPAttachedRegex = new Regex(
        "(?:^|(?<=[\\s;|&(]))(-p)(?:\"[^\"]*\"|'[^']*'|[^\\s\"';,&|-][^\\s\"';,&|]*)",
        RegexOptions.Compiled);

    // 短参数 -p x（排除 mkdir -p / rmdir -p 这类目录创建标志，避免误伤普通目录路径）
    private static readonly Regex ShortDashPSpacedRegex = new Regex(
        "(?:^|(?<=[\\s;|&(]))(-p[ \\t]+)(?:\"[^\"]*\"|'[^']*'|[^\\s\"'-][^\\s\"';,&|]*)",
        RegexOptions.Compiled);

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
            s = JsonSecretFieldRegex.Replace(s, "$1\"***\"");
            s = AuthQuotedWholeRegex.Replace(s, "$1\"***\"");
            s = AuthHeaderValueRegex.Replace(s, "$1***");
            s = BearerTokenRegex.Replace(s, "$1***");
            s = LongFlagEqualsRegex.Replace(s, "$1***");
            s = LongFlagSpaceRegex.Replace(s, "$1***");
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
    /// 净化审计写入的 key_id：只保留 Key 的名称/ID，绝不允许把 sld_live_/sld_duty_ 密钥明文写进审计文件。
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
