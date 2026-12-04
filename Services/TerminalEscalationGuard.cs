// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Text;

namespace SLDataAPI.Services;

/// <summary>
/// 远程终端提权命令黑名单（纯逻辑，尽力而为，不是安全边界）。
///
/// 真正的安全边界是「SLDataAPI 进程本身必须以普通（非管理员 / 非 root）用户身份运行」这一硬性检查
/// （见 <see cref="TerminalPrivilegeDetector"/>）。本类只做纵深防御：在把命令交给 Shell 之前，
/// 识别命令行 / 交互输入行中以 sudo、su、doas、pkexec、runas、gsudo、run0 等提权工具开头的命令段，
/// 以及 PowerShell <c>Start-Process ... -Verb RunAs</c> 与 <c>psexec -s</c>，并拒绝执行。
///
/// 局限：Shell 语法极其灵活（变量展开、编码命令、脚本文件、别名、函数、间接调用等），
/// 黑名单无法穷尽所有提权写法，因此绝不能把它当作安全边界。
/// </summary>
public static class TerminalEscalationGuard
{
    private static readonly HashSet<string> BlockedTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sudo",
        "sudoedit",
        "su",
        "doas",
        "pkexec",
        "runas",
        "gsudo",
        "gosu",
        "run0",
    };

    private static readonly HashSet<string> StartProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "start-process",
        "saps",
        "start",
    };

    private static readonly HashSet<string> SimplePrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "command",
        "exec",
        "builtin",
        "nohup",
        "time",
        "!",
    };

    /// <summary>
    /// 判断一段命令文本（exec 的 command，或交互输入的一行 / 一个未完成输入片段）是否包含提权命令。
    /// 命中时 <paramref name="matchedTool"/> 为命中的工具名（小写）。解析异常时按未命中处理（黑名单不是安全边界）。
    /// </summary>
    public static bool IsBlocked(string? text, out string matchedTool)
    {
        matchedTool = "";
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            foreach (string segment in SplitSegments(text!))
            {
                if (CheckSegment(segment, out matchedTool))
                    return true;
            }
        }
        catch
        {
            // 解析异常：黑名单只是尽力而为，真正边界是进程权限检查；此处不额外拒绝
        }

        matchedTool = "";
        return false;
    }

    /// <summary>
    /// 按命令分隔符切分：; &amp;&amp; || | &amp; 换行、括号、反引号、<c>$(</c>、PowerShell 调用运算符 <c>&amp;</c>。
    /// 引号内的分隔符不切分。
    /// </summary>
    internal static List<string> SplitSegments(string text)
    {
        var segments = new List<string>();
        var sb = new StringBuilder();
        char quote = '\0';

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (quote != '\0')
            {
                sb.Append(c);
                if (c == quote)
                    quote = '\0';
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                sb.Append(c);
                continue;
            }

            if (c == ';' || c == '\n' || c == '\r' || c == '|' || c == '&' ||
                c == '(' || c == ')' || c == '{' || c == '}' || c == '`')
            {
                segments.Add(sb.ToString());
                sb.Clear();
                continue;
            }

            sb.Append(c);
        }

        segments.Add(sb.ToString());
        return segments;
    }

    private static bool CheckSegment(string segment, out string matchedTool)
    {
        matchedTool = "";
        List<string> tokens = Tokenize(segment);
        if (tokens.Count == 0)
            return false;

        int idx = 0;
        int guard = 0;
        while (idx < tokens.Count && guard++ < 64)
        {
            string tok = tokens[idx];

            if (IsEnvAssignment(tok))
            {
                idx++;
                continue;
            }

            string baseName = BaseName(tok);

            if (SimplePrefixes.Contains(baseName) || SimplePrefixes.Contains(tok))
            {
                idx++;
                if (baseName.Equals("command", StringComparison.OrdinalIgnoreCase))
                {
                    // command -v / -V 只查询命令位置，不执行
                    while (idx < tokens.Count && tokens[idx].StartsWith("-", StringComparison.Ordinal))
                    {
                        if (tokens[idx].IndexOf('v') >= 0 || tokens[idx].IndexOf('V') >= 0)
                            return false;
                        idx++;
                    }
                }
                continue;
            }

            if (baseName.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
                baseName.Equals("pwsh", StringComparison.OrdinalIgnoreCase))
            {
                idx++;
                // 跳过常见开关；-Command / -c 之后的内容作为内层命令继续判定；-File / -EncodedCommand 无法静态判定
                while (idx < tokens.Count)
                {
                    string t = tokens[idx];
                    if (t.Equals("-Command", StringComparison.OrdinalIgnoreCase) ||
                        t.Equals("-c", StringComparison.OrdinalIgnoreCase))
                    {
                        idx++;
                        break;
                    }
                    if (t.StartsWith("-", StringComparison.Ordinal) || t.StartsWith("/", StringComparison.Ordinal))
                    {
                        if (t.Equals("-File", StringComparison.OrdinalIgnoreCase) ||
                            t.Equals("-EncodedCommand", StringComparison.OrdinalIgnoreCase) ||
                            t.Equals("-e", StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                        idx++;
                        continue;
                    }
                    break;
                }
                continue;
            }

            if (baseName.Equals("env", StringComparison.OrdinalIgnoreCase))
            {
                idx++;
                while (idx < tokens.Count)
                {
                    string t = tokens[idx];
                    if (IsEnvAssignment(t))
                    {
                        idx++;
                        continue;
                    }
                    if (t == "-i" || t == "--ignore-environment" || t == "-0" || t == "--null")
                    {
                        idx++;
                        continue;
                    }
                    if (t == "-u" || t == "--unset" || t == "-C" || t == "--chdir")
                    {
                        idx += 2;
                        continue;
                    }
                    if (t.StartsWith("-", StringComparison.Ordinal))
                    {
                        idx++;
                        continue;
                    }
                    break;
                }
                continue;
            }

            break;
        }

        if (idx >= tokens.Count)
            return false;

        string first = BaseName(tokens[idx]);

        if (BlockedTools.Contains(first))
        {
            matchedTool = first.ToLowerInvariant();
            return true;
        }

        if (StartProcessNames.Contains(first))
        {
            for (int j = idx + 1; j < tokens.Count; j++)
            {
                string t = tokens[j];
                if (t.Equals("-Verb", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("-Verb:", StringComparison.OrdinalIgnoreCase))
                {
                    if (j + 1 < tokens.Count && IsRunAs(tokens[j + 1]))
                    {
                        matchedTool = "start-process -verb runas";
                        return true;
                    }
                }
                else if (t.StartsWith("-Verb:", StringComparison.OrdinalIgnoreCase) &&
                         IsRunAs(t.Substring("-Verb:".Length)))
                {
                    matchedTool = "start-process -verb runas";
                    return true;
                }

                // Start-Process sudo ... / Start-Process -FilePath C:\...\sudo.exe ...
                if (!t.StartsWith("-", StringComparison.Ordinal))
                {
                    string argBase = BaseName(t);
                    string prev = tokens[j - 1];
                    if ((j == idx + 1 || prev.Equals("-FilePath", StringComparison.OrdinalIgnoreCase)) &&
                        BlockedTools.Contains(argBase))
                    {
                        matchedTool = "start-process " + argBase.ToLowerInvariant();
                        return true;
                    }
                }
            }
        }

        if (first.Equals("psexec", StringComparison.OrdinalIgnoreCase))
        {
            for (int j = idx + 1; j < tokens.Count; j++)
            {
                string t = tokens[j];
                if (t.Equals("-s", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("/s", StringComparison.OrdinalIgnoreCase))
                {
                    matchedTool = "psexec -s";
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsRunAs(string value) =>
        value.Trim('"', '\'').Equals("RunAs", StringComparison.OrdinalIgnoreCase);

    private static bool IsEnvAssignment(string token)
    {
        int eq = token.IndexOf('=');
        if (eq <= 0)
            return false;
        if (!(char.IsLetter(token[0]) || token[0] == '_'))
            return false;
        for (int i = 1; i < eq; i++)
        {
            char c = token[i];
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                return false;
        }
        return true;
    }

    private static List<string> Tokenize(string segment)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        char quote = '\0';
        bool has = false;

        foreach (char c in segment)
        {
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else
                    sb.Append(c);
                has = true;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                has = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (has)
                {
                    tokens.Add(sb.ToString());
                    sb.Clear();
                    has = false;
                }
                continue;
            }

            sb.Append(c);
            has = true;
        }

        if (has)
            tokens.Add(sb.ToString());
        return tokens;
    }

    private static readonly string[] WrapperWords =
    {
        "command", "exec", "builtin", "nohup", "time", "env",
        "start-process", "saps", "start", "psexec", "powershell", "pwsh",
    };

    /// <summary>
    /// 行首未完成片段是否「仍可能」成为提权命令：
    /// 取跳过环境变量赋值与包装前缀（command / exec / env ...）后的当前命令词，
    /// 若它是某个提权工具名或包装词的前缀（或本身就是），返回 true（应继续暂存等待更多输入）。
    /// 已经出现空白 / 分隔符说明命令词完整，此时直接用 <see cref="IsBlocked"/> 判定。
    /// </summary>
    public static bool CouldBecomeBlocked(string? tail)
    {
        if (string.IsNullOrEmpty(tail))
            return false;

        try
        {
            // 片段中若已含分隔符，按完整段判定 + 最后一段前缀判定
            List<string> segments = SplitSegments(tail!);
            for (int i = 0; i < segments.Count - 1; i++)
            {
                if (CheckSegment(segments[i], out _))
                    return true;
            }

            string last = segments[segments.Count - 1];
            if (CheckSegment(last, out _))
                return true;

            List<string> tokens = Tokenize(last);
            if (tokens.Count == 0)
                return false;

            // 找到当前（可能未完成的）命令词：跳过赋值与包装词
            int idx = 0;
            while (idx < tokens.Count)
            {
                string tok = tokens[idx];
                string baseName = BaseName(tok);
                bool isLast = idx == tokens.Count - 1;
                bool endsWithSpace = char.IsWhiteSpace(last[last.Length - 1]);

                if (IsEnvAssignment(tok) && (!isLast || endsWithSpace))
                {
                    idx++;
                    continue;
                }

                if ((SimplePrefixes.Contains(baseName) || baseName.Equals("env", StringComparison.OrdinalIgnoreCase)) &&
                    (!isLast || endsWithSpace))
                {
                    idx++;
                    // env 的选项与赋值
                    while (idx < tokens.Count)
                    {
                        string t = tokens[idx];
                        bool tLast = idx == tokens.Count - 1;
                        if (!tLast || endsWithSpace)
                        {
                            if (IsEnvAssignment(t) || t.StartsWith("-", StringComparison.Ordinal))
                            {
                                idx++;
                                continue;
                            }
                        }
                        break;
                    }
                    continue;
                }

                // 当前命令词（可能未完成）
                if (!isLast || endsWithSpace)
                    return false; // 命令词已完整且 CheckSegment 未命中

                string word = baseName.ToLowerInvariant();
                if (word.Length == 0)
                    return false;
                if (word[0] == '"' || word[0] == '\'')
                    word = word.Trim('"', '\'');

                foreach (string tool in BlockedTools)
                {
                    if (tool.StartsWith(word, StringComparison.Ordinal))
                        return true;
                }
                foreach (string w in WrapperWords)
                {
                    if (w.StartsWith(word, StringComparison.Ordinal))
                        return true;
                }
                // 路径形式 /usr/bin/su...：baseName 已取最后一段
                if (tok.IndexOf('/') >= 0 || tok.IndexOf('\\') >= 0)
                {
                    foreach (string tool in BlockedTools)
                    {
                        if (tool.StartsWith(word, StringComparison.Ordinal))
                            return true;
                    }
                }
                return false;
            }

            // 只剩包装词 / 赋值：后面还可能跟提权工具
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取路径最后一段并去掉 .exe 后缀与首尾引号。</summary>
    internal static string BaseName(string token)
    {
        string t = (token ?? "").Trim().Trim('"', '\'');
        int slash = Math.Max(t.LastIndexOf('/'), t.LastIndexOf('\\'));
        if (slash >= 0 && slash + 1 < t.Length)
            t = t.Substring(slash + 1);
        if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            t = t.Substring(0, t.Length - 4);
        return t;
    }

}

/// <summary>
/// 交互式终端输入的行级提权过滤（纯逻辑）：客户端可能逐字符发送，故把尚未换行的片段暂存，
/// 只把「已完成的行」和「可证明安全的未完成片段」写给 Shell stdin。
///
/// 规则：
///   - 已完成的行（以 \r / \n 结尾）：命中黑名单则整行丢弃，不写入 Shell；
///   - 行首的未完成片段：若仍可能是提权工具名（或其包装前缀）的前缀，则暂存不转发，
///     直到能判定该行的首个命令词（收到空白 / 分隔符 / 换行）为止，防止客户端逐字符发送绕过检查；
///     已可判定为安全的片段照常转发；
///   - 非行首的未完成片段（如交互程序的回答）直接转发。
/// 因此普通命令的输入只会在行首被短暂缓冲几个字符。
/// </summary>
public sealed class TerminalInteractiveInputFilter
{
    private readonly StringBuilder _pending = new StringBuilder();
    private bool _atLineStart = true;

    /// <summary>被丢弃的提权行（用于审计与向客户端报错），每次 <see cref="Process"/> 调用前由调用方读取。</summary>
    public List<string> BlockedLines { get; } = new List<string>();

    /// <summary>当前暂存、尚未转发给 Shell 的未完成行首片段。</summary>
    public string PendingPrefix => _pending.ToString();

    public string Process(string? data)
    {
        BlockedLines.Clear();
        if (string.IsNullOrEmpty(data))
            return "";

        var output = new StringBuilder();
        string text = _pending.ToString() + data;
        _pending.Clear();

        int pos = 0;
        while (pos < text.Length)
        {
            int nl = IndexOfLineEnd(text, pos);
            if (nl < 0)
            {
                string tail = text.Substring(pos);
                HandleTail(tail, output);
                break;
            }

            // 包含行尾字符（\r\n 视为一个）
            int end = nl + 1;
            if (text[nl] == '\r' && end < text.Length && text[end] == '\n')
                end++;

            string lineWithEnd = text.Substring(pos, end - pos);
            string line = text.Substring(pos, nl - pos);
            if (TerminalEscalationGuard.IsBlocked(line, out _))
                BlockedLines.Add(line);
            else
                output.Append(lineWithEnd);

            _atLineStart = true;
            pos = end;
        }

        return output.ToString();
    }

    private void HandleTail(string tail, StringBuilder output)
    {
        if (tail.Length == 0)
            return;

        if (!_atLineStart)
        {
            output.Append(tail);
            return;
        }

        // 行首未完成片段：仍可能是提权工具名的前缀（或包装前缀）时暂存，不判死刑也不转发
        if (TerminalEscalationGuard.CouldBecomeBlocked(tail))
        {
            _pending.Append(tail);
            return;
        }

        output.Append(tail);
        _atLineStart = false;
    }

    private static int IndexOfLineEnd(string text, int start)
    {
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == '\n' || text[i] == '\r')
                return i;
        }
        return -1;
    }

    /// <summary>会话结束时丢弃暂存片段（不转发）。返回被丢弃的片段，若命中黑名单由调用方审计。</summary>
    public string DropPending()
    {
        string p = _pending.ToString();
        _pending.Clear();
        return p;
    }
}
