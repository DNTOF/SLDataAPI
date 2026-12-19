// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Voice;

/// <summary>
/// 说话人状态快照中的单个物品条目（不可变值类型，用于快照去重与序列化）。
/// </summary>
public sealed class SpeakerItem : IEquatable<SpeakerItem>
{
    public string ItemCode { get; }
    public string Item { get; }
    public int Serial { get; }

    public SpeakerItem(string? itemCode, string? item, int serial)
    {
        ItemCode = SpeakerTimelineBuilder.CleanField(itemCode);
        Item = SpeakerTimelineBuilder.CleanField(item);
        Serial = serial;
    }

    public JObject ToJObject() => new JObject
    {
        ["item_code"] = ItemCode,
        ["item"] = Item,
        ["serial"] = Serial,
    };

    public bool Equals(SpeakerItem? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other == null) return false;
        return Serial == other.Serial &&
               string.Equals(ItemCode, other.ItemCode, StringComparison.Ordinal) &&
               string.Equals(Item, other.Item, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => Equals(obj as SpeakerItem);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + StringComparer.Ordinal.GetHashCode(ItemCode);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(Item);
            h = h * 31 + Serial;
            return h;
        }
    }
}

/// <summary>
/// 说话人状态快照（不可变值类型；生命值规整至 1 位小数，物品按 serial 升序归一化，用于等价去重）。
/// </summary>
public sealed class SpeakerSnapshot : IEquatable<SpeakerSnapshot>
{
    public int PlayerId { get; }
    public string UserId { get; }
    public string Nickname { get; }
    public string RoleCode { get; }
    public string Role { get; }
    public string TeamCode { get; }
    public string Team { get; }
    public string ZoneCode { get; }
    public string Zone { get; }
    public string RoomCode { get; }
    public string Room { get; }
    public float Health { get; }
    public IReadOnlyList<SpeakerItem> Items { get; }

    public SpeakerSnapshot(
        int playerId,
        string? userId,
        string? nickname,
        string? roleCode,
        string? role,
        string? teamCode,
        string? team,
        string? zoneCode,
        string? zone,
        string? roomCode,
        string? room,
        float health,
        IEnumerable<SpeakerItem>? items = null)
    {
        PlayerId = playerId;
        UserId = SpeakerTimelineBuilder.CleanField(userId);
        Nickname = SpeakerTimelineBuilder.CleanField(nickname);
        RoleCode = SpeakerTimelineBuilder.CleanField(roleCode);
        Role = SpeakerTimelineBuilder.CleanField(role);
        TeamCode = SpeakerTimelineBuilder.CleanField(teamCode);
        Team = SpeakerTimelineBuilder.CleanField(team);
        ZoneCode = SpeakerTimelineBuilder.CleanField(zoneCode);
        Zone = SpeakerTimelineBuilder.CleanField(zone);
        RoomCode = SpeakerTimelineBuilder.CleanField(roomCode);
        Room = SpeakerTimelineBuilder.CleanField(room);
        Health = NormalizeHealth(health);

        if (items == null)
        {
            Items = Array.Empty<SpeakerItem>();
        }
        else
        {
            var sorted = items
                .Where(x => x != null)
                .OrderBy(x => x.Serial)
                .ThenBy(x => x.ItemCode, StringComparer.Ordinal)
                .ThenBy(x => x.Item, StringComparer.Ordinal)
                .ToArray();
            Items = sorted;
        }
    }

    public JObject ToJObject()
    {
        var itemsArr = new JArray();
        for (int i = 0; i < Items.Count; i++)
            itemsArr.Add(Items[i].ToJObject());

        return new JObject
        {
            ["player_id"] = PlayerId,
            ["userid"] = UserId,
            ["nickname"] = Nickname,
            ["role_code"] = RoleCode,
            ["role"] = Role,
            ["team_code"] = TeamCode,
            ["team"] = Team,
            ["zone_code"] = ZoneCode,
            ["zone"] = Zone,
            ["room_code"] = RoomCode,
            ["room"] = Room,
            ["health"] = Math.Round((double)Health, 1, MidpointRounding.AwayFromZero),
            ["items"] = itemsArr,
        };
    }

    public bool Equals(SpeakerSnapshot? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other == null) return false;

        if (PlayerId != other.PlayerId ||
            Health != other.Health ||
            Items.Count != other.Items.Count ||
            !string.Equals(UserId, other.UserId, StringComparison.Ordinal) ||
            !string.Equals(Nickname, other.Nickname, StringComparison.Ordinal) ||
            !string.Equals(RoleCode, other.RoleCode, StringComparison.Ordinal) ||
            !string.Equals(Role, other.Role, StringComparison.Ordinal) ||
            !string.Equals(TeamCode, other.TeamCode, StringComparison.Ordinal) ||
            !string.Equals(Team, other.Team, StringComparison.Ordinal) ||
            !string.Equals(ZoneCode, other.ZoneCode, StringComparison.Ordinal) ||
            !string.Equals(Zone, other.Zone, StringComparison.Ordinal) ||
            !string.Equals(RoomCode, other.RoomCode, StringComparison.Ordinal) ||
            !string.Equals(Room, other.Room, StringComparison.Ordinal))
        {
            return false;
        }

        for (int i = 0; i < Items.Count; i++)
        {
            if (!Items[i].Equals(other.Items[i]))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as SpeakerSnapshot);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + PlayerId;
            h = h * 31 + StringComparer.Ordinal.GetHashCode(UserId);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(Nickname);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(RoleCode);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(Role);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(TeamCode);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(Team);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(ZoneCode);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(Zone);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(RoomCode);
            h = h * 31 + StringComparer.Ordinal.GetHashCode(Room);
            h = h * 31 + Health.GetHashCode();
            for (int i = 0; i < Items.Count; i++)
                h = h * 31 + Items[i].GetHashCode();
            return h;
        }
    }

    private static float NormalizeHealth(float health)
    {
        if (float.IsNaN(health) || float.IsInfinity(health))
            return 0f;
        float rounded = (float)Math.Round(health, 1, MidpointRounding.AwayFromZero);
        return rounded == 0f ? 0f : rounded;
    }
}

/// <summary>定稿后的单条玩家音轨元信息（供 speakers.json v2 的 tracks 数组使用）。</summary>
public sealed class SpeakerTrackMeta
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

    public SpeakerTrackMeta(
        string trackId,
        int playerId,
        string? userId,
        string? nickname,
        string? file,
        long samples,
        long sizeBytes,
        string? sha256)
    {
        TrackId = SpeakerTimelineBuilder.CleanField(trackId);
        PlayerId = playerId;
        UserId = SpeakerTimelineBuilder.CleanField(userId);
        Nickname = SpeakerTimelineBuilder.CleanField(nickname);
        File = SpeakerTimelineBuilder.CleanField(file);
        Samples = samples < 0 ? 0L : samples;
        DurationMs = SpeakerTimelineBuilder.SamplesToMs(Samples);
        SizeBytes = sizeBytes < 0 ? 0L : sizeBytes;
        Sha256 = SpeakerTimelineBuilder.CleanField(sha256);
    }

    public JObject ToJObject() => new JObject
    {
        ["track_id"] = TrackId,
        ["player_id"] = PlayerId,
        ["userid"] = UserId,
        ["nickname"] = Nickname,
        ["file"] = File,
        ["samples"] = Samples,
        ["duration_ms"] = DurationMs,
        ["size_bytes"] = SizeBytes,
        ["sha256"] = Sha256,
    };
}

/// <summary>
/// 说话人分段、音轨放置锚点与状态快照索引构筑器（speakers.json v2，纯逻辑，仅依赖 BCL + Newtonsoft，可供单元测试直接链接）。
///
/// 设计要点：
///   - 时间基准为回合内单调墙钟毫秒（round_wall_ms），采样率 48 kHz / 16-bit / 单声道（data_offset = 44）；
///   - 每位说话人独占一条按到达顺序连续拼接的原始语音 WAV（&lt;base&gt;.player_&lt;track_id&gt;.wav），跨频道共用同一条音轨；
///   - 同一说话人在静默间隔 &gt; 800 ms、频道切换、或快照变化（每 1000 ms 最多重评一次）时开启新分段；允许不同说话人重叠；
///   - 段内样本在音轨文件内严格连续：byte_offset = 44 + sample_offset * 2，byte_length = sample_count * 2；
///   - parts 为墙钟对齐放置锚点：首 part 位于段起点；当说话人回放游标落后墙钟 &gt; 100 ms 或超前墙钟 &gt; 1000 ms 时
///     重锚至当前墙钟并开启新 part；混音器按 round(part.start_ms * 48) + i 放置采样，各 part 在文件内连续且之和等于段 sample_count。
/// </summary>
public sealed class SpeakerTimelineBuilder
{
    public const int FormatVersion = 2;
    public const string LayoutName = "player_tracks";
    public const string TimebaseName = "round_wall_ms";
    public const int SampleRate = 48000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int BytesPerSample = 2;
    public const string AudioFormatName = "wav_pcm_s16le";
    public const int WavDataOffset = 44;

    public const double BurstGapMs = 800.0;
    public const double SnapshotIntervalMs = 1000.0;
    public const double DriftBehindReanchorMs = 100.0;
    public const double DriftAheadReanchorMs = 1000.0;

    private readonly Dictionary<uint, OpenSegment> _open = new Dictionary<uint, OpenSegment>();
    private readonly List<ClosedSegment> _segments = new List<ClosedSegment>();
    private readonly Dictionary<SpeakerSnapshot, string> _snapshotToId = new Dictionary<SpeakerSnapshot, string>();
    private readonly List<(string Id, SpeakerSnapshot Snapshot)> _snapshotsOrdered = new List<(string, SpeakerSnapshot)>();

    private sealed class PartRecord
    {
        public long StartMs;
        public long SampleOffset;
        public long SampleCount;

        public double EndMsDouble => StartMs + SampleCount * 1000.0 / SampleRate;
        public long EndMsRounded => StartMs + SamplesToMs(SampleCount);
    }

    private sealed class OpenSegment
    {
        public long StartMs;
        public double LastPacketEndMs;
        public int PlayerId;
        public string TrackId = "";
        public string Nickname = "";
        public string UserId = "";
        public string ChannelCode = "";
        public string? SnapshotId;
        public double LastSnapshotEvalMs;
        public long SampleOffset;
        public long SampleCount;
        public readonly List<PartRecord> Parts = new List<PartRecord>();

        public double CurrentCursorMs => Parts.Count > 0 ? Parts[Parts.Count - 1].EndMsDouble : StartMs;
    }

    private sealed class ClosedSegment
    {
        public long StartMs;
        public long EndMs;
        public int PlayerId;
        public string TrackId = "";
        public string Nickname = "";
        public string UserId = "";
        public string ChannelCode = "";
        public string? SnapshotId;
        public long SampleOffset;
        public long SampleCount;
        public List<PartRecord> Parts = new List<PartRecord>();
        public int Sequence;
    }

    private sealed class ParticipantAccumulator
    {
        public int PlayerId;
        public string UserId = "";
        public string Nickname = "";
        public string TrackId = "";
        public int Segments;
        public long SpeakingMs;
        public long MaxSampleEnd;
    }

    /// <summary>清洗文本字段：剥离所有控制字符（含 \r / \n / \t / \0 / 0x00..0x1F / 0x7F..0x9F）。</summary>
    public static string CleanField(string? s)
    {
        if (s == null || s.Length == 0)
            return "";
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsControl(c))
                continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>48 kHz 采样数换算为四舍五入整数毫秒。</summary>
    public static long SamplesToMs(long samples) =>
        samples <= 0L ? 0L : (long)Math.Round(samples * 1000.0 / SampleRate, MidpointRounding.AwayFromZero);

    /// <summary>判定说话人回放游标与回合墙钟之差是否触发 part 重锚（落后 &gt; 100 ms 或超前 &gt; 1000 ms）。</summary>
    public static bool ShouldReanchor(double cursorMs, double wallMs) =>
        (wallMs - cursorMs) > DriftBehindReanchorMs || (cursorMs - wallMs) > DriftAheadReanchorMs;

    /// <summary>
    /// 收到说话人一帧已成功入队的音频（主线程调用）。
    /// 无打开段、样本不连续或距上帧结束超过 800 ms 时开启新段；
    /// 频道切换或每 1000 ms 快照重评变化时切段并延续游标（超漂移阈值则重锚）；
    /// 段内按 100 ms 落后 / 1000 ms 超前规则维护 wall-clock 放置锚点 parts。
    /// </summary>
    public void OnFrame(
        uint netId,
        int playerId,
        string? nickname,
        string? userid,
        string? channelCode,
        double nowMs,
        long sampleOffset,
        int sampleCount,
        Func<SpeakerSnapshot?>? snapshotProvider,
        string? trackId = null)
    {
        if (sampleCount <= 0)
            return;

        double clampedNow = nowMs < 0.0 || double.IsNaN(nowMs) || double.IsInfinity(nowMs) ? 0.0 : nowMs;
        long clampedOffset = sampleOffset < 0L ? 0L : sampleOffset;
        double frameMs = sampleCount * 1000.0 / SampleRate;
        string cleanNick = CleanField(nickname);
        string cleanUser = CleanField(userid);
        string cleanChannel = CleanField(channelCode);
        string resolvedTrackId = !string.IsNullOrEmpty(trackId) && RecordingFiles.IsValidTrackId(trackId)
            ? trackId!
            : RecordingFiles.FormatTrackId(playerId, netId);

        if (!_open.TryGetValue(netId, out OpenSegment? cur))
        {
            OpenNew(
                netId, playerId, resolvedTrackId, cleanNick, cleanUser, cleanChannel,
                RoundMs(clampedNow), clampedNow + frameMs, clampedOffset, sampleCount,
                EvalSnapshotId(snapshotProvider), clampedNow);
            return;
        }

        // 防御：音轨切换或样本偏移不连续时必须收尾旧段再开新段，保证段内样本严格连续
        if (!string.Equals(cur.TrackId, resolvedTrackId, StringComparison.Ordinal) ||
            clampedOffset != cur.SampleOffset + cur.SampleCount)
        {
            FinalizeSegment(cur);
            _open.Remove(netId);
            OpenNew(
                netId, playerId, resolvedTrackId, cleanNick, cleanUser, cleanChannel,
                RoundMs(clampedNow), clampedNow + frameMs, clampedOffset, sampleCount,
                EvalSnapshotId(snapshotProvider), clampedNow);
            return;
        }

        // 距上一帧结束超过 800 ms：先收尾旧段，再按当前墙钟开新段
        if (clampedNow - cur.LastPacketEndMs > BurstGapMs)
        {
            FinalizeSegment(cur);
            _open.Remove(netId);
            OpenNew(
                netId, playerId, resolvedTrackId, cleanNick, cleanUser, cleanChannel,
                RoundMs(clampedNow), clampedNow + frameMs, clampedOffset, sampleCount,
                EvalSnapshotId(snapshotProvider), clampedNow);
            return;
        }

        // 同一突发内频道切换：收尾旧段并开新段（仍遵守 1000 ms 快照重评节流；未超漂移阈值则无缝衔接游标）
        if (!string.Equals(cur.ChannelCode, cleanChannel, StringComparison.Ordinal))
        {
            double prevCursorMs = cur.CurrentCursorMs;
            FinalizeSegment(cur);
            _open.Remove(netId);

            string? nextSnapId = cur.SnapshotId;
            double nextEvalMs = cur.LastSnapshotEvalMs;
            if (clampedNow - cur.LastSnapshotEvalMs >= SnapshotIntervalMs)
            {
                nextSnapId = EvalSnapshotId(snapshotProvider);
                nextEvalMs = clampedNow;
            }

            long nextStartMs = ComputeContinuationStartMs(prevCursorMs, clampedNow);
            OpenNew(
                netId, playerId, resolvedTrackId, cleanNick, cleanUser, cleanChannel,
                nextStartMs, clampedNow + frameMs, clampedOffset, sampleCount,
                nextSnapId, nextEvalMs);
            return;
        }

        // 持续讲话：每 1000 ms 最多重评一次快照；不同则切段并开新段（未超漂移阈值则无缝衔接游标）
        if (clampedNow - cur.LastSnapshotEvalMs >= SnapshotIntervalMs)
        {
            string? newSnapId = EvalSnapshotId(snapshotProvider);
            cur.LastSnapshotEvalMs = clampedNow;
            if (!string.Equals(newSnapId, cur.SnapshotId, StringComparison.Ordinal))
            {
                double prevCursorMs = cur.CurrentCursorMs;
                FinalizeSegment(cur);
                _open.Remove(netId);

                long nextStartMs = ComputeContinuationStartMs(prevCursorMs, clampedNow);
                OpenNew(
                    netId, playerId, resolvedTrackId, cleanNick, cleanUser, cleanChannel,
                    nextStartMs, clampedNow + frameMs, clampedOffset, sampleCount,
                    newSnapId, clampedNow);
                return;
            }
        }

        cur.PlayerId = playerId;
        if (cleanNick.Length > 0) cur.Nickname = cleanNick;
        if (cleanUser.Length > 0) cur.UserId = cleanUser;

        // 墙钟对齐放置锚点：回放游标漂移超出阈值（落后 > 100 ms 或超前 > 1000 ms）时开启新 part
        double cursorMs = cur.CurrentCursorMs;
        if (ShouldReanchor(cursorMs, clampedNow))
        {
            cur.Parts.Add(new PartRecord
            {
                StartMs = RoundMs(clampedNow),
                SampleOffset = clampedOffset,
                SampleCount = sampleCount,
            });
        }
        else
        {
            cur.Parts[cur.Parts.Count - 1].SampleCount += sampleCount;
        }

        cur.SampleCount += sampleCount;
        double candidateEnd = clampedNow + frameMs;
        if (candidateEnd > cur.LastPacketEndMs)
            cur.LastPacketEndMs = candidateEnd;
    }

    /// <summary>说话人静默超时或离开：关闭其打开段。</summary>
    public void OnSpeakerGone(uint netId, double nowMs)
    {
        if (_open.TryGetValue(netId, out OpenSegment? cur))
        {
            FinalizeSegment(cur);
            _open.Remove(netId);
        }
    }

    /// <summary>回合结束：关闭全部仍在打开的讲话段。</summary>
    public void CloseAll(double nowMs)
    {
        if (_open.Count == 0)
            return;
        foreach (OpenSegment cur in _open.Values)
            FinalizeSegment(cur);
        _open.Clear();
    }

    /// <summary>
    /// 序列化为 speakers.json v2（layout = player_tracks，started_at 为 ISO-8601 UTC，round_wall_ms 时间基准）。
    /// 若调用方未传入 finalized tracks（例如纯内存单测），将从已记录分段自动推导音轨元信息。
    /// </summary>
    public JObject ToJObject(
        long durationMs,
        int roundNumber,
        DateTime roundStart,
        IReadOnlyList<SpeakerTrackMeta>? finalizedTracks = null,
        string? roundBase = null)
    {
        long safeDuration = Math.Max(0L, durationMs);
        string startedAtUtc = FormatIso8601Utc(roundStart);

        var snapshotsObj = new JObject();
        for (int i = 0; i < _snapshotsOrdered.Count; i++)
        {
            var entry = _snapshotsOrdered[i];
            snapshotsObj[entry.Id] = entry.Snapshot.ToJObject();
        }

        // 先按 start_ms、再按 player_id、再按 sequence 排序（允许不同说话人重叠）
        var orderedSegments = _segments
            .OrderBy(s => s.StartMs)
            .ThenBy(s => s.PlayerId)
            .ThenBy(s => s.Sequence)
            .ToList();

        long maxAudioEndMs = 0L;
        var segmentsArr = new JArray();
        var participantMap = new Dictionary<string, ParticipantAccumulator>(StringComparer.Ordinal);

        foreach (ClosedSegment seg in orderedSegments)
        {
            if (seg.EndMs > maxAudioEndMs)
                maxAudioEndMs = seg.EndMs;

            var partsArr = new JArray();
            for (int i = 0; i < seg.Parts.Count; i++)
            {
                PartRecord p = seg.Parts[i];
                partsArr.Add(new JObject
                {
                    ["start_ms"] = p.StartMs,
                    ["sample_offset"] = p.SampleOffset,
                    ["sample_count"] = p.SampleCount,
                });
            }

            long byteOffset = WavDataOffset + seg.SampleOffset * BytesPerSample;
            long byteLength = seg.SampleCount * BytesPerSample;

            segmentsArr.Add(new JObject
            {
                ["start_ms"] = seg.StartMs,
                ["end_ms"] = seg.EndMs,
                ["player_id"] = seg.PlayerId,
                ["nickname"] = seg.Nickname,
                ["userid"] = seg.UserId,
                ["track_id"] = seg.TrackId,
                ["channel_code"] = seg.ChannelCode,
                ["snapshot_id"] = seg.SnapshotId != null ? (JToken)new JValue(seg.SnapshotId) : JValue.CreateNull(),
                ["sample_offset"] = seg.SampleOffset,
                ["sample_count"] = seg.SampleCount,
                ["byte_offset"] = byteOffset,
                ["byte_length"] = byteLength,
                ["parts"] = partsArr,
            });

            if (!participantMap.TryGetValue(seg.TrackId, out ParticipantAccumulator? acc))
            {
                acc = new ParticipantAccumulator
                {
                    PlayerId = seg.PlayerId,
                    UserId = seg.UserId,
                    Nickname = seg.Nickname,
                    TrackId = seg.TrackId,
                };
                participantMap[seg.TrackId] = acc;
            }
            else
            {
                if (seg.Nickname.Length > 0) acc.Nickname = seg.Nickname;
                if (seg.UserId.Length > 0) acc.UserId = seg.UserId;
                if (seg.PlayerId > 0) acc.PlayerId = seg.PlayerId;
            }

            acc.Segments++;
            acc.SpeakingMs += SamplesToMs(seg.SampleCount);
            long sampleEnd = seg.SampleOffset + seg.SampleCount;
            if (sampleEnd > acc.MaxSampleEnd)
                acc.MaxSampleEnd = sampleEnd;
        }

        if (maxAudioEndMs > safeDuration)
            safeDuration = maxAudioEndMs;

        var tracksArr = new JArray();
        if (finalizedTracks != null)
        {
            foreach (SpeakerTrackMeta track in finalizedTracks
                         .OrderBy(t => t.PlayerId)
                         .ThenBy(t => t.TrackId, StringComparer.Ordinal))
            {
                tracksArr.Add(track.ToJObject());
            }
        }
        else
        {
            foreach (ParticipantAccumulator acc in participantMap.Values
                         .OrderBy(p => p.PlayerId)
                         .ThenBy(p => p.TrackId, StringComparer.Ordinal))
            {
                string fileName = !string.IsNullOrEmpty(roundBase)
                    ? RecordingFiles.TrackFileName(roundBase!, acc.TrackId)
                    : "player_" + acc.TrackId + RecordingFiles.WavSuffix;
                var synthesized = new SpeakerTrackMeta(
                    acc.TrackId,
                    acc.PlayerId,
                    acc.UserId,
                    acc.Nickname,
                    fileName,
                    acc.MaxSampleEnd,
                    WavDataOffset + acc.MaxSampleEnd * BytesPerSample,
                    "");
                tracksArr.Add(synthesized.ToJObject());
            }
        }

        var participantsArr = new JArray();
        foreach (ParticipantAccumulator acc in participantMap.Values
                     .OrderBy(p => p.PlayerId)
                     .ThenBy(p => p.TrackId, StringComparer.Ordinal))
        {
            participantsArr.Add(new JObject
            {
                ["player_id"] = acc.PlayerId,
                ["userid"] = acc.UserId,
                ["nickname"] = acc.Nickname,
                ["track_id"] = acc.TrackId,
                ["segments"] = acc.Segments,
                ["speaking_ms"] = acc.SpeakingMs,
            });
        }

        var audioObj = new JObject
        {
            ["sample_rate"] = SampleRate,
            ["channels"] = Channels,
            ["bits_per_sample"] = BitsPerSample,
            ["format"] = AudioFormatName,
            ["data_offset"] = WavDataOffset,
        };

        return new JObject
        {
            ["version"] = FormatVersion,
            ["layout"] = LayoutName,
            ["round_number"] = roundNumber,
            ["started_at"] = startedAtUtc,
            ["timebase"] = TimebaseName,
            ["duration_ms"] = safeDuration,
            ["audio"] = audioObj,
            ["tracks"] = tracksArr,
            ["snapshots"] = snapshotsObj,
            ["segments"] = segmentsArr,
            ["participants"] = participantsArr,
        };
    }

    private void OpenNew(
        uint netId,
        int playerId,
        string trackId,
        string cleanNick,
        string cleanUser,
        string cleanChannel,
        long startMs,
        double lastPacketEndMs,
        long sampleOffset,
        int sampleCount,
        string? snapshotId,
        double lastEvalMs)
    {
        var seg = new OpenSegment
        {
            StartMs = startMs,
            LastPacketEndMs = lastPacketEndMs,
            PlayerId = playerId,
            TrackId = trackId,
            Nickname = cleanNick,
            UserId = cleanUser,
            ChannelCode = cleanChannel,
            SnapshotId = snapshotId,
            LastSnapshotEvalMs = lastEvalMs,
            SampleOffset = sampleOffset,
            SampleCount = sampleCount,
        };
        seg.Parts.Add(new PartRecord
        {
            StartMs = startMs,
            SampleOffset = sampleOffset,
            SampleCount = sampleCount,
        });
        _open[netId] = seg;
    }

    private void FinalizeSegment(OpenSegment seg)
    {
        long endMs = seg.StartMs;
        if (seg.Parts.Count == 1)
        {
            endMs = seg.StartMs + SamplesToMs(seg.SampleCount);
        }
        else
        {
            for (int i = 0; i < seg.Parts.Count; i++)
            {
                long partEnd = seg.Parts[i].EndMsRounded;
                if (partEnd > endMs)
                    endMs = partEnd;
            }
        }

        _segments.Add(new ClosedSegment
        {
            StartMs = seg.StartMs,
            EndMs = Math.Max(seg.StartMs, endMs),
            PlayerId = seg.PlayerId,
            TrackId = seg.TrackId,
            Nickname = seg.Nickname,
            UserId = seg.UserId,
            ChannelCode = seg.ChannelCode,
            SnapshotId = seg.SnapshotId,
            SampleOffset = seg.SampleOffset,
            SampleCount = seg.SampleCount,
            Parts = new List<PartRecord>(seg.Parts),
            Sequence = _segments.Count,
        });
    }

    private string? EvalSnapshotId(Func<SpeakerSnapshot?>? snapshotProvider)
    {
        if (snapshotProvider == null)
            return null;

        SpeakerSnapshot? snap;
        try { snap = snapshotProvider(); }
        catch { return null; }

        if (snap == null)
            return null;

        if (_snapshotToId.TryGetValue(snap, out string? existingId))
            return existingId;

        string id = "s" + (_snapshotsOrdered.Count + 1).ToString(CultureInfo.InvariantCulture);
        _snapshotToId[snap] = id;
        _snapshotsOrdered.Add((id, snap));
        return id;
    }

    private static long ComputeContinuationStartMs(double prevCursorMs, double wallMs) =>
        ShouldReanchor(prevCursorMs, wallMs) ? RoundMs(wallMs) : RoundMs(prevCursorMs);

    private static long RoundMs(double ms) =>
        Math.Max(0L, (long)Math.Round(ms, MidpointRounding.AwayFromZero));

    public static string FormatIso8601Utc(DateTime dt)
    {
        DateTime utc;
        if (dt.Kind == DateTimeKind.Utc)
            utc = dt;
        else if (dt.Kind == DateTimeKind.Local)
            utc = dt.ToUniversalTime();
        else
            utc = DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        return utc.ToString("o", CultureInfo.InvariantCulture);
    }
}
