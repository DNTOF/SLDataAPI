// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Text;

namespace SLDataAPI.Services;

/// <summary>
/// 日志行控制字符转义（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
/// 防止外部可控输入通过 <c>\r</c>、<c>\n</c>、Unicode 行分隔符（<c>U+2028</c> / <c>U+2029</c>）
/// 或 ANSI 转义符（<c>ESC</c>）注入伪造日志行与终端控制序列。
/// </summary>
public static class LogSanitizer
{
    /// <summary>
    /// 将单条日志中的换行与控制字符安全转义：
    ///   - <c>\r</c> → <c>\r</c> 字面量；<c>\n</c> → <c>\n</c> 字面量；<c>\0</c> → <c>\0</c>；
    ///   - <c>\t</c> 默认转义为 <c>\t</c>（<paramref name="preserveTab"/> 为 true 时保留，用于 TSV 时间轴日志）；
    ///   - 其余 C0/C1 控制字符（含 <c>ESC 0x1B</c>、<c>DEL 0x7F</c>、<c>NEL 0x85</c>）以及
    ///     <c>U+2028</c>/<c>U+2029</c> 均转义为 <c>\uXXXX</c>。
    /// 正常单行日志走零分配快路径原样返回。
    /// </summary>
    public static string SanitizeLine(string? message, bool preserveTab = false)
    {
        if (string.IsNullOrEmpty(message))
            return "";

        string s = message!;
        int firstUnsafe = -1;
        for (int i = 0; i < s.Length; i++)
        {
            if (NeedsEscape(s[i], preserveTab))
            {
                firstUnsafe = i;
                break;
            }
        }

        if (firstUnsafe < 0)
            return s;

        var sb = new StringBuilder(s.Length + 16);
        if (firstUnsafe > 0)
            sb.Append(s, 0, firstUnsafe);

        for (int i = firstUnsafe; i < s.Length; i++)
        {
            char c = s[i];
            if (!NeedsEscape(c, preserveTab))
            {
                sb.Append(c);
                continue;
            }

            switch (c)
            {
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                case '\0':
                    sb.Append("\\0");
                    break;
                default:
                    sb.Append("\\u");
                    sb.Append(((int)c).ToString("X4"));
                    break;
            }
        }

        return sb.ToString();
    }

    private static bool NeedsEscape(char c, bool preserveTab)
    {
        if (c == '\t')
            return !preserveTab;
        if (c == '\r' || c == '\n' || c == '\0' || c == '\u2028' || c == '\u2029')
            return true;
        return char.IsControl(c);
    }
}
