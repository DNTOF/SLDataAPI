// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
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
    [InlineData("voice_round_1234567890_20261205_170000", false)]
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
        Assert.True(catalog.TryResolveSafeTrackPath("voice_round_1_20261205_120000", "p7", out string resolvedTrack));
        Assert.Equal(Path.Combine(baseDir, "voice_round_1_20261205_120000.player_p7.wav"), resolvedTrack);
        Assert.False(catalog.TryResolveSafeTrackPath("voice_round_1_20261205_120000", "../evil", out _));
        Assert.False(catalog.TryResolveSafeFilePath("../escape", "zip", out _));
        Assert.False(catalog.TryResolveSafeFilePath("voice_round_1_20261205_120000", "preview", out _));
    }

    [Fact]
    public void List_ReturnsPlayerTracksLegacyChannelsAndInProgressWithSummedSizeAndNoPreview()
    {
        string idLegacy = "voice_round_1_20261205_100000";
        string idV2 = "voice_round_2_20261205_110000";
        string idLoose = "voice_round_3_20261205_120000";
        string idCurrent = "voice_round_4_20261205_130000";

        // 1. Legacy 2.6.3 zip only (no speakers.json, no player tracks) -> layout: legacy_channels
        byte[] legacyZipBytes = Encoding.UTF8.GetBytes("PK\x03\x04legacy-zip-content");
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idLegacy)), legacyZipBytes);

        // 2. Finalized v2 player_tracks round: zip + loose player tracks + speakers.json v2
        byte[] v2ZipBytes = Encoding.UTF8.GetBytes("PK\x03\x04v2-zip-content-longer");
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idV2)), v2ZipBytes);
        var (p7Bytes, p12Bytes, speakersBytes) = CreateV2RecordingFiles(idV2, roundNumber: 2, durationMs: 200);

        // 3. Loose files without zip -> in progress (finalized: false, layout: null)
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.TrackFileName(idLoose, "p5")), new byte[100]);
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
        Assert.Equal(new[] { idCurrent, idLoose, idV2, idLegacy }, recs.Select(r => r["id"]!.ToString()).ToArray());

        // Verify preview_available / preview are completely gone from every item
        foreach (JObject r in recs)
        {
            Assert.Null(r["preview_available"]);
            Assert.Null(r["preview"]);
        }

        // Current round (no files yet)
        var rCur = (JObject)recs[0];
        Assert.Equal(4, rCur["round_number"]!.Value<int>());
        Assert.False(rCur["finalized"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, rCur["layout"]!.Type);
        Assert.Equal(JTokenType.Null, rCur["duration_ms"]!.Type);
        Assert.Equal(0L, rCur["size_bytes"]!.Value<long>());
        Assert.Equal(JTokenType.Null, rCur["sha256"]!.Type);
        Assert.False(rCur["mix_available"]!.Value<bool>());
        Assert.False(rCur["speakers_available"]!.Value<bool>());
        Assert.Empty((JArray)rCur["participants"]!);
        Assert.Empty((JArray)rCur["tracks"]!);
        Assert.Equal(JTokenType.Null, rCur["files"]!["zip"]!.Type);
        Assert.Equal(JTokenType.Null, rCur["files"]!["speakers"]!.Type);

        // Loose in-progress round
        var rLoose = (JObject)recs[1];
        Assert.False(rLoose["finalized"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, rLoose["layout"]!.Type);
        Assert.Equal(125L, rLoose["size_bytes"]!.Value<long>());
        Assert.False(rLoose["mix_available"]!.Value<bool>());

        // Finalized v2 player_tracks round
        var rV2 = (JObject)recs[2];
        Assert.Equal(2, rV2["round_number"]!.Value<int>());
        Assert.True(rV2["finalized"]!.Value<bool>());
        Assert.Equal("player_tracks", rV2["layout"]!.ToString());
        Assert.Equal(200L, rV2["duration_ms"]!.Value<long>());
        Assert.Equal(v2ZipBytes.Length + p7Bytes.Length + p12Bytes.Length + speakersBytes.Length, rV2["size_bytes"]!.Value<long>());
        Assert.Equal(ComputeSha256(v2ZipBytes), rV2["sha256"]!.ToString());
        Assert.True(rV2["mix_available"]!.Value<bool>());
        Assert.True(rV2["speakers_available"]!.Value<bool>());

        var tracks = (JArray)rV2["tracks"]!;
        Assert.Equal(2, tracks.Count);
        Assert.Equal(new[] { "track_id", "player_id", "nickname", "samples", "duration_ms", "size_bytes", "sha256" },
            ((JObject)tracks[0]).Properties().Select(p => p.Name).ToArray());
        Assert.Equal("p7", tracks[0]["track_id"]!.ToString());
        Assert.Equal(7, tracks[0]["player_id"]!.Value<int>());
        Assert.Equal("Alice", tracks[0]["nickname"]!.ToString());
        Assert.Equal(480L, tracks[0]["samples"]!.Value<long>());
        Assert.Equal(10L, tracks[0]["duration_ms"]!.Value<long>());
        Assert.Equal(p7Bytes.Length, tracks[0]["size_bytes"]!.Value<long>());
        Assert.Equal(ComputeSha256(p7Bytes), tracks[0]["sha256"]!.ToString());

        var parts = (JArray)rV2["participants"]!;
        Assert.Equal(2, parts.Count);
        Assert.Equal("p7", parts[0]["track_id"]!.ToString());
        Assert.Equal("p12", parts[1]["track_id"]!.ToString());

        var filesObj = (JObject)rV2["files"]!;
        Assert.Equal(new[] { "zip", "speakers" }, filesObj.Properties().Select(p => p.Name).ToArray());
        Assert.Equal(RecordingFiles.ZipFileName(idV2), filesObj["zip"]!["file"]!.ToString());
        Assert.Equal(v2ZipBytes.Length, filesObj["zip"]!["size_bytes"]!.Value<long>());
        Assert.Equal(RecordingFiles.SpeakersFileName(idV2), filesObj["speakers"]!["file"]!.ToString());
        Assert.Equal(speakersBytes.Length, filesObj["speakers"]!["size_bytes"]!.Value<long>());

        // Legacy 2.6.3 round (zip only)
        var rLeg = (JObject)recs[3];
        Assert.True(rLeg["finalized"]!.Value<bool>());
        Assert.Equal("legacy_channels", rLeg["layout"]!.ToString());
        Assert.Equal(JTokenType.Null, rLeg["duration_ms"]!.Type);
        Assert.Equal(legacyZipBytes.Length, rLeg["size_bytes"]!.Value<long>());
        Assert.Equal(ComputeSha256(legacyZipBytes), rLeg["sha256"]!.ToString());
        Assert.False(rLeg["mix_available"]!.Value<bool>());
        Assert.False(rLeg["speakers_available"]!.Value<bool>());
        Assert.Empty((JArray)rLeg["participants"]!);
        Assert.Empty((JArray)rLeg["tracks"]!);
        Assert.Equal(RecordingFiles.ZipFileName(idLegacy), rLeg["files"]!["zip"]!["file"]!.ToString());
        Assert.Equal(JTokenType.Null, rLeg["files"]!["speakers"]!.Type);
    }

    [Fact]
    public void ListAndMix_CacheSpeakersIndexByLengthAndMtime_AndSha256ByLengthAndMtime()
    {
        string id = "voice_round_1_20261205_140000";
        string zipPath = Path.Combine(_tempDir, RecordingFiles.ZipFileName(id));
        byte[] zip1 = Encoding.UTF8.GetBytes("aaaa-first");
        File.WriteAllBytes(zipPath, zip1);
        DateTime t1 = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(zipPath, t1);

        CreateV2RecordingFiles(id, roundNumber: 1, durationMs: 100);
        string speakersPath = Path.Combine(_tempDir, RecordingFiles.SpeakersFileName(id));
        File.SetLastWriteTimeUtc(speakersPath, t1);

        int shaCalls = 0;
        int speakersReadCalls = 0;
        var catalog = new RecordingCatalog(
            _tempDir,
            path => { shaCalls++; return ComputeSha256(File.ReadAllBytes(path)); },
            path => { speakersReadCalls++; return File.ReadAllText(path, Encoding.UTF8); });

        // First List parses speakers + computes sha256 once
        catalog.List(50, true);
        Assert.Equal(1, shaCalls);
        Assert.Equal(1, speakersReadCalls);

        // Second List and mix read_chunk hit cache
        catalog.List(50, true);
        var mixRes = catalog.ReadChunk(id, "mix", 0, 64, DangerLimits.MinRecordingChunkBytes);
        Assert.Equal(200, mixRes.Status);
        Assert.Equal(1, shaCalls);
        Assert.Equal(1, speakersReadCalls);

        // Change speakers mtime -> invalidates speakers index cache
        File.SetLastWriteTimeUtc(speakersPath, t1.AddSeconds(5));
        catalog.ReadChunk(id, "mix", 0, 64, DangerLimits.MinRecordingChunkBytes);
        Assert.Equal(2, speakersReadCalls);

        // Change zip length -> invalidates sha256 cache
        File.WriteAllBytes(zipPath, Encoding.UTF8.GetBytes("bbbb-longer-zip"));
        File.SetLastWriteTimeUtc(zipPath, t1);
        catalog.List(50, true);
        Assert.Equal(2, shaCalls);
    }

    [Fact]
    public void Timeline_SupportsVerbatimV2_IncludeExcludeUnknownIds_AndLegacyErrors()
    {
        string idV2 = "voice_round_1_20261205_150000";
        string idLegacy = "voice_round_2_20261205_150100";
        string idLoose = "voice_round_3_20261205_150200";
        string idActive = "voice_round_4_20261205_150300";
        string idUnknown = "voice_round_9_20261205_150900";

        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idV2)), new byte[] { 1, 2, 3 });
        CreateV2RecordingFiles(idV2, roundNumber: 1, durationMs: 200);
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idLegacy)), new byte[] { 4, 5, 6 });
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.TrackFileName(idLoose, "p1")), new byte[] { 7, 8 });

        var catalog = new RecordingCatalog(_tempDir);

        Assert.Equal(Localization.CodeInvalidRecordingId, catalog.GetTimeline("../bad").Code);
        Assert.Equal(Localization.CodeRecordingNotFound, catalog.GetTimeline(idUnknown, currentRoundBase: idActive).Code);
        Assert.Equal(Localization.CodeRecordingNotFinalized, catalog.GetTimeline(idLoose, currentRoundBase: idActive).Code);
        Assert.Equal(Localization.CodeRecordingNotFinalized, catalog.GetTimeline(idActive, currentRoundBase: idActive).Code);
        Assert.Equal(Localization.CodeRecordingSpeakersMissing, catalog.GetTimeline(idLegacy, currentRoundBase: idActive).Code);

        // Verbatim v2 speakers.json when include/exclude omitted
        var ok = catalog.GetTimeline(idV2, currentRoundBase: idActive);
        Assert.Equal(200, ok.Status);
        var obj = Assert.IsType<JObject>(ok.Data);
        Assert.Equal(2, obj["version"]!.Value<int>());
        Assert.Equal("player_tracks", obj["layout"]!.ToString());
        Assert.Equal(2, ((JArray)obj["segments"]!).Count);
        Assert.Null(obj["unknown_ids"]);

        // With include/exclude -> filters segments and reports unknown_ids
        var filtered = catalog.GetTimeline(idV2, include: new[] { "7", "p999" }, exclude: null, currentRoundBase: idActive);
        Assert.Equal(200, filtered.Status);
        var fObj = Assert.IsType<JObject>(filtered.Data);
        var fSegs = (JArray)fObj["segments"]!;
        Assert.Single(fSegs);
        Assert.Equal("p7", fSegs[0]["track_id"]!.ToString());
        Assert.Equal(new[] { "p999" }, ((JArray)fObj["unknown_ids"]!).Select(x => x.ToString()).ToArray());
    }

    [Fact]
    public void ReadChunk_SupportsMixTrackZipSpeakers_RejectsPreview_AndHandlesLegacyErrors()
    {
        string idV2 = "voice_round_1_20261205_160000";
        string idLegacy = "voice_round_2_20261205_160100";
        string idActive = "voice_round_3_20261205_160200";

        byte[] zipData = Enumerable.Range(0, 200).Select(i => (byte)(i & 0xFF)).ToArray();
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idV2)), zipData);
        var (p7Bytes, _, _) = CreateV2RecordingFiles(idV2, roundNumber: 1, durationMs: 50);

        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idLegacy)), new byte[] { 1, 2 });

        var catalog = new RecordingCatalog(_tempDir);
        int cap = DangerLimits.MinRecordingChunkBytes;

        // file: "preview" is removed -> 400 listing valid values
        var badPreview = catalog.ReadChunk(idV2, "preview", 0, 100, cap, currentRoundBase: idActive);
        Assert.Equal(400, badPreview.Status);
        Assert.Contains("mix", badPreview.Message);
        Assert.Contains("track", badPreview.Message);

        // file: "mix" returns deterministic WAV with total_bytes = 44 + 50*48*2 = 4844 and unknown_ids
        long expectedMixTotal = 44L + 50L * 48L * 2L;
        var m1 = catalog.ReadChunk(idV2, "mix", 0, 1001, cap, include: new[] { "p7", "ghost" }, currentRoundBase: idActive);
        Assert.Equal(200, m1.Status);
        JObject dm1 = JObject.FromObject(m1.Data!);
        Assert.Equal("audio/wav", dm1["content_type"]!.ToString());
        Assert.Equal(expectedMixTotal, dm1["total_bytes"]!.Value<long>());
        Assert.Equal(1001, dm1["length"]!.Value<int>());
        Assert.False(dm1["eof"]!.Value<bool>());
        Assert.Equal(new[] { "ghost" }, ((JArray)dm1["unknown_ids"]!).Select(x => x.ToString()).ToArray());

        // Read remainder starting at odd offset 1001 -> reassembles exact full mix WAV
        var m2 = catalog.ReadChunk(idV2, "mix", 1001, 10000, cap, include: new[] { "p7", "ghost" }, currentRoundBase: idActive);
        Assert.Equal(200, m2.Status);
        JObject dm2 = JObject.FromObject(m2.Data!);
        Assert.True(dm2["eof"]!.Value<bool>());
        byte[] chunkedMix = Convert.FromBase64String(dm1["data_base64"]!.ToString())
            .Concat(Convert.FromBase64String(dm2["data_base64"]!.ToString()))
            .ToArray();

        var mFull = catalog.ReadChunk(idV2, "mix", 0, (int)expectedMixTotal, cap, include: new[] { "p7" }, currentRoundBase: idActive);
        byte[] wholeMix = Convert.FromBase64String(JObject.FromObject(mFull.Data!)["data_base64"]!.ToString());
        Assert.Equal(wholeMix, chunkedMix);

        // Past EOF on mix -> 416 range_not_satisfiable
        var mixPast = catalog.ReadChunk(idV2, "mix", expectedMixTotal + 1, 10, cap, currentRoundBase: idActive);
        Assert.Equal(416, mixPast.Status);
        Assert.Equal(Localization.CodeRangeNotSatisfiable, mixPast.Code);

        // Mix on legacy zip -> 409 recording_mix_unavailable
        var legMix = catalog.ReadChunk(idLegacy, "mix", 0, 100, cap, currentRoundBase: idActive);
        Assert.Equal(409, legMix.Status);
        Assert.Equal(Localization.CodeRecordingMixUnavailable, legMix.Code);

        // file: "track" -> exact track WAV bytes + track_id
        var tRes = catalog.ReadChunk(idV2, "track", 0, cap, cap, trackId: "p7", currentRoundBase: idActive);
        Assert.Equal(200, tRes.Status);
        JObject dt = JObject.FromObject(tRes.Data!);
        Assert.Equal("audio/wav", dt["content_type"]!.ToString());
        Assert.Equal("p7", dt["track_id"]!.ToString());
        Assert.Equal(p7Bytes, Convert.FromBase64String(dt["data_base64"]!.ToString()));

        // Track errors: missing track_id -> 400; nonexistent track -> 404 recording_track_not_found
        Assert.Equal(400, catalog.ReadChunk(idV2, "track", 0, 100, cap, trackId: null).Status);
        Assert.Equal(400, catalog.ReadChunk(idV2, "track", 0, 100, cap, trackId: "../p7").Status);
        var noTrack = catalog.ReadChunk(idV2, "track", 0, 100, cap, trackId: "p999", currentRoundBase: idActive);
        Assert.Equal(404, noTrack.Status);
        Assert.Equal(Localization.CodeRecordingTrackNotFound, noTrack.Code);
        var legTrack = catalog.ReadChunk(idLegacy, "track", 0, 100, cap, trackId: "p7", currentRoundBase: idActive);
        Assert.Equal(404, legTrack.Status);
        Assert.Equal(Localization.CodeRecordingTrackNotFound, legTrack.Code);

        // zip & speakers still work; legacy zip downloadable
        var zRes = catalog.ReadChunk(idV2, "zip", 0, cap, cap, currentRoundBase: idActive);
        Assert.Equal(200, zRes.Status);
        Assert.Equal("application/zip", JObject.FromObject(zRes.Data!)["content_type"]!.ToString());
        Assert.Equal(200, catalog.ReadChunk(idLegacy, "zip", 0, cap, cap, currentRoundBase: idActive).Status);

        var spkRes = catalog.ReadChunk(idV2, "speakers", 0, cap, cap, currentRoundBase: idActive);
        Assert.Equal(200, spkRes.Status);
        Assert.Equal("application/json", JObject.FromObject(spkRes.Data!)["content_type"]!.ToString());

        // Chunk > cap -> 413 danger_chunk_too_large
        var tooBig = catalog.ReadChunk(idV2, "zip", 0, cap + 1, cap, currentRoundBase: idActive);
        Assert.Equal(413, tooBig.Status);
        Assert.Equal(Localization.CodeDangerChunkTooLarge, tooBig.Code);

        // In-progress -> 409 recording_not_finalized
        var notFin = catalog.ReadChunk(idActive, "mix", 0, 10, cap, currentRoundBase: idActive);
        Assert.Equal(409, notFin.Status);
        Assert.Equal(Localization.CodeRecordingNotFinalized, notFin.Code);
    }

    [Fact]
    public void ResolveFileForStream_SupportsMixTrackZipWithAttachmentDispositionsAndRejectsPreviewSpeakers()
    {
        string idV2 = "voice_round_1_20261205_170000";
        string idLegacy = "voice_round_2_20261205_170100";
        string idActive = "voice_round_3_20261205_170200";

        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idV2)), new byte[] { 1, 2, 3 });
        CreateV2RecordingFiles(idV2, roundNumber: 1, durationMs: 100);
        File.WriteAllBytes(Path.Combine(_tempDir, RecordingFiles.ZipFileName(idLegacy)), new byte[] { 4 });

        var catalog = new RecordingCatalog(_tempDir);

        // mix
        var mixRes = catalog.ResolveFileForStream(idV2, "mix", include: new[] { "p7", "unknown_ignored" }, currentRoundBase: idActive);
        Assert.True(mixRes.Success);
        Assert.True(mixRes.IsMix);
        Assert.Equal("audio/wav", mixRes.ContentType);
        Assert.Equal($"attachment; filename=\"{idV2}.mix.wav\"", mixRes.ContentDisposition);
        Assert.Equal(44L + 100L * 48L * 2L, mixRes.MixPlan!.TotalBytes);

        // track
        var trackRes = catalog.ResolveFileForStream(idV2, "track", trackId: "p7", currentRoundBase: idActive);
        Assert.True(trackRes.Success);
        Assert.False(trackRes.IsMix);
        Assert.Equal("audio/wav", trackRes.ContentType);
        Assert.Equal($"attachment; filename=\"{idV2}.player_p7.wav\"", trackRes.ContentDisposition);

        // zip (both v2 and legacy)
        var zipRes = catalog.ResolveFileForStream(idV2, "zip", currentRoundBase: idActive);
        Assert.True(zipRes.Success);
        Assert.Equal("application/zip", zipRes.ContentType);
        Assert.Equal($"attachment; filename=\"{idV2}.zip\"", zipRes.ContentDisposition);

        var legacyZipRes = catalog.ResolveFileForStream(idLegacy, "zip", currentRoundBase: idActive);
        Assert.True(legacyZipRes.Success);

        // preview and speakers rejected -> 400
        Assert.Equal(400, catalog.ResolveFileForStream(idV2, "preview", currentRoundBase: idActive).ErrorStatus);
        Assert.Equal(400, catalog.ResolveFileForStream(idV2, "speakers", currentRoundBase: idActive).ErrorStatus);

        // legacy mix -> 409 recording_mix_unavailable
        var legacyMix = catalog.ResolveFileForStream(idLegacy, "mix", currentRoundBase: idActive);
        Assert.False(legacyMix.Success);
        Assert.Equal(409, legacyMix.ErrorStatus);
        Assert.Equal(Localization.CodeRecordingMixUnavailable, legacyMix.ErrorCode);

        // missing track -> 404 recording_track_not_found
        var missingTrack = catalog.ResolveFileForStream(idV2, "track", trackId: "p999", currentRoundBase: idActive);
        Assert.False(missingTrack.Success);
        Assert.Equal(404, missingTrack.ErrorStatus);
        Assert.Equal(Localization.CodeRecordingTrackNotFound, missingTrack.ErrorCode);

        // in progress -> 409 recording_not_finalized
        var activeRes = catalog.ResolveFileForStream(idActive, "mix", currentRoundBase: idActive);
        Assert.False(activeRes.Success);
        Assert.Equal(409, activeRes.ErrorStatus);
        Assert.Equal(Localization.CodeRecordingNotFinalized, activeRes.ErrorCode);
    }

    private (byte[] P7Bytes, byte[] P12Bytes, byte[] SpeakersBytes) CreateV2RecordingFiles(string id, int roundNumber, long durationMs)
    {
        short[] p7Samples = Enumerable.Repeat((short)8000, 480).ToArray();
        short[] p12Samples = Enumerable.Repeat((short)6000, 480).ToArray();

        string p7Path = Path.Combine(_tempDir, RecordingFiles.TrackFileName(id, "p7"));
        string p12Path = Path.Combine(_tempDir, RecordingFiles.TrackFileName(id, "p12"));
        byte[] p7Bytes = WriteTrackWav(p7Path, p7Samples);
        byte[] p12Bytes = WriteTrackWav(p12Path, p12Samples);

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
        builder.OnFrame(1u, 7, "Alice", "76561198000000007@steam", "Proximity", 10.0, 0, 480, () => snap);
        builder.OnFrame(2u, 12, "Bob", "76561198000000012@steam", "Radio", 15.0, 0, 480, null);
        builder.CloseAll(durationMs);

        var trackMetas = new[]
        {
            new SpeakerTrackMeta("p7", 7, "76561198000000007@steam", "Alice", RecordingFiles.TrackFileName(id, "p7"), 480, p7Bytes.Length, ComputeSha256(p7Bytes)),
            new SpeakerTrackMeta("p12", 12, "76561198000000012@steam", "Bob", RecordingFiles.TrackFileName(id, "p12"), 480, p12Bytes.Length, ComputeSha256(p12Bytes)),
        };

        string speakersJson = builder.ToJObject(
                durationMs,
                roundNumber,
                new DateTime(2026, 12, 5, 3, 0, 0, DateTimeKind.Utc),
                trackMetas,
                id)
            .ToString(Newtonsoft.Json.Formatting.None);
        string speakersPath = Path.Combine(_tempDir, RecordingFiles.SpeakersFileName(id));
        byte[] speakersBytes = new UTF8Encoding(false).GetBytes(speakersJson);
        File.WriteAllBytes(speakersPath, speakersBytes);
        return (p7Bytes, p12Bytes, speakersBytes);
    }

    private static byte[] WriteTrackWav(string path, short[] samples)
    {
        byte[] header = RecordingMixer.BuildWavHeader(samples.Length);
        byte[] all = new byte[header.Length + samples.Length * 2];
        Buffer.BlockCopy(header, 0, all, 0, header.Length);
        for (int i = 0; i < samples.Length; i++)
        {
            all[44 + i * 2] = (byte)(samples[i] & 0xFF);
            all[44 + i * 2 + 1] = (byte)((samples[i] >> 8) & 0xFF);
        }
        File.WriteAllBytes(path, all);
        return all;
    }

    private static string ComputeSha256(byte[] data)
    {
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(data);
        return string.Concat(hash.Select(b => b.ToString("x2")));
    }
}
