// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class LogUsagePolicyTests : IDisposable
{
    public LogUsagePolicyTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    [Fact]
    public void Evaluate_AlwaysReturnsAllFiveCategoriesInOrder_AndExactBoundaryIsNotOver()
    {
        var limits = new LogUsageLimits(totalBytes: 1000, fileBytes: 500, fileCount: 10);
        var measurements = new Dictionary<string, LogCategoryMeasurement>
        {
            [LogUsagePolicy.CategoryControlAudit] = new LogCategoryMeasurement(LogUsagePolicy.CategoryControlAudit, 10, 1000, 500),
            [LogUsagePolicy.CategoryTerminalAudit] = new LogCategoryMeasurement(LogUsagePolicy.CategoryTerminalAudit, 1, 100, 100),
            [LogUsagePolicy.CategoryDangerAudit] = new LogCategoryMeasurement(LogUsagePolicy.CategoryDangerAudit, 1, 500, 500),
        };

        var report = LogUsagePolicy.Evaluate(measurements, limits);

        Assert.Equal("logs_size_warning", report.Code);
        Assert.Equal("warning", report.Level);
        Assert.False(report.Warning);
        Assert.Equal(5, report.Items.Count);
        Assert.Equal(
            new[] { "control_audit", "terminal_audit", "danger_audit", "sldataapi", "server" },
            report.Items.Select(i => i.Category).ToArray());

        foreach (var item in report.Items)
        {
            Assert.Empty(item.Reasons);
            Assert.Empty(item.Codes);
            Assert.Equal("", item.Code);
            Assert.Equal("", item.Message);
            Assert.Equal(1000L, item.LimitBytes);
            Assert.Equal(500L, item.LimitFileBytes);
            Assert.Equal(10, item.LimitCount);
        }
    }

    [Fact]
    public void Evaluate_TriggersEachThresholdReasonAndCode_WithLocalizedMessage()
    {
        var limits = new LogUsageLimits(totalBytes: 1000, fileBytes: 500, fileCount: 10);
        var measurements = new Dictionary<string, LogCategoryMeasurement>
        {
            [LogUsagePolicy.CategoryControlAudit] = new LogCategoryMeasurement(LogUsagePolicy.CategoryControlAudit, 1, 1001, 500),
            [LogUsagePolicy.CategoryTerminalAudit] = new LogCategoryMeasurement(LogUsagePolicy.CategoryTerminalAudit, 11, 500, 100),
            [LogUsagePolicy.CategoryDangerAudit] = new LogCategoryMeasurement(LogUsagePolicy.CategoryDangerAudit, 1, 1200, 600),
            [LogUsagePolicy.CategorySlDataApi] = new LogCategoryMeasurement(LogUsagePolicy.CategorySlDataApi, 1, 501, 501),
            [LogUsagePolicy.CategoryServer] = new LogCategoryMeasurement(LogUsagePolicy.CategoryServer, 12, 2000, 800),
        };

        Localization.SetLanguage("zh-CN");
        var zhReport = LogUsagePolicy.Evaluate(measurements, limits);
        Assert.True(zhReport.Warning);

        // control_audit: 仅 totalBytes > 1000
        var c = zhReport.Items[0];
        Assert.Equal(new[] { "too_large" }, c.Reasons);
        Assert.Equal(new[] { "logs_too_large" }, c.Codes);
        Assert.Equal("logs_too_large", c.Code);
        Assert.Contains("control_audit", c.Message);

        // terminal_audit: 仅 fileCount > 10
        var t = zhReport.Items[1];
        Assert.Equal(new[] { "too_many_files" }, t.Reasons);
        Assert.Equal(new[] { "logs_too_many_files" }, t.Codes);
        Assert.Equal("logs_too_many_files", t.Code);

        // danger_audit: totalBytes > 1000 且 largestFileBytes > 500
        var d = zhReport.Items[2];
        Assert.Equal("danger_audit", d.Category);
        Assert.Equal(new[] { "too_large", "file_too_large" }, d.Reasons);
        Assert.Equal(new[] { "logs_too_large", "logs_file_too_large" }, d.Codes);
        Assert.Equal("logs_too_large", d.Code);

        // sldataapi: 仅 largestFileBytes > 500
        var s = zhReport.Items[3];
        Assert.Equal(new[] { "file_too_large" }, s.Reasons);
        Assert.Equal(new[] { "logs_file_too_large" }, s.Codes);
        Assert.Equal("logs_file_too_large", s.Code);

        // server: 三项同时超限
        var srv = zhReport.Items[4];
        Assert.Equal(new[] { "too_large", "too_many_files", "file_too_large" }, srv.Reasons);
        Assert.Equal(new[] { "logs_too_large", "logs_too_many_files", "logs_file_too_large" }, srv.Codes);
        Assert.Equal("logs_too_large", srv.Code);

        // 切到英文，code 保持稳定、message 本地化
        Localization.SetLanguage("en");
        var enReport = LogUsagePolicy.Evaluate(measurements, limits);
        Assert.Equal("logs_size_warning", enReport.Code);
        Assert.Equal(zhReport.Items[4].Codes, enReport.Items[4].Codes);
        Assert.Contains("exceeds limit", enReport.Items[4].Message);

        JObject data = enReport.ToDataJObject();
        Assert.Equal("logs_size_warning", (string?)data["code"]);
        Assert.True((bool)data["warning"]!);
        Assert.Equal("warning", (string?)data["level"]);
        Assert.Equal(5, ((JArray)data["items"]!).Count);
    }

    [Fact]
    public void TransitionTracker_DetectsFalseToTrue_ReasonChange_TrueToFalse_AndSuppressesUnchanged()
    {
        var limits = new LogUsageLimits(totalBytes: 100, fileBytes: 50, fileCount: 2);
        var tracker = new LogUsageTransitionTracker();

        LogUsageStatusReport Make(int serverFiles, long serverTotal, long serverLargest) =>
            LogUsagePolicy.Evaluate(new Dictionary<string, LogCategoryMeasurement>
            {
                [LogUsagePolicy.CategoryServer] = new LogCategoryMeasurement(LogUsagePolicy.CategoryServer, serverFiles, serverTotal, serverLargest),
            }, limits);

        // false -> false: 不推送
        Assert.False(tracker.Update(Make(1, 50, 50)));

        // false -> true (too_large): 推送
        var warn1 = Make(1, 150, 50);
        Assert.True(warn1.Warning);
        Assert.True(tracker.Update(warn1));

        // true -> true 但 reason 集合不变（仅字节数变化）: 不推送
        var warn1MoreBytes = Make(2, 200, 50);
        Assert.True(warn1MoreBytes.Warning);
        Assert.False(tracker.Update(warn1MoreBytes));

        // true -> true 且 reason 集合变化（新增 too_many_files）: 推送
        var warn2 = Make(3, 200, 50);
        Assert.True(warn2.Warning);
        Assert.True(tracker.Update(warn2));

        // 同样状态再次扫描: 不推送
        Assert.False(tracker.Update(Make(4, 250, 50)));

        // true -> false（清理后恢复正常）: 必须推送且仍带 code logs_size_warning
        var backToClean = Make(1, 20, 20);
        Assert.False(backToClean.Warning);
        Assert.Equal("logs_size_warning", backToClean.Code);
        Assert.True(tracker.Update(backToClean));

        // false -> false: 不再推送
        Assert.False(tracker.Update(Make(1, 30, 30)));
    }

    [Fact]
    public void MeasureDirectories_DeduplicatesOverlappingPathsAndRespectsExclusions()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sld_log_usage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string a = Path.Combine(dir, "a.log");
            string b = Path.Combine(dir, "b.log");
            string controlAudit = Path.Combine(dir, "control_log.json");
            string termAudit = Path.Combine(dir, "terminal-audit.log");
            string dangerAudit = Path.Combine(dir, "danger-audit.log");
            File.WriteAllBytes(a, new byte[120]);
            File.WriteAllBytes(b, new byte[300]);
            File.WriteAllBytes(controlAudit, new byte[450]);
            File.WriteAllBytes(termAudit, new byte[999]);
            File.WriteAllBytes(dangerAudit, new byte[777]);

            // 传入重复目录路径，不得重复计入；排除全部三类审计文件（control/terminal/danger），避免 sldataapi 重复计数
            var m = LogUsagePolicy.MeasureDirectories(
                LogUsagePolicy.CategorySlDataApi,
                new[] { dir, dir + Path.DirectorySeparatorChar },
                excludeFiles: new[] { controlAudit, termAudit, dangerAudit },
                fileFilter: f => string.Equals(Path.GetExtension(f), ".log", StringComparison.OrdinalIgnoreCase));

            Assert.Equal(2, m.FileCount);
            Assert.Equal(420L, m.TotalBytes);
            Assert.Equal(300L, m.LargestFileBytes);

            var dangerM = LogUsagePolicy.MeasureFiles(LogUsagePolicy.CategoryDangerAudit, new[] { dangerAudit });
            Assert.Equal(1, dangerM.FileCount);
            Assert.Equal(777L, dangerM.TotalBytes);
            Assert.Equal(777L, dangerM.LargestFileBytes);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
