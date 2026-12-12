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
}
