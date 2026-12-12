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
    [InlineData(HitboxCoarse.Limb, "Left_Arm", "left_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "arm.L", "left_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "R_Leg", "right_leg", "name")]
    [InlineData(HitboxCoarse.Limb, "legR", "right_leg", "name")]
    [InlineData(HitboxCoarse.Limb, "LArm", "left_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "RLeg", "right_leg", "name")]
    [InlineData(HitboxCoarse.Limb, "mixamorig:LeftForeArm", "left_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "mixamorig:RightUpLeg", "right_leg", "name")]
    [InlineData(HitboxCoarse.Limb, "leftarm", "left_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "rightleg", "right_leg", "name")]
    [InlineData(HitboxCoarse.Limb, "R_Hand", "right_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "L_Foot", "left_leg", "name")]
    [InlineData(HitboxCoarse.Limb, "LeftShoulder", "left_arm", "name")]
    [InlineData(HitboxCoarse.Limb, "RightThigh", "right_leg", "name")]
    [InlineData(HitboxCoarse.Head, "Head", "head", "name")]
    [InlineData(HitboxCoarse.Head, "Skull_Hitbox", "head", "name")]
    [InlineData(HitboxCoarse.Head, "Neck1", "head", "name")]
    [InlineData(HitboxCoarse.Body, "Spine", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Spine2", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "UpperBody", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "upperbody", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Chest_Collider", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Ribs", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Torso", "chest", "name")]
    [InlineData(HitboxCoarse.Body, "Hips", "stomach", "name")]
    [InlineData(HitboxCoarse.Body, "Pelvis", "stomach", "name")]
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
        Assert.Equal(HitboxStatsPolicy.FineRightArm, resBothSides.FineZone);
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
    [InlineData(0.70, -0.20, "left_arm")]
    [InlineData(0.50, -0.04, "left_arm")]   // 高度边界 0.50 -> arm；横向边界 -0.04 -> left
    [InlineData(0.70, 0.20, "right_arm")]
    [InlineData(0.50, 0.04, "right_arm")]   // 高度边界 0.50 -> arm；横向边界 +0.04 -> right
    [InlineData(0.499, -0.20, "left_leg")]  // 高度 < 0.50 -> leg
    [InlineData(0.25, -0.10, "left_leg")]
    [InlineData(0.499, 0.20, "right_leg")]
    [InlineData(0.20, 0.12, "right_leg")]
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
    [InlineData("Forearm", -0.15, "left_arm")]
    [InlineData("Hand", 0.18, "right_arm")]
    [InlineData("Thigh", -0.10, "left_leg")]
    [InlineData("Calf", 0.12, "right_leg")]
    public void Classify_LimbNameWithoutSide_UsesLateralMeters(
        string hitboxName,
        double lateralMeters,
        string expectedFine)
    {
        // 即使 heightRatio 为 NaN，只要名称给出臂/腿且横向偏移在死区外即可推导细分区
        var hint = new HitboxFineHint(hitboxName, 2, double.NaN, lateralMeters);
        var (coarse, fine, source) = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, hint);

        Assert.Equal(HitboxCoarse.Limb, coarse);
        Assert.Equal(expectedFine, fine);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, source);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.039)]
    [InlineData(-0.039)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Classify_LimbDeadZoneOrNonFiniteLateral_FallsBackToCoarseOnly(double lateralMeters)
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

    // ──────────────────── 3. 原生权威冲突与无 Hint 降级 ────────────────────

    [Fact]
    public void Classify_NativeAuthoritativeConflict_NeverOverridesNativeCoarse()
    {
        // 名称说是 Chest，但原生是 Headshot => 强制 head (native)
        var headConflict = HitboxStatsPolicy.Classify(HitboxCoarse.Head, new HitboxFineHint("Chest", 1, 0.65, 0.0));
        Assert.Equal(HitboxCoarse.Head, headConflict.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineHead, headConflict.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, headConflict.Source);

        // 名称说是 Head（如霰弹枪击中头部但游戏将 Hitbox 重写为 Body）=> 忽略 Head 名称，走 Body 几何
        var bodyConflictChest = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("Head", 0, 0.85, 0.0));
        Assert.Equal(HitboxCoarse.Body, bodyConflictChest.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineChest, bodyConflictChest.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, bodyConflictChest.Source);

        var bodyConflictNoGeo = HitboxStatsPolicy.Classify(HitboxCoarse.Body, new HitboxFineHint("Left_Arm"));
        Assert.Equal(HitboxCoarse.Body, bodyConflictNoGeo.Coarse);
        Assert.Null(bodyConflictNoGeo.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceNative, bodyConflictNoGeo.Source);

        // 名称说是 Chest，但原生是 Limb => 忽略 Chest 名称，走 Limb 几何
        var limbConflict = HitboxStatsPolicy.Classify(HitboxCoarse.Limb, new HitboxFineHint("Chest", 0, 0.30, -0.25));
        Assert.Equal(HitboxCoarse.Limb, limbConflict.Coarse);
        Assert.Equal(HitboxStatsPolicy.FineLeftLeg, limbConflict.FineZone);
        Assert.Equal(HitboxStatsPolicy.SourceGeometry, limbConflict.Source);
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

        // 覆盖全部 7 个细分区
        svc.RecordHit(atk, vic, "GunE11SR", 80.0, HitboxCoarse.Head, new HitboxFineHint("Head"));
        svc.RecordHit(atk, vic, "GunE11SR", 40.0, HitboxCoarse.Body, new HitboxFineHint("Spine"));
        svc.RecordHit(atk, vic, "GunE11SR", 35.0, HitboxCoarse.Body, new HitboxFineHint("Hips"));
        svc.RecordHit(atk, vic, "GunE11SR", 25.0, HitboxCoarse.Limb, new HitboxFineHint("Left_Arm"));
        svc.RecordHit(atk, vic, "GunE11SR", 25.0, HitboxCoarse.Limb, new HitboxFineHint("arm.R"));
        svc.RecordHit(atk, vic, "GunE11SR", 20.0, HitboxCoarse.Limb, new HitboxFineHint("L_Leg"));
        svc.RecordHit(atk, vic, "GunE11SR", 20.0, HitboxCoarse.Limb, new HitboxFineHint("legR"));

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

        // 细分区严格汇总到粗分区
        Assert.Equal((int)coarse["head"]!["hits"]!, (int)fine["head"]!["hits"]!);
        Assert.Equal((int)coarse["body"]!["hits"]!, (int)fine["chest"]!["hits"]! + (int)fine["stomach"]!["hits"]!);
        Assert.Equal(
            (int)coarse["limb"]!["hits"]!,
            (int)fine["left_arm"]!["hits"]! + (int)fine["right_arm"]!["hits"]! +
            (int)fine["left_leg"]!["hits"]! + (int)fine["right_leg"]!["hits"]!);

        Assert.Equal((double)coarse["body"]!["damage"]!, (double)fine["chest"]!["damage"]! + (double)fine["stomach"]!["damage"]!);
        Assert.Equal(
            (double)coarse["limb"]!["damage"]!,
            (double)fine["left_arm"]!["damage"]! + (double)fine["right_arm"]!["damage"]! +
            (double)fine["left_leg"]!["damage"]! + (double)fine["right_leg"]!["damage"]!);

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
        svc.RecordHit(atk, vic, "GunE11SR", 15.0, HitboxCoarse.Limb, new HitboxFineHint("Arm", 0, 0.7, 0.01));

        JObject snapMixed = svc.BuildSnapshot(enabled: true, fineCaptureStatus: "active", roundStarted: true);
        JObject sumMixed = (JObject)snapMixed["summary"]!;
        Assert.Equal("mixed", (string)sumMixed["granularity"]!);
        Assert.Equal(9, (int)sumMixed["total_hits"]!);
        Assert.Equal(7, (int)sumMixed["fine_hits"]!);
        Assert.Equal(2, (int)sumMixed["coarse_only_hits"]!);

        JObject mixedCoarse = (JObject)sumMixed["coarse"]!;
        JObject mixedFine = (JObject)sumMixed["fine"]!;
        Assert.Equal((int)mixedFine["chest"]!["hits"]! + (int)mixedFine["stomach"]!["hits"]! + 1, (int)mixedCoarse["body"]!["hits"]!);
        Assert.Equal(
            (int)mixedFine["left_arm"]!["hits"]! + (int)mixedFine["right_arm"]!["hits"]! +
            (int)mixedFine["left_leg"]!["hits"]! + (int)mixedFine["right_leg"]!["hits"]! + 1,
            (int)mixedCoarse["limb"]!["hits"]!);

        // fine 百分比仍以 fine_hits 为分母，总和约 100%，且每项在 [0, 100]
        double mixedFinePctSum = HitboxStatsPolicy.AllFineZones.Sum(z => (double)mixedFine[z]!["hit_percent"]!);
        Assert.InRange(mixedFinePctSum, 99.5, 100.5);
        foreach (string z in HitboxStatsPolicy.AllFineZones)
        {
            Assert.InRange((double)mixedFine[z]!["hit_percent"]!, 0.0, 100.0);
            Assert.InRange((double)mixedFine[z]!["damage_percent"]!, 0.0, 100.0);
        }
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
        svc.RecordHit(bob, alice2, "GunFSP9", 22.0, HitboxCoarse.Body, new HitboxFineHint("Spine"));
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
                : new HitboxFineHint("Spine", i, double.NaN, double.NaN);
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
                    HitboxCoarse.Body => new HitboxFineHint("Spine"),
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

        svc.RecordHit(p1, p2, "GunLogicer", 30.0, HitboxCoarse.Body, new HitboxFineHint("Spine"));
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
        svc.RecordHit(a, b, "GunE11SR", 30.0, HitboxCoarse.Body, new HitboxFineHint("Spine"));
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
