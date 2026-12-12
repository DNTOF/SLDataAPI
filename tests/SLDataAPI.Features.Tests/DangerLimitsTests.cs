// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class DangerLimitsTests : IDisposable
{
    public DangerLimitsTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    [Fact]
    public void ConfigDefaults_MatchSpecifiedDangerAuditAndSizeDefaults()
    {
        var cfg = new Config();
        Assert.Equal("", cfg.DangerAuditLog);
        Assert.Equal(100_000, cfg.DangerAuditMaxRecords);
        Assert.Equal(8_388_608L, cfg.DangerMaxWholeFileBytes);
        Assert.Equal(4_194_304L, cfg.DangerMaxChunkBytes);
        Assert.Equal(16_777_216L, cfg.DangerMaxBodyBytes);
        Assert.Equal(4_194_304L, cfg.DangerRecordingChunkBytes);
        Assert.Equal(16_777_216L, cfg.DangerPluginMaxBytes);
        Assert.False(cfg.DangerRecordingsEnabled);
        Assert.False(cfg.DangerPluginsEnabled);
        Assert.False(cfg.DangerReplaysEnabled);
        Assert.True(cfg.RoundReplay);
        Assert.True(cfg.AdaptedPluginActions);
        Assert.True(cfg.FileRootWs);
        Assert.Equal(5, cfg.ReplayMaxRounds);
        Assert.Equal(33_554_432L, cfg.ReplayMaxFrameBytes);
    }

    [Theory]
    [InlineData(0, 8_388_608)]
    [InlineData(-1, 8_388_608)]
    [InlineData(1, 1_024)]
    [InlineData(1_023, 1_024)]
    [InlineData(1_024, 1_024)]
    [InlineData(10_000_000, 10_000_000)]
    [InlineData(268_435_456, 268_435_456)]
    [InlineData(999_999_999, 268_435_456)]
    public void ClampWholeFileBytes_RespectsDefaultsAndBounds(long configured, int expected)
    {
        Assert.Equal(expected, DangerLimits.ClampWholeFileBytes(configured));
    }

    [Theory]
    [InlineData(0, 4_194_304)]
    [InlineData(-50, 4_194_304)]
    [InlineData(512, 1_024)]
    [InlineData(1_024, 1_024)]
    [InlineData(2_097_152, 2_097_152)]
    [InlineData(67_108_864, 67_108_864)]
    [InlineData(100_000_000, 67_108_864)]
    public void ClampChunkBytes_RespectsDefaultsAndBounds(long configured, int expected)
    {
        Assert.Equal(expected, DangerLimits.ClampChunkBytes(configured));
    }

    [Theory]
    [InlineData(0, 16_777_216)]
    [InlineData(-99, 16_777_216)]
    [InlineData(1024, 65_536)]
    [InlineData(65_536, 65_536)]
    [InlineData(33_554_432, 33_554_432)]
    [InlineData(536_870_912, 536_870_912)]
    [InlineData(5_000_000_000L, 536_870_912)]
    public void ClampBodyBytes_RespectsDefaultsAndBounds(long configured, int expected)
    {
        Assert.Equal(expected, DangerLimits.ClampBodyBytes(configured));
    }

    [Theory]
    [InlineData(0, 4_194_304)]
    [InlineData(-1, 4_194_304)]
    [InlineData(1024, 65_536)]
    [InlineData(65_536, 65_536)]
    [InlineData(2_097_152, 2_097_152)]
    [InlineData(16_777_216, 16_777_216)]
    [InlineData(50_000_000, 16_777_216)]
    public void ClampRecordingChunkBytes_RespectsDefaultsAndBounds(long configured, int expected)
    {
        Assert.Equal(expected, DangerLimits.ClampRecordingChunkBytes(configured));
    }

    [Theory]
    [InlineData(0, 16_777_216)]
    [InlineData(-1, 16_777_216)]
    [InlineData(1024, 65_536)]
    [InlineData(65_536, 65_536)]
    [InlineData(8_388_608, 8_388_608)]
    [InlineData(67_108_864, 67_108_864)]
    [InlineData(200_000_000, 67_108_864)]
    public void ClampPluginMaxBytes_RespectsDefaultsAndBounds(long configured, int expected)
    {
        Assert.Equal(expected, DangerLimits.ClampPluginMaxBytes(configured));
    }

    [Fact]
    public void DefaultReadChunkLength_IsMinOfChunkCapAndOneMiB()
    {
        Assert.Equal(1_048_576, DangerLimits.Default.DefaultReadChunkLength);
        Assert.Equal(2_048, new DangerLimits(8_388_608, 2_048, 16_777_216).DefaultReadChunkLength);
        Assert.Equal(1_048_576, new DangerLimits(8_388_608, 2_097_152, 16_777_216).DefaultReadChunkLength);
        Assert.Equal(1_048_576, DangerLimits.Default.DefaultRecordingReadChunkLength);
        Assert.Equal(65_536, new DangerLimits(8_388_608, 4_194_304, 16_777_216, 65_536).DefaultRecordingReadChunkLength);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("   \r\n\t ", 0)]
    [InlineData("AA==", 1)]
    [InlineData("AAA=", 2)]
    [InlineData("AAAA", 3)]
    [InlineData("AAAAAA==", 4)]
    [InlineData("AAAAAAA=", 5)]
    [InlineData("AAAAAAAA", 6)]
    [InlineData("AA\r\n==", 1)]
    [InlineData("AAA =\n", 2)]
    public void EstimateBase64DecodedBytes_HandlesPaddingAndWhitespace(string? input, long expected)
    {
        Assert.Equal(expected, DangerLimits.EstimateBase64DecodedBytes(input));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(1026)]
    [InlineData(4096)]
    [InlineData(4097)]
    public void EstimateBase64DecodedBytes_MatchesActualDecodedLengthAcrossBoundaries(int byteLength)
    {
        byte[] raw = new byte[byteLength];
        string b64 = Convert.ToBase64String(raw);
        Assert.Equal(byteLength, DangerLimits.EstimateBase64DecodedBytes(b64));
    }

    [Fact]
    public void IsLargeBodyDangerPath_AllowsOnlyDangerWriteAndWriteChunk()
    {
        Assert.True(DangerLimits.IsLargeBodyDangerPath("/control/danger/files/write"));
        Assert.True(DangerLimits.IsLargeBodyDangerPath("/control/danger/files/write_chunk"));
        Assert.True(DangerLimits.IsLargeBodyDangerPath("/CONTROL/DANGER/FILES/WRITE"));
        Assert.True(DangerLimits.IsLargeBodyDangerPath("/control/danger/plugins/upload_chunk"));
        Assert.True(DangerLimits.IsLargeBodyDangerPath("/CONTROL/DANGER/PLUGINS/UPLOAD_CHUNK"));

        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/files/read"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/files/read_chunk"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/files/list"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/plugins/inspect"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/plugins/install"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/plugins/restart"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/terminal/exec"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/danger/audit/query"));
        Assert.False(DangerLimits.IsLargeBodyDangerPath("/control/files/write"));
    }

    [Fact]
    public void TryParseHttpContentLength_BlocksMissingOrInvalidContentLengthBypass()
    {
        // 合法 Content-Length
        Assert.True(DangerLimits.TryParseHttpContentLength("0", false, false, 0, out long len0, out _));
        Assert.Equal(0L, len0);
        Assert.True(DangerLimits.TryParseHttpContentLength("16777216", false, false, 0, out long len16m, out _));
        Assert.Equal(16_777_216L, len16m);

        // 无 Content-Length 且无残余请求体字节（如 GET / 空体 POST）-> 允许
        Assert.True(DangerLimits.TryParseHttpContentLength(null, false, false, 0, out long lenEmpty, out _));
        Assert.Equal(0L, lenEmpty);

        // 无 Content-Length 但携带请求体字节 -> 拒绝（防止绕过上限）
        Assert.False(DangerLimits.TryParseHttpContentLength(null, false, false, 128, out _, out _));

        // Transfer-Encoding: chunked -> 拒绝（防止绕过上限）
        Assert.False(DangerLimits.TryParseHttpContentLength(null, false, true, 0, out _, out _));
        Assert.False(DangerLimits.TryParseHttpContentLength("100", false, true, 0, out _, out _));

        // 重复 / 负数 / 非数字 / 空字符串 Content-Length -> 拒绝
        Assert.False(DangerLimits.TryParseHttpContentLength("100", true, false, 0, out _, out _));
        Assert.False(DangerLimits.TryParseHttpContentLength("-5", false, false, 0, out _, out _));
        Assert.False(DangerLimits.TryParseHttpContentLength("abc", false, false, 0, out _, out _));
        Assert.False(DangerLimits.TryParseHttpContentLength("", false, false, 0, out _, out _));

        // 纯数字溢出 long -> 返回 long.MaxValue 以命中 413 payload_too_large
        Assert.True(DangerLimits.TryParseHttpContentLength("99999999999999999999999999", false, false, 0, out long overflowLen, out _));
        Assert.Equal(long.MaxValue, overflowLen);
    }
}
