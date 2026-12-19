// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Voice;

/// <summary>从 speakers.json v2 解析出的单条玩家音轨摘要。</summary>
public sealed class IndexedTrack
{
    public string TrackId { get; }
    public int PlayerId { get; }
    public string UserId { get; }
    public string Nickname { get; }
    public string File { get; }
    public long Samples { get; }
    public long DurationMs { get; }
    public long SizeBytes { get; }
    public string Sha256 { get; }

    public IndexedTrack(
        string trackId,
        int playerId,
        string userId,
        string nickname,
        string file,
        long samples,
        long durationMs,
        long sizeBytes,
        string sha256)
    {
        TrackId = trackId;
        PlayerId = playerId;
        UserId = userId;
        Nickname = nickname;
        File = file;
        Samples = samples;
        DurationMs = durationMs;
        SizeBytes = sizeBytes;
        Sha256 = sha256;
    }
}

/// <summary>从 speakers.json v2 解析出的单段墙钟放置锚点 part。</summary>
public readonly struct IndexedPart
{
    public string TrackId { get; }
    public double StartMs { get; }
    public long RoundStartSample { get; }
    public long TrackSampleOffset { get; }
    public long SampleCount { get; }
    public long RoundEndSample => RoundStartSample + SampleCount;

    public IndexedPart(string trackId, double startMs, long roundStartSample, long trackSampleOffset, long sampleCount)
    {
        TrackId = trackId;
        StartMs = startMs;
        RoundStartSample = roundStartSample;
        TrackSampleOffset = trackSampleOffset;
        SampleCount = sampleCount;
    }
}

/// <summary>从 speakers.json v2 解析出的参与者汇总条目。</summary>
public sealed class IndexedParticipant
{
    public int PlayerId { get; }
    public string UserId { get; }
    public string Nickname { get; }
    public string TrackId { get; }
    public int Segments { get; }
    public long SpeakingMs { get; }

    public IndexedParticipant(int playerId, string userId, string nickname, string trackId, int segments, long speakingMs)
    {
        PlayerId = playerId;
        UserId = userId;
        Nickname = nickname;
        TrackId = trackId;
        Segments = segments;
        SpeakingMs = speakingMs;
    }
}

/// <summary>从 speakers.json v2 解析得到的不可变录音索引（可按 (length, mtime) 缓存复用）。</summary>
public sealed class ParsedRecordingIndex
{
    public int Version { get; }
    public string Layout { get; }
    public int RoundNumber { get; }
    public string? StartedAt { get; }
    public long DurationMs { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public int BitsPerSample { get; }
    public int DataOffset { get; }
    public IReadOnlyList<IndexedTrack> Tracks { get; }
    public IReadOnlyList<IndexedPart> Parts { get; }
    public IReadOnlyList<IndexedParticipant> Participants { get; }

    public long TotalSamples => RecordingMixer.ComputeTotalSamples(DurationMs);
    public long TotalWavBytes => RecordingMixer.WavHeaderSize + TotalSamples * RecordingMixer.BytesPerSample;

    public ParsedRecordingIndex(
        int version,
        string layout,
        int roundNumber,
        string? startedAt,
        long durationMs,
        int sampleRate,
        int channels,
        int bitsPerSample,
        int dataOffset,
        IReadOnlyList<IndexedTrack> tracks,
        IReadOnlyList<IndexedPart> parts,
        IReadOnlyList<IndexedParticipant> participants)
    {
        Version = version;
        Layout = layout;
        RoundNumber = roundNumber;
        StartedAt = startedAt;
        DurationMs = durationMs < 0L ? 0L : durationMs;
        SampleRate = sampleRate;
        Channels = channels;
        BitsPerSample = bitsPerSample;
        DataOffset = dataOffset;
        Tracks = tracks;
        Parts = parts;
        Participants = participants;
    }

    public static bool TryParseJson(string? json, out ParsedRecordingIndex? index)
    {
        index = null;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var sr = new StringReader(json!);
            using var reader = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None };
            JToken token = JToken.Load(reader);
            if (token is not JObject root)
                return false;
            return TryParse(root, out index);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryParse(JObject? root, out ParsedRecordingIndex? index)
    {
        index = null;
        if (root == null)
            return false;

        int version = ReadInt(root["version"], 0);
        string layout = root["layout"]?.Type == JTokenType.String ? root["layout"]!.Value<string>() ?? "" : "";
        if (version != SpeakerTimelineBuilder.FormatVersion ||
            !string.Equals(layout, SpeakerTimelineBuilder.LayoutName, StringComparison.Ordinal))
        {
            return false;
        }

        int roundNumber = ReadInt(root["round_number"], 0);
        string? startedAt = root["started_at"]?.Type == JTokenType.String ? root["started_at"]!.Value<string>() : null;
        long durationMs = ReadNonNegativeLong(root["duration_ms"], 0L);

        int sampleRate = RecordingMixer.SampleRate;
        int channels = RecordingMixer.Channels;
        int bitsPerSample = RecordingMixer.BitsPerSample;
        int dataOffset = RecordingMixer.WavHeaderSize;
        if (root["audio"] is JObject audioObj)
        {
            int sr = ReadInt(audioObj["sample_rate"], sampleRate);
            int ch = ReadInt(audioObj["channels"], channels);
            int bps = ReadInt(audioObj["bits_per_sample"], bitsPerSample);
            int off = ReadInt(audioObj["data_offset"], dataOffset);
            if (sr > 0) sampleRate = sr;
            if (ch > 0) channels = ch;
            if (bps > 0) bitsPerSample = bps;
            if (off >= RecordingMixer.WavHeaderSize) dataOffset = off;
        }

        if (sampleRate != RecordingMixer.SampleRate ||
            channels != RecordingMixer.Channels ||
            bitsPerSample != RecordingMixer.BitsPerSample)
        {
            return false;
        }

        var tracks = new List<IndexedTrack>();
        if (root["tracks"] is JArray tracksArr)
        {
            for (int i = 0; i < tracksArr.Count; i++)
            {
                if (tracksArr[i] is not JObject t)
                    continue;
                string tid = t["track_id"]?.Type == JTokenType.String ? t["track_id"]!.Value<string>() ?? "" : "";
                if (!RecordingFiles.IsValidTrackId(tid))
                    continue;

                long samples = ReadNonNegativeLong(t["samples"], 0L);
                long dur = ReadNonNegativeLong(t["duration_ms"], SpeakerTimelineBuilder.SamplesToMs(samples));
                long size = ReadNonNegativeLong(t["size_bytes"], RecordingMixer.WavHeaderSize + samples * RecordingMixer.BytesPerSample);
                tracks.Add(new IndexedTrack(
                    trackId: tid,
                    playerId: ReadInt(t["player_id"], 0),
                    userId: t["userid"]?.Type == JTokenType.String ? t["userid"]!.Value<string>() ?? "" : "",
                    nickname: t["nickname"]?.Type == JTokenType.String ? t["nickname"]!.Value<string>() ?? "" : "",
                    file: t["file"]?.Type == JTokenType.String ? t["file"]!.Value<string>() ?? "" : "",
                    samples: samples,
                    durationMs: dur,
                    sizeBytes: size,
                    sha256: t["sha256"]?.Type == JTokenType.String ? t["sha256"]!.Value<string>() ?? "" : ""));
            }
        }

        var parts = new List<IndexedPart>();
        if (root["segments"] is JArray segsArr)
        {
            for (int i = 0; i < segsArr.Count; i++)
            {
                if (segsArr[i] is not JObject seg)
                    continue;
                string segTrackId = seg["track_id"]?.Type == JTokenType.String ? seg["track_id"]!.Value<string>() ?? "" : "";
                if (!RecordingFiles.IsValidTrackId(segTrackId))
                    continue;

                if (seg["parts"] is JArray partsArr && partsArr.Count > 0)
                {
                    for (int k = 0; k < partsArr.Count; k++)
                    {
                        if (partsArr[k] is not JObject p)
                            continue;
                        double pStartMs = ReadNonNegativeDouble(p["start_ms"], 0.0);
                        long pSampleOffset = ReadNonNegativeLong(p["sample_offset"], 0L);
                        long pSampleCount = ReadNonNegativeLong(p["sample_count"], 0L);
                        if (pSampleCount <= 0L)
                            continue;

                        long roundStart = RecordingMixer.MsToSample(pStartMs);
                        parts.Add(new IndexedPart(segTrackId, pStartMs, roundStart, pSampleOffset, pSampleCount));
                    }
                }
                else
                {
                    double segStartMs = ReadNonNegativeDouble(seg["start_ms"], 0.0);
                    long segSampleOffset = ReadNonNegativeLong(seg["sample_offset"], 0L);
                    long segSampleCount = ReadNonNegativeLong(seg["sample_count"], 0L);
                    if (segSampleCount > 0L)
                    {
                        long roundStart = RecordingMixer.MsToSample(segStartMs);
                        parts.Add(new IndexedPart(segTrackId, segStartMs, roundStart, segSampleOffset, segSampleCount));
                    }
                }
            }
        }

        var participants = new List<IndexedParticipant>();
        if (root["participants"] is JArray partsSummary)
        {
            for (int i = 0; i < partsSummary.Count; i++)
            {
                if (partsSummary[i] is not JObject p)
                    continue;
                participants.Add(new IndexedParticipant(
                    playerId: ReadInt(p["player_id"], 0),
                    userId: p["userid"]?.Type == JTokenType.String ? p["userid"]!.Value<string>() ?? "" : "",
                    nickname: p["nickname"]?.Type == JTokenType.String ? p["nickname"]!.Value<string>() ?? "" : "",
                    trackId: p["track_id"]?.Type == JTokenType.String ? p["track_id"]!.Value<string>() ?? "" : "",
                    segments: ReadInt(p["segments"], 0),
                    speakingMs: ReadNonNegativeLong(p["speaking_ms"], 0L)));
            }
        }

        index = new ParsedRecordingIndex(
            version,
            layout,
            roundNumber,
            startedAt,
            durationMs,
            sampleRate,
            channels,
            bitsPerSample,
            dataOffset,
            tracks,
            parts,
            participants);
        return true;
    }

    private static int ReadInt(JToken? tok, int fallback)
    {
        if (tok == null) return fallback;
        if (tok.Type == JTokenType.Integer)
        {
            try { return tok.Value<int>(); }
            catch { return fallback; }
        }
        return fallback;
    }

    private static long ReadNonNegativeLong(JToken? tok, long fallback)
    {
        if (tok == null) return fallback;
        if (tok.Type == JTokenType.Integer)
        {
            try
            {
                long v = tok.Value<long>();
                return v >= 0L ? v : fallback;
            }
            catch { return fallback; }
        }
        if (tok.Type == JTokenType.Float)
        {
            try
            {
                double d = tok.Value<double>();
                if (!double.IsNaN(d) && !double.IsInfinity(d) && d >= 0.0 && d <= long.MaxValue)
                    return (long)Math.Round(d, MidpointRounding.AwayFromZero);
            }
            catch { }
        }
        return fallback;
    }

    private static double ReadNonNegativeDouble(JToken? tok, double fallback)
    {
        if (tok == null) return fallback;
        if (tok.Type == JTokenType.Integer || tok.Type == JTokenType.Float)
        {
            try
            {
                double d = tok.Value<double>();
                if (!double.IsNaN(d) && !double.IsInfinity(d) && d >= 0.0)
                    return d;
            }
            catch { }
        }
        return fallback;
    }
}

/// <summary>音轨筛选结果（应用 include 后再应用 exclude）。</summary>
public sealed class TrackSelectionResult
{
    public IReadOnlyList<string> SelectedTrackIds { get; }
    public IReadOnlyList<string> UnknownIds { get; }

    public TrackSelectionResult(IReadOnlyList<string> selectedTrackIds, IReadOnlyList<string> unknownIds)
    {
        SelectedTrackIds = selectedTrackIds;
        UnknownIds = unknownIds;
    }
}

/// <summary>已绑定索引与轨道选择的不可变混音计划（确定性 WAV 头与总长度立即可知，零磁盘读取）。</summary>
public sealed class RecordingMixPlan
{
    public ParsedRecordingIndex Index { get; }
    public IReadOnlyList<string> SelectedTrackIds { get; }
    public IReadOnlyList<string> UnknownIds { get; }
    public IReadOnlyList<IndexedPart> SelectedParts { get; }
    public long TotalSamples { get; }
    public long TotalBytes { get; }
    public byte[] HeaderBytes { get; }

    public RecordingMixPlan(
        ParsedRecordingIndex index,
        IReadOnlyList<string> selectedTrackIds,
        IReadOnlyList<string> unknownIds,
        IReadOnlyList<IndexedPart> selectedParts,
        long totalSamples,
        byte[] headerBytes)
    {
        Index = index;
        SelectedTrackIds = selectedTrackIds;
        UnknownIds = unknownIds;
        SelectedParts = selectedParts;
        TotalSamples = totalSamples;
        TotalBytes = RecordingMixer.WavHeaderSize + totalSamples * RecordingMixer.BytesPerSample;
        HeaderBytes = headerBytes;
    }
}

/// <summary>按需随机读取单条玩家音轨 int16 采样的数据源抽象（纯接口，便于内存单测与文件流实现复用）。</summary>
public interface ITrackSampleSource : IDisposable
{
    /// <summary>
    /// 从指定音轨的 <paramref name="trackSampleOffset"/> 起读取最多 <paramref name="count"/> 个 int16 采样到 <paramref name="buffer"/>[0..]。
    /// 返回实际读取的完整采样数（缺失文件或超尾返回 0）。
    /// </summary>
    int ReadSamples(string trackId, long trackSampleOffset, short[] buffer, int count);
}

/// <summary>基于本地玩家音轨 WAV 文件的惰性按需读取器（仅在窗口命中该轨道时打开 FileStream(FileShare.Read) 并 seek）。</summary>
public sealed class FileTrackSampleSource : ITrackSampleSource
{
    private readonly IReadOnlyDictionary<string, string> _trackPaths;
    private readonly int _dataOffset;
    private readonly Dictionary<string, FileStream?> _streams = new Dictionary<string, FileStream?>(StringComparer.Ordinal);
    private byte[] _byteBuf = new byte[65536];
    private bool _disposed;

    public FileTrackSampleSource(IReadOnlyDictionary<string, string> safeTrackPaths, int dataOffset = RecordingMixer.WavHeaderSize)
    {
        _trackPaths = safeTrackPaths ?? throw new ArgumentNullException(nameof(safeTrackPaths));
        _dataOffset = dataOffset >= RecordingMixer.WavHeaderSize ? dataOffset : RecordingMixer.WavHeaderSize;
    }

    public int ReadSamples(string trackId, long trackSampleOffset, short[] buffer, int count)
    {
        if (_disposed || count <= 0 || trackSampleOffset < 0L || buffer == null || buffer.Length == 0)
            return 0;

        FileStream? fs = GetOrOpenStream(trackId);
        if (fs == null)
            return 0;

        long bytePos = _dataOffset + trackSampleOffset * RecordingMixer.BytesPerSample;
        long fileLen = fs.Length;
        if (bytePos >= fileLen)
            return 0;

        int maxSamples = Math.Min(count, buffer.Length);
        long availSamples = (fileLen - bytePos) / RecordingMixer.BytesPerSample;
        int wantSamples = (int)Math.Min((long)maxSamples, availSamples);
        if (wantSamples <= 0)
            return 0;

        int wantBytes = wantSamples * RecordingMixer.BytesPerSample;
        if (_byteBuf.Length < wantBytes)
        {
            int nextSize = _byteBuf.Length;
            while (nextSize < wantBytes)
                nextSize *= 2;
            _byteBuf = new byte[nextSize];
        }

        fs.Seek(bytePos, SeekOrigin.Begin);
        int readBytes = 0;
        while (readBytes < wantBytes)
        {
            int n = fs.Read(_byteBuf, readBytes, wantBytes - readBytes);
            if (n <= 0)
                break;
            readBytes += n;
        }

        int completeSamples = readBytes / RecordingMixer.BytesPerSample;
        for (int i = 0; i < completeSamples; i++)
        {
            int off = i * 2;
            buffer[i] = (short)(_byteBuf[off] | (_byteBuf[off + 1] << 8));
        }
        return completeSamples;
    }

    private FileStream? GetOrOpenStream(string trackId)
    {
        if (_streams.TryGetValue(trackId, out FileStream? existing))
            return existing;

        if (!_trackPaths.TryGetValue(trackId, out string? path) || string.IsNullOrEmpty(path))
        {
            _streams[trackId] = null;
            return null;
        }

        try
        {
            if (!File.Exists(path))
            {
                _streams[trackId] = null;
                return null;
            }
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            _streams[trackId] = fs;
            return fs;
        }
        catch
        {
            _streams[trackId] = null;
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (FileStream? fs in _streams.Values)
        {
            try { fs?.Dispose(); } catch { }
        }
        _streams.Clear();
    }
}

/// <summary>有状态的单次混音会话包装（复用小块工作缓冲，适用于 64 KiB 逐块流式响应，绝不整轨落内存）。</summary>
public sealed class RecordingMixSession : IDisposable
{
    public RecordingMixPlan Plan { get; }
    private readonly ITrackSampleSource _source;
    private readonly int[] _accumBuf;
    private readonly short[] _trackBuf;
    private bool _disposed;

    public RecordingMixSession(RecordingMixPlan plan, ITrackSampleSource source, int windowSamples = RecordingMixer.DefaultWindowSamples)
    {
        Plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        int clampedWindow = Math.Max(1, windowSamples);
        // 奇数起止字节时，64 KiB (32768 采样) 窗口最多横跨 32769 个采样
        _accumBuf = new int[clampedWindow + 1];
        _trackBuf = new short[clampedWindow + 1];
    }

    public int ReadBytes(long byteOffset, byte[] destination, int destOffset, int count)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(RecordingMixSession));
        return RecordingMixer.ReadBytes(Plan, _source, byteOffset, destination, destOffset, count, _accumBuf, _trackBuf);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _source.Dispose();
    }
}

/// <summary>
/// 服务端按需确定性实时混音器（纯逻辑，仅依赖 BCL + Newtonsoft，可供单元测试直接链接）。
///
/// 契约：
///   - 输出 48 kHz / 16-bit / 单声道确定性 WAV：total_samples = round(duration_ms * 48)，total_bytes = 44 + total_samples * 2；
///   - 字节 b &gt;= 44 对应回合采样 (b - 44) / 2，即 t_ms = (b - 44) / 96；
///   - 给定 (recording, selected tracks) 字节流完全确定，支持任意字节偏移（含奇数偏移）与跨窗口拼接完全一致；
///   - 窗口内各选中 part 的 int16 采样在 int32 中求和，再经无状态逐样本软削波（|x| &lt;= 24576 严格线性，其上平滑膝盖趋近 ±32767，永不回绕）。
/// </summary>
public static class RecordingMixer
{
    public const int SampleRate = 48000;
    public const int SamplesPerMs = 48;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int BytesPerSample = 2;
    public const int WavHeaderSize = 44;

    /// <summary>默认单次混音工作窗口：32768 采样 = 64 KiB PCM，保证内存占用恒定极低。</summary>
    public const int DefaultWindowSamples = 32768;

    /// <summary>无状态软削波线性区上限（0.75 * 32768 = 24576）。</summary>
    public const int SoftClipKnee = 24576;

    /// <summary>软削波余量（24576 + 8191 = 32767）。</summary>
    public const double SoftClipHeadroom = 8191.0;

    /// <summary>将毫秒换算为 48 kHz 回合采样号：round(ms * 48)。</summary>
    public static long MsToSample(double ms)
    {
        if (ms <= 0.0 || double.IsNaN(ms) || double.IsInfinity(ms))
            return 0L;
        return (long)Math.Round(ms * SamplesPerMs, MidpointRounding.AwayFromZero);
    }

    /// <summary>按回合总时长计算确定性混音 WAV 的总采样数：round(duration_ms * 48)。</summary>
    public static long ComputeTotalSamples(long durationMs)
    {
        if (durationMs <= 0L)
            return 0L;
        if (durationMs > long.MaxValue / SamplesPerMs)
            return long.MaxValue / BytesPerSample - WavHeaderSize;
        return durationMs * SamplesPerMs;
    }

    /// <summary>解析查询串中的逗号分隔轨道/玩家 ID 列表；空或全空白返回 null。</summary>
    public static IReadOnlyList<string>? ParseCsvSelectors(string? rawCsv)
    {
        if (string.IsNullOrWhiteSpace(rawCsv))
            return null;

        var list = new List<string>();
        foreach (string piece in rawCsv!.Split(','))
        {
            string trimmed = piece.Trim();
            if (trimmed.Length > 0)
                list.Add(trimmed);
        }
        return list.Count > 0 ? list : null;
    }

    /// <summary>
    /// 按 include → exclude 顺序筛选音轨。
    /// 支持 track_id（如 p7 / n100）或正整数 player_id（如 "7"）；空/缺省 include 表示全部音轨。
    /// 未匹配任何已知音轨的标识会按出现顺序去重记录在 <see cref="TrackSelectionResult.UnknownIds"/>。
    /// </summary>
    public static TrackSelectionResult SelectTracks(
        ParsedRecordingIndex index,
        IEnumerable<string>? include,
        IEnumerable<string>? exclude)
    {
        if (index == null)
            throw new ArgumentNullException(nameof(index));

        var allTrackIds = new List<string>(index.Tracks.Count);
        var byTrackId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byPlayerId = new Dictionary<int, List<string>>();

        for (int i = 0; i < index.Tracks.Count; i++)
        {
            IndexedTrack t = index.Tracks[i];
            if (!byTrackId.ContainsKey(t.TrackId))
            {
                byTrackId[t.TrackId] = t.TrackId;
                allTrackIds.Add(t.TrackId);
            }
            if (t.PlayerId > 0)
            {
                if (!byPlayerId.TryGetValue(t.PlayerId, out List<string>? list))
                {
                    list = new List<string>();
                    byPlayerId[t.PlayerId] = list;
                }
                if (!list.Contains(t.TrackId))
                    list.Add(t.TrackId);
            }
        }

        var includeTokens = NormalizeTokens(include);
        var excludeTokens = NormalizeTokens(exclude);

        var unknownIds = new List<string>();
        var unknownSeen = new HashSet<string>(StringComparer.Ordinal);

        HashSet<string> selected;
        if (includeTokens.Count == 0)
        {
            selected = new HashSet<string>(allTrackIds, StringComparer.Ordinal);
        }
        else
        {
            selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string token in includeTokens)
            {
                if (!TryMatchSelector(token, byTrackId, byPlayerId, out List<string> matched))
                {
                    if (unknownSeen.Add(token))
                        unknownIds.Add(token);
                }
                else
                {
                    for (int i = 0; i < matched.Count; i++)
                        selected.Add(matched[i]);
                }
            }
        }

        foreach (string token in excludeTokens)
        {
            if (!TryMatchSelector(token, byTrackId, byPlayerId, out List<string> matched))
            {
                if (unknownSeen.Add(token))
                    unknownIds.Add(token);
            }
            else
            {
                for (int i = 0; i < matched.Count; i++)
                    selected.Remove(matched[i]);
            }
        }

        // 保持原始音轨顺序返回
        var orderedSelected = allTrackIds.Where(id => selected.Contains(id)).ToList();
        return new TrackSelectionResult(orderedSelected, unknownIds);
    }

    /// <summary>构建确定性混音计划（不含音频数据，仅筛选 part 与预生成 44 字节 WAV 头）。</summary>
    public static RecordingMixPlan BuildPlan(
        ParsedRecordingIndex index,
        IEnumerable<string>? include = null,
        IEnumerable<string>? exclude = null)
    {
        if (index == null)
            throw new ArgumentNullException(nameof(index));

        TrackSelectionResult sel = SelectTracks(index, include, exclude);
        var selectedSet = new HashSet<string>(sel.SelectedTrackIds, StringComparer.Ordinal);

        var selectedParts = new List<IndexedPart>();
        if (selectedSet.Count > 0)
        {
            for (int i = 0; i < index.Parts.Count; i++)
            {
                IndexedPart p = index.Parts[i];
                if (p.SampleCount > 0L && selectedSet.Contains(p.TrackId))
                    selectedParts.Add(p);
            }
            selectedParts.Sort((a, b) =>
            {
                int cmp = a.RoundStartSample.CompareTo(b.RoundStartSample);
                if (cmp != 0) return cmp;
                return string.CompareOrdinal(a.TrackId, b.TrackId);
            });
        }

        long totalSamples = index.TotalSamples;
        byte[] header = BuildWavHeader(totalSamples);
        return new RecordingMixPlan(index, sel.SelectedTrackIds, sel.UnknownIds, selectedParts, totalSamples, header);
    }

    /// <summary>构造标准 44 字节 48 kHz / 16-bit / 单声道 PCM WAV 头。</summary>
    public static byte[] BuildWavHeader(long totalSamples)
    {
        long safeSamples = totalSamples < 0L ? 0L : totalSamples;
        long dataBytesLong = safeSamples * BytesPerSample;
        uint dataBytes = dataBytesLong >= uint.MaxValue ? uint.MaxValue : (uint)dataBytesLong;
        uint riffSize = dataBytesLong >= uint.MaxValue - 36L ? uint.MaxValue : (uint)(36L + dataBytesLong);

        byte[] header = new byte[WavHeaderSize];
        using var ms = new MemoryStream(header, writable: true);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(riffSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16u);
        bw.Write((ushort)1);                                    // PCM
        bw.Write((ushort)Channels);                             // 1
        bw.Write((uint)SampleRate);                             // 48000
        bw.Write((uint)(SampleRate * Channels * BytesPerSample)); // 96000
        bw.Write((ushort)(Channels * BytesPerSample));          // 2
        bw.Write((ushort)BitsPerSample);                        // 16
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        bw.Flush();
        return header;
    }

    /// <summary>
    /// 无状态逐样本软削波：
    ///   - |x| &lt;= 24576：严格线性（y = x），正常单人语音零失真；
    ///   - |x| &gt;  24576：C2 平滑 tanh 膝盖，y = sign(x) * (24576 + 8191 * tanh((|x| - 24576) / 8191))，
    ///     严格单调且永不超过 [short.MinValue, short.MaxValue]（实际有界在 [-32767, 32767]），绝不整数回绕。
    /// </summary>
    public static short SoftClip(int sum)
    {
        if (sum >= -SoftClipKnee && sum <= SoftClipKnee)
            return (short)sum;

        double abs = Math.Abs((double)sum);
        double excess = abs - SoftClipKnee;
        double shaped = SoftClipKnee + SoftClipHeadroom * Math.Tanh(excess / SoftClipHeadroom);
        int rounded = (int)Math.Round(shaped, MidpointRounding.AwayFromZero);
        if (rounded > short.MaxValue)
            rounded = short.MaxValue;
        return sum < 0 ? (short)(-rounded) : (short)rounded;
    }

    /// <summary>
    /// 按需混音任意字节区间 [byteOffset, byteOffset + count)，支持头部、PCM、跨头边界与奇数起止偏移。
    /// 内部以有界子窗口（默认 32768 采样 = 64 KiB）分段执行，绝不物化整局音频。
    /// </summary>
    public static int ReadBytes(
        RecordingMixPlan plan,
        ITrackSampleSource source,
        long byteOffset,
        byte[] destination,
        int destOffset,
        int count,
        int[]? reusableAccumBuf = null,
        short[]? reusableTrackBuf = null)
    {
        if (plan == null) throw new ArgumentNullException(nameof(plan));
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        if (destOffset < 0 || count < 0 || destOffset + count > destination.Length)
            throw new ArgumentOutOfRangeException(nameof(count));

        if (count == 0 || byteOffset < 0L || byteOffset >= plan.TotalBytes)
            return 0;

        int totalToProduce = (int)Math.Min((long)count, plan.TotalBytes - byteOffset);
        int produced = 0;
        long cursor = byteOffset;
        int remaining = totalToProduce;

        // 1. WAV 头区间 [0..43]
        if (cursor < WavHeaderSize)
        {
            int hdrCopy = Math.Min(remaining, WavHeaderSize - (int)cursor);
            Buffer.BlockCopy(plan.HeaderBytes, (int)cursor, destination, destOffset, hdrCopy);
            cursor += hdrCopy;
            destOffset += hdrCopy;
            produced += hdrCopy;
            remaining -= hdrCopy;
        }

        if (remaining <= 0)
            return produced;

        // 2. PCM 区间 [44..TotalBytes)，按有界子窗口逐段混音（绝不分配整局大小缓冲）
        int maxWindowSamples = reusableAccumBuf != null && reusableAccumBuf.Length >= 2
            ? reusableAccumBuf.Length - 1
            : DefaultWindowSamples;
        int maxChunkBytes = maxWindowSamples * BytesPerSample;

        int[] accumBuf = reusableAccumBuf != null && reusableAccumBuf.Length >= maxWindowSamples + 1
            ? reusableAccumBuf
            : new int[maxWindowSamples + 1];
        short[] trackBuf = reusableTrackBuf != null && reusableTrackBuf.Length >= maxWindowSamples + 1
            ? reusableTrackBuf
            : new short[maxWindowSamples + 1];

        while (remaining > 0)
        {
            int stepBytes = Math.Min(remaining, maxChunkBytes);
            long pcmByteStart = cursor - WavHeaderSize;
            long pcmByteEnd = pcmByteStart + stepBytes;

            long firstSample = pcmByteStart / BytesPerSample;
            long lastSampleExclusive = (pcmByteEnd + 1L) / BytesPerSample;
            if (lastSampleExclusive > plan.TotalSamples)
                lastSampleExclusive = plan.TotalSamples;

            int windowSamples = (int)(lastSampleExclusive - firstSample);
            if (windowSamples > 0)
            {
                AccumulateWindow(plan, source, firstSample, windowSamples, accumBuf, trackBuf);

                for (int k = 0; k < windowSamples; k++)
                {
                    short sample = SoftClip(accumBuf[k]);
                    long sampleBytePos = (firstSample + k) * BytesPerSample;
                    if (sampleBytePos >= pcmByteStart && sampleBytePos < pcmByteEnd)
                        destination[destOffset + (int)(sampleBytePos - pcmByteStart)] = (byte)(sample & 0xFF);
                    if (sampleBytePos + 1L >= pcmByteStart && sampleBytePos + 1L < pcmByteEnd)
                        destination[destOffset + (int)(sampleBytePos + 1L - pcmByteStart)] = (byte)((sample >> 8) & 0xFF);
                }
            }

            cursor += stepBytes;
            destOffset += stepBytes;
            produced += stepBytes;
            remaining -= stepBytes;
        }

        return produced;
    }

    /// <summary>直接按回合采样窗口混音到 short 数组（便于采样级单测）。</summary>
    public static int MixSampleWindow(
        RecordingMixPlan plan,
        ITrackSampleSource source,
        long firstSample,
        int sampleCount,
        short[] output,
        int outputOffset = 0)
    {
        if (plan == null) throw new ArgumentNullException(nameof(plan));
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (sampleCount <= 0 || firstSample < 0L || firstSample >= plan.TotalSamples)
            return 0;

        int actual = (int)Math.Min((long)sampleCount, plan.TotalSamples - firstSample);
        if (outputOffset < 0 || outputOffset + actual > output.Length)
            throw new ArgumentOutOfRangeException(nameof(outputOffset));

        int[] accum = new int[actual];
        short[] trackBuf = new short[actual];
        AccumulateWindow(plan, source, firstSample, actual, accum, trackBuf);
        for (int i = 0; i < actual; i++)
            output[outputOffset + i] = SoftClip(accum[i]);
        return actual;
    }

    private static void AccumulateWindow(
        RecordingMixPlan plan,
        ITrackSampleSource source,
        long firstSample,
        int windowSamples,
        int[] accumBuf,
        short[] trackBuf)
    {
        Array.Clear(accumBuf, 0, windowSamples);

        IReadOnlyList<IndexedPart> parts = plan.SelectedParts;
        if (parts.Count == 0)
            return;

        long windowEnd = firstSample + windowSamples;
        for (int i = 0; i < parts.Count; i++)
        {
            IndexedPart part = parts[i];
            // SelectedParts 按 RoundStartSample 升序，越过窗口右边界即可提前结束
            if (part.RoundStartSample >= windowEnd)
                break;
            if (part.RoundEndSample <= firstSample)
                continue;

            long ovStart = Math.Max(firstSample, part.RoundStartSample);
            long ovEnd = Math.Min(windowEnd, part.RoundEndSample);
            int ovCount = (int)(ovEnd - ovStart);
            if (ovCount <= 0)
                continue;

            long trackSampleStart = part.TrackSampleOffset + (ovStart - part.RoundStartSample);
            int read = source.ReadSamples(part.TrackId, trackSampleStart, trackBuf, ovCount);
            if (read <= 0)
                continue;

            int dstBase = (int)(ovStart - firstSample);
            for (int k = 0; k < read; k++)
                accumBuf[dstBase + k] += trackBuf[k];
        }
    }

    private static List<string> NormalizeTokens(IEnumerable<string>? raw)
    {
        var result = new List<string>();
        if (raw == null)
            return result;

        foreach (string item in raw)
        {
            if (string.IsNullOrWhiteSpace(item))
                continue;
            result.Add(item.Trim());
        }
        return result;
    }

    private static bool TryMatchSelector(
        string token,
        Dictionary<string, string> byTrackId,
        Dictionary<int, List<string>> byPlayerId,
        out List<string> matched)
    {
        matched = new List<string>();
        if (byTrackId.TryGetValue(token, out string? canonical))
        {
            matched.Add(canonical);
            return true;
        }

        if (IsAllAsciiDigits(token) &&
            int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) &&
            pid > 0 &&
            byPlayerId.TryGetValue(pid, out List<string>? pidTracks) &&
            pidTracks.Count > 0)
        {
            matched.AddRange(pidTracks);
            return true;
        }

        return false;
    }

    private static bool IsAllAsciiDigits(string s)
    {
        if (s.Length == 0)
            return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < '0' || c > '9')
                return false;
        }
        return true;
    }
}
