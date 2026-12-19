// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;

namespace SLDataAPI.Services;

/// <summary>
/// 原生粗命中分区（纯逻辑枚举，对应游戏 <c>HitboxType</c> 的 Body / Limb / Headshot）。
/// </summary>
public enum HitboxCoarse
{
    Body,
    Limb,
    Head,
}

/// <summary>
/// 由游戏层（Harmony 前置）在受击瞬间采集的细分区几何与名称提示（纯数据对象，无 Unity / LabAPI 依赖）。
/// </summary>
public sealed class HitboxFineHint
{
    /// <summary>命中的 Hitbox GameObject 名称（可能为空或未知命名）。</summary>
    public string? HitboxName { get; }

    /// <summary>命中的 Hitbox 在 <c>CharacterModel.Hitboxes</c> 中的索引；不可用时为 -1。</summary>
    public int HitboxIndex { get; }

    /// <summary>
    /// 命中点在受击者模型垂直包络中的相对高度比例：0.0 = 脚底，1.0 = 头顶；
    /// 无法计算时为 <see cref="double.NaN"/>。
    /// </summary>
    public double HeightRatio { get; }

    /// <summary>
    /// 命中点在受击者模型局部坐标系下的横向偏移（米）：受击者自身右侧为正、左侧为负；
    /// 无法计算时为 <see cref="double.NaN"/>。
    /// </summary>
    public double LateralMeters { get; }

    public HitboxFineHint(
        string? hitboxName,
        int hitboxIndex = -1,
        double heightRatio = double.NaN,
        double lateralMeters = double.NaN)
    {
        HitboxName = hitboxName;
        HitboxIndex = hitboxIndex;
        HeightRatio = heightRatio;
        LateralMeters = lateralMeters;
    }
}

/// <summary>单次命中的分类结果（原生粗分区 + 可选细分区 + 细分区判定来源）。</summary>
public readonly struct HitboxClassification
{
    /// <summary>忠实于游戏原生 <c>HitboxType</c> 的粗分区（用于伤害机制分类，永不被细分区覆盖）。</summary>
    public HitboxCoarse Coarse { get; }

    /// <summary>
    /// 细分区名称（11 个解剖分区：<c>head</c> / <c>chest</c> / <c>stomach</c> /
    /// <c>left_upper_arm</c> / <c>left_forearm</c> / <c>right_upper_arm</c> / <c>right_forearm</c> /
    /// <c>left_thigh</c> / <c>left_calf</c> / <c>right_thigh</c> / <c>right_calf</c>）；
    /// 无法可靠推导时为 <c>null</c>（该次命中仅计入原生粗分区）。
    /// </summary>
    public string? FineZone { get; }

    /// <summary>细分区推导来源：<c>name</c> / <c>geometry</c> / <c>native</c>。</summary>
    public string Source { get; }

    public HitboxClassification(HitboxCoarse coarse, string? fineZone, string source)
    {
        Coarse = coarse;
        FineZone = fineZone;
        Source = source;
    }

    public void Deconstruct(out HitboxCoarse coarse, out string? fineZone, out string source)
    {
        coarse = Coarse;
        fineZone = FineZone;
        source = Source;
    }
}

/// <summary>
/// 命中部位分类策略（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 核心原则：
///   1. 粗分区（<see cref="HitboxCoarse"/>）始终原样忠实于游戏原生 <c>HitboxType</c>，用于伤害机制分类；
///   2. 细分区优先采用明确的解剖骨骼名称（忽略大小写、按非字母数字与驼峰拆分），
///      即使原生粗分区为 <c>Body</c> 也采纳（例如游戏把 <c>Arm.L</c> / <c>Arm.R</c> 标为 Body，细分区仍判为 <c>left_upper_arm</c> / <c>right_upper_arm</c>）；
///      原生爆头（<c>Head</c>）仍权威对应 <c>head</c>；
///   3. 名称含肢体但无左右侧时，按受击者局部横向偏移 <c>LateralMeters</c> 判定（<c>&gt;= 0</c> 为右侧，<c>&lt; 0</c> 为左侧）；
///   4. 名称缺失 / 不可识别 / 冲突时按几何回退：
///      - Body：<c>|x| &gt;= 0.18 m</c> 且高度在 <c>[0.45, 0.85]</c> 判为手臂（高度 <c>&gt;= 0.60</c> 为大臂，否则小臂），否则高度 <c>&gt;= 0.62</c> 为胸，其余为腹；
///      - Limb：高度 <c>&gt;= 0.50</c> 为手臂（<c>&gt;= 0.64</c> 大臂，否则小臂），否则为腿（<c>&gt;= 0.28</c> 大腿，否则小腿），并按横向偏移判左右；
///   5. 任何缺失 / NaN / Infinity / 乱码输入均不抛出异常，安全降级为 <c>(nativeCoarse, null, "native")</c>。
/// </summary>
public static class HitboxStatsPolicy
{
    /// <summary>躯干细分区高度阈值：相对身高比例 <c>&gt;= 0.62</c> 判为胸部（chest），否则判为腹部（stomach）。</summary>
    public const double ChestHeightThreshold = 0.62;

    /// <summary>四肢无名称回退高度阈值：相对身高比例 <c>&lt; 0.50</c> 判为腿部，否则判为手臂。</summary>
    public const double LimbLegHeightThreshold = 0.50;

    /// <summary>四肢手臂高度阈值：<c>&gt;= 0.64</c> 判为大臂，否则判为小臂。</summary>
    public const double LimbUpperArmHeightThreshold = 0.64;

    /// <summary>四肢腿部高度阈值：<c>&gt;= 0.28</c> 判为大腿，否则判为小腿。</summary>
    public const double LimbThighHeightThreshold = 0.28;

    /// <summary>躯干（Body）几何回退判为手臂所需的横向偏移下限（米）。</summary>
    public const double BodyArmLateralThreshold = 0.18;

    /// <summary>躯干（Body）几何回退判为手臂的高度区间下限。</summary>
    public const double BodyArmHeightMin = 0.45;

    /// <summary>躯干（Body）几何回退判为手臂的高度区间上限。</summary>
    public const double BodyArmHeightMax = 0.85;

    /// <summary>躯干（Body）几何回退手臂内大臂高度阈值：<c>&gt;= 0.60</c> 为大臂，否则为小臂。</summary>
    public const double BodyUpperArmHeightThreshold = 0.60;

    /// <summary>名称分词扫描的最大字符数，防止异常超长名称占用 CPU。</summary>
    private const int MaxNameScanLength = 256;

    // 粗分区稳定键名
    public const string CoarseHead = "head";
    public const string CoarseBody = "body";
    public const string CoarseLimb = "limb";

    // 细分区稳定键名
    public const string FineHead = "head";
    public const string FineChest = "chest";
    public const string FineStomach = "stomach";
    public const string FineLeftUpperArm = "left_upper_arm";
    public const string FineLeftForearm = "left_forearm";
    public const string FineRightUpperArm = "right_upper_arm";
    public const string FineRightForearm = "right_forearm";
    public const string FineLeftThigh = "left_thigh";
    public const string FineLeftCalf = "left_calf";
    public const string FineRightThigh = "right_thigh";
    public const string FineRightCalf = "right_calf";
    public const string FineUnknown = "unknown";

    // 推导来源稳定标识
    public const string SourceName = "name";
    public const string SourceGeometry = "geometry";
    public const string SourceNative = "native";

    public static readonly string[] AllCoarseZones =
    {
        CoarseHead,
        CoarseBody,
        CoarseLimb,
    };

    /// <summary>全部细分区键名（11 个解剖分区 + unknown 兜底桶，顺序即统计桶下标）。</summary>
    public static readonly string[] AllFineZones =
    {
        FineHead,
        FineChest,
        FineStomach,
        FineLeftUpperArm,
        FineLeftForearm,
        FineRightUpperArm,
        FineRightForearm,
        FineLeftThigh,
        FineLeftCalf,
        FineRightThigh,
        FineRightCalf,
        FineUnknown,
    };

    private enum NameZoneClass
    {
        Head,
        Chest,
        Stomach,
        UpperArm,
        Forearm,
        Thigh,
        Calf,
    }

    private enum NameSide
    {
        Left,
        Right,
    }

    private static readonly Dictionary<string, NameZoneClass> WordZones = BuildWordZones();

    private static Dictionary<string, NameZoneClass> BuildWordZones()
    {
        var map = new Dictionary<string, NameZoneClass>(StringComparer.Ordinal);

        void Add(NameZoneClass zone, params string[] words)
        {
            foreach (string w in words)
                map[w] = zone;
        }

        Add(NameZoneClass.Head, "head", "skull", "neck", "cranium", "face");
        Add(NameZoneClass.Chest, "chest", "upperchest", "torso", "ribs", "rib", "ribcage", "upperbody", "thorax", "pectoral");
        Add(NameZoneClass.Stomach, "stomach", "belly", "abdomen", "abdominal", "hips", "hip", "pelvis", "pelvic", "lowerbody", "waist", "groin", "gut");
        Add(NameZoneClass.Forearm, "forearm", "lowerarm", "hand", "hands", "wrist", "elbow");
        Add(NameZoneClass.UpperArm, "arm", "arms", "upperarm", "shoulder", "bicep", "clavicle");
        Add(NameZoneClass.Thigh, "thigh", "upperleg", "upleg");
        Add(NameZoneClass.Calf, "calf", "shin", "lowerleg", "foot", "feet", "ankle", "knee", "leg", "legs");
        return map;
    }

    /// <summary>粗分区枚举转稳定 JSON 键名。</summary>
    public static string CoarseToString(HitboxCoarse coarse)
    {
        switch (coarse)
        {
            case HitboxCoarse.Head: return CoarseHead;
            case HitboxCoarse.Limb: return CoarseLimb;
            default: return CoarseBody;
        }
    }

    /// <summary>是否为 11 个有效解剖细分区之一（不含 <c>unknown</c>）。</summary>
    public static bool IsCanonicalFineZone(string? fineZone)
    {
        if (fineZone == null || fineZone == FineUnknown)
            return false;
        return Array.IndexOf(AllFineZones, fineZone) >= 0;
    }

    /// <summary>判断双精度浮点数是否有限（兼容 net48，替代 <c>double.IsFinite</c>）。</summary>
    public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    /// <summary>
    /// 判断受击者角色名（<c>RoleTypeId.ToString()</c>）是否应排除在人类枪械命中部位统计之外。
    /// 特别用于排除 SCP:SL 15.0 的 <c>DrivableChaosCar</c>（归属 <c>Team.OtherAlive</c>，
    /// <c>IsHuman</c> 会返回 <c>true</c>）以及全部 <c>Scp*</c> 角色（含 15.0 新增 <c>Scp953</c>）。
    /// </summary>
    public static bool IsExcludedVictimRole(string? roleCode) =>
        GameEntityLogic.IsNonHumanVehicleRole(roleCode) ||
        GameEntityLogic.IsNonHumanScpRole(roleCode);

    /// <summary>
    /// 按非字母数字、字母/数字边界与驼峰规则将 Hitbox 名称拆分为小写词元。
    /// 示例：<c>"Left_Arm"</c> -> <c>["left", "arm"]</c>；<c>"arm.L"</c> -> <c>["arm", "l"]</c>；
    /// <c>"legR"</c> -> <c>["leg", "r"]</c>；<c>"LArm"</c> -> <c>["l", "arm"]</c>；<c>"Spine2"</c> -> <c>["spine", "2"]</c>。
    /// </summary>
    public static List<string> TokenizeName(string? name)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(name))
            return tokens;

        string s = name!;
        int limit = Math.Min(s.Length, MaxNameScanLength);
        int start = -1;

        for (int i = 0; i < limit; i++)
        {
            char c = s[i];
            if (!char.IsLetterOrDigit(c))
            {
                if (start >= 0)
                {
                    tokens.Add(s.Substring(start, i - start).ToLowerInvariant());
                    start = -1;
                }
                continue;
            }

            if (start < 0)
            {
                start = i;
                continue;
            }

            char prev = s[i - 1];
            bool split =
                (char.IsLetter(prev) && char.IsDigit(c)) ||
                (char.IsDigit(prev) && char.IsLetter(c)) ||
                (char.IsLower(prev) && char.IsUpper(c)) ||
                (char.IsUpper(prev) && char.IsUpper(c) && i + 1 < limit && char.IsLower(s[i + 1]));

            if (split)
            {
                tokens.Add(s.Substring(start, i - start).ToLowerInvariant());
                start = i;
            }
        }

        if (start >= 0)
            tokens.Add(s.Substring(start, limit - start).ToLowerInvariant());

        return tokens;
    }

    /// <summary>
    /// 根据游戏原生粗分区与可选细分区提示，推导细分区及推导来源（粗分区原样保留）。
    /// </summary>
    public static HitboxClassification Classify(HitboxCoarse nativeCoarse, HitboxFineHint? hint)
    {
        if (nativeCoarse != HitboxCoarse.Body &&
            nativeCoarse != HitboxCoarse.Limb &&
            nativeCoarse != HitboxCoarse.Head)
        {
            return new HitboxClassification(HitboxCoarse.Body, null, SourceNative);
        }

        if (hint == null)
            return new HitboxClassification(nativeCoarse, null, SourceNative);

        ParseNameHints(hint.HitboxName, out NameZoneClass? nameZone, out NameSide? nameSide);
        NameSide? lateralSide = DeriveSideFromLateral(hint.LateralMeters);

        // 原生爆头唯一对应 head：名称一致标 name，否则以原生权威回落 head(native)
        if (nativeCoarse == HitboxCoarse.Head)
        {
            return nameZone == NameZoneClass.Head
                ? new HitboxClassification(HitboxCoarse.Head, FineHead, SourceName)
                : new HitboxClassification(HitboxCoarse.Head, FineHead, SourceNative);
        }

        // 明确的解剖名称优先（即使原生粗分区为 Body，如 Arm.L / Arm.R）
        if (nameZone.HasValue)
        {
            switch (nameZone.Value)
            {
                case NameZoneClass.Head:
                    return new HitboxClassification(nativeCoarse, FineHead, SourceName);
                case NameZoneClass.Chest:
                    return new HitboxClassification(nativeCoarse, FineChest, SourceName);
                case NameZoneClass.Stomach:
                    return new HitboxClassification(nativeCoarse, FineStomach, SourceName);
                default:
                    if (nameSide.HasValue)
                        return new HitboxClassification(nativeCoarse, CombineLimb(nameSide.Value, nameZone.Value), SourceName);
                    if (lateralSide.HasValue)
                        return new HitboxClassification(nativeCoarse, CombineLimb(lateralSide.Value, nameZone.Value), SourceGeometry);
                    return new HitboxClassification(nativeCoarse, null, SourceNative);
            }
        }

        // 无可用名称：几何回退
        if (!IsFinite(hint.HeightRatio))
            return new HitboxClassification(nativeCoarse, null, SourceNative);

        double h = hint.HeightRatio;

        if (nativeCoarse == HitboxCoarse.Body)
        {
            if (lateralSide.HasValue &&
                Math.Abs(hint.LateralMeters) >= BodyArmLateralThreshold &&
                h >= BodyArmHeightMin && h <= BodyArmHeightMax)
            {
                NameZoneClass arm = h >= BodyUpperArmHeightThreshold ? NameZoneClass.UpperArm : NameZoneClass.Forearm;
                return new HitboxClassification(HitboxCoarse.Body, CombineLimb(lateralSide.Value, arm), SourceGeometry);
            }

            string zone = h >= ChestHeightThreshold ? FineChest : FineStomach;
            return new HitboxClassification(HitboxCoarse.Body, zone, SourceGeometry);
        }

        // Limb
        if (!lateralSide.HasValue)
            return new HitboxClassification(HitboxCoarse.Limb, null, SourceNative);

        NameZoneClass limbZone;
        if (h >= LimbLegHeightThreshold)
            limbZone = h >= LimbUpperArmHeightThreshold ? NameZoneClass.UpperArm : NameZoneClass.Forearm;
        else
            limbZone = h >= LimbThighHeightThreshold ? NameZoneClass.Thigh : NameZoneClass.Calf;
        return new HitboxClassification(HitboxCoarse.Limb, CombineLimb(lateralSide.Value, limbZone), SourceGeometry);
    }

    private static NameSide? DeriveSideFromLateral(double lateralMeters)
    {
        if (!IsFinite(lateralMeters))
            return null;
        // 受击者局部坐标 +X 为受击者右侧，-X 为受击者左侧
        return lateralMeters >= 0.0 ? NameSide.Right : NameSide.Left;
    }

    private static string CombineLimb(NameSide side, NameZoneClass limbClass)
    {
        bool left = side == NameSide.Left;
        switch (limbClass)
        {
            case NameZoneClass.UpperArm: return left ? FineLeftUpperArm : FineRightUpperArm;
            case NameZoneClass.Forearm: return left ? FineLeftForearm : FineRightForearm;
            case NameZoneClass.Thigh: return left ? FineLeftThigh : FineRightThigh;
            default: return left ? FineLeftCalf : FineRightCalf;
        }
    }

    private static bool TryClassifyWord(string word, out NameZoneClass zone) => WordZones.TryGetValue(word, out zone);

    private static void ParseNameHints(string? hitboxName, out NameZoneClass? zoneClass, out NameSide? side)
    {
        zoneClass = null;
        side = null;

        List<string> tokens = TokenizeName(hitboxName);
        if (tokens.Count == 0)
            return;

        bool[] consumedZone = new bool[tokens.Count];
        NameZoneClass? foundZone = null;
        bool zoneAmbiguous = false;
        bool hasLeft = false;
        bool hasRight = false;

        void RecordZone(NameZoneClass z)
        {
            if (zoneAmbiguous) return;
            if (!foundZone.HasValue)
            {
                foundZone = z;
            }
            else if (foundZone.Value != z)
            {
                zoneAmbiguous = true;
                foundZone = null;
            }
        }

        // 先匹配双词组合（前臂/小臂先于大臂，大腿先于小腿），避免被单词规则误拆
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            string a = tokens[i];
            string b = tokens[i + 1];
            NameZoneClass? pair = null;

            if (a == "upper" && (b == "body" || b == "torso" || b == "chest" || b == "spine"))
                pair = NameZoneClass.Chest;
            else if (a == "lower" && (b == "body" || b == "torso" || b == "spine"))
                pair = NameZoneClass.Stomach;
            else if ((a == "fore" || a == "lower") && (b == "arm" || b == "arms"))
                pair = NameZoneClass.Forearm;
            else if (a == "upper" && (b == "arm" || b == "arms"))
                pair = NameZoneClass.UpperArm;
            else if ((a == "upper" || a == "up") && (b == "leg" || b == "legs"))
                pair = NameZoneClass.Thigh;
            else if (a == "lower" && (b == "leg" || b == "legs"))
                pair = NameZoneClass.Calf;

            if (pair.HasValue)
            {
                RecordZone(pair.Value);
                consumedZone[i] = true;
                consumedZone[i + 1] = true;
                i++;
            }
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];

            // 左右侧独立词元
            if (t == "left" || t == "l")
            {
                hasLeft = true;
                continue;
            }
            if (t == "right" || t == "r")
            {
                hasRight = true;
                continue;
            }

            if (consumedZone[i])
                continue;

            // spine：Spine / Spine1 为腹部，Spine2 及以上为胸部
            if (t == "spine")
            {
                bool upperSpine = false;
                if (i + 1 < tokens.Count && int.TryParse(tokens[i + 1], out int spineIndex) && spineIndex >= 2)
                    upperSpine = true;
                RecordZone(upperSpine ? NameZoneClass.Chest : NameZoneClass.Stomach);
                continue;
            }

            // 全小写黏连形式（如 "leftarm" / "rightleg" / "leftforearm"）
            if (t.Length > 4 && t.StartsWith("left", StringComparison.Ordinal) && TryClassifyWord(t.Substring(4), out NameZoneClass leftZone))
            {
                hasLeft = true;
                RecordZone(leftZone);
                continue;
            }
            if (t.Length > 5 && t.StartsWith("right", StringComparison.Ordinal) && TryClassifyWord(t.Substring(5), out NameZoneClass rightZone))
            {
                hasRight = true;
                RecordZone(rightZone);
                continue;
            }

            if (TryClassifyWord(t, out NameZoneClass z))
                RecordZone(z);
        }

        zoneClass = zoneAmbiguous ? null : foundZone;
        if (hasLeft && !hasRight)
            side = NameSide.Left;
        else if (hasRight && !hasLeft)
            side = NameSide.Right;
    }
}
