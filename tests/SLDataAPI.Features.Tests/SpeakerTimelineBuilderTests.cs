// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using SLDataAPI.Voice;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class SpeakerTimelineBuilderTests
{
    private static SpeakerSnapshot MakeSnap(
        int playerId = 7,
        string userId = "76561198000000001@steam",
        string nickname = "Alice",
        string roleCode = "ClassD",
        string role = "D级人员",
        string teamCode = "ClassD",
        string team = "D级",
        string zoneCode = "LightContainment",
        string zone = "轻收容区",
        string roomCode = "LczClassDSpawn",
        string room = "LczClassDSpawn",
        float health = 100f,
        IEnumerable<SpeakerItem>? items = null)
    {
        return new SpeakerSnapshot(
            playerId, userId, nickname,
            roleCode, role,
            teamCode, team,
            zoneCode, zone,
            roomCode, room,
            health, items);
    }

    [Fact]
    public void SingleBurst_ProducesOneSegmentWithEndAtLastFramePlusFrameMs()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap = MakeSnap();
        int providerCalls = 0;

        // 10ms frames from 100ms to 190ms (10 frames -> end at 200ms)
        for (int i = 0; i < 10; i++)
        {
            builder.OnFrame(
                netId: 101,
                playerId: 7,
                nickname: "Alice",
                userid: "76561198000000001@steam",
                channelCode: "Proximity",
                nowMs: 100.0 + i * 10.0,
                frameMs: 10.0,
                snapshotProvider: () => { providerCalls++; return snap; });
        }

        builder.CloseAll(500.0);

        Assert.Equal(1, providerCalls);
        JObject root = builder.ToJObject(
            16000, 500, 3,
            new DateTime(2026, 12, 5, 16, 30, 0, DateTimeKind.Local),
            "voice_round_3_20261205_163000.preview.wav");

        var segments = (JArray)root["segments"]!;
        Assert.Single(segments);
        Assert.Equal(100L, segments[0]["start_ms"]!.Value<long>());
        Assert.Equal(200L, segments[0]["end_ms"]!.Value<long>());
        Assert.Equal(7, segments[0]["player_id"]!.Value<int>());
        Assert.Equal("Alice", segments[0]["nickname"]!.Value<string>());
        Assert.Equal("76561198000000001@steam", segments[0]["userid"]!.Value<string>());
        Assert.Equal("Proximity", segments[0]["channel_code"]!.Value<string>());
        Assert.Equal("s1", segments[0]["snapshot_id"]!.Value<string>());

        var participants = (JArray)root["participants"]!;
        Assert.Single(participants);
        Assert.Equal(1, participants[0]["segments"]!.Value<int>());
        Assert.Equal(100L, participants[0]["speaking_ms"]!.Value<long>());
    }

    [Fact]
    public void GapOver800Ms_OpensSecondSegment_WhileExact800MsStaysInSameSegment()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap = MakeSnap();

        // Burst 1: frame at 0..10, then frame at 810..820 (gap since end 10 is exactly 800 -> stays open)
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 0.0, 10.0, () => snap);
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 810.0, 10.0, () => snap);

        // Gap > 800 ms: previous end is 820, next frame at 1621 (gap = 801 > 800) -> closes [0, 820] and opens [1621, 1631]
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 1621.0, 10.0, () => snap);
        builder.OnSpeakerGone(1, 5000.0);

        JObject root = builder.ToJObject(16000, 5000, 1, DateTime.Now, "r.preview.wav");
        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);

        Assert.Equal(0L, segments[0]["start_ms"]!.Value<long>());
        Assert.Equal(820L, segments[0]["end_ms"]!.Value<long>());
        Assert.Equal(1621L, segments[1]["start_ms"]!.Value<long>());
        Assert.Equal(1631L, segments[1]["end_ms"]!.Value<long>());

        var participants = (JArray)root["participants"]!;
        Assert.Single(participants);
        Assert.Equal(2, participants[0]["segments"]!.Value<int>());
        Assert.Equal(820L + 10L, participants[0]["speaking_ms"]!.Value<long>());
    }

    [Fact]
    public void OverlappingSpeakers_BothKept_SortedByStartMsThenPlayerId()
    {
        var builder = new SpeakerTimelineBuilder();
        var snapA = MakeSnap(playerId: 12, userId: "uA", nickname: "Bob");
        var snapB = MakeSnap(playerId: 3, userId: "uB", nickname: "Alice");

        // Bob (player 12) and Alice (player 3) start at the exact same ms and overlap
        builder.OnFrame(200, 12, "Bob", "uA", "Proximity", 500.0, 10.0, () => snapA);
        builder.OnFrame(100, 3, "Alice", "uB", "Radio", 500.0, 10.0, () => snapB);
        builder.OnFrame(200, 12, "Bob", "uA", "Proximity", 700.0, 10.0, () => snapA);
        builder.OnFrame(100, 3, "Alice", "uB", "Radio", 900.0, 10.0, () => snapB);
        builder.CloseAll(1200.0);

        JObject root = builder.ToJObject(16000, 1200, 2, DateTime.Now, "r.preview.wav");
        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);

        // Same start_ms (500) -> sorted by player_id ascending: 3 before 12
        Assert.Equal(3, segments[0]["player_id"]!.Value<int>());
        Assert.Equal(500L, segments[0]["start_ms"]!.Value<long>());
        Assert.Equal(910L, segments[0]["end_ms"]!.Value<long>());
        Assert.Equal("Radio", segments[0]["channel_code"]!.Value<string>());

        Assert.Equal(12, segments[1]["player_id"]!.Value<int>());
        Assert.Equal(500L, segments[1]["start_ms"]!.Value<long>());
        Assert.Equal(710L, segments[1]["end_ms"]!.Value<long>());
        Assert.Equal("Proximity", segments[1]["channel_code"]!.Value<string>());

        var participants = (JArray)root["participants"]!;
        Assert.Equal(2, participants.Count);
        Assert.Equal(3, participants[0]["player_id"]!.Value<int>());
        Assert.Equal(410L, participants[0]["speaking_ms"]!.Value<long>());
        Assert.Equal(12, participants[1]["player_id"]!.Value<int>());
        Assert.Equal(210L, participants[1]["speaking_ms"]!.Value<long>());
    }

    [Fact]
    public void SnapshotChangeMidSpeech_SplitsAtNowMs_AndThrottlesProviderToAtMostOncePer1000Ms()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap1 = MakeSnap(health: 100f, roomCode: "LczClassDSpawn", room: "LczClassDSpawn");
        var snap2 = MakeSnap(health: 64.5f, roomCode: "LczArmory", room: "LczArmory");

        int calls = 0;
        SpeakerSnapshot current = snap1;

        // 251 frames at 10ms intervals from t=0 to t=2500ms:
        //   t=0     -> eval #1 (snap1)
        //   t=500   -> state mutates to snap2, NOT queried until t=1000
        //   t=1000  -> eval #2 (snap2) -> splits segment [0, 1000] (s1) and opens [1000, ...] (s2)
        //   t=2000  -> eval #3 (snap2 unchanged) -> stays in s2, no split
        for (int i = 0; i <= 250; i++)
        {
            double t = i * 10.0;
            if (i == 50) current = snap2;
            builder.OnFrame(1, 7, "Alice", "u1", "Proximity", t, 10.0, () =>
            {
                calls++;
                return current;
            });
        }

        builder.CloseAll(3000.0);

        // Provider called only at t=0, t=1000, t=2000
        Assert.Equal(3, calls);

        JObject root = builder.ToJObject(16000, 3000, 1, DateTime.Now, "r.preview.wav");
        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);

        Assert.Equal(0L, segments[0]["start_ms"]!.Value<long>());
        Assert.Equal(1000L, segments[0]["end_ms"]!.Value<long>());
        Assert.Equal("s1", segments[0]["snapshot_id"]!.Value<string>());

        Assert.Equal(1000L, segments[1]["start_ms"]!.Value<long>());
        Assert.Equal(2510L, segments[1]["end_ms"]!.Value<long>());
        Assert.Equal("s2", segments[1]["snapshot_id"]!.Value<string>());

        var participants = (JArray)root["participants"]!;
        Assert.Single(participants);
        Assert.Equal(2, participants[0]["segments"]!.Value<int>());
        Assert.Equal(2510L, participants[0]["speaking_ms"]!.Value<long>());
    }

    [Fact]
    public void IdenticalSnapshots_ReuseId_WithSortedItemsAndRoundedHealth()
    {
        var builder = new SpeakerTimelineBuilder();

        // Same items in different input order + health differing only past 1 decimal (85.14 vs 85.11 -> both 85.1)
        var snapA = MakeSnap(
            health: 85.14f,
            items: new[]
            {
                new SpeakerItem("Medkit", "Medkit", 200),
                new SpeakerItem("KeycardJanitor", "KeycardJanitor", 100),
            });
        var snapB = MakeSnap(
            health: 85.11f,
            items: new[]
            {
                new SpeakerItem("KeycardJanitor", "KeycardJanitor", 100),
                new SpeakerItem("Medkit", "Medkit", 200),
            });
        // Different serial -> distinct snapshot
        var snapC = MakeSnap(
            health: 85.1f,
            items: new[]
            {
                new SpeakerItem("KeycardJanitor", "KeycardJanitor", 100),
                new SpeakerItem("Medkit", "Medkit", 201),
            });

        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 0.0, 10.0, () => snapA);
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 2000.0, 10.0, () => snapB);
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 4000.0, 10.0, () => snapC);
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 6000.0, 10.0, () => snapA);
        builder.CloseAll(7000.0);

        JObject root = builder.ToJObject(16000, 7000, 1, DateTime.Now, "r.preview.wav");
        var snapshots = (JObject)root["snapshots"]!;
        Assert.Equal(new[] { "s1", "s2" }, snapshots.Properties().Select(p => p.Name).ToArray());

        // Normalized items sorted by serial ascending
        var s1Items = (JArray)snapshots["s1"]!["items"]!;
        Assert.Equal(2, s1Items.Count);
        Assert.Equal(100, s1Items[0]["serial"]!.Value<int>());
        Assert.Equal(200, s1Items[1]["serial"]!.Value<int>());
        Assert.Equal(85.1, snapshots["s1"]!["health"]!.Value<double>(), precision: 4);

        var segments = (JArray)root["segments"]!;
        Assert.Equal(4, segments.Count);
        Assert.Equal("s1", segments[0]["snapshot_id"]!.Value<string>());
        Assert.Equal("s1", segments[1]["snapshot_id"]!.Value<string>());
        Assert.Equal("s2", segments[2]["snapshot_id"]!.Value<string>());
        Assert.Equal("s1", segments[3]["snapshot_id"]!.Value<string>());
    }

    [Fact]
    public void NullProviderOrProviderReturningNull_YieldsNullSnapshotId()
    {
        var builder = new SpeakerTimelineBuilder();
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 10.0, 20.0, () => null);
        builder.OnFrame(2, 8, "Bob", "u2", "Radio", 50.0, 20.0, null);
        builder.CloseAll(200.0);

        JObject root = builder.ToJObject(0, 200, 1, DateTime.Now, previewFileName: null);

        Assert.Equal(JTokenType.Null, root["preview"]!.Type);
        Assert.Empty((JObject)root["snapshots"]!);

        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);
        Assert.Equal(JTokenType.Null, segments[0]["snapshot_id"]!.Type);
        Assert.Equal(JTokenType.Null, segments[1]["snapshot_id"]!.Type);
    }

    [Fact]
    public void ToJObject_MatchesExactSchemaKeys_AndStripsControlChars()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap = new SpeakerSnapshot(
            playerId: 4,
            userId: "7656\r\n1198\t@steam",
            nickname: "Bad\0Nick\r\n\t\x1B\x7F!",
            roleCode: "Ntf\tCaptain",
            role: "九尾狐\n指挥官",
            teamCode: "Foundation\rForces",
            team: "基\t金会",
            zoneCode: "Heavy\nContainment",
            zone: "重收容\r区",
            roomCode: "Hcz\t079",
            room: "Hcz\0079",
            health: 99.96f,
            items: new[] { new SpeakerItem("Gun\tCOM15", "Gun\nCOM15", 42) });

        builder.OnFrame(
            netId: 55,
            playerId: 4,
            nickname: "Bad\0Nick\r\n\t\x1B\x7F!",
            userid: "7656\r\n1198\t@steam",
            channelCode: "Prox\r\nimity\t",
            nowMs: 123.4,
            frameMs: 10.0,
            snapshotProvider: () => snap);
        builder.CloseAll(500.0);

        var startLocal = new DateTime(2026, 12, 5, 16, 45, 12, DateTimeKind.Local);
        JObject root = builder.ToJObject(16000, 500, 9, startLocal, "voice_round_9_20261205_164512.preview.wav");

        // Exact root keys
        Assert.Equal(
            new[] { "version", "round_number", "started_at", "timebase", "duration_ms", "preview", "snapshots", "segments", "participants" },
            root.Properties().Select(p => p.Name).ToArray());

        Assert.Equal(1, root["version"]!.Value<int>());
        Assert.Equal(9, root["round_number"]!.Value<int>());
        Assert.Equal("round_wall_ms", root["timebase"]!.Value<string>());
        Assert.Equal(500L, root["duration_ms"]!.Value<long>());

        // started_at must be ISO-8601 with explicit offset (+HH:mm or -HH:mm)
        string startedAt = root["started_at"]!.Value<string>()!;
        Assert.True(DateTimeOffset.TryParseExact(startedAt, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
        Assert.Matches(@"[+-]\d{2}:\d{2}$", startedAt);

        // Exact preview keys
        var preview = (JObject)root["preview"]!;
        Assert.Equal(new[] { "file", "format", "sample_rate", "channels" }, preview.Properties().Select(p => p.Name).ToArray());
        Assert.Equal("voice_round_9_20261205_164512.preview.wav", preview["file"]!.Value<string>());
        Assert.Equal("wav", preview["format"]!.Value<string>());
        Assert.Equal(16000, preview["sample_rate"]!.Value<int>());
        Assert.Equal(1, preview["channels"]!.Value<int>());

        // Exact snapshot keys + control chars stripped
        var s1 = (JObject)root["snapshots"]!["s1"]!;
        Assert.Equal(
            new[] { "player_id", "userid", "nickname", "role_code", "role", "team_code", "team", "zone_code", "zone", "room_code", "room", "health", "items" },
            s1.Properties().Select(p => p.Name).ToArray());
        Assert.Equal("BadNick!", s1["nickname"]!.Value<string>());
        Assert.Equal("76561198@steam", s1["userid"]!.Value<string>());
        Assert.Equal("NtfCaptain", s1["role_code"]!.Value<string>());
        Assert.Equal("九尾狐指挥官", s1["role"]!.Value<string>());
        Assert.Equal("FoundationForces", s1["team_code"]!.Value<string>());
        Assert.Equal("基金会", s1["team"]!.Value<string>());
        Assert.Equal("HeavyContainment", s1["zone_code"]!.Value<string>());
        Assert.Equal("重收容区", s1["zone"]!.Value<string>());
        Assert.Equal("Hcz079", s1["room_code"]!.Value<string>());
        Assert.Equal("Hcz079", s1["room"]!.Value<string>());
        Assert.Equal(100.0, s1["health"]!.Value<double>(), precision: 4);

        var item0 = (JObject)s1["items"]![0]!;
        Assert.Equal(new[] { "item_code", "item", "serial" }, item0.Properties().Select(p => p.Name).ToArray());
        Assert.Equal("GunCOM15", item0["item_code"]!.Value<string>());
        Assert.Equal("GunCOM15", item0["item"]!.Value<string>());
        Assert.Equal(42, item0["serial"]!.Value<int>());

        // Exact segment keys + control chars stripped + rounded integer ms
        var seg0 = (JObject)root["segments"]![0]!;
        Assert.Equal(
            new[] { "start_ms", "end_ms", "player_id", "nickname", "userid", "channel_code", "snapshot_id" },
            seg0.Properties().Select(p => p.Name).ToArray());
        Assert.Equal(123L, seg0["start_ms"]!.Value<long>());
        Assert.Equal(133L, seg0["end_ms"]!.Value<long>());
        Assert.Equal("BadNick!", seg0["nickname"]!.Value<string>());
        Assert.Equal("76561198@steam", seg0["userid"]!.Value<string>());
        Assert.Equal("Proximity", seg0["channel_code"]!.Value<string>());

        // Exact participant keys
        var part0 = (JObject)root["participants"]![0]!;
        Assert.Equal(
            new[] { "player_id", "userid", "nickname", "segments", "speaking_ms" },
            part0.Properties().Select(p => p.Name).ToArray());
        Assert.Equal(4, part0["player_id"]!.Value<int>());
        Assert.Equal("76561198@steam", part0["userid"]!.Value<string>());
        Assert.Equal("BadNick!", part0["nickname"]!.Value<string>());
        Assert.Equal(1, part0["segments"]!.Value<int>());
        Assert.Equal(10L, part0["speaking_ms"]!.Value<long>());
    }
}
