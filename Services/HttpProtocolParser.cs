// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SLDataAPI.Services;

/// <summary>解析后的 HTTP 请求头结构（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。</summary>
public sealed class HttpParsedRequestHead
{
    public string Method { get; }
    public string RawTarget { get; }
    public string Path { get; }
    public string Query { get; }
    public string HttpVersion { get; }
    public Dictionary<string, string> Headers { get; }
    public bool HasDuplicateContentLength { get; }
    public bool HasTransferEncoding { get; }

    public HttpParsedRequestHead(
        string method,
        string rawTarget,
        string path,
        string query,
        string httpVersion,
        Dictionary<string, string> headers,
        bool hasDuplicateContentLength,
        bool hasTransferEncoding)
    {
        Method = method;
        RawTarget = rawTarget;
        Path = path;
        Query = query;
        HttpVersion = httpVersion;
        Headers = headers;
        HasDuplicateContentLength = hasDuplicateContentLength;
        HasTransferEncoding = hasTransferEncoding;
    }
}

/// <summary>
/// HTTP/1.x 请求行、请求头、Content-Length、请求体完整性与控制路径规范校验器
/// （纯逻辑，无 Socket / Unity / LabAPI 依赖，可供单元测试直接链接）。
/// </summary>
public static class HttpProtocolParser
{
    /// <summary>在缓冲区内查找 <c>\r\n\r\n</c>（请求头结束标记，返回结束后的下标），找不到返回 -1。</summary>
    public static int FindHeaderEnd(byte[] buf, int len)
    {
        if (buf == null || len < 4)
            return -1;
        int limit = Math.Min(len, buf.Length);
        for (int i = 0; i + 3 < limit; i++)
        {
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i + 4;
        }
        return -1;
    }

    /// <summary>
    /// 严格解析 HTTP/1.x 请求头块（<paramref name="headBuf"/>[0..<paramref name="headEnd"/>]）：
    ///   - 要求仅使用 CRLF 行分隔，拒绝裸 CR / 裸 LF / NUL 字符（防请求走私）；
    ///   - 严格校验请求行格式 <c>METHOD TARGET HTTP/1.x</c>（禁止多余空格、缺失版本、控制字符或非 '/' 起始路径）；
    ///   - 严格校验每条请求头字段名符合 RFC 7230 token（禁止冒号前空白与 obs-fold 续行）；
    ///   - 标记重复 <c>Content-Length</c> 与任何 <c>Transfer-Encoding</c>，多条 <c>X-Forwarded-For</c> 按逗号拼接。
    /// </summary>
    public static bool TryParseRequestHead(
        byte[] headBuf,
        int headEnd,
        out HttpParsedRequestHead? head,
        out string errorMessage)
    {
        head = null;
        errorMessage = Localization.B(33);

        if (headBuf == null || headEnd < 4 || headEnd > headBuf.Length)
            return false;

        // 头部原始字节不得包含 NUL 或非 ASCII 高位控制字节（请求行和头名必须是可见 ASCII）
        int contentEnd = headEnd - 4; // 去掉末尾 \r\n\r\n
        if (contentEnd <= 0)
            return false;

        // 按严格 CRLF 分行，拒绝任意裸 \r 或裸 \n（防止 LF 走私）
        var lines = new List<string>(16);
        int lineStart = 0;
        for (int i = 0; i < contentEnd; i++)
        {
            byte b = headBuf[i];
            if (b == 0)
                return false;
            if (b == '\n')
                return false; // 裸 LF
            if (b == '\r')
            {
                if (i + 1 >= contentEnd || headBuf[i + 1] != '\n')
                    return false; // 裸 CR
                lines.Add(Encoding.ASCII.GetString(headBuf, lineStart, i - lineStart));
                i++; // 跳过 \n
                lineStart = i + 1;
            }
        }
        lines.Add(Encoding.ASCII.GetString(headBuf, lineStart, contentEnd - lineStart));

        if (lines.Count == 0 || lines[0].Length == 0)
            return false;

        // 请求行：严格三段 METHOD SP TARGET SP HTTP/1.x
        string requestLine = lines[0];
        int sp1 = requestLine.IndexOf(' ');
        if (sp1 <= 0)
            return false;
        int sp2 = requestLine.IndexOf(' ', sp1 + 1);
        if (sp2 <= sp1 + 1)
            return false;
        if (requestLine.IndexOf(' ', sp2 + 1) >= 0)
            return false; // 禁止多余空格

        string method = requestLine.Substring(0, sp1);
        string rawTarget = requestLine.Substring(sp1 + 1, sp2 - sp1 - 1);
        string version = requestLine.Substring(sp2 + 1);

        if (!IsValidHttpToken(method))
            return false;
        if (version != "HTTP/1.1" && version != "HTTP/1.0")
            return false;
        if (rawTarget.Length == 0 || rawTarget[0] != '/' || ContainsControlOrWhitespace(rawTarget))
            return false;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool hasDuplicateContentLength = false;
        bool hasTransferEncoding = false;

        for (int i = 1; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Length == 0)
                return false; // 头部中间出现空行

            // 拒绝 obs-fold（行首空白续行）
            if (line[0] == ' ' || line[0] == '\t')
                return false;

            int colon = line.IndexOf(':');
            if (colon <= 0)
                return false;

            // RFC 7230 §3.2.4：字段名与冒号之间禁止任何空白，且必须为合法 token
            string hName = line.Substring(0, colon);
            if (!IsValidHttpToken(hName))
                return false;

            string hVal = line.Substring(colon + 1).Trim();
            if (ContainsIllegalHeaderValueChar(hVal))
                return false;

            if (string.Equals(hName, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (headers.ContainsKey("Content-Length"))
                    hasDuplicateContentLength = true;
            }
            if (string.Equals(hName, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                hasTransferEncoding = true;
            }

            if (string.Equals(hName, "X-Forwarded-For", StringComparison.OrdinalIgnoreCase) &&
                headers.TryGetValue("X-Forwarded-For", out string? prevXff) &&
                !string.IsNullOrEmpty(prevXff))
            {
                headers[hName] = prevXff + ", " + hVal;
            }
            else
            {
                headers[hName] = hVal;
            }
        }

        string path = rawTarget;
        string query = "";
        int qIdx = rawTarget.IndexOf('?');
        if (qIdx >= 0)
        {
            path = rawTarget.Substring(0, qIdx);
            query = rawTarget.Substring(qIdx + 1);
        }

        head = new HttpParsedRequestHead(
            method,
            rawTarget,
            path,
            query,
            version,
            headers,
            hasDuplicateContentLength,
            hasTransferEncoding);
        errorMessage = "";
        return true;
    }

    /// <summary>
    /// 严格解析 <c>Content-Length</c>：拒绝 <c>Transfer-Encoding</c>、重复 <c>Content-Length</c>、
    /// 无 <c>Content-Length</c> 却携带请求体字节，以及任何非纯 ASCII 数字值；超 long 上限时返回 <c>long.MaxValue</c> 供上层按 413 拒绝。
    /// </summary>
    public static bool TryParseContentLength(
        string? rawContentLength,
        bool hasDuplicateContentLength,
        bool hasTransferEncoding,
        int trailingBytesInHeadBuffer,
        out long contentLength,
        out string errorMessage)
    {
        contentLength = 0;
        errorMessage = "";

        if (hasTransferEncoding)
        {
            errorMessage = Localization.B(34);
            return false;
        }

        if (hasDuplicateContentLength)
        {
            errorMessage = Localization.B(35);
            return false;
        }

        if (rawContentLength == null)
        {
            if (trailingBytesInHeadBuffer > 0)
            {
                errorMessage = Localization.B(36);
                return false;
            }
            return true;
        }

        string trimmed = rawContentLength.Trim();
        if (trimmed.Length == 0 || !IsAllAsciiDigits(trimmed))
        {
            errorMessage = Localization.B(37);
            return false;
        }

        if (long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
        {
            contentLength = parsed;
            return true;
        }

        contentLength = long.MaxValue;
        return true;
    }

    /// <summary>
    /// 读满声明的 <paramref name="expectedLength"/> 字节请求体（接续头缓冲中已读入的前缀字节）。
    /// 若对端提前断开（读到字节数小于声明长度）返回 <c>Truncated</c>，严禁把半截请求体交给业务路由执行。
    /// </summary>
    public static HttpBodyReadStatus ReadExactBody(
        Stream stream,
        byte[] headBuf,
        int headEnd,
        int headLen,
        int expectedLength,
        bool enforceDeadline,
        Func<bool>? isDeadlineExceeded,
        out byte[] bodyBytes)
    {
        bodyBytes = Array.Empty<byte>();
        if (expectedLength < 0)
            return HttpBodyReadStatus.Truncated;
        if (expectedLength == 0)
            return HttpBodyReadStatus.Ok;

        var buf = new byte[expectedLength];
        int total = 0;
        int prefixLen = headLen - headEnd;
        if (prefixLen > 0)
        {
            int copy = Math.Min(prefixLen, expectedLength);
            Array.Copy(headBuf, headEnd, buf, 0, copy);
            total = copy;
        }

        while (total < expectedLength)
        {
            int n = stream.Read(buf, total, expectedLength - total);
            if (n <= 0)
                return HttpBodyReadStatus.Truncated;
            total += n;
            if (enforceDeadline && isDeadlineExceeded != null && isDeadlineExceeded())
                return HttpBodyReadStatus.TimedOut;
        }

        bodyBytes = buf;
        return HttpBodyReadStatus.Ok;
    }

    /// <summary>
    /// 校验控制端点请求路径是否规范：必须以 <c>/control/</c> 开头、不得以 <c>/</c> 结尾，
    /// 且不得包含空段（<c>//</c>）、<c>.</c>/<c>..</c> 穿越段、反斜杠、百分号编码、查询/片段符或控制/空白字符。
    /// </summary>
    public static bool IsValidControlPath(string? path)
    {
        if (string.IsNullOrEmpty(path) ||
            !path!.StartsWith("/control/", StringComparison.Ordinal) ||
            path.EndsWith("/", StringComparison.Ordinal))
            return false;

        return SLDataAPI.Auth.EndpointAcl.IsCanonicalAclPath(path);
    }

    private static bool IsAllAsciiDigits(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < '0' || c > '9')
                return false;
        }
        return true;
    }

    private static bool IsValidHttpToken(string s)
    {
        if (string.IsNullOrEmpty(s))
            return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!IsTchar(c))
                return false;
        }
        return true;
    }

    private static bool IsTchar(char c)
    {
        if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            return true;
        switch (c)
        {
            case '!': case '#': case '$': case '%': case '&': case '\'':
            case '*': case '+': case '-': case '.': case '^': case '_':
            case '`': case '|': case '~':
                return true;
            default:
                return false;
        }
    }

    private static bool ContainsControlOrWhitespace(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c <= 0x20 || c == 0x7F)
                return true;
        }
        return false;
    }

    private static bool ContainsIllegalHeaderValueChar(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\r' || c == '\n' || c == '\0')
                return true;
            if (c < 0x20 && c != '\t')
                return true;
            if (c == 0x7F)
                return true;
        }
        return false;
    }
}

/// <summary>HTTP 请求体读取结果状态。</summary>
public enum HttpBodyReadStatus
{
    Ok = 0,
    Truncated = 1,
    TimedOut = 2,
}
