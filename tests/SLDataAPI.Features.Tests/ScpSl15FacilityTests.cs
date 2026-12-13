// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Newtonsoft.Json.Linq;
using SLDataAPI.Replay;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ScpSl15FacilityTests
{
    private sealed class EmergencyGenerator
    {
        private bool _warheadCountdown;
        private bool _forcedCountdown;
        private bool _wasActivated;
        private float _postWarheadTime;
        private float _postWarheadActivationTimeSeconds;

        public void SetState(bool warheadCountdown, bool forcedCountdown, bool wasActivated, float time, float target)
        {
            _warheadCountdown = warheadCountdown;
            _forcedCountdown = forcedCountdown;
            _wasActivated = wasActivated;
            _postWarheadTime = time;
            _postWarheadActivationTimeSeconds = target;
        }
    }

    private sealed class Scp079Generator { }

    // ────────────── 房间 2D 布局矩形（网格对齐 vs 15.0 非网格地表） ──────────────

    [Fact]
    public void ComputeRoomLayoutRect_GridAlignedRoom_PreservesLegacyGridSnapping()
    {
        // LCZ 2x1 走廊：中心 (15.2, 30.1)，尺寸 (28.5, 14.2)，网格 15m -> 占 2x1 格 (30x15)，吸附到 (0, 30) 或 (0, 15)
        var rect = ScpSl15FacilityLogic.ComputeRoomLayoutRect(
            cx: 15.2, cz: 30.1, sizeX: 28.5, sizeZ: 14.2,
            hasBounds: true, gridScale: 15.0, notAlignedWithGrid: false);

        Assert.Equal(30.0, rect.Width, 3);
        Assert.Equal(15.0, rect.Depth, 3);
        Assert.Equal(0.0, rect.Left, 3);
        Assert.Equal(30.0, rect.Top, 3);
    }

    [Fact]
    public void ComputeRoomLayoutRect_NotAlignedSurfaceRoom_UsesExactWorldspaceBounds()
    {
        // 15.0 地表 SzGarage / SzCassie：NotAlignedWithGrid=true，不再被 15m 网格吸附变形
        var rect = ScpSl15FacilityLogic.ComputeRoomLayoutRect(
            cx: 42.3, cz: -18.7, sizeX: 11.4, sizeZ: 8.6,
            hasBounds: true, gridScale: 15.0, notAlignedWithGrid: true);

        Assert.Equal(11.4, rect.Width, 3);
        Assert.Equal(8.6, rect.Depth, 3);
        Assert.Equal(42.3 - 5.7, rect.Left, 3);
        Assert.Equal(-18.7 - 4.3, rect.Top, 3);
        Assert.Equal(42.3 + 5.7, rect.Right, 3);
        Assert.Equal(-18.7 + 4.3, rect.Bottom, 3);
    }

    [Fact]
    public void ComputeRoomLayoutRect_NotAlignedWithoutBounds_FallsBackTo4x4()
    {
        var rect = ScpSl15FacilityLogic.ComputeRoomLayoutRect(
            cx: 10.0, cz: 20.0, sizeX: 0.0, sizeZ: 0.0,
            hasBounds: false, gridScale: 15.0, notAlignedWithGrid: true);

        Assert.Equal(4.0, rect.Width, 3);
        Assert.Equal(4.0, rect.Depth, 3);
        Assert.Equal(8.0, rect.Left, 3);
        Assert.Equal(18.0, rect.Top, 3);
    }

    // ────────────── 15.0 地表房间别名与识别 ──────────────

    [Theory]
    [InlineData("SurfaceGateA", new[] { "SurfaceGateA", "SzGateA" })]
    [InlineData("SurfaceGateB", new[] { "SurfaceGateB", "SzGateB" })]
    [InlineData("SurfaceCassie", new[] { "SurfaceCassie", "SzCassie" })]
    [InlineData("Garage", new[] { "Garage", "SzGarage" })]
    [InlineData("garage", new[] { "garage", "SzGarage" })]
    [InlineData("SurfaceGarage", new[] { "SurfaceGarage", "SzGarage" })]
    [InlineData("CheckpointC", new[] { "CheckpointC", "LczCheckpointC", "HczCheckpointC" })]
    [InlineData("VT01", new[] { "VT01", "LczGreenhouse2" })]
    public void ResolveRoomNameCandidates_Maps15SurfaceAndNewRoomAliases(string input, string[] expected)
    {
        Assert.Equal(expected, ScpSl15Compat.ResolveRoomNameCandidates(input));
    }

    [Theory]
    [InlineData("SzExterior", true)]
    [InlineData("SzGateA", true)]
    [InlineData("SzGateB", true)]
    [InlineData("SzCassie", true)]
    [InlineData("SzGarage", true)]
    [InlineData("Outside", false)]
    [InlineData("HczArmory", false)]
    [InlineData(null, false)]
    public void Is15SurfaceRoomName_IdentifiesOnly15SurfaceRooms(string? name, bool expected)
    {
        Assert.Equal(expected, ScpSl15Compat.Is15SurfaceRoomName(name));
    }

    // ────────────── EmergencyGenerator 分类、汇总与扩展字段 ──────────────

    [Fact]
    public void ClassifyAndSummarizeGenerators_SeparatesScp079AndEmergency()
    {
        var (eType, isEm) = ScpSl15FacilityLogic.ClassifyGeneratorType("EmergencyGenerator");
        Assert.Equal("EmergencyGenerator", eType);
        Assert.True(isEm);

        var (sType, isScpEm) = ScpSl15FacilityLogic.ClassifyGeneratorType("Scp079Generator");
        Assert.Equal("Scp079Generator", sType);
        Assert.False(isScpEm);

        var summary = ScpSl15FacilityLogic.SummarizeGenerators(new[]
        {
            (IsEmergency: false, Engaged: true),
            (IsEmergency: false, Engaged: true),
            (IsEmergency: false, Engaged: false),
            (IsEmergency: true, Engaged: true),
        });

        Assert.Equal(4, summary.Total);
        Assert.Equal(3, summary.Engaged);
        Assert.Equal(3, summary.Scp079Total);
        Assert.Equal(2, summary.Scp079Engaged);
        Assert.Equal(1, summary.EmergencyTotal);
        Assert.Equal(1, summary.EmergencyEngaged);
    }

    [Fact]
    public void TryReadEmergencyGeneratorExtra_ReadsPrivateStateAndReturnsNullForScp079()
    {
        Assert.Null(ScpSl15FacilityLogic.TryReadEmergencyGeneratorExtra(null));
        Assert.Null(ScpSl15FacilityLogic.TryReadEmergencyGeneratorExtra(new Scp079Generator()));

        var em = new EmergencyGenerator();
        em.SetState(warheadCountdown: true, forcedCountdown: false, wasActivated: true, time: 18.46f, target: 60.0f);

        EmergencyGeneratorExtra? extra = ScpSl15FacilityLogic.TryReadEmergencyGeneratorExtra(em);
        Assert.NotNull(extra);
        Assert.True(extra!.warhead_countdown);
        Assert.False(extra.forced_countdown);
        Assert.True(extra.was_activated);
        Assert.Equal(18.5, extra.post_warhead_time);
        Assert.Equal(60.0, extra.post_warhead_activation_seconds);
    }

    // ────────────── 15.0 门分类、批量过滤与智能查找 ──────────────

    [Theory]
    [InlineData("BreakableDoor", "breakable")]
    [InlineData("BulkheadDoor", "bulkhead")]
    [InlineData("Gate", "gate")]
    [InlineData("Timed173Gate", "gate")]
    [InlineData("CheckpointDoor", "checkpoint")]
    [InlineData("CargoElevatorDoor", "cargo_elevator")]
    [InlineData("ElevatorDoor", "elevator")]
    [InlineData("NonInteractableDoor", "non_interactable")]
    [InlineData("DummyDoor", "dummy")]
    [InlineData("Door", "other")]
    [InlineData(null, "other")]
    public void ClassifyDoorCategory_MapsAllLabApi12DoorWrappers(string? wrapperName, string expected)
    {
        Assert.Equal(expected, ScpSl15FacilityLogic.ClassifyDoorCategory(wrapperName));
    }

    [Fact]
    public void ShouldSkipInBulkDoorScope_SkipsDummyAndIgnoreRaNonInteractable()
    {
        Assert.True(ScpSl15FacilityLogic.ShouldSkipInBulkDoorScope("DummyDoor", ignoreRemoteAdmin: false));
        Assert.True(ScpSl15FacilityLogic.ShouldSkipInBulkDoorScope("NonInteractableDoor", ignoreRemoteAdmin: true));
        Assert.False(ScpSl15FacilityLogic.ShouldSkipInBulkDoorScope("NonInteractableDoor", ignoreRemoteAdmin: false));
        Assert.False(ScpSl15FacilityLogic.ShouldSkipInBulkDoorScope("BulkheadDoor", ignoreRemoteAdmin: true));
        Assert.False(ScpSl15FacilityLogic.ShouldSkipInBulkDoorScope("Gate", ignoreRemoteAdmin: false));
    }

    [Fact]
    public void SelectDoorCandidateIndex_ResolvesGarageBulkheadAndSkipsDummyDoor()
    {
        var doors = new[]
        {
            new DoorCandidate(0, "EzGateA", "GATE_A", "EZ Gate A", "Gate", "EzGateA", false),
            new DoorCandidate(1, "None", "", "Garage Dummy Placeholder", "DummyDoor", "SzGarage", true),
            new DoorCandidate(2, "None", "", "SZ_Garage_Door_Left", "BreakableDoor", "SzGarage", false),
            new DoorCandidate(3, "None", "GARAGE_GATE", "SZ_Garage_MainGate", "Gate", "SzGarage", false),
            new DoorCandidate(4, "None", "", "HCZ BulkDoor (1)", "BulkheadDoor", "HczCheckpointC", false),
        };

        // 1. 既有 DoorName 优先
        Assert.Equal(0, ScpSl15FacilityLogic.SelectDoorCandidateIndex("EzGateA", doors));
        // 2. 15.0 未映射门 NameTag 精确/子串命中
        Assert.Equal(3, ScpSl15FacilityLogic.SelectDoorCandidateIndex("GARAGE_GATE", doors));
        // 3. ObjectName 命中 BulkDoor（无 NameTag）
        Assert.Equal(4, ScpSl15FacilityLogic.SelectDoorCandidateIndex("BulkDoor", doors));
        // 4. 按 15.0 地表房间别名 Garage -> SzGarage 回退：跳过 DummyDoor，优先 Gate（索引 3）
        var roomCandidates = ScpSl15Compat.ResolveRoomNameCandidates("Garage");
        Assert.Equal(3, ScpSl15FacilityLogic.SelectDoorCandidateIndex("Garage", doors, roomCandidates));
        // 5. 按 15.0 检查点 C 房间名回退：命中 BulkheadDoor（索引 4）
        var cCandidates = ScpSl15Compat.ResolveRoomNameCandidates("HczCheckpointC");
        Assert.Equal(4, ScpSl15FacilityLogic.SelectDoorCandidateIndex("HczCheckpointC", doors, cCandidates));
    }

    // ────────────── 回放 map.json 发电机字段向后兼容 ──────────────

    [Fact]
    public void ReplayFrameBuilder_BuildMapJson_OmitsGeneratorsWhenNullAndIncludesWhenProvided()
    {
        var builder = new ReplayFrameBuilder(ReplayRoomLookup.Empty);

        // 14.x / 默认调用：不含 generators 字段
        JObject legacyMap = builder.BuildMapJson(
            roundNumber: 1,
            roundStart: new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc),
            durationMs: 1000,
            seed: 12345,
            writtenFrameCount: 0,
            droppedTicks: 0,
            truncated: false,
            layout: null,
            rooms: new JArray());
        Assert.Null(legacyMap["generators"]);

        // 15.0：传入 generators 数组（含 EmergencyGenerator）
        var gens = new JArray
        {
            new JObject { ["type"] = "Scp079Generator", ["is_emergency"] = false, ["room"] = "HczArmory", ["zone"] = "HeavyContainment" },
            new JObject { ["type"] = "EmergencyGenerator", ["is_emergency"] = true, ["room"] = "SzGateB", ["zone"] = "Surface" },
        };
        JObject map15 = builder.BuildMapJson(
            roundNumber: 2,
            roundStart: new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc),
            durationMs: 1000,
            seed: 54321,
            writtenFrameCount: 0,
            droppedTicks: 0,
            truncated: false,
            layout: null,
            rooms: new JArray(),
            generators: gens);
        var outGens = map15["generators"] as JArray;
        Assert.NotNull(outGens);
        Assert.Equal(2, outGens!.Count);
        Assert.Equal("EmergencyGenerator", outGens[1]!["type"]!.Value<string>());
        Assert.Equal("SzGateB", outGens[1]!["room"]!.Value<string>());
    }

    // ────────────── 15.0 广播台状态快照（IntercomRoom） ──────────────

    [Fact]
    public void BuildIntercomStatus_OnlyExposesSpeakerDuringStartingOrInUse()
    {
        var sp = new IntercomSpeakerInfo { nickname = "Alice", userid = "123@steam", player_id = 7 };

        Assert.True(ScpSl15FacilityLogic.IsIntercomSpeakingState("Starting"));
        Assert.True(ScpSl15FacilityLogic.IsIntercomSpeakingState("InUse"));
        Assert.False(ScpSl15FacilityLogic.IsIntercomSpeakingState("Ready"));
        Assert.False(ScpSl15FacilityLogic.IsIntercomSpeakingState("Cooldown"));
        Assert.False(ScpSl15FacilityLogic.IsIntercomSpeakingState("NotFound"));
        Assert.False(ScpSl15FacilityLogic.IsIntercomSpeakingState(null));

        // 正在播报：保留发言者与有效剩余秒数
        var inUse = ScpSl15FacilityLogic.BuildIntercomStatus(
            exists: true, state: "InUse", remainingTime: 14.26, bypassMode: false, overrideDisplayText: "LIVE", activeSpeaker: sp);
        Assert.True(inUse.exists);
        Assert.Equal("InUse", inUse.state);
        Assert.True(inUse.in_use);
        Assert.Equal(14.3, inUse.remaining_time);
        Assert.Equal("LIVE", inUse.override_display_text);
        Assert.NotNull(inUse.speaker);
        Assert.Equal("Alice", inUse.speaker!.nickname);
        Assert.Equal(7, inUse.speaker.player_id);

        // 起呼阶段：in_use=false 但允许返回发言者
        var starting = ScpSl15FacilityLogic.BuildIntercomStatus(
            exists: true, state: "Starting", remainingTime: 1.5, bypassMode: true, overrideDisplayText: null, activeSpeaker: sp);
        Assert.False(starting.in_use);
        Assert.True(starting.bypass_mode);
        Assert.Equal("", starting.override_display_text);
        Assert.NotNull(starting.speaker);

        // 冷却/就绪阶段：即使底层 _curSpeaker 残留旧引用，也必须屏蔽为 null
        var cooldown = ScpSl15FacilityLogic.BuildIntercomStatus(
            exists: true, state: "Cooldown", remainingTime: 98.44, bypassMode: false, overrideDisplayText: "", activeSpeaker: sp);
        Assert.False(cooldown.in_use);
        Assert.Equal(98.4, cooldown.remaining_time);
        Assert.Null(cooldown.speaker);

        var ready = ScpSl15FacilityLogic.BuildIntercomStatus(
            exists: true, state: "Ready", remainingTime: -3.2, bypassMode: false, overrideDisplayText: "", activeSpeaker: sp);
        Assert.Equal(0.0, ready.remaining_time);
        Assert.Null(ready.speaker);

        // 不存在或非有限值安全降级
        var missing = ScpSl15FacilityLogic.BuildIntercomStatus(
            exists: false, state: "InUse", remainingTime: double.NaN, bypassMode: true, overrideDisplayText: "X", activeSpeaker: sp);
        Assert.False(missing.exists);
        Assert.Equal("NotFound", missing.state);
        Assert.False(missing.in_use);
        Assert.False(missing.bypass_mode);
        Assert.Equal(0.0, missing.remaining_time);
        Assert.Equal("", missing.override_display_text);
        Assert.Null(missing.speaker);
    }

    // ────────────── 15.0 设施座机电话汇总（LandlinePhone） ──────────────

    [Fact]
    public void SummarizeLandlinePhones_CountsStatesAndClampsActiveUsers()
    {
        var empty = ScpSl15FacilityLogic.SummarizeLandlinePhones(null, null);
        Assert.Equal(0, empty.total);
        Assert.Equal(0, empty.in_call);
        Assert.Equal(0, empty.ringing);
        Assert.Equal(0, empty.active_users);
        Assert.Empty(empty.list);

        var phones = new[]
        {
            new ScpSl15LandlinePhoneEntry { name = "Gate A", state = "InCall", room = "SzGateA", zone = "Surface" },
            new ScpSl15LandlinePhoneEntry { name = "Entrance", state = "InCall", room = "EzIntercom", zone = "Entrance" },
            new ScpSl15LandlinePhoneEntry { name = "Office", state = "Ringing", room = "EzPcs", zone = "Entrance" },
            new ScpSl15LandlinePhoneEntry { name = "Garage", state = "DialingOut", room = "SzGarage", zone = "Surface" },
            new ScpSl15LandlinePhoneEntry { name = "Armory", state = "Idle", room = "LczArmory", zone = "LightContainment" },
            new ScpSl15LandlinePhoneEntry { name = "Warhead", state = "Disconnected", room = "HczWarhead", zone = "HeavyContainment" },
        };

        var summary = ScpSl15FacilityLogic.SummarizeLandlinePhones(phones, activeUsers: 2);
        Assert.Equal(6, summary.total);
        Assert.Equal(2, summary.in_call);
        Assert.Equal(2, summary.ringing);
        Assert.Equal(2, summary.active_users);
        Assert.Equal(6, summary.list.Count);

        var clamped = ScpSl15FacilityLogic.SummarizeLandlinePhones(phones, activeUsers: -4);
        Assert.Equal(0, clamped.active_users);
    }

    // ────────────── 15.0 批量电梯操作过滤（跳过 MiniwaveElevatorChamber） ──────────────

    [Theory]
    [InlineData("MiniwaveElevatorChamber", "SzMiniwaveSpawn01", true)]
    [InlineData("MiniwaveElevatorChamber", "GateA01", true)]
    [InlineData("StandardElevatorChamber", "SzMiniwaveSpawn03", true)]
    [InlineData("StandardElevatorChamber", "GateA01", false)]
    [InlineData("StandardElevatorChamber", "Scp914", false)]
    [InlineData("StandardElevatorChamber", "LczC01", false)]
    [InlineData("DiagonalCargoElevatorChamber", "Nuke01", false)]
    [InlineData(null, null, false)]
    public void ShouldSkipInBulkElevatorScope_SkipsMiniwaveChambersOnly(string? chamberType, string? groupName, bool expected)
    {
        Assert.Equal(expected, ScpSl15FacilityLogic.ShouldSkipInBulkElevatorScope(chamberType, groupName));
    }

    // ────────────── 15.0 CASSIE 参数规整、字幕模式与队列快照 ──────────────

    [Theory]
    [InlineData(null, true, "send")]
    [InlineData("", true, "send")]
    [InlineData("  ", true, "send")]
    [InlineData("send", true, "send")]
    [InlineData("CLEAR", true, "clear")]
    [InlineData(" Status ", true, "status")]
    [InlineData("cancel", false, "")]
    public void TryNormalizeCassieAction_ValidatesSupportedActions(string? raw, bool expectedOk, string expectedAction)
    {
        Assert.Equal(expectedOk, ScpSl15FacilityLogic.TryNormalizeCassieAction(raw, out string norm));
        Assert.Equal(expectedAction, norm);
    }

    [Fact]
    public void TryNormalizeCassieParams_ClampsBoundsAndRejectsNonFinite()
    {
        Assert.True(ScpSl15FacilityLogic.TryNormalizeCassieParams(null, null, out float p0, out float g0));
        Assert.Equal(0f, p0);
        Assert.Equal(1f, g0);

        Assert.True(ScpSl15FacilityLogic.TryNormalizeCassieParams(5000f, -2f, out float p1, out float g1));
        Assert.Equal(1000f, p1);
        Assert.Equal(0f, g1);

        Assert.True(ScpSl15FacilityLogic.TryNormalizeCassieParams(-9999f, 42f, out float p2, out float g2));
        Assert.Equal(-1000f, p2);
        Assert.Equal(10f, g2);

        Assert.False(ScpSl15FacilityLogic.TryNormalizeCassieParams(float.NaN, 1f, out _, out _));
        Assert.False(ScpSl15FacilityLogic.TryNormalizeCassieParams(0f, float.PositiveInfinity, out _, out _));
        Assert.False(ScpSl15FacilityLogic.TryNormalizeCassieParams(float.NegativeInfinity, 1f, out _, out _));
    }

    [Fact]
    public void SelectCassieSubtitleMode_PrefersCustomThenAutomaticThenNone()
    {
        Assert.Equal(CassieSubtitleSelection.Custom, ScpSl15FacilityLogic.SelectCassieSubtitleMode("自定义字幕", false));
        Assert.Equal(CassieSubtitleSelection.Custom, ScpSl15FacilityLogic.SelectCassieSubtitleMode("自定义字幕", true));
        Assert.Equal(CassieSubtitleSelection.Automatic, ScpSl15FacilityLogic.SelectCassieSubtitleMode("", true));
        Assert.Equal(CassieSubtitleSelection.Automatic, ScpSl15FacilityLogic.SelectCassieSubtitleMode("   ", true));
        Assert.Equal(CassieSubtitleSelection.None, ScpSl15FacilityLogic.SelectCassieSubtitleMode("", false));
        Assert.Equal(CassieSubtitleSelection.None, ScpSl15FacilityLogic.SelectCassieSubtitleMode(null, false));
    }

    [Fact]
    public void BuildCassieStatus_SanitizesValuesAndCapsQueuePreview()
    {
        var current = new CassieAnnouncementSummary
        {
            content = "MTF UNIT",
            priority = double.NaN,
            play_background = true,
            glitch_scale = -1.5,
        };
        var queued = new[]
        {
            new CassieAnnouncementSummary { content = "Q1", priority = 2.5678, play_background = true, glitch_scale = 0.5 },
            new CassieAnnouncementSummary { content = "Q2", priority = 1.0, play_background = false, glitch_scale = double.PositiveInfinity },
            new CassieAnnouncementSummary { content = "Q3", priority = 0.0, play_background = true, glitch_scale = 1.0 },
        };

        var snap = ScpSl15FacilityLogic.BuildCassieStatus(isSpeaking: true, current: current, queued: queued, maxQueuedPreview: 2);
        Assert.True(snap.is_speaking);
        Assert.Equal(3, snap.queue_count);
        Assert.NotNull(snap.current);
        Assert.Equal("MTF UNIT", snap.current!.content);
        Assert.Equal(0.0, snap.current.priority);
        Assert.Equal(0.0, snap.current.glitch_scale);
        Assert.Equal(2, snap.queued.Count);
        Assert.Equal(2.568, snap.queued[0].priority);
        Assert.Equal(0.0, snap.queued[1].glitch_scale);

        var idle = ScpSl15FacilityLogic.BuildCassieStatus(false, null, null);
        Assert.False(idle.is_speaking);
        Assert.Equal(0, idle.queue_count);
        Assert.Null(idle.current);
        Assert.Empty(idle.queued);
    }

    // ────────────── 15.0 玩家描边参数规整与优先级冲突检测（Outlines） ──────────────

    [Theory]
    [InlineData("list", true, "list")]
    [InlineData("ADD", true, "add")]
    [InlineData(" Remove ", true, "remove")]
    [InlineData("clear", true, "clear")]
    [InlineData("", false, "")]
    [InlineData(null, false, "")]
    [InlineData("edit", false, "")]
    public void TryNormalizeOutlineAction_ValidatesActions(string? raw, bool expectedOk, string expected)
    {
        Assert.Equal(expectedOk, ScpSl15FacilityLogic.TryNormalizeOutlineAction(raw, out string norm));
        Assert.Equal(expected, norm);
    }

    [Fact]
    public void TryNormalizeOutlineParams_ClampsBoundsAndRejectsNonFinite()
    {
        Assert.True(ScpSl15FacilityLogic.TryNormalizeOutlineParams(null, null, null, out float t0, out float s0, out int p0));
        Assert.Equal(2.0f, t0);
        Assert.Equal(0.0f, s0);
        Assert.Equal(0, p0);

        Assert.True(ScpSl15FacilityLogic.TryNormalizeOutlineParams(50f, 5f, 999, out float t1, out float s1, out int p1));
        Assert.Equal(10.0f, t1);
        Assert.Equal(1.0f, s1);
        Assert.Equal(100, p1);

        Assert.True(ScpSl15FacilityLogic.TryNormalizeOutlineParams(0f, -1f, -999, out float t2, out float s2, out int p2));
        Assert.Equal(0.1f, t2);
        Assert.Equal(0.0f, s2);
        Assert.Equal(-100, p2);

        Assert.False(ScpSl15FacilityLogic.TryNormalizeOutlineParams(float.NaN, 0f, 0, out _, out _, out _));
        Assert.False(ScpSl15FacilityLogic.TryNormalizeOutlineParams(2f, float.PositiveInfinity, 0, out _, out _, out _));
    }

    [Fact]
    public void OutlineHelpers_DetectPriorityConflictAndFormatHexColor()
    {
        Assert.False(ScpSl15FacilityLogic.HasOutlinePriorityConflict(null, 0));
        Assert.False(ScpSl15FacilityLogic.HasOutlinePriorityConflict(new[] { 1, 2, 5 }, 0));
        Assert.True(ScpSl15FacilityLogic.HasOutlinePriorityConflict(new[] { 1, 0, 5 }, 0));

        Assert.Equal("#FF0080", ScpSl15FacilityLogic.FormatColorHex(1f, 0f, 128f / 255f, 1f));
        Assert.Equal("#00FF0080", ScpSl15FacilityLogic.FormatColorHex(0f, 1f, 0f, 128f / 255f));
        Assert.Equal("#00000000", ScpSl15FacilityLogic.FormatColorHex(float.NaN, -1f, float.NegativeInfinity, 0f));
    }

    [Fact]
    public void SelectTightestContainingRoomIndex_PrefersInnerSurfaceBuildingOverExteriorAndSkipsDegenerate()
    {
        var rooms = new[]
        {
            // 0: 退化零体积（无 MeshRenderer）
            new RoomBoundsEntry(10, 10, 1000, 1000, 10, 10),
            // 1: 非有限坐标
            new RoomBoundsEntry(double.NaN, 100, 900, 1100, -100, 100),
            // 2: 大范围 SzExterior（包含所有地表建筑）
            new RoomBoundsEntry(-200, 200, 950, 1100, -200, 200),
            // 3: 室内建筑 SzGarage（完全位于 SzExterior 内部）
            new RoomBoundsEntry(0, 30, 990, 1010, -20, 20),
            // 4: 更小的子空间 SzCassie
            new RoomBoundsEntry(5, 15, 995, 1005, -5, 5),
        };

        // 命中三层嵌套点：选择体积最小的 SzCassie（索引 4）
        Assert.Equal(4, ScpSl15FacilityLogic.SelectTightestContainingRoomIndex(10, 1000, 0, rooms));
        // 命中 SzGarage 但不在 SzCassie：选择 SzGarage（索引 3）而非 SzExterior（索引 2）
        Assert.Equal(3, ScpSl15FacilityLogic.SelectTightestContainingRoomIndex(25, 1000, 15, rooms));
        // 仅位于 SzExterior（例如 FreeFlight 高空 30 m 处）：选择 SzExterior（索引 2）
        Assert.Equal(2, ScpSl15FacilityLogic.SelectTightestContainingRoomIndex(120, 1040, -80, rooms));
        // 越界 / 非有限输入 / 空列表
        Assert.Equal(-1, ScpSl15FacilityLogic.SelectTightestContainingRoomIndex(500, 1000, 0, rooms));
        Assert.Equal(-1, ScpSl15FacilityLogic.SelectTightestContainingRoomIndex(double.NaN, 1000, 0, rooms));
        Assert.Equal(-1, ScpSl15FacilityLogic.SelectTightestContainingRoomIndex(10, 1000, 0, null));
    }

    [Theory]
    [InlineData(null, true, "all")]
    [InlineData("", true, "all")]
    [InlineData("all", true, "all")]
    [InlineData("EVERYONE", true, "all")]
    [InlineData("team", true, "team")]
    [InlineData("role", true, "roles")]
    [InlineData("ROLES", true, "roles")]
    [InlineData("viewers", true, "viewers")]
    [InlineData("players", true, "viewers")]
    [InlineData("selection", true, "viewers")]
    [InlineData("private", false, "")]
    public void TryNormalizeOutlineVisibility_ValidatesModesAndAliases(string? raw, bool expectedOk, string expected)
    {
        Assert.Equal(expectedOk, ScpSl15FacilityLogic.TryNormalizeOutlineVisibility(raw, out string norm));
        Assert.Equal(expected, norm);
    }

    [Theory]
    [InlineData("OutlineEffect", "all")]
    [InlineData("TeamBasedOutlineEffect", "team")]
    [InlineData("RoleBasedOutlineEffect", "roles")]
    [InlineData("SelectionBasedOutlineEffect", "viewers")]
    [InlineData(null, "all")]
    public void ClassifyOutlineVisibilityType_MapsSubclassNames(string? typeName, string expected)
    {
        Assert.Equal(expected, ScpSl15FacilityLogic.ClassifyOutlineVisibilityType(typeName));
    }

    [Fact]
    public void SummarizeAdminToys_GroupsOfficialNineWrappersAndFallback()
    {
        var summary = ScpSl15FacilityLogic.SummarizeAdminToys(new string?[]
        {
            "TextToy",
            "TextToy",
            "PrimitiveObjectToy",
            "LightSourceToy",
            "InteractableToy",
            "SpeakerToy",
            "WaypointToy",
            "CameraToy",
            "ShootingTargetToy",
            "CapybaraToy",
            "UnknownCustomToy",
        });

        Assert.Equal(11, summary.total);
        Assert.Equal(2, summary.by_type["text"]);
        Assert.Equal(1, summary.by_type["primitive"]);
        Assert.Equal(1, summary.by_type["light"]);
        Assert.Equal(1, summary.by_type["interactable"]);
        Assert.Equal(1, summary.by_type["speaker"]);
        Assert.Equal(1, summary.by_type["waypoint"]);
        Assert.Equal(1, summary.by_type["camera"]);
        Assert.Equal(1, summary.by_type["shooting_target"]);
        Assert.Equal(1, summary.by_type["capybara"]);
        Assert.Equal(1, summary.by_type["other"]);

        var empty = ScpSl15FacilityLogic.SummarizeAdminToys(null);
        Assert.Equal(0, empty.total);
        Assert.Empty(empty.by_type);
    }

    [Fact]
    public void IntercomControlHelpers_SanitizeDisplayTextAndNormalizeCooldown()
    {
        // 空串允许（表示清空屏幕覆盖文案，恢复游戏原生状态显示），null 拒绝
        Assert.False(ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText(null, out _));
        Assert.True(ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText("", out string empty));
        Assert.Equal("", empty);

        // 换行统一与控制字符清洗
        Assert.True(ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText("ALERT\r\nLINE2\0\u0007\tOK", out string clean));
        Assert.Equal("ALERT\nLINE2\tOK", clean);

        // 长度上限校验（512）
        string exactMax = new string('Z', ScpSl15FacilityLogic.MaxIntercomDisplayTextLength);
        Assert.True(ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText(exactMax, out string ok));
        Assert.Equal(ScpSl15FacilityLogic.MaxIntercomDisplayTextLength, ok.Length);
        Assert.False(ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText(exactMax + "!", out _));

        // 冷却时间校验与钳制
        Assert.False(ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(null, out _));
        Assert.False(ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(-0.1f, out _));
        Assert.False(ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(float.NaN, out _));
        Assert.False(ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(float.PositiveInfinity, out _));

        Assert.True(ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(0f, out float cd0));
        Assert.Equal(0f, cd0);
        Assert.True(ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(45.5f, out float cd45));
        Assert.Equal(45.5f, cd45);
        Assert.True(ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(9999f, out float cdMax));
        Assert.Equal(ScpSl15FacilityLogic.MaxIntercomCooldownSeconds, cdMax);
    }

    [Fact]
    public void IntercomDisplayText_StripsTmpRichTextTagsAndUnicodeCfChars()
    {
        string raw = "\uFEFF<size=800><color=red>设施广播</color></size><sprite=1>\u200B\u202E\u2066状态\u2069";
        Assert.True(ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText(raw, out string clean));
        Assert.Equal("设施广播状态", clean);

        // 零宽拆分标签绕过与未闭合标签
        Assert.True(ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText("<v\u200Boffset=999>警告</voffset> <size=99", out string clean2));
        Assert.Equal("警告 ＜size=99", clean2);
    }
}
