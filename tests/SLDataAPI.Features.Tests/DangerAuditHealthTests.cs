// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class DangerAuditHealthTests : IDisposable
{
    private readonly string _tempDir;

    public DangerAuditHealthTests()
    {
        Localization.SetLanguage("zh-CN");
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_danger_health_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Health_Transitions_CountsAndKeepsTotalsAfterRecovery()
    {
        var health = new DangerAuditHealth();
        var t0 = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

        // 初始健康态
        var s0 = health.Snapshot();
        Assert.False(health.IsActive);
        Assert.False(s0.Active);
        Assert.Equal(0, s0.FailureCount);
        Assert.Equal(0L, s0.TotalFailures);
        Assert.Null(s0.LastFailureUtc);
        Assert.Null(s0.LastSuccessUtc);

        // 非激活态记录成功：不跃迁，仅刷新 LastSuccessUtc
        Assert.False(health.RecordSuccess(t0));
        var s1 = health.Snapshot();
        Assert.False(s1.Active);
        Assert.Equal(0, s1.FailureCount);
        Assert.Equal(0L, s1.TotalFailures);
        Assert.Null(s1.LastFailureUtc);
        Assert.Equal(t0, s1.LastSuccessUtc);

        // 首次失败：非激活 -> 激活，返回 true
        var t1 = t0.AddSeconds(10);
        Assert.True(health.RecordFailure(t1));
        Assert.True(health.IsActive);
        var s2 = health.Snapshot();
        Assert.True(s2.Active);
        Assert.Equal(1, s2.FailureCount);
        Assert.Equal(1L, s2.TotalFailures);
        Assert.Equal(t1, s2.LastFailureUtc);
        Assert.Equal(t0, s2.LastSuccessUtc);

        // 连续第二次失败：仍在激活态，返回 false，计数递增
        var t2 = t0.AddSeconds(20);
        Assert.False(health.RecordFailure(t2));
        var s3 = health.Snapshot();
        Assert.True(s3.Active);
        Assert.Equal(2, s3.FailureCount);
        Assert.Equal(2L, s3.TotalFailures);
        Assert.Equal(t2, s3.LastFailureUtc);

        // 成功恢复：激活 -> 非激活，返回 true；FailureCount 归零，TotalFailures 与 LastFailureUtc 保留
        var t3 = t0.AddSeconds(30);
        Assert.True(health.RecordSuccess(t3));
        Assert.False(health.IsActive);
        var s4 = health.Snapshot();
        Assert.False(s4.Active);
        Assert.Equal(0, s4.FailureCount);
        Assert.Equal(2L, s4.TotalFailures);
        Assert.Equal(t2, s4.LastFailureUtc);
        Assert.Equal(t3, s4.LastSuccessUtc);

        // 恢复后再次成功：热路径返回 false
        var t4 = t0.AddSeconds(40);
        Assert.False(health.RecordSuccess(t4));
        Assert.Equal(t4, health.Snapshot().LastSuccessUtc);

        // 再次发生新故障：再次跃迁返回 true，FailureCount 从 1 开始，TotalFailures 累计为 3
        var t5 = t0.AddSeconds(50);
        Assert.True(health.RecordFailure(t5));
        var s5 = health.Snapshot();
        Assert.True(s5.Active);
        Assert.Equal(1, s5.FailureCount);
        Assert.Equal(3L, s5.TotalFailures);
        Assert.Equal(t5, s5.LastFailureUtc);

        // Reset 清零全部字段
        health.Reset();
        var sReset = health.Snapshot();
        Assert.False(health.IsActive);
        Assert.False(sReset.Active);
        Assert.Equal(0, sReset.FailureCount);
        Assert.Equal(0L, sReset.TotalFailures);
        Assert.Null(sReset.LastFailureUtc);
        Assert.Null(sReset.LastSuccessUtc);
    }

    [Fact]
    public void Store_TryAppendAndTryProbeWritable_FailWhenPathIsDirectory_ThenRecoverWhenFixed()
    {
        string targetPath = Path.Combine(_tempDir, "danger-audit.log");
        // 先用同名目录制造写入失败
        Directory.CreateDirectory(targetPath);

        var store = new DangerAuditStore(targetPath, maxRecords: 100);
        var health = new DangerAuditHealth();
        var t0 = new DateTime(2026, 12, 5, 11, 0, 0, DateTimeKind.Utc);

        store.Init();

        // TryAppend 失败 -> 记录故障跃迁
        bool appendOk1 = store.TryAppend(MakeEntry(t0, 1), out string? appendErr1);
        Assert.False(appendOk1);
        Assert.False(string.IsNullOrWhiteSpace(appendErr1));
        Assert.True(health.RecordFailure(t0));
        Assert.True(health.Snapshot().Active);

        // 探测同样返回 false
        bool probeFail = store.TryProbeWritable(out string? probeErr);
        Assert.False(probeFail);
        Assert.False(string.IsNullOrWhiteSpace(probeErr));

        // 修复路径（移除阻碍的目录）
        Directory.Delete(targetPath);

        // 探测成功 -> 恢复健康，且不追加任何审计记录（0 字节、0 行）
        bool probeOk = store.TryProbeWritable(out string? probeOkErr);
        Assert.True(probeOk, probeOkErr);
        Assert.Null(probeOkErr);
        Assert.Equal(0, store.LineCount);
        Assert.True(File.Exists(targetPath));
        Assert.Equal(0L, new FileInfo(targetPath).Length);
        Assert.True(health.RecordSuccess(t0.AddSeconds(60)));
        Assert.False(health.Snapshot().Active);
        Assert.Equal(1L, health.Snapshot().TotalFailures);

        // 随后正常追加 1 条记录成功
        bool appendOk2 = store.TryAppend(MakeEntry(t0.AddSeconds(65), 2), out string? appendErr2);
        Assert.True(appendOk2, appendErr2);
        Assert.Equal(1, store.LineCount);
        long lenAfterOneRecord = new FileInfo(targetPath).Length;
        Assert.True(lenAfterOneRecord > 0);

        // 再次调用 TryProbeWritable：保持现有内容与行数完全不变
        Assert.True(store.TryProbeWritable(out string? probeOkErr2), probeOkErr2);
        Assert.Equal(1, store.LineCount);
        Assert.Equal(lenAfterOneRecord, new FileInfo(targetPath).Length);
        string[] lines = File.ReadAllLines(targetPath).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        Assert.Single(lines);
    }

    private static DangerAuditEntry MakeEntry(DateTime utc, int idx) =>
        new DangerAuditEntry
        {
            Utc = utc,
            KeyId = "root",
            Ip = "127.0.0.1",
            Endpoint = "/control/danger/files/stat",
            Body = "{\"path\":\"/tmp/f" + idx + "\"}",
            Success = true,
            Status = 200,
            Message = "msg-" + idx,
        };
}
