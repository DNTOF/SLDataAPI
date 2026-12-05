// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;

namespace SLDataAPI.Services;

/// <summary>
/// 危险区文件与 HTTP 请求体大小限制策略（纯逻辑，仅依赖 BCL + Localization，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 配置项（≤0 回退默认，其余钳制在上下限内）：
///   - <c>danger_max_whole_file_bytes</c>：默认 8 MiB（8388608），钳制 1 KiB..256 MiB（1024..268435456）
///   - <c>danger_max_chunk_bytes</c>：默认 4 MiB（4194304），钳制 1 KiB..64 MiB（1024..67108864）
///   - <c>danger_max_body_bytes</c>：默认 16 MiB（16777216），钳制 64 KiB..512 MiB（65536..536870912）
///   - <c>danger_recording_chunk_bytes</c>：默认 4 MiB（4194304），钳制 64 KiB..16 MiB（65536..16777216）
///   - <c>danger_plugin_max_bytes</c>：默认 16 MiB（16777216），钳制 64 KiB..64 MiB（65536..67108864）
/// </summary>
public sealed class DangerLimits
{
    public const int DefaultMaxWholeFileBytes = 8_388_608;        // 8 MiB
    public const int MinMaxWholeFileBytes = 1_024;                // 1 KiB
    public const int MaxMaxWholeFileBytes = 268_435_456;          // 256 MiB

    public const int DefaultMaxChunkBytes = 4_194_304;            // 4 MiB
    public const int MinMaxChunkBytes = 1_024;                    // 1 KiB
    public const int MaxMaxChunkBytes = 67_108_864;               // 64 MiB

    public const int DefaultMaxBodyBytes = 16_777_216;            // 16 MiB
    public const int MinMaxBodyBytes = 65_536;                    // 64 KiB
    public const int MaxMaxBodyBytes = 536_870_912;               // 512 MiB

    public const int DefaultRecordingChunkBytes = 4_194_304;      // 4 MiB
    public const int MinRecordingChunkBytes = 65_536;             // 64 KiB
    public const int MaxRecordingChunkBytes = 16_777_216;         // 16 MiB

    public const int DefaultPluginMaxBytes = 16_777_216;          // 16 MiB
    public const int MinPluginMaxBytes = 65_536;                  // 64 KiB
    public const int MaxPluginMaxBytes = 67_108_864;              // 64 MiB

    public const int DefaultReadChunkCap = 1_048_576;             // 1 MiB
    public const int StandardHttpBodyLimitBytes = 65_536;         // 64 KiB

    public static DangerLimits Default { get; } = new DangerLimits(
        DefaultMaxWholeFileBytes,
        DefaultMaxChunkBytes,
        DefaultMaxBodyBytes,
        DefaultRecordingChunkBytes,
        DefaultPluginMaxBytes);

    public int MaxWholeFileBytes { get; }
    public int MaxChunkBytes { get; }
    public int MaxBodyBytes { get; }
    public int RecordingChunkBytes { get; }
    public int PluginMaxBytes { get; }

    /// <summary><c>read_chunk</c> 省略 <c>length</c> 时的默认读取长度：<c>min(chunk_cap, 1048576)</c>。</summary>
    public int DefaultReadChunkLength => Math.Min(MaxChunkBytes, DefaultReadChunkCap);

    /// <summary><c>recordings/read_chunk</c> 省略 <c>length</c> 时的默认读取长度：<c>min(recording_chunk_bytes, 1048576)</c>。</summary>
    public int DefaultRecordingReadChunkLength => Math.Min(RecordingChunkBytes, DefaultReadChunkCap);

    public DangerLimits(
        long maxWholeFileBytes,
        long maxChunkBytes,
        long maxBodyBytes,
        long recordingChunkBytes = DefaultRecordingChunkBytes,
        long pluginMaxBytes = DefaultPluginMaxBytes)
    {
        MaxWholeFileBytes = ClampWholeFileBytes(maxWholeFileBytes);
        MaxChunkBytes = ClampChunkBytes(maxChunkBytes);
        MaxBodyBytes = ClampBodyBytes(maxBodyBytes);
        RecordingChunkBytes = ClampRecordingChunkBytes(recordingChunkBytes);
        PluginMaxBytes = ClampPluginMaxBytes(pluginMaxBytes);
    }

    public static int ClampWholeFileBytes(long value)
    {
        if (value <= 0) return DefaultMaxWholeFileBytes;
        if (value < MinMaxWholeFileBytes) return MinMaxWholeFileBytes;
        if (value > MaxMaxWholeFileBytes) return MaxMaxWholeFileBytes;
        return (int)value;
    }

    public static int ClampChunkBytes(long value)
    {
        if (value <= 0) return DefaultMaxChunkBytes;
        if (value < MinMaxChunkBytes) return MinMaxChunkBytes;
        if (value > MaxMaxChunkBytes) return MaxMaxChunkBytes;
        return (int)value;
    }

    public static int ClampBodyBytes(long value)
    {
        if (value <= 0) return DefaultMaxBodyBytes;
        if (value < MinMaxBodyBytes) return MinMaxBodyBytes;
        if (value > MaxMaxBodyBytes) return MaxMaxBodyBytes;
        return (int)value;
    }

    public static int ClampRecordingChunkBytes(long value)
    {
        if (value <= 0) return DefaultRecordingChunkBytes;
        if (value < MinRecordingChunkBytes) return MinRecordingChunkBytes;
        if (value > MaxRecordingChunkBytes) return MaxRecordingChunkBytes;
        return (int)value;
    }

    public static int ClampPluginMaxBytes(long value)
    {
        if (value <= 0) return DefaultPluginMaxBytes;
        if (value < MinPluginMaxBytes) return MinPluginMaxBytes;
        if (value > MaxPluginMaxBytes) return MaxPluginMaxBytes;
        return (int)value;
    }

    /// <summary>判断路径是否为允许使用 <c>danger_max_body_bytes</c> 的危险区大请求体上传端点。</summary>
    public static bool IsLargeBodyDangerPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string p = path!.Trim();
        return string.Equals(p, "/control/danger/files/write", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(p, "/control/danger/files/write_chunk", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(p, "/control/danger/plugins/upload_chunk", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 在不分配解码缓冲区的前提下，根据 base64 字符数与末尾 <c>=</c> 填充精确估算解码后的字节数。
    /// 忽略与 <see cref="Convert.FromBase64String(string)"/> 一致的 ASCII 空白（空格 / tab / CR / LF）。
    /// 对合法 base64 返回精确解码长度；对非 4 倍数长度返回保守上界估算，确保超大非法输入仍在解码前被 413 拒绝。
    /// </summary>
    public static long EstimateBase64DecodedBytes(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
            return 0L;

        string s = base64!;
        long nonWs = 0;
        char prev = '\0';
        char last = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                continue;
            nonWs++;
            prev = last;
            last = c;
        }

        if (nonWs == 0)
            return 0L;

        if ((nonWs & 3L) == 0)
        {
            long bytes = (nonWs >> 2) * 3L;
            if (last == '=')
            {
                bytes--;
                if (prev == '=')
                    bytes--;
            }
            return bytes < 0 ? 0L : bytes;
        }

        return (nonWs * 3L) / 4L;
    }

    /// <summary>
    /// 校验 HTTP 请求的 <c>Content-Length</c> / <c>Transfer-Encoding</c> 头：
    /// 拒绝 <c>Transfer-Encoding</c>、重复 <c>Content-Length</c>、非法/负数 <c>Content-Length</c>、
    /// 以及缺失 <c>Content-Length</c> 却携带请求体字节的请求，防止绕过请求体大小上限。
    /// 若 <c>Content-Length</c> 为纯数字但超出 <see cref="long.MaxValue"/>，返回 <c>true</c> 并置 <paramref name="contentLength"/>=<see cref="long.MaxValue"/>，
    /// 交由后续上限判定返回 413 <c>payload_too_large</c>。
    /// </summary>
    public static bool TryParseHttpContentLength(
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
            errorMessage = Localization.T(
                "不支持 Transfer-Encoding，请提供明确的 Content-Length",
                "Transfer-Encoding is not supported; provide an explicit Content-Length header");
            return false;
        }

        if (hasDuplicateContentLength)
        {
            errorMessage = Localization.T(
                "Content-Length 请求头重复，格式非法",
                "Duplicate Content-Length headers are invalid");
            return false;
        }

        if (rawContentLength == null)
        {
            if (trailingBytesInHeadBuffer > 0)
            {
                errorMessage = Localization.T(
                    "缺少 Content-Length 请求头",
                    "Missing Content-Length header");
                return false;
            }
            return true;
        }

        string trimmed = rawContentLength.Trim();
        if (trimmed.Length == 0 || !IsAllAsciiDigits(trimmed))
        {
            errorMessage = Localization.T(
                "请求头 Content-Length 无效",
                "Invalid Content-Length header");
            return false;
        }

        if (long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
        {
            contentLength = parsed;
            return true;
        }

        // 纯数字但超出 Int64 上限：视作极大值，走 413 payload_too_large（危险区写端点仍先过鉴权门控）
        contentLength = long.MaxValue;
        return true;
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
}
