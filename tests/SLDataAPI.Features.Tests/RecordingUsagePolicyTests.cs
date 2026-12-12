// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using Newtonsoft.Json.Linq;
using SLDataAPI.Voice;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class RecordingUsagePolicyTests : IDisposable
{
    private readonly string _tempDir;

    public RecordingUsagePolicyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_rec_usage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Tracker_TransitionsOnExceed_SuppressesDuplicates_Recovers_AndReExceeds()
    {
        var tracker = new RecordingUsageTracker();
        const long threshold = 1000L;

        // 1) 低于阈值 -> None，exceeded=false
        var t1 = tracker.Update(new RecordingUsageMeasurement(999L, 3), threshold, out var s1);
        Assert.Equal(RecordingUsageTransition.None, t1);
        Assert.False(s1.Exceeded);
        Assert.Equal(999L, s1.TotalBytes);
        Assert.Equal(1000L, s1.WarnTotalBytes);
        Assert.Equal(3, s1.FileCount);

        // 2) 恰好达到阈值（total >= threshold） -> Exceeded，exceeded=true
        var t2 = tracker.Update(new RecordingUsageMeasurement(1000L, 4), threshold, out var s2);
        Assert.Equal(RecordingUsageTransition.Exceeded, t2);
        Assert.True(s2.Exceeded);
        Assert.True(tracker.IsExceeded);

        // 3) 持续超限（即使字节继续增长） -> None（不重复打 WARN 或推送）
        var t3 = tracker.Update(new RecordingUsageMeasurement(5000L, 8), threshold, out var s3);
        Assert.Equal(RecordingUsageTransition.None, t3);
        Assert.True(s3.Exceeded);

        // 4) 回落至阈值以下 -> Recovered，exceeded=false
        var t4 = tracker.Update(new RecordingUsageMeasurement(500L, 2), threshold, out var s4);
        Assert.Equal(RecordingUsageTransition.Recovered, t4);
        Assert.False(s4.Exceeded);
        Assert.False(tracker.IsExceeded);

        // 5) 持续低于阈值 -> None
        var t5 = tracker.Update(new RecordingUsageMeasurement(200L, 1), threshold, out var s5);
        Assert.Equal(RecordingUsageTransition.None, t5);
        Assert.False(s5.Exceeded);

        // 6) 再次超限 -> 重新触发 Exceeded
        var t6 = tracker.Update(new RecordingUsageMeasurement(1500L, 5), threshold, out var s6);
        Assert.Equal(RecordingUsageTransition.Exceeded, t6);
        Assert.True(s6.Exceeded);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(-100000L)]
    public void Tracker_ZeroOrNegativeThreshold_DisablesWarningAndRecoversIfPreviouslyExceeded(long disabledThreshold)
    {
        Assert.Equal(0L, RecordingUsagePolicy.NormalizeThreshold(disabledThreshold));

        var tracker = new RecordingUsageTracker();

        // 初始禁用：即使文件很大也不触发
        var t0 = tracker.Update(new RecordingUsageMeasurement(10_000_000_000L, 50), disabledThreshold, out var s0);
        Assert.Equal(RecordingUsageTransition.None, t0);
        Assert.False(s0.Exceeded);
        Assert.Equal(0L, s0.WarnTotalBytes);

        // 先启用触发超限，再热重载为禁用 -> 跃迁为 Recovered
        Assert.Equal(RecordingUsageTransition.Exceeded,
            tracker.Update(new RecordingUsageMeasurement(2000L, 2), 1000L, out var sOn));
        Assert.True(sOn.Exceeded);

        var tOff = tracker.Update(new RecordingUsageMeasurement(2000L, 2), disabledThreshold, out var sOff);
        Assert.Equal(RecordingUsageTransition.Recovered, tOff);
        Assert.False(sOff.Exceeded);
        Assert.Equal(0L, sOff.WarnTotalBytes);
    }

    [Fact]
    public void WsPayloadAndDefaults_MatchContract()
    {
        Assert.Equal(2147483648L, RecordingUsagePolicy.DefaultWarnTotalBytes);
        Assert.Equal("recordings.size_warning", RecordingUsagePolicy.WsEventName);

        var status = new RecordingUsageStatus(totalBytes: 3_000_000_000L, warnTotalBytes: 2147483648L, fileCount: 15, exceeded: true);
        JObject payload = status.ToWsEventPayload();

        Assert.Equal(3_000_000_000L, payload["total_bytes"]!.Value<long>());
        Assert.Equal(2147483648L, payload["warn_total_bytes"]!.Value<long>());
        Assert.Equal(15, payload["file_count"]!.Value<int>());
        Assert.True(payload["exceeded"]!.Value<bool>());
    }

    [Fact]
    public void ScanDirectory_ComputesTotalBytesAndFileCountRecursively_AndToleratesMissingDir()
    {
        // 不存在或空路径返回 (0, 0) 且不抛异常
        var missing = RecordingUsagePolicy.ScanDirectory(Path.Combine(_tempDir, "nonexistent"));
        Assert.Equal(0L, missing.TotalBytes);
        Assert.Equal(0, missing.FileCount);

        var empty = RecordingUsagePolicy.ScanDirectory("");
        Assert.Equal(0L, empty.TotalBytes);
        Assert.Equal(0, empty.FileCount);

        // 构造多层嵌套录音目录
        string voiceRoot = Path.Combine(_tempDir, "VoiceRecords");
        string nestedA = Path.Combine(voiceRoot, "2026-12");
        string nestedB = Path.Combine(nestedA, "deep");
        Directory.CreateDirectory(nestedB);

        File.WriteAllBytes(Path.Combine(voiceRoot, "voice_round_1_20261212_100000.zip"), new byte[1200]);
        File.WriteAllBytes(Path.Combine(voiceRoot, "voice_round_1_20261212_100000.player_p1.wav"), new byte[800]);
        File.WriteAllBytes(Path.Combine(nestedA, "voice_round_1_20261212_100000.speakers.json"), new byte[345]);
        File.WriteAllBytes(Path.Combine(nestedB, "extra.bin"), new byte[55]);

        var m = RecordingUsagePolicy.ScanDirectory(voiceRoot);
        Assert.Equal(4, m.FileCount);
        Assert.Equal(1200L + 800L + 345L + 55L, m.TotalBytes);

        // 与追踪器端到端配合
        var tracker = new RecordingUsageTracker();
        Assert.Equal(RecordingUsageTransition.Exceeded, tracker.Update(m, 2400L, out var sExceeded));
        Assert.True(sExceeded.Exceeded);
        Assert.Equal(2400L, sExceeded.TotalBytes);
        Assert.Equal(4, sExceeded.FileCount);

        // 删除最大文件后重扫 -> 回落
        File.Delete(Path.Combine(voiceRoot, "voice_round_1_20261212_100000.zip"));
        var mAfter = RecordingUsagePolicy.ScanDirectory(voiceRoot);
        Assert.Equal(3, mAfter.FileCount);
        Assert.Equal(1200L, mAfter.TotalBytes);
        Assert.Equal(RecordingUsageTransition.Recovered, tracker.Update(mAfter, 2400L, out var sRecovered));
        Assert.False(sRecovered.Exceeded);
    }
}
