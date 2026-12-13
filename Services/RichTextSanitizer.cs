// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SLDataAPI.Services;

/// <summary>
/// 面向游戏客户端 UI（DisplayKit、广播台实体屏幕、Broadcast/Hint、CASSIE 字幕）的
/// 富文本与不可见字符净化工具（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 防护要点：
///   1. 先清除全部 Unicode <c>Cf</c>（<see cref="UnicodeCategory.Format"/>）不可见格式字符
///      （包括零宽空格 U+200B..U+200F、双向控制符 U+202A..U+202E、双向隔离符 U+2066..U+2069、
///      BOM U+FEFF、软连字符 U+00AD 及代理对平面 14 标签字符 U+E0000..U+E007F），
///      防止在 TMP 标签内夹杂零宽字符绕过过滤或伪造文本方向；
///   2. 过滤 NUL 与非允许的控制字符；
///   3. 针对 TextMeshPro / UIElements 富文本标签（<c>&lt;...&gt;</c>）提供两种语义模式：
///      - <see cref="StripAllTmpTags"/>：用于已具备独立结构化样式或固定屏幕布局的场景（DisplayKit、广播台屏幕），
///        循环剥离全部 TMP 富文本标签并转义残余未闭合标签起始符；
///      - <see cref="SanitizeBroadcastTmpTags"/>：用于全服/单玩家广播（无独立样式字段），
///        仅放行严格白名单（<c>&lt;b&gt;</c>/<c>&lt;i&gt;</c>/<c>&lt;u&gt;</c>/<c>&lt;s&gt;</c> 与合法
///        <c>&lt;color=#HEX|基础颜色名&gt;</c>），剥离 <c>&lt;size&gt;</c>/<c>&lt;voffset&gt;</c>/
///        <c>&lt;pos&gt;</c>/<c>&lt;sprite&gt;</c>/<c>&lt;material&gt;</c>/<c>&lt;noparse&gt;</c> 等全部高危标签。
/// </summary>
public static class RichTextSanitizer
{
    private const int MaxStripPasses = 16;
    private const char FullwidthLessThan = '\uFF1C';

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    // 匹配最内层 TMP 标签（不含嵌套 '<'，通过多轮循环彻底消除 <<size=999>> / <si<size=1>ze=999> 拼合绕过）
    private static readonly Regex InnerTmpTagRegex = new Regex(
        @"<(?:[A-Za-z/#][^<>]*)>",
        RegexOptions.Compiled,
        RegexTimeout);

    // 广播白名单：<color=#RGB|#RGBA|#RRGGBB|#RRGGBBAA>
    private static readonly Regex SafeHexColorTagRegex = new Regex(
        @"^<color=#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{4}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})>$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly HashSet<string> SafeSimpleTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "<b>", "</b>",
        "<i>", "</i>",
        "<u>", "</u>",
        "<s>", "</s>",
        "</color>",
    };

    private static readonly HashSet<string> SafeNamedColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "red", "green", "blue", "yellow", "white", "black",
        "cyan", "magenta", "orange", "purple", "gray", "grey",
        "lime", "aqua", "silver", "maroon", "navy", "olive",
        "teal", "pink", "gold",
    };

    /// <summary>
    /// 移除全部 Unicode <c>Cf</c> 不可见格式字符与非法控制字符。
    /// <paramref name="allowNewlines"/> 为 true 时将 <c>\r\n</c>/<c>\r</c> 统一为 <c>\n</c> 并保留；
    /// 为 false 时将换行与制表符合并为单个空格（用于单行字幕等场景）。
    /// </summary>
    public static string StripControlAndFormatChars(
        string? raw,
        bool allowNewlines,
        bool allowTabs,
        int maxOutputLength,
        out bool exceededLimit)
    {
        exceededLimit = false;
        if (string.IsNullOrEmpty(raw))
            return "";

        string s = raw!;
        int cap = maxOutputLength == int.MaxValue ? s.Length : Math.Min(s.Length, maxOutputLength + 1);
        var sb = new StringBuilder(cap);

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];

            // 处理代理对：识别并清除辅助平面上的 Unicode Cf 字符（如 U+E0000..U+E007F 语言标签字符）
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(s, i) == UnicodeCategory.Format)
                {
                    i++;
                    continue;
                }

                if (sb.Length + 2 > maxOutputLength)
                {
                    exceededLimit = true;
                    return "";
                }

                sb.Append(c);
                sb.Append(s[i + 1]);
                i++;
                continue;
            }

            if (c == '\0')
                continue;

            // 清除全部 BMP 内的 Unicode Cf 格式字符（U+200B..U+200F、U+202A..U+202E、U+2066..U+2069、U+FEFF 等）
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
                continue;

            if (c == '\r')
            {
                if (i + 1 < s.Length && s[i + 1] == '\n')
                    i++;

                char replacement = allowNewlines ? '\n' : ' ';
                if (sb.Length + 1 > maxOutputLength)
                {
                    exceededLimit = true;
                    return "";
                }
                sb.Append(replacement);
                continue;
            }

            if (c == '\n')
            {
                char replacement = allowNewlines ? '\n' : ' ';
                if (sb.Length + 1 > maxOutputLength)
                {
                    exceededLimit = true;
                    return "";
                }
                sb.Append(replacement);
                continue;
            }

            if (c == '\t')
            {
                char replacement = allowTabs ? '\t' : ' ';
                if (sb.Length + 1 > maxOutputLength)
                {
                    exceededLimit = true;
                    return "";
                }
                sb.Append(replacement);
                continue;
            }

            if (char.IsControl(c))
                continue;

            if (sb.Length + 1 > maxOutputLength)
            {
                exceededLimit = true;
                return "";
            }
            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// 彻底剥离全部 TMP 富文本标签（含嵌套拼合绕过），并将残余的未闭合标签起始符
    /// <c>&lt;(?=[A-Za-z/#])</c> 转义为全角 <c>＜</c>（保留 <c>HP &lt; 50</c> 等普通比较符号）。
    /// </summary>
    public static string StripAllTmpTags(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        string current = text!;
        if (current.IndexOf('<') < 0)
            return current;

        for (int pass = 0; pass < MaxStripPasses; pass++)
        {
            string next = InnerTmpTagRegex.Replace(current, string.Empty);
            if (string.Equals(next, current, StringComparison.Ordinal))
                break;
            current = next;
        }

        return EscapeStrayTagOpeners(current, preserveWhitelistedTags: false);
    }

    /// <summary>
    /// 广播富文本安全白名单过滤：仅保留 <c>&lt;b&gt;</c>/<c>&lt;i&gt;</c>/<c>&lt;u&gt;</c>/<c>&lt;s&gt;</c>
    /// 与合法 <c>&lt;color=...&gt;</c>/<c>&lt;/color&gt;</c>，其余高危 TMP 标签循环剥离，
    /// 未闭合标签起始符转义为全角 <c>＜</c>。
    /// </summary>
    public static string SanitizeBroadcastTmpTags(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        string current = text!;
        if (current.IndexOf('<') < 0)
            return current;

        for (int pass = 0; pass < MaxStripPasses; pass++)
        {
            bool changed = false;
            string next = InnerTmpTagRegex.Replace(current, m =>
            {
                if (IsSafeBroadcastTag(m.Value))
                    return m.Value;
                changed = true;
                return string.Empty;
            });
            current = next;
            if (!changed)
                break;
        }

        return EscapeStrayTagOpeners(current, preserveWhitelistedTags: true);
    }

    /// <summary>判断单个 TMP 标签是否属于广播允许的严格安全白名单。</summary>
    public static bool IsSafeBroadcastTag(string? tag)
    {
        if (string.IsNullOrEmpty(tag))
            return false;

        string t = tag!;
        if (SafeSimpleTags.Contains(t))
            return true;

        if (SafeHexColorTagRegex.IsMatch(t))
            return true;

        if (t.StartsWith("<color=", StringComparison.OrdinalIgnoreCase) &&
            t.EndsWith(">", StringComparison.Ordinal) &&
            t.Length > 8)
        {
            string colorName = t.Substring(7, t.Length - 8);
            return SafeNamedColors.Contains(colorName);
        }

        return false;
    }

    /// <summary>
    /// 判断去除全部富文本标签后是否仍包含非空白可见字符（拒绝仅由标签或零宽字符构成的空白消息）。
    /// </summary>
    public static bool HasVisibleContent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string plain = StripAllTmpTags(text);
        return !string.IsNullOrWhiteSpace(plain);
    }

    private static string EscapeStrayTagOpeners(string text, bool preserveWhitelistedTags)
    {
        if (text.IndexOf('<') < 0)
            return text;

        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c != '<')
            {
                sb.Append(c);
                i++;
                continue;
            }

            if (preserveWhitelistedTags)
            {
                int close = text.IndexOf('>', i + 1);
                if (close > i + 1)
                {
                    int nextOpen = text.IndexOf('<', i + 1);
                    if (nextOpen < 0 || nextOpen > close)
                    {
                        string candidate = text.Substring(i, close - i + 1);
                        if (IsSafeBroadcastTag(candidate))
                        {
                            sb.Append(candidate);
                            i = close + 1;
                            continue;
                        }
                    }
                }
            }

            if (i + 1 < text.Length && IsTmpTagStartChar(text[i + 1]))
            {
                sb.Append(FullwidthLessThan);
            }
            else
            {
                sb.Append('<');
            }
            i++;
        }

        return sb.ToString();
    }

    private static bool IsTmpTagStartChar(char c) =>
        (c >= 'a' && c <= 'z') ||
        (c >= 'A' && c <= 'Z') ||
        c == '/' ||
        c == '#';
}
