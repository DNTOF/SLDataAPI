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
    private const int FrameSamples10Ms = 480; // 10 ms at 48 kHz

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
    public void SingleBurst_WithJitter_ProducesOnePartAndAudioDerivedEndMs()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap = MakeSnap();
        int providerCalls = 0;

        // 10 frames of 480 samples (10 ms each -> 4800 samples = 100 ms total),
        // arriving with small realistic network jitter (<= 100 ms) around 100..195 ms
        double[] arrivalTimes = { 100.0, 108.0, 123.0, 129.0, 144.0, 148.0, 165.0, 172.0, 185.0, 196.0 };
        for (int i = 0; i < arrivalTimes.Length; i++)
        {
            builder.OnFrame(
                netId: 101,
                playerId: 7,
                nickname: "Alice",
                userid: "76561198000000001@steam",
                channelCode: "Proximity",
                nowMs: arrivalTimes[i],
                sampleOffset: i * FrameSamples10Ms,
                sampleCount: FrameSamples10Ms,
                snapshotProvider: () => { providerCalls++; return snap; });
        }

        builder.CloseAll(500.0);

        Assert.Equal(1, providerCalls);
        JObject root = builder.ToJObject(
            500, 3,
            new DateTime(2026, 12, 5, 8, 30, 0, DateTimeKind.Utc),
            roundBase: "voice_round_3_20261205_163000");

        var segments = (JArray)root["segments"]!;
        Assert.Single(segments);
        var seg = (JObject)segments[0];
        Assert.Equal(100L, seg["start_ms"]!.Value<long>());
        // Audio-derived end_ms = 100 + 4800 * 1000 / 48000 = 200 (NOT 196 + 10 = 206 packet time)
        Assert.Equal(200L, seg["end_ms"]!.Value<long>());
        Assert.Equal(7, seg["player_id"]!.Value<int>());
        Assert.Equal("Alice", seg["nickname"]!.Value<string>());
        Assert.Equal("76561198000000001@steam", seg["userid"]!.Value<string>());
        Assert.Equal("p7", seg["track_id"]!.Value<string>());
        Assert.Equal("Proximity", seg["channel_code"]!.Value<string>());
        Assert.Equal("s1", seg["snapshot_id"]!.Value<string>());
        Assert.Equal(0L, seg["sample_offset"]!.Value<long>());
        Assert.Equal(4800L, seg["sample_count"]!.Value<long>());
        Assert.Equal(44L, seg["byte_offset"]!.Value<long>());
        Assert.Equal(9600L, seg["byte_length"]!.Value<long>());

        var parts = (JArray)seg["parts"]!;
        Assert.Single(parts);
        Assert.Equal(100L, parts[0]["start_ms"]!.Value<long>());
        Assert.Equal(0L, parts[0]["sample_offset"]!.Value<long>());
        Assert.Equal(4800L, parts[0]["sample_count"]!.Value<long>());

        var participants = (JArray)root["participants"]!;
        Assert.Single(participants);
        Assert.Equal("p7", participants[0]["track_id"]!.Value<string>());
        Assert.Equal(1, participants[0]["segments"]!.Value<int>());
        Assert.Equal(100L, participants[0]["speaking_ms"]!.Value<long>());
    }

    [Fact]
    public void GapOver800Ms_OpensSecondSegment_WhileSub800MsDriftBehindStartsNewPart()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap = MakeSnap();

        // Frame 0 at 0..10 ms (offset 0, 480 samples)
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 0.0, 0, FrameSamples10Ms, () => snap);
        // Frame 1 at 350 ms: gap = 340 ms (<= 800 ms -> same segment, > 100 ms -> new part at 350 ms!)
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 350.0, 480, FrameSamples10Ms, () => snap);
        // Frame 2 at 360 ms: gap from cursor 360 is 0 -> stays in part 1
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 360.0, 960, FrameSamples10Ms, () => snap);
        // Frame 3 at 1170 ms: previous packet end was 370 -> 1170 - 370 = 800 ms (exact 800 -> stays in same segment, new part at 1170)
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 1170.0, 1440, FrameSamples10Ms, () => snap);
        // Frame 4 at 1981 ms: previous packet end was 1180 -> 1981 - 1180 = 801 ms (> 800 -> NEW segment!)
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 1981.0, 1920, FrameSamples10Ms, () => snap);
        builder.OnSpeakerGone(1, 5000.0);

        JObject root = builder.ToJObject(5000, 1, DateTime.UtcNow);
        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);

        // Segment 0: 4 frames = 1920 samples, 3 parts (0, 350, 1170)
        var s0 = (JObject)segments[0];
        Assert.Equal(0L, s0["start_ms"]!.Value<long>());
        Assert.Equal(1180L, s0["end_ms"]!.Value<long>());
        Assert.Equal(0L, s0["sample_offset"]!.Value<long>());
        Assert.Equal(1920L, s0["sample_count"]!.Value<long>());
        Assert.Equal(44L, s0["byte_offset"]!.Value<long>());
        Assert.Equal(3840L, s0["byte_length"]!.Value<long>());

        var s0Parts = (JArray)s0["parts"]!;
        Assert.Equal(3, s0Parts.Count);
        Assert.Equal(0L, s0Parts[0]["start_ms"]!.Value<long>());
        Assert.Equal(0L, s0Parts[0]["sample_offset"]!.Value<long>());
        Assert.Equal(480L, s0Parts[0]["sample_count"]!.Value<long>());

        Assert.Equal(350L, s0Parts[1]["start_ms"]!.Value<long>());
        Assert.Equal(480L, s0Parts[1]["sample_offset"]!.Value<long>());
        Assert.Equal(960L, s0Parts[1]["sample_count"]!.Value<long>());

        Assert.Equal(1170L, s0Parts[2]["start_ms"]!.Value<long>());
        Assert.Equal(1440L, s0Parts[2]["sample_offset"]!.Value<long>());
        Assert.Equal(480L, s0Parts[2]["sample_count"]!.Value<long>());

        Assert.Equal(1920L, s0Parts.Sum(p => p["sample_count"]!.Value<long>()));

        // Segment 1: 1 frame at 1981..1991
        var s1 = (JObject)segments[1];
        Assert.Equal(1981L, s1["start_ms"]!.Value<long>());
        Assert.Equal(1991L, s1["end_ms"]!.Value<long>());
        Assert.Equal(1920L, s1["sample_offset"]!.Value<long>());
        Assert.Equal(480L, s1["sample_count"]!.Value<long>());
        Assert.Equal(44L + 1920L * 2, s1["byte_offset"]!.Value<long>());
        Assert.Equal(960L, s1["byte_length"]!.Value<long>());

        var participants = (JArray)root["participants"]!;
        Assert.Single(participants);
        Assert.Equal(2, participants[0]["segments"]!.Value<int>());
        Assert.Equal(50L, participants[0]["speaking_ms"]!.Value<long>());
    }

    [Fact]
    public void DriftAheadOver1000Ms_StartsNewPartReanchoredToWallClock()
    {
        var builder = new SpeakerTimelineBuilder();
        long offset = 0;

        // Burst of 101 frames of 10 ms all arriving at t = 0 ms -> cursor reaches 1010 ms
        // At frame 100 (offset 48000): cursor is 1000 ms, wall is 0 -> ahead by exactly 1000 ms (NOT > 1000 -> stays in part 0)
        // After frame 100: cursor is 1010 ms
        for (int i = 0; i <= 100; i++)
        {
            builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 0.0, offset, FrameSamples10Ms, null);
            offset += FrameSamples10Ms;
        }

        // Frame 101 arrives at t = 5 ms: cursor is 1010 ms, 1010 - 5 = 1005 > 1000 -> re-anchor new part at t = 5 ms!
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 5.0, offset, FrameSamples10Ms, null);
        offset += FrameSamples10Ms;
        builder.CloseAll(2000.0);

        JObject root = builder.ToJObject(2000, 1, DateTime.UtcNow);
        var seg = (JObject)root["segments"]![0]!;
        var parts = (JArray)seg["parts"]!;

        Assert.Equal(2, parts.Count);
        Assert.Equal(0L, parts[0]["start_ms"]!.Value<long>());
        Assert.Equal(0L, parts[0]["sample_offset"]!.Value<long>());
        Assert.Equal(101L * FrameSamples10Ms, parts[0]["sample_count"]!.Value<long>());

        Assert.Equal(5L, parts[1]["start_ms"]!.Value<long>());
        Assert.Equal(101L * FrameSamples10Ms, parts[1]["sample_offset"]!.Value<long>());
        Assert.Equal((long)FrameSamples10Ms, parts[1]["sample_count"]!.Value<long>());

        Assert.Equal(offset, seg["sample_count"]!.Value<long>());
        Assert.Equal(offset, parts.Sum(p => p["sample_count"]!.Value<long>()));
    }

    [Fact]
    public void ChannelChange_SplitsSegmentButKeepsSinglePlayerTrack()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap = MakeSnap();
        int snapCalls = 0;

        // Player 7 speaks on Proximity (20 ms) then switches to Radio (30 ms) then Intercom (10 ms)
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 100.0, 0, FrameSamples10Ms, () => { snapCalls++; return snap; });
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 110.0, 480, FrameSamples10Ms, () => { snapCalls++; return snap; });
        builder.OnFrame(1, 7, "Alice", "u1", "Radio", 120.0, 960, FrameSamples10Ms, () => { snapCalls++; return snap; });
        builder.OnFrame(1, 7, "Alice", "u1", "Radio", 130.0, 1440, FrameSamples10Ms, () => { snapCalls++; return snap; });
        builder.OnFrame(1, 7, "Alice", "u1", "Radio", 140.0, 1920, FrameSamples10Ms, () => { snapCalls++; return snap; });
        builder.OnFrame(1, 7, "Alice", "u1", "Intercom", 350.0, 2400, FrameSamples10Ms, () => { snapCalls++; return snap; });
        builder.CloseAll(1000.0);

        Assert.Equal(1, snapCalls); // throttled to 1000 ms across channel switches

        JObject root = builder.ToJObject(1000, 1, DateTime.UtcNow, roundBase: "voice_round_1_20261205_100000");
        var tracks = (JArray)root["tracks"]!;
        Assert.Single(tracks);
        Assert.Equal("p7", tracks[0]["track_id"]!.Value<string>());
        Assert.Equal(2880L, tracks[0]["samples"]!.Value<long>());

        var segments = (JArray)root["segments"]!;
        Assert.Equal(3, segments.Count);

        Assert.Equal("Proximity", segments[0]["channel_code"]!.Value<string>());
        Assert.Equal("p7", segments[0]["track_id"]!.Value<string>());
        Assert.Equal(100L, segments[0]["start_ms"]!.Value<long>());
        Assert.Equal(120L, segments[0]["end_ms"]!.Value<long>());
        Assert.Equal(0L, segments[0]["sample_offset"]!.Value<long>());
        Assert.Equal(960L, segments[0]["sample_count"]!.Value<long>());

        Assert.Equal("Radio", segments[1]["channel_code"]!.Value<string>());
        Assert.Equal("p7", segments[1]["track_id"]!.Value<string>());
        Assert.Equal(120L, segments[1]["start_ms"]!.Value<long>());
        Assert.Equal(150L, segments[1]["end_ms"]!.Value<long>());
        Assert.Equal(960L, segments[1]["sample_offset"]!.Value<long>());
        Assert.Equal(1440L, segments[1]["sample_count"]!.Value<long>());

        // 350 - 150 = 200 ms > 100 ms -> re-anchored at 350 ms
        Assert.Equal("Intercom", segments[2]["channel_code"]!.Value<string>());
        Assert.Equal("p7", segments[2]["track_id"]!.Value<string>());
        Assert.Equal(350L, segments[2]["start_ms"]!.Value<long>());
        Assert.Equal(360L, segments[2]["end_ms"]!.Value<long>());
        Assert.Equal(2400L, segments[2]["sample_offset"]!.Value<long>());
        Assert.Equal(480L, segments[2]["sample_count"]!.Value<long>());
    }

    [Fact]
    public void OverlappingSpeakers_BothKept_SortedByStartMsThenPlayerId()
    {
        var builder = new SpeakerTimelineBuilder();
        var snapA = MakeSnap(playerId: 12, userId: "uA", nickname: "Bob");
        var snapB = MakeSnap(playerId: 3, userId: "uB", nickname: "Alice");

        // Bob (player 12) and Alice (player 3) start at the exact same ms and overlap
        builder.OnFrame(200, 12, "Bob", "uA", "Proximity", 500.0, 0, FrameSamples10Ms, () => snapA);
        builder.OnFrame(100, 3, "Alice", "uB", "Radio", 500.0, 0, FrameSamples10Ms, () => snapB);
        builder.OnFrame(200, 12, "Bob", "uA", "Proximity", 510.0, 480, FrameSamples10Ms, () => snapA);
        builder.OnFrame(100, 3, "Alice", "uB", "Radio", 510.0, 480, FrameSamples10Ms, () => snapB);
        builder.OnFrame(100, 3, "Alice", "uB", "Radio", 520.0, 960, FrameSamples10Ms, () => snapB);
        builder.CloseAll(1200.0);

        JObject root = builder.ToJObject(1200, 2, DateTime.UtcNow);
        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);

        // Same start_ms (500) -> sorted by player_id ascending: 3 before 12
        Assert.Equal(3, segments[0]["player_id"]!.Value<int>());
        Assert.Equal("p3", segments[0]["track_id"]!.Value<string>());
        Assert.Equal(500L, segments[0]["start_ms"]!.Value<long>());
        Assert.Equal(530L, segments[0]["end_ms"]!.Value<long>());
        Assert.Equal("Radio", segments[0]["channel_code"]!.Value<string>());

        Assert.Equal(12, segments[1]["player_id"]!.Value<int>());
        Assert.Equal("p12", segments[1]["track_id"]!.Value<string>());
        Assert.Equal(500L, segments[1]["start_ms"]!.Value<long>());
        Assert.Equal(520L, segments[1]["end_ms"]!.Value<long>());
        Assert.Equal("Proximity", segments[1]["channel_code"]!.Value<string>());

        var participants = (JArray)root["participants"]!;
        Assert.Equal(2, participants.Count);
        Assert.Equal(3, participants[0]["player_id"]!.Value<int>());
        Assert.Equal("p3", participants[0]["track_id"]!.Value<string>());
        Assert.Equal(30L, participants[0]["speaking_ms"]!.Value<long>());
        Assert.Equal(12, participants[1]["player_id"]!.Value<int>());
        Assert.Equal("p12", participants[1]["track_id"]!.Value<string>());
        Assert.Equal(20L, participants[1]["speaking_ms"]!.Value<long>());
    }

    [Fact]
    public void SnapshotChangeMidSpeech_SplitsAndThrottlesProviderToAtMostOncePer1000Ms()
    {
        var builder = new SpeakerTimelineBuilder();
        var snap1 = MakeSnap(health: 100f, roomCode: "LczClassDSpawn", room: "LczClassDSpawn");
        var snap2 = MakeSnap(health: 64.5f, roomCode: "LczArmory", room: "LczArmory");

        int calls = 0;
        SpeakerSnapshot current = snap1;

        for (int i = 0; i <= 250; i++)
        {
            double t = i * 10.0;
            if (i == 50) current = snap2;
            builder.OnFrame(1, 7, "Alice", "u1", "Proximity", t, i * FrameSamples10Ms, FrameSamples10Ms, () =>
            {
                calls++;
                return current;
            });
        }

        builder.CloseAll(3000.0);

        Assert.Equal(3, calls);

        JObject root = builder.ToJObject(3000, 1, DateTime.UtcNow);
        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);

        Assert.Equal(0L, segments[0]["start_ms"]!.Value<long>());
        Assert.Equal(1000L, segments[0]["end_ms"]!.Value<long>());
        Assert.Equal(0L, segments[0]["sample_offset"]!.Value<long>());
        Assert.Equal(100L * FrameSamples10Ms, segments[0]["sample_count"]!.Value<long>());
        Assert.Equal("s1", segments[0]["snapshot_id"]!.Value<string>());

        Assert.Equal(1000L, segments[1]["start_ms"]!.Value<long>());
        Assert.Equal(2510L, segments[1]["end_ms"]!.Value<long>());
        Assert.Equal(100L * FrameSamples10Ms, segments[1]["sample_offset"]!.Value<long>());
        Assert.Equal(151L * FrameSamples10Ms, segments[1]["sample_count"]!.Value<long>());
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
        var snapC = MakeSnap(
            health: 85.1f,
            items: new[]
            {
                new SpeakerItem("KeycardJanitor", "KeycardJanitor", 100),
                new SpeakerItem("Medkit", "Medkit", 201),
            });

        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 0.0, 0, FrameSamples10Ms, () => snapA);
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 2000.0, 480, FrameSamples10Ms, () => snapB);
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 4000.0, 960, FrameSamples10Ms, () => snapC);
        builder.OnFrame(1, 7, "Alice", "u1", "Proximity", 6000.0, 1440, FrameSamples10Ms, () => snapA);
        builder.CloseAll(7000.0);

        JObject root = builder.ToJObject(7000, 1, DateTime.UtcNow);
        var snapshots = (JObject)root["snapshots"]!;
        Assert.Equal(new[] { "s1", "s2" }, snapshots.Properties().Select(p => p.Name).ToArray());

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
    public void ZeroPlayerId_UsesNetIdTrackId_AndNullProviderYieldsNullSnapshotId()
    {
        var builder = new SpeakerTimelineBuilder();
        builder.OnFrame(42u, 0, "Ghost", "u0", "Proximity", 10.0, 0, 960, () => null);
        builder.OnFrame(88u, 8, "Bob", "u2", "Radio", 50.0, 0, 960, null);
        builder.CloseAll(200.0);

        JObject root = builder.ToJObject(200, 1, DateTime.UtcNow);

        Assert.Empty((JObject)root["snapshots"]!);
        var segments = (JArray)root["segments"]!;
        Assert.Equal(2, segments.Count);
        Assert.Equal("n42", segments[0]["track_id"]!.Value<string>());
        Assert.Equal(JTokenType.Null, segments[0]["snapshot_id"]!.Type);
        Assert.Equal("p8", segments[1]["track_id"]!.Value<string>());
        Assert.Equal(JTokenType.Null, segments[1]["snapshot_id"]!.Type);
    }

    [Fact]
    public void ToJObject_MatchesExactV2SchemaKeys_UtcStartedAt_AndStripsControlChars()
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
            sampleOffset: 0,
            sampleCount: FrameSamples10Ms,
            snapshotProvider: () => snap);
        builder.CloseAll(500.0);

        var trackMetas = new[]
        {
            new SpeakerTrackMeta(
                "p4", 4, "7656\r\n1198\t@steam", "Bad\0Nick\r\n\t\x1B\x7F!",
                "voice_round_9_20261205_164512.player_p4.wav",
                FrameSamples10Ms, 44 + FrameSamples10Ms * 2,
                "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"),
        };

        var startLocal = new DateTime(2026, 12, 5, 16, 45, 12, DateTimeKind.Local);
        JObject root = builder.ToJObject(500, 9, startLocal, trackMetas, "voice_round_9_20261205_164512");

        // Exact v2 root keys
        Assert.Equal(
            new[] { "version", "layout", "round_number", "started_at", "timebase", "duration_ms", "audio", "tracks", "snapshots", "segments", "participants" },
            root.Properties().Select(p => p.Name).ToArray());

        Assert.Equal(2, root["version"]!.Value<int>());
        Assert.Equal("player_tracks", root["layout"]!.Value<string>());
        Assert.Equal(9, root["round_number"]!.Value<int>());
        Assert.Equal("round_wall_ms", root["timebase"]!.Value<string>());
        Assert.Equal(500L, root["duration_ms"]!.Value<long>());

        // started_at must be ISO-8601 UTC ending with 'Z'
        string startedAt = root["started_at"]!.Value<string>()!;
        Assert.EndsWith("Z", startedAt);
        Assert.True(DateTimeOffset.TryParseExact(startedAt, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsedDto));
        Assert.Equal(startLocal.ToUniversalTime(), parsedDto.UtcDateTime);

        // Exact audio keys
        var audio = (JObject)root["audio"]!;
        Assert.Equal(
            new[] { "sample_rate", "channels", "bits_per_sample", "format", "data_offset" },
            audio.Properties().Select(p => p.Name).ToArray());
        Assert.Equal(48000, audio["sample_rate"]!.Value<int>());
        Assert.Equal(1, audio["channels"]!.Value<int>());
        Assert.Equal(16, audio["bits_per_sample"]!.Value<int>());
        Assert.Equal("wav_pcm_s16le", audio["format"]!.Value<string>());
        Assert.Equal(44, audio["data_offset"]!.Value<int>());

        // Exact track keys
        var track0 = (JObject)root["tracks"]![0]!;
        Assert.Equal(
            new[] { "track_id", "player_id", "userid", "nickname", "file", "samples", "duration_ms", "size_bytes", "sha256" },
            track0.Properties().Select(p => p.Name).ToArray());
        Assert.Equal("p4", track0["track_id"]!.Value<string>());
        Assert.Equal("BadNick!", track0["nickname"]!.Value<string>());
        Assert.Equal("voice_round_9_20261205_164512.player_p4.wav", track0["file"]!.Value<string>());
        Assert.Equal(480L, track0["samples"]!.Value<long>());
        Assert.Equal(10L, track0["duration_ms"]!.Value<long>());
        Assert.Equal(1004L, track0["size_bytes"]!.Value<long>());

        // Exact snapshot keys + control chars stripped
        var s1 = (JObject)root["snapshots"]!["s1"]!;
        Assert.Equal(
            new[] { "player_id", "userid", "nickname", "role_code", "role", "team_code", "team", "zone_code", "zone", "room_code", "room", "health", "items" },
            s1.Properties().Select(p => p.Name).ToArray());
        Assert.Equal("BadNick!", s1["nickname"]!.Value<string>());
        Assert.Equal("76561198@steam", s1["userid"]!.Value<string>());

        // Exact segment keys + parts keys
        var seg0 = (JObject)root["segments"]![0]!;
        Assert.Equal(
            new[] { "start_ms", "end_ms", "player_id", "nickname", "userid", "track_id", "channel_code", "snapshot_id", "sample_offset", "sample_count", "byte_offset", "byte_length", "parts" },
            seg0.Properties().Select(p => p.Name).ToArray());
        Assert.Equal(123L, seg0["start_ms"]!.Value<long>());
        Assert.Equal(133L, seg0["end_ms"]!.Value<long>());
        Assert.Equal("p4", seg0["track_id"]!.Value<string>());
        Assert.Equal(0L, seg0["sample_offset"]!.Value<long>());
        Assert.Equal(480L, seg0["sample_count"]!.Value<long>());
        Assert.Equal(44L, seg0["byte_offset"]!.Value<long>());
        Assert.Equal(960L, seg0["byte_length"]!.Value<long>());

        var part0 = (JObject)seg0["parts"]![0]!;
        Assert.Equal(new[] { "start_ms", "sample_offset", "sample_count" }, part0.Properties().Select(p => p.Name).ToArray());

        // Exact participant keys
        var participant0 = (JObject)root["participants"]![0]!;
        Assert.Equal(
            new[] { "player_id", "userid", "nickname", "track_id", "segments", "speaking_ms" },
            participant0.Properties().Select(p => p.Name).ToArray());
        Assert.Equal("p4", participant0["track_id"]!.Value<string>());
        Assert.Equal(1, participant0["segments"]!.Value<int>());
        Assert.Equal(10L, participant0["speaking_ms"]!.Value<long>());
    }
}
