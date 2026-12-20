// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SLDataAPI.Services;

namespace SLDataAPI.Auth;

/// <summary>
/// SLDataAPI 自身管理 CLI（<c>sldataapi</c> / 别名 <c>slda</c>）的远程执行硬拒绝，
/// 以及"当前线程正在执行远程控制通道下发的命令"标记。
///
/// 动机：远程控制通道只能证明"请求持有某把 API Key"，无法证明操作者身份。
/// 一旦某把 Key 拿到 /control/console/ 授权，就能凭控制台命令无限增发新 Key，
/// 并从同一条通道取回明文（越权提升 + 密钥外泄）。因此密钥管理只在服务器本地控制台可用。
///
/// 纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接。
/// </summary>
public static class RemoteCommandGuard
{
    /// <summary>管理 CLI 的根命令名（含别名），大小写不敏感。</summary>
    private static readonly HashSet<string> ManagementRoots =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sldataapi", "slda" };

    /// <summary>给上游平台的机器可读拒绝码。</summary>
    public const string RemoteDenyCode = "sldataapi_cli_forbidden";

    /// <summary>控制面拒绝文案（HTTP 403 / WS result 的 message），随 language 本地化。</summary>
    public static string RemoteDenyMessage =>
        Localization.B(17);

    /// <summary>
    /// 命令是否会调起 SLDataAPI 管理 CLI。
    /// 先移除零宽/格式/控制字符与引号并执行 NFKC 归一化（覆盖全角字母、嵌入引号如 <c>s"l"da</c>、非 ASCII 空白），
    /// 再按全部非字词字符（含空白、点号、斜杠、分号、管道、等号等）切分全部词元逐一匹配管理命令根名。
    /// 宁可多挡：误挡会返回明确错误，漏挡等于密钥可被远程增发。
    /// </summary>
    public static bool IsManagementCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return false;

        string normalized;
        try
        {
            normalized = command!.Normalize(NormalizationForm.FormKC);
        }
        catch
        {
            normalized = command!;
        }

        // 逐个空白分段扫描：跳过不含命令分隔符的纯 http(s):// URL 参数（避免如 ".m fetch https://example.com/slda/list.yml" 误挡）
        foreach (string segment in SplitWhitespaceSegments(normalized))
        {
            if (IsPlainUrlArgument(segment))
                continue;

            // 先按“剥离格式符与引号后以非字词字符拆词”扫描；同时对原段直接拆词兜底，防止引号本来充当词边界时拼接漏检
            if (ContainsManagementWord(segment, stripQuotes: true) ||
                ContainsManagementWord(segment, stripQuotes: false))
                return true;
        }
        return false;
    }

    private static IEnumerable<string> SplitWhitespaceSegments(string text)
    {
        int start = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                if (start >= 0)
                {
                    yield return text.Substring(start, i - start);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }
        if (start >= 0)
            yield return text.Substring(start);
    }

    private static bool IsPlainUrlArgument(string segment)
    {
        string trimmed = segment.Trim('"', '\'');
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;

        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == ';' || c == '|' || c == '&' || c == '`' || c == '$' || c == '"' || c == '\'' || char.IsControl(c))
                return false;
        }
        return true;
    }

    private static bool ContainsManagementWord(string text, bool stripQuotes)
    {
        var word = new StringBuilder(16);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.Format || cat == UnicodeCategory.NonSpacingMark)
                continue;
            if (stripQuotes && (c == '"' || c == '\'' || c == '`'))
                continue;

            if (IsWordChar(c))
            {
                word.Append(c);
            }
            else if (word.Length > 0)
            {
                if (ManagementRoots.Contains(word.ToString()))
                    return true;
                word.Clear();
            }
        }

        return word.Length > 0 && ManagementRoots.Contains(word.ToString());
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    // ────────────── 远程执行上下文标记 ──────────────

    // 远程控制通道的命令在主线程同步执行，被它调起的子命令也在同一线程内同步执行，
    // 所以线程级计数即可精确区分"远程下发"与"本地操作者亲自敲的命令"，不会误伤并发请求。
    [ThreadStatic] private static int _remoteDepth;

    /// <summary>当前线程是否正在执行远程控制通道下发的命令。</summary>
    public static bool IsRemoteExecution => _remoteDepth > 0;

    /// <summary>
    /// 远程执行上下文中必须拒绝密钥管理。返回 true 表示调用方应立即失败（error 为对外文案）。
    /// </summary>
    public static bool RejectIfRemote(out string error)
    {
        if (!IsRemoteExecution)
        {
            error = "";
            return false;
        }

        error = RemoteDenyMessage;
        return true;
    }

    /// <summary>远程命令执行作用域：<c>using var scope = RemoteExecutionScope.Enter();</c></summary>
    public struct RemoteExecutionScope : IDisposable
    {
        private bool _entered;

        public static RemoteExecutionScope Enter()
        {
            _remoteDepth++;
            return new RemoteExecutionScope { _entered = true };
        }

        public void Dispose()
        {
            if (!_entered) return;
            _entered = false;
            if (_remoteDepth > 0) _remoteDepth--;
        }
    }
}
