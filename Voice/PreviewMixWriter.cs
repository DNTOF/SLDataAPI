// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Text;

namespace SLDataAPI.Voice;

/// <summary>
/// 16 kHz / 16-bit / 单声道墙钟预览混音写入器（纯 BCL，仅由录音后台写盘线程调用，可供单元测试直接链接）。
///
/// 工作方式：
///   1. 写入阶段把 48 kHz float32 语音帧按 3 采样均值降采样至 16 kHz int16，
///      在临时原始 PCM 文件（&lt;base&gt;.preview.pcm）上按显式位置做读-加-饱和-写（自动零扩展间隙）；
///   2. 超过时长上限（voice_preview_max_minutes）后停止混音并触发一次回调，不再扩大文件；
///   3. Finish 时按回合墙钟总时长补尾静默（受上限钳制），写出带标准 44 字节头的 WAV 文件并删除临时 PCM 文件。
/// </summary>
public sealed class PreviewMixWriter : IDisposable
{
    public const int SourceSampleRate = 48000;
    public const int PreviewSampleRate = 16000;
    public const int DecimationFactor = 3; // 48000 / 16000
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int BytesPerSample = 2;

    public const int DefaultMaxMinutes = 90;
    public const int MinMaxMinutes = 1;
    public const int MaxMaxMinutes = 600;

    private static readonly byte[] ZeroBuffer = new byte[16384];

    private readonly Action? _onCapReached;
    private FileStream? _stream;
    private byte[] _ioBuf = new byte[4096];
    private bool _finished;
    private bool _disposed;

    public string TempPcmPath { get; }
    public long MaxSamples16k { get; }
    public bool CapReached { get; private set; }
    public long WrittenSamples16k => _stream != null ? _stream.Length / BytesPerSample : 0L;

    /// <summary>规范化 voice_preview_max_minutes 配置：&lt;=0 取默认 90，其余钳制至 1..600。</summary>
    public static int NormalizeMaxMinutes(int configured)
    {
        if (configured <= 0)
            return DefaultMaxMinutes;
        if (configured < MinMaxMinutes)
            return MinMaxMinutes;
        if (configured > MaxMaxMinutes)
            return MaxMaxMinutes;
        return configured;
    }

    public PreviewMixWriter(string tempPcmPath, int maxMinutes = DefaultMaxMinutes, Action? onCapReached = null)
        : this(tempPcmPath, (long)NormalizeMaxMinutes(maxMinutes) * 60L * PreviewSampleRate, onCapReached, rawCap: true)
    {
    }

    /// <summary>使用显式 16 kHz 样本上限构造（供单元测试快速验证上限截断行为）。</summary>
    public static PreviewMixWriter CreateWithMaxSamples(string tempPcmPath, long maxSamples16k, Action? onCapReached = null) =>
        new PreviewMixWriter(tempPcmPath, Math.Max(0L, maxSamples16k), onCapReached, rawCap: true);

    private PreviewMixWriter(string tempPcmPath, long maxSamples16k, Action? onCapReached, bool rawCap)
    {
        if (string.IsNullOrWhiteSpace(tempPcmPath))
            throw new ArgumentException("tempPcmPath must not be empty", nameof(tempPcmPath));

        TempPcmPath = tempPcmPath;
        MaxSamples16k = Math.Max(0L, maxSamples16k);
        _onCapReached = onCapReached;

        string? dir = Path.GetDirectoryName(tempPcmPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir!);

        _stream = new FileStream(tempPcmPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
    }

    /// <summary>
    /// 把 48 kHz float32 音频帧降采样为 16 kHz（每 3 采样取均值）并按显式位置叠加混音到临时 PCM 文件。
    /// 重叠样本使用 int16 饱和加法；超出上限则截断并停止后续混音（回调仅触发一次）。
    /// </summary>
    public void Mix(long position48k, float[]? data, int count)
    {
        if (_disposed || _finished || _stream == null || CapReached)
            return;
        if (data == null || count <= 0 || position48k < 0)
            return;

        int n = Math.Min(count, data.Length);
        int outCount = n / DecimationFactor;
        if (outCount <= 0)
            return;

        long pos16k = position48k / DecimationFactor;
        if (pos16k >= MaxSamples16k)
        {
            TriggerCapReached();
            return;
        }

        bool hitCap = false;
        if (pos16k + outCount > MaxSamples16k)
        {
            outCount = (int)(MaxSamples16k - pos16k);
            hitCap = true;
            if (outCount <= 0)
            {
                TriggerCapReached();
                return;
            }
        }

        long byteOffset = pos16k * BytesPerSample;
        int byteCount = outCount * BytesPerSample;
        EnsureIoBuffer(byteCount);

        long currentLen = _stream.Length;
        if (byteOffset >= currentLen)
        {
            // 无重叠：先零填充间隙，再直接写入编码后的 int16 样本
            if (byteOffset > currentLen)
                WriteZerosAt(_stream, currentLen, byteOffset - currentLen);

            for (int k = 0; k < outCount; k++)
            {
                short sample = DecimateToInt16(data, k * DecimationFactor);
                int off = k * BytesPerSample;
                _ioBuf[off] = (byte)(sample & 0xFF);
                _ioBuf[off + 1] = (byte)((sample >> 8) & 0xFF);
            }

            _stream.Seek(byteOffset, SeekOrigin.Begin);
            _stream.Write(_ioBuf, 0, byteCount);
        }
        else
        {
            // 与已有样本重叠：先读出已有区间，逐采样饱和叠加，再写回
            int overlapBytes = (int)Math.Min(byteCount, currentLen - byteOffset);
            Array.Clear(_ioBuf, 0, byteCount);

            _stream.Seek(byteOffset, SeekOrigin.Begin);
            int readTotal = 0;
            while (readTotal < overlapBytes)
            {
                int r = _stream.Read(_ioBuf, readTotal, overlapBytes - readTotal);
                if (r <= 0)
                    break;
                readTotal += r;
            }

            for (int k = 0; k < outCount; k++)
            {
                int off = k * BytesPerSample;
                short existing = (short)(_ioBuf[off] | (_ioBuf[off + 1] << 8));
                int add = DecimateToInt16(data, k * DecimationFactor);
                int mixed = existing + add;
                if (mixed > short.MaxValue) mixed = short.MaxValue;
                else if (mixed < short.MinValue) mixed = short.MinValue;

                short saturated = (short)mixed;
                _ioBuf[off] = (byte)(saturated & 0xFF);
                _ioBuf[off + 1] = (byte)((saturated >> 8) & 0xFF);
            }

            _stream.Seek(byteOffset, SeekOrigin.Begin);
            _stream.Write(_ioBuf, 0, byteCount);
        }

        if (hitCap)
            TriggerCapReached();
    }

    /// <summary>
    /// 定稿预览混音：按 totalDurationMs 补齐末尾静默（不超过上限），写入 44 字节标准 WAV 头与 PCM 数据，
    /// 并关闭、删除临时 .preview.pcm 文件。
    /// </summary>
    public void Finish(string wavPath, long totalDurationMs)
    {
        if (_disposed || _finished)
            return;
        if (string.IsNullOrWhiteSpace(wavPath))
            throw new ArgumentException("wavPath must not be empty", nameof(wavPath));

        _finished = true;
        FileStream? pcm = _stream;
        _stream = null;

        try
        {
            if (pcm == null)
                return;

            pcm.Flush();
            long writtenSamples = pcm.Length / BytesPerSample;
            // PreviewSampleRate == 16000 == 16 samples/ms，整数精确换算无浮点误差
            long durationSamples = totalDurationMs <= 0 ? 0L : totalDurationMs * (PreviewSampleRate / 1000L);
            long cappedDurationSamples = Math.Min(durationSamples, MaxSamples16k);
            long finalSamples = Math.Min(Math.Max(writtenSamples, cappedDurationSamples), MaxSamples16k);

            long dataBytesLong = finalSamples * BytesPerSample;
            if (dataBytesLong > uint.MaxValue - 36L)
                dataBytesLong = uint.MaxValue - 36L;
            uint dataBytes = (uint)dataBytesLong;

            string? outDir = Path.GetDirectoryName(wavPath);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir!);

            using (var outFs = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var bw = new BinaryWriter(outFs, Encoding.ASCII, leaveOpen: true))
            {
                WriteWavHeader(bw, dataBytes);
                bw.Flush();

                pcm.Seek(0, SeekOrigin.Begin);
                long remainingToCopy = Math.Min(pcm.Length, (long)dataBytes);
                byte[] copyBuf = new byte[65536];
                long copied = 0;
                while (copied < remainingToCopy)
                {
                    int want = (int)Math.Min(copyBuf.Length, remainingToCopy - copied);
                    int r = pcm.Read(copyBuf, 0, want);
                    if (r <= 0)
                        break;
                    outFs.Write(copyBuf, 0, r);
                    copied += r;
                }

                long padBytes = (long)dataBytes - copied;
                while (padBytes > 0)
                {
                    int chunk = (int)Math.Min(ZeroBuffer.Length, padBytes);
                    outFs.Write(ZeroBuffer, 0, chunk);
                    padBytes -= chunk;
                }

                outFs.Flush();
            }
        }
        finally
        {
            try { pcm?.Dispose(); } catch { /* ignore */ }
            try
            {
                if (File.Exists(TempPcmPath))
                    File.Delete(TempPcmPath);
            }
            catch { /* 占用则由旧局清理兜底 */ }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        FileStream? pcm = _stream;
        _stream = null;
        try { pcm?.Dispose(); } catch { /* ignore */ }
    }

    private void TriggerCapReached()
    {
        if (CapReached)
            return;
        CapReached = true;
        try { _onCapReached?.Invoke(); }
        catch { /* 回调异常不影响主流程 */ }
    }

    private void EnsureIoBuffer(int requiredBytes)
    {
        if (_ioBuf.Length >= requiredBytes)
            return;
        int newSize = _ioBuf.Length;
        while (newSize < requiredBytes)
            newSize *= 2;
        _ioBuf = new byte[newSize];
    }

    private static short DecimateToInt16(float[] data, int srcIndex)
    {
        float avg = (data[srcIndex] + data[srcIndex + 1] + data[srcIndex + 2]) * (1f / 3f);
        if (float.IsNaN(avg))
            return 0;
        double scaled = avg * 32767.0;
        if (scaled >= short.MaxValue) return short.MaxValue;
        if (scaled <= short.MinValue) return short.MinValue;
        return (short)Math.Round(scaled, MidpointRounding.AwayFromZero);
    }

    private static void WriteZerosAt(FileStream stream, long offset, long byteCount)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        long remaining = byteCount;
        while (remaining > 0)
        {
            int chunk = (int)Math.Min(ZeroBuffer.Length, remaining);
            stream.Write(ZeroBuffer, 0, chunk);
            remaining -= chunk;
        }
    }

    private static void WriteWavHeader(BinaryWriter w, uint dataBytes)
    {
        uint riffSize = 36u + dataBytes;
        uint byteRate = (uint)(PreviewSampleRate * Channels * BytesPerSample);
        ushort blockAlign = (ushort)(Channels * BytesPerSample);

        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(riffSize);
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16u);
        w.Write((ushort)1);               // AudioFormat = 1 (PCM)
        w.Write((ushort)Channels);        // NumChannels = 1
        w.Write((uint)PreviewSampleRate); // SampleRate = 16000
        w.Write(byteRate);                // ByteRate = 32000
        w.Write(blockAlign);              // BlockAlign = 2
        w.Write((ushort)BitsPerSample);   // BitsPerSample = 16
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(dataBytes);
    }
}
