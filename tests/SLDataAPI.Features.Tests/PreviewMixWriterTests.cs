// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Text;
using SLDataAPI.Voice;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class PreviewMixWriterTests : IDisposable
{
    private readonly string _tempDir;

    public PreviewMixWriterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_preview_mix_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static (uint RiffSize, ushort AudioFormat, ushort Channels, uint SampleRate, uint ByteRate, ushort BlockAlign, ushort BitsPerSample, uint DataBytes, short[] Samples)
        ReadWav(string wavPath)
    {
        byte[] all = File.ReadAllBytes(wavPath);
        Assert.True(all.Length >= 44, $"WAV too short: {all.Length}");
        Assert.Equal("RIFF", Encoding.ASCII.GetString(all, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(all, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(all, 12, 4));
        Assert.Equal(16u, BitConverter.ToUInt32(all, 16));
        Assert.Equal("data", Encoding.ASCII.GetString(all, 36, 4));

        uint riffSize = BitConverter.ToUInt32(all, 4);
        ushort audioFormat = BitConverter.ToUInt16(all, 20);
        ushort channels = BitConverter.ToUInt16(all, 22);
        uint sampleRate = BitConverter.ToUInt32(all, 24);
        uint byteRate = BitConverter.ToUInt32(all, 28);
        ushort blockAlign = BitConverter.ToUInt16(all, 32);
        ushort bitsPerSample = BitConverter.ToUInt16(all, 34);
        uint dataBytes = BitConverter.ToUInt32(all, 40);

        Assert.Equal((long)dataBytes + 44L, all.Length);
        Assert.Equal(36u + dataBytes, riffSize);

        var samples = new short[dataBytes / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(all, 44 + i * 2);

        return (riffSize, audioFormat, channels, sampleRate, byteRate, blockAlign, bitsPerSample, dataBytes, samples);
    }

    [Fact]
    public void MixAndFinish_DecimatesAt16kHz_ZeroExtendsGap_PadsToDuration_WritesValidHeader_AndDeletesTempFile()
    {
        string pcmPath = Path.Combine(_tempDir, "voice_round_1_20261205_120000.preview.pcm");
        string wavPath = Path.Combine(_tempDir, "voice_round_1_20261205_120000.preview.wav");

        using (var writer = new PreviewMixWriter(pcmPath, maxMinutes: 90))
        {
            Assert.True(File.Exists(pcmPath));

            // Place at 48k sample 4800 (= 100 ms -> 16k sample 1600).
            // Two 3-sample triplets: avg(0.0, 0.3, 0.6) = 0.3; avg(-0.5, -0.5, -0.5) = -0.5.
            float[] frame = { 0.0f, 0.3f, 0.6f, -0.5f, -0.5f, -0.5f };
            writer.Mix(position48k: 4800, data: frame, count: frame.Length);

            // Pad to wall-clock duration 200 ms -> 3200 samples @ 16kHz
            writer.Finish(wavPath, totalDurationMs: 200);
        }

        // Temp file deleted, WAV created
        Assert.False(File.Exists(pcmPath));
        Assert.True(File.Exists(wavPath));

        var wav = ReadWav(wavPath);
        Assert.Equal((ushort)1, wav.AudioFormat);
        Assert.Equal((ushort)1, wav.Channels);
        Assert.Equal(16000u, wav.SampleRate);
        Assert.Equal(32000u, wav.ByteRate);
        Assert.Equal((ushort)2, wav.BlockAlign);
        Assert.Equal((ushort)16, wav.BitsPerSample);
        Assert.Equal(3200u * 2u, wav.DataBytes);
        Assert.Equal(3200, wav.Samples.Length);

        // Leading silence (0..1599)
        for (int i = 0; i < 1600; i++)
            Assert.Equal((short)0, wav.Samples[i]);

        // Decimated samples at 1600 and 1601
        Assert.InRange(wav.Samples[1600], (short)9829, (short)9831);   // 0.3 * 32767 ≈ 9830
        Assert.InRange(wav.Samples[1601], (short)-16385, (short)-16383); // -0.5 * 32767 ≈ -16384

        // Trailing padded silence (1602..3199)
        for (int i = 1602; i < 3200; i++)
            Assert.Equal((short)0, wav.Samples[i]);
    }

    [Fact]
    public void Mix_OverlappingSpeakers_AdditiveMixWithInt16Saturation()
    {
        string pcmPath = Path.Combine(_tempDir, "overlap.preview.pcm");
        string wavPath = Path.Combine(_tempDir, "overlap.preview.wav");

        using (var writer = new PreviewMixWriter(pcmPath, maxMinutes: 10))
        {
            // Speaker 1 at pos 0: 4 triplets -> +0.25, +0.8, -0.8, +0.5
            float[] spk1 =
            {
                0.25f, 0.25f, 0.25f,
                0.80f, 0.80f, 0.80f,
                -0.80f, -0.80f, -0.80f,
                0.50f, 0.50f, 0.50f,
            };
            // Speaker 2 overlapping at pos 0: +0.25, +0.8, -0.8, -0.5
            float[] spk2 =
            {
                0.25f, 0.25f, 0.25f,
                0.80f, 0.80f, 0.80f,
                -0.80f, -0.80f, -0.80f,
                -0.50f, -0.50f, -0.50f,
            };

            writer.Mix(0, spk1, spk1.Length);
            writer.Mix(0, spk2, spk2.Length);
            writer.Finish(wavPath, totalDurationMs: 0);
        }

        var wav = ReadWav(wavPath);
        Assert.Equal(4, wav.Samples.Length);
        Assert.InRange(wav.Samples[0], (short)16382, (short)16385); // 0.25 + 0.25 = 0.5
        Assert.Equal(short.MaxValue, wav.Samples[1]);               // 0.8 + 0.8 -> saturated to 32767
        Assert.Equal(short.MinValue, wav.Samples[2]);               // -0.8 + -0.8 -> saturated to -32768
        Assert.Equal((short)0, wav.Samples[3]);                     // 0.5 + (-0.5) = 0
    }

    [Fact]
    public void Mix_CapStopsMixing_InvokesCallbackOnce_AndCapsFinishPadding()
    {
        string pcmPath = Path.Combine(_tempDir, "capped.preview.pcm");
        string wavPath = Path.Combine(_tempDir, "capped.preview.wav");
        int capNotifications = 0;

        // Cap at 10 samples @ 16 kHz (30 samples @ 48 kHz)
        using (var writer = PreviewMixWriter.CreateWithMaxSamples(pcmPath, maxSamples16k: 10, onCapReached: () => capNotifications++))
        {
            // Write 6 samples @ 16k (18 samples @ 48k) at pos 0 -> within cap
            float[] first = new float[18];
            Array.Fill(first, 0.5f);
            writer.Mix(0, first, first.Length);
            Assert.False(writer.CapReached);
            Assert.Equal(0, capNotifications);

            // Straddle cap: 6 samples @ 16k starting at pos16k=6 (pos48k=18) -> only 4 samples fit (up to 10)
            float[] second = new float[18];
            Array.Fill(second, 0.25f);
            writer.Mix(18, second, second.Length);
            Assert.True(writer.CapReached);
            Assert.Equal(1, capNotifications);

            // Subsequent frames past cap are ignored and do not re-trigger callback
            writer.Mix(30, second, second.Length);
            writer.Mix(300, second, second.Length);
            Assert.Equal(1, capNotifications);

            // Even if totalDurationMs exceeds cap (1000ms = 16000 samples), output is capped at 10 samples
            writer.Finish(wavPath, totalDurationMs: 1000);
        }

        Assert.False(File.Exists(pcmPath));
        var wav = ReadWav(wavPath);
        Assert.Equal(10, wav.Samples.Length);
        Assert.InRange(wav.Samples[5], (short)16383, (short)16385); // 0.5
        Assert.InRange(wav.Samples[6], (short)8191, (short)8193);   // 0.25
        Assert.InRange(wav.Samples[9], (short)8191, (short)8193);   // 0.25 (last sample before cap)
    }

    [Theory]
    [InlineData(-5, 90)]
    [InlineData(0, 90)]
    [InlineData(1, 1)]
    [InlineData(45, 45)]
    [InlineData(90, 90)]
    [InlineData(600, 600)]
    [InlineData(999, 600)]
    public void NormalizeMaxMinutes_ClampsAndDefaultsProperly(int configured, int expected)
    {
        Assert.Equal(expected, PreviewMixWriter.NormalizeMaxMinutes(configured));
    }

    [Fact]
    public void Config_VoicePreviewDefaults_AreEnabledAnd90Minutes()
    {
        var cfg = new Config();
        Assert.True(cfg.VoicePreviewEnabled);
        Assert.Equal(90, cfg.VoicePreviewMaxMinutes);
    }
}
