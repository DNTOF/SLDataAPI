// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>参与命中统计的玩家标识快照（纯数据，无游戏类型依赖）。</summary>
public readonly struct HitboxPlayerKey
{
    public int PlayerId { get; }
    public string UserId { get; }
    public string Nickname { get; }

    public HitboxPlayerKey(int playerId, string? userId, string? nickname)
    {
        PlayerId = playerId;
        UserId = string.IsNullOrWhiteSpace(userId) ? "" : userId!.Trim();
        Nickname = nickname ?? "";
    }

    /// <summary>内部聚合主键：优先 <c>UserId</c>，为空时回退 <c>"pid:&lt;PlayerId&gt;"</c>。</summary>
    public string ResolveStorageKey() =>
        UserId.Length > 0 ? UserId : "pid:" + PlayerId.ToString(CultureInfo.InvariantCulture);
}

/// <summary><c>GET /get_hitbox_stats</c> 查询参数解析结果（纯逻辑，便于单元测试）。</summary>
public readonly struct HitboxStatsQuery
{
    public int? PlayerId { get; }
    public string? UserId { get; }
    public bool IncludeRecent { get; }

    public HitboxStatsQuery(int? playerId, string? userId, bool includeRecent)
    {
        PlayerId = playerId;
        UserId = userId;
        IncludeRecent = includeRecent;
    }

    /// <summary>
    /// 解析 <c>?player_id=</c>、<c>?userid=</c>（兼容 <c>?user_id=</c>）、<c>?recent=</c>。
    /// 非数字 <c>player_id</c> 返回 false 并给出已本地化的错误提示（对应 <see cref="Localization.CodeInvalidArgument"/>）。
    /// </summary>
    public static bool TryParse(
        string? playerIdRaw,
        string? userIdRaw,
        string? userIdAltRaw,
        string? recentRaw,
        out HitboxStatsQuery query,
        out string? errorMessage)
    {
        query = default;
        errorMessage = null;

        int? parsedPlayerId = null;
        if (!string.IsNullOrWhiteSpace(playerIdRaw))
        {
            if (!int.TryParse(playerIdRaw!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
            {
                errorMessage = Localization.T(
                    "无效的 player_id 参数（需为整数）",
                    "Invalid player_id parameter (must be an integer)");
                return false;
            }
            parsedPlayerId = pid;
        }

        string? parsedUserId = null;
        if (!string.IsNullOrWhiteSpace(userIdRaw))
            parsedUserId = userIdRaw!.Trim();
        else if (!string.IsNullOrWhiteSpace(userIdAltRaw))
            parsedUserId = userIdAltRaw!.Trim();

        bool includeRecent = false;
        if (!string.IsNullOrWhiteSpace(recentRaw))
        {
            string r = recentRaw!.Trim();
            includeRecent = string.Equals(r, "1", StringComparison.Ordinal) ||
                            string.Equals(r, "true", StringComparison.OrdinalIgnoreCase);
        }

        query = new HitboxStatsQuery(parsedPlayerId, parsedUserId, includeRecent);
        return true;
    }
}

/// <summary>
/// 每局枪械命中部位统计服务（实例级、可注入时钟与容量上限、锁保护线程安全、无 Unity / LabAPI 依赖）。
///
/// JSON 契约（<c>GET /get_hitbox_stats</c>）：
/// <code>
/// {
///   "success": true,
///   "lang": "zh-CN",
///   "enabled": true,
///   "fine_capture": "active" | "unavailable" | "disabled",
///   "round_started": true,
///   "summary": {
///     "total_hits": 0, "total_damage": 0.0, "headshot_rate": 0.0,
///     "granularity": "fine" | "mixed" | "coarse" | "none",
///     "fine_hits": 0, "coarse_only_hits": 0,
///     "coarse": { "head": Z, "body": Z, "limb": Z },
///     "fine": { "head": Z, "chest": Z, "stomach": Z, "left_arm": Z, "right_arm": Z, "left_leg": Z, "right_leg": Z, "unknown": Z },
///     "by_weapon": [ { "weapon": "...", "hits": 0, "damage": 0.0, "headshots": 0, "headshot_rate": 0.0 } ]
///   },
///   "players": [ { "player_id": 1, "user_id": "...", "nickname": "...", "dealt": BLOCK, "taken": BLOCK } ],
///   "players_truncated": false,
///   "recent": [ ... ]   // 仅在 ?recent=1 时输出，按时间从旧到新排列
/// }
/// </code>
/// 其中 <c>Z = { "hits": int, "damage": number(1位小数), "hit_percent": number(0.0-100.0), "damage_percent": number(0.0-100.0) }</c>；
/// 粗分区百分比以 <c>total_hits</c>/<c>total_damage</c> 为分母；细分区百分比以 <c>fine_hits</c>/<c>fine_damage</c> 为分母。
/// 细分区计数始终汇总进对应原生粗分区（<c>coarse.body.hits = chest + stomach + body_only</c> 等）。
/// </summary>
public sealed class HitboxStatsService
{
    public const int DefaultMaxPlayers = 200;
    public const int DefaultMaxWeapons = 64;
    public const int DefaultMaxRecent = 50;

    private readonly object _lock = new object();
    private readonly Func<DateTime> _utcNow;
    private readonly int _maxPlayers;
    private readonly int _maxWeapons;
    private readonly int _maxRecent;

    private readonly ZoneStatsBucket _summary = new ZoneStatsBucket();
    private readonly Dictionary<string, PlayerRecord> _players = new Dictionary<string, PlayerRecord>(StringComparer.Ordinal);
    private readonly Dictionary<string, WeaponRecord> _weapons = new Dictionary<string, WeaponRecord>(StringComparer.Ordinal);
    private readonly RecentHitRecord[] _recentRing;
    private int _recentHead;
    private int _recentCount;
    private int _playersOverflow;

    public HitboxStatsService(
        Func<DateTime>? utcNow = null,
        int maxPlayers = DefaultMaxPlayers,
        int maxWeapons = DefaultMaxWeapons,
        int maxRecent = DefaultMaxRecent)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _maxPlayers = maxPlayers > 0 ? maxPlayers : DefaultMaxPlayers;
        _maxWeapons = maxWeapons > 0 ? maxWeapons : DefaultMaxWeapons;
        _maxRecent = maxRecent > 0 ? maxRecent : DefaultMaxRecent;
        _recentRing = new RecentHitRecord[_maxRecent];
    }

    /// <summary>本局因达到玩家数上限而被丢弃个人记录的累计次数（仍计入全局 summary）。</summary>
    public int PlayersOverflow
    {
        get
        {
            lock (_lock)
                return _playersOverflow;
        }
    }

    /// <summary>记录一次枪械有效命中；伤害为 NaN / Infinity / &lt;= 0 时直接忽略。</summary>
    public HitboxClassification RecordHit(
        HitboxPlayerKey attackerKey,
        HitboxPlayerKey victimKey,
        string? weapon,
        double damage,
        HitboxCoarse coarse,
        HitboxFineHint? hint = null)
    {
        if (!HitboxStatsPolicy.IsFinite(damage) || damage <= 0.0)
            return new HitboxClassification(coarse, null, HitboxStatsPolicy.SourceNative);

        HitboxClassification classified = HitboxStatsPolicy.Classify(coarse, hint);
        string weaponName = string.IsNullOrWhiteSpace(weapon) ? "Unknown" : weapon!.Trim();
        DateTime nowUtc = _utcNow().ToUniversalTime();

        lock (_lock)
        {
            _summary.Add(classified.Coarse, classified.FineZone, damage);

            // 武器维度（有界）
            if (_weapons.TryGetValue(weaponName, out WeaponRecord? wRec))
            {
                wRec.Hits++;
                wRec.Damage += damage;
                if (classified.Coarse == HitboxCoarse.Head)
                    wRec.Headshots++;
            }
            else if (_weapons.Count < _maxWeapons)
            {
                _weapons[weaponName] = new WeaponRecord
                {
                    Weapon = weaponName,
                    Hits = 1,
                    Damage = damage,
                    Headshots = classified.Coarse == HitboxCoarse.Head ? 1 : 0,
                };
            }

            // 攻击者（dealt）与受击者（taken），均受 _maxPlayers 上限约束
            PlayerRecord? attackerRec = GetOrCreatePlayerLocked(attackerKey);
            attackerRec?.Dealt.Add(classified.Coarse, classified.FineZone, damage);

            PlayerRecord? victimRec = GetOrCreatePlayerLocked(victimKey);
            victimRec?.Taken.Add(classified.Coarse, classified.FineZone, damage);

            // 最近命中环形缓冲（用于实机校准）
            var recent = new RecentHitRecord(
                nowUtc,
                weaponName,
                HitboxStatsPolicy.CoarseToString(classified.Coarse),
                classified.FineZone,
                classified.Source,
                hint?.HitboxName,
                hint != null ? hint.HitboxIndex : (int?)null,
                hint != null && HitboxStatsPolicy.IsFinite(hint.HeightRatio) ? hint.HeightRatio : (double?)null,
                hint != null && HitboxStatsPolicy.IsFinite(hint.LateralMeters) ? hint.LateralMeters : (double?)null,
                damage,
                attackerKey.PlayerId,
                attackerKey.UserId,
                victimKey.PlayerId,
                victimKey.UserId);

            int writePos = (_recentHead + _recentCount) % _maxRecent;
            if (_recentCount == _maxRecent)
            {
                _recentRing[_recentHead] = recent;
                _recentHead = (_recentHead + 1) % _maxRecent;
            }
            else
            {
                _recentRing[writePos] = recent;
                _recentCount++;
            }
        }

        return classified;
    }

    /// <summary>清空当前回合统计（在等待玩家、回合开始、插件停用时调用）。</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _summary.Reset();
            _players.Clear();
            _weapons.Clear();
            Array.Clear(_recentRing, 0, _recentRing.Length);
            _recentHead = 0;
            _recentCount = 0;
            _playersOverflow = 0;
        }
    }

    /// <summary>构建 <c>GET /get_hitbox_stats</c> 完整 JSON 快照。</summary>
    public JObject BuildSnapshot(
        int? filterPlayerId = null,
        string? filterUserId = null,
        bool includeRecent = false,
        bool enabled = true,
        string? fineCaptureStatus = null,
        bool roundStarted = false)
    {
        string effectiveFineCapture = !enabled
            ? "disabled"
            : string.IsNullOrWhiteSpace(fineCaptureStatus)
                ? "unavailable"
                : fineCaptureStatus!;

        if (!enabled)
        {
            var emptySummary = BuildEmptySummaryObject();
            var disabledRoot = new JObject
            {
                ["success"] = true,
                ["lang"] = Localization.Language,
                ["enabled"] = false,
                ["fine_capture"] = "disabled",
                ["round_started"] = roundStarted,
                ["summary"] = emptySummary,
                ["players"] = new JArray(),
                ["players_truncated"] = false,
            };
            if (includeRecent)
                disabledRoot["recent"] = new JArray();
            return disabledRoot;
        }

        string? normalizedUserFilter = string.IsNullOrWhiteSpace(filterUserId) ? null : filterUserId!.Trim();

        lock (_lock)
        {
            JObject summaryObj = BuildZoneBlockObject(_summary);
            var weaponArr = new JArray();
            foreach (WeaponRecord w in _weapons.Values
                .OrderByDescending(x => x.Hits)
                .ThenByDescending(x => x.Damage)
                .ThenBy(x => x.Weapon, StringComparer.Ordinal))
            {
                weaponArr.Add(new JObject
                {
                    ["weapon"] = w.Weapon,
                    ["hits"] = w.Hits,
                    ["damage"] = Round1(w.Damage),
                    ["headshots"] = w.Headshots,
                    ["headshot_rate"] = Percent(w.Headshots, w.Hits),
                });
            }
            summaryObj["by_weapon"] = weaponArr;

            var playersArr = new JArray();
            foreach (PlayerRecord rec in _players.Values
                .OrderByDescending(p => p.Dealt.TotalHits + p.Taken.TotalHits)
                .ThenBy(p => p.PlayerId)
                .ThenBy(p => p.StorageKey, StringComparer.Ordinal))
            {
                if (filterPlayerId.HasValue && rec.PlayerId != filterPlayerId.Value)
                    continue;
                if (normalizedUserFilter != null &&
                    !string.Equals(rec.UserId, normalizedUserFilter, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(rec.StorageKey, normalizedUserFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                playersArr.Add(new JObject
                {
                    ["player_id"] = rec.PlayerId,
                    ["user_id"] = rec.UserId,
                    ["nickname"] = rec.Nickname,
                    ["dealt"] = BuildZoneBlockObject(rec.Dealt),
                    ["taken"] = BuildZoneBlockObject(rec.Taken),
                });
            }

            var root = new JObject
            {
                ["success"] = true,
                ["lang"] = Localization.Language,
                ["enabled"] = true,
                ["fine_capture"] = effectiveFineCapture,
                ["round_started"] = roundStarted,
                ["summary"] = summaryObj,
                ["players"] = playersArr,
                ["players_truncated"] = _playersOverflow > 0,
            };

            if (includeRecent)
            {
                var recentArr = new JArray();
                for (int i = 0; i < _recentCount; i++)
                {
                    int idx = (_recentHead + i) % _maxRecent;
                    RecentHitRecord r = _recentRing[idx];
                    recentArr.Add(new JObject
                    {
                        ["time_utc"] = r.TimeUtc.ToString("o", CultureInfo.InvariantCulture),
                        ["weapon"] = r.Weapon,
                        ["coarse"] = r.Coarse,
                        ["fine"] = r.Fine != null ? new JValue(r.Fine) : JValue.CreateNull(),
                        ["source"] = r.Source,
                        ["hitbox_name"] = r.HitboxName != null ? new JValue(r.HitboxName) : JValue.CreateNull(),
                        ["hitbox_index"] = r.HitboxIndex.HasValue ? new JValue(r.HitboxIndex.Value) : JValue.CreateNull(),
                        ["height_ratio"] = r.HeightRatio.HasValue ? new JValue(Math.Round(r.HeightRatio.Value, 4, MidpointRounding.AwayFromZero)) : JValue.CreateNull(),
                        ["lateral_m"] = r.LateralMeters.HasValue ? new JValue(Math.Round(r.LateralMeters.Value, 4, MidpointRounding.AwayFromZero)) : JValue.CreateNull(),
                        ["damage"] = Round1(r.Damage),
                        ["attacker_player_id"] = r.AttackerPlayerId,
                        ["attacker_user_id"] = r.AttackerUserId,
                        ["victim_player_id"] = r.VictimPlayerId,
                        ["victim_user_id"] = r.VictimUserId,
                    });
                }
                root["recent"] = recentArr;
            }

            return root;
        }
    }

    /// <summary>
    /// 构建嵌入 <c>/get_sl_data</c> 顶层的 <c>hitbox_summary</c> 精简对象（只读本服务锁，不访问游戏状态）。
    /// </summary>
    public JObject BuildCompactSummary(bool enabled = true)
    {
        if (!enabled)
        {
            return new JObject
            {
                ["enabled"] = false,
                ["total_hits"] = 0,
                ["headshot_rate"] = 0.0,
                ["granularity"] = "none",
                ["coarse"] = new JObject
                {
                    [HitboxStatsPolicy.CoarseHead] = new JObject { ["hits"] = 0, ["hit_percent"] = 0.0 },
                    [HitboxStatsPolicy.CoarseBody] = new JObject { ["hits"] = 0, ["hit_percent"] = 0.0 },
                    [HitboxStatsPolicy.CoarseLimb] = new JObject { ["hits"] = 0, ["hit_percent"] = 0.0 },
                },
            };
        }

        lock (_lock)
        {
            int totalHits = _summary.TotalHits;
            int headHits = _summary.CoarseHits[0];
            int bodyHits = _summary.CoarseHits[1];
            int limbHits = _summary.CoarseHits[2];

            return new JObject
            {
                ["enabled"] = true,
                ["total_hits"] = totalHits,
                ["headshot_rate"] = Percent(headHits, totalHits),
                ["granularity"] = ResolveGranularity(_summary.TotalHits, _summary.FineHits, _summary.CoarseOnlyHits),
                ["coarse"] = new JObject
                {
                    [HitboxStatsPolicy.CoarseHead] = new JObject
                    {
                        ["hits"] = headHits,
                        ["hit_percent"] = Percent(headHits, totalHits),
                    },
                    [HitboxStatsPolicy.CoarseBody] = new JObject
                    {
                        ["hits"] = bodyHits,
                        ["hit_percent"] = Percent(bodyHits, totalHits),
                    },
                    [HitboxStatsPolicy.CoarseLimb] = new JObject
                    {
                        ["hits"] = limbHits,
                        ["hit_percent"] = Percent(limbHits, totalHits),
                    },
                },
            };
        }
    }

    private PlayerRecord? GetOrCreatePlayerLocked(HitboxPlayerKey key)
    {
        string storageKey = key.ResolveStorageKey();
        if (_players.TryGetValue(storageKey, out PlayerRecord? existing))
        {
            existing.PlayerId = key.PlayerId;
            if (!string.IsNullOrEmpty(key.Nickname))
                existing.Nickname = key.Nickname;
            if (!string.IsNullOrEmpty(key.UserId))
                existing.UserId = key.UserId;
            return existing;
        }

        if (_players.Count >= _maxPlayers)
        {
            _playersOverflow++;
            return null;
        }

        var created = new PlayerRecord(storageKey, key.PlayerId, key.UserId, key.Nickname);
        _players[storageKey] = created;
        return created;
    }

    private static JObject BuildEmptySummaryObject()
    {
        var empty = new ZoneStatsBucket();
        JObject obj = BuildZoneBlockObject(empty);
        obj["by_weapon"] = new JArray();
        return obj;
    }

    private static JObject BuildZoneBlockObject(ZoneStatsBucket bucket)
    {
        int totalHits = bucket.TotalHits;
        double totalDamage = bucket.TotalDamage;
        int fineHits = bucket.FineHits;
        double fineDamage = bucket.FineDamage;

        var coarseObj = new JObject
        {
            [HitboxStatsPolicy.CoarseHead] = BuildZoneEntry(bucket.CoarseHits[0], bucket.CoarseDamage[0], totalHits, totalDamage),
            [HitboxStatsPolicy.CoarseBody] = BuildZoneEntry(bucket.CoarseHits[1], bucket.CoarseDamage[1], totalHits, totalDamage),
            [HitboxStatsPolicy.CoarseLimb] = BuildZoneEntry(bucket.CoarseHits[2], bucket.CoarseDamage[2], totalHits, totalDamage),
        };

        var fineObj = new JObject();
        for (int i = 0; i < HitboxStatsPolicy.AllFineZones.Length; i++)
        {
            string zoneName = HitboxStatsPolicy.AllFineZones[i];
            fineObj[zoneName] = BuildZoneEntry(bucket.FineZoneHits[i], bucket.FineZoneDamage[i], fineHits, fineDamage);
        }

        return new JObject
        {
            ["total_hits"] = totalHits,
            ["total_damage"] = Round1(totalDamage),
            ["headshot_rate"] = Percent(bucket.CoarseHits[0], totalHits),
            ["granularity"] = ResolveGranularity(totalHits, fineHits, bucket.CoarseOnlyHits),
            ["fine_hits"] = fineHits,
            ["coarse_only_hits"] = bucket.CoarseOnlyHits,
            ["coarse"] = coarseObj,
            ["fine"] = fineObj,
        };
    }

    private static JObject BuildZoneEntry(int hits, double damage, int denomHits, double denomDamage)
    {
        return new JObject
        {
            ["hits"] = hits,
            ["damage"] = Round1(damage),
            ["hit_percent"] = Percent(hits, denomHits),
            ["damage_percent"] = Percent(damage, denomDamage),
        };
    }

    private static string ResolveGranularity(int totalHits, int fineHits, int coarseOnlyHits)
    {
        if (totalHits <= 0) return "none";
        if (fineHits > 0 && coarseOnlyHits == 0) return "fine";
        if (fineHits == 0) return "coarse";
        return "mixed";
    }

    private static double Round1(double value)
    {
        if (!HitboxStatsPolicy.IsFinite(value) || value <= 0.0)
            return 0.0;
        return Math.Round(value, 1, MidpointRounding.AwayFromZero);
    }

    private static double Percent(double numerator, double denominator)
    {
        if (!HitboxStatsPolicy.IsFinite(numerator) || !HitboxStatsPolicy.IsFinite(denominator) ||
            numerator <= 0.0 || denominator <= 0.0)
            return 0.0;
        double pct = Math.Round(numerator * 100.0 / denominator, 1, MidpointRounding.AwayFromZero);
        if (pct < 0.0) return 0.0;
        if (pct > 100.0) return 100.0;
        return pct;
    }

    private sealed class ZoneStatsBucket
    {
        // Coarse 顺序: 0=head, 1=body, 2=limb
        public readonly int[] CoarseHits = new int[3];
        public readonly double[] CoarseDamage = new double[3];

        // Fine 顺序与 HitboxStatsPolicy.AllFineZones 对齐:
        // 0=head, 1=chest, 2=stomach, 3=left_arm, 4=right_arm, 5=left_leg, 6=right_leg, 7=unknown
        public readonly int[] FineZoneHits = new int[8];
        public readonly double[] FineZoneDamage = new double[8];

        public int TotalHits;
        public double TotalDamage;
        public int FineHits;
        public double FineDamage;
        public int CoarseOnlyHits;

        public void Add(HitboxCoarse coarse, string? fineZone, double damage)
        {
            TotalHits++;
            TotalDamage += damage;

            int coarseIdx = coarse == HitboxCoarse.Head ? 0 : coarse == HitboxCoarse.Limb ? 2 : 1;
            CoarseHits[coarseIdx]++;
            CoarseDamage[coarseIdx] += damage;

            if (fineZone != null)
            {
                FineHits++;
                FineDamage += damage;
                int fineIdx = ResolveFineIndex(fineZone);
                FineZoneHits[fineIdx]++;
                FineZoneDamage[fineIdx] += damage;
            }
            else
            {
                CoarseOnlyHits++;
            }
        }

        public void Reset()
        {
            Array.Clear(CoarseHits, 0, CoarseHits.Length);
            Array.Clear(CoarseDamage, 0, CoarseDamage.Length);
            Array.Clear(FineZoneHits, 0, FineZoneHits.Length);
            Array.Clear(FineZoneDamage, 0, FineZoneDamage.Length);
            TotalHits = 0;
            TotalDamage = 0.0;
            FineHits = 0;
            FineDamage = 0.0;
            CoarseOnlyHits = 0;
        }

        private static int ResolveFineIndex(string fineZone)
        {
            switch (fineZone)
            {
                case HitboxStatsPolicy.FineHead: return 0;
                case HitboxStatsPolicy.FineChest: return 1;
                case HitboxStatsPolicy.FineStomach: return 2;
                case HitboxStatsPolicy.FineLeftArm: return 3;
                case HitboxStatsPolicy.FineRightArm: return 4;
                case HitboxStatsPolicy.FineLeftLeg: return 5;
                case HitboxStatsPolicy.FineRightLeg: return 6;
                default: return 7; // unknown 兜底桶
            }
        }
    }

    private sealed class PlayerRecord
    {
        public string StorageKey { get; }
        public int PlayerId { get; set; }
        public string UserId { get; set; }
        public string Nickname { get; set; }
        public ZoneStatsBucket Dealt { get; } = new ZoneStatsBucket();
        public ZoneStatsBucket Taken { get; } = new ZoneStatsBucket();

        public PlayerRecord(string storageKey, int playerId, string userId, string nickname)
        {
            StorageKey = storageKey;
            PlayerId = playerId;
            UserId = userId;
            Nickname = nickname;
        }
    }

    private sealed class WeaponRecord
    {
        public string Weapon { get; set; } = "";
        public int Hits { get; set; }
        public double Damage { get; set; }
        public int Headshots { get; set; }
    }

    private readonly struct RecentHitRecord
    {
        public DateTime TimeUtc { get; }
        public string Weapon { get; }
        public string Coarse { get; }
        public string? Fine { get; }
        public string Source { get; }
        public string? HitboxName { get; }
        public int? HitboxIndex { get; }
        public double? HeightRatio { get; }
        public double? LateralMeters { get; }
        public double Damage { get; }
        public int AttackerPlayerId { get; }
        public string AttackerUserId { get; }
        public int VictimPlayerId { get; }
        public string VictimUserId { get; }

        public RecentHitRecord(
            DateTime timeUtc,
            string weapon,
            string coarse,
            string? fine,
            string source,
            string? hitboxName,
            int? hitboxIndex,
            double? heightRatio,
            double? lateralMeters,
            double damage,
            int attackerPlayerId,
            string attackerUserId,
            int victimPlayerId,
            string victimUserId)
        {
            TimeUtc = timeUtc;
            Weapon = weapon;
            Coarse = coarse;
            Fine = fine;
            Source = source;
            HitboxName = hitboxName;
            HitboxIndex = hitboxIndex;
            HeightRatio = heightRatio;
            LateralMeters = lateralMeters;
            Damage = damage;
            AttackerPlayerId = attackerPlayerId;
            AttackerUserId = attackerUserId;
            VictimPlayerId = victimPlayerId;
            VictimUserId = victimUserId;
        }
    }
}
