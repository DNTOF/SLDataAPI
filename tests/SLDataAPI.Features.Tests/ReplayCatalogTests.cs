// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Replay;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ReplayCatalogTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
    private readonly string _tempDir;

    public ReplayCatalogTests()
    {
        Localization.SetLanguage("zh-CN");
        _tempDir = Path.Combine(Path.GetTempPath(), "sldataapi_replay_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void List_ReturnsFinalizedWithMetadataAndInProgressWithMinimalFieldsOnly()
    {
        string idOld = "replay_round_1_20261205_100000";
        string idNew = "replay_round_2_20261205_110000";
        string idLoose = "replay_round_3_20261205_120000";
        string idCurrent = "replay_round_4_20261205_130000";

        var (_, _, zipOldBytes) = CreateReplayZip(idOld, roundNumber: 1, durationMs: 60000, truncated: false);
        var (_, _, zipNewBytes) = CreateReplayZip(idNew, roundNumber: 2, durationMs: 120000, truncated: true);

        // Loose temp file without zip -> in-progress
        File.WriteAllBytes(Path.Combine(_tempDir, ReplayFiles.FramesTempFileName(idLoose)), new byte[321]);

        // Unrelated & malformed files ignored
        File.WriteAllText(Path.Combine(_tempDir, "notes.txt"), "ignore");
        File.WriteAllText(Path.Combine(_tempDir, "replay_round_bad.sldreplay.zip"), "ignore");

        var catalog = new ReplayCatalog(_tempDir);
        ReplayCatalogResult res = catalog.List(limit: 50, replayRecordingEnabled: true, currentRoundBase: idCurrent);

        Assert.True(res.Success);
        Assert.Equal(200, res.Status);
        var data = Assert.IsType<JObject>(res.Data);
        Assert.True(data["dir_configured"]!.Value<bool>());
        Assert.True(data["recording_enabled"]!.Value<bool>());
        Assert.Equal(4, data["count"]!.Value<int>());

        var items = (JArray)data["items"]!;
        Assert.Equal(new[] { idCurrent, idLoose, idNew, idOld }, items.Select(x => x["id"]!.ToString()).ToArray());

        // In-progress items have ONLY id/round_number/started_at/finalized/size_bytes
        string[] expectedInProgressProps = { "id", "round_number", "started_at", "finalized", "size_bytes" };
        var rCur = (JObject)items[0];
        Assert.Equal(expectedInProgressProps, rCur.Properties().Select(p => p.Name).ToArray());
        Assert.False(rCur["finalized"]!.Value<bool>());
        Assert.Equal(0L, rCur["size_bytes"]!.Value<long>());

        var rLoose = (JObject)items[1];
        Assert.Equal(expectedInProgressProps, rLoose.Properties().Select(p => p.Name).ToArray());
        Assert.False(rLoose["finalized"]!.Value<bool>());
        Assert.Equal(321L, rLoose["size_bytes"]!.Value<long>());

        // Finalized item
        var rNew = (JObject)items[2];
        Assert.True(rNew["finalized"]!.Value<bool>());
        Assert.Equal(2, rNew["round_number"]!.Value<int>());
        Assert.Equal(120000L, rNew["duration_ms"]!.Value<long>());
        Assert.Equal(zipNewBytes.Length, rNew["size_bytes"]!.Value<long>());
        Assert.Equal(ComputeSha256(zipNewBytes), rNew["sha256"]!.ToString());
        Assert.True(rNew["frame_count"]!.Value<long>() > 0);
        Assert.Equal(2, rNew["player_count"]!.Value<int>());
        Assert.True(rNew["truncated"]!.Value<bool>());
        Assert.True(rNew["beta"]!.Value<bool>());

        var rOld = (JObject)items[3];
        Assert.False(rOld["truncated"]!.Value<bool>());
        Assert.Equal(ComputeSha256(zipOldBytes), rOld["sha256"]!.ToString());
    }

    [Fact]
    public void List_CachesSha256AndMapSummaryByLengthAndMtime()
    {
        string id = "replay_round_1_20261205_140000";
        CreateReplayZip(id, roundNumber: 1, durationMs: 10000, truncated: false);
        string zipPath = Path.Combine(_tempDir, ReplayFiles.ZipFileName(id));
        DateTime t1 = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(zipPath, t1);

        int shaCalls = 0;
        int metaCalls = 0;
        var catalog = new ReplayCatalog(
            _tempDir,
            sha256Computer: p => { shaCalls++; return ComputeSha256(File.ReadAllBytes(p)); },
            mapSummaryReader: p =>
            {
                metaCalls++;
                return new ReplayCatalog.ReplayMapSummary { RoundNumber = 1, DurationMs = 10000, FrameCount = 5, PlayerCount = 2 };
            });

        catalog.List(50, true);
        Assert.Equal(1, shaCalls);
        Assert.Equal(1, metaCalls);

        // Cache hit
        catalog.List(50, true);
        Assert.Equal(1, shaCalls);
        Assert.Equal(1, metaCalls);

        // Change mtime -> invalidates both caches
        File.SetLastWriteTimeUtc(zipPath, t1.AddSeconds(10));
        catalog.List(50, true);
        Assert.Equal(2, shaCalls);
        Assert.Equal(2, metaCalls);
    }

    [Fact]
    public void GetFrames_StreamsWindowsWithSeedKeyframes_FromToMaxAndPagination()
    {
        string id = "replay_round_1_20261205_150000";
        var lookup = ReplayRoomLookup.FromEntries(new[]
        {
            new ReplayRoomEntry("LczClassDSpawn", "LightContainment", 1, 2, 0, 0),
        });
        var builder = new ReplayFrameBuilder(lookup);
        var lines = new List<string>();

        // t=0: p1 & p2 keyframes
        lines.AddRange(builder.ProcessTick(0, new[]
        {
            new ReplayPlayerSample(1, "u1", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 0, 0, 0, true),
            new ReplayPlayerSample(2, "u2", "Bob", "Scientist", "FoundationForces", "LightContainment", "LczClassDSpawn", 5, 0, 90, true),
        }));
        // t=1000: p1 moves (delta), p2 leaves
        lines.AddRange(builder.ProcessTick(1000, new[]
        {
            new ReplayPlayerSample(1, "u1", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 2, 0, 0, true),
        }));
        // t=2000: p1 moves (delta), p3 joins (KF)
        lines.AddRange(builder.ProcessTick(2000, new[]
        {
            new ReplayPlayerSample(1, "u1", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 4, 0, 0, true),
            new ReplayPlayerSample(3, "u3", "Carol", "FacilityGuard", "FoundationForces", "LightContainment", "LczClassDSpawn", 10, 0, 180, true),
        }));
        // t=3000: p1 & p3 move (deltas)
        lines.AddRange(builder.ProcessTick(3000, new[]
        {
            new ReplayPlayerSample(1, "u1", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 6, 0, 0, true),
            new ReplayPlayerSample(3, "u3", "Carol", "FacilityGuard", "FoundationForces", "LightContainment", "LczClassDSpawn", 12, 0, 180, true),
        }));
        // t=5000: periodic KFs for p1 & p3
        lines.AddRange(builder.ProcessTick(5000, new[]
        {
            new ReplayPlayerSample(1, "u1", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 6, 0, 0, true),
            new ReplayPlayerSample(3, "u3", "Carol", "FacilityGuard", "FoundationForces", "LightContainment", "LczClassDSpawn", 12, 0, 180, true),
        }));
        // t=6000: p1 moves (delta)
        lines.AddRange(builder.ProcessTick(6000, new[]
        {
            new ReplayPlayerSample(1, "u1", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 8, 0, 0, true),
            new ReplayPlayerSample(3, "u3", "Carol", "FacilityGuard", "FoundationForces", "LightContainment", "LczClassDSpawn", 12, 0, 180, true),
        }));

        JObject mapObj = builder.BuildMapJson(1, new DateTime(2026, 12, 5, 7, 0, 0, DateTimeKind.Utc), 6000, 123, lines.Count, 0, false, null, new JArray());
        WriteZip(Path.Combine(_tempDir, ReplayFiles.ZipFileName(id)), mapObj.ToString(Formatting.None), string.Join("\n", lines) + "\n");

        var catalog = new ReplayCatalog(_tempDir);

        // 1. Full window from_ms=0
        var fullRes = catalog.GetFrames(id, fromMs: 0, toMs: null, maxFrames: null);
        Assert.Equal(200, fullRes.Status);
        var fullData = Assert.IsType<JObject>(fullRes.Data);
        Assert.Equal(id, fullData["id"]!.ToString());
        Assert.Equal(1, fullData["header"]!["version"]!.Value<int>());
        Assert.Equal("unity_world_xz", fullData["header"]!["coord_space"]!.ToString());
        Assert.Equal("meters", fullData["header"]!["units"]!.ToString());
        Assert.Equal(200, fullData["header"]!["tick_ms"]!.Value<int>());
        Assert.Equal(5000, fullData["header"]!["keyframe_ms"]!.Value<int>());
        Assert.Equal(lines.Count, ((JArray)fullData["frames"]!).Count);
        Assert.Equal(JTokenType.Null, fullData["next_from_ms"]!.Type);
        Assert.False(fullData["truncated_window"]!.Value<bool>());
        Assert.All((JArray)fullData["frames"]!, f => Assert.Null(f["seed"]));

        // 2. Seek to from_ms=2500, to_ms=4000:
        //    - p1 active with latest KF at t=0 -> seed:true
        //    - p2 left at t=1000 -> NOT seeded
        //    - p3 joined at t=2000 -> latest KF at t=2000 -> seed:true
        //    - window frames: t=3000 deltas for p1 & p3
        var midRes = catalog.GetFrames(id, fromMs: 2500, toMs: 4000, maxFrames: 5000);
        Assert.Equal(200, midRes.Status);
        var midFrames = (JArray)((JObject)midRes.Data!)["frames"]!;
        Assert.Equal(4, midFrames.Count);

        // First two are seeds (p1@0, p3@2000)
        Assert.True(midFrames[0]["seed"]!.Value<bool>());
        Assert.Equal(1, midFrames[0]["player_id"]!.Value<int>());
        Assert.Equal(0L, midFrames[0]["t_ms"]!.Value<long>());
        Assert.True(midFrames[0]["kf"]!.Value<bool>());

        Assert.True(midFrames[1]["seed"]!.Value<bool>());
        Assert.Equal(3, midFrames[1]["player_id"]!.Value<int>());
        Assert.Equal(2000L, midFrames[1]["t_ms"]!.Value<long>());
        Assert.True(midFrames[1]["kf"]!.Value<bool>());

        // Next two are window deltas at t=3000
        Assert.Null(midFrames[2]["seed"]);
        Assert.Equal(3000L, midFrames[2]["t_ms"]!.Value<long>());
        Assert.Null(midFrames[3]["seed"]);
        Assert.Equal(3000L, midFrames[3]["t_ms"]!.Value<long>());
        Assert.False(((JObject)midRes.Data!)["truncated_window"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, ((JObject)midRes.Data!)["next_from_ms"]!.Type);

        // 3. Seek to exact periodic keyframe from_ms=5000: seeds come from t=5000 (not stale t=0, no duplicates) + t=6000 delta
        var exactRes = catalog.GetFrames(id, fromMs: 5000, toMs: null, maxFrames: 5000);
        var exactFrames = (JArray)((JObject)exactRes.Data!)["frames"]!;
        Assert.Equal(3, exactFrames.Count);
        Assert.True(exactFrames[0]["seed"]!.Value<bool>());
        Assert.Equal(5000L, exactFrames[0]["t_ms"]!.Value<long>());
        Assert.True(exactFrames[1]["seed"]!.Value<bool>());
        Assert.Equal(5000L, exactFrames[1]["t_ms"]!.Value<long>());
        Assert.Null(exactFrames[2]["seed"]);
        Assert.Equal(6000L, exactFrames[2]["t_ms"]!.Value<long>());

        // 4. Truncated window with max_frames=3 from t=0 -> returns 3 frames, truncated_window:true, next_from_ms set
        var page1 = catalog.GetFrames(id, fromMs: 0, toMs: null, maxFrames: 3);
        var p1Data = (JObject)page1.Data!;
        Assert.Equal(3, ((JArray)p1Data["frames"]!).Count);
        Assert.True(p1Data["truncated_window"]!.Value<bool>());
        Assert.Equal(1000L, p1Data["next_from_ms"]!.Value<long>());

        // 5. Invalid args
        Assert.Equal(400, catalog.GetFrames(id, fromMs: -1).Status);
        Assert.Equal(400, catalog.GetFrames(id, fromMs: 500, toMs: 400).Status);
        Assert.Equal(400, catalog.GetFrames(id, fromMs: 0, maxFrames: 0).Status);
    }

    [Fact]
    public void GetMap_ReadChunk_AndResolveStream_HandleZipMapFramesAndErrors()
    {
        string idOk = "replay_round_1_20261205_160000";
        string idActive = "replay_round_2_20261205_160100";
        string idLoose = "replay_round_3_20261205_160200";
        string idMissingEntries = "replay_round_4_20261205_160300";
        string idUnknown = "replay_round_9_20261205_160900";

        var (mapBytes, framesBytes, zipBytes) = CreateReplayZip(idOk, roundNumber: 1, durationMs: 5000, truncated: false);
        File.WriteAllBytes(Path.Combine(_tempDir, ReplayFiles.FramesTempFileName(idLoose)), new byte[] { 1, 2, 3 });

        // Zip missing both map.json and frames.jsonl
        using (var z = ZipFile.Open(Path.Combine(_tempDir, ReplayFiles.ZipFileName(idMissingEntries)), ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("other.txt");
            using var sw = new StreamWriter(e.Open(), Utf8NoBom);
            sw.Write("hello");
        }

        var catalog = new ReplayCatalog(_tempDir);
        int cap = DangerLimits.MinRecordingChunkBytes;

        // GetMap success & errors
        var mapRes = catalog.GetMap(idOk, currentRoundBase: idActive);
        Assert.Equal(200, mapRes.Status);
        Assert.Equal(1, Assert.IsType<JObject>(mapRes.Data)["round_number"]!.Value<int>());

        Assert.Equal(Localization.CodeInvalidReplayId, catalog.GetMap("../evil").Code);
        Assert.Equal(Localization.CodeReplayNotFound, catalog.GetMap(idUnknown, idActive).Code);
        Assert.Equal(Localization.CodeReplayNotFinalized, catalog.GetMap(idActive, idActive).Code);
        Assert.Equal(Localization.CodeReplayNotFinalized, catalog.GetMap(idLoose, idActive).Code);
        Assert.Equal(Localization.CodeReplayFileMissing, catalog.GetMap(idMissingEntries, idActive).Code);
        Assert.Equal(Localization.CodeReplayFileMissing, catalog.GetFrames(idMissingEntries, 0, null, null, idActive).Code);

        // ReadChunk across zip / map / frames with split offsets matches exact bytes
        AssertChunkedReassembly(catalog, idOk, "zip", "application/zip", zipBytes, cap, idActive);
        AssertChunkedReassembly(catalog, idOk, "map", "application/json", mapBytes, cap, idActive);
        AssertChunkedReassembly(catalog, idOk, "frames", "application/x-ndjson", framesBytes, cap, idActive);

        // Exact EOF returns 200 length=0 eof=true; past EOF returns 416 range_not_satisfiable
        var eofRes = catalog.ReadChunk(idOk, "frames", framesBytes.Length, 100, cap, idActive);
        Assert.Equal(200, eofRes.Status);
        JObject eofObj = JObject.FromObject(eofRes.Data!);
        Assert.Equal(0, eofObj["length"]!.Value<int>());
        Assert.True(eofObj["eof"]!.Value<bool>());
        Assert.Equal("", eofObj["data_base64"]!.ToString());

        var pastRes = catalog.ReadChunk(idOk, "frames", framesBytes.Length + 1, 100, cap, idActive);
        Assert.Equal(416, pastRes.Status);
        Assert.Equal(Localization.CodeRangeNotSatisfiable, pastRes.Code);

        // Cap & arg errors
        var tooBig = catalog.ReadChunk(idOk, "zip", 0, cap + 1, cap, idActive);
        Assert.Equal(413, tooBig.Status);
        Assert.Equal(Localization.CodeDangerChunkTooLarge, tooBig.Code);

        Assert.Equal(400, catalog.ReadChunk(idOk, "invalid", 0, 10, cap, idActive).Status);
        Assert.Equal(400, catalog.ReadChunk(idOk, "zip", -1, 10, cap, idActive).Status);
        Assert.Equal(400, catalog.ReadChunk(idOk, "zip", 0, -1, cap, idActive).Status);
        Assert.Equal(Localization.CodeReplayNotFinalized, catalog.ReadChunk(idActive, "zip", 0, 10, cap, idActive).Code);
        Assert.Equal(Localization.CodeReplayFileMissing, catalog.ReadChunk(idMissingEntries, "map", 0, 10, cap, idActive).Code);
        Assert.Equal(Localization.CodeReplayFileMissing, catalog.ReadChunk(idMissingEntries, "frames", 0, 10, cap, idActive).Code);

        // ResolveFileForStream
        var sZip = catalog.ResolveFileForStream(idOk, "zip", idActive);
        Assert.True(sZip.Success);
        Assert.False(sZip.IsZipEntry);
        Assert.Equal("application/zip", sZip.ContentType);
        Assert.Equal($"attachment; filename=\"{idOk}.sldreplay.zip\"", sZip.ContentDisposition);
        Assert.Equal(zipBytes.Length, sZip.TotalBytes);

        var sMap = catalog.ResolveFileForStream(idOk, "map", idActive);
        Assert.True(sMap.Success);
        Assert.True(sMap.IsZipEntry);
        Assert.Equal("map.json", sMap.EntryName);
        Assert.Equal("application/json", sMap.ContentType);
        Assert.Equal($"attachment; filename=\"{idOk}.map.json\"", sMap.ContentDisposition);
        Assert.Equal(mapBytes.Length, sMap.TotalBytes);

        var sFrames = catalog.ResolveFileForStream(idOk, "frames", idActive);
        Assert.True(sFrames.Success);
        Assert.True(sFrames.IsZipEntry);
        Assert.Equal("frames.jsonl", sFrames.EntryName);
        Assert.Equal("application/x-ndjson", sFrames.ContentType);
        Assert.Equal($"attachment; filename=\"{idOk}.frames.jsonl\"", sFrames.ContentDisposition);
        Assert.Equal(framesBytes.Length, sFrames.TotalBytes);

        Assert.Equal(Localization.CodeInvalidReplayId, catalog.ResolveFileForStream("bad", "zip", idActive).ErrorCode);
        Assert.Equal(Localization.CodeInvalidArgument, catalog.ResolveFileForStream(idOk, "other", idActive).ErrorCode);
        Assert.Equal(Localization.CodeReplayNotFinalized, catalog.ResolveFileForStream(idActive, "zip", idActive).ErrorCode);
        Assert.Equal(Localization.CodeReplayFileMissing, catalog.ResolveFileForStream(idMissingEntries, "frames", idActive).ErrorCode);
    }

    private static void AssertChunkedReassembly(
        ReplayCatalog catalog,
        string id,
        string fileKind,
        string expectedContentType,
        byte[] expectedBytes,
        int cap,
        string active)
    {
        int split = Math.Max(1, expectedBytes.Length / 3);
        var collected = new MemoryStream();
        long offset = 0;
        while (true)
        {
            var res = catalog.ReadChunk(id, fileKind, offset, split, cap, active);
            Assert.Equal(200, res.Status);
            JObject obj = JObject.FromObject(res.Data!);
            Assert.Equal(expectedContentType, obj["content_type"]!.ToString());
            Assert.Equal(expectedBytes.Length, obj["total_bytes"]!.Value<long>());
            byte[] part = Convert.FromBase64String(obj["data_base64"]!.ToString());
            collected.Write(part, 0, part.Length);
            offset = obj["next_offset"]!.Value<long>();
            if (obj["eof"]!.Value<bool>())
                break;
        }
        Assert.Equal(expectedBytes, collected.ToArray());
    }

    private (byte[] MapBytes, byte[] FramesBytes, byte[] ZipBytes) CreateReplayZip(
        string id,
        int roundNumber,
        long durationMs,
        bool truncated)
    {
        var builder = new ReplayFrameBuilder(ReplayRoomLookup.Empty);
        var lines = new List<string>();
        lines.AddRange(builder.ProcessTick(0, new[]
        {
            new ReplayPlayerSample(1, "76561198000000001@steam", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 1.25, -2.5, 45, true),
            new ReplayPlayerSample(2, "76561198000000002@steam", "Bob", "Scientist", "FoundationForces", "LightContainment", "LczClassDSpawn", 3.5, 4.75, 180, true),
        }));
        lines.AddRange(builder.ProcessTick(200, new[]
        {
            new ReplayPlayerSample(1, "76561198000000001@steam", "Alice", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 2.25, -2.5, 45, true),
            new ReplayPlayerSample(2, "76561198000000002@steam", "Bob", "Scientist", "FoundationForces", "LightContainment", "LczClassDSpawn", 3.5, 4.75, 180, true),
        }));

        string framesText = string.Join("\n", lines) + "\n";
        JObject mapObj = builder.BuildMapJson(
            roundNumber,
            new DateTime(2026, 12, 5, 2, 0, 0, DateTimeKind.Utc).AddHours(roundNumber),
            durationMs,
            seed: 98765,
            writtenFrameCount: lines.Count,
            droppedTicks: 0,
            truncated: truncated,
            layout: new JObject { ["seed"] = 98765, ["ready"] = true },
            rooms: new JArray());
        string mapText = mapObj.ToString(Formatting.None);

        string zipPath = Path.Combine(_tempDir, ReplayFiles.ZipFileName(id));
        WriteZip(zipPath, mapText, framesText);

        return (Utf8NoBom.GetBytes(mapText), Utf8NoBom.GetBytes(framesText), File.ReadAllBytes(zipPath));
    }

    private static void WriteZip(string zipPath, string mapJson, string framesJsonl)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var me = zip.CreateEntry(ReplayFiles.MapEntryName, CompressionLevel.Optimal);
        using (var ms = me.Open())
        {
            byte[] mb = Utf8NoBom.GetBytes(mapJson);
            ms.Write(mb, 0, mb.Length);
        }
        var fe = zip.CreateEntry(ReplayFiles.FramesEntryName, CompressionLevel.Optimal);
        using (var fs = fe.Open())
        {
            byte[] fb = Utf8NoBom.GetBytes(framesJsonl);
            fs.Write(fb, 0, fb.Length);
        }
    }

    private static string ComputeSha256(byte[] data)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
    }
}
