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

    [Fact]
    public void Evaluate_DangerAuditAlwaysHasWriteFailureField_AndOtherCategoriesDoNot()
    {
        var limits = new LogUsageLimits(totalBytes: 1000, fileBytes: 500, fileCount: 10);
        var report = LogUsagePolicy.Evaluate(null, limits);
        Assert.False(report.Warning);

        JObject data = report.ToDataJObject();
        var items = (JArray)data["items"]!;
        Assert.Equal(5, items.Count);

        for (int i = 0; i < items.Count; i++)
        {
            var item = (JObject)items[i];
            string cat = (string)item["category"]!;
            if (cat == LogUsagePolicy.CategoryDangerAudit)
            {
                var wf = item["write_failure"] as JObject;
                Assert.NotNull(wf);
                Assert.False(wf!["active"]!.Value<bool>());
                Assert.Equal(0, wf["failure_count"]!.Value<int>());
                Assert.Equal(0L, wf["total_failures"]!.Value<long>());
                Assert.Equal(JTokenType.Null, wf["last_failure_utc"]!.Type);
            }
            else
            {
                Assert.Null(item["write_failure"]);
            }
        }
    }

    [Fact]
    public void Evaluate_DangerAuditWriteFailure_AddsReasonCodeLocalizedMessageAndWriteFailureJson()
    {
        var limits = new LogUsageLimits(totalBytes: 1000, fileBytes: 500, fileCount: 10);
        var lastFailUtc = new DateTime(2026, 12, 5, 14, 25, 36, DateTimeKind.Utc);
        var activeHealth = new DangerAuditHealthSnapshot(
            active: true,
            failureCount: 3,
            totalFailures: 7,
            lastFailureUtc: lastFailUtc,
            lastSuccessUtc: lastFailUtc.AddMinutes(-5));

        // 场景 A：体积未超限，仅写失败激活 -> warning=true，code=danger_audit_write_failed
        Localization.SetLanguage("zh-CN");
        var zhOnlyFail = LogUsagePolicy.Evaluate(null, limits, activeHealth);
        Assert.True(zhOnlyFail.Warning);
        var zhDanger = zhOnlyFail.Items.Single(i => i.Category == LogUsagePolicy.CategoryDangerAudit);
        Assert.Equal(new[] { "write_failed" }, zhDanger.Reasons);
        Assert.Equal(new[] { "danger_audit_write_failed" }, zhDanger.Codes);
        Assert.Equal("danger_audit_write_failed", zhDanger.Code);
        Assert.Contains("危险区审计日志写入失败", zhDanger.Message);
        Assert.Contains("3", zhDanger.Message);
        Assert.Contains("2026-12-05 14:25:36", zhDanger.Message);
        Assert.Contains("危险操作仍继续执行", zhDanger.Message);

        Localization.SetLanguage("en");
        var enOnlyFail = LogUsagePolicy.Evaluate(null, limits, activeHealth);
        Assert.True(enOnlyFail.Warning);
        var enDanger = enOnlyFail.Items.Single(i => i.Category == LogUsagePolicy.CategoryDangerAudit);
        Assert.Equal(new[] { "write_failed" }, enDanger.Reasons);
        Assert.Equal(new[] { "danger_audit_write_failed" }, enDanger.Codes);
        Assert.Equal("danger_audit_write_failed", enDanger.Code);
        Assert.Contains("danger audit log write failed", enDanger.Message);
        Assert.Contains("3 consecutive", enDanger.Message);
        Assert.Contains("2026-12-05 14:25:36", enDanger.Message);
        Assert.Contains("danger operations continue", enDanger.Message);

        JObject enDangerJson = enDanger.ToJObject();
        var wfJson = (JObject)enDangerJson["write_failure"]!;
        Assert.True(wfJson["active"]!.Value<bool>());
        Assert.Equal(3, wfJson["failure_count"]!.Value<int>());
        Assert.Equal(7L, wfJson["total_failures"]!.Value<long>());
        Assert.Equal(lastFailUtc.ToString("o"), wfJson["last_failure_utc"]!.Value<string>());

        // 场景 B：同时存在体积超限与写失败 -> write_failed 排在体积原因之后，code 保持首个 code
        var overMeasurements = new Dictionary<string, LogCategoryMeasurement>
        {
            [LogUsagePolicy.CategoryDangerAudit] = new LogCategoryMeasurement(LogUsagePolicy.CategoryDangerAudit, 1, 2000, 600),
        };
        var combined = LogUsagePolicy.Evaluate(overMeasurements, limits, activeHealth);
        var combDanger = combined.Items.Single(i => i.Category == LogUsagePolicy.CategoryDangerAudit);
        Assert.Equal(new[] { "too_large", "file_too_large", "write_failed" }, combDanger.Reasons);
        Assert.Equal(new[] { "logs_too_large", "logs_file_too_large", "danger_audit_write_failed" }, combDanger.Codes);
        Assert.Equal("logs_too_large", combDanger.Code);

        // 场景 C：故障清除后，warning 回到 false，write_failure 保留 total_failures 与 last_failure_utc
        var clearedHealth = new DangerAuditHealthSnapshot(
            active: false,
            failureCount: 0,
            totalFailures: 7,
            lastFailureUtc: lastFailUtc,
            lastSuccessUtc: lastFailUtc.AddMinutes(1));
        var cleared = LogUsagePolicy.Evaluate(null, limits, clearedHealth);
        Assert.False(cleared.Warning);
        var clearedDanger = cleared.Items.Single(i => i.Category == LogUsagePolicy.CategoryDangerAudit);
        Assert.Empty(clearedDanger.Reasons);
        Assert.Empty(clearedDanger.Codes);
        Assert.Equal("", clearedDanger.Code);
        Assert.Equal("", clearedDanger.Message);
        var clearedWf = (JObject)clearedDanger.ToJObject()["write_failure"]!;
        Assert.False(clearedWf["active"]!.Value<bool>());
        Assert.Equal(0, clearedWf["failure_count"]!.Value<int>());
        Assert.Equal(7L, clearedWf["total_failures"]!.Value<long>());
        Assert.Equal(lastFailUtc.ToString("o"), clearedWf["last_failure_utc"]!.Value<string>());
    }

    [Fact]
    public void TransitionTracker_DangerAuditWriteFailure_PushesOnFailureAndRecovery_NotRepeatedFailure()
    {
        var limits = new LogUsageLimits(totalBytes: 1000, fileBytes: 500, fileCount: 10);
        var tracker = new LogUsageTransitionTracker();
        var health = new DangerAuditHealth();
        var t0 = new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc);

        // 初始健康态：不推送
        Assert.False(tracker.Update(LogUsagePolicy.Evaluate(null, limits, health.Snapshot())));

        // 首次失败：签名变化 -> 推送
        Assert.True(health.RecordFailure(t0));
        var r1 = LogUsagePolicy.Evaluate(null, limits, health.Snapshot());
        Assert.True(r1.Warning);
        Assert.True(tracker.Update(r1));

        // 连续第二次失败：failure_count 递增但 reasons 未变 -> 不重复推送
        Assert.False(health.RecordFailure(t0.AddSeconds(5)));
        var r2 = LogUsagePolicy.Evaluate(null, limits, health.Snapshot());
        Assert.True(r2.Warning);
        Assert.False(tracker.Update(r2));

        // 恢复：签名变化 -> 推送回落事件
        Assert.True(health.RecordSuccess(t0.AddSeconds(10)));
        var r3 = LogUsagePolicy.Evaluate(null, limits, health.Snapshot());
        Assert.False(r3.Warning);
        Assert.True(tracker.Update(r3));

        // 持续健康：不再推送
        Assert.False(tracker.Update(LogUsagePolicy.Evaluate(null, limits, health.Snapshot())));
    }
}
