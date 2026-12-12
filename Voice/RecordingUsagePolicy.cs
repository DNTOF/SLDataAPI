// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Voice;

/// <summary>录音目录磁盘占用原始测量值（递归统计所有文件）。</summary>
public readonly struct RecordingUsageMeasurement
{
    public long TotalBytes { get; }
    public int FileCount { get; }

    public RecordingUsageMeasurement(long totalBytes, int fileCount)
    {
        TotalBytes = Math.Max(0L, totalBytes);
        FileCount = Math.Max(0, fileCount);
    }
}

/// <summary>录音目录总大小告警评估状态（供日志输出与 WS <c>recordings.size_warning</c> 事件共用）。</summary>
public sealed class RecordingUsageStatus
{
    public long TotalBytes { get; }
    public long WarnTotalBytes { get; }
    public int FileCount { get; }
    public bool Exceeded { get; }

    public RecordingUsageStatus(long totalBytes, long warnTotalBytes, int fileCount, bool exceeded)
    {
        TotalBytes = Math.Max(0L, totalBytes);
        WarnTotalBytes = Math.Max(0L, warnTotalBytes);
        FileCount = Math.Max(0, fileCount);
        Exceeded = exceeded;
    }

    public JObject ToWsEventPayload() => new JObject
    {
        ["total_bytes"] = TotalBytes,
        ["warn_total_bytes"] = WarnTotalBytes,
        ["file_count"] = FileCount,
        ["exceeded"] = Exceeded,
    };
}

/// <summary>录音目录总大小告警状态跃迁。</summary>
public enum RecordingUsageTransition
{
    /// <summary>状态未变化（无需重复告警或推送）。</summary>
    None = 0,
    /// <summary>由未超限跃迁至超限（total_bytes >= warn_total_bytes）：输出一次 WARN 并推送事件。</summary>
    Exceeded = 1,
    /// <summary>由超限回落至未超限（或告警已关闭）：输出一次 INFO 并推送恢复事件。</summary>
    Recovered = 2,
}

/// <summary>
/// 录音目录总大小扫描与阈值评估纯逻辑（无 Unity / LabAPI 依赖，可供单元测试直接链接）。
/// </summary>
public static class RecordingUsagePolicy
{
    public const long DefaultWarnTotalBytes = 2147483648L; // 2 GiB
    public const string WsEventName = "recordings.size_warning";

    /// <summary>规整告警阈值：0 或负数视为 0（关闭告警）。</summary>
    public static long NormalizeThreshold(long configuredBytes) =>
        configuredBytes <= 0 ? 0L : configuredBytes;

    /// <summary>
    /// 递归扫描录音目录中全部文件的总字节数与文件数。
    /// 使用显式目录栈遍历，单个子目录或文件发生 IO / 权限异常时容错跳过，不中断其余文件统计。
    /// </summary>
    public static RecordingUsageMeasurement ScanDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return new RecordingUsageMeasurement(0L, 0);

        string root;
        try
        {
            root = Path.GetFullPath(directoryPath!.Trim());
            if (!Directory.Exists(root))
                return new RecordingUsageMeasurement(0L, 0);
        }
        catch
        {
            return new RecordingUsageMeasurement(0L, 0);
        }

        StringComparer cmp = Path.DirectorySeparatorChar == '\\'
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var visitedDirs = new HashSet<string>(cmp);
        var stack = new Stack<string>();
        stack.Push(root);
        visitedDirs.Add(root);

        long totalBytes = 0L;
        int fileCount = 0;

        while (stack.Count > 0)
        {
            string currentDir = stack.Pop();

            IEnumerable<string>? files = null;
            try { files = Directory.EnumerateFiles(currentDir); }
            catch { /* 跳过无权限或已删除子目录 */ }

            if (files != null)
            {
                try
                {
                    foreach (string file in files)
                    {
                        try
                        {
                            var fi = new FileInfo(file);
                            if (!fi.Exists)
                                continue;
                            totalBytes += Math.Max(0L, fi.Length);
                            fileCount++;
                        }
                        catch
                        {
                            // 单个文件不可读或竞态删除时忽略
                        }
                    }
                }
                catch
                {
                    // 枚举中途 IO 异常容错
                }
            }

            IEnumerable<string>? subDirs = null;
            try { subDirs = Directory.EnumerateDirectories(currentDir); }
            catch { /* 跳过无权限或已删除子目录 */ }

            if (subDirs != null)
            {
                try
                {
                    foreach (string sub in subDirs)
                    {
                        try
                        {
                            string fullSub = Path.GetFullPath(sub);
                            if (visitedDirs.Add(fullSub))
                                stack.Push(fullSub);
                        }
                        catch
                        {
                            // 跳过非法路径
                        }
                    }
                }
                catch
                {
                    // 枚举中途 IO 异常容错
                }
            }
        }

        return new RecordingUsageMeasurement(totalBytes, fileCount);
    }

    /// <summary>格式化字节数为可读文本（用于控制台日志）。</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        const double kib = 1024.0;
        const double mib = kib * 1024.0;
        const double gib = mib * 1024.0;

        if (bytes >= gib)
            return string.Format(CultureInfo.InvariantCulture, "{0:F2} GiB", bytes / gib);
        if (bytes >= mib)
            return string.Format(CultureInfo.InvariantCulture, "{0:F2} MiB", bytes / mib);
        if (bytes >= kib)
            return string.Format(CultureInfo.InvariantCulture, "{0:F2} KiB", bytes / kib);
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}

/// <summary>
/// 录音目录总大小告警状态跃迁追踪器（纯逻辑，线程安全）：
///   - <c>warn_total_bytes &lt;= 0</c> 时视为禁用（<c>exceeded = false</c>）；
///   - <c>total_bytes &gt;= warn_total_bytes</c> 时判定超限，仅在未超限 → 超限时返回 <see cref="RecordingUsageTransition.Exceeded"/>；
///   - 回落至阈值以下（或禁用）时返回 <see cref="RecordingUsageTransition.Recovered"/>；
///   - 再次超限时重新返回 <see cref="RecordingUsageTransition.Exceeded"/>。
/// </summary>
public sealed class RecordingUsageTracker
{
    private readonly object _gate = new object();
    private bool _exceeded;

    public bool IsExceeded
    {
        get
        {
            lock (_gate)
                return _exceeded;
        }
    }

    public RecordingUsageTransition Update(
        RecordingUsageMeasurement measurement,
        long configuredWarnTotalBytes,
        out RecordingUsageStatus status)
    {
        long threshold = RecordingUsagePolicy.NormalizeThreshold(configuredWarnTotalBytes);
        bool nowExceeded = threshold > 0L && measurement.TotalBytes >= threshold;
        status = new RecordingUsageStatus(measurement.TotalBytes, threshold, measurement.FileCount, nowExceeded);

        lock (_gate)
        {
            if (!_exceeded && nowExceeded)
            {
                _exceeded = true;
                return RecordingUsageTransition.Exceeded;
            }
            if (_exceeded && !nowExceeded)
            {
                _exceeded = false;
                return RecordingUsageTransition.Recovered;
            }
            return RecordingUsageTransition.None;
        }
    }

    public void Reset()
    {
        lock (_gate)
            _exceeded = false;
    }
}
