// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>
/// 双语（zh-CN / en）本地化边界、版本判定与运行时融合路径空安全测试。
/// </summary>
public class LocalizationAndRuntimeBoundaryTests : IDisposable
{
    public LocalizationAndRuntimeBoundaryTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    private sealed class ThrowingDamageHandler
    {
        public string ServerLogsText => throw new InvalidOperationException("boom");
    }

    private sealed class Scp953Role
    {
        public bool TargetDisguised => true;
        public bool FullyDisguised => true;
        public bool FullyRevealed => false;
        public object? CurDisguiseProcess => new FakeProcess();
        public object? TargetDisguiseSafe => null;
        public object? SubroutineModule => new FakeSubModule();

        private sealed class FakeProcess
        {
            public bool InProgress => false;
            public float Progress => float.NaN;
            public object Target => new FakeDisguise();
        }

        private sealed class FakeDisguise
        {
            public string TargetRole => "ClassD";
            public string DisplayName => "Class-D";
            public bool InventoryEnabled => true;
        }

        private sealed class FakeSubModule
        {
            public object[] AllSubroutines => new object[]
            {
                new Scp953DisguiseController(),
                new Scp953PounceAbility(),
                new Scp953GrappleHandler(),
            };
        }

        private sealed class Scp953DisguiseController
        {
            public bool HasStolenNickname => true;
            public string CurrentNickname => "Nick\r\nInjected";
            public bool HasStolenUnitId => true;
            public double StolenUnitId => 1e20; // 超出 int 范围，应忽略而不是溢出成 int.MinValue
        }

        private sealed class Scp953PounceAbility
        {
            public string State => "LandGrapple";
        }

        private sealed class Scp953GrappleHandler
        {
            public string GrappleDecision => "Choke";
            public object GrappledPlayerFootprint => new FakeFootprint();
        }

        private sealed class FakeFootprint
        {
            public bool IsSet => true;
            public string Nickname => "Victim";
            public string Role => "Scientist";
            public double PlayerId => 1e20; // 超出 int 范围，应忽略
        }
    }

    private sealed class ThrowingLandlineContainer
    {
        public bool ContainsKey(object _) => throw new InvalidOperationException("concurrent mutation");
        public int Count => throw new InvalidOperationException("concurrent mutation");
    }

    // ────────────── 双语本地化边界 ──────────────

    [Fact]
    public void Localization_OutOfRangeIdsAndBadFormatArgs_DoNotThrow()
    {
        Assert.Equal("", Localization.B(-1));
        Assert.Equal("", Localization.B(99999));
        Assert.Equal("", Localization.BF(-1, "x"));
        Assert.Equal("", Localization.BF(99999, "x"));

        // 格式化参数为 null 或占位符数量不足时安全回退模板，不抛 FormatException
        Assert.Equal("模板 {0} {1}", Localization.F("模板 {0} {1}", "Template {0} {1}", null));
        Assert.Equal("模板 {0} {1}", Localization.F("模板 {0} {1}", "Template {0} {1}", "only-one"));

        Localization.SetLanguage("en");
        Assert.Equal("Template {0} {1}", Localization.F("模板 {0} {1}", "Template {0} {1}", "only-one"));
    }

    [Fact]
    public void Localization_AllPackedBilingualEntries_AreNonEmptyInBothLanguages()
    {
        for (int id = 0; id < 243; id++)
        {
            Localization.SetLanguage("zh-CN");
            string zh = Localization.B(id);
            Assert.False(string.IsNullOrWhiteSpace(zh), $"zh-CN entry B({id}) is empty");

            Localization.SetLanguage("en");
            string en = Localization.B(id);
            Assert.False(string.IsNullOrWhiteSpace(en), $"en entry B({id}) is empty");
        }
    }

    [Fact]
    public void Localization_LanguageSwitchingFallbackAndEnglishErrorCodeFor()
    {
        Assert.True(Localization.SetLanguage("  EN  "));
        Assert.Equal("en", Localization.Language);
        Assert.True(Localization.IsEnglish);

        // 非法语言回退 zh-CN 并返回 false
        Assert.False(Localization.SetLanguage("ja-JP"));
        Assert.Equal("zh-CN", Localization.Language);
        Assert.False(Localization.IsEnglish);

        Assert.Equal("en", Localization.NormalizeLanguage(" en "));
        Assert.Equal("zh-CN", Localization.NormalizeLanguage("fr-FR"));
        Assert.Equal("zh-CN", Localization.NormalizeLanguage(null));

        // 未经 T() 缓存直接传入英文固定文案也能正确推断错误码
        Assert.Equal(Localization.CodeMethodNotAllowed,
            Localization.ErrorCodeFor(405, "Control API only supports POST"));
        Assert.Equal(Localization.CodeForbidden,
            Localization.ErrorCodeFor(403, "API key is valid but not authorized for this endpoint"));
    }

    // ────────────── 版本解析与融合路径边界 ──────────────

    [Theory]
    [InlineData("15.0.0.0", 15, 0, 0, "", true, false)]
    [InlineData("14.2.8.1", 14, 2, 8, "", false, false)]
    [InlineData("15.0.0+750ba439", 15, 0, 0, "", true, false)]
    [InlineData("15.0.0-public-beta+750ba439", 15, 0, 0, "public-beta", true, true)]
    [InlineData("v15.1.2.3-rc1+build42", 15, 1, 2, "rc1", true, true)]
    public void GameVersionInfo_Parse_HandlesFourSegmentsAndBuildMetadata(
        string raw, int major, int minor, int rev, string suffix, bool is15OrNewer, bool isPreRelease)
    {
        ParsedGameVersion parsed = GameVersionInfo.Parse(raw);
        Assert.True(parsed.IsValid);
        Assert.Equal(major, parsed.Major);
        Assert.Equal(minor, parsed.Minor);
        Assert.Equal(rev, parsed.Revision);
        Assert.Equal(suffix, parsed.Suffix);
        Assert.Equal(is15OrNewer, parsed.Is15OrNewer);
        Assert.Equal(isPreRelease, parsed.IsPreRelease);
    }

    [Fact]
    public void GameVersionInfo_ReadFromTypes_AllNullTypes_SafeFallback()
    {
        var snap = GameVersionInfo.ReadFromTypes(null, null, null);
        Assert.False(snap.Parsed.IsValid);
        Assert.False(snap.Is15Runtime);
        Assert.Equal("", snap.VersionString);
    }

    [Fact]
    public void MergedRuntimeProbes_NullAndOverflowAndThrowingInputs_FailSafe()
    {
        // GameEntityLogic 空值与非有限转换
        Assert.Empty(GameEntityLogic.ResolveRoomNameCandidates(null));
        Assert.Empty(GameEntityLogic.ResolveElevatorGroupNames("   "));
        Assert.Null(GameEntityLogic.ResolveEffectCanonicalName(""));
        Assert.False(GameEntityLogic.IsNonHumanVehicleRole(null));
        Assert.False(GameEntityLogic.IsNonHumanScpRole("Scp"));
        Assert.True(GameEntityLogic.IsNonHumanScpRole("Scp953"));
        Assert.Empty(GameEntityLogic.SplitFlagsNames("None"));
        Assert.Empty(GameEntityLogic.SplitFlagsNames("0"));
        Assert.False(GameEntityLogic.TryConvertFiniteDouble(double.NaN, out _));
        Assert.False(GameEntityLogic.TryConvertFiniteDouble(float.PositiveInfinity, out _));
        Assert.False(GameEntityLogic.TryConvertFiniteDouble("123", out _));

        // Scp953StateProbe：越界整数与 NaN 进度均安全处理（InProgress=false 时 NaN 回退为 1.0）
        Assert.Null(Scp953StateProbe.TryRead(null));
        Assert.Null(Scp953StateProbe.TryRead(new object()));
        var scp953 = Scp953StateProbe.TryRead(new Scp953Role());
        Assert.NotNull(scp953);
        Assert.Equal(1.0, scp953!.disguise_progress);
        Assert.Equal("NickInjected", scp953.stolen_nickname);
        Assert.Null(scp953.stolen_unit_id);
        Assert.Null(scp953.grappled_target_player_id);

        // ChaosCarStateProbe：空值与零/NaN 四元数安全处理
        Assert.Null(ChaosCarStateProbe.TryRead(null));
        Assert.False(ChaosCarStateProbe.TryComputeYawDegrees(0, 0, 0, 0, out _));
        Assert.False(ChaosCarStateProbe.TryComputeYawDegrees(double.NaN, 0, 0, 1, out _));

        // LandlineCallProbe：空值与异常容器安全降级为 null
        Assert.Null(LandlineCallProbe.EvaluateIsOnLandline(null, new object()));
        Assert.Null(LandlineCallProbe.EvaluateIsOnLandline(new Dictionary<object, float>(), null));
        Assert.Null(LandlineCallProbe.EvaluateIsOnLandline(new ThrowingLandlineContainer(), new object()));
        Assert.Null(LandlineCallProbe.EvaluateActiveUserCount(new ThrowingLandlineContainer()));

        // DamageCauseInfo：空值与属性抛异常安全降级
        var nullCause = DamageCauseInfo.DescribeDamageHandler(null);
        Assert.Equal("unknown", nullCause.CauseCode);
        Assert.Equal("", DamageCauseInfo.FormatLocalizedDeathCause(null!));
        var throwCause = DamageCauseInfo.DescribeDamageHandler(new ThrowingDamageHandler());
        Assert.Equal("throwingdamagehandler", throwCause.CauseCode);
        Assert.Equal("", throwCause.ServerLogsText);

        // FacilityLogic 与 WsEventPayloads：NaN / Infinity / 退化边界安全处理
        var rect = FacilityLogic.ComputeRoomLayoutRect(double.NaN, double.PositiveInfinity, double.NaN, -5, true, 0, notAlignedWithGrid: false);
        Assert.True(rect.Width > 0 && rect.Depth > 0);
        Assert.Equal(-1, FacilityLogic.SelectTightestContainingRoomIndex(double.NaN, 0, 0, new[] { new RoomBoundsEntry(0, 10, 0, 10, 0, 10) }));
        Assert.False(FacilityLogic.TryNormalizeIntercomCooldown(float.NaN, out _));
        Assert.False(FacilityLogic.TryNormalizeIntercomCooldown(-1f, out _));
        Assert.False(FacilityLogic.TryNormalizeCassieParams(float.PositiveInfinity, 1f, out _, out _));
        Assert.False(FacilityLogic.TryNormalizeOutlineParams(float.NaN, 0f, 0, out _, out _, out _));

        var cassieEvt = WsEventPayloads.BuildCassieAnnouncement(null, float.NaN, false, float.PositiveInfinity);
        Assert.Equal("", cassieEvt["content"]!.ToString());
        Assert.Equal(0.0, cassieEvt["priority"]!.ToObject<double>());
        Assert.Equal(0.0, cassieEvt["glitch_scale"]!.ToObject<double>());

        var signalEvt = WsEventPayloads.BuildScp079LostSignal(true, -5f);
        Assert.Equal(0.0, signalEvt["lockout_duration"]!.ToObject<double>());
    }
}
