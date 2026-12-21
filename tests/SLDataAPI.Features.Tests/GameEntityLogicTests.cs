// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Replay;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>
/// SCP:SL 15.0 实体命名、电梯别名、网格坐标判定、受击角色过滤与本地化回归测试。
/// </summary>
public class GameEntityLogicTests : IDisposable
{
    public GameEntityLogicTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    // ────────────── 房间名双向别名（Outside <-> SzExterior） ──────────────

    [Fact]
    public void ResolveRoomNameCandidates_MapsOutsideAndSzExteriorBidirectionally()
    {
        var fromOutside = GameEntityLogic.ResolveRoomNameCandidates("Outside");
        Assert.Equal(new[] { "Outside", "SzExterior" }, fromOutside);

        var fromOutsideLower = GameEntityLogic.ResolveRoomNameCandidates("  outside  ");
        Assert.Equal(new[] { "outside", "SzExterior" }, fromOutsideLower);

        var fromSzExterior = GameEntityLogic.ResolveRoomNameCandidates("SzExterior");
        Assert.Equal(new[] { "SzExterior", "Outside" }, fromSzExterior);

        var fromSzExteriorLower = GameEntityLogic.ResolveRoomNameCandidates("szexterior");
        Assert.Equal(new[] { "szexterior", "Outside" }, fromSzExteriorLower);
    }

    [Theory]
    [InlineData("LczCheckpointC")]
    [InlineData("HczCheckpointC")]
    [InlineData("LczGreenhouse2")]
    [InlineData("SzGateA")]
    [InlineData("SzGateB")]
    [InlineData("SzCassie")]
    [InlineData("SzGarage")]
    [InlineData("Hcz106")]
    public void ResolveRoomNameCandidates_PreservesRegularAndNew15Rooms(string roomName)
    {
        var candidates = GameEntityLogic.ResolveRoomNameCandidates($" {roomName} ");
        Assert.Equal(new[] { roomName }, candidates);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveRoomNameCandidates_EmptyInputReturnsEmpty(string? input)
    {
        Assert.Empty(GameEntityLogic.ResolveRoomNameCandidates(input));
    }

    // ────────────── 电梯别名（14.x + 15.0 新增） ──────────────

    [Theory]
    [InlineData("nuke", new[] { "Nuke01", "Nuke02" })]
    [InlineData("NUKE", new[] { "Nuke01", "Nuke02" })]
    [InlineData("scp049", new[] { "Scp049" })]
    [InlineData("gatea", new[] { "GateA01", "GateA02" })]
    [InlineData("gateb", new[] { "GateB" })]
    [InlineData("lifta", new[] { "LczA01", "LczA02" })]
    [InlineData("liftb", new[] { "LczB01", "LczB02" })]
    [InlineData("lcza", new[] { "LczA01", "LczA02" })]
    [InlineData("lczb", new[] { "LczB01", "LczB02" })]
    [InlineData("serverroom", new[] { "ServerRoom" })]
    [InlineData("lczc", new[] { "LczC01", "LczC02" })]
    [InlineData("liftc", new[] { "LczC01", "LczC02" })]
    [InlineData("scp914", new[] { "Scp914" })]
    [InlineData("914", new[] { "Scp914" })]
    [InlineData("szminiwave", new[] { "SzMiniwaveSpawn01", "SzMiniwaveSpawn02", "SzMiniwaveSpawn03", "SzMiniwaveSpawn04", "SzMiniwaveSpawn05" })]
    [InlineData("miniwave", new[] { "SzMiniwaveSpawn01", "SzMiniwaveSpawn02", "SzMiniwaveSpawn03", "SzMiniwaveSpawn04", "SzMiniwaveSpawn05" })]
    public void ResolveElevatorGroupNames_ResolvesLegacyAnd15Aliases(string alias, string[] expected)
    {
        var result = GameEntityLogic.ResolveElevatorGroupNames(alias);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ElA")]
    [InlineData("UnknownLift")]
    public void ResolveElevatorGroupNames_UnknownAliasReturnsEmpty(string? alias)
    {
        Assert.Empty(GameEntityLogic.ResolveElevatorGroupNames(alias));
    }

    // ────────────── 非人类受击角色过滤（DrivableChaosCar / Scp953） ──────────────

    [Theory]
    [InlineData("DrivableChaosCar", true)]
    [InlineData("drivablechaoscar", true)]
    [InlineData("  DrivableChaosCar  ", true)]
    [InlineData("ClassD", false)]
    [InlineData("ChaosRifleman", false)]
    [InlineData("Scp953", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void IsNonHumanVehicleRole_DetectsDrivableChaosCar(string? roleCode, bool expected)
    {
        Assert.Equal(expected, GameEntityLogic.IsNonHumanVehicleRole(roleCode));
    }

    [Theory]
    [InlineData("DrivableChaosCar", true)]
    [InlineData("Scp953", true)]
    [InlineData("Scp173", true)]
    [InlineData("Scp0492", true)]
    [InlineData("ClassD", false)]
    [InlineData("Scientist", false)]
    [InlineData("NtfCaptain", false)]
    [InlineData("ChaosMarauder", false)]
    [InlineData("Tutorial", false)]
    [InlineData("FacilityGuard", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void HitboxStatsPolicy_IsExcludedVictimRole_ExcludesVehicleAndScp(string? roleCode, bool expectedExcluded)
    {
        Assert.Equal(expectedExcluded, HitboxStatsPolicy.IsExcludedVictimRole(roleCode));
    }

    // ────────────── 房间网格判定（MainCoords? + NotAlignedWithGrid） ──────────────

    [Fact]
    public void ComputeRoomHasGrid_Respects15FlagsAnd14SurfaceFallback()
    {
        // 15.0 NotAlignedWithGrid = true -> 无网格
        Assert.False(GameEntityLogic.ComputeRoomHasGrid("HeavyContainment", true, 2, 3, notAlignedWithGrid: true));
        Assert.False(GameEntityLogic.ComputeRoomHasGrid("Surface", false, 0, 0, notAlignedWithGrid: true));

        // 15.0 MainCoords = null (hasMainCoords = false) -> 无网格
        Assert.False(GameEntityLogic.ComputeRoomHasGrid("LightContainment", false, 0, 0, notAlignedWithGrid: false));

        // 14.x Surface 默认 (0,0) -> 无网格
        Assert.False(GameEntityLogic.ComputeRoomHasGrid("Surface", true, 0, 0, notAlignedWithGrid: false));

        // 正常 LCZ/HCZ/EZ 房间，即使落在 (0,0) 也算有效网格
        Assert.True(GameEntityLogic.ComputeRoomHasGrid("LightContainment", true, 0, 0, notAlignedWithGrid: false));
        Assert.True(GameEntityLogic.ComputeRoomHasGrid("HeavyContainment", true, -3, 4, notAlignedWithGrid: false));

        // 15.0 若地表某房间对齐网格且拥有非零 MainCoords，视为有网格
        Assert.True(GameEntityLogic.ComputeRoomHasGrid("Surface", true, 1, 2, notAlignedWithGrid: false));
    }

    [Fact]
    public void ReplayRoomLookup_RespectsExportedHasGridFlag()
    {
        var exported = new object[]
        {
            new { name = "SzExterior", zone = "Surface", gx = 0, gz = 0, x = 10.0, z = 20.0, has_grid = false },
            new { name = "LczCheckpointC", zone = "LightContainment", gx = 2, gz = -1, x = 30.0, z = -15.0, has_grid = true },
            new { name = "OffGridProp", zone = "HeavyContainment", gx = 5, gz = 5, x = 75.0, z = 75.0, has_grid = false },
        };

        var lookup = ReplayRoomLookup.FromExportedRooms(exported);
        Assert.Equal(1, lookup.GridRoomCount);
        Assert.Equal((2, -1), lookup.Resolve("LightContainment", "LczCheckpointC", 30.0, -15.0));
        Assert.Equal((null, null), lookup.Resolve("Surface", "SzExterior", 10.0, 20.0));
        Assert.Equal((null, null), lookup.Resolve("HeavyContainment", "OffGridProp", 75.0, 75.0));
    }

    // ────────────── 跨版本数值转换（float / double） ──────────────

    [Fact]
    public void TryConvertFiniteDouble_HandlesNumericTypesAndRejectsNonFinite()
    {
        Assert.True(GameEntityLogic.TryConvertFiniteDouble(123.5f, out double fromFloat));
        Assert.Equal(123.5, fromFloat, precision: 3);

        Assert.True(GameEntityLogic.TryConvertFiniteDouble(456.75d, out double fromDouble));
        Assert.Equal(456.75, fromDouble, precision: 6);

        Assert.True(GameEntityLogic.TryConvertFiniteDouble(42, out double fromInt));
        Assert.Equal(42.0, fromInt);

        Assert.True(GameEntityLogic.TryConvertFiniteDouble(12.25m, out double fromDecimal));
        Assert.Equal(12.25, fromDecimal);

        Assert.False(GameEntityLogic.TryConvertFiniteDouble(null, out _));
        Assert.False(GameEntityLogic.TryConvertFiniteDouble(float.NaN, out _));
        Assert.False(GameEntityLogic.TryConvertFiniteDouble(double.PositiveInfinity, out _));
        Assert.False(GameEntityLogic.TryConvertFiniteDouble("123.4", out _));
    }

    // ────────────── 15.0 新增角色本地化 ──────────────

    [Fact]
    public void Localization_CoversNew15RolesInZhAndEn()
    {
        Localization.SetLanguage("zh-CN");
        Assert.Equal("SCP-953", Localization.DataRoleText("Scp953", 30));
        Assert.Equal("SCP-953", Localization.VoiceRoleText("Scp953"));
        Assert.Equal("混沌装甲车", Localization.DataRoleText("DrivableChaosCar", 31));
        Assert.Equal("混沌装甲车", Localization.VoiceRoleText("DrivableChaosCar"));

        Localization.SetLanguage("en");
        Assert.Equal("SCP-953", Localization.DataRoleText("Scp953", 30));
        Assert.Equal("SCP-953", Localization.VoiceRoleText("Scp953"));
        Assert.Equal("Chaos Insurgency Car", Localization.DataRoleText("DrivableChaosCar", 31));
        Assert.Equal("Chaos Insurgency Car", Localization.VoiceRoleText("DrivableChaosCar"));
    }

    // ────────────── 15.0 新增状态效果别名与本地化 ──────────────

    [Theory]
    [InlineData("burning", "Burned")]
    [InlineData("burn", "Burned")]
    [InlineData("flash", "Flashed")]
    [InlineData("amnesiaitems", "Amnesia")]
    [InlineData("barbed_wire", "BarbedWire")]
    [InlineData("wire", "BarbedWire")]
    [InlineData("grapple", "Grappled")]
    [InlineData("scp953grapple", "Grappled")]
    [InlineData("hex", "Hexed")]
    [InlineData("bewitched", "Hexed")]
    [InlineData("mouse_lock", "MouseLock")]
    [InlineData("lockmouse", "MouseLock")]
    public void ResolveEffectCanonicalName_SupportsLegacyAnd15Aliases(string alias, string expected)
    {
        Assert.Equal(expected, GameEntityLogic.ResolveEffectCanonicalName(alias));
    }

    [Theory]
    [InlineData("BarbedWire", true)]
    [InlineData("barbed_wire", true)]
    [InlineData("Grappled", true)]
    [InlineData("grapple", true)]
    [InlineData("Hexed", true)]
    [InlineData("bewitched", true)]
    [InlineData("MouseLock", true)]
    [InlineData("mouse_lock", true)]
    [InlineData("Burned", false)]
    [InlineData("Flashed", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void IsNew15StatusEffect_DetectsOnly15Effects(string? effectName, bool expected)
    {
        Assert.Equal(expected, GameEntityLogic.IsNew15StatusEffect(effectName));
    }

    [Fact]
    public void Localization_CoversNew15EffectsRoomsAndElevatorsInZhAndEn()
    {
        Localization.SetLanguage("zh-CN");
        Assert.Equal("铁丝网", Localization.EffectText("BarbedWire"));
        Assert.Equal("擒拿", Localization.EffectText("Grappled"));
        Assert.Equal("魅惑", Localization.EffectText("Hexed"));
        Assert.Equal("视角锁定", Localization.EffectText("MouseLock"));
        Assert.Equal("CustomEffect", Localization.EffectText("CustomEffect"));

        Assert.Equal("地表外部", Localization.RoomText("SzExterior"));
        Assert.Equal("轻收容区C检查点", Localization.RoomText("LczCheckpointC"));
        Assert.Equal("重收容区C检查点", Localization.RoomText("HczCheckpointC"));
        Assert.Equal("轻收容区温室2 (VT-01)", Localization.RoomText("LczGreenhouse2"));
        Assert.Equal("地表A门", Localization.RoomText("SzGateA"));
        Assert.Equal("地表B门", Localization.RoomText("SzGateB"));
        Assert.Equal("地表CASSIE室", Localization.RoomText("SzCassie"));
        Assert.Equal("地表车库", Localization.RoomText("SzGarage"));
        // 既有 14.x 房间名保持原样回退（向后兼容）
        Assert.Equal("LczArmory", Localization.RoomText("LczArmory"));

        Assert.Equal("SCP-914电梯", Localization.ElevatorText("Scp914"));
        Assert.Equal("轻收容C电梯01", Localization.ElevatorText("LczC01"));
        Assert.Equal("轻收容C电梯02", Localization.ElevatorText("LczC02"));
        Assert.Equal("地表小波次电梯01", Localization.ElevatorText("SzMiniwaveSpawn01"));
        Assert.Equal("地表小波次电梯05", Localization.ElevatorText("SzMiniwaveSpawn05"));
        Assert.Equal("CustomLift", Localization.ElevatorText("CustomLift"));

        Localization.SetLanguage("en");
        Assert.Equal("Barbed Wire", Localization.EffectText("BarbedWire"));
        Assert.Equal("Grappled", Localization.EffectText("Grappled"));
        Assert.Equal("Hexed", Localization.EffectText("Hexed"));
        Assert.Equal("Mouse Lock", Localization.EffectText("MouseLock"));
        Assert.Equal("Surface Exterior", Localization.RoomText("SzExterior"));
        Assert.Equal("LCZ Checkpoint C", Localization.RoomText("LczCheckpointC"));
        Assert.Equal("Surface Garage", Localization.RoomText("SzGarage"));
        Assert.Equal("SCP-914 Elevator", Localization.ElevatorText("Scp914"));
        Assert.Equal("LCZ C Elevator 01", Localization.ElevatorText("LczC01"));
        Assert.Equal("Surface Miniwave Elevator 03", Localization.ElevatorText("SzMiniwaveSpawn03"));
    }

    // ────────────── 15.0 语音广播生效频道与 ItemFlags 拆分 ──────────────

    [Theory]
    [InlineData(1, false, 1)] // Proximity，非广播台
    [InlineData(1, true, 6)]  // Proximity，满足 Intercom.CheckPerms -> Intercom (6)
    [InlineData(7, false, 7)] // SCP-939 Mimicry，非广播台
    [InlineData(7, true, 6)]  // SCP-939 广播台拟声录音 -> Intercom (6)
    [InlineData(0, true, 0)]  // None 保持 None
    public void ResolveEffectiveVoiceChannel_PromotesActiveIntercomBroadcasts(
        byte rawChannel, bool intercomBroadcast, byte expected)
    {
        Assert.Equal(expected, GameEntityLogic.ResolveEffectiveVoiceChannel(rawChannel, intercomBroadcast));
    }

    [Theory]
    [InlineData(1, true, true, 5)]   // 回合结算阶段优先于 Intercom（Proximity -> RoundSummary）
    [InlineData(3, true, true, 5)]   // 回合结算阶段 ScpChat -> RoundSummary
    [InlineData(7, true, true, 7)]   // 回合结算阶段 SCP-939 Mimicry 保持 Mimicry（对齐 StandardVoiceModule）
    [InlineData(7, true, false, 6)]  // 非结算阶段 SCP-939 广播台拟声 -> Intercom
    [InlineData(0, true, true, 0)]   // None 保持 None
    public void ResolveEffectiveVoiceChannel_RespectsRoundSummaryPrecedenceOverIntercom(
        byte rawChannel, bool intercomBroadcast, bool roundSummaryActive, byte expected)
    {
        Assert.Equal(
            expected,
            GameEntityLogic.ResolveEffectiveVoiceChannel(rawChannel, intercomBroadcast, roundSummaryActive));
    }

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("", new string[0])]
    [InlineData("None", new string[0])]
    [InlineData("0", new string[0])]
    [InlineData("Metal", new[] { "Metal" })]
    [InlineData("Lethal, Firearm, Metal", new[] { "Lethal", "Firearm", "Metal" })]
    [InlineData("  Access , , Seasonal , None ", new[] { "Access", "Seasonal" })]
    public void SplitFlagsNames_ParsesFlagsStringsCleanly(string? raw, string[] expected)
    {
        Assert.Equal(expected, GameEntityLogic.SplitFlagsNames(raw));
    }
}
