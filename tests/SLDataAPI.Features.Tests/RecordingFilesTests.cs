// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using SLDataAPI.Voice;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class RecordingFilesTests
{
    private const string BaseName = "voice_round_12_20261205_163000";

    [Theory]
    [InlineData("voice_round_12_20261205_163000.zip", BaseName)]
    [InlineData("voice_round_12_20261205_163000.zip.sldtmp", BaseName)]
    [InlineData("voice_round_12_20261205_163000.timeline.log", BaseName)]
    [InlineData("voice_round_12_20261205_163000.speakers.json", BaseName)]
    [InlineData("voice_round_12_20261205_163000.player_p12.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.player_n4294967295.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.Proximity.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.Radio.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.Ch7.wav", BaseName)]
    [InlineData(@"C:\Server\VoiceRecords\voice_round_12_20261205_163000.speakers.json", BaseName)]
    [InlineData("/var/data/VoiceRecords/voice_round_12_20261205_163000.player_p12.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.PLAYER_P12.WAV", BaseName)]
    public void RoundBaseOf_HandlesAllRecordingSuffixes(string input, string expectedBase)
    {
        Assert.Equal(expectedBase, RecordingFiles.RoundBaseOf(input));
    }

    [Theory]
    [InlineData("voice_round_1_20261205_120000.zip", true)]
    [InlineData("voice_round_1_20261205_120000.zip.sldtmp", true)]
    [InlineData("voice_round_1_20261205_120000.timeline.log", true)]
    [InlineData("voice_round_1_20261205_120000.speakers.json", true)]
    [InlineData("voice_round_1_20261205_120000.player_p12.wav", true)]
    [InlineData("voice_round_1_20261205_120000.player_n99.wav", true)]
    [InlineData("voice_round_1_20261205_120000.Proximity.wav", true)]
    [InlineData("VOICE_ROUND_2_20261205_120000.SPEAKERS.JSON", true)]
    [InlineData("voice_round_.zip", false)]
    [InlineData("voice_round_1_20261205_120000.txt", false)]
    [InlineData("voice_round_1_20261205_120000.pcm", false)]
    [InlineData("config.yml", false)]
    [InlineData("other.wav", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRecordingFileName_ValidatesPrefixAndKnownSuffixes(string? fileName, bool expected)
    {
        Assert.Equal(expected, RecordingFiles.IsRecordingFileName(fileName));
    }

    [Theory]
    [InlineData("p1", true)]
    [InlineData("p12", true)]
    [InlineData("p999999999", true)]
    [InlineData("n0", true)]
    [InlineData("n4294967295", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("P12", false)]
    [InlineData("N42", false)]
    [InlineData("p", false)]
    [InlineData("n", false)]
    [InlineData("p1234567890", false)]   // 10 digits > 9
    [InlineData("n12345678901", false)]  // 11 digits > 10
    [InlineData("x12", false)]
    [InlineData("p12.wav", false)]
    [InlineData("../p12", false)]
    public void IsValidTrackId_EnforcesExactPattern(string? trackId, bool expected)
    {
        Assert.Equal(expected, RecordingFiles.IsValidTrackId(trackId));
    }

    [Fact]
    public void FormatTrackId_UsesPlayerIdWhenPositiveElseNetId()
    {
        Assert.Equal("p7", RecordingFiles.FormatTrackId(7, 100u));
        Assert.Equal("p12", RecordingFiles.FormatTrackId(12, 999u));
        Assert.Equal("n100", RecordingFiles.FormatTrackId(0, 100u));
        Assert.Equal("n42", RecordingFiles.FormatTrackId(-1, 42u));
        Assert.Equal("n4294967295", RecordingFiles.FormatTrackId(0, uint.MaxValue));
    }

    [Fact]
    public void TryParsePlayerTrackFileName_ParsesPlayerTracksAndRejectsLegacyChannels()
    {
        Assert.True(RecordingFiles.TryParsePlayerTrackFileName(
            BaseName + ".player_p12.wav", out string rb1, out string tid1));
        Assert.Equal(BaseName, rb1);
        Assert.Equal("p12", tid1);

        Assert.True(RecordingFiles.TryParsePlayerTrackFileName(
            @"C:\Records\" + BaseName + ".player_n4294967295.wav", out string rb2, out string tid2));
        Assert.Equal(BaseName, rb2);
        Assert.Equal("n4294967295", tid2);

        // Legacy per-channel WAVs must NOT match as player tracks
        Assert.False(RecordingFiles.TryParsePlayerTrackFileName(BaseName + ".Proximity.wav", out _, out _));
        Assert.False(RecordingFiles.TryParsePlayerTrackFileName(BaseName + ".player_bad.wav", out _, out _));
        Assert.False(RecordingFiles.TryParsePlayerTrackFileName(BaseName + ".speakers.json", out _, out _));
        Assert.False(RecordingFiles.TryParsePlayerTrackFileName(BaseName + ".zip", out _, out _));
    }

    [Fact]
    public void FileNameHelpers_ProduceExpectedSuffixes()
    {
        Assert.Equal(BaseName + ".player_p12.wav", RecordingFiles.TrackFileName(BaseName, "p12"));
        Assert.Equal(BaseName + ".player_n55.wav", RecordingFiles.TrackFileName(BaseName, "n55"));
        Assert.Equal(BaseName + ".mix.wav", RecordingFiles.MixDownloadFileName(BaseName));
        Assert.Equal(BaseName + ".speakers.json", RecordingFiles.SpeakersFileName(BaseName));
        Assert.Equal(BaseName + ".zip", RecordingFiles.ZipFileName(BaseName));
        Assert.Equal(BaseName + ".timeline.log", RecordingFiles.TimelineFileName(BaseName));
    }

    [Fact]
    public void SelectExpiredFiles_GroupsAllArtifactsPerRoundTogether()
    {
        var t1 = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 5, 11, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        string r1 = "voice_round_1_20261205_100000";
        string r2 = "voice_round_2_20261205_110000";
        string r3 = "voice_round_3_20261205_120000";

        var entries = new[]
        {
            (Path.Combine("dir", r1 + ".zip"), t1),
            (Path.Combine("dir", r1 + ".zip.sldtmp"), t1),
            (Path.Combine("dir", r1 + ".player_p12.wav"), t1),
            (Path.Combine("dir", r1 + ".player_n42.wav"), t1),
            (Path.Combine("dir", r1 + ".speakers.json"), t1),
            (Path.Combine("dir", r1 + ".timeline.log"), t1),
            (Path.Combine("dir", r1 + ".Proximity.wav"), t1),
            (Path.Combine("dir", r2 + ".zip"), t2),
            (Path.Combine("dir", r2 + ".player_p1.wav"), t2),
            (Path.Combine("dir", r2 + ".speakers.json"), t2),
            (Path.Combine("dir", r3 + ".zip"), t3),
            (Path.Combine("dir", r3 + ".player_p2.wav"), t3),
            (Path.Combine("dir", r3 + ".speakers.json"), t3),
        };

        // Keep newest 2 rounds (r3 and r2) -> all 7 artifacts of r1 are expired together
        var expired = RecordingFiles.SelectExpiredFiles(entries, maxRounds: 2);
        Assert.Equal(7, expired.Count);
        Assert.All(expired, p => Assert.Equal(r1, RecordingFiles.RoundBaseOf(p)));

        // maxRounds <= 0 disables cleanup
        Assert.Empty(RecordingFiles.SelectExpiredFiles(entries, maxRounds: 0));
        Assert.Empty(RecordingFiles.SelectExpiredFiles(entries, maxRounds: -1));
    }

    [Fact]
    public void ZipTempFile_IsRecordingFile_AndGroupsWithItsRound()
    {
        Assert.True(RecordingFiles.IsRecordingFileName("voice_round_3_20261205_120000.zip.sldtmp"));
        Assert.Equal("voice_round_3_20261205_120000", RecordingFiles.RoundBaseOf("voice_round_3_20261205_120000.zip.sldtmp"));
        Assert.Equal(".zip.sldtmp", RecordingFiles.ZipTempSuffix);
    }
}
