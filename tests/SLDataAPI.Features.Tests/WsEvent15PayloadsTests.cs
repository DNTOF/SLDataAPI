// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>
/// SCP:SL 15.0 / LabAPI 1.2 扩展 WebSocket 事件载荷构造器（<see cref="WsEvent15Payloads"/>）单元测试。
/// </summary>
public class WsEvent15PayloadsTests
{
    [Fact]
    public void BuildCassieAnnouncement_NormalizesValuesAndHandlesNonFinite()
    {
        JObject normal = WsEvent15Payloads.BuildCassieAnnouncement("MTF UNIT EPSILON 11", 1.25f, true, 0.5f);
        Assert.Equal("MTF UNIT EPSILON 11", normal["content"]?.Value<string>());
        Assert.Equal(1.25, normal["priority"]!.Value<double>(), precision: 3);
        Assert.True(normal["play_background"]!.Value<bool>());
        Assert.Equal(0.5, normal["glitch_scale"]!.Value<double>(), precision: 3);

        JObject weird = WsEvent15Payloads.BuildCassieAnnouncement(null, float.NaN, false, float.PositiveInfinity);
        Assert.Equal("", weird["content"]?.Value<string>());
        Assert.Equal(0.0, weird["priority"]!.Value<double>());
        Assert.False(weird["play_background"]!.Value<bool>());
        Assert.Equal(0.0, weird["glitch_scale"]!.Value<double>());
    }

    [Fact]
    public void BuildScp079Scan_CleansNullAndBlankEntries()
    {
        JObject payload = WsEvent15Payloads.BuildScp079Scan(
            new string?[] { "ClassD", " ", null, " FoundationForces " },
            new string?[] { "LightContainment", "", "Surface" });

        var teams = payload["teams"] as JArray;
        var zones = payload["zones"] as JArray;
        Assert.NotNull(teams);
        Assert.NotNull(zones);
        Assert.Equal(new[] { "ClassD", "FoundationForces" }, teams!.ToObject<string[]>());
        Assert.Equal(new[] { "LightContainment", "Surface" }, zones!.ToObject<string[]>());

        JObject empty = WsEvent15Payloads.BuildScp079Scan(null, null);
        Assert.Empty((JArray)empty["teams"]!);
        Assert.Empty((JArray)empty["zones"]!);
    }

    [Fact]
    public void BuildScp079LostSignal_ClampsNegativeAndNonFiniteDuration()
    {
        JObject active = WsEvent15Payloads.BuildScp079LostSignal(true, 12.345f);
        Assert.True(active["lost"]!.Value<bool>());
        Assert.Equal(12.35, active["lockout_duration"]!.Value<double>(), precision: 2);

        JObject recovered = WsEvent15Payloads.BuildScp079LostSignal(false, -5f);
        Assert.False(recovered["lost"]!.Value<bool>());
        Assert.Equal(0.0, recovered["lockout_duration"]!.Value<double>());

        JObject nan = WsEvent15Payloads.BuildScp079LostSignal(true, float.NaN);
        Assert.Equal(0.0, nan["lockout_duration"]!.Value<double>());
    }

    [Fact]
    public void BuildScp096Attack_IncludesOnlyApplicableFields()
    {
        JObject playerAttack = WsEvent15Payloads.BuildScp096Attack("SlapLeft", isTracked: true);
        Assert.Equal("SlapLeft", playerAttack["attack_type"]?.Value<string>());
        Assert.True(playerAttack["is_tracked"]!.Value<bool>());
        Assert.Null(playerAttack["door"]);

        JObject doorAttack = WsEvent15Payloads.BuildScp096Attack("Charge", doorName: "HCZ_ARMORY");
        Assert.Equal("Charge", doorAttack["attack_type"]?.Value<string>());
        Assert.Equal("HCZ_ARMORY", doorAttack["door"]?.Value<string>());
        Assert.Null(doorAttack["is_tracked"]);

        JObject windowAttack = WsEvent15Payloads.BuildScp096Attack(null);
        Assert.Equal("", windowAttack["attack_type"]?.Value<string>());
        Assert.Null(windowAttack["is_tracked"]);
        Assert.Null(windowAttack["door"]);
    }

    [Fact]
    public void BuildScp106Attack_MapsBooleanFlags()
    {
        JObject payload = WsEvent15Payloads.BuildScp106Attack(isTraumatized: true, isCorroding: false);
        Assert.True(payload["is_traumatized"]!.Value<bool>());
        Assert.False(payload["is_corroding"]!.Value<bool>());
    }

    [Fact]
    public void BuildThrownKeycardDoor_TrimsFieldsAndOmitsEmptyRoom()
    {
        JObject withRoom = WsEvent15Payloads.BuildThrownKeycardDoor(" GATE_A ", "KeycardO5", " EzGateA ");
        Assert.Equal("GATE_A", withRoom["door"]?.Value<string>());
        Assert.Equal("KeycardO5", withRoom["keycard_type"]?.Value<string>());
        Assert.Equal("EzGateA", withRoom["room"]?.Value<string>());

        JObject withoutRoom = WsEvent15Payloads.BuildThrownKeycardDoor(null, null, "   ");
        Assert.Equal("", withoutRoom["door"]?.Value<string>());
        Assert.Equal("", withoutRoom["keycard_type"]?.Value<string>());
        Assert.Null(withoutRoom["room"]);
    }
}
