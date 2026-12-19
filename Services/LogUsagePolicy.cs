// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>
/// 危险区审计日志写入健康状态快照（纯值类型，不含任何错误文本以避免泄露路径信息）。
/// </summary>
public readonly struct DangerAuditHealthSnapshot
{
    public static DangerAuditHealthSnapshot Healthy => default;

    public bool Active { get; }
    public int FailureCount { get; }
    public long TotalFailures { get; }
    public DateTime? LastFailureUtc { get; }
    public DateTime? LastSuccessUtc { get; }

    public DangerAuditHealthSnapshot(
        bool active,
        int failureCount,
        long totalFailures,
        DateTime? lastFailureUtc,
        DateTime? lastSuccessUtc)
    {
        Active = active;
        FailureCount = active ? Math.Max(0, failureCount) : 0;
        TotalFailures = Math.Max(0L, totalFailures);
        LastFailureUtc = lastFailureUtc;
        LastSuccessUtc = lastSuccessUtc;
    }
}

/// <summary>单个日志分类的原始磁盘测量值。</summary>
public readonly struct LogCategoryMeasurement
{
    public string Category { get; }
    public int FileCount { get; }
    public long TotalBytes { get; }
    public long LargestFileBytes { get; }

    public LogCategoryMeasurement(string category, int fileCount, long totalBytes, long largestFileBytes)
    {
        Category = category ?? "";
        FileCount = Math.Max(0, fileCount);
        TotalBytes = Math.Max(0L, totalBytes);
        LargestFileBytes = Math.Max(0L, largestFileBytes);
    }
}

/// <summary>每分类的日志空间告警阈值配置。</summary>
public readonly struct LogUsageLimits
{
    public long TotalBytes { get; }
    public long FileBytes { get; }
    public int FileCount { get; }

    public LogUsageLimits(long totalBytes, long fileBytes, int fileCount)
    {
        TotalBytes = totalBytes;
        FileBytes = fileBytes;
        FileCount = fileCount;
    }

    public static LogUsageLimits Default => new LogUsageLimits(
        LogUsagePolicy.DefaultWarnTotalBytes,
        LogUsagePolicy.DefaultWarnFileBytes,
        LogUsagePolicy.DefaultWarnFileCount);
}

/// <summary>单个日志分类的评估结果项。</summary>
public sealed class LogCategoryStatusItem
{
    public string Category { get; }
    public int FileCount { get; }
    public long TotalBytes { get; }
    public long LargestFileBytes { get; }
    public IReadOnlyList<string> Reasons { get; }
    public IReadOnlyList<string> Codes { get; }
    public string Code { get; }
    public long LimitBytes { get; }
    public long LimitFileBytes { get; }
    public int LimitCount { get; }
    public string Message { get; }
    public DangerAuditHealthSnapshot? WriteFailure { get; }

    public LogCategoryStatusItem(
        string category,
        int fileCount,
        long totalBytes,
        long largestFileBytes,
        IReadOnlyList<string> reasons,
        IReadOnlyList<string> codes,
        long limitBytes,
        long limitFileBytes,
        int limitCount,
        string message,
        DangerAuditHealthSnapshot? writeFailure = null)
    {
        Category = category;
        FileCount = fileCount;
        TotalBytes = totalBytes;
        LargestFileBytes = largestFileBytes;
        Reasons = reasons;
        Codes = codes;
        Code = codes.Count > 0 ? codes[0] : "";
        LimitBytes = limitBytes;
        LimitFileBytes = limitFileBytes;
        LimitCount = limitCount;
        Message = message ?? "";
        WriteFailure = writeFailure;
    }

    public JObject ToJObject()
    {
        var obj = new JObject
        {
            ["category"] = Category,
            ["file_count"] = FileCount,
            ["total_bytes"] = TotalBytes,
            ["largest_file_bytes"] = LargestFileBytes,
            ["reasons"] = new JArray(Reasons),
            ["codes"] = new JArray(Codes),
            ["code"] = Code,
            ["limit_bytes"] = LimitBytes,
            ["limit_file_bytes"] = LimitFileBytes,
            ["limit_count"] = LimitCount,
            ["message"] = Message,
        };

        if (WriteFailure.HasValue)
        {
            var wf = WriteFailure.Value;
            obj["write_failure"] = new JObject
            {
                ["active"] = wf.Active,
                ["failure_count"] = wf.FailureCount,
                ["total_failures"] = wf.TotalFailures,
                ["last_failure_utc"] = wf.LastFailureUtc.HasValue
                    ? new JValue(wf.LastFailureUtc.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture))
                    : JValue.CreateNull(),
            };
        }

        return obj;
    }
}

/// <summary>五分类日志空间使用状态汇总（同时用于 HTTP /control/logs/status 与 WS logs.size_warning 事件）。</summary>
public sealed class LogUsageStatusReport
{
    public string Code { get; } = LogUsagePolicy.CodeLogsSizeWarning;
    public bool Warning { get; }
    public string Level { get; } = LogUsagePolicy.LevelWarning;
    public IReadOnlyList<LogCategoryStatusItem> Items { get; }

    public LogUsageStatusReport(IReadOnlyList<LogCategoryStatusItem> items)
    {
        Items = items;
        Warning = items.Any(i => i.Reasons.Count > 0);
    }

    public JObject ToDataJObject()
    {
        var arr = new JArray();
        foreach (var item in Items)
            arr.Add(item.ToJObject());

        return new JObject
        {
            ["code"] = Code,
            ["warning"] = Warning,
            ["level"] = Level,
            ["items"] = arr,
        };
    }

    /// <summary>生成仅由 warning 标志与各分类 reason 集合构成的状态签名，用于判断 WS 推送状态变化。</summary>
    public string ComputeStateSignature()
    {
        var parts = new List<string>(Items.Count + 1)
        {
            Warning ? "1" : "0",
        };
        foreach (var item in Items)
        {
            string reasonsKey = string.Join(",", item.Reasons.OrderBy(r => r, StringComparer.Ordinal));
            parts.Add(item.Category + ":" + reasonsKey);
        }
        return string.Join("|", parts);
    }
}

/// <summary>
/// 日志空间使用评估、文件统计与状态跃迁检测（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 契约：
///   - 固定包含 5 个分类（按序）：<c>control_audit</c>、<c>terminal_audit</c>、<c>danger_audit</c>、<c>sldataapi</c>、<c>server</c>；
///   - 阈值严格大于（<c>&gt;</c>）才触发告警，等于阈值（<c>==</c>）不算超限；
///   - 稳定机器码：<c>logs_size_warning</c>、<c>logs_too_large</c>、<c>logs_too_many_files</c>、<c>logs_file_too_large</c>、<c>danger_audit_write_failed</c>；
///   - <c>danger_audit</c> 分类始终携带 <c>write_failure</c> 对象，写失败激活时追加 <c>write_failed</c> / <c>danger_audit_write_failed</c>；
///   - <c>message</c> 仅作本地化兜底（无告警原因时为空串），机器码为稳定契约。
/// </summary>
public static class LogUsagePolicy
{
    public const string WsEventName = "logs.size_warning";
    public const string LevelWarning = "warning";

    public const string CodeLogsSizeWarning = Localization.CodeLogsSizeWarning;
    public const string CodeLogsTooLarge = Localization.CodeLogsTooLarge;
    public const string CodeLogsTooManyFiles = Localization.CodeLogsTooManyFiles;
    public const string CodeLogsFileTooLarge = Localization.CodeLogsFileTooLarge;
    public const string CodeDangerAuditWriteFailed = Localization.CodeDangerAuditWriteFailed;

    public const string ReasonTooLarge = "too_large";
    public const string ReasonTooManyFiles = "too_many_files";
    public const string ReasonFileTooLarge = "file_too_large";
    public const string ReasonWriteFailed = "write_failed";

    public const string CategoryControlAudit = "control_audit";
    public const string CategoryTerminalAudit = "terminal_audit";
    public const string CategoryDangerAudit = "danger_audit";
    public const string CategorySlDataApi = "sldataapi";
    public const string CategoryServer = "server";

    public const long DefaultWarnTotalBytes = 1073741824L; // 1 GiB
    public const long DefaultWarnFileBytes = 104857600L;   // 100 MiB
    public const int DefaultWarnFileCount = 1000;

    public static readonly IReadOnlyList<string> AllCategories = new[]
    {
        CategoryControlAudit,
        CategoryTerminalAudit,
        CategoryDangerAudit,
        CategorySlDataApi,
        CategoryServer,
    };

    /// <summary>按固定五分类顺序评估日志占用与危险区审计写健康状态（缺失分类自动补零）。</summary>
    public static LogUsageStatusReport Evaluate(
        IReadOnlyDictionary<string, LogCategoryMeasurement>? measurements,
        LogUsageLimits limits,
        DangerAuditHealthSnapshot? health = null)
    {
        var items = new List<LogCategoryStatusItem>(AllCategories.Count);
        foreach (string cat in AllCategories)
        {
            LogCategoryMeasurement m = measurements != null && measurements.TryGetValue(cat, out var found)
                ? found
                : new LogCategoryMeasurement(cat, 0, 0, 0);
            DangerAuditHealthSnapshot? catHealth = string.Equals(cat, CategoryDangerAudit, StringComparison.Ordinal)
                ? (health ?? DangerAuditHealthSnapshot.Healthy)
                : (DangerAuditHealthSnapshot?)null;
            items.Add(EvaluateCategory(m, limits, catHealth));
        }

        return new LogUsageStatusReport(items);
    }

    /// <summary>评估单个分类：严格大于阈值才记录对应 reason 与 code，等于阈值不触发；danger_audit 额外携带写失败健康状态。</summary>
    public static LogCategoryStatusItem EvaluateCategory(
        LogCategoryMeasurement m,
        LogUsageLimits limits,
        DangerAuditHealthSnapshot? dangerAuditHealth = null)
    {
        var reasons = new List<string>(4);
        var codes = new List<string>(4);
        var descParts = new List<string>(4);

        if (limits.TotalBytes > 0 && m.TotalBytes > limits.TotalBytes)
        {
            reasons.Add(ReasonTooLarge);
            codes.Add(CodeLogsTooLarge);
            descParts.Add(Localization.B(77));
        }

        if (limits.FileCount > 0 && m.FileCount > limits.FileCount)
        {
            reasons.Add(ReasonTooManyFiles);
            codes.Add(CodeLogsTooManyFiles);
            descParts.Add(Localization.B(78));
        }

        if (limits.FileBytes > 0 && m.LargestFileBytes > limits.FileBytes)
        {
            reasons.Add(ReasonFileTooLarge);
            codes.Add(CodeLogsFileTooLarge);
            descParts.Add(Localization.B(79));
        }

        DangerAuditHealthSnapshot? writeFailure = null;
        if (string.Equals(m.Category, CategoryDangerAudit, StringComparison.Ordinal))
        {
            DangerAuditHealthSnapshot h = dangerAuditHealth ?? DangerAuditHealthSnapshot.Healthy;
            writeFailure = h;
            if (h.Active)
            {
                reasons.Add(ReasonWriteFailed);
                codes.Add(CodeDangerAuditWriteFailed);
                string lastText = h.LastFailureUtc.HasValue
                    ? h.LastFailureUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    : "-";
                descParts.Add(Localization.BF(80,
                    h.FailureCount,
                    lastText));
            }
        }

        string message = reasons.Count == 0
            ? ""
            : Localization.BF(81,
                m.Category,
                string.Join("; ", descParts));

        return new LogCategoryStatusItem(
            m.Category,
            m.FileCount,
            m.TotalBytes,
            m.LargestFileBytes,
            reasons,
            codes,
            limits.TotalBytes,
            limits.FileBytes,
            limits.FileCount,
            message,
            writeFailure);
    }

    /// <summary>统计指定文件列表的占用（按规范路径去重，跳过不存在或不可读文件）。</summary>
    public static LogCategoryMeasurement MeasureFiles(string category, IEnumerable<string>? filePaths)
    {
        if (filePaths == null)
            return new LogCategoryMeasurement(category, 0, 0, 0);

        StringComparer cmp = Path.DirectorySeparatorChar == '\\'
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var seen = new HashSet<string>(cmp);

        int count = 0;
        long total = 0;
        long largest = 0;

        foreach (string raw in filePaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            string full;
            try { full = Path.GetFullPath(raw.Trim()); }
            catch { continue; }

            if (!seen.Add(full))
                continue;

            try
            {
                if (!File.Exists(full))
                    continue;
                long len = new FileInfo(full).Length;
                count++;
                total += len;
                if (len > largest)
                    largest = len;
            }
            catch
            {
                // 单个文件不可读或已消失忽略
            }
        }

        return new LogCategoryMeasurement(category, count, total, largest);
    }

    /// <summary>统计多个目录内的文件占用（按规范路径去重，可选排除路径与文件名过滤）。</summary>
    public static LogCategoryMeasurement MeasureDirectories(
        string category,
        IEnumerable<string>? directories,
        IEnumerable<string>? excludeFiles = null,
        Func<string, bool>? fileFilter = null)
    {
        if (directories == null)
            return new LogCategoryMeasurement(category, 0, 0, 0);

        StringComparer cmp = Path.DirectorySeparatorChar == '\\'
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var excluded = new HashSet<string>(cmp);
        if (excludeFiles != null)
        {
            foreach (string raw in excludeFiles)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try { excluded.Add(Path.GetFullPath(raw.Trim())); } catch { }
            }
        }

        var seenDirs = new HashSet<string>(cmp);
        var files = new List<string>();

        foreach (string rawDir in directories)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
                continue;
            string fullDir;
            try { fullDir = Path.GetFullPath(rawDir.Trim()); }
            catch { continue; }

            if (!seenDirs.Add(fullDir) || !Directory.Exists(fullDir))
                continue;

            try
            {
                foreach (string f in Directory.EnumerateFiles(fullDir))
                {
                    string fullFile;
                    try { fullFile = Path.GetFullPath(f); }
                    catch { continue; }

                    if (excluded.Contains(fullFile))
                        continue;
                    if (fileFilter != null && !fileFilter(fullFile))
                        continue;
                    files.Add(fullFile);
                }
            }
            catch
            {
                // 无权限等跳过该目录
            }
        }

        return MeasureFiles(category, files);
    }
}

/// <summary>
/// 日志空间告警状态跃迁追踪器（纯逻辑，线程安全）：
/// 仅当状态签名（warning 标志 + 各分类 reason 集合）发生变化时报告需要推送（含 false→true、reason 集合变化、true→false）。
/// 状态未变时不重复推送。
/// </summary>
public sealed class LogUsageTransitionTracker
{
    private readonly object _gate = new object();
    private string _lastSignature;

    public LogUsageTransitionTracker()
    {
        // 默认初始基线：warning=false，五分类均无 reason
        _lastSignature = LogUsagePolicy.Evaluate(null, LogUsageLimits.Default).ComputeStateSignature();
    }

    /// <summary>写入启动基线状态（不触发推送）。</summary>
    public void Seed(LogUsageStatusReport report)
    {
        if (report == null) throw new ArgumentNullException(nameof(report));
        lock (_gate)
            _lastSignature = report.ComputeStateSignature();
    }

    /// <summary>更新状态；若状态较上次发生变化（含回落到 warning:false），返回 true 表示应当推送 WS 事件。</summary>
    public bool Update(LogUsageStatusReport report)
    {
        if (report == null) throw new ArgumentNullException(nameof(report));
        string next = report.ComputeStateSignature();
        lock (_gate)
        {
            if (string.Equals(_lastSignature, next, StringComparison.Ordinal))
                return false;
            _lastSignature = next;
            return true;
        }
    }
}
