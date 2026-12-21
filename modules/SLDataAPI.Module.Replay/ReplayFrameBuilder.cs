// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Replay;

/// <summary>单个房间在回放网格查找表中的条目（来自 <c>MapLayoutService.ExportRooms()</c>）。</summary>
public readonly struct ReplayRoomEntry
{
    public string Name { get; }
    public string Zone { get; }
    public int Gx { get; }
    public int Gz { get; }
    public double X { get; }
    public double Z { get; }
    public bool HasGrid { get; }

    public ReplayRoomEntry(
        string? name,
        string? zone,
        int gx,
        int gz,
        double x = 0.0,
        double z = 0.0,
        bool? hasGrid = null)
    {
        Name = ReplayFrameBuilder.CleanField(name).Trim();
        Zone = ReplayFrameBuilder.CleanField(zone).Trim();
        Gx = gx;
        Gz = gz;
        X = double.IsNaN(x) || double.IsInfinity(x) ? 0.0 : x;
        Z = double.IsNaN(z) || double.IsInfinity(z) ? 0.0 : z;
        HasGrid = hasGrid ?? !(string.Equals(Zone, "Surface", StringComparison.OrdinalIgnoreCase) && gx == 0 && gz == 0);
    }
}

/// <summary>
/// 房间 (zone, name) → (gx, gz) 查找表（纯逻辑，不可变，线程安全）。
/// 若同一区域存在多个同名走廊/房间，按玩家世界坐标 (x, z) 选择最近房间；地表无网格或玩家不在房间时返回 (null, null)。
/// </summary>
public sealed class ReplayRoomLookup
{
    public static ReplayRoomLookup Empty { get; } = new ReplayRoomLookup(Array.Empty<ReplayRoomEntry>());

    private readonly Dictionary<string, List<ReplayRoomEntry>> _byZoneAndName;
    private readonly Dictionary<string, List<ReplayRoomEntry>> _byNameOnly;

    public int GridRoomCount { get; }

    private ReplayRoomLookup(IEnumerable<ReplayRoomEntry> entries)
    {
        _byZoneAndName = new Dictionary<string, List<ReplayRoomEntry>>(StringComparer.OrdinalIgnoreCase);
        _byNameOnly = new Dictionary<string, List<ReplayRoomEntry>>(StringComparer.OrdinalIgnoreCase);

        int count = 0;
        foreach (ReplayRoomEntry entry in entries)
        {
            if (!entry.HasGrid || entry.Name.Length == 0)
                continue;

            count++;
            if (entry.Zone.Length > 0)
            {
                string key = MakeZoneNameKey(entry.Zone, entry.Name);
                if (!_byZoneAndName.TryGetValue(key, out List<ReplayRoomEntry>? znList))
                {
                    znList = new List<ReplayRoomEntry>();
                    _byZoneAndName[key] = znList;
                }
                znList.Add(entry);
            }

            if (!_byNameOnly.TryGetValue(entry.Name, out List<ReplayRoomEntry>? nList))
            {
                nList = new List<ReplayRoomEntry>();
                _byNameOnly[entry.Name] = nList;
            }
            nList.Add(entry);
        }

        GridRoomCount = count;
    }

    public static ReplayRoomLookup FromEntries(IEnumerable<ReplayRoomEntry>? entries)
    {
        if (entries == null)
            return Empty;
        return new ReplayRoomLookup(entries);
    }

    /// <summary>从 <c>MapLayoutService.ExportRooms()</c> 返回的房间列表构建查找表。</summary>
    public static ReplayRoomLookup FromExportedRooms(IEnumerable<object>? exportedRooms)
    {
        if (exportedRooms == null)
            return Empty;

        var list = new List<ReplayRoomEntry>();
        foreach (object? item in exportedRooms)
        {
            if (item == null) continue;
            try
            {
                JObject obj = item as JObject ?? JObject.FromObject(item);
                string name = obj["name"]?.Type == JTokenType.String ? obj["name"]!.Value<string>() ?? "" : "";
                string zone = obj["zone"]?.Type == JTokenType.String ? obj["zone"]!.Value<string>() ?? "" : "";
                int gx = obj["gx"]?.Value<int?>() ?? 0;
                int gz = obj["gz"]?.Value<int?>() ?? 0;
                double x = obj["x"]?.Value<double?>() ?? 0.0;
                double z = obj["z"]?.Value<double?>() ?? 0.0;
                bool? hasGrid = obj["has_grid"]?.Type == JTokenType.Boolean ? obj["has_grid"]!.Value<bool>() : (bool?)null;
                list.Add(new ReplayRoomEntry(name, zone, gx, gz, x, z, hasGrid));
            }
            catch
            {
                /* 忽略单个畸形房间项 */
            }
        }
        return new ReplayRoomLookup(list);
    }

    /// <summary>根据玩家当前区域、房间代码、世界坐标与可选游戏对象名查找房间网格坐标。</summary>
    public (int? Gx, int? Gz) Resolve(
        string? zoneCode,
        string? roomCode,
        double x,
        double z,
        string? roomObjectName = null)
    {
        if (GridRoomCount == 0)
            return (null, null);

        string cleanZone = ReplayFrameBuilder.CleanField(zoneCode).Trim();
        string cleanRoom = ReplayFrameBuilder.CleanField(roomCode).Trim();
        string cleanObjName = ReplayFrameBuilder.CleanField(roomObjectName).Trim();

        bool hasKnownZone = cleanZone.Length > 0 &&
                            !string.Equals(cleanZone, ReplayFrameBuilder.UnknownCode, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(cleanZone, "None", StringComparison.OrdinalIgnoreCase);

        bool hasRoomCode = cleanRoom.Length > 0 &&
                           !string.Equals(cleanRoom, ReplayFrameBuilder.UnknownCode, StringComparison.OrdinalIgnoreCase) &&
                           !string.Equals(cleanRoom, "None", StringComparison.OrdinalIgnoreCase);

        if (!hasRoomCode && cleanObjName.Length == 0)
            return (null, null);

        // 对 Unnamed 房间优先尝试游戏对象名（MapLayoutService.ExportRooms 将 Unnamed 替换为了 gameObject.name）
        string? firstCandidate;
        string? secondCandidate;
        if (string.Equals(cleanRoom, "Unnamed", StringComparison.OrdinalIgnoreCase) && cleanObjName.Length > 0)
        {
            firstCandidate = cleanObjName;
            secondCandidate = cleanRoom;
        }
        else
        {
            firstCandidate = hasRoomCode ? cleanRoom : cleanObjName;
            secondCandidate = hasRoomCode && cleanObjName.Length > 0 && !string.Equals(cleanObjName, cleanRoom, StringComparison.OrdinalIgnoreCase)
                ? cleanObjName
                : null;
        }

        if (hasKnownZone)
        {
            if (TryLookupZoneName(cleanZone, firstCandidate, x, z, out int gx, out int gz))
                return (gx, gz);
            if (secondCandidate != null && TryLookupZoneName(cleanZone, secondCandidate, x, z, out gx, out gz))
                return (gx, gz);
            return (null, null);
        }

        if (TryLookupNameOnly(firstCandidate, x, z, out int nx, out int nz))
            return (nx, nz);
        if (secondCandidate != null && TryLookupNameOnly(secondCandidate, x, z, out nx, out nz))
            return (nx, nz);
        return (null, null);
    }

    private bool TryLookupZoneName(string zone, string? name, double x, double z, out int gx, out int gz)
    {
        gx = 0;
        gz = 0;
        if (string.IsNullOrEmpty(name))
            return false;

        if (!_byZoneAndName.TryGetValue(MakeZoneNameKey(zone, name!), out List<ReplayRoomEntry>? matches) || matches.Count == 0)
            return false;

        ReplayRoomEntry chosen = PickClosest(matches, x, z);
        gx = chosen.Gx;
        gz = chosen.Gz;
        return true;
    }

    private bool TryLookupNameOnly(string? name, double x, double z, out int gx, out int gz)
    {
        gx = 0;
        gz = 0;
        if (string.IsNullOrEmpty(name))
            return false;

        if (!_byNameOnly.TryGetValue(name!, out List<ReplayRoomEntry>? matches) || matches.Count == 0)
            return false;

        ReplayRoomEntry chosen = PickClosest(matches, x, z);
        gx = chosen.Gx;
        gz = chosen.Gz;
        return true;
    }

    private static ReplayRoomEntry PickClosest(List<ReplayRoomEntry> matches, double x, double z)
    {
        if (matches.Count == 1)
            return matches[0];

        ReplayRoomEntry best = matches[0];
        double bestDistSq = DistSq(best.X, best.Z, x, z);
        for (int i = 1; i < matches.Count; i++)
        {
            ReplayRoomEntry c = matches[i];
            double d = DistSq(c.X, c.Z, x, z);
            if (d < bestDistSq ||
                (d == bestDistSq && (c.Gx < best.Gx || (c.Gx == best.Gx && c.Gz < best.Gz))))
            {
                best = c;
                bestDistSq = d;
            }
        }
        return best;
    }

    private static double DistSq(double ax, double az, double bx, double bz)
    {
        double dx = ax - bx;
        double dz = az - bz;
        return dx * dx + dz * dz;
    }

    private static string MakeZoneNameKey(string zone, string name) => zone + "\0" + name;
}

/// <summary>单帧采样的玩家原始状态（不可变值类型，主线程零格式化开销构建后入队）。</summary>
public readonly struct ReplayPlayerSample
{
    public int PlayerId { get; }
    public string UserId { get; }
    public string Nickname { get; }
    public string RoleCode { get; }
    public string TeamCode { get; }
    public string ZoneCode { get; }
    public string RoomCode { get; }
    public string? RoomObjectName { get; }
    public double X { get; }
    public double Z { get; }
    public double Yaw { get; }
    public bool Alive { get; }
    public bool IsNpc { get; }
    public bool IsVehicle { get; }
    public string? DisguiseRole { get; }

    public ReplayPlayerSample(
        int playerId,
        string? userId,
        string? nickname,
        string? roleCode,
        string? teamCode,
        string? zoneCode,
        string? roomCode,
        double x,
        double z,
        double yaw,
        bool alive,
        bool isNpc = false,
        string? roomObjectName = null,
        bool isVehicle = false,
        string? disguiseRole = null)
    {
        PlayerId = playerId;
        UserId = userId ?? "";
        Nickname = nickname ?? "";
        RoleCode = roleCode ?? "";
        TeamCode = teamCode ?? "";
        ZoneCode = zoneCode ?? "";
        RoomCode = roomCode ?? "";
        X = x;
        Z = z;
        Yaw = yaw;
        Alive = alive;
        IsNpc = isNpc;
        RoomObjectName = roomObjectName;
        IsVehicle = isVehicle;
        DisguiseRole = disguiseRole;
    }
}

/// <summary>本局回放出现过的玩家摘要（用于 <c>map.json</c> 的 <c>players</c> 数组）。</summary>
public sealed class ReplaySeenPlayer
{
    public int PlayerId { get; }
    public string UserId { get; }
    public string Nickname { get; }

    public ReplaySeenPlayer(int playerId, string userId, string nickname)
    {
        PlayerId = playerId;
        UserId = userId ?? "";
        Nickname = nickname ?? "";
    }
}

/// <summary>
/// 回合移动回放帧构筑器（纯逻辑，确定性，仅依赖 BCL + Newtonsoft，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 规则：
///   - 坐标规整：x / z 规整至 0.01 m；yaw 规整至 [0, 359] 整数度；zone_code / room_code 复用稳定枚举名（缺失回落 "unknown"）；
///   - 定期关键帧：首帧（t=0）及此后每 5000 ms 为全部在线玩家输出完整关键帧（"kf": true + role_code / team_code / userid / nickname / alive）；
///   - 关键帧之间增量帧：仅在相对上次已输出帧发生以下变化时输出：位移 &gt;= 0.05 m、朝向变化 &gt;= 5 度（跨 0/360 最短角）、房间 / 区域 / 网格变化；
///   - 强制单人关键帧：玩家首次出现、role_code / team_code / alive / userid / nickname / npc 变化时立即仅对该玩家输出 "kf": true；
///   - 离场事件：先前跟踪的玩家在本 tick 消失时输出 {"t_ms","player_id","event":"leave"} 并移除跟踪（若后续重连将立即触发关键帧）；
///   - NPC / 假人若作为普通玩家采集，附带 "npc": true。
/// </summary>
public sealed class ReplayFrameBuilder
{
    public const int FormatVersion = 1;
    public const string CoordSpace = "unity_world_xz";
    public const string Units = "meters";
    public const int TickMs = 200;
    public const int KeyframeIntervalMs = 5000;
    public const double MoveThresholdMeters = 0.05;
    public const long MoveThresholdCentimetersSquared = 25L;
    public const int YawThresholdDegrees = 5;
    public const string UnknownCode = "unknown";

    private readonly ReplayRoomLookup _roomLookup;
    private readonly int _keyframeIntervalMs;
    private readonly Dictionary<int, LastEmittedState> _active = new Dictionary<int, LastEmittedState>();
    private readonly Dictionary<int, SeenPlayerRecord> _seen = new Dictionary<int, SeenPlayerRecord>();

    private bool _hasGlobalKeyframe;
    private long _lastGlobalKeyframeMs;
    private long _emittedFrameCount;
    private long _maxTMs;

    private struct LastEmittedState
    {
        public string UserId;
        public string Nickname;
        public string RoleCode;
        public string TeamCode;
        public string ZoneCode;
        public string RoomCode;
        public int? Gx;
        public int? Gz;
        public long CmX;
        public long CmZ;
        public int Yaw;
        public bool Alive;
        public bool IsNpc;
        public bool IsVehicle;
        public string DisguiseRole;
    }

    private sealed class SeenPlayerRecord
    {
        public int PlayerId;
        public string UserId = "";
        public string Nickname = "";
    }

    public long EmittedFrameCount => _emittedFrameCount;
    public long MaxTMs => _maxTMs;
    public int SeenPlayerCount => _seen.Count;

    public ReplayFrameBuilder(ReplayRoomLookup? roomLookup = null, int keyframeIntervalMs = KeyframeIntervalMs)
    {
        _roomLookup = roomLookup ?? ReplayRoomLookup.Empty;
        _keyframeIntervalMs = keyframeIntervalMs > 0 ? keyframeIntervalMs : KeyframeIntervalMs;
    }

    /// <summary>清洗并规范化稳定代码（缺失或回退值统一输出 "unknown"）。</summary>
    public static string NormalizeCode(string? raw, bool treatNoneAsUnknown = false)
    {
        string clean = ReplayFrameBuilder.CleanField(raw).Trim();
        if (clean.Length == 0)
            return UnknownCode;
        if (treatNoneAsUnknown && string.Equals(clean, "None", StringComparison.OrdinalIgnoreCase))
            return UnknownCode;
        return clean;
    }

    /// <summary>将世界坐标（米）规整至 0.01 m 并消除 -0.0。</summary>
    public static double RoundCoordMeters(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return 0.0;
        double rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        return rounded == 0.0 ? 0.0 : rounded;
    }

    /// <summary>将已规整坐标转为整数厘米，消除 0.05 m 阈值比较的 IEEE-754 浮点误差，并防极端坐标整数溢出。</summary>
    public static long ToCentimeters(double roundedMeters)
    {
        if (double.IsNaN(roundedMeters) || double.IsInfinity(roundedMeters))
            return 0L;
        const double MaxSafeMeters = 1e13; // 1e15 cm，远离 long.MaxValue（~9.22e18）
        double clamped = Math.Max(-MaxSafeMeters, Math.Min(MaxSafeMeters, roundedMeters));
        return (long)Math.Round(clamped * 100.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>将水平朝向角规范化到 0..359 整数度（360 折返为 0）。</summary>
    public static int NormalizeYawDegrees(double rawYaw)
    {
        if (double.IsNaN(rawYaw) || double.IsInfinity(rawYaw))
            return 0;
        double norm = rawYaw % 360.0;
        if (norm < 0.0)
            norm += 360.0;
        int rounded = (int)Math.Round(norm, 0, MidpointRounding.AwayFromZero);
        rounded %= 360;
        if (rounded < 0)
            rounded += 360;
        return rounded;
    }

    /// <summary>计算两个水平角度间的最短夹角（0..180 度，正确跨越 0/360 边界）。</summary>
    public static int AngularDiffDegrees(int yawA, int yawB)
    {
        int diff = Math.Abs(yawA - yawB) % 360;
        return diff > 180 ? 360 - diff : diff;
    }

    /// <summary>水平位移是否达到或超过 0.05 m（5 cm 平方 = 25）；先做单轴阈值短路避免极端坐标差平方溢出。</summary>
    public static bool HasMovedEnough(long prevCmX, long prevCmZ, long cmX, long cmZ)
    {
        // 单轴差值 >= 5 cm 即必然满足平方和 >= 25；使用减法顺序先判断避免 unchecked 溢出
        long dx = prevCmX >= cmX ? (prevCmX - cmX) : (cmX - prevCmX);
        if (dx < 0 || dx >= 5L)
            return true;
        long dz = prevCmZ >= cmZ ? (prevCmZ - cmZ) : (cmZ - prevCmZ);
        if (dz < 0 || dz >= 5L)
            return true;
        return dx * dx + dz * dz >= MoveThresholdCentimetersSquared;
    }

    /// <summary>朝向变化是否达到或超过 5 度。</summary>
    public static bool HasYawChangedEnough(int prevYaw, int yaw) =>
        AngularDiffDegrees(prevYaw, yaw) >= YawThresholdDegrees;

    /// <summary>
    /// 处理单次 200 ms 采样，返回本 tick 应当写入 <c>frames.jsonl</c> 的紧凑 JSON 行列表（不含末尾换行）。
    /// 同 tick 内所有输出按 <c>player_id</c> 升序确定性排列。
    /// </summary>
    public IReadOnlyList<string> ProcessTick(long tMs, IReadOnlyList<ReplayPlayerSample>? players)
    {
        long safeT = tMs < 0L ? 0L : tMs;
        if (safeT > _maxTMs)
            _maxTMs = safeT;

        bool periodicKeyframe = !_hasGlobalKeyframe || (safeT - _lastGlobalKeyframeMs >= _keyframeIntervalMs);
        if (periodicKeyframe)
        {
            _hasGlobalKeyframe = true;
            _lastGlobalKeyframeMs = safeT;
        }

        // 去重并按 player_id 升序处理，保证确定性
        var currentById = new Dictionary<int, ReplayPlayerSample>();
        if (players != null)
        {
            for (int i = 0; i < players.Count; i++)
            {
                ReplayPlayerSample s = players[i];
                if (s.PlayerId <= 0)
                    continue;
                currentById[s.PlayerId] = s;
            }
        }

        var output = new List<(int PlayerId, string JsonLine)>();

        // 1. 离场检测：此前活跃但本 tick 缺席的玩家输出 leave 事件并移出活跃表
        if (_active.Count > 0)
        {
            List<int>? leftIds = null;
            foreach (int pid in _active.Keys)
            {
                if (!currentById.ContainsKey(pid))
                {
                    leftIds ??= new List<int>();
                    leftIds.Add(pid);
                }
            }

            if (leftIds != null)
            {
                for (int i = 0; i < leftIds.Count; i++)
                {
                    int pid = leftIds[i];
                    _active.Remove(pid);
                    var leaveObj = new JObject
                    {
                        ["t_ms"] = safeT,
                        ["player_id"] = pid,
                        ["event"] = "leave",
                    };
                    output.Add((pid, leaveObj.ToString(Formatting.None)));
                }
            }
        }

        // 2. 在线玩家关键帧 / 增量帧判定
        foreach (KeyValuePair<int, ReplayPlayerSample> kv in currentById)
        {
            int pid = kv.Key;
            ReplayPlayerSample sample = kv.Value;

            string userId = ReplayFrameBuilder.CleanField(sample.UserId);
            string nickname = ReplayFrameBuilder.CleanField(sample.Nickname);
            string roleCode = NormalizeCode(sample.RoleCode, treatNoneAsUnknown: false);
            string teamCode = NormalizeCode(sample.TeamCode, treatNoneAsUnknown: false);
            string zoneCode = NormalizeCode(sample.ZoneCode, treatNoneAsUnknown: true);
            string roomCode = NormalizeCode(sample.RoomCode, treatNoneAsUnknown: true);
            string disguiseRole = ReplayFrameBuilder.CleanField(sample.DisguiseRole).Trim();

            double x = RoundCoordMeters(sample.X);
            double z = RoundCoordMeters(sample.Z);
            long cmX = ToCentimeters(x);
            long cmZ = ToCentimeters(z);
            int yaw = NormalizeYawDegrees(sample.Yaw);

            var (gx, gz) = _roomLookup.Resolve(zoneCode, roomCode, x, z, sample.RoomObjectName);

            RecordSeenPlayer(pid, userId, nickname);

            bool emit;
            bool isKeyframe;

            if (!_active.TryGetValue(pid, out LastEmittedState prev))
            {
                // 新加入 / 重连：强制立即单人关键帧
                emit = true;
                isKeyframe = true;
            }
            else if (periodicKeyframe)
            {
                emit = true;
                isKeyframe = true;
            }
            else if (!string.Equals(prev.RoleCode, roleCode, StringComparison.Ordinal) ||
                     !string.Equals(prev.TeamCode, teamCode, StringComparison.Ordinal) ||
                     prev.Alive != sample.Alive ||
                     prev.IsNpc != sample.IsNpc ||
                     prev.IsVehicle != sample.IsVehicle ||
                     !string.Equals(prev.DisguiseRole, disguiseRole, StringComparison.Ordinal) ||
                     !string.Equals(prev.UserId, userId, StringComparison.Ordinal) ||
                     !string.Equals(prev.Nickname, nickname, StringComparison.Ordinal))
            {
                // 角色 / 阵营 / 存活 / 载具 / 伪装状态变化：强制立即单人关键帧
                emit = true;
                isKeyframe = true;
            }
            else if (HasMovedEnough(prev.CmX, prev.CmZ, cmX, cmZ) ||
                     HasYawChangedEnough(prev.Yaw, yaw) ||
                     !string.Equals(prev.RoomCode, roomCode, StringComparison.Ordinal) ||
                     !string.Equals(prev.ZoneCode, zoneCode, StringComparison.Ordinal) ||
                     prev.Gx != gx ||
                     prev.Gz != gz)
            {
                emit = true;
                isKeyframe = false;
            }
            else
            {
                emit = false;
                isKeyframe = false;
            }

            if (!emit)
                continue;

            _active[pid] = new LastEmittedState
            {
                UserId = userId,
                Nickname = nickname,
                RoleCode = roleCode,
                TeamCode = teamCode,
                ZoneCode = zoneCode,
                RoomCode = roomCode,
                Gx = gx,
                Gz = gz,
                CmX = cmX,
                CmZ = cmZ,
                Yaw = yaw,
                Alive = sample.Alive,
                IsNpc = sample.IsNpc,
                IsVehicle = sample.IsVehicle,
                DisguiseRole = disguiseRole,
            };

            var frameObj = new JObject
            {
                ["t_ms"] = safeT,
                ["player_id"] = pid,
                ["zone_code"] = zoneCode,
                ["room_code"] = roomCode,
                ["gx"] = gx.HasValue ? (JToken)new JValue(gx.Value) : JValue.CreateNull(),
                ["gz"] = gz.HasValue ? (JToken)new JValue(gz.Value) : JValue.CreateNull(),
                ["x"] = x,
                ["z"] = z,
                ["yaw"] = yaw,
            };

            if (sample.IsNpc)
                frameObj["npc"] = true;
            if (sample.IsVehicle)
                frameObj["vehicle"] = true;

            if (isKeyframe)
            {
                frameObj["kf"] = true;
                frameObj["role_code"] = roleCode;
                frameObj["team_code"] = teamCode;
                frameObj["userid"] = userId;
                frameObj["nickname"] = nickname;
                frameObj["alive"] = sample.Alive;
                if (disguiseRole.Length > 0)
                    frameObj["disguise_role"] = disguiseRole;
            }

            output.Add((pid, frameObj.ToString(Formatting.None)));
        }

        if (output.Count == 0)
            return Array.Empty<string>();

        output.Sort((a, b) => a.PlayerId.CompareTo(b.PlayerId));

        var lines = new string[output.Count];
        for (int i = 0; i < output.Count; i++)
            lines[i] = output[i].JsonLine;

        _emittedFrameCount += lines.Length;
        return lines;
    }

    /// <summary>返回本局出现过的所有玩家（按 player_id 升序）。</summary>
    public IReadOnlyList<ReplaySeenPlayer> GetSeenPlayers() =>
        _seen.Values
            .OrderBy(p => p.PlayerId)
            .Select(p => new ReplaySeenPlayer(p.PlayerId, p.UserId, p.Nickname))
            .ToArray();

    /// <summary>生成本局定稿 <c>map.json</c> 对象。</summary>
    public JObject BuildMapJson(
        int roundNumber,
        DateTime roundStart,
        long durationMs,
        int seed,
        long writtenFrameCount,
        long droppedTicks,
        bool truncated,
        JToken? layout,
        JToken? rooms,
        JToken? generators = null)
    {
        long safeDuration = Math.Max(0L, Math.Max(durationMs, _maxTMs));
        IReadOnlyList<ReplaySeenPlayer> seenPlayers = GetSeenPlayers();

        var playersArr = new JArray();
        for (int i = 0; i < seenPlayers.Count; i++)
        {
            ReplaySeenPlayer sp = seenPlayers[i];
            playersArr.Add(new JObject
            {
                ["player_id"] = sp.PlayerId,
                ["userid"] = sp.UserId,
                ["nickname"] = sp.Nickname,
            });
        }

        var mapObj = new JObject
        {
            ["version"] = FormatVersion,
            ["coord_space"] = CoordSpace,
            ["units"] = Units,
            ["tick_ms"] = TickMs,
            ["keyframe_ms"] = _keyframeIntervalMs,
            ["round_number"] = roundNumber,
            ["started_at"] = ReplayFrameBuilder.FormatIso8601Utc(roundStart),
            ["duration_ms"] = safeDuration,
            ["seed"] = seed,
            ["frame_count"] = Math.Max(0L, writtenFrameCount),
            ["player_count"] = seenPlayers.Count,
            ["dropped_ticks"] = Math.Max(0L, droppedTicks),
            ["truncated"] = truncated,
            ["players"] = playersArr,
            ["layout"] = layout != null ? layout.DeepClone() : JValue.CreateNull(),
            ["rooms"] = rooms != null ? rooms.DeepClone() : new JArray(),
        };

        if (generators != null)
            mapObj["generators"] = generators.DeepClone();

        return mapObj;
    }

    private void RecordSeenPlayer(int pid, string userId, string nickname)
    {
        if (!_seen.TryGetValue(pid, out SeenPlayerRecord? rec))
        {
            _seen[pid] = new SeenPlayerRecord
            {
                PlayerId = pid,
                UserId = userId,
                Nickname = nickname,
            };
            return;
        }

        if (userId.Length > 0) rec.UserId = userId;
        if (nickname.Length > 0) rec.Nickname = nickname;
    }

    /// <summary>清洗文本字段：剥离所有控制字符。</summary>
    public static string CleanField(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        var sb = new System.Text.StringBuilder(s!.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!char.IsControl(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>格式化为 ISO 8601 UTC 字符串。</summary>
    public static string FormatIso8601Utc(DateTime dt)
    {
        DateTime utc = dt.Kind == DateTimeKind.Utc
            ? dt
            : dt.Kind == DateTimeKind.Local
                ? dt.ToUniversalTime()
                : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        return utc.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
    }
}
