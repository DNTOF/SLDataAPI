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

/// <summary>
/// 说话人分段与状态快照 sidecar 构筑器（纯逻辑，仅依赖 BCL + Newtonsoft，主线程独占调用，可供单元测试直接链接）。
///
/// 时间基准为回合内单调墙钟毫秒（round_wall_ms）。
/// 每位说话人（netId）在静默间隔超过 800 ms 时开启新分段；分段开启期间每 1000 ms 最多重评一次快照，
/// 若快照变化则在当前时刻切段并开启新段。完全等价的快照复用同一个快照 id（s1, s2, ...）。
/// </summary>
public sealed class SpeakerTimelineBuilder
{
    public const int FormatVersion = 1;
    public const string TimebaseName = "round_wall_ms";
    public const double BurstGapMs = 800.0;
    public const double SnapshotIntervalMs = 1000.0;

    private readonly Dictionary<uint, OpenSegment> _open = new Dictionary<uint, OpenSegment>();
    private readonly List<ClosedSegment> _segments = new List<ClosedSegment>();
    private readonly Dictionary<SpeakerSnapshot, string> _snapshotToId = new Dictionary<SpeakerSnapshot, string>();
    private readonly List<(string Id, SpeakerSnapshot Snapshot)> _snapshotsOrdered = new List<(string, SpeakerSnapshot)>();

    private sealed class OpenSegment
    {
        public double StartMs;
        public double EndMs;
        public int PlayerId;
        public string Nickname = "";
        public string UserId = "";
        public string ChannelCode = "";
        public string? SnapshotId;
        public double LastSnapshotEvalMs;
    }

    private sealed class ClosedSegment
    {
        public double StartMs;
        public double EndMs;
        public int PlayerId;
        public string Nickname = "";
        public string UserId = "";
        public string ChannelCode = "";
        public string? SnapshotId;
        public int Sequence;
    }

    private sealed class ParticipantAccumulator
    {
        public int PlayerId;
        public string UserId = "";
        public string Nickname = "";
        public int Segments;
        public long SpeakingMs;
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

    /// <summary>
    /// 收到说话人一帧音频（主线程调用）。
    /// 无打开段或距上帧结束超过 800 ms 时开启新段；段内每 1000 ms 最多重评一次快照，变化则于 nowMs 切段。
    /// </summary>
    public void OnFrame(
        uint netId,
        int playerId,
        string? nickname,
        string? userid,
        string? channelCode,
        double nowMs,
        double frameMs,
        Func<SpeakerSnapshot?>? snapshotProvider)
    {
        double clampedNow = nowMs < 0.0 || double.IsNaN(nowMs) || double.IsInfinity(nowMs) ? 0.0 : nowMs;
        double clampedFrame = frameMs < 0.0 || double.IsNaN(frameMs) || double.IsInfinity(frameMs) ? 0.0 : frameMs;
        string cleanNick = CleanField(nickname);
        string cleanUser = CleanField(userid);
        string cleanChannel = CleanField(channelCode);

        if (!_open.TryGetValue(netId, out OpenSegment? cur))
        {
            OpenNew(netId, playerId, cleanNick, cleanUser, cleanChannel, clampedNow, clampedFrame,
                EvalSnapshotId(snapshotProvider), clampedNow);
            return;
        }

        // 距上一帧结束超过 800 ms：先以原段末（last frame time + frameMs）收尾旧段，再开新段
        if (clampedNow - cur.EndMs > BurstGapMs)
        {
            FinalizeSegment(cur, cur.EndMs);
            _open.Remove(netId);
            OpenNew(netId, playerId, cleanNick, cleanUser, cleanChannel, clampedNow, clampedFrame,
                EvalSnapshotId(snapshotProvider), clampedNow);
            return;
        }

        // 同一突发内频道切换：收尾旧段并开新段（仍遵守 1000 ms 快照重评节流）
        if (!string.Equals(cur.ChannelCode, cleanChannel, StringComparison.Ordinal))
        {
            double splitEnd = Math.Max(cur.StartMs, Math.Min(cur.EndMs, clampedNow));
            FinalizeSegment(cur, splitEnd);
            _open.Remove(netId);

            string? nextSnapId = cur.SnapshotId;
            double nextEvalMs = cur.LastSnapshotEvalMs;
            if (clampedNow - cur.LastSnapshotEvalMs >= SnapshotIntervalMs)
            {
                nextSnapId = EvalSnapshotId(snapshotProvider);
                nextEvalMs = clampedNow;
            }

            OpenNew(netId, playerId, cleanNick, cleanUser, cleanChannel, clampedNow, clampedFrame,
                nextSnapId, nextEvalMs);
            return;
        }

        // 持续讲话：每 1000 ms 最多重评一次快照；不同则在 nowMs 切段并开新段
        if (clampedNow - cur.LastSnapshotEvalMs >= SnapshotIntervalMs)
        {
            string? newSnapId = EvalSnapshotId(snapshotProvider);
            cur.LastSnapshotEvalMs = clampedNow;
            if (!string.Equals(newSnapId, cur.SnapshotId, StringComparison.Ordinal))
            {
                double splitEnd = Math.Max(cur.StartMs, clampedNow);
                FinalizeSegment(cur, splitEnd);
                _open.Remove(netId);
                OpenNew(netId, playerId, cleanNick, cleanUser, cleanChannel, clampedNow, clampedFrame,
                    newSnapId, clampedNow);
                return;
            }
        }

        cur.PlayerId = playerId;
        if (cleanNick.Length > 0) cur.Nickname = cleanNick;
        if (cleanUser.Length > 0) cur.UserId = cleanUser;
        double candidateEnd = clampedNow + clampedFrame;
        if (candidateEnd > cur.EndMs)
            cur.EndMs = candidateEnd;
    }

    /// <summary>说话人静默超时或离开：关闭其打开段（段末 = 最后一帧时间 + frameMs）。</summary>
    public void OnSpeakerGone(uint netId, double nowMs)
    {
        if (_open.TryGetValue(netId, out OpenSegment? cur))
        {
            FinalizeSegment(cur, cur.EndMs);
            _open.Remove(netId);
        }
    }

    /// <summary>回合结束：关闭全部仍在打开的讲话段。</summary>
    public void CloseAll(double nowMs)
    {
        if (_open.Count == 0)
            return;
        foreach (OpenSegment cur in _open.Values)
            FinalizeSegment(cur, cur.EndMs);
        _open.Clear();
    }

    /// <summary>
    /// 序列化为 sidecar JSON（version 1，round_wall_ms 时间基准）。
    /// 当 previewFileName 为空或 sampleRate &lt;= 0 时，preview 字段输出 null。
    /// </summary>
    public JObject ToJObject(
        int sampleRate,
        long durationMs,
        int roundNumber,
        DateTime roundStartLocal,
        string? previewFileName = null)
    {
        long safeDuration = Math.Max(0L, durationMs);
        string startedAt = FormatIso8601WithOffset(roundStartLocal);

        JToken previewToken;
        string cleanPreviewFile = CleanField(previewFileName);
        if (sampleRate > 0 && cleanPreviewFile.Length > 0)
        {
            previewToken = new JObject
            {
                ["file"] = cleanPreviewFile,
                ["format"] = "wav",
                ["sample_rate"] = sampleRate,
                ["channels"] = 1,
            };
        }
        else
        {
            previewToken = JValue.CreateNull();
        }

        var snapshotsObj = new JObject();
        for (int i = 0; i < _snapshotsOrdered.Count; i++)
        {
            var entry = _snapshotsOrdered[i];
            snapshotsObj[entry.Id] = entry.Snapshot.ToJObject();
        }

        // 先按 start_ms、再按 player_id 排序（允许重叠）
        var roundedSegments = _segments
            .Select(seg =>
            {
                long start = Math.Max(0L, (long)Math.Round(seg.StartMs, MidpointRounding.AwayFromZero));
                long end = Math.Max(start, (long)Math.Round(seg.EndMs, MidpointRounding.AwayFromZero));
                return new
                {
                    StartMs = start,
                    EndMs = end,
                    seg.PlayerId,
                    seg.Nickname,
                    seg.UserId,
                    seg.ChannelCode,
                    seg.SnapshotId,
                    seg.Sequence,
                };
            })
            .OrderBy(s => s.StartMs)
            .ThenBy(s => s.PlayerId)
            .ThenBy(s => s.Sequence)
            .ToList();

        var segmentsArr = new JArray();
        var participantMap = new Dictionary<(int PlayerId, string UserId), ParticipantAccumulator>();

        foreach (var seg in roundedSegments)
        {
            segmentsArr.Add(new JObject
            {
                ["start_ms"] = seg.StartMs,
                ["end_ms"] = seg.EndMs,
                ["player_id"] = seg.PlayerId,
                ["nickname"] = seg.Nickname,
                ["userid"] = seg.UserId,
                ["channel_code"] = seg.ChannelCode,
                ["snapshot_id"] = seg.SnapshotId != null ? (JToken)new JValue(seg.SnapshotId) : JValue.CreateNull(),
            });

            var key = (seg.PlayerId, seg.UserId);
            if (!participantMap.TryGetValue(key, out ParticipantAccumulator? acc))
            {
                acc = new ParticipantAccumulator
                {
                    PlayerId = seg.PlayerId,
                    UserId = seg.UserId,
                    Nickname = seg.Nickname,
                };
                participantMap[key] = acc;
            }
            else if (seg.Nickname.Length > 0)
            {
                acc.Nickname = seg.Nickname;
            }

            acc.Segments++;
            acc.SpeakingMs += Math.Max(0L, seg.EndMs - seg.StartMs);
        }

        var participantsArr = new JArray();
        foreach (ParticipantAccumulator acc in participantMap.Values
                     .OrderBy(p => p.PlayerId)
                     .ThenBy(p => p.UserId, StringComparer.Ordinal))
        {
            participantsArr.Add(new JObject
            {
                ["player_id"] = acc.PlayerId,
                ["userid"] = acc.UserId,
                ["nickname"] = acc.Nickname,
                ["segments"] = acc.Segments,
                ["speaking_ms"] = acc.SpeakingMs,
            });
        }

        return new JObject
        {
            ["version"] = FormatVersion,
            ["round_number"] = roundNumber,
            ["started_at"] = startedAt,
            ["timebase"] = TimebaseName,
            ["duration_ms"] = safeDuration,
            ["preview"] = previewToken,
            ["snapshots"] = snapshotsObj,
            ["segments"] = segmentsArr,
            ["participants"] = participantsArr,
        };
    }

    private void OpenNew(
        uint netId,
        int playerId,
        string cleanNick,
        string cleanUser,
        string cleanChannel,
        double startMs,
        double frameMs,
        string? snapshotId,
        double lastEvalMs)
    {
        _open[netId] = new OpenSegment
        {
            StartMs = startMs,
            EndMs = startMs + frameMs,
            PlayerId = playerId,
            Nickname = cleanNick,
            UserId = cleanUser,
            ChannelCode = cleanChannel,
            SnapshotId = snapshotId,
            LastSnapshotEvalMs = lastEvalMs,
        };
    }

    private void FinalizeSegment(OpenSegment seg, double endMs)
    {
        double clampedEnd = Math.Max(seg.StartMs, endMs);
        _segments.Add(new ClosedSegment
        {
            StartMs = seg.StartMs,
            EndMs = clampedEnd,
            PlayerId = seg.PlayerId,
            Nickname = seg.Nickname,
            UserId = seg.UserId,
            ChannelCode = seg.ChannelCode,
            SnapshotId = seg.SnapshotId,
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

    private static string FormatIso8601WithOffset(DateTime dt)
    {
        DateTimeOffset dto;
        if (dt.Kind == DateTimeKind.Utc)
        {
            dto = new DateTimeOffset(dt, TimeSpan.Zero);
        }
        else
        {
            try { dto = new DateTimeOffset(dt); }
            catch (ArgumentOutOfRangeException) { dto = new DateTimeOffset(dt, TimeSpan.Zero); }
        }
        return dto.ToString("o", CultureInfo.InvariantCulture);
    }
}
