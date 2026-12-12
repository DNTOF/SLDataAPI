// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SLDataAPI.Replay;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ReplayFrameBuilderTests
{
    private static ReplayRoomLookup CreateSampleLookup() => ReplayRoomLookup.FromEntries(new[]
    {
        new ReplayRoomEntry("LczClassDSpawn", "LightContainment", gx: 2, gz: -3, x: 10.0, z: -20.0),
        new ReplayRoomEntry("HczStraight", "HeavyContainment", gx: 1, gz: 4, x: 50.0, z: 10.0),
        new ReplayRoomEntry("HczStraight", "HeavyContainment", gx: 5, gz: 8, x: 150.0, z: 90.0),
        new ReplayRoomEntry("LCZ_CustomHall", "LightContainment", gx: 3, gz: 1, x: 30.0, z: 5.0),
        new ReplayRoomEntry("Outside", "Surface", gx: 0, gz: 0, x: 0.0, z: 0.0),
    });

    private static ReplayPlayerSample MakePlayer(
        int id,
        double x = 10.0,
        double z = -20.0,
        double yaw = 90.0,
        string zone = "LightContainment",
        string room = "LczClassDSpawn",
        string role = "ClassD",
        string team = "ClassD",
        bool alive = true,
        bool isNpc = false,
        string? userId = null,
        string? nick = null,
        string? roomObj = null) =>
        new ReplayPlayerSample(
            playerId: id,
            userId: userId ?? $"7656119800000000{id}@steam",
            nickname: nick ?? $"Player{id}",
            roleCode: role,
            teamCode: team,
            zoneCode: zone,
            roomCode: room,
            x: x,
            z: z,
            yaw: yaw,
            alive: alive,
            isNpc: isNpc,
            roomObjectName: roomObj);

    [Fact]
    public void KeyframeCadence_EmitsAtZeroAndEvery5000Ms_SuppressesUnchangedBetween()
    {
        var builder = new ReplayFrameBuilder(CreateSampleLookup());
        var p1 = MakePlayer(1, x: 10.126, z: -20.004, yaw: 90.4);
        var p2 = MakePlayer(2, x: 50.0, z: 10.0, yaw: 180.0, zone: "HeavyContainment", room: "HczStraight", role: "Scp173", team: "SCPs");

        // t=0 -> full keyframes for all players
        var t0 = builder.ProcessTick(0, new[] { p2, p1 });
        Assert.Equal(2, t0.Count);
        JObject f1 = JObject.Parse(t0[0]);
        JObject f2 = JObject.Parse(t0[1]);

        Assert.Equal(0L, f1["t_ms"]!.Value<long>());
        Assert.Equal(1, f1["player_id"]!.Value<int>());
        Assert.Equal("LightContainment", f1["zone_code"]!.ToString());
        Assert.Equal("LczClassDSpawn", f1["room_code"]!.ToString());
        Assert.Equal(2, f1["gx"]!.Value<int>());
        Assert.Equal(-3, f1["gz"]!.Value<int>());
        Assert.Equal(10.13, f1["x"]!.Value<double>());
        Assert.Equal(-20.0, f1["z"]!.Value<double>());
        Assert.Equal(90, f1["yaw"]!.Value<int>());
        Assert.True(f1["kf"]!.Value<bool>());
        Assert.Equal("ClassD", f1["role_code"]!.ToString());
        Assert.Equal("ClassD", f1["team_code"]!.ToString());
        Assert.Equal("76561198000000001@steam", f1["userid"]!.ToString());
        Assert.Equal("Player1", f1["nickname"]!.ToString());
        Assert.True(f1["alive"]!.Value<bool>());
        Assert.Null(f1["npc"]);

        Assert.Equal(2, f2["player_id"]!.Value<int>());
        Assert.Equal(1, f2["gx"]!.Value<int>());
        Assert.Equal(4, f2["gz"]!.Value<int>());
        Assert.True(f2["kf"]!.Value<bool>());

        // Between 0 and 5000: unchanged players emit nothing
        for (long t = 200; t < 5000; t += 200)
            Assert.Empty(builder.ProcessTick(t, new[] { p1, p2 }));

        // t=5000 -> periodic global keyframes for every player even though stationary
        var t5000 = builder.ProcessTick(5000, new[] { p1, p2 });
        Assert.Equal(2, t5000.Count);
        Assert.All(t5000, line => Assert.True(JObject.Parse(line)["kf"]!.Value<bool>()));

        // t=5200..9800 -> silent
        Assert.Empty(builder.ProcessTick(5200, new[] { p1, p2 }));
        Assert.Empty(builder.ProcessTick(9800, new[] { p1, p2 }));

        // t=10000 -> periodic keyframes again
        var t10000 = builder.ProcessTick(10000, new[] { p1, p2 });
        Assert.Equal(2, t10000.Count);
        Assert.All(t10000, line => Assert.True(JObject.Parse(line)["kf"]!.Value<bool>()));
    }

    [Fact]
    public void ChangeThresholds_MovementYawWrapAndRoomZoneTriggerDeltas()
    {
        var builder = new ReplayFrameBuilder(CreateSampleLookup());

        // t=0 initial KF at (1.00, 0.00), yaw 358
        var init = builder.ProcessTick(0, new[] { MakePlayer(1, x: 1.00, z: 0.00, yaw: 358) });
        Assert.Single(init);

        // Move 0.04 m (< 0.05) -> suppressed
        Assert.Empty(builder.ProcessTick(200, new[] { MakePlayer(1, x: 1.04, z: 0.00, yaw: 358) }));

        // Slow creep: 1.00 -> 1.02 -> 1.05 (cumulative 0.05 m from last emitted 1.00) -> emits delta!
        Assert.Empty(builder.ProcessTick(400, new[] { MakePlayer(1, x: 1.02, z: 0.00, yaw: 358) }));
        var move1 = builder.ProcessTick(600, new[] { MakePlayer(1, x: 1.05, z: 0.00, yaw: 358) });
        Assert.Single(move1);
        JObject dm1 = JObject.Parse(move1[0]);
        Assert.Null(dm1["kf"]);
        Assert.Null(dm1["role_code"]);
        Assert.Equal(1.05, dm1["x"]!.Value<double>());

        // IEEE-754 edge: 1.05 -> 1.10 (exact 0.05 m) -> emits delta
        var move2 = builder.ProcessTick(800, new[] { MakePlayer(1, x: 1.10, z: 0.00, yaw: 358) });
        Assert.Single(move2);

        // Diagonal 0.03 in X + 0.04 in Z = exact 0.05 m -> emits delta
        var diag = builder.ProcessTick(1000, new[] { MakePlayer(1, x: 1.13, z: 0.04, yaw: 358) });
        Assert.Single(diag);

        // Yaw wrap-around: 358 -> 2 is 4 deg (< 5) -> suppressed
        Assert.Empty(builder.ProcessTick(1200, new[] { MakePlayer(1, x: 1.13, z: 0.04, yaw: 2) }));

        // Yaw wrap-around: 358 -> 3 is 5 deg (>= 5) -> emits delta
        var yawDelta = builder.ProcessTick(1400, new[] { MakePlayer(1, x: 1.13, z: 0.04, yaw: 3) });
        Assert.Single(yawDelta);
        JObject dy = JObject.Parse(yawDelta[0]);
        Assert.Equal(3, dy["yaw"]!.Value<int>());
        Assert.Null(dy["kf"]);

        // Room/zone change with identical coords/yaw -> emits delta with new grid coords
        var roomDelta = builder.ProcessTick(1600, new[] { MakePlayer(1, x: 1.13, z: 0.04, yaw: 3, zone: "HeavyContainment", room: "HczStraight") });
        Assert.Single(roomDelta);
        JObject dr = JObject.Parse(roomDelta[0]);
        Assert.Equal("HeavyContainment", dr["zone_code"]!.ToString());
        Assert.Equal("HczStraight", dr["room_code"]!.ToString());
        Assert.Equal(1, dr["gx"]!.Value<int>());
        Assert.Equal(4, dr["gz"]!.Value<int>());
        Assert.Null(dr["kf"]);
    }

    [Fact]
    public void JoinLeaveRoleTeamAliveAndNpc_ForceSinglePlayerKeyframeOrLeaveEvent()
    {
        var builder = new ReplayFrameBuilder(CreateSampleLookup());
        var p1 = MakePlayer(1);

        // t=0: only p1
        Assert.Single(builder.ProcessTick(0, new[] { p1 }));

        // t=400: p2 joins (mid-window) -> immediate KF for p2 ONLY; p1 unchanged -> suppressed
        var p2 = MakePlayer(2, isNpc: true);
        var joinTick = builder.ProcessTick(400, new[] { p1, p2 });
        Assert.Single(joinTick);
        JObject jf = JObject.Parse(joinTick[0]);
        Assert.Equal(2, jf["player_id"]!.Value<int>());
        Assert.True(jf["kf"]!.Value<bool>());
        Assert.True(jf["npc"]!.Value<bool>());

        // t=800: p1 changes role/team/alive -> immediate KF for p1 ONLY
        var p1Dead = MakePlayer(1, role: "Spectator", team: "Dead", alive: false, zone: "None", room: "");
        var roleTick = builder.ProcessTick(800, new[] { p1Dead, p2 });
        Assert.Single(roleTick);
        JObject rf = JObject.Parse(roleTick[0]);
        Assert.Equal(1, rf["player_id"]!.Value<int>());
        Assert.True(rf["kf"]!.Value<bool>());
        Assert.Equal("Spectator", rf["role_code"]!.ToString());
        Assert.Equal("Dead", rf["team_code"]!.ToString());
        Assert.False(rf["alive"]!.Value<bool>());
        Assert.Equal("unknown", rf["zone_code"]!.ToString());
        Assert.Equal("unknown", rf["room_code"]!.ToString());
        Assert.Equal(JTokenType.Null, rf["gx"]!.Type);
        Assert.Equal(JTokenType.Null, rf["gz"]!.Type);

        // t=1200: p2 leaves -> leave event ONLY
        var leaveTick = builder.ProcessTick(1200, new[] { p1Dead });
        Assert.Single(leaveTick);
        JObject lf = JObject.Parse(leaveTick[0]);
        Assert.Equal(1200L, lf["t_ms"]!.Value<long>());
        Assert.Equal(2, lf["player_id"]!.Value<int>());
        Assert.Equal("leave", lf["event"]!.ToString());
        Assert.Null(lf["kf"]);

        // t=1600: p2 rejoins -> immediate KF for p2 again
        var rejoinTick = builder.ProcessTick(1600, new[] { p1Dead, p2 });
        Assert.Single(rejoinTick);
        Assert.True(JObject.Parse(rejoinTick[0])["kf"]!.Value<bool>());

        // Global periodic keyframe at t=5000 is unaffected by mid-window single-player KFs
        var periodic = builder.ProcessTick(5000, new[] { p1Dead, p2 });
        Assert.Equal(2, periodic.Count);
        Assert.All(periodic, l => Assert.True(JObject.Parse(l)["kf"]!.Value<bool>()));
    }

    [Fact]
    public void RoomLookup_ResolvesDuplicateRoomsByProximity_UnnamedByObjectName_AndSurfaceAsNull()
    {
        var lookup = CreateSampleLookup();

        // Two HczStraight rooms: pick closest to player (x, z)
        var (gx1, gz1) = lookup.Resolve("HeavyContainment", "HczStraight", 48.0, 12.0);
        Assert.Equal((1, 4), (gx1, gz1));

        var (gx2, gz2) = lookup.Resolve("HeavyContainment", "HczStraight", 148.0, 92.0);
        Assert.Equal((5, 8), (gx2, gz2));

        // Unnamed room uses roomObjectName hint
        var (ugx, ugz) = lookup.Resolve("LightContainment", "Unnamed", 30.0, 5.0, roomObjectName: "LCZ_CustomHall");
        Assert.Equal((3, 1), (ugx, ugz));

        // Surface without grid -> null
        var (sgx, sgz) = lookup.Resolve("Surface", "Outside", 0.0, 0.0);
        Assert.Null(sgx);
        Assert.Null(sgz);

        // Outside any room -> null
        var (ngx, ngz) = lookup.Resolve("LightContainment", "unknown", 10.0, -20.0);
        Assert.Null(ngx);
        Assert.Null(ngz);
    }

    [Fact]
    public void ProcessTick_IsDeterministicRegardlessOfInputPlayerOrder()
    {
        var lookup = CreateSampleLookup();
        var b1 = new ReplayFrameBuilder(lookup);
        var b2 = new ReplayFrameBuilder(lookup);

        var ticks = new[]
        {
            (0L, new[] { MakePlayer(3, x: 1, z: 2, yaw: 10), MakePlayer(1, x: 5, z: 6, yaw: 20), MakePlayer(2, x: 9, z: 8, yaw: 30) }),
            (200L, new[] { MakePlayer(3, x: 1.2, z: 2, yaw: 10), MakePlayer(1, x: 5, z: 6, yaw: 26), MakePlayer(2, x: 9, z: 8, yaw: 30) }),
            (400L, new[] { MakePlayer(1, x: 5, z: 6, yaw: 26, role: "Scientist"), MakePlayer(3, x: 1.2, z: 2, yaw: 10) }), // p2 leaves
            (5000L, new[] { MakePlayer(3, x: 1.2, z: 2, yaw: 10), MakePlayer(1, x: 5, z: 6, yaw: 26, role: "Scientist") }),
        };

        var lines1 = new List<string>();
        var lines2 = new List<string>();
        foreach (var (t, players) in ticks)
        {
            lines1.AddRange(b1.ProcessTick(t, players));
            lines2.AddRange(b2.ProcessTick(t, players.Reverse().ToArray()));
        }

        Assert.Equal(lines1, lines2);
        Assert.Equal(b1.EmittedFrameCount, b2.EmittedFrameCount);
    }

    [Fact]
    public void BuildMapJson_ProducesExactSchema()
    {
        var builder = new ReplayFrameBuilder(CreateSampleLookup());
        builder.ProcessTick(0, new[] { MakePlayer(7, nick: "Bob\nEvil"), MakePlayer(2, nick: "Alice") });
        builder.ProcessTick(2000, new[] { MakePlayer(7, x: 12.0, nick: "Bob") });

        var layout = new JObject { ["seed"] = 42, ["ready"] = true };
        var rooms = new JArray { new JObject { ["name"] = "LczClassDSpawn", ["gx"] = 2, ["gz"] = -3 } };
        JObject map = builder.BuildMapJson(
            roundNumber: 3,
            roundStart: new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc),
            durationMs: 2500,
            seed: 42,
            writtenFrameCount: builder.EmittedFrameCount,
            droppedTicks: 1,
            truncated: true,
            layout: layout,
            rooms: rooms);

        Assert.Equal(1, map["version"]!.Value<int>());
        Assert.Equal("unity_world_xz", map["coord_space"]!.ToString());
        Assert.Equal("meters", map["units"]!.ToString());
        Assert.Equal(200, map["tick_ms"]!.Value<int>());
        Assert.Equal(5000, map["keyframe_ms"]!.Value<int>());
        Assert.Equal(3, map["round_number"]!.Value<int>());
        Assert.Equal("2026-12-05T10:00:00.0000000Z", map["started_at"]!.ToString());
        Assert.Equal(2500L, map["duration_ms"]!.Value<long>());
        Assert.Equal(42, map["seed"]!.Value<int>());
        Assert.Equal(builder.EmittedFrameCount, map["frame_count"]!.Value<long>());
        Assert.Equal(2, map["player_count"]!.Value<int>());
        Assert.Equal(1L, map["dropped_ticks"]!.Value<long>());
        Assert.True(map["truncated"]!.Value<bool>());

        var players = (JArray)map["players"]!;
        Assert.Equal(2, players.Count);
        Assert.Equal(2, players[0]["player_id"]!.Value<int>());
        Assert.Equal("Alice", players[0]["nickname"]!.ToString());
        Assert.Equal(7, players[1]["player_id"]!.Value<int>());
        Assert.Equal("Bob", players[1]["nickname"]!.ToString());
        Assert.Equal(42, map["layout"]!["seed"]!.Value<int>());
        Assert.Single((JArray)map["rooms"]!);
    }

    [Theory]
    [InlineData(-10.0, 350)]
    [InlineData(0.0, 0)]
    [InlineData(359.8, 0)]
    [InlineData(360.0, 0)]
    [InlineData(725.4, 5)]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    public void NormalizeYawDegrees_ClampsAndWrapsCleanly(double raw, int expected)
    {
        Assert.Equal(expected, ReplayFrameBuilder.NormalizeYawDegrees(raw));
    }

    [Fact]
    public void RoomLookup_Handles14LegacyRoomsWithoutHasGrid_And15RoomsWithHasGridFalse()
    {
        // 14.x ExportRooms 保持 9 字段结构（不含 has_grid）：Surface (0,0) 自动视为无网格，LCZ/HCZ 正常入表
        var rooms14 = new object[]
        {
            new { name = "Outside", zone = "Surface", shape = "Undefined", gx = 0, gz = 0, rot_y = 0, x = 0.0, z = 0.0, y = 1000.0 },
            new { name = "Lcz914", zone = "LightContainment", shape = "Endroom", gx = 2, gz = -1, rot_y = 90, x = 30.0, z = -15.0, y = 0.0 },
        };
        ReplayRoomLookup lookup14 = ReplayRoomLookup.FromExportedRooms(rooms14);
        Assert.Equal(1, lookup14.GridRoomCount);
        Assert.Equal((null, null), lookup14.Resolve("Surface", "Outside", 0.0, 0.0));
        Assert.Equal((2, -1), lookup14.Resolve("LightContainment", "Lcz914", 30.0, -15.0));

        // 15.0 ExportRooms 含 has_grid=false（如地表非网格 SzGateA）被显式过滤
        var rooms15 = new object[]
        {
            new { name = "SzGateA", zone = "Surface", shape = "Undefined", gx = 1, gz = 2, has_grid = false, rot_y = 0, x = 15.0, z = 30.0, y = 1000.0 },
            new { name = "LczGreenhouse2", zone = "LightContainment", shape = "Straight", gx = 3, gz = 1, has_grid = true, rot_y = 0, x = 45.0, z = 15.0, y = 0.0 },
        };
        ReplayRoomLookup lookup15 = ReplayRoomLookup.FromExportedRooms(rooms15);
        Assert.Equal(1, lookup15.GridRoomCount);
        Assert.Equal((null, null), lookup15.Resolve("Surface", "SzGateA", 15.0, 30.0));
        Assert.Equal((3, 1), lookup15.Resolve("LightContainment", "LczGreenhouse2", 45.0, 15.0));
    }

    [Fact]
    public void BuildMapJson_OmitsGeneratorsKey_WhenNull_For14Compatibility()
    {
        var builder = new ReplayFrameBuilder(ReplayRoomLookup.Empty);
        JObject map14 = builder.BuildMapJson(
            roundNumber: 1,
            roundStart: DateTime.UnixEpoch,
            durationMs: 1000,
            seed: 7,
            writtenFrameCount: 0,
            droppedTicks: 0,
            truncated: false,
            layout: null,
            rooms: new JArray(),
            generators: null);

        Assert.Null(map14["generators"]);

        JObject map15 = builder.BuildMapJson(
            roundNumber: 1,
            roundStart: DateTime.UnixEpoch,
            durationMs: 1000,
            seed: 7,
            writtenFrameCount: 0,
            droppedTicks: 0,
            truncated: false,
            layout: null,
            rooms: new JArray(),
            generators: new JArray { new JObject { ["type"] = "EmergencyGenerator" } });

        Assert.NotNull(map15["generators"]);
        Assert.Single((JArray)map15["generators"]!);
    }
}
