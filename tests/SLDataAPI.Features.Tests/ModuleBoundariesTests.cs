// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using SLDataAPI.Module.Reports;
using SLDataAPI.Modules;
using SLDataAPI.Replay;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ModuleBoundariesTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
    private readonly string _tempDir;

    public ModuleBoundariesTests()
    {
        Localization.SetLanguage("zh-CN");
        SLDataApiModuleHost.ShutdownAll();
        Log.Clear();
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_mod_bounds_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SLDataApiModuleHost.ShutdownAll();
        Localization.SetLanguage("zh-CN");
        Log.Clear();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // ────────────────────────── Replay 边界与畸形数据 ──────────────────────────

    [Fact]
    public void ReplayCatalog_MalformedFrameFieldTypesAndCorruptJsonLines_SkippedWithoutCrashing()
    {
        string replayDir = Path.Combine(_tempDir, "replays_malformed");
        Directory.CreateDirectory(replayDir);
        const string id = "replay_round_1_20261220_010000";
        string zipPath = Path.Combine(replayDir, ReplayFiles.ZipFileName(id));

        var mapObj = new JObject
        {
            ["version"] = 1,
            ["coord_space"] = "unity_world_xz",
            ["units"] = "meters",
            ["tick_ms"] = 200,
            ["keyframe_ms"] = 5000,
            ["round_number"] = 1,
            ["duration_ms"] = 6000,
            ["frame_count"] = 2,
            ["player_count"] = 1,
        };

        // 混入语法损坏行、非整数 t_ms、非整数 player_id、非对象 JSON 数组、非字符串 event
        string frames = string.Join("\n", new[]
        {
            "not json at all",
            "[1,2,3]",
            "{\"t_ms\":\"bad_timestamp\",\"player_id\":1,\"kf\":true}",
            "{\"t_ms\":100,\"player_id\":\"bad_pid\",\"kf\":true}",
            "{\"t_ms\":0,\"player_id\":1,\"kf\":true,\"role_code\":\"ClassD\",\"event\":123}",
            "{\"t_ms\":1000,\"player_id\":1,\"x\":2.5,\"z\":3.5}",
            "{\"t_ms\":6000,\"player_id\":1,\"kf\":true,\"role_code\":\"ClassD\",\"x\":5.0,\"z\":6.0}",
        }) + "\n";

        WriteZip(zipPath, mapObj.ToString(Formatting.None), frames);

        var catalog = new ReplayCatalog(replayDir);

        // 全量读取跳过坏行
        var full = catalog.GetFrames(id, fromMs: 0);
        Assert.Equal(200, full.Status);
        var fullFrames = (JArray)((JObject)full.Data!)["frames"]!;
        Assert.Equal(3, fullFrames.Count);

        // from_ms > 0 扫描阶段也必须跳过坏行，正常输出 seed 与后续帧
        var seek = catalog.GetFrames(id, fromMs: 500, toMs: 7000);
        Assert.Equal(200, seek.Status);
        var seekFrames = (JArray)((JObject)seek.Data!)["frames"]!;
        Assert.Equal(3, seekFrames.Count);
        Assert.True(seekFrames[0]["seed"]!.Value<bool>());
        Assert.Equal(0L, seekFrames[0]["t_ms"]!.Value<long>());
    }

    [Fact]
    public void ReplayCatalog_CorruptZipMissingEntriesInProgressAndTraversalIds_ReturnExpectedErrors()
    {
        string replayDir = Path.Combine(_tempDir, "replays_errors");
        Directory.CreateDirectory(replayDir);
        var catalog = new ReplayCatalog(replayDir);

        // 1. 路径穿越与非法回放 ID
        foreach (string badId in new[]
        {
            "",
            "../replay_round_1_20261220_010000",
            "replay_round_1_20261220_010000/map.json",
            "replay_round_1_20261220_010000\0",
            "replay_round_abc_20261220_010000",
        })
        {
            Assert.Equal(400, catalog.GetFrames(badId).Status);
            Assert.Equal(400, catalog.GetMap(badId).Status);
            Assert.Equal(400, catalog.ReadChunk(badId, "zip", 0, 64, 65536).Status);
            Assert.False(catalog.ResolveFileForStream(badId, "zip").Success);
            Assert.Equal(400, catalog.ResolveFileForStream(badId, "zip").ErrorStatus);
        }

        // 2. 损坏 zip -> 500 而不是崩溃
        const string corruptId = "replay_round_2_20261220_020000";
        File.WriteAllBytes(Path.Combine(replayDir, ReplayFiles.ZipFileName(corruptId)), Encoding.ASCII.GetBytes("not a zip archive"));
        Assert.Equal(500, catalog.GetMap(corruptId).Status);
        Assert.Equal(500, catalog.GetFrames(corruptId).Status);
        Assert.Equal(500, catalog.ReadChunk(corruptId, "frames", 0, 64, 65536).Status);
        Assert.Equal(500, catalog.ResolveFileForStream(corruptId, "map").ErrorStatus);

        // 3. 缺 map.json / frames.jsonl 条目 -> 404 replay_file_missing
        const string emptyZipId = "replay_round_3_20261220_030000";
        using (var z = ZipFile.Open(Path.Combine(replayDir, ReplayFiles.ZipFileName(emptyZipId)), ZipArchiveMode.Create))
        {
            _ = z.CreateEntry("other.txt");
        }
        var missMap = catalog.GetMap(emptyZipId);
        Assert.Equal(404, missMap.Status);
        Assert.Equal(Localization.CodeReplayFileMissing, missMap.Code);
        var missFrames = catalog.ReadChunk(emptyZipId, "frames", 0, 64, 65536);
        Assert.Equal(404, missFrames.Status);
        Assert.Equal(Localization.CodeReplayFileMissing, missFrames.Code);

        // 4. 进行中回合（仅有临时文件或等于 currentRoundBase）-> 409 replay_not_finalized
        const string activeId = "replay_round_4_20261220_040000";
        var inProg = catalog.GetFrames(activeId, currentRoundBase: activeId);
        Assert.Equal(409, inProg.Status);
        Assert.Equal(Localization.CodeReplayNotFinalized, inProg.Code);
        var streamInProg = catalog.ResolveFileForStream(activeId, "zip", currentRoundBase: activeId);
        Assert.Equal(409, streamInProg.ErrorStatus);
        Assert.Equal(Localization.CodeReplayNotFinalized, streamInProg.ErrorCode);
    }

    [Fact]
    public async Task ReplayCatalog_ConcurrentReadsAndReadChunkBoundaries_AreThreadSafe()
    {
        string replayDir = Path.Combine(_tempDir, "replays_conc");
        Directory.CreateDirectory(replayDir);
        const string id = "replay_round_5_20261220_050000";
        string zipPath = Path.Combine(replayDir, ReplayFiles.ZipFileName(id));

        string mapText = "{\"version\":1,\"round_number\":5,\"duration_ms\":2000,\"frame_count\":1,\"player_count\":1}";
        string framesText = "{\"t_ms\":0,\"player_id\":1,\"kf\":true,\"x\":1.0,\"z\":2.0}\n";
        WriteZip(zipPath, mapText, framesText);

        var catalog = new ReplayCatalog(replayDir);

        // ReadChunk 边界：offset 越界 416，负 offset / length 400，超 chunkCap 413，非法 file 400
        Assert.Equal(400, catalog.ReadChunk(id, "evil", 0, 10, 65536).Status);
        Assert.Equal(400, catalog.ReadChunk(id, "map", -1, 10, 65536).Status);
        Assert.Equal(400, catalog.ReadChunk(id, "map", 0, -1, 65536).Status);
        Assert.Equal(413, catalog.ReadChunk(id, "map", 0, 70000, 65536).Status);
        Assert.Equal(416, catalog.ReadChunk(id, "map", mapText.Length + 1, 10, 65536).Status);

        // 并发 list / getMap / getFrames / readChunk
        var errors = new ConcurrentQueue<Exception>();
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 15; i++)
                {
                    Assert.Equal(200, catalog.List(10, true).Status);
                    Assert.Equal(200, catalog.GetMap(id).Status);
                    Assert.Equal(200, catalog.GetFrames(id, 0).Status);
                    Assert.Equal(200, catalog.ReadChunk(id, "frames", 0, 32, 65536).Status);
                }
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(errors);
    }

    [Fact]
    public void ReplayFrameBuilder_ExtremeCoordinatesAndNonFiniteValues_NeverOverflow()
    {
        // 极大坐标不溢出 ToCentimeters
        long hi = ReplayFrameBuilder.ToCentimeters(1e25);
        long lo = ReplayFrameBuilder.ToCentimeters(-1e25);
        Assert.True(hi > 0 && hi < long.MaxValue);
        Assert.True(lo < 0 && lo > long.MinValue);
        Assert.Equal(0L, ReplayFrameBuilder.ToCentimeters(double.NaN));
        Assert.Equal(0L, ReplayFrameBuilder.ToCentimeters(double.PositiveInfinity));

        // HasMovedEnough 对极端值与 long.MinValue/MaxValue 不溢出且正确判定位移
        Assert.True(ReplayFrameBuilder.HasMovedEnough(long.MinValue, 0, long.MaxValue, 0));
        Assert.True(ReplayFrameBuilder.HasMovedEnough(0, long.MinValue, 0, long.MaxValue));
        Assert.True(ReplayFrameBuilder.HasMovedEnough(0, 0, 5, 0));
        Assert.True(ReplayFrameBuilder.HasMovedEnough(0, 0, 3, 4));  // 3^2 + 4^2 = 25
        Assert.False(ReplayFrameBuilder.HasMovedEnough(0, 0, 3, 3)); // 18 < 25

        // ReplayRoomLookup 忽略空/畸形房间项并安全处理 NaN 坐标
        var lookup = ReplayRoomLookup.FromExportedRooms(new object[]
        {
            new Dictionary<string, object?> { ["name"] = "Hall", ["zone"] = "HeavyContainment", ["gx"] = 2, ["gz"] = 3, ["x"] = 10.0, ["z"] = 20.0, ["has_grid"] = true },
            new Dictionary<string, object?> { ["name"] = "Hall", ["zone"] = "HeavyContainment", ["gx"] = 5, ["gz"] = 6, ["x"] = 99.0, ["z"] = 99.0, ["has_grid"] = true },
            "not-a-room-object",
        });
        Assert.Equal(2, lookup.GridRoomCount);
        var (gx, gz) = lookup.Resolve("HeavyContainment", "Hall", double.NaN, double.NaN);
        Assert.NotNull(gx);
        Assert.NotNull(gz);
    }

    // ────────────────────────── Map 参数与空状态边界 ──────────────────────────

    [Fact]
    public void MapLogic_ParameterValidationAndAbnormalMapData_HandledSafely()
    {
        // 非有限 flicker_seconds 拒绝，合法超范围钳制
        Assert.False(FeatureInputRules.TryClampFlicker(float.NaN, out _));
        Assert.False(FeatureInputRules.TryClampFlicker(float.PositiveInfinity, out _));
        Assert.False(FeatureInputRules.TryClampFlicker(float.NegativeInfinity, out _));
        Assert.True(FeatureInputRules.TryClampFlicker(-5f, out float minFlicker));
        Assert.Equal(0.1f, minFlicker);
        Assert.True(FeatureInputRules.TryClampFlicker(9999f, out float maxFlicker));
        Assert.Equal(FeatureInputRules.MaxFlickerSeconds, maxFlicker);

        // Intercom 文本与冷却边界
        Assert.False(FacilityLogic.TryNormalizeIntercomCooldown(float.NaN, out _));
        Assert.False(FacilityLogic.TryNormalizeIntercomCooldown(float.PositiveInfinity, out _));
        Assert.False(FacilityLogic.TryNormalizeIntercomCooldown(-1f, out _));
        Assert.True(FacilityLogic.TryNormalizeIntercomCooldown(99999f, out float clampedCd));
        Assert.Equal(FacilityLogic.MaxIntercomCooldownSeconds, clampedCd);

        Assert.False(FacilityLogic.TrySanitizeIntercomDisplayText(new string('A', FacilityLogic.MaxIntercomDisplayTextLength + 1), out _));
        Assert.True(FacilityLogic.TrySanitizeIntercomDisplayText("<b>Hello</b>\0World", out string cleanIcom));
        Assert.Equal("HelloWorld", cleanIcom);
        Assert.Equal(-1, cleanIcom.IndexOf('\0'));

        // 空/异常地图数据：0 gridScale、NaN 边界、非网格对齐房间、空发电机列表
        RoomLayoutRect rectNonAligned = FacilityLogic.ComputeRoomLayoutRect(10.0, -5.0, 20.0, 30.0, hasBounds: true, gridScale: 0.0, notAlignedWithGrid: true);
        Assert.Equal(20.0, rectNonAligned.Width);
        Assert.Equal(30.0, rectNonAligned.Depth);

        RoomLayoutRect rectNoBounds = FacilityLogic.ComputeRoomLayoutRect(15.0, 30.0, 0.0, 0.0, hasBounds: false, gridScale: 15.0, notAlignedWithGrid: false);
        Assert.True(rectNoBounds.Width > 0 && rectNoBounds.Depth > 0);

        var genEmpty = FacilityLogic.SummarizeGenerators(null);
        Assert.Equal(0, genEmpty.Total);
        Assert.Equal(0, genEmpty.Engaged);
        Assert.Equal(0, genEmpty.EmergencyTotal);

        Assert.Equal(-1, FacilityLogic.SelectDoorCandidateIndex("GateA", Array.Empty<DoorCandidate>(), Array.Empty<string>()));
    }

    // ────────────────────────── DisplayKit 策略与状态机边界 ──────────────────────────

    [Fact]
    public async Task DisplayKitPolicy_AndCanvasRegistry_OwnerIsolationCapAtomicityAndConcurrency()
    {
        // 非有限浮点样式全部拒绝并返回精确出错字段
        Assert.False(DisplayKitPolicy.TryNormalizeStyle(
            null, null, null, float.NaN, null, null, null, null, null, null, null, null, null, null, null, out _, out string fFont));
        Assert.Equal("font_size", fFont);

        Assert.False(DisplayKitPolicy.TryNormalizeStyle(
            null, null, null, null, null, null, null, null, null, null, null, float.PositiveInfinity, null, null, null, out _, out string fOp));
        Assert.Equal("opacity", fOp);

        Assert.False(DisplayKitPolicy.TryNormalizeStyle(
            null, null, null, null, "transparent", null, null, null, null, null, null, null, null, null, null, out _, out string fColor));
        Assert.Equal("color", fColor);

        // 正文剥离 TMP 标签与不可见控制字符
        Assert.True(DisplayKitPolicy.TrySanitizeText("<size=999>Alert</size>\u200B!", allowEmpty: false, out string clean));
        Assert.Equal("Alert!", clean);
        Assert.False(DisplayKitPolicy.TrySanitizeText("<color=red>   </color>", allowEmpty: false, out _));

        // 注册表状态机：上限隔离、同键满额替换、创建失败保旧画布、代际检查
        var reg = new DisplayKitCanvasRegistry<string>(maxManaged: 2);
        var destroyed = new List<string>();

        Assert.True(reg.TryShowOrReplace("keyA", "hud1", _ => "A1_v1", d => destroyed.Add(d), out _, out bool rep1, out bool lim1));
        Assert.False(rep1);
        Assert.False(lim1);
        Assert.True(reg.TryShowOrReplace("keyB", "hud1", _ => "B1_v1", d => destroyed.Add(d), out _, out _, out _));

        // 达到全局上限 2 后，新增键被拒绝且不调用工厂
        bool factoryCalled = false;
        Assert.False(reg.TryShowOrReplace("keyA", "hud2", _ => { factoryCalled = true; return "A2"; }, d => destroyed.Add(d), out _, out _, out bool limHit));
        Assert.True(limHit);
        Assert.False(factoryCalled);

        // 满额时同归属者替换自身已有键允许，且先建后删
        Assert.True(reg.TryShowOrReplace("keyA", "hud1", _ => "A1_v2", d => destroyed.Add(d), out string? curA1, out bool rep2, out bool lim2));
        Assert.True(rep2);
        Assert.False(lim2);
        Assert.Equal("A1_v2", curA1);
        Assert.Equal(new[] { "A1_v1" }, destroyed);

        // 创建返回 null 或抛异常时，旧画布 A1_v2 完好无损
        Assert.False(reg.TryShowOrReplace("keyA", "hud1", _ => null, d => destroyed.Add(d), out _, out _, out _));
        Assert.Throws<InvalidOperationException>(() =>
            reg.TryShowOrReplace("keyA", "hud1", _ => throw new InvalidOperationException("spawn fail"), d => destroyed.Add(d), out _, out _, out _));
        Assert.True(reg.TryGet("keyA", "hud1", out string? stillThere));
        Assert.Equal("A1_v2", stillThere);

        // 归属隔离：keyB 无法读取/删除/清空 keyA 的画布
        Assert.False(reg.TryRemove("keyB", "nonexistent", out _));
        Assert.Single(reg.ClearOwner("keyB"));
        Assert.True(reg.TryGet("keyA", "hud1", out _));
        Assert.Equal(1, reg.TotalCount);

        // TryRemoveIf 谓词不匹配时不误删
        var keyObj = new DisplayCanvasKey("keyA", "hud1");
        Assert.False(reg.TryRemoveIf(keyObj, val => val == "A1_v1", out _));
        Assert.True(reg.TryRemoveIf(keyObj, val => val == "A1_v2", out string? removedGen));
        Assert.Equal("A1_v2", removedGen);
        Assert.Equal(0, reg.TotalCount);

        // 多线程并发压测
        var concReg = new DisplayKitCanvasRegistry<object>(maxManaged: 16);
        var errors = new ConcurrentQueue<Exception>();
        var tasks = Enumerable.Range(0, 6).Select(w => Task.Run(() =>
        {
            try
            {
                string owner = "owner_" + w;
                for (int i = 0; i < 30; i++)
                {
                    concReg.TryShowOrReplace(owner, "k_" + (i % 3), _ => new object(), _ => { }, out _, out _, out _);
                    _ = concReg.SnapshotForOwner(owner);
                    if (i % 5 == 0) concReg.ClearOwner(owner);
                }
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToArray();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(errors);
    }

    // ────────────────────────── Reports 持久化与边界 ──────────────────────────

    [Fact]
    public async Task ReportStorage_NullInputsNullArrayEntriesNestedDirAndConcurrency_HandledSafely()
    {
        string nestedFile = Path.Combine(_tempDir, "nested", "sub", "reports.json");
        var storage = new ReportStorage(nestedFile, maxRecords: 5, rateLimit: 3, rateWindowMinutes: 10);

        // null 记录拒绝；null / 空白 ID MarkHandled 安全返回 false
        Assert.Throws<ArgumentNullException>(() => storage.AppendRecord(null!));
        Assert.False(storage.MarkHandled(null!));
        Assert.False(storage.MarkHandled(""));
        Assert.False(storage.MarkHandled("   "));

        // 自动创建不存在的父目录并原子落盘，无 .tmp 残留
        storage.AppendRecord(new ReportRecord { id = "r1", reason = "test", reported_at = "2026-12-20T00:00:00Z", status = "pending" });
        Assert.True(File.Exists(nestedFile));
        Assert.False(File.Exists(nestedFile + ".tmp"));

        // 磁盘 JSON 中混入 null 元素时不抛 NullReferenceException
        File.WriteAllText(nestedFile, "{\"reports\":[null,{\"id\":\"r2\",\"status\":\"pending\",\"reported_at\":\"2026-12-20T00:01:00Z\"},null]}");
        var pending = storage.ListPending();
        Assert.Single(pending);
        Assert.Equal("r2", pending[0].id);
        Assert.True(storage.MarkHandled("r2"));
        Assert.Empty(storage.ListPending());

        // 限流：null key 安全不抛异常，且大量过期 key 触发清理不泄漏
        var t0 = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(storage.TryConsumeRateSlot(null, t0));
        for (int i = 0; i < 270; i++)
            Assert.True(storage.TryConsumeRateSlot("stale_" + i, t0));
        // 超过窗口后写入触发陈旧桶清理
        Assert.True(storage.TryConsumeRateSlot("fresh_user", t0.AddMinutes(20)));

        // 并发写入与标记处理
        string concFile = Path.Combine(_tempDir, "conc_reports.json");
        var concStorage = new ReportStorage(concFile, maxRecords: 50, rateLimit: 100, rateWindowMinutes: 10);
        var errors = new ConcurrentQueue<Exception>();
        var tasks = Enumerable.Range(0, 6).Select(w => Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    string rid = $"r_{w}_{i}";
                    concStorage.AppendRecord(new ReportRecord
                    {
                        id = rid,
                        reason = "conc",
                        reported_at = DateTime.UtcNow.ToString("o"),
                        status = "pending",
                    });
                    _ = concStorage.ListPending();
                    if (i % 2 == 0)
                        concStorage.MarkHandled(rid);
                }
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToArray();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(errors);
        Assert.Equal(30, concStorage.ListPending().Count);
        Assert.False(File.Exists(concFile + ".tmp"));
    }

    // ────────────────────────── SlPlayer 路由 ACL 与 SSRF 边界 ──────────────────────────

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"action\":\"status\"}", false)]
    [InlineData("{\"action\":\"  STATUS  \"}", false)]
    [InlineData("{\"action\":\"list\"}", false)]
    [InlineData("{\"action\":\"play\",\"index\":0}", true)]
    [InlineData("{\"action\":\"next\"}", true)]
    [InlineData("{\"action\":\"stop\"}", true)]
    [InlineData("{\"action\":\"volume\",\"volume\":50}", true)]
    [InlineData("{\"action\":\"shuffle\",\"shuffle\":\"on\"}", true)]
    [InlineData("{\"action\":\"reload\"}", true)]
    [InlineData("{\"action\":\"fetch\",\"url\":\"https://example.com/list.yml\"}", true)]
    [InlineData("{\"action\":123}", true)]
    [InlineData("not-json", true)]
    public void SlPlayer_EndpointAclWriteClassification_IsFailClosed(string body, bool expectedWrite)
    {
        Assert.Equal(expectedWrite, EndpointAcl.IsWriteOperation("/control/plugins/slplayer", body));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/list.yml")]
    [InlineData("http://127.0.0.1/playlist.yml")]
    [InlineData("http://localhost/playlist.yml")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://10.0.0.1/internal.yml")]
    [InlineData("http://192.168.1.1/internal.yml")]
    [InlineData("http://[::1]/playlist.yml")]
    [InlineData("https://user:pass@example.com/playlist.yml")]
    [InlineData("https://example.com/a b.yml")]
    public void SlPlayer_FetchOutboundUrlGuard_BlocksSsrfAndMalformedUrls(string url)
    {
        var check = OutboundUrlGuard.ValidateForSlPlayerFetch(url);
        Assert.False(check.Allowed);
        Assert.False(string.IsNullOrEmpty(check.Code));
    }

    [Fact]
    public void ReportStorage_And_ReplayCatalog_RejectSymlinkTargets()
    {
        if (OperatingSystem.IsWindows())
            return;

        string dir = Path.Combine(Path.GetTempPath(), "sld_mod_sym_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string victim = Path.Combine(dir, "victim.txt");
            File.WriteAllText(victim, "keep-me");
            string symReports = Path.Combine(dir, "reports.json");
            File.CreateSymbolicLink(symReports, victim);

            var storage = new ReportStorage(symReports, maxRecords: 10, rateLimit: 5, rateWindowMinutes: 10);
            Assert.Throws<IOException>(() => storage.AppendRecord(new ReportRecord
            {
                id = "r1",
                reporter_steam64 = "76561198000000001",
                target_steam64 = "76561198000000002",
                reason = "test",
            }));
            Assert.Equal("keep-me", File.ReadAllText(victim));

            string replayDir = Path.Combine(dir, "replays");
            Directory.CreateDirectory(replayDir);
            string symZip = Path.Combine(replayDir, ReplayFiles.ZipFileName("replay_round_1_20261220_120000"));
            File.CreateSymbolicLink(symZip, victim);
            var catalog = new ReplayCatalog(replayDir);
            Assert.False(catalog.TryResolveSafeZipPath("replay_round_1_20261220_120000", out _));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void WriteZip(string zipPath, string mapJson, string framesJsonl)
    {
        using var z = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var mapEntry = z.CreateEntry(ReplayFiles.MapEntryName);
        using (var s = mapEntry.Open())
        {
            byte[] b = Utf8NoBom.GetBytes(mapJson);
            s.Write(b, 0, b.Length);
        }
        var framesEntry = z.CreateEntry(ReplayFiles.FramesEntryName);
        using (var s = framesEntry.Open())
        {
            byte[] b = Utf8NoBom.GetBytes(framesJsonl);
            s.Write(b, 0, b.Length);
        }
    }
}
