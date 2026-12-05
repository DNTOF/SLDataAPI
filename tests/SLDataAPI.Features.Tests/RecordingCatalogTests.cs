// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using SLDataAPI.Voice;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class RecordingCatalogTests : IDisposable
{
    private readonly string _tempDir;

    public RecordingCatalogTests()
    {
        Localization.SetLanguage("zh-CN");
        _tempDir = Path.Combine(Path.GetTempPath(), "sldataapi_rec_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* best effort cleanup */ }
    }

    [Theory]
    [InlineData("voice_round_1_20261205_170000", true)]
    [InlineData("voice_round_999999999_20260101_000000", true)]
    [InlineData("voice_round_42_20261205_235959", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData(" voice_round_1_20261205_170000", false)]
    [InlineData("voice_round_1_20261205_170000 ", false)]
    [InlineData("voice_round_1_20261205_170000\n", false)]
    [InlineData("VOICE_ROUND_1_20261205_170000", false)]
    [InlineData("voice_round_1234567890_20261205_170000", false)] // 10 digits > 9
    [InlineData("voice_round__20261205_170000", false)]
    [InlineData("voice_round_1_2026125_170000", false)]
    [InlineData("voice_round_1_20261205_17000", false)]
    [InlineData("voice_round_1_20261205_170000.zip", false)]
    [InlineData("../voice_round_1_20261205_170000", false)]
    [InlineData("sub/voice_round_1_20261205_170000", false)]
    [InlineData("sub\\voice_round_1_20261205_170000", false)]
    [InlineData("replay_round_1_20261205_170000", false)]
    public void IsValidRecordingId_EnforcesExactPattern(string? id, bool expected)
    {
        Assert.Equal(expected, RecordingCatalog.IsValidRecordingId(id));
    }

    [Fact]
    public void PathContainment_PreventsEscapeAndSiblingPrefixConfusion()
    {
        string baseDir = Path.Combine(_tempDir, "VoiceRecords");
        string siblingDir = Path.Combine(_tempDir, "VoiceRecords2");
        Directory.CreateDirectory(baseDir);
        Directory.CreateDirectory(siblingDir);

        Assert.True(RecordingCatalog.IsPathInsideDirectory(baseDir, Path.Combine(baseDir, "voice_round_1_20261205_120000.zip")));
        Assert.False(RecordingCatalog.IsPathInsideDirectory(baseDir, baseDir));
        Assert.False(RecordingCatalog.IsPathInsideDirectory(baseDir, Path.Combine(siblingDir, "voice_round_1_20261205_120000.zip")));
        Assert.False(RecordingCatalog.IsPathInsideDirectory(baseDir, Path.Combine(baseDir, "..", "outside.zip")));
        Assert.False(RecordingCatalog.IsPathInsideDirectory("", Path.Combine(baseDir, "a.zip")));

        var catalog = new RecordingCatalog(baseDir);
        Assert.True(catalog.TryResolveSafeFilePath("voice_round_1_20261205_120000", "zip", out string resolved));
        Assert.Equal(Path.Combine(baseDir, "voice_round_1_20261205_120000.zip"), resolved);
        Assert.False(catalog.TryResolveSafeFilePath("../escape", "zip", out _));
        Assert.False(catalog.TryResolveSafeFilePath("voice_round_1_20261205_120000", "unknown", out _));
    }

    [Fact]
    public void List_ReturnsNewestFirstWithFinalizedInProgressParticipantsPreviewAndSha256()
    {
        string idOld = "voice_round_1_20261205_100000";
        string idMid = "voice_round_2_20261205_110000";
        string idLoose = "voice_round_3_20261205_120000";
        string idCurrent = "voice_round_4_20261205_130000";

        // 1. Old finalized recording: zip only (no preview, no speakers)
        byte[] oldZipBytes = Encoding.UTF8.GetBytes("PK\x03\x04old-zip-content");
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idOld)), oldZipBytes);

        // 2. Mid finalized recording: zip + real 16kHz mono preview WAV + speakers.json
        byte[] midZipBytes = Encoding.UTF8.GetBytes("PK\x03\x04mid-zip-content-longer");
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idMid)), midZipBytes);
        string previewPath = Path.Combine(_tempDir, RecordingFiles.PreviewFileName(idMid));
        WriteValidWav(previewPath, sampleRate: 16000, channels: 1, pcmBytes: 3200);
        string speakersJson = BuildSpeakersJson(idMid, roundNumber: 2, durationMs: 12345, sampleRate: 16000);
        File.WriteAllText(Path.Combine(_tempDir, RecordingFiles.SpeakersFileName(idMid)), speakersJson, new UTF8Encoding(false));

        // 3. Loose files without zip -> in progress (finalized: false)
        File.WriteAllBytes(Path.Combine(_tempDir, idLoose + ".Proximity.wav"), new byte[100]);
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.TimelineFileName(idLoose)), new byte[25]);

        // Unrelated / malformed file must be ignored
        File.WriteAllText(Path.Combine(_tempDir, "notes.txt"), "ignore me");
        File.WriteAllText(Path.Combine(_tempDir, "voice_round_bad.zip"), "ignore me");

        var catalog = new RecordingCatalog(_tempDir);
        RecordingCatalogResult res = catalog.List(limit: 50, recordingEnabled: true, currentRoundBase: idCurrent);

        Assert.True(res.Success);
        Assert.Equal(200, res.Status);
        var data = Assert.IsType<JObject>(res.Data);
        Assert.True(data["dir_configured"]!.Value<bool>());
        Assert.True(data["recording_enabled"]!.Value<bool>());
        Assert.Equal(4, data["count"]!.Value<int>());

        var recs = (JArray)data["recordings"]!;
        Assert.Equal(new[] { idCurrent, idLoose, idMid, idOld }, recs.Select(r => r["id"]!.ToString()).ToArray());

        // Current round (no files yet)
        var rCur = (JObject)recs[0];
        Assert.Equal(4, rCur["round_number"]!.Value<int>());
        Assert.False(rCur["finalized"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, rCur["duration_ms"]!.Type);
        Assert.Equal(0L, rCur["size_bytes"]!.Value<long>());
        Assert.Equal(JTokenType.Null, rCur["sha256"]!.Type);
        Assert.False(rCur["preview_available"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, rCur["preview"]!.Type);
        Assert.False(rCur["speakers_available"]!.Value<bool>());
        Assert.Empty((JArray)rCur["participants"]!);
        Assert.Empty((JArray)rCur["files"]!);

        // Loose in-progress round
        var rLoose = (JObject)recs[1];
        Assert.Equal(3, rLoose["round_number"]!.Value<int>());
        Assert.False(rLoose["finalized"]!.Value<bool>());
        Assert.Equal(125L, rLoose["size_bytes"]!.Value<long>());
        Assert.Equal(JTokenType.Null, rLoose["sha256"]!.Type);
        Assert.False(rLoose["preview_available"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, rLoose["preview"]!.Type);

        // Mid finalized round with preview + speakers
        var rMid = (JObject)recs[2];
        Assert.Equal(2, rMid["round_number"]!.Value<int>());
        Assert.True(rMid["finalized"]!.Value<bool>());
        Assert.Equal(12345L, rMid["duration_ms"]!.Value<long>());
        Assert.Equal(midZipBytes.Length, rMid["size_bytes"]!.Value<long>());
        Assert.Equal(ComputeSha256(midZipBytes), rMid["sha256"]!.ToString());
        Assert.True(rMid["preview_available"]!.Value<bool>());
        var prev = (JObject)rMid["preview"]!;
        Assert.Equal("wav", prev["format"]!.ToString());
        Assert.Equal(16000, prev["sample_rate"]!.Value<int>());
        Assert.Equal(1, prev["channels"]!.Value<int>());
        Assert.Equal(44 + 3200, prev["size_bytes"]!.Value<long>());
        Assert.True(rMid["speakers_available"]!.Value<bool>());
        var parts = (JArray)rMid["participants"]!;
        Assert.Single(parts);
        Assert.Equal(7, parts[0]["player_id"]!.Value<int>());
        Assert.Equal("76561198000000007@steam", parts[0]["userid"]!.ToString());
        Assert.Equal("Alice", parts[0]["nickname"]!.ToString());
        Assert.Equal(1, parts[0]["segments"]!.Value<int>());
        Assert.Equal(2500L, parts[0]["speaking_ms"]!.Value<long>());

        var midFiles = (JArray)rMid["files"]!;
        Assert.Equal(new[] { "zip", "preview", "speakers" }, midFiles.Select(f => f["kind"]!.ToString()).ToArray());

        // started_at parses cleanly as ISO-8601 with offset
        string startedAt = rMid["started_at"]!.ToString();
        Assert.True(DateTimeOffset.TryParse(startedAt, out DateTimeOffset dto));
        Assert.Equal(2026, dto.Year);
        Assert.Equal(12, dto.Month);
        Assert.Equal(5, dto.Day);
        Assert.Equal(11, dto.Hour);

        // Old finalized round (zip only)
        var rOld = (JObject)recs[3];
        Assert.True(rOld["finalized"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, rOld["duration_ms"]!.Type);
        Assert.Equal(ComputeSha256(oldZipBytes), rOld["sha256"]!.ToString());
        Assert.False(rOld["preview_available"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, rOld["preview"]!.Type);
        Assert.False(rOld["speakers_available"]!.Value<bool>());
        Assert.Empty((JArray)rOld["participants"]!);
        var oldFiles = (JArray)rOld["files"]!;
        Assert.Single(oldFiles);
        Assert.Equal("zip", oldFiles[0]["kind"]!.ToString());
    }

    [Fact]
    public void List_Sha256CacheHitsAndInvalidatesOnLengthOrMtimeChange()
    {
        string id = "voice_round_1_20261205_140000";
        string zipPath = Path.Combine(_tempDir, RecordingFiles.ZipFileName(id));
        byte[] content1 = Encoding.UTF8.GetBytes("aaaa-first");
        File.WriteAllBytes(zipPath, content1);
        DateTime t1 = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(zipPath, t1);

        int computeCalls = 0;
        var catalog = new RecordingCatalog(_tempDir, path =>
        {
            computeCalls++;
            return ComputeSha256(File.ReadAllBytes(path));
        });

        // First call computes once
        var r1 = (JObject)catalog.List(50, true).Data!;
        Assert.Equal(1, computeCalls);
        Assert.Equal(ComputeSha256(content1), r1["recordings"]![0]!["sha256"]!.ToString());

        // Second call hits cache (no recompute)
        var r2 = (JObject)catalog.List(50, true).Data!;
        Assert.Equal(1, computeCalls);
        Assert.Equal(ComputeSha256(content1), r2["recordings"]![0]!["sha256"]!.ToString());

        // Same length, different mtime -> cache invalidated
        byte[] content2 = Encoding.UTF8.GetBytes("bbbb-secnd");
        Assert.Equal(content1.Length, content2.Length);
        File.WriteAllBytes(zipPath, content2);
        File.SetLastWriteTimeUtc(zipPath, t1.AddSeconds(5));

        var r3 = (JObject)catalog.List(50, true).Data!;
        Assert.Equal(2, computeCalls);
        Assert.Equal(ComputeSha256(content2), r3["recordings"]![0]!["sha256"]!.ToString());

        // Different length, same mtime -> cache invalidated
        byte[] content3 = Encoding.UTF8.GetBytes("cccc-third-longer");
        File.WriteAllBytes(zipPath, content3);
        File.SetLastWriteTimeUtc(zipPath, t1.AddSeconds(5));

        var r4 = (JObject)catalog.List(50, true).Data!;
        Assert.Equal(3, computeCalls);
        Assert.Equal(ComputeSha256(content3), r4["recordings"]![0]!["sha256"]!.ToString());
    }

    [Fact]
    public void List_RespectsLimitClampAndUnconfiguredDir()
    {
        for (int i = 1; i <= 5; i++)
        {
            string id = $"voice_round_{i}_20261205_10000{i}";
            File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(id)), new byte[] { (byte)i });
        }

        var catalog = new RecordingCatalog(_tempDir);
        var limited = (JObject)catalog.List(limit: 2, recordingEnabled: false).Data!;
        Assert.Equal(2, limited["count"]!.Value<int>());
        Assert.Equal("voice_round_5_20261205_100005", limited["recordings"]![0]!["id"]!.ToString());
        Assert.Equal("voice_round_4_20261205_100004", limited["recordings"]![1]!["id"]!.ToString());

        Assert.Equal(1, RecordingCatalog.ClampLimit(0));
        Assert.Equal(1, RecordingCatalog.ClampLimit(-10));
        Assert.Equal(50, RecordingCatalog.ClampLimit(null));
        Assert.Equal(200, RecordingCatalog.ClampLimit(999));

        var unconfigured = new RecordingCatalog("");
        var empty = (JObject)unconfigured.List(null, false).Data!;
        Assert.False(empty["dir_configured"]!.Value<bool>());
        Assert.Equal(0, empty["count"]!.Value<int>());
    }

    [Fact]
    public void Timeline_HandlesVerbatimSuccessNotFoundNotFinalizedAndMissingSidecar()
    {
        string idOk = "voice_round_1_20261205_150000";
        string idNoSpeakers = "voice_round_2_20261205_150100";
        string idLoose = "voice_round_3_20261205_150200";
        string idActive = "voice_round_4_20261205_150300";
        string idUnknown = "voice_round_9_20261205_150900";

        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idOk)), new byte[] { 1, 2, 3 });
        string expectedJson = BuildSpeakersJson(idOk, roundNumber: 1, durationMs: 4200, sampleRate: 16000);
        File.WriteAllText(Path.Combine(_tempDir, RecordingFiles.SpeakersFileName(idOk)), expectedJson, new UTF8Encoding(false));

        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idNoSpeakers)), new byte[] { 4, 5, 6 });
        File.WriteAllBytes(Path.Combine(_tempDir, idLoose + ".Proximity.wav"), new byte[] { 7, 8 });

        var catalog = new RecordingCatalog(_tempDir);

        // Invalid ID -> 400 invalid_recording_id
        var bad = catalog.GetTimeline("../bad");
        Assert.Equal(400, bad.Status);
        Assert.Equal(Localization.CodeInvalidRecordingId, bad.Code);

        // Unknown -> 404 recording_not_found
        var missing = catalog.GetTimeline(idUnknown, idActive);
        Assert.Equal(404, missing.Status);
        Assert.Equal(Localization.CodeRecordingNotFound, missing.Code);

        // In progress (loose files) -> 409 recording_not_finalized
        var loose = catalog.GetTimeline(idLoose, idActive);
        Assert.Equal(409, loose.Status);
        Assert.Equal(Localization.CodeRecordingNotFinalized, loose.Code);

        // In progress (active current round, no files) -> 409 recording_not_finalized
        var active = catalog.GetTimeline(idActive, idActive);
        Assert.Equal(409, active.Status);
        Assert.Equal(Localization.CodeRecordingNotFinalized, active.Code);

        // Finalized without speakers.json -> 404 recording_speakers_missing
        var noSpk = catalog.GetTimeline(idNoSpeakers, idActive);
        Assert.Equal(404, noSpk.Status);
        Assert.Equal(Localization.CodeRecordingSpeakersMissing, noSpk.Code);

        // Finalized with speakers.json -> 200 verbatim object
        var ok = catalog.GetTimeline(idOk, idActive);
        Assert.Equal(200, ok.Status);
        var obj = Assert.IsType<JObject>(ok.Data);
        Assert.Equal(1, obj["version"]!.Value<int>());
        Assert.Equal("round_wall_ms", obj["timebase"]!.ToString());
        Assert.Equal(4200L, obj["duration_ms"]!.Value<long>());
        Assert.Single((JArray)obj["segments"]!);
    }

    [Fact]
    public void ReadChunk_StreamsAllKindsEnforcesCapRangeAndFinalization()
    {
        string idOk = "voice_round_1_20261205_160000";
        string idNoPreview = "voice_round_2_20261205_160100";
        string idActive = "voice_round_3_20261205_160200";

        byte[] zipData = Enumerable.Range(0, 200).Select(i => (byte)(i & 0xFF)).ToArray();
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idOk)), zipData);
        WriteValidWav(Path.Combine(_tempDir, RecordingFiles.PreviewFileName(idOk)), 16000, 1, 64);
        File.WriteAllText(Path.Combine(_tempDir, RecordingFiles.SpeakersFileName(idOk)), "{\"version\":1}", new UTF8Encoding(false));

        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idNoPreview)), new byte[] { 1, 2 });

        var catalog = new RecordingCatalog(_tempDir);

        // Chunk > cap -> 413 danger_chunk_too_large with limit_bytes
        int cap = DangerLimits.MinRecordingChunkBytes; // 65536
        var tooBig = catalog.ReadChunk(idOk, "zip", 0, cap + 1, cap, idActive);
        Assert.Equal(413, tooBig.Status);
        Assert.Equal(Localization.CodeDangerChunkTooLarge, tooBig.Code);
        JObject tooBigData = JObject.FromObject(tooBig.Data!);
        Assert.Equal(cap, tooBigData["limit_bytes"]!.Value<int>());

        // Multi-chunk read reassembles exact zip bytes
        var c1 = catalog.ReadChunk(idOk, "zip", 0, 120, cap, idActive);
        Assert.Equal(200, c1.Status);
        JObject d1 = JObject.FromObject(c1.Data!);
        Assert.Equal(idOk, d1["id"]!.ToString());
        Assert.Equal("zip", d1["file"]!.ToString());
        Assert.Equal(0L, d1["offset"]!.Value<long>());
        Assert.Equal(120, d1["length"]!.Value<int>());
        Assert.Equal(120L, d1["next_offset"]!.Value<long>());
        Assert.Equal(200L, d1["total_bytes"]!.Value<long>());
        Assert.False(d1["eof"]!.Value<bool>());
        Assert.Equal("application/zip", d1["content_type"]!.ToString());

        var c2 = catalog.ReadChunk(idOk, "zip", 120, 120, cap, idActive);
        Assert.Equal(200, c2.Status);
        JObject d2 = JObject.FromObject(c2.Data!);
        Assert.Equal(80, d2["length"]!.Value<int>());
        Assert.Equal(200L, d2["next_offset"]!.Value<long>());
        Assert.True(d2["eof"]!.Value<bool>());

        byte[] reassembled = Convert.FromBase64String(d1["data_base64"]!.ToString())
            .Concat(Convert.FromBase64String(d2["data_base64"]!.ToString()))
            .ToArray();
        Assert.Equal(zipData, reassembled);

        // offset == total_bytes -> 200 eof empty
        var atEof = catalog.ReadChunk(idOk, "zip", 200, 10, cap, idActive);
        Assert.Equal(200, atEof.Status);
        JObject dEof = JObject.FromObject(atEof.Data!);
        Assert.Equal(0, dEof["length"]!.Value<int>());
        Assert.True(dEof["eof"]!.Value<bool>());

        // offset > total_bytes -> 416 range_not_satisfiable
        var pastEof = catalog.ReadChunk(idOk, "zip", 201, 10, cap, idActive);
        Assert.Equal(416, pastEof.Status);
        Assert.Equal(Localization.CodeRangeNotSatisfiable, pastEof.Code);

        // preview & speakers content types
        var prevChunk = catalog.ReadChunk(idOk, "preview", 0, null, cap, idActive);
        Assert.Equal(200, prevChunk.Status);
        Assert.Equal("audio/wav", JObject.FromObject(prevChunk.Data!)["content_type"]!.ToString());

        var spkChunk = catalog.ReadChunk(idOk, "speakers", 0, null, cap, idActive);
        Assert.Equal(200, spkChunk.Status);
        Assert.Equal("application/json", JObject.FromObject(spkChunk.Data!)["content_type"]!.ToString());

        // Not finalized -> 409 recording_not_finalized
        var notFin = catalog.ReadChunk(idActive, "zip", 0, 10, cap, idActive);
        Assert.Equal(409, notFin.Status);
        Assert.Equal(Localization.CodeRecordingNotFinalized, notFin.Code);

        // Missing file on finalized round -> 404 recording_file_missing
        var missingPreview = catalog.ReadChunk(idNoPreview, "preview", 0, 10, cap, idActive);
        Assert.Equal(404, missingPreview.Status);
        Assert.Equal(Localization.CodeRecordingFileMissing, missingPreview.Code);

        // Invalid id & invalid file kind
        Assert.Equal(Localization.CodeInvalidRecordingId, catalog.ReadChunk("bad_id", "zip", 0, 10, cap).Code);
        Assert.Equal(400, catalog.ReadChunk(idOk, "timeline", 0, 10, cap).Status);
    }

    [Fact]
    public void ResolveFileForStream_AllowsPreviewAndZipRejectsSpeakersAndSetsDisposition()
    {
        string idOk = "voice_round_1_20261205_170000";
        string idNoPreview = "voice_round_2_20261205_170100";
        string idActive = "voice_round_3_20261205_170200";

        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idOk)), new byte[] { 1, 2, 3 });
        WriteValidWav(Path.Combine(_tempDir, RecordingFiles.PreviewFileName(idOk)), 16000, 1, 32);
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idNoPreview)), new byte[] { 4 });

        var catalog = new RecordingCatalog(_tempDir);

        var zipRes = catalog.ResolveFileForStream(idOk, "zip", idActive);
        Assert.True(zipRes.Success);
        Assert.Equal("application/zip", zipRes.ContentType);
        Assert.Equal($"attachment; filename=\"{idOk}.zip\"", zipRes.ContentDisposition);

        var prevRes = catalog.ResolveFileForStream(idOk, "preview", idActive);
        Assert.True(prevRes.Success);
        Assert.Equal("audio/wav", prevRes.ContentType);
        Assert.Equal("inline", prevRes.ContentDisposition);

        // speakers is not a streamable kind -> 400
        var spkRes = catalog.ResolveFileForStream(idOk, "speakers", idActive);
        Assert.False(spkRes.Success);
        Assert.Equal(400, spkRes.ErrorStatus);

        // in progress -> 409 recording_not_finalized
        var activeRes = catalog.ResolveFileForStream(idActive, "preview", idActive);
        Assert.False(activeRes.Success);
        Assert.Equal(409, activeRes.ErrorStatus);
        Assert.Equal(Localization.CodeRecordingNotFinalized, activeRes.ErrorCode);

        // finalized but preview missing -> 404 recording_file_missing
        var missPrev = catalog.ResolveFileForStream(idNoPreview, "preview", idActive);
        Assert.False(missPrev.Success);
        Assert.Equal(404, missPrev.ErrorStatus);
        Assert.Equal(Localization.CodeRecordingFileMissing, missPrev.ErrorCode);
    }

    private static string BuildSpeakersJson(string id, int roundNumber, long durationMs, int sampleRate)
    {
        var builder = new SpeakerTimelineBuilder();
        var snap = new SpeakerSnapshot(
            playerId: 7,
            userId: "76561198000000007@steam",
            nickname: "Alice",
            roleCode: "Scientist",
            role: "科学家",
            teamCode: "FoundationForces",
            team: "基金会",
            zoneCode: "LightContainment",
            zone: "轻收容区",
            roomCode: "LczClassDSpawn",
            room: "LczClassDSpawn",
            health: 100f,
            items: new[] { new SpeakerItem("KeycardScientist", "KeycardScientist", 101) });
        builder.OnFrame(1u, 7, "Alice", "76561198000000007@steam", "Proximity", 1000.0, 2500.0, () => snap);
        builder.CloseAll(durationMs);

        return builder.ToJObject(
                sampleRate,
                durationMs,
                roundNumber,
                new DateTime(2026, 12, 5, 11, 0, 0, DateTimeKind.Local),
                RecordingFiles.PreviewFileName(id))
            .ToString(Newtonsoft.Json.Formatting.None);
    }

    private static void WriteValidWav(string path, int sampleRate, int channels, int pcmBytes)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        uint dataSize = (uint)pcmBytes;
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36u + dataSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16u);
        bw.Write((ushort)1);
        bw.Write((ushort)channels);
        bw.Write((uint)sampleRate);
        bw.Write((uint)(sampleRate * channels * 2));
        bw.Write((ushort)(channels * 2));
        bw.Write((ushort)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataSize);
        bw.Write(new byte[pcmBytes]);
    }

    private static string ComputeSha256(byte[] data)
    {
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(data);
        return string.Concat(hash.Select(b => b.ToString("x2")));
    }
}
