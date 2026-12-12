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
public class ScpSl15CompatTests : IDisposable
{
    public ScpSl15CompatTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    // ────────────── 房间名双向别名（Outside <-> SzExterior） ──────────────

    [Fact]
    public void ResolveRoomNameCandidates_MapsOutsideAndSzExteriorBidirectionally()
    {
        var fromOutside = ScpSl15Compat.ResolveRoomNameCandidates("Outside");
        Assert.Equal(new[] { "Outside", "SzExterior" }, fromOutside);

        var fromOutsideLower = ScpSl15Compat.ResolveRoomNameCandidates("  outside  ");
        Assert.Equal(new[] { "outside", "SzExterior" }, fromOutsideLower);

        var fromSzExterior = ScpSl15Compat.ResolveRoomNameCandidates("SzExterior");
        Assert.Equal(new[] { "SzExterior", "Outside" }, fromSzExterior);

        var fromSzExteriorLower = ScpSl15Compat.ResolveRoomNameCandidates("szexterior");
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
        var candidates = ScpSl15Compat.ResolveRoomNameCandidates($" {roomName} ");
        Assert.Equal(new[] { roomName }, candidates);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveRoomNameCandidates_EmptyInputReturnsEmpty(string? input)
    {
        Assert.Empty(ScpSl15Compat.ResolveRoomNameCandidates(input));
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
        var result = ScpSl15Compat.ResolveElevatorGroupNames(alias);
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
        Assert.Empty(ScpSl15Compat.ResolveElevatorGroupNames(alias));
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
        Assert.Equal(expected, ScpSl15Compat.IsNonHumanVehicleRole(roleCode));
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
        Assert.False(ScpSl15Compat.ComputeRoomHasGrid("HeavyContainment", true, 2, 3, notAlignedWithGrid: true));
        Assert.False(ScpSl15Compat.ComputeRoomHasGrid("Surface", false, 0, 0, notAlignedWithGrid: true));

        // 15.0 MainCoords = null (hasMainCoords = false) -> 无网格
        Assert.False(ScpSl15Compat.ComputeRoomHasGrid("LightContainment", false, 0, 0, notAlignedWithGrid: false));

        // 14.x Surface 默认 (0,0) -> 无网格
        Assert.False(ScpSl15Compat.ComputeRoomHasGrid("Surface", true, 0, 0, notAlignedWithGrid: false));

        // 正常 LCZ/HCZ/EZ 房间，即使落在 (0,0) 也算有效网格
        Assert.True(ScpSl15Compat.ComputeRoomHasGrid("LightContainment", true, 0, 0, notAlignedWithGrid: false));
        Assert.True(ScpSl15Compat.ComputeRoomHasGrid("HeavyContainment", true, -3, 4, notAlignedWithGrid: false));

        // 15.0 若地表某房间对齐网格且拥有非零 MainCoords，视为有网格
        Assert.True(ScpSl15Compat.ComputeRoomHasGrid("Surface", true, 1, 2, notAlignedWithGrid: false));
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
        Assert.True(ScpSl15Compat.TryConvertFiniteDouble(123.5f, out double fromFloat));
        Assert.Equal(123.5, fromFloat, precision: 3);

        Assert.True(ScpSl15Compat.TryConvertFiniteDouble(456.75d, out double fromDouble));
        Assert.Equal(456.75, fromDouble, precision: 6);

        Assert.True(ScpSl15Compat.TryConvertFiniteDouble(42, out double fromInt));
        Assert.Equal(42.0, fromInt);

        Assert.True(ScpSl15Compat.TryConvertFiniteDouble(12.25m, out double fromDecimal));
        Assert.Equal(12.25, fromDecimal);

        Assert.False(ScpSl15Compat.TryConvertFiniteDouble(null, out _));
        Assert.False(ScpSl15Compat.TryConvertFiniteDouble(float.NaN, out _));
        Assert.False(ScpSl15Compat.TryConvertFiniteDouble(double.PositiveInfinity, out _));
        Assert.False(ScpSl15Compat.TryConvertFiniteDouble("123.4", out _));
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
}
