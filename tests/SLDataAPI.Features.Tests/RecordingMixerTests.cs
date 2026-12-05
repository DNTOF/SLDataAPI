// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using SLDataAPI.Voice;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class RecordingMixerTests : IDisposable
{
    private readonly string _tempDir;

    public RecordingMixerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sldataapi_mixer_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class InMemoryTrackSource : ITrackSampleSource
    {
        private readonly Dictionary<string, short[]> _tracks;

        public InMemoryTrackSource(Dictionary<string, short[]> tracks)
        {
            _tracks = tracks;
        }

        public int ReadSamples(string trackId, long trackSampleOffset, short[] buffer, int count)
        {
            if (!_tracks.TryGetValue(trackId, out short[]? data) || trackSampleOffset < 0 || trackSampleOffset >= data.Length)
                return 0;
            int avail = (int)Math.Min(count, data.Length - trackSampleOffset);
            Array.Copy(data, (int)trackSampleOffset, buffer, 0, avail);
            return avail;
        }

        public void Dispose() { }
    }

    private static ParsedRecordingIndex BuildSampleIndex(long durationMs = 200)
    {
        // Two speakers:
        //   p7 (player 7): part 0 at t=10ms (sample 480), len=480 (10ms) from offset 0;
        //                  part 1 at t=50ms (sample 2400), len=480 (10ms) from offset 480
        //   p12 (player 12): overlaps p7 at t=15ms (sample 720), len=480 (10ms) from offset 0
        //   n42 (player 0): speaks at t=100ms (sample 4800), len=240 (5ms) from offset 0
        var json = new JObject
        {
            ["version"] = 2,
            ["layout"] = "player_tracks",
            ["round_number"] = 1,
            ["started_at"] = "2026-12-05T10:00:00.0000000Z",
            ["timebase"] = "round_wall_ms",
            ["duration_ms"] = durationMs,
            ["audio"] = new JObject
            {
                ["sample_rate"] = 48000,
                ["channels"] = 1,
                ["bits_per_sample"] = 16,
                ["format"] = "wav_pcm_s16le",
                ["data_offset"] = 44,
            },
            ["tracks"] = new JArray
            {
                new JObject { ["track_id"] = "n42", ["player_id"] = 0, ["userid"] = "u0", ["nickname"] = "Ghost", ["file"] = "r.player_n42.wav", ["samples"] = 240, ["duration_ms"] = 5, ["size_bytes"] = 44 + 480, ["sha256"] = "aaa" },
                new JObject { ["track_id"] = "p7", ["player_id"] = 7, ["userid"] = "u7", ["nickname"] = "Alice", ["file"] = "r.player_p7.wav", ["samples"] = 960, ["duration_ms"] = 20, ["size_bytes"] = 44 + 1920, ["sha256"] = "bbb" },
                new JObject { ["track_id"] = "p12", ["player_id"] = 12, ["userid"] = "u12", ["nickname"] = "Bob", ["file"] = "r.player_p12.wav", ["samples"] = 480, ["duration_ms"] = 10, ["size_bytes"] = 44 + 960, ["sha256"] = "ccc" },
            },
            ["snapshots"] = new JObject(),
            ["segments"] = new JArray
            {
                new JObject
                {
                    ["start_ms"] = 10,
                    ["end_ms"] = 60,
                    ["player_id"] = 7,
                    ["nickname"] = "Alice",
                    ["userid"] = "u7",
                    ["track_id"] = "p7",
                    ["channel_code"] = "Proximity",
                    ["snapshot_id"] = JValue.CreateNull(),
                    ["sample_offset"] = 0,
                    ["sample_count"] = 960,
                    ["byte_offset"] = 44,
                    ["byte_length"] = 1920,
                    ["parts"] = new JArray
                    {
                        new JObject { ["start_ms"] = 10, ["sample_offset"] = 0, ["sample_count"] = 480 },
                        new JObject { ["start_ms"] = 50, ["sample_offset"] = 480, ["sample_count"] = 480 },
                    },
                },
                new JObject
                {
                    ["start_ms"] = 15,
                    ["end_ms"] = 25,
                    ["player_id"] = 12,
                    ["nickname"] = "Bob",
                    ["userid"] = "u12",
                    ["track_id"] = "p12",
                    ["channel_code"] = "Radio",
                    ["snapshot_id"] = JValue.CreateNull(),
                    ["sample_offset"] = 0,
                    ["sample_count"] = 480,
                    ["byte_offset"] = 44,
                    ["byte_length"] = 960,
                    ["parts"] = new JArray
                    {
                        new JObject { ["start_ms"] = 15, ["sample_offset"] = 0, ["sample_count"] = 480 },
                    },
                },
                new JObject
                {
                    ["start_ms"] = 100,
                    ["end_ms"] = 105,
                    ["player_id"] = 0,
                    ["nickname"] = "Ghost",
                    ["userid"] = "u0",
                    ["track_id"] = "n42",
                    ["channel_code"] = "Proximity",
                    ["snapshot_id"] = JValue.CreateNull(),
                    ["sample_offset"] = 0,
                    ["sample_count"] = 240,
                    ["byte_offset"] = 44,
                    ["byte_length"] = 480,
                    ["parts"] = new JArray
                    {
                        new JObject { ["start_ms"] = 100, ["sample_offset"] = 0, ["sample_count"] = 240 },
                    },
                },
            },
            ["participants"] = new JArray(),
        };

        Assert.True(ParsedRecordingIndex.TryParse(json, out ParsedRecordingIndex? index));
        return index!;
    }

    [Fact]
    public void SoftClip_LinearWithinKnee_SmoothMonotoneAndBoundedAboveKnee()
    {
        // Strictly linear for |x| <= 24576
        for (int x = -RecordingMixer.SoftClipKnee; x <= RecordingMixer.SoftClipKnee; x += 257)
            Assert.Equal((short)x, RecordingMixer.SoftClip(x));
        Assert.Equal((short)0, RecordingMixer.SoftClip(0));
        Assert.Equal((short)24576, RecordingMixer.SoftClip(24576));
        Assert.Equal((short)(-24576), RecordingMixer.SoftClip(-24576));

        // Monotonic non-decreasing above knee, odd symmetric, never exceeds +/-32767
        short prev = RecordingMixer.SoftClip(24576);
        int[] probes = { 24577, 25000, 28000, 32767, 40000, 65534, 100000, 1000000, int.MaxValue };
        foreach (int p in probes)
        {
            short pos = RecordingMixer.SoftClip(p);
            short neg = RecordingMixer.SoftClip(-p);
            Assert.True(pos >= prev, $"Not monotonic at {p}: {pos} < {prev}");
            Assert.InRange(pos, (short)24576, short.MaxValue);
            Assert.Equal((short)(-pos), neg);
            prev = pos;
        }

        // Extreme int.MinValue must not overflow or wrap
        short minClipped = RecordingMixer.SoftClip(int.MinValue);
        Assert.InRange(minClipped, short.MinValue, (short)(-24576));
    }

    [Fact]
    public void Mix_PlacesPartsExactly_SumsOverlaps_AndLeavesSilenceElsewhere()
    {
        ParsedRecordingIndex index = BuildSampleIndex(durationMs: 200);
        short[] p7 = Enumerable.Repeat((short)10000, 480).Concat(Enumerable.Repeat((short)(-5000), 480)).ToArray();
        short[] p12 = Enumerable.Repeat((short)12000, 480).ToArray();
        short[] n42 = Enumerable.Repeat((short)7777, 240).ToArray();
        using var source = new InMemoryTrackSource(new Dictionary<string, short[]>
        {
            ["p7"] = p7,
            ["p12"] = p12,
            ["n42"] = n42,
        });

        RecordingMixPlan plan = RecordingMixer.BuildPlan(index);
        Assert.Equal(200L * 48, plan.TotalSamples);
        Assert.Equal(44L + 200L * 48 * 2, plan.TotalBytes);

        short[] samples = new short[plan.TotalSamples];
        int n = RecordingMixer.MixSampleWindow(plan, source, 0, samples.Length, samples);
        Assert.Equal(samples.Length, n);

        // Before p7 starts (samples 0..479): silence
        for (int i = 0; i < 480; i++)
            Assert.Equal((short)0, samples[i]);

        // p7 only (samples 480..719): 10000
        for (int i = 480; i < 720; i++)
            Assert.Equal((short)10000, samples[i]);

        // p7 + p12 overlap (samples 720..959): 10000 + 12000 = 22000 (within linear knee 24576)
        for (int i = 720; i < 960; i++)
            Assert.Equal((short)22000, samples[i]);

        // p12 only (samples 960..1199): 12000
        for (int i = 960; i < 1200; i++)
            Assert.Equal((short)12000, samples[i]);

        // Silence gap between 1200..2399
        for (int i = 1200; i < 2400; i++)
            Assert.Equal((short)0, samples[i]);

        // p7 part 1 at t=50ms (samples 2400..2879): -5000
        for (int i = 2400; i < 2880; i++)
            Assert.Equal((short)(-5000), samples[i]);

        // n42 at t=100ms (samples 4800..5039): 7777
        for (int i = 4800; i < 5040; i++)
            Assert.Equal((short)7777, samples[i]);

        // Silence after 5040
        for (int i = 5040; i < samples.Length; i++)
            Assert.Equal((short)0, samples[i]);
    }

    [Fact]
    public void Mix_OverlapExceedingKnee_SoftClipsWithoutWrapAround()
    {
        ParsedRecordingIndex index = BuildSampleIndex(durationMs: 30);
        short[] loudA = Enumerable.Repeat((short)30000, 960).ToArray();
        short[] loudB = Enumerable.Repeat((short)30000, 480).ToArray();
        using var source = new InMemoryTrackSource(new Dictionary<string, short[]>
        {
            ["p7"] = loudA,
            ["p12"] = loudB,
        });

        RecordingMixPlan plan = RecordingMixer.BuildPlan(index);
        short[] overlap = new short[240];
        RecordingMixer.MixSampleWindow(plan, source, 720, 240, overlap);

        short expected = RecordingMixer.SoftClip(60000);
        Assert.InRange(expected, (short)24577, short.MaxValue);
        Assert.All(overlap, s => Assert.Equal(expected, s));
    }

    [Fact]
    public void Mix_DeterministicAcrossArbitraryRandomSubWindowsAndOddByteOffsets()
    {
        ParsedRecordingIndex index = BuildSampleIndex(durationMs: 120);
        var rng = new Random(1337);
        short[] MakeNoise(int len)
        {
            var arr = new short[len];
            for (int i = 0; i < len; i++)
                arr[i] = (short)rng.Next(-32768, 32768);
            return arr;
        }

        using var source = new InMemoryTrackSource(new Dictionary<string, short[]>
        {
            ["p7"] = MakeNoise(960),
            ["p12"] = MakeNoise(480),
            ["n42"] = MakeNoise(240),
        });

        RecordingMixPlan plan = RecordingMixer.BuildPlan(index);
        byte[] full = new byte[plan.TotalBytes];
        int fullRead = RecordingMixer.ReadBytes(plan, source, 0, full, 0, full.Length);
        Assert.Equal(full.Length, fullRead);

        // Verify valid 48kHz / 16-bit / mono WAV header
        Assert.Equal("RIFF", Encoding.ASCII.GetString(full, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(full, 8, 4));
        Assert.Equal((uint)(plan.TotalBytes - 8), BitConverter.ToUInt32(full, 4));
        Assert.Equal((ushort)1, BitConverter.ToUInt16(full, 20));
        Assert.Equal((ushort)1, BitConverter.ToUInt16(full, 22));
        Assert.Equal(48000u, BitConverter.ToUInt32(full, 24));
        Assert.Equal(96000u, BitConverter.ToUInt32(full, 28));
        Assert.Equal((ushort)2, BitConverter.ToUInt16(full, 32));
        Assert.Equal((ushort)16, BitConverter.ToUInt16(full, 34));
        Assert.Equal("data", Encoding.ASCII.GetString(full, 36, 4));
        Assert.Equal((uint)(plan.TotalBytes - 44), BitConverter.ToUInt32(full, 40));

        // Reassemble with random odd and tiny window sizes, forcing small internal sub-window (17 samples)
        using var session = new RecordingMixSession(plan, source, windowSamples: 17);
        var reassembled = new byte[plan.TotalBytes];
        int pos = 0;
        var splitRng = new Random(42);
        while (pos < full.Length)
        {
            // Deliberately pick odd lengths (1, 3, 5, 7, 13, 37, 111, ...) to exercise header-crossing and odd offsets
            int len = splitRng.Next(1, 250);
            if ((len & 1) == 0) len++;
            len = Math.Min(len, full.Length - pos);
            int got = session.ReadBytes(pos, reassembled, pos, len);
            Assert.Equal(len, got);
            pos += got;
        }
        Assert.Equal(full, reassembled);

        // Explicit spot checks on odd offsets & header boundary [43..46]
        byte[] crossHeader = new byte[5];
        Assert.Equal(5, RecordingMixer.ReadBytes(plan, source, 43, crossHeader, 0, 5));
        Assert.Equal(full.Skip(43).Take(5).ToArray(), crossHeader);

        // Single odd byte deep in overlap region (sample 725 -> PCM byte 1450 -> WAV byte 1494; odd byte = 1495)
        byte[] singleOdd = new byte[1];
        Assert.Equal(1, RecordingMixer.ReadBytes(plan, source, 1495, singleOdd, 0, 1));
        Assert.Equal(full[1495], singleOdd[0]);
    }

    [Fact]
    public void Selection_IncludeExcludeTrackIdAndPlayerId_ReportsUnknownIds_AndEmptyYieldsSilentWav()
    {
        ParsedRecordingIndex index = BuildSampleIndex(durationMs: 110);
        short[] p7 = Enumerable.Repeat((short)1000, 960).ToArray();
        short[] p12 = Enumerable.Repeat((short)2000, 480).ToArray();
        short[] n42 = Enumerable.Repeat((short)3000, 240).ToArray();
        using var source = new InMemoryTrackSource(new Dictionary<string, short[]>
        {
            ["p7"] = p7,
            ["p12"] = p12,
            ["n42"] = n42,
        });

        // Empty/absent include -> all tracks; exclude by player_id "12" + unknown "p999"
        RecordingMixPlan plan1 = RecordingMixer.BuildPlan(index, include: null, exclude: new[] { "12", "p999", "p999" });
        Assert.Equal(new[] { "n42", "p7" }, plan1.SelectedTrackIds);
        Assert.Equal(new[] { "p999" }, plan1.UnknownIds);

        short[] overlap1 = new short[10];
        RecordingMixer.MixSampleWindow(plan1, source, 720, 10, overlap1);
        Assert.All(overlap1, s => Assert.Equal((short)1000, s)); // only p7, p12 excluded

        // Include by player_id "7" and track_id "p12" plus unknown "ghost"; then exclude "p7"
        RecordingMixPlan plan2 = RecordingMixer.BuildPlan(index, include: new[] { "7", "p12", "ghost" }, exclude: new[] { "p7", "bad" });
        Assert.Equal(new[] { "p12" }, plan2.SelectedTrackIds);
        Assert.Equal(new[] { "ghost", "bad" }, plan2.UnknownIds);

        short[] overlap2 = new short[10];
        RecordingMixer.MixSampleWindow(plan2, source, 720, 10, overlap2);
        Assert.All(overlap2, s => Assert.Equal((short)2000, s)); // only p12

        // All-unknown include -> empty selection -> valid silent WAV of full round size
        RecordingMixPlan planEmpty = RecordingMixer.BuildPlan(index, include: new[] { "p999" }, exclude: null);
        Assert.Empty(planEmpty.SelectedTrackIds);
        Assert.Equal(new[] { "p999" }, planEmpty.UnknownIds);
        byte[] silentWav = new byte[planEmpty.TotalBytes];
        Assert.Equal(silentWav.Length, RecordingMixer.ReadBytes(planEmpty, source, 0, silentWav, 0, silentWav.Length));
        Assert.Equal("RIFF", Encoding.ASCII.GetString(silentWav, 0, 4));
        Assert.Equal((uint)(silentWav.Length - 44), BitConverter.ToUInt32(silentWav, 40));
        for (int i = 44; i < silentWav.Length; i++)
            Assert.Equal((byte)0, silentWav[i]);
    }

    [Fact]
    public void FileTrackSampleSource_ReadsFromRealWavFilesWithFileShareReadAndHandlesMissingTrack()
    {
        ParsedRecordingIndex index = BuildSampleIndex(durationMs: 30);
        string p7Path = Path.Combine(_tempDir, "r.player_p7.wav");
        string p12Path = Path.Combine(_tempDir, "r.player_p12.wav");

        short[] p7Data = Enumerable.Range(0, 960).Select(i => (short)(i % 2000)).ToArray();
        short[] p12Data = Enumerable.Repeat((short)5000, 480).ToArray();
        WriteTrackWav(p7Path, p7Data);
        WriteTrackWav(p12Path, p12Data);

        var paths = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["p7"] = p7Path,
            ["p12"] = p12Path,
            ["n42"] = Path.Combine(_tempDir, "missing.wav"),
        };

        RecordingMixPlan plan = RecordingMixer.BuildPlan(index);
        using var fileSource = new FileTrackSampleSource(paths, dataOffset: 44);
        using var memSource = new InMemoryTrackSource(new Dictionary<string, short[]>
        {
            ["p7"] = p7Data,
            ["p12"] = p12Data,
        });

        byte[] fromDisk = new byte[plan.TotalBytes];
        byte[] fromMem = new byte[plan.TotalBytes];
        Assert.Equal(fromDisk.Length, RecordingMixer.ReadBytes(plan, fileSource, 0, fromDisk, 0, fromDisk.Length));
        Assert.Equal(fromMem.Length, RecordingMixer.ReadBytes(plan, memSource, 0, fromMem, 0, fromMem.Length));
        Assert.Equal(fromMem, fromDisk);
    }

    private static void WriteTrackWav(string path, short[] samples)
    {
        byte[] header = RecordingMixer.BuildWavHeader(samples.Length);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(header, 0, header.Length);
        byte[] pcm = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            pcm[i * 2] = (byte)(samples[i] & 0xFF);
            pcm[i * 2 + 1] = (byte)((samples[i] >> 8) & 0xFF);
        }
        fs.Write(pcm, 0, pcm.Length);
    }
}
