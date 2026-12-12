// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using SLDataAPI.Replay;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ReplayFilesTests : IDisposable
{
    private readonly string _tempDir;

    public ReplayFilesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_replay_files_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ConfigDefaultsAndClamps_MatchSpec()
    {
        var cfg = new Config();
        Assert.True(cfg.RoundReplay);
        Assert.True(cfg.AdaptedPluginActions);
        Assert.True(cfg.FileRootWs);
        Assert.Equal(5, cfg.ReplayMaxRounds);
        Assert.Equal(33_554_432L, cfg.ReplayMaxFrameBytes);
        Assert.False(cfg.DangerReplaysEnabled);

        Assert.Equal(5, ReplayFiles.ClampMaxRounds(0));
        Assert.Equal(5, ReplayFiles.ClampMaxRounds(-10));
        Assert.Equal(1, ReplayFiles.ClampMaxRounds(1));
        Assert.Equal(20, ReplayFiles.ClampMaxRounds(20));
        Assert.Equal(50, ReplayFiles.ClampMaxRounds(50));
        Assert.Equal(50, ReplayFiles.ClampMaxRounds(999));

        Assert.Equal(33_554_432L, ReplayFiles.ClampMaxFrameBytes(0L));
        Assert.Equal(33_554_432L, ReplayFiles.ClampMaxFrameBytes(-1L));
        Assert.Equal(1_048_576L, ReplayFiles.ClampMaxFrameBytes(1024L));
        Assert.Equal(1_048_576L, ReplayFiles.ClampMaxFrameBytes(1_048_576L));
        Assert.Equal(67_108_864L, ReplayFiles.ClampMaxFrameBytes(67_108_864L));
        Assert.Equal(536_870_912L, ReplayFiles.ClampMaxFrameBytes(536_870_912L));
        Assert.Equal(536_870_912L, ReplayFiles.ClampMaxFrameBytes(2_000_000_000L));
    }

    [Theory]
    [InlineData("replay_round_1_20261205_170000", true)]
    [InlineData("replay_round_999999999_20260101_000000", true)]
    [InlineData("replay_round_42_20261205_235959", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData(" replay_round_1_20261205_170000", false)]
    [InlineData("replay_round_1_20261205_170000 ", false)]
    [InlineData("replay_round_1_20261205_170000\n", false)]
    [InlineData("REPLAY_ROUND_1_20261205_170000", false)]
    [InlineData("replay_round_1234567890_20261205_170000", false)]
    [InlineData("replay_round__20261205_170000", false)]
    [InlineData("replay_round_1_2026125_170000", false)]
    [InlineData("replay_round_1_20261205_17000", false)]
    [InlineData("replay_round_1_20261205_170000.sldreplay.zip", false)]
    [InlineData("../replay_round_1_20261205_170000", false)]
    [InlineData("sub/replay_round_1_20261205_170000", false)]
    [InlineData("sub\\replay_round_1_20261205_170000", false)]
    [InlineData("voice_round_1_20261205_170000", false)]
    public void IsValidReplayId_EnforcesExactPattern(string? id, bool expected)
    {
        Assert.Equal(expected, ReplayFiles.IsValidReplayId(id));
    }

    [Theory]
    [InlineData("replay_round_1_20261205_170000.sldreplay.zip", "replay_round_1_20261205_170000", true)]
    [InlineData("replay_round_1_20261205_170000.sldreplay.zip.sldtmp", "replay_round_1_20261205_170000", true)]
    [InlineData("replay_round_1_20261205_170000.frames.jsonl.sldtmp", "replay_round_1_20261205_170000", true)]
    [InlineData("C:\\Replays\\replay_round_2_20261205_180000.sldreplay.zip", "replay_round_2_20261205_180000", true)]
    [InlineData("/srv/Replays/replay_round_2_20261205_180000.frames.jsonl.sldtmp", "replay_round_2_20261205_180000", true)]
    [InlineData("voice_round_1_20261205_170000.zip", "voice_round_1_20261205_170000", false)]
    [InlineData("notes.txt", "notes", false)]
    [InlineData("replay_round_.sldreplay.zip", "replay_round_", false)]
    public void RoundBaseOfAndIsReplayFileName_RecognizeAllReplaySuffixes(string input, string expectedBase, bool expectedIsReplay)
    {
        Assert.Equal(expectedBase, ReplayFiles.RoundBaseOf(input));
        Assert.Equal(expectedIsReplay, ReplayFiles.IsReplayFileName(input));
    }

    [Fact]
    public void FileNameBuilders_ProduceExpectedNames()
    {
        string baseName = ReplayFiles.FormatRoundBase(7, new DateTime(2026, 12, 5, 17, 30, 45, DateTimeKind.Local));
        Assert.Equal("replay_round_7_20261205_173045", baseName);
        Assert.Equal("replay_round_7_20261205_173045.sldreplay.zip", ReplayFiles.ZipFileName(baseName));
        Assert.Equal("replay_round_7_20261205_173045.sldreplay.zip.sldtmp", ReplayFiles.ZipTempFileName(baseName));
        Assert.Equal("replay_round_7_20261205_173045.frames.jsonl.sldtmp", ReplayFiles.FramesTempFileName(baseName));
        Assert.Equal("replay_round_7_20261205_173045.map.json", ReplayFiles.MapDownloadFileName(baseName));
        Assert.Equal("replay_round_7_20261205_173045.frames.jsonl", ReplayFiles.FramesDownloadFileName(baseName));

        Assert.True(ReplayFiles.TryParseReplayId(baseName, out int rn, out DateTimeOffset? started));
        Assert.Equal(7, rn);
        Assert.NotNull(started);
    }

    [Fact]
    public void SelectExpiredFiles_GroupsByRoundBase_AndPreservesActiveRound()
    {
        DateTime t0 = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var entries = new[]
        {
            ("/r/replay_round_1_20261205_100000.sldreplay.zip", t0),
            ("/r/replay_round_1_20261205_100000.frames.jsonl.sldtmp", t0.AddSeconds(1)),
            ("/r/replay_round_2_20261205_110000.sldreplay.zip", t0.AddHours(1)),
            ("/r/replay_round_3_20261205_120000.sldreplay.zip", t0.AddHours(2)),
            ("/r/replay_round_4_20261205_130000.frames.jsonl.sldtmp", t0.AddHours(3)),
        };

        // Keep 2 finalized rounds, active round 4 excluded from retention count and deletion
        var expired = ReplayFiles.SelectExpiredFiles(entries, maxRounds: 2, activeRoundBase: "replay_round_4_20261205_130000");
        Assert.Equal(2, expired.Count);
        Assert.Contains("/r/replay_round_1_20261205_100000.sldreplay.zip", expired);
        Assert.Contains("/r/replay_round_1_20261205_100000.frames.jsonl.sldtmp", expired);
        Assert.DoesNotContain("/r/replay_round_4_20261205_130000.frames.jsonl.sldtmp", expired);

        // maxRounds <= 0 returns empty
        Assert.Empty(ReplayFiles.SelectExpiredFiles(entries, maxRounds: 0));
    }

    [Fact]
    public void IsPathInsideDirectory_PreventsEscapeAndSiblingPrefix()
    {
        string baseDir = Path.Combine(_tempDir, "Replays");
        string siblingDir = Path.Combine(_tempDir, "Replays2");
        Directory.CreateDirectory(baseDir);
        Directory.CreateDirectory(siblingDir);

        Assert.True(ReplayFiles.IsPathInsideDirectory(baseDir, Path.Combine(baseDir, "replay_round_1_20261205_120000.sldreplay.zip")));
        Assert.False(ReplayFiles.IsPathInsideDirectory(baseDir, baseDir));
        Assert.False(ReplayFiles.IsPathInsideDirectory(baseDir, Path.Combine(siblingDir, "replay_round_1_20261205_120000.sldreplay.zip")));
        Assert.False(ReplayFiles.IsPathInsideDirectory(baseDir, Path.Combine(baseDir, "..", "outside.zip")));
        Assert.False(ReplayFiles.IsPathInsideDirectory("", Path.Combine(baseDir, "a.zip")));
    }
}
