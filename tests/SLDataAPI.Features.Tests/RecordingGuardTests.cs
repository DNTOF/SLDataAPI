// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class RecordingGuardTests : IDisposable
{
    private readonly string _tempDir;

    public RecordingGuardTests()
    {
        Localization.SetLanguage("zh-CN");
        AuditFileGuard.ClearRegisteredPaths();
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_rec_guard_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        AuditFileGuard.ClearRegisteredPaths();
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("voice_round_1_20261205_120000.zip", true)]
    [InlineData("voice_round_1_20261205_120000.player_p7.wav", true)]
    [InlineData("voice_round_1_20261205_120000.player_n42.wav", true)]
    [InlineData("voice_round_1_20261205_120000.speakers.json", true)]
    [InlineData("voice_round_1_20261205_120000.timeline.log", true)]
    [InlineData("voice_round_1_20261205_120000.Proximity.wav", true)]
    [InlineData("replay_round_1_20261205_120000.json", true)]
    [InlineData("replay_round_1_20261205_120000.zip", true)]
    [InlineData("replay_round_1_20261205_120000.sldreplay.zip", true)]
    [InlineData("replay_round_1_20261205_120000.sldreplay.zip.sldtmp", true)]
    [InlineData("replay_round_1_20261205_120000.frames.jsonl.sldtmp", true)]
    [InlineData("voice_notes.txt", false)]
    [InlineData("replay_notes.txt", false)]
    [InlineData("my_voice_round_1.zip", false)]
    public void MatchesAuditFileName_ProtectsVoiceAndReplayRoundPatterns(string name, bool expected)
    {
        Assert.Equal(expected, AuditFileGuard.MatchesAuditFileName(name, caseInsensitive: true));
        Assert.Equal(expected, AuditFileGuard.MatchesAuditFileName(name, caseInsensitive: false));
    }

    [Fact]
    public void MatchesAuditFileName_RecordingPatternsHonorCaseInsensitiveFlag()
    {
        Assert.True(AuditFileGuard.MatchesAuditFileName("VOICE_ROUND_1.ZIP", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("Replay_Round_9.json", caseInsensitive: true));

        Assert.False(AuditFileGuard.MatchesAuditFileName("VOICE_ROUND_1.ZIP", caseInsensitive: false));
        Assert.False(AuditFileGuard.MatchesAuditFileName("Replay_Round_9.json", caseInsensitive: false));
    }

    [Fact]
    public void RegisterProtectedDirectory_ProtectsDirectoryAndDescendants_WithoutMatchingSiblingPrefix()
    {
        string voiceDir = Path.Combine(_tempDir, "VoiceRecords");
        string siblingDir = Path.Combine(_tempDir, "VoiceRecords2");
        Directory.CreateDirectory(voiceDir);
        Directory.CreateDirectory(siblingDir);

        // Register with trailing separator to verify normalization
        AuditFileGuard.RegisterProtectedDirectory(voiceDir + Path.DirectorySeparatorChar);

        // Directory itself (with or without trailing separator)
        Assert.True(AuditFileGuard.IsProtected(voiceDir));
        Assert.True(AuditFileGuard.IsProtected(voiceDir + Path.DirectorySeparatorChar));
        Assert.True(AuditFileGuard.IsProtected(voiceDir + "/"));

        // Direct and nested children inside protected directory (even non-recording filenames)
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(voiceDir, "anything.txt")));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(voiceDir, "nested", "deep", "notes.json")));

        // Case-insensitive Windows semantics vs case-sensitive semantics
        string upperChild = Path.Combine(_tempDir, "VOICERECORDS", "anything.txt");
        Assert.True(AuditFileGuard.IsProtected(upperChild, caseInsensitive: true));
        Assert.False(AuditFileGuard.IsProtected(upperChild, caseInsensitive: false));

        // Sibling prefix directory MUST NOT be matched
        Assert.False(AuditFileGuard.IsProtected(siblingDir));
        Assert.False(AuditFileGuard.IsProtected(Path.Combine(siblingDir, "config.yml")));
        Assert.False(AuditFileGuard.IsProtected(Path.Combine(_tempDir, "VoiceRecords_backup", "ok.txt")));

        // ClearRegisteredPaths clears registered directories too
        AuditFileGuard.ClearRegisteredPaths();
        Assert.Empty(AuditFileGuard.GetRegisteredDirectories());
        Assert.False(AuditFileGuard.IsProtected(Path.Combine(voiceDir, "anything.txt")));
        // Filename patterns remain protected even after clearing registered directories
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(voiceDir, "voice_round_1.speakers.json")));
    }

    [Fact]
    public void FilterAllowedPaths_DropsRecordingPatternsAndProtectedDirectoryEntries()
    {
        string voiceDir = Path.Combine(_tempDir, "VoiceRecords");
        string siblingDir = Path.Combine(_tempDir, "VoiceRecords2");
        AuditFileGuard.RegisterProtectedDirectory(voiceDir);

        string allowed1 = Path.Combine(_tempDir, "server.log");
        string allowed2 = Path.Combine(siblingDir, "notes.txt");
        string[] candidates =
        {
            allowed1,
            allowed2,
            Path.Combine(voiceDir, "arbitrary.txt"),
            Path.Combine(voiceDir, "sub", "data.json"),
            Path.Combine(_tempDir, "voice_round_5_20261205_120000.speakers.json"),
            Path.Combine(_tempDir, "voice_round_5_20261205_120000.player_p7.wav"),
            Path.Combine(_tempDir, "replay_round_5_20261205_120000.json"),
            Path.Combine(_tempDir, "replay_round_5_20261205_120000.sldreplay.zip"),
            Path.Combine(_tempDir, "replay_round_5_20261205_120000.frames.jsonl.sldtmp"),
        };

        string[] allowed = AuditFileGuard.FilterAllowedPaths(candidates).ToArray();
        Assert.Equal(2, allowed.Length);
        Assert.Contains(allowed1, allowed);
        Assert.Contains(allowed2, allowed);
    }

    [Fact]
    public void DangerFileService_RemainsUnrestrictedForRecordingsAndProtectedDirectory()
    {
        string voiceDir = Path.Combine(_tempDir, "VoiceRecords");
        Directory.CreateDirectory(voiceDir);
        string sidecar = Path.Combine(voiceDir, "voice_round_1_20261205_120000.speakers.json");
        File.WriteAllText(sidecar, "{\"version\":2}");

        AuditFileGuard.RegisterProtectedDirectory(voiceDir);

        // Non-root guard blocks it
        Assert.Throws<ProtectedAuditFileException>(() => AuditFileGuard.EnsureAllowedForNonRoot(sidecar));

        // Root danger file service can still list, stat, and read it unrestricted
        var list = DangerFileService.List(voiceDir);
        Assert.Equal(200, list.Status);
        var stat = DangerFileService.Stat(sidecar);
        Assert.Equal(200, stat.Status);
        var read = DangerFileService.Read(sidecar);
        Assert.Equal(200, read.Status);
        var readObj = JObject.FromObject(read.Data!);
        string decoded = Encoding.UTF8.GetString(Convert.FromBase64String((string)readObj["data_base64"]!));
        Assert.Contains("\"version\":2", decoded);
    }

    [Fact]
    public void RegisterProtectedDirectory_ProtectsReplaysDirectoryWithoutMatchingSibling()
    {
        string replaysDir = Path.Combine(_tempDir, "Replays");
        string siblingDir = Path.Combine(_tempDir, "Replays2");
        Directory.CreateDirectory(replaysDir);
        Directory.CreateDirectory(siblingDir);

        AuditFileGuard.RegisterProtectedDirectory(replaysDir);

        Assert.True(AuditFileGuard.IsProtected(replaysDir));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(replaysDir, "replay_round_1_20261205_120000.sldreplay.zip")));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(replaysDir, "replay_round_1_20261205_120000.frames.jsonl.sldtmp")));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(replaysDir, "arbitrary.txt")));
        Assert.False(AuditFileGuard.IsProtected(siblingDir));
        Assert.False(AuditFileGuard.IsProtected(Path.Combine(siblingDir, "notes.txt")));
    }
}
