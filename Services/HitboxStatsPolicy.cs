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
    public HitboxCoarse Coarse { get; }

    /// <summary>
    /// 细分区名称（<c>head</c> / <c>chest</c> / <c>stomach</c> / <c>left_arm</c> / <c>right_arm</c> / <c>left_leg</c> / <c>right_leg</c>）；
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
///   1. 游戏原生粗分区（<see cref="HitboxCoarse"/>）始终为权威结果，细分区必须与之一致：
///      <c>Head</c> 仅允许 <c>head</c>；<c>Body</c> 仅允许 <c>chest</c> / <c>stomach</c>；
///      <c>Limb</c> 仅允许 <c>left_arm</c> / <c>right_arm</c> / <c>left_leg</c> / <c>right_leg</c>。
///   2. 优先使用 Hitbox 名称分词（忽略大小写、按非字母数字与驼峰拆分），仅在与原生粗分区一致时采纳。
///   3. 名称未提供左右侧（或名称不可识别 / 与原生粗分区冲突）时，按几何提示回退：
///      - 横向偏移 <c>LateralMeters</c>（受击者局部 +X = 受击者右侧）：<c>|x| &lt; 0.04 m</c> 视为中心死区无左右；
///      - 躯干高度 <c>HeightRatio</c>：<c>&gt;= 0.62</c> 判为 <c>chest</c>，否则判为 <c>stomach</c>；
///      - 四肢高度 <c>HeightRatio</c>：<c>&lt; 0.50</c> 判为腿部，否则判为手臂，并结合横向偏移判左右；无法判左右则仅计粗分区。
///   4. 任何缺失 / NaN / Infinity / 乱码输入均不抛出异常，安全降级为 <c>(nativeCoarse, null, "native")</c>。
/// </summary>
public static class HitboxStatsPolicy
{
    /// <summary>躯干细分区高度阈值：相对身高比例 <c>&gt;= 0.62</c> 判为胸部（chest），否则判为腹部（stomach）。</summary>
    public const double ChestHeightThreshold = 0.62;

    /// <summary>四肢无名称回退高度阈值：相对身高比例 <c>&lt; 0.50</c> 判为腿部（leg），否则判为手臂（arm）。</summary>
    public const double LimbLegHeightThreshold = 0.50;

    /// <summary>受击者局部横向中心死区半径（米）：<c>|LateralMeters| &lt; 0.04</c> 时视为无法可靠区分左右侧。</summary>
    public const double LateralDeadZoneMeters = 0.04;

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
    public const string FineLeftArm = "left_arm";
    public const string FineRightArm = "right_arm";
    public const string FineLeftLeg = "left_leg";
    public const string FineRightLeg = "right_leg";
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

    public static readonly string[] AllFineZones =
    {
        FineHead,
        FineChest,
        FineStomach,
        FineLeftArm,
        FineRightArm,
        FineLeftLeg,
        FineRightLeg,
        FineUnknown,
    };

    private enum NameZoneClass
    {
        Head,
        Chest,
        Stomach,
        Arm,
        Leg,
    }

    private enum NameSide
    {
        Left,
        Right,
    }

    private static readonly HashSet<string> HeadTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "head", "skull", "neck", "cranium", "face",
    };

    private static readonly HashSet<string> ChestTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "chest", "spine", "torso", "ribs", "rib", "ribcage", "upperbody", "upperchest", "thorax", "pectoral",
    };

    private static readonly HashSet<string> StomachTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "stomach", "belly", "abdomen", "abdominal", "hips", "hip", "pelvis", "pelvic", "lowerbody", "waist", "groin", "gut",
    };

    private static readonly HashSet<string> ArmTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "arm", "arms", "shoulder", "forearm", "elbow", "hand", "wrist", "bicep", "upperarm", "lowerarm", "clavicle",
    };

    private static readonly HashSet<string> LegTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "leg", "legs", "thigh", "calf", "shin", "knee", "foot", "feet", "ankle", "upperleg", "lowerleg",
    };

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

    /// <summary>是否为 7 个有效细分区之一（不含 <c>unknown</c>）。</summary>
    public static bool IsCanonicalFineZone(string? fineZone)
    {
        return fineZone == FineHead
            || fineZone == FineChest
            || fineZone == FineStomach
            || fineZone == FineLeftArm
            || fineZone == FineRightArm
            || fineZone == FineLeftLeg
            || fineZone == FineRightLeg;
    }

    /// <summary>判断双精度浮点数是否有限（兼容 net48，替代 <c>double.IsFinite</c>）。</summary>
    public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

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
    /// 根据权威原生粗分区与可选细分区提示，推导细分区及推导来源。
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
        bool hasHeight = IsFinite(hint.HeightRatio);

        switch (nativeCoarse)
        {
            case HitboxCoarse.Head:
            {
                // 原生爆头唯一对应 head；若名称一致标为 name，名称冲突或不可识别时仍以原生权威回落为 head(native)
                if (nameZone == NameZoneClass.Head)
                    return new HitboxClassification(HitboxCoarse.Head, FineHead, SourceName);
                return new HitboxClassification(HitboxCoarse.Head, FineHead, SourceNative);
            }

            case HitboxCoarse.Body:
            {
                // 第 1 步：仅采纳与 Body 一致的胸/腹名称词元
                if (nameZone == NameZoneClass.Chest)
                    return new HitboxClassification(HitboxCoarse.Body, FineChest, SourceName);
                if (nameZone == NameZoneClass.Stomach)
                    return new HitboxClassification(HitboxCoarse.Body, FineStomach, SourceName);

                // 第 3 步：几何高度回退
                if (hasHeight)
                {
                    string zone = hint.HeightRatio >= ChestHeightThreshold ? FineChest : FineStomach;
                    return new HitboxClassification(HitboxCoarse.Body, zone, SourceGeometry);
                }

                return new HitboxClassification(HitboxCoarse.Body, null, SourceNative);
            }

            case HitboxCoarse.Limb:
            {
                // 第 1 步：仅采纳与 Limb 一致的臂/腿名称词元
                if (nameZone == NameZoneClass.Arm || nameZone == NameZoneClass.Leg)
                {
                    if (nameSide.HasValue)
                        return new HitboxClassification(HitboxCoarse.Limb, CombineLimb(nameSide.Value, nameZone.Value), SourceName);

                    // 第 2 步：名称给出臂/腿但无左右，按受击者局部横向偏移判定左右
                    NameSide? lateralSide = DeriveSideFromLateral(hint.LateralMeters);
                    if (lateralSide.HasValue)
                        return new HitboxClassification(HitboxCoarse.Limb, CombineLimb(lateralSide.Value, nameZone.Value), SourceGeometry);

                    return new HitboxClassification(HitboxCoarse.Limb, null, SourceNative);
                }

                // 第 3 步：无有效四肢名称时，结合高度（<0.50 腿 / 否则臂）与横向偏移（死区外）推导
                if (!hasHeight)
                    return new HitboxClassification(HitboxCoarse.Limb, null, SourceNative);

                NameSide? fallbackSide = DeriveSideFromLateral(hint.LateralMeters);
                if (!fallbackSide.HasValue)
                    return new HitboxClassification(HitboxCoarse.Limb, null, SourceNative);

                NameZoneClass geoLimb = hint.HeightRatio < LimbLegHeightThreshold
                    ? NameZoneClass.Leg
                    : NameZoneClass.Arm;
                return new HitboxClassification(HitboxCoarse.Limb, CombineLimb(fallbackSide.Value, geoLimb), SourceGeometry);
            }

            default:
                return new HitboxClassification(HitboxCoarse.Body, null, SourceNative);
        }
    }

    private static NameSide? DeriveSideFromLateral(double lateralMeters)
    {
        if (!IsFinite(lateralMeters))
            return null;
        if (Math.Abs(lateralMeters) < LateralDeadZoneMeters)
            return null;
        // 受击者局部坐标 +X 为受击者右侧，-X 为受击者左侧
        return lateralMeters < 0.0 ? NameSide.Left : NameSide.Right;
    }

    private static string CombineLimb(NameSide side, NameZoneClass limbClass)
    {
        if (limbClass == NameZoneClass.Arm)
            return side == NameSide.Left ? FineLeftArm : FineRightArm;
        return side == NameSide.Left ? FineLeftLeg : FineRightLeg;
    }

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

        // 先匹配双词组合（如 UpperBody / LowerBody / LowerSpine / ForeArm / UpLeg），避免被单词规则误拆
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            string a = tokens[i];
            string b = tokens[i + 1];

            if (a == "upper" && (b == "body" || b == "torso" || b == "chest" || b == "spine"))
            {
                RecordZone(NameZoneClass.Chest);
                consumedZone[i] = true;
                consumedZone[i + 1] = true;
                i++;
            }
            else if (a == "lower" && (b == "body" || b == "torso" || b == "spine"))
            {
                RecordZone(NameZoneClass.Stomach);
                consumedZone[i] = true;
                consumedZone[i + 1] = true;
                i++;
            }
            else if ((a == "fore" || a == "upper" || a == "lower") && (b == "arm" || b == "arms"))
            {
                RecordZone(NameZoneClass.Arm);
                consumedZone[i] = true;
                consumedZone[i + 1] = true;
                i++;
            }
            else if ((a == "upper" || a == "lower" || a == "up") && (b == "leg" || b == "legs"))
            {
                RecordZone(NameZoneClass.Leg);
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

            // 全小写黏连形式（如 "leftarm" / "rightleg"）
            if (t.Length > 4 && t.StartsWith("left", StringComparison.Ordinal))
            {
                string rest = t.Substring(4);
                if (ArmTokens.Contains(rest))
                {
                    hasLeft = true;
                    RecordZone(NameZoneClass.Arm);
                    continue;
                }
                if (LegTokens.Contains(rest))
                {
                    hasLeft = true;
                    RecordZone(NameZoneClass.Leg);
                    continue;
                }
            }
            else if (t.Length > 5 && t.StartsWith("right", StringComparison.Ordinal))
            {
                string rest = t.Substring(5);
                if (ArmTokens.Contains(rest))
                {
                    hasRight = true;
                    RecordZone(NameZoneClass.Arm);
                    continue;
                }
                if (LegTokens.Contains(rest))
                {
                    hasRight = true;
                    RecordZone(NameZoneClass.Leg);
                    continue;
                }
            }

            if (HeadTokens.Contains(t))
                RecordZone(NameZoneClass.Head);
            else if (ChestTokens.Contains(t))
                RecordZone(NameZoneClass.Chest);
            else if (StomachTokens.Contains(t))
                RecordZone(NameZoneClass.Stomach);
            else if (ArmTokens.Contains(t))
                RecordZone(NameZoneClass.Arm);
            else if (LegTokens.Contains(t))
                RecordZone(NameZoneClass.Leg);
        }

        zoneClass = zoneAmbiguous ? null : foundZone;
        if (hasLeft && !hasRight)
            side = NameSide.Left;
        else if (hasRight && !hasLeft)
            side = NameSide.Right;
    }
}
