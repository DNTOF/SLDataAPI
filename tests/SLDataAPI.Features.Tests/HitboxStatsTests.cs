// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class HitboxStatsTests : IDisposable
{
    public HitboxStatsTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    // ──────────────────── 1. 名称分词与名称分类 ────────────────────

    [Theory]
    // SCP:SL 14.2.x 实机 9 枪样本（原生粗分区 + 真实骨骼名；Arm.L / Arm.R 原生为 Body）
    [InlineData(HitboxCoarse.Head, "Head", "head", "name")]
    [InlineData(HitboxCoarse.Body, "Chest", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Hip", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Arm.L", "left_upper_arm", "name")]
    [InlineData(HitboxCoarse.Body, "Arm.R", "right_upper_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "Thigh.L", "left_thigh", "name")]
    [InlineData(HitboxCoarse.Limb, "Thigh.R", "right_thigh", "name")]
    [InlineData(HitboxCoarse.Limb, "leg.L", "left_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "leg.R", "right_calf", "name")]
    // 小臂 / 手（猜测命名，先于大臂匹配）
    [InlineData(HitboxCoarse.Body, "ForeArm.L", "left_forearm", "name")]
    [InlineData(HitboxCoarse.Body, "ForeArm.R", "right_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "Hand.R", "right_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "Hand.L", "left_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "mixamorig:LeftForeArm", "left_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "LowerArm_R", "right_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "lowerarm.L", "left_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "R_Hand", "right_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "Wrist.L", "left_forearm", "name")]
    [InlineData(HitboxCoarse.Limb, "Elbow.R", "right_forearm", "name")]
    // 大臂
    [InlineData(HitboxCoarse.Limb, "Left_Arm", "left_upper_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "LArm", "left_upper_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "leftarm", "left_upper_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "UpperArm.R", "right_upper_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "Upper_Arm_L", "left_upper_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "LeftShoulder", "left_upper_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "Bicep.R", "right_upper_arm", "name")]
    // 大腿（先于小腿 / leg 匹配）
    [InlineData(HitboxCoarse.Limb, "mixamorig:RightUpLeg", "right_thigh", "name")]
    [InlineData(HitboxCoarse.Limb, "RightThigh", "right_thigh", "name")]
    [InlineData(HitboxCoarse.Limb, "UpperLeg.L", "left_thigh", "name")]
    [InlineData(HitboxCoarse.Limb, "Upper_Leg_R", "right_thigh", "name")]
    // 小腿 / 脚
    [InlineData(HitboxCoarse.Limb, "R_Leg", "right_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "legR", "right_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "RLeg", "right_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "rightleg", "right_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "L_Foot", "left_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "Calf.L", "left_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "Shin.R", "right_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "LowerLeg.L", "left_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "Knee.R", "right_calf", "name")]
    [InlineData(HitboxCoarse.Limb, "Ankle.L", "left_calf", "name")]
    // 头
    [InlineData(HitboxCoarse.Head, "Skull_Hitbox", "head", "name")]
    [InlineData(HitboxCoarse.Head, "Neck1", "head", "name")]
    // 胸
    [InlineData(HitboxCoarse.Body, "Spine2", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "UpperBody", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "upperbody", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "UpperChest", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Chest_Collider", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Ribs", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Torso", "chest", "name")]
    // 腹 / 胯
    [InlineData(HitboxCoarse.Body, "Spine", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Hips", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Pelvis", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Waist", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "LowerBody", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "lowerbody", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "LowerSpine", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Stomach", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Abdomen", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Belly", "stomach", "name")]
    public void Classify_NameTokens_MatchesExpectedFineZone(
        HitboxCoarse nativeCoarse,
        string hitboxName,
        string expectedFine,
        string expectedSource)
    {
        var hint = new HitboxFineHint(hitboxName);
        HitboxClassification res = HitboxStatsPolicy.Classify(nativeCoarse, hint);

        Assert.Equal(nativeCoarse, res.Coarse);
        Assert.Equal(expectedFine, res.FineZone);
        Assert.Equal(expectedSource, res.Source);
    }

    [Theory]
    [InlineData("garbage_xyz_123")]
    [InlineData("!!!@@@###")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Classify_GarbageOrEmptyName_WithoutGeometry_FallsBackSafely(string? hitboxName)
    {
        var hint = new HitboxFineHint(hitboxName);

        var bodyRes = HitboxStatsPolicy.Classify(HitboxCoarse.Body, hint);
        Assert.Equal(HitboxCoarse.Body, bodyRes.Coarse);
        Assert.Null(bodyRes.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, bodyRes.Source);

        var limbRes = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, hint);
        Assert.Equal(HitboxCoarse.Limb, limbRes.Coarse);
        Assert.Null(limbRes.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, limbRes.Source);

        // 原生爆头即使名称为空/乱码，有 hint 时仍权威归入 head (native)
        var headRes = HitboxStatsPolicy.Classify(HitboxCoarse.Head, hint);
        Assert.Equal(HitboxCoarse.Head, headRes.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineHead, headRes.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, headRes.Source);
    }

    [Fact]
    public void Classify_VeryLongGarbageAndAmbiguousTokens_NeverThrows()
    {
        string huge = new string('x', 5000) + "_Left_Arm";
        var resHuge = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint(huge));
        Assert.Equal(HitboxCoarse.Limb, resHuge.Coarse);
        Assert.Null(resHuge.FineZone);

        // 名称同时含 left 与 right -> 左右冲突，回退几何横向偏移
        var resBothSides = HitboxStatsPolicy.Classify(
            HitboxCoarse.Limb,
            new HitboxFineHint("Left_Right_Arm", 0, 0.70, 0.25));
        Assert.Equal(HitboxStatsPolicy.FineRightUpperArm, resBothSides.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, resBothSides.Source);

        // 名称同时含 chest 与 stomach -> 部位冲突，回退几何高度
        var resBothBody = HitboxStatsPolicy.Classify(
            HitboxCoarse.Body,
            new HitboxFineHint("Chest_Stomach", 0, 0.40, 0.0));
        Assert.Equal(HitboxStatsPolicy.FineStomach, resBothBody.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, resBothBody.Source);
    }

    // ──────────────────── 2. 几何回退（高度比例 + 局部横向偏移 + 死区 + NaN） ────────────────────

    [Theory]
    [InlineData(0.62, "chest")]   // 阈值边界 >= 0.62
    [InlineData(0.80, "chest")]
    [InlineData(1.00, "chest")]
    [InlineData(0.619, "stomach")]
    [InlineData(0.45, "stomach")]
    [InlineData(0.00, "stomach")]
    public void Classify_BodyGeometryFallback_UsesChestHeightThreshold(double heightRatio, string expectedFine)
    {
        var hint = new HitboxFineHint("Collider_0", 0, heightRatio, 0.0);
        var (coarse, fine, source) = HitboxStatsPolicy.Classify(HitboxCoarse.Body, hint);

        Assert.Equal(HitboxCoarse.Body, coarse);
        Assert.Equal(expectedFine, fine);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, source);
    }

    [Theory]
    [InlineData(0.80, -0.20, "left_upper_arm")]
    [InlineData(0.64, -0.04, "left_upper_arm")]   // 高度边界 0.64 -> 大臂
    [InlineData(0.80, 0.20, "right_upper_arm")]
    [InlineData(0.64, 0.0, "right_upper_arm")]    // lateral >= 0 -> 右侧
    [InlineData(0.639, -0.20, "left_forearm")]    // 高度 [0.50, 0.64) -> 小臂
    [InlineData(0.50, -0.04, "left_forearm")]     // 高度边界 0.50 -> 手臂
    [InlineData(0.55, 0.20, "right_forearm")]
    [InlineData(0.50, 0.04, "right_forearm")]
    [InlineData(0.499, -0.20, "left_thigh")]      // 高度 < 0.50 -> 腿；>= 0.28 -> 大腿
    [InlineData(0.28, -0.10, "left_thigh")]       // 大腿边界 0.28
    [InlineData(0.40, 0.12, "right_thigh")]
    [InlineData(0.279, 0.20, "right_calf")]       // 高度 < 0.28 -> 小腿
    [InlineData(0.17, -0.13, "left_calf")]
    [InlineData(0.20, 0.12, "right_calf")]
    public void Classify_LimbGeometryFallback_ClassifiesArmLegAndSide(
        double heightRatio,
        double lateralMeters,
        string expectedFine)
    {
        var hint = new HitboxFineHint("", 0, heightRatio, lateralMeters);
        var (coarse, fine, source) = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, hint);

        Assert.Equal(HitboxCoarse.Limb, coarse);
        Assert.Equal(expectedFine, fine);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, source);
    }

    [Theory]
    [InlineData(0.70, -0.20, "left_upper_arm")]
    [InlineData(0.60, 0.18, "right_upper_arm")]   // 阈值边界：|x| >= 0.18、高度 >= 0.60 -> 大臂
    [InlineData(0.85, 0.30, "right_upper_arm")]   // 高度上界 0.85 含
    [InlineData(0.599, -0.18, "left_forearm")]    // 高度 [0.45, 0.60) -> 小臂
    [InlineData(0.45, 0.25, "right_forearm")]     // 高度下界 0.45 含
    [InlineData(0.70, -0.179, "chest")]           // |x| < 0.18 -> 回到躯干
    [InlineData(0.449, 0.30, "stomach")]          // 高度 < 0.45 -> 躯干
    [InlineData(0.851, 0.30, "chest")]            // 高度 > 0.85 -> 躯干
    public void Classify_BodyGeometryFallback_DetectsArmsByLateralAndHeight(
        double heightRatio,
        double lateralMeters,
        string expectedFine)
    {
        var hint = new HitboxFineHint("Collider_0", 0, heightRatio, lateralMeters);
        var (coarse, fine, source) = HitboxStatsPolicy.Classify(HitboxCoarse.Body, hint);

        Assert.Equal(HitboxCoarse.Body, coarse);
        Assert.Equal(expectedFine, fine);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, source);
    }

    [Theory]
    [InlineData("Forearm", -0.15, "left_forearm")]
    [InlineData("Hand", 0.18, "right_forearm")]
    [InlineData("Arm", -0.30, "left_upper_arm")]
    [InlineData("Thigh", -0.10, "left_thigh")]
    [InlineData("Calf", 0.12, "right_calf")]
    [InlineData("Leg", 0.0, "right_calf")]        // lateral >= 0 -> 右侧
    public void Classify_LimbNameWithoutSide_UsesLateralMeters(
        string hitboxName,
        double lateralMeters,
        string expectedFine)
    {
        // 即使 heightRatio 为 NaN，只要名称给出肢体且横向偏移有限即可推导左右
        var hint = new HitboxFineHint(hitboxName, 2, double.NaN, lateralMeters);
        var (coarse, fine, source) = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, hint);

        Assert.Equal(HitboxCoarse.Limb, coarse);
        Assert.Equal(expectedFine, fine);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, source);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Classify_LimbNonFiniteLateral_FallsBackToCoarseOnly(double lateralMeters)
    {
        // 无名称四肢
        var resNoName = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("", 0, 0.30, lateralMeters));
        Assert.Equal(HitboxCoarse.Limb, resNoName.Coarse);
        Assert.Null(resNoName.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, resNoName.Source);

        // 有臂/腿名称但无左右词元
        var resNamed = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("Arm", 0, 0.70, lateralMeters));
        Assert.Equal(HitboxCoarse.Limb, resNamed.Coarse);
        Assert.Null(resNamed.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, resNamed.Source);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Classify_NonFiniteHeightRatio_FallsBackSafely(double heightRatio)
    {
        var bodyRes = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("", 0, heightRatio, 0.10));
        Assert.Null(bodyRes.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, bodyRes.Source);

        var limbRes = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("", 0, heightRatio, 0.25));
        Assert.Null(limbRes.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, limbRes.Source);
    }

    [Fact]
    public void Classify_RealShots_CoarseStaysFaithfulToNativeHitboxType()
    {
        // 14.2.x 实机校准：Arm.L / Arm.R 原生为 Body，粗分区必须保持 body，细分区改按骨骼名判为大臂
        var armL = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("Arm.L", 5, 0.6917, -0.2299));
        Assert.Equal(HitboxCoarse.Body, armL.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineLeftUpperArm, armL.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceName, armL.Source);

        var armR = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("Arm.R", 7, 0.6824, 0.2344));
        Assert.Equal(HitboxCoarse.Body, armR.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineRightUpperArm, armR.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceName, armR.Source);

        // 未知命名时同样的几何也应落在大臂（|x| >= 0.18、高度 0.68/0.69 >= 0.60）
        var geoL = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("???", 5, 0.6917, -0.2299));
        Assert.Equal(HitboxStatsPolicy.FineLeftUpperArm, geoL.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, geoL.Source);
        var geoR = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("???", 7, 0.6824, 0.2344));
        Assert.Equal(HitboxStatsPolicy.FineRightUpperArm, geoR.FineZone);

        // 其余实机样本的几何回退也应落在对应分区
        Assert.Equal(HitboxStatsPolicy.FineChest, HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("?", 2, 0.747, -0.0142)).FineZone);
        Assert.Equal(HitboxStatsPolicy.FineStomach, HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("?", 0, 0.5408, 0.0184)).FineZone);
        Assert.Equal(HitboxStatsPolicy.FineLeftThigh, HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("?", 9, 0.4158, -0.115)).FineZone);
        Assert.Equal(HitboxStatsPolicy.FineRightThigh, HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("?", 12, 0.3902, 0.1265)).FineZone);
        Assert.Equal(HitboxStatsPolicy.FineRightCalf, HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("?", 13, 0.1738, 0.1762)).FineZone);
        Assert.Equal(HitboxStatsPolicy.FineLeftCalf, HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("?", 10, 0.1714, -0.1304)).FineZone);
    }

    // ──────────────────── 3. 原生权威冲突与无 Hint 降级 ────────────────────

    [Fact]
    public void Classify_NativeAuthoritativeConflict_NeverOverridesNativeCoarse()
    {
        // 名称说是 Chest，但原生是 Headshot => 强制 head (native)
        var headConflict = HitboxStatsPolicy.Classify(HitboxCoarse.Head, new HitboxFineHint("Chest", 1, 0.65, 0.0));
        Assert.Equal(HitboxCoarse.Head, headConflict.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineHead, headConflict.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, headConflict.Source);

        // 明确解剖名称优先于原生粗分区得到细分区，但 coarse 始终保持原生值
        var bodyNamedArm = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("Left_Arm"));
        Assert.Equal(HitboxCoarse.Body, bodyNamedArm.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineLeftUpperArm, bodyNamedArm.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceName, bodyNamedArm.Source);

        var bodyNamedHead = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("Head", 0, 0.85, 0.0));
        Assert.Equal(HitboxCoarse.Body, bodyNamedHead.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineHead, bodyNamedHead.FineZone);

        var limbNamedChest = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("Chest", 0, 0.30, -0.25));
        Assert.Equal(HitboxCoarse.Limb, limbNamedChest.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineChest, limbNamedChest.FineZone);

        // 名称不可识别时才走几何回退，且 coarse 不变
        var limbGeo = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("Collider", 0, 0.30, -0.25));
        Assert.Equal(HitboxCoarse.Limb, limbGeo.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineLeftThigh, limbGeo.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, limbGeo.Source);

        // 无几何的 Body + 无名称 => 仅粗分区
        var bodyBare = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("garbage"));
        Assert.Equal(HitboxCoarse.Body, bodyBare.Coarse);
        Assert.Null(bodyBare.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, bodyBare.Source);
    }

    [Fact]
    public void Classify_NullHint_AlwaysReturnsCoarseOnlyNative()
    {
        foreach (HitboxCoarse c in new[] { HitboxCoarse.Head, HitboxCoarse.Body, HitboxCoarse.Limb })
        {
            var res = HitboxStatsPolicy.Classify(c, null);
            Assert.Equal(c, res.Coarse);
            Assert.Null(res.FineZone);
            Assert.Equal(HitboxStatsPolicy.SourceNative, res.Source);
        }
    }

    // ──────────────────── 4. 汇总一致性、百分比、爆头率与粒度 ────────────────────

    [Fact]
    public void Service_RollupConsistency_FineSumsToCoarseAndPercentagesSumTo100()
    {
        var svc = new HitboxStatsService();
        var atk = new HitboxPlayerKey(1, "u1@steam", "Shooter");
        var vic = new HitboxPlayerKey(2, "u2@steam", "Target");

        // 覆盖 11 个解剖细分区中的 9 个（其中 Arm.L / Arm.R 原生粗分区为 Body）
        svc.RecordHit(atk, vic, "GunE11SR", 80.0, HitboxCoarse.Head, new HitboxFineHint("Head"));
        svc.RecordHit(atk, vic, "GunE11SR", 40.0, HitboxCoarse.Body, new HitboxFineHint("Chest"));
        svc.RecordHit(atk, vic, "GunE11SR", 35.0, HitboxCoarse.Body, new HitboxFineHint("Hip"));
        svc.RecordHit(atk, vic, "GunE11SR", 25.0, HitboxCoarse.Body, new HitboxFineHint("Arm.L", 5, 0.6917, -0.2299));
        svc.RecordHit(atk, vic, "GunE11SR", 25.0, HitboxCoarse.Body, new HitboxFineHint("Arm.R", 7, 0.6824, 0.2344));
        svc.RecordHit(atk, vic, "GunE11SR", 20.0, HitboxCoarse.Limb, new HitboxFineHint("Thigh.L"));
        svc.RecordHit(atk, vic, "GunE11SR", 20.0, HitboxCoarse.Limb, new HitboxFineHint("leg.R"));

        JObject snapFine = svc.BuildSnapshot(enabled: true, fineCaptureStatus: "active", roundStarted: true);
        JObject sumFine = (JObject)snapFine["summary"]!;

        Assert.Equal("fine", (string)sumFine["granularity"]!);
        Assert.Equal(7, (int)sumFine["total_hits"]!);
        Assert.Equal(7, (int)sumFine["fine_hits"]!);
        Assert.Equal(0, (int)sumFine["coarse_only_hits"]!);
        Assert.Equal(245.0, (double)sumFine["total_damage"]!);
        Assert.Equal(14.3, (double)sumFine["headshot_rate"]!); // 1 / 7 = 14.2857%

        JArray byWeapon = (JArray)sumFine["by_weapon"]!;
        Assert.Single(byWeapon);
        Assert.Equal("GunE11SR", (string)byWeapon[0]["weapon"]!);
        Assert.Equal(7, (int)byWeapon[0]["hits"]!);
        Assert.Equal(245.0, (double)byWeapon[0]["damage"]!);
        Assert.Equal(1, (int)byWeapon[0]["headshots"]!);
        Assert.Equal(14.3, (double)byWeapon[0]["headshot_rate"]!);

        JObject coarse = (JObject)sumFine["coarse"]!;
        JObject fine = (JObject)sumFine["fine"]!;

        // 粗分区忠实于原生：Arm.L / Arm.R 仍计入 body（4 枪），limb 仅两枪腿
        Assert.Equal(1, (int)coarse["head"]!["hits"]!);
        Assert.Equal(4, (int)coarse["body"]!["hits"]!);
        Assert.Equal(2, (int)coarse["limb"]!["hits"]!);
        Assert.Equal(125.0, (double)coarse["body"]!["damage"]!);

        // 细分区按解剖名：手臂不再被并入胸部
        Assert.Equal(1, (int)fine["head"]!["hits"]!);
        Assert.Equal(1, (int)fine["chest"]!["hits"]!);
        Assert.Equal(1, (int)fine["stomach"]!["hits"]!);
        Assert.Equal(1, (int)fine["left_upper_arm"]!["hits"]!);
        Assert.Equal(1, (int)fine["right_upper_arm"]!["hits"]!);
        Assert.Equal(0, (int)fine["left_forearm"]!["hits"]!);
        Assert.Equal(0, (int)fine["right_forearm"]!["hits"]!);
        Assert.Equal(1, (int)fine["left_thigh"]!["hits"]!);
        Assert.Equal(1, (int)fine["right_calf"]!["hits"]!);
        Assert.Equal(0, (int)fine["right_thigh"]!["hits"]!);
        Assert.Equal(0, (int)fine["left_calf"]!["hits"]!);
        Assert.Equal(25.0, (double)fine["left_upper_arm"]!["damage"]!);
        Assert.Equal(7, AllFineHits(fine));

        // 百分比求和约等于 100%（允许 1 位小数舍入误差）
        double coarseHitPctSum = HitboxStatsPolicy.AllCoarseZones.Sum(z => (double)coarse[z]!["hit_percent"]!);
        double coarseDmgPctSum = HitboxStatsPolicy.AllCoarseZones.Sum(z => (double)coarse[z]!["damage_percent"]!);
        double fineHitPctSum = HitboxStatsPolicy.AllFineZones.Sum(z => (double)fine[z]!["hit_percent"]!);
        double fineDmgPctSum = HitboxStatsPolicy.AllFineZones.Sum(z => (double)fine[z]!["damage_percent"]!);

        Assert.InRange(coarseHitPctSum, 99.7, 100.3);
        Assert.InRange(coarseDmgPctSum, 99.7, 100.3);
        Assert.InRange(fineHitPctSum, 99.5, 100.5);
        Assert.InRange(fineDmgPctSum, 99.5, 100.5);

        // 再加入无细分区命中（body-only 与 limb 死区）-> granularity 变为 mixed，粗分区仍包含细分区+仅粗分区
        svc.RecordHit(atk, vic, "GunE11SR", 30.0, HitboxCoarse.Body, null);
        svc.RecordHit(atk, vic, "GunE11SR", 15.0, HitboxCoarse.Limb, new HitboxFineHint("Arm", 0, 0.7, double.NaN));

        JObject snapMixed = svc.BuildSnapshot(enabled: true, fineCaptureStatus: "active", roundStarted: true);
        JObject sumMixed = (JObject)snapMixed["summary"]!;
        Assert.Equal("mixed", (string)sumMixed["granularity"]!);
        Assert.Equal(9, (int)sumMixed["total_hits"]!);
        Assert.Equal(7, (int)sumMixed["fine_hits"]!);
        Assert.Equal(2, (int)sumMixed["coarse_only_hits"]!);

        JObject mixedCoarse = (JObject)sumMixed["coarse"]!;
        JObject mixedFine = (JObject)sumMixed["fine"]!;
        Assert.Equal(5, (int)mixedCoarse["body"]!["hits"]!);   // Chest、Hip、Arm.L、Arm.R + 1 条无细分区
        Assert.Equal(3, (int)mixedCoarse["limb"]!["hits"]!);   // 2 条腿 + 1 条无左右侧的 Arm
        Assert.Equal(7, AllFineHits(mixedFine));

        // fine 百分比仍以 fine_hits 为分母，总和约 100%，且每项在 [0, 100]
        double mixedFinePctSum = HitboxStatsPolicy.AllFineZones.Sum(z => (double)mixedFine[z]!["hit_percent"]!);
        Assert.InRange(mixedFinePctSum, 99.5, 100.5);
        foreach (string z in HitboxStatsPolicy.AllFineZones)
        {
            Assert.InRange((double)mixedFine[z]!["hit_percent"]!, 0.0, 100.0);
            Assert.InRange((double)mixedFine[z]!["damage_percent"]!, 0.0, 100.0);
        }
    }

    private static int AllFineHits(JObject fine)
    {
        int sum = 0;
        foreach (string z in HitboxStatsPolicy.AllFineZones)
            sum += (int)fine[z]!["hits"]!;
        return sum;
    }

    [Fact]
    public void Service_CoarseOnlyMode_ReportsCoarseGranularityAndZeroFine()
    {
        var svc = new HitboxStatsService();
        var a = new HitboxPlayerKey(1, "a@steam", "A");
        var b = new HitboxPlayerKey(2, "b@steam", "B");

        svc.RecordHit(a, b, "GunCOM15", 50.0, HitboxCoarse.Head, null);
        svc.RecordHit(a, b, "GunCOM15", 25.0, HitboxCoarse.Body, null);
        svc.RecordHit(a, b, "GunCOM15", 25.0, HitboxCoarse.Limb, null);

        JObject snap = svc.BuildSnapshot(enabled: true, fineCaptureStatus: "unavailable", roundStarted: true);
        Assert.Equal("unavailable", (string)snap["fine_capture"]!);
        JObject sum = (JObject)snap["summary"]!;
        Assert.Equal("coarse", (string)sum["granularity"]!);
        Assert.Equal(3, (int)sum["total_hits"]!);
        Assert.Equal(0, (int)sum["fine_hits"]!);
        Assert.Equal(3, (int)sum["coarse_only_hits"]!);
        Assert.Equal(33.3, (double)sum["headshot_rate"]!);

        JObject fine = (JObject)sum["fine"]!;
        foreach (string z in HitboxStatsPolicy.AllFineZones)
        {
            Assert.Equal(0, (int)fine[z]!["hits"]!);
            Assert.Equal(0.0, (double)fine[z]!["hit_percent"]!);
        }
    }

    // ──────────────────── 5. 多玩家 Dealt / Taken、UserId 主键、昵称更新 ────────────────────

    [Fact]
    public void Service_DealtTakenAggregation_AndUserIdKeyingWithNicknameUpdate()
    {
        var svc = new HitboxStatsService();
        var alice1 = new HitboxPlayerKey(10, "alice@steam", "AliceOld");
        var alice2 = new HitboxPlayerKey(11, "alice@steam", "AliceNew"); // 同 userId 换昵称与 pid
        var bob = new HitboxPlayerKey(20, "bob@steam", "Bob");
        var anon1 = new HitboxPlayerKey(30, "", "Dummy30");              // 空 userId -> pid:30
        var anon2 = new HitboxPlayerKey(31, "", "Dummy31");              // 空 userId -> pid:31

        svc.RecordHit(alice1, bob, "GunAK", 60.0, HitboxCoarse.Head, new HitboxFineHint("Head"));
        svc.RecordHit(bob, alice2, "GunFSP9", 22.0, HitboxCoarse.Body, new HitboxFineHint("Chest"));
        svc.RecordHit(anon1, anon2, "GunCOM18", 18.0, HitboxCoarse.Limb, new HitboxFineHint("Left_Leg"));

        JObject snap = svc.BuildSnapshot();
        JArray players = (JArray)snap["players"]!;
        Assert.Equal(4, players.Count);

        JObject aliceRec = players.Cast<JObject>().Single(p => (string)p["user_id"]! == "alice@steam");
        Assert.Equal("AliceNew", (string)aliceRec["nickname"]!);
        Assert.Equal(11, (int)aliceRec["player_id"]!);
        Assert.Equal(1, (int)aliceRec["dealt"]!["total_hits"]!);
        Assert.Equal(60.0, (double)aliceRec["dealt"]!["total_damage"]!);
        Assert.Equal(100.0, (double)aliceRec["dealt"]!["headshot_rate"]!);
        Assert.Equal(1, (int)aliceRec["taken"]!["total_hits"]!);
        Assert.Equal(22.0, (double)aliceRec["taken"]!["total_damage"]!);
        Assert.Equal(1, (int)aliceRec["taken"]!["fine"]!["chest"]!["hits"]!);

        JObject bobRec = players.Cast<JObject>().Single(p => (string)p["user_id"]! == "bob@steam");
        Assert.Equal(1, (int)bobRec["dealt"]!["total_hits"]!);
        Assert.Equal(1, (int)bobRec["taken"]!["total_hits"]!);
        Assert.Equal(60.0, (double)bobRec["taken"]!["total_damage"]!);

        // 无 userId 的两个玩家各自独立计数
        JObject d30 = players.Cast<JObject>().Single(p => (int)p["player_id"]! == 30);
        JObject d31 = players.Cast<JObject>().Single(p => (int)p["player_id"]! == 31);
        Assert.Equal(1, (int)d30["dealt"]!["total_hits"]!);
        Assert.Equal(0, (int)d30["taken"]!["total_hits"]!);
        Assert.Equal(0, (int)d31["dealt"]!["total_hits"]!);
        Assert.Equal(1, (int)d31["taken"]!["total_hits"]!);
    }

    // ──────────────────── 6. 容量上限（玩家、武器、最近环形缓冲）与 Reset ────────────────────

    [Fact]
    public void Service_BoundedPlayersWeaponsAndRecentRing_EnforcesCapsWhileKeepingSummaryAccurate()
    {
        DateTime clock = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var svc = new HitboxStatsService(
            utcNow: () =>
            {
                DateTime cur = clock;
                clock = clock.AddSeconds(1);
                return cur;
            },
            maxPlayers: 3,
            maxWeapons: 3,
            maxRecent: 4);

        // 5 组不同玩家（超过 maxPlayers=3）与 5 种武器（超过 maxWeapons=3），共 6 次命中（超过 maxRecent=4）
        for (int i = 0; i < 6; i++)
        {
            var a = new HitboxPlayerKey(100 + i, $"u{i}@steam", $"P{i}");
            var v = new HitboxPlayerKey(200 + i, $"v{i}@steam", $"V{i}");
            var hint = i % 2 == 0
                ? new HitboxFineHint("Head", i, 0.92, 0.0)
                : new HitboxFineHint("Chest", i, double.NaN, double.NaN);
            svc.RecordHit(a, v, $"Gun_{i % 5}", 10.0 + i, i % 2 == 0 ? HitboxCoarse.Head : HitboxCoarse.Body, hint);
        }

        JObject snap = svc.BuildSnapshot(includeRecent: true);
        Assert.True((bool)snap["players_truncated"]!);
        Assert.True(svc.PlayersOverflow > 0);
        Assert.Equal(3, ((JArray)snap["players"]!).Count);

        JObject sum = (JObject)snap["summary"]!;
        Assert.Equal(6, (int)sum["total_hits"]!);
        Assert.Equal(75.0, (double)sum["total_damage"]!); // 10+11+12+13+14+15
        Assert.Equal(3, ((JArray)sum["by_weapon"]!).Count);

        // 最近环形缓冲仅保留最新 4 条（索引 2..5，按时间从旧到新）
        JArray recent = (JArray)snap["recent"]!;
        Assert.Equal(4, recent.Count);
        Assert.Equal(12.0, (double)recent[0]["damage"]!);
        Assert.Equal(15.0, (double)recent[3]["damage"]!);
        Assert.Equal("2026-12-12T10:00:02.0000000Z", (string)recent[0]["time_utc"]!);
        Assert.Equal("2026-12-12T10:00:05.0000000Z", (string)recent[3]["time_utc"]!);
        // NaN 几何值在 JSON 中必须是 null，绝不能出现 NaN
        Assert.Equal(JTokenType.Null, recent[1]["height_ratio"]!.Type);
        Assert.Equal(JTokenType.Null, recent[1]["lateral_m"]!.Type);

        // Reset 彻底清零
        svc.Reset();
        Assert.Equal(0, svc.PlayersOverflow);
        JObject afterReset = svc.BuildSnapshot(includeRecent: true);
        Assert.False((bool)afterReset["players_truncated"]!);
        Assert.Empty((JArray)afterReset["players"]!);
        Assert.Empty((JArray)afterReset["recent"]!);
        Assert.Equal(0, (int)afterReset["summary"]!["total_hits"]!);
        Assert.Equal("none", (string)afterReset["summary"]!["granularity"]!);
        Assert.Empty((JArray)afterReset["summary"]!["by_weapon"]!);
    }

    // ──────────────────── 7. 非法伤害忽略 ────────────────────

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.1)]
    [InlineData(-100.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Service_InvalidOrNonPositiveDamage_IsIgnored(double badDamage)
    {
        var svc = new HitboxStatsService();
        svc.RecordHit(
            new HitboxPlayerKey(1, "a@steam", "A"),
            new HitboxPlayerKey(2, "b@steam", "B"),
            "GunE11SR",
            badDamage,
            HitboxCoarse.Head,
            new HitboxFineHint("Head"));

        JObject snap = svc.BuildSnapshot(includeRecent: true);
        Assert.Equal(0, (int)snap["summary"]!["total_hits"]!);
        Assert.Equal(0.0, (double)snap["summary"]!["total_damage"]!);
        Assert.Equal("none", (string)snap["summary"]!["granularity"]!);
        Assert.Empty((JArray)snap["players"]!);
        Assert.Empty((JArray)snap["summary"]!["by_weapon"]!);
        Assert.Empty((JArray)snap["recent"]!);
    }

    // ──────────────────── 8. 多线程并发安全 ────────────────────

    [Fact]
    public async Task Service_ConcurrentRecordHitAndSnapshots_ProducesExactTotals()
    {
        var svc = new HitboxStatsService();
        const int threads = 16;
        const int hitsPerThread = 200;
        const int expectedTotal = threads * hitsPerThread;

        var writers = Enumerable.Range(0, threads).Select(t => Task.Run(() =>
        {
            var atk = new HitboxPlayerKey(t + 1, $"atk{t}@steam", $"Atk{t}");
            var vic = new HitboxPlayerKey(100 + (t % 4), $"vic{t % 4}@steam", $"Vic{t % 4}");
            for (int i = 0; i < hitsPerThread; i++)
            {
                HitboxCoarse c = (i % 3) switch
                {
                    0 => HitboxCoarse.Head,
                    1 => HitboxCoarse.Body,
                    _ => HitboxCoarse.Limb,
                };
                HitboxFineHint h = c switch
                {
                    HitboxCoarse.Head => new HitboxFineHint("Head"),
                    HitboxCoarse.Body => new HitboxFineHint("Chest"),
                    _ => new HitboxFineHint("Left_Arm"),
                };
                svc.RecordHit(atk, vic, "GunE11SR", 10.0, c, h);
            }
        }));

        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                JObject s = svc.BuildSnapshot(includeRecent: true);
                Assert.True((bool)s["success"]!);
                JObject c = svc.BuildCompactSummary();
                Assert.True((bool)c["enabled"]!);
            }
        }));

        await Task.WhenAll(writers.Concat(readers));

        JObject finalSnap = svc.BuildSnapshot(includeRecent: true);
        JObject sum = (JObject)finalSnap["summary"]!;
        Assert.Equal(expectedTotal, (int)sum["total_hits"]!);
        Assert.Equal(expectedTotal * 10.0, (double)sum["total_damage"]!);
        Assert.Equal(expectedTotal, (int)sum["fine_hits"]!);
        Assert.Equal(0, (int)sum["coarse_only_hits"]!);
        Assert.Equal("fine", (string)sum["granularity"]!);

        JArray players = (JArray)finalSnap["players"]!;
        Assert.Equal(expectedTotal, players.Sum(p => (int)p["dealt"]!["total_hits"]!));
        Assert.Equal(expectedTotal, players.Sum(p => (int)p["taken"]!["total_hits"]!));
        Assert.Equal(HitboxStatsService.DefaultMaxRecent, ((JArray)finalSnap["recent"]!).Count);
    }

    // ──────────────────── 9. JSON 契约、过滤、recent 标志、禁用状态与精简摘要 ────────────────────

    [Fact]
    public void Service_JsonShapeAndFilters_MatchContract()
    {
        Localization.SetLanguage("en");
        var svc = new HitboxStatsService();
        var p1 = new HitboxPlayerKey(5, "76561198000000001@steam", "Alpha");
        var p2 = new HitboxPlayerKey(6, "76561198000000002@steam", "Bravo");

        svc.RecordHit(p1, p2, "GunLogicer", 30.0, HitboxCoarse.Body, new HitboxFineHint("Chest"));
        svc.RecordHit(p2, p1, "GunRevolver", 90.0, HitboxCoarse.Head, new HitboxFineHint("Head"));

        // 默认不含 recent
        JObject full = svc.BuildSnapshot(includeRecent: false, enabled: true, fineCaptureStatus: "active", roundStarted: true);
        Assert.True((bool)full["success"]!);
        Assert.Equal("en", (string)full["lang"]!);
        Assert.True((bool)full["enabled"]!);
        Assert.Equal("active", (string)full["fine_capture"]!);
        Assert.True((bool)full["round_started"]!);
        Assert.False((bool)full["players_truncated"]!);
        Assert.Null(full["recent"]);

        // 零计数分区也必须完整存在于 JSON 中
        JObject fine = (JObject)full["summary"]!["fine"]!;
        foreach (string z in HitboxStatsPolicy.AllFineZones)
        {
            Assert.NotNull(fine[z]);
            Assert.NotNull(fine[z]!["hits"]);
            Assert.NotNull(fine[z]!["damage"]);
            Assert.NotNull(fine[z]!["hit_percent"]);
            Assert.NotNull(fine[z]!["damage_percent"]);
        }

        // 按 player_id 过滤：只过滤 players，summary 保持全局
        JObject byPid = svc.BuildSnapshot(filterPlayerId: 5);
        Assert.Single((JArray)byPid["players"]!);
        Assert.Equal(5, (int)byPid["players"]![0]!["player_id"]!);
        Assert.Equal(2, (int)byPid["summary"]!["total_hits"]!);

        // 按 userid 过滤（大小写不敏感）
        JObject byUid = svc.BuildSnapshot(filterUserId: "76561198000000002@STEAM");
        Assert.Single((JArray)byUid["players"]!);
        Assert.Equal("Bravo", (string)byUid["players"]![0]!["nickname"]!);
        Assert.Equal(2, (int)byUid["summary"]!["total_hits"]!);

        // 未知玩家过滤：players 为空数组，summary 保持全局
        JObject unknown = svc.BuildSnapshot(filterPlayerId: 999);
        Assert.Empty((JArray)unknown["players"]!);
        Assert.Equal(2, (int)unknown["summary"]!["total_hits"]!);

        // 禁用状态：enabled=false，fine_capture=disabled，返回空汇总
        JObject disabled = svc.BuildSnapshot(includeRecent: true, enabled: false, fineCaptureStatus: "active", roundStarted: true);
        Assert.False((bool)disabled["enabled"]!);
        Assert.Equal("disabled", (string)disabled["fine_capture"]!);
        Assert.Equal(0, (int)disabled["summary"]!["total_hits"]!);
        Assert.Equal("none", (string)disabled["summary"]!["granularity"]!);
        Assert.Empty((JArray)disabled["players"]!);
        Assert.Empty((JArray)disabled["recent"]!);
    }

    [Fact]
    public void Query_TryParse_HandlesValidAliasesInvalidPlayerIdAndRecentFlag()
    {
        Assert.True(HitboxStatsQuery.TryParse("42", "", "", "1", out var q1, out var err1));
        Assert.Null(err1);
        Assert.Equal(42, q1.PlayerId);
        Assert.Null(q1.UserId);
        Assert.True(q1.IncludeRecent);

        // 兼容 user_id 别名
        Assert.True(HitboxStatsQuery.TryParse("", "", "abc@steam", "0", out var q2, out _));
        Assert.Null(q2.PlayerId);
        Assert.Equal("abc@steam", q2.UserId);
        Assert.False(q2.IncludeRecent);

        // userid 优先于 user_id
        Assert.True(HitboxStatsQuery.TryParse("", "primary@steam", "alt@steam", "true", out var q3, out _));
        Assert.Equal("primary@steam", q3.UserId);
        Assert.True(q3.IncludeRecent);

        // 非数字 player_id -> 失败，且中英文错误码均映射为 invalid_argument
        foreach (string lang in new[] { "zh-CN", "en" })
        {
            Localization.SetLanguage(lang);
            foreach (string bad in new[] { "abc", "12.5", "999999999999999" })
            {
                Assert.False(HitboxStatsQuery.TryParse(bad, "", "", "", out _, out string? err));
                Assert.False(string.IsNullOrWhiteSpace(err));
                Assert.Equal(Localization.CodeInvalidArgument, Localization.ErrorCodeFor(400, err));
            }
        }
    }

    [Fact]
    public void Service_BuildCompactSummary_MatchesGetSlDataShape()
    {
        var svc = new HitboxStatsService();

        JObject empty = svc.BuildCompactSummary(enabled: true);
        Assert.True((bool)empty["enabled"]!);
        Assert.Equal(0, (int)empty["total_hits"]!);
        Assert.Equal(0.0, (double)empty["headshot_rate"]!);
        Assert.Equal("none", (string)empty["granularity"]!);
        Assert.Equal(0, (int)empty["coarse"]!["head"]!["hits"]!);
        Assert.Equal(0.0, (double)empty["coarse"]!["body"]!["hit_percent"]!);
        Assert.Equal(0, (int)empty["coarse"]!["limb"]!["hits"]!);

        var a = new HitboxPlayerKey(1, "a@steam", "A");
        var b = new HitboxPlayerKey(2, "b@steam", "B");
        svc.RecordHit(a, b, "GunE11SR", 80.0, HitboxCoarse.Head, new HitboxFineHint("Head"));
        svc.RecordHit(a, b, "GunE11SR", 30.0, HitboxCoarse.Body, new HitboxFineHint("Chest"));
        svc.RecordHit(a, b, "GunE11SR", 30.0, HitboxCoarse.Body, new HitboxFineHint("Hips"));
        svc.RecordHit(a, b, "GunE11SR", 20.0, HitboxCoarse.Limb, new HitboxFineHint("Left_Leg"));

        JObject active = svc.BuildCompactSummary(enabled: true);
        Assert.True((bool)active["enabled"]!);
        Assert.Equal(4, (int)active["total_hits"]!);
        Assert.Equal(25.0, (double)active["headshot_rate"]!);
        Assert.Equal("fine", (string)active["granularity"]!);
        Assert.Equal(1, (int)active["coarse"]!["head"]!["hits"]!);
        Assert.Equal(25.0, (double)active["coarse"]!["head"]!["hit_percent"]!);
        Assert.Equal(2, (int)active["coarse"]!["body"]!["hits"]!);
        Assert.Equal(50.0, (double)active["coarse"]!["body"]!["hit_percent"]!);
        Assert.Equal(1, (int)active["coarse"]!["limb"]!["hits"]!);
        Assert.Equal(25.0, (double)active["coarse"]!["limb"]!["hit_percent"]!);

        // 禁用时返回 enabled=false 与全零摘要
        JObject off = svc.BuildCompactSummary(enabled: false);
        Assert.False((bool)off["enabled"]!);
        Assert.Equal(0, (int)off["total_hits"]!);
        Assert.Equal("none", (string)off["granularity"]!);
    }

    [Fact]
    public void Config_HitboxStatsEnabled_DefaultTrueAndHotReloadable()
    {
        var def = new Config();
        Assert.True(def.HitboxStatsEnabled);
        Assert.Equal("hitbox_stats_enabled", ConfigReloadDiff.ToYamlKey(nameof(Config.HitboxStatsEnabled)));
        Assert.DoesNotContain("hitbox_stats_enabled", ConfigReloadDiff.RestartOnly);

        var toggled = new Config { HitboxStatsEnabled = false };
        ConfigReloadResult diff = ConfigReloadDiff.Compare(def, toggled);
        Assert.Contains("hitbox_stats_enabled", diff.Applied);
        Assert.Empty(diff.RestartRequired);
    }
}
