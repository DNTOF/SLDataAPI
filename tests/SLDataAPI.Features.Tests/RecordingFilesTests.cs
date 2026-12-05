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
    [InlineData("voice_round_12_20261205_163000.timeline.log", BaseName)]
    [InlineData("voice_round_12_20261205_163000.Proximity.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.Radio.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.Ch7.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.preview.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.preview.pcm", BaseName)]
    [InlineData("voice_round_12_20261205_163000.speakers.json", BaseName)]
    [InlineData("voice_round_12_20261205_163000.zip.sldtmp", BaseName)]
    [InlineData(@"C:\Server\VoiceRecords\voice_round_12_20261205_163000.speakers.json", BaseName)]
    [InlineData("/var/data/VoiceRecords/voice_round_12_20261205_163000.preview.wav", BaseName)]
    [InlineData("voice_round_12_20261205_163000.PREVIEW.WAV", BaseName)]
    public void RoundBaseOf_HandlesAllRecordingSuffixes(string input, string expectedBase)
    {
        Assert.Equal(expectedBase, RecordingFiles.RoundBaseOf(input));
    }

    [Theory]
    [InlineData("voice_round_1_20261205_120000.zip", true)]
    [InlineData("voice_round_1_20261205_120000.timeline.log", true)]
    [InlineData("voice_round_1_20261205_120000.Proximity.wav", true)]
    [InlineData("voice_round_1_20261205_120000.preview.wav", true)]
    [InlineData("voice_round_1_20261205_120000.preview.pcm", true)]
    [InlineData("voice_round_1_20261205_120000.speakers.json", true)]
    [InlineData("VOICE_ROUND_2_20261205_120000.SPEAKERS.JSON", true)]
    [InlineData("voice_round_.zip", false)]
    [InlineData("voice_round_1_20261205_120000.txt", false)]
    [InlineData("config.yml", false)]
    [InlineData("other.wav", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRecordingFileName_ValidatesPrefixAndKnownSuffixes(string? fileName, bool expected)
    {
        Assert.Equal(expected, RecordingFiles.IsRecordingFileName(fileName));
    }

    [Fact]
    public void FileNameHelpers_ProduceExpectedSuffixes()
    {
        Assert.Equal(BaseName + ".preview.wav", RecordingFiles.PreviewFileName(BaseName));
        Assert.Equal(BaseName + ".preview.pcm", RecordingFiles.PreviewTempFileName(BaseName));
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
            (Path.Combine("dir", r1 + ".preview.wav"), t1),
            (Path.Combine("dir", r1 + ".preview.pcm"), t1),
            (Path.Combine("dir", r1 + ".speakers.json"), t1),
            (Path.Combine("dir", r1 + ".timeline.log"), t1),
            (Path.Combine("dir", r1 + ".Proximity.wav"), t1),
            (Path.Combine("dir", r2 + ".zip"), t2),
            (Path.Combine("dir", r2 + ".preview.wav"), t2),
            (Path.Combine("dir", r2 + ".speakers.json"), t2),
            (Path.Combine("dir", r3 + ".zip"), t3),
            (Path.Combine("dir", r3 + ".preview.wav"), t3),
            (Path.Combine("dir", r3 + ".speakers.json"), t3),
        };

        // Keep newest 2 rounds (r3 and r2) -> all 6 artifacts of r1 are expired together
        var expired = RecordingFiles.SelectExpiredFiles(entries, maxRounds: 2);
        Assert.Equal(6, expired.Count);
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
