// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;

namespace SLDataAPI.Services;

/// <summary>HTTP <c>Range</c> 请求头单范围解析类型（纯逻辑，仅依赖 BCL，可供单元测试直接链接）。</summary>
public enum HttpRangeParseKind
{
    /// <summary>未提供 <c>Range</c> 请求头（应返回 200 全量）。</summary>
    None = 0,

    /// <summary>非 <c>bytes</c> 单位或多段范围（含逗号）：按约定忽略并返回 200 全量。</summary>
    Ignored = 1,

    /// <summary>语法非法、数值溢出、<c>start &gt; end</c> 或 <c>bytes=-0</c>（应返回 416）。</summary>
    Invalid = 2,

    /// <summary>闭区间 <c>bytes=a-b</c>（<c>0 &lt;= a &lt;= b</c>）。</summary>
    Closed = 3,

    /// <summary>开尾部区间 <c>bytes=a-</c>（<c>a &gt;= 0</c>）。</summary>
    OpenEnded = 4,

    /// <summary>末尾后缀区间 <c>bytes=-n</c>（<c>n &gt; 0</c>）。</summary>
    Suffix = 5,
}

/// <summary>解析后的 HTTP <c>Range</c> 请求头结构。</summary>
public readonly struct ParsedHttpRange
{
    public HttpRangeParseKind Kind { get; }
    public long Start { get; }
    public long End { get; }
    public long SuffixLength { get; }

    public ParsedHttpRange(HttpRangeParseKind kind, long start, long end, long suffixLength)
    {
        Kind = kind;
        Start = start;
        End = end;
        SuffixLength = suffixLength;
    }

    /// <summary>无 Range、被忽略（全量）或显式从偏移 0 开始的请求（用于文件打开前错误审计判定）。</summary>
    public bool StartsAtZero =>
        Kind == HttpRangeParseKind.None ||
        Kind == HttpRangeParseKind.Ignored ||
        ((Kind == HttpRangeParseKind.Closed || Kind == HttpRangeParseKind.OpenEnded) && Start == 0L);

    public static ParsedHttpRange None => new ParsedHttpRange(HttpRangeParseKind.None, 0, 0, 0);
    public static ParsedHttpRange Ignored => new ParsedHttpRange(HttpRangeParseKind.Ignored, 0, 0, 0);
    public static ParsedHttpRange Invalid => new ParsedHttpRange(HttpRangeParseKind.Invalid, 0, 0, 0);
    public static ParsedHttpRange Closed(long start, long end) => new ParsedHttpRange(HttpRangeParseKind.Closed, start, end, 0);
    public static ParsedHttpRange OpenEnded(long start) => new ParsedHttpRange(HttpRangeParseKind.OpenEnded, start, 0, 0);
    public static ParsedHttpRange Suffix(long suffixLength) => new ParsedHttpRange(HttpRangeParseKind.Suffix, 0, 0, suffixLength);
}

/// <summary>结合资源总字节数后选定的 HTTP 响应状态与字节窗口。</summary>
public readonly struct HttpRangeSelection
{
    public int Status { get; }
    public long Start { get; }
    public long Length { get; }
    public long TotalLength { get; }
    public bool ShouldAudit { get; }

    public long End => Length > 0 ? Start + Length - 1 : 0L;

    public string? ContentRangeHeader => Status switch
    {
        206 => string.Format(CultureInfo.InvariantCulture, "bytes {0}-{1}/{2}", Start, End, TotalLength),
        416 => string.Format(CultureInfo.InvariantCulture, "bytes */{0}", TotalLength),
        _ => null,
    };

    public HttpRangeSelection(int status, long start, long length, long totalLength, bool shouldAudit)
    {
        Status = status;
        Start = start;
        Length = length;
        TotalLength = totalLength;
        ShouldAudit = shouldAudit;
    }
}

/// <summary>
/// HTTP 单字节范围（RFC 9110 <c>bytes=a-b</c> / <c>bytes=a-</c> / <c>bytes=-n</c>）纯解析器与响应状态选择器。
///
/// 策略：
///   - 无 <c>Range</c> 头 → 200 全量；
///   - 多范围（含逗号，如 <c>bytes=0-1, 2-3</c>）或非 <c>bytes</c> 单位 → 忽略并返回 200 全量；
///   - 合法且可满足的单范围 → 206 Partial Content（超尾部的 <c>end</c> 钳制到 <c>total - 1</c>；后缀大于总长度时从 0 返回全量）；
///   - 非法语法、溢出、<c>start &gt; end</c>、<c>bytes=-0</c>、<c>start &gt;= total</c> 或空文件（<c>total == 0</c>）上的单范围 → 416 Range Not Satisfiable（带 <c>Content-Range: bytes */total</c>）。
/// </summary>
public static class HttpRange
{
    /// <summary>解析单个 <c>Range</c> 请求头字符串。</summary>
    public static ParsedHttpRange Parse(string? rangeHeader)
    {
        if (string.IsNullOrWhiteSpace(rangeHeader))
            return ParsedHttpRange.None;

        string trimmed = rangeHeader!.Trim();
        int eq = trimmed.IndexOf('=');
        if (eq <= 0)
            return ParsedHttpRange.Ignored;

        string unit = trimmed.Substring(0, eq).Trim();
        if (!string.Equals(unit, "bytes", StringComparison.OrdinalIgnoreCase))
            return ParsedHttpRange.Ignored;

        string spec = trimmed.Substring(eq + 1).Trim();
        if (spec.Length == 0)
            return ParsedHttpRange.Invalid;

        // 多范围：不返回 416，按契约忽略并返回 200 全量
        if (spec.IndexOf(',') >= 0)
            return ParsedHttpRange.Ignored;

        int dash = spec.IndexOf('-');
        if (dash < 0 || spec.IndexOf('-', dash + 1) >= 0)
            return ParsedHttpRange.Invalid;

        string firstPart = spec.Substring(0, dash);
        string lastPart = spec.Substring(dash + 1);

        if (firstPart.Length == 0 && lastPart.Length == 0)
            return ParsedHttpRange.Invalid;

        // bytes=-n（后缀范围）
        if (firstPart.Length == 0)
        {
            if (!TryParseNonNegativeInt64(lastPart, out long suffix) || suffix <= 0)
                return ParsedHttpRange.Invalid;
            return ParsedHttpRange.Suffix(suffix);
        }

        // bytes=a-（从 a 到末尾）
        if (lastPart.Length == 0)
        {
            if (!TryParseNonNegativeInt64(firstPart, out long start))
                return ParsedHttpRange.Invalid;
            return ParsedHttpRange.OpenEnded(start);
        }

        // bytes=a-b（闭区间）
        if (!TryParseNonNegativeInt64(firstPart, out long rangeStart) ||
            !TryParseNonNegativeInt64(lastPart, out long rangeEnd) ||
            rangeStart > rangeEnd)
        {
            return ParsedHttpRange.Invalid;
        }

        return ParsedHttpRange.Closed(rangeStart, rangeEnd);
    }

    /// <summary>根据 <c>Range</c> 请求头与文件总长度选择 HTTP 状态码（200 / 206 / 416）及起始偏移与字节数。</summary>
    public static HttpRangeSelection Select(string? rangeHeader, long totalLength) =>
        Select(Parse(rangeHeader), totalLength);

    /// <summary>根据已解析的范围与文件总长度选择 HTTP 状态码（200 / 206 / 416）及起始偏移与字节数。</summary>
    public static HttpRangeSelection Select(ParsedHttpRange parsed, long totalLength)
    {
        long safeTotal = totalLength < 0 ? 0L : totalLength;

        switch (parsed.Kind)
        {
            case HttpRangeParseKind.None:
            case HttpRangeParseKind.Ignored:
                return new HttpRangeSelection(200, 0L, safeTotal, safeTotal, shouldAudit: true);

            case HttpRangeParseKind.Invalid:
                return new HttpRangeSelection(416, 0L, 0L, safeTotal, shouldAudit: false);

            case HttpRangeParseKind.Closed:
            {
                if (safeTotal == 0L || parsed.Start >= safeTotal)
                    return new HttpRangeSelection(416, 0L, 0L, safeTotal, shouldAudit: parsed.Start == 0L);

                long clampedEnd = parsed.End >= safeTotal ? safeTotal - 1L : parsed.End;
                long len = clampedEnd - parsed.Start + 1L;
                return new HttpRangeSelection(206, parsed.Start, len, safeTotal, shouldAudit: parsed.Start == 0L);
            }

            case HttpRangeParseKind.OpenEnded:
            {
                if (safeTotal == 0L || parsed.Start >= safeTotal)
                    return new HttpRangeSelection(416, 0L, 0L, safeTotal, shouldAudit: parsed.Start == 0L);

                long len = safeTotal - parsed.Start;
                return new HttpRangeSelection(206, parsed.Start, len, safeTotal, shouldAudit: parsed.Start == 0L);
            }

            case HttpRangeParseKind.Suffix:
            {
                if (safeTotal == 0L || parsed.SuffixLength <= 0L)
                    return new HttpRangeSelection(416, 0L, 0L, safeTotal, shouldAudit: false);

                long start = parsed.SuffixLength >= safeTotal ? 0L : safeTotal - parsed.SuffixLength;
                long len = safeTotal - start;
                return new HttpRangeSelection(206, start, len, safeTotal, shouldAudit: start == 0L);
            }

            default:
                return new HttpRangeSelection(416, 0L, 0L, safeTotal, shouldAudit: false);
        }
    }

    /// <summary>在文件尚未打开（如 400 / 404 / 405 / 409）时，按“无 Range 或从 0 开始”规则判定是否记入危险区审计。</summary>
    public static bool ShouldAuditPreRangeError(string? rangeHeader) =>
        Parse(rangeHeader).StartsAtZero;

    /// <summary>
    /// 解析流式时间跳转参数 <c>t_ms</c>（仅接受非负有限十进制数，拒绝负号、科学计数法与 NaN/Infinity）。
    /// </summary>
    public static bool TryParseTimeSeekMs(string? rawTMs, out double tMs)
    {
        tMs = 0.0;
        if (string.IsNullOrWhiteSpace(rawTMs))
            return false;

        string trimmed = rawTMs!.Trim();
        if (!double.TryParse(
                trimmed,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out double parsed))
        {
            return false;
        }

        if (double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed < 0.0)
            return false;

        tMs = parsed;
        return true;
    }

    /// <summary>
    /// 将 48 kHz / 16-bit / 单声道 WAV 的毫秒位置换算为字节偏移：<c>44 + round(t_ms * 48) * 2</c>。
    /// 超出 <c>long.MaxValue</c> 时饱和为 <c>long.MaxValue</c>（后续判定为 416）。
    /// </summary>
    public static bool TryComputeWavByteOffsetForMs(double tMs, out long byteOffset)
    {
        byteOffset = 0L;
        if (double.IsNaN(tMs) || double.IsInfinity(tMs) || tMs < 0.0)
            return false;

        const double maxSafeMs = (double)(long.MaxValue - 44L) / 96.0;
        if (tMs >= maxSafeMs)
        {
            byteOffset = long.MaxValue;
            return true;
        }

        long sample = (long)Math.Round(tMs * 48.0, MidpointRounding.AwayFromZero);
        byteOffset = 44L + sample * 2L;
        return true;
    }

    /// <summary>
    /// 无 <c>Range</c> 请求头且提供 <c>t_ms</c> 时的 206 范围选择：
    /// 起点 <c>44 + round(t_ms * 48) * 2</c> 到资源末尾；起点 &gt;= totalLength 返回 416。
    /// 因无 Range 头，始终计入审计（<c>shouldAudit: true</c>）。
    /// </summary>
    public static HttpRangeSelection SelectForWavTimeSeek(double tMs, long totalLength)
    {
        long safeTotal = totalLength < 0L ? 0L : totalLength;
        if (!TryComputeWavByteOffsetForMs(tMs, out long startByte) || safeTotal == 0L || startByte >= safeTotal)
            return new HttpRangeSelection(416, 0L, 0L, safeTotal, shouldAudit: true);

        long len = safeTotal - startByte;
        return new HttpRangeSelection(206, startByte, len, safeTotal, shouldAudit: true);
    }

    private static bool TryParseNonNegativeInt64(string text, out long value)
    {
        value = 0L;
        if (string.IsNullOrEmpty(text))
            return false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c < '0' || c > '9')
                return false;
        }

        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
