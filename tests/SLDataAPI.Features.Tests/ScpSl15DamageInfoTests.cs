// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ScpSl15DamageInfoTests : IDisposable
{
    public ScpSl15DamageInfoTests() => Localization.SetLanguage("zh-CN");
    public void Dispose() => Localization.SetLanguage("zh-CN");

    private sealed class Scp953DamageHandler
    {
        public string DamageType { get; set; } = "Slash";
        public string ServerLogsText { get; set; } = "Killed by SCP-953 (Fox) with Slash.";
    }

    private sealed class TeslaDamageHandler
    {
        public string TriggerReason { get; set; } = "PlayerTriggering";
        public string ServerLogsText { get; set; } = "Electrocuted by Tesla Gate.";
    }

    private sealed class FirearmDamageHandler
    {
        public string ServerLogsText { get; set; } = "Shot by E-11-SR.";
    }

    private sealed class CustomMysteryDamageHandler
    {
        public string ServerLogsText { get; set; } = "Mysterious\r\nHazard";
    }

    [Theory]
    [InlineData("Slash", "slash", "SCP-953 利爪斩击", "SCP-953 Slash")]
    [InlineData("Pounce", "pounce", "SCP-953 扑击", "SCP-953 Pounce")]
    [InlineData("Grappled", "grappled", "SCP-953 擒拿处决", "SCP-953 Grapple")]
    [InlineData("None", "", "SCP-953", "SCP-953")]
    public void DescribeDamageHandler_Scp953_MapsDetailAndLocalization(
        string rawType, string expectedDetail, string expectedZh, string expectedEn)
    {
        var handler = new Scp953DamageHandler { DamageType = rawType };
        DamageCauseInfo info = ScpSl15DamageInfo.DescribeDamageHandler(handler);

        Assert.Equal("Scp953DamageHandler", info.HandlerType);
        Assert.Equal("scp953", info.CauseCode);
        Assert.Equal(expectedDetail, info.DetailCode);

        Localization.SetLanguage("zh-CN");
        Assert.Equal(expectedZh, ScpSl15DamageInfo.FormatLocalizedDeathCause(info));

        Localization.SetLanguage("en");
        Assert.Equal(expectedEn, ScpSl15DamageInfo.FormatLocalizedDeathCause(info));
    }

    [Theory]
    [InlineData("PlayerTriggering", "player_triggering", "电门电击", "Tesla Gate")]
    [InlineData("Scp079", "scp079", "电门（SCP-079 触发）", "Tesla Gate (SCP-079)")]
    [InlineData("Scp2176", "scp2176", "电门（SCP-2176 触发）", "Tesla Gate (SCP-2176)")]
    [InlineData("Custom", "custom", "电门电击", "Tesla Gate")]
    [InlineData("None", "", "电门电击", "Tesla Gate")]
    public void DescribeDamageHandler_Tesla_MapsTriggerReasonAndLocalization(
        string rawReason, string expectedDetail, string expectedZh, string expectedEn)
    {
        var handler = new TeslaDamageHandler { TriggerReason = rawReason };
        DamageCauseInfo info = ScpSl15DamageInfo.DescribeDamageHandler(handler);

        Assert.Equal("TeslaDamageHandler", info.HandlerType);
        Assert.Equal("tesla", info.CauseCode);
        Assert.Equal(expectedDetail, info.DetailCode);

        Localization.SetLanguage("zh-CN");
        Assert.Equal(expectedZh, ScpSl15DamageInfo.FormatLocalizedDeathCause(info));

        Localization.SetLanguage("en");
        Assert.Equal(expectedEn, ScpSl15DamageInfo.FormatLocalizedDeathCause(info));
    }

    [Fact]
    public void DescribeDamageHandler_StandardUnknownAndNull_FallbackSafely()
    {
        var gun = ScpSl15DamageInfo.DescribeDamageHandler(new FirearmDamageHandler());
        Assert.Equal("firearm", gun.CauseCode);
        Assert.Equal("枪械击杀", ScpSl15DamageInfo.FormatLocalizedDeathCause(gun));

        var custom = ScpSl15DamageInfo.DescribeDamageHandler(new CustomMysteryDamageHandler());
        Assert.Equal("CustomMysteryDamageHandler", custom.HandlerType);
        Assert.Equal("Mysterious Hazard", custom.ServerLogsText);
        Assert.Equal("Mysterious Hazard", ScpSl15DamageInfo.FormatLocalizedDeathCause(custom));

        var missing = ScpSl15DamageInfo.DescribeDamageHandler(null);
        Assert.Equal("unknown", missing.CauseCode);
        Assert.Equal("", missing.HandlerType);
    }

    [Fact]
    public void ReflectionLookup_ExpandsTeslaDamageHandlerNamespaceAliasBidirectionally()
    {
        var fromStd = ReflectionLookup.ExpandCandidateTypeNames("PlayerStatsSystem.TeslaDamageHandler");
        Assert.Contains("_Scripts.Multiplayer_Core.PlayerStats.TeslaDamageHandler", fromStd);

        var from15 = ReflectionLookup.ExpandCandidateTypeNames("_Scripts.Multiplayer_Core.PlayerStats.TeslaDamageHandler");
        Assert.Contains("PlayerStatsSystem.TeslaDamageHandler", from15);
    }

    private class BaseDamageStub
    {
        private readonly string _logs;
        protected BaseDamageStub(string logs) => _logs = logs;
        public string ServerLogsText => _logs;
    }

    private sealed class WarheadDamageHandler : BaseDamageStub { public WarheadDamageHandler() : base("Warhead") { } }
    private sealed class ExplosionDamageHandler : BaseDamageStub { public ExplosionDamageHandler() : base("Grenade") { } }
    private sealed class MicroHidDamageHandler : BaseDamageStub { public MicroHidDamageHandler() : base("MicroHID") { } }
    private sealed class JailbirdDamageHandler : BaseDamageStub { public JailbirdDamageHandler() : base("Jailbird") { } }
    private sealed class DisruptorDamageHandler : BaseDamageStub { public DisruptorDamageHandler() : base("Disruptor") { } }
    private sealed class RecontainmentDamageHandler : BaseDamageStub { public RecontainmentDamageHandler() : base("Recontain") { } }
    private sealed class ScpDamageHandler : BaseDamageStub { public ScpDamageHandler() : base("SCP") { } }
    private sealed class Scp049DamageHandler : BaseDamageStub { public Scp049DamageHandler() : base("049") { } }
    private sealed class UniversalDamageHandler : BaseDamageStub { public UniversalDamageHandler() : base("Fell out of world") { } }
    private sealed class CustomReasonDamageHandler : BaseDamageStub { public CustomReasonDamageHandler() : base("Admin slay") { } }

    private sealed class ThrowingDamageHandler
    {
        public string ServerLogsText => throw new InvalidOperationException("boom");
    }

    [Fact]
    public void DescribeDamageHandler_StandardHandlersInheritedBaseAndThrowingGetter()
    {
        Assert.Equal("warhead", ScpSl15DamageInfo.DescribeDamageHandler(new WarheadDamageHandler()).CauseCode);
        Assert.Equal("explosion", ScpSl15DamageInfo.DescribeDamageHandler(new ExplosionDamageHandler()).CauseCode);
        Assert.Equal("micro_hid", ScpSl15DamageInfo.DescribeDamageHandler(new MicroHidDamageHandler()).CauseCode);
        Assert.Equal("jailbird", ScpSl15DamageInfo.DescribeDamageHandler(new JailbirdDamageHandler()).CauseCode);
        Assert.Equal("disruptor", ScpSl15DamageInfo.DescribeDamageHandler(new DisruptorDamageHandler()).CauseCode);
        Assert.Equal("recontainment", ScpSl15DamageInfo.DescribeDamageHandler(new RecontainmentDamageHandler()).CauseCode);
        Assert.Equal("scp", ScpSl15DamageInfo.DescribeDamageHandler(new ScpDamageHandler()).CauseCode);
        Assert.Equal("scp049", ScpSl15DamageInfo.DescribeDamageHandler(new Scp049DamageHandler()).CauseCode);
        Assert.Equal("universal", ScpSl15DamageInfo.DescribeDamageHandler(new UniversalDamageHandler()).CauseCode);
        Assert.Equal("custom", ScpSl15DamageInfo.DescribeDamageHandler(new CustomReasonDamageHandler()).CauseCode);

        // 继承自基类的 ServerLogsText 可正确读取，未映射英文死因代码回退日志原文
        var customReason = ScpSl15DamageInfo.DescribeDamageHandler(new CustomReasonDamageHandler());
        Assert.Equal("Admin slay", customReason.ServerLogsText);
        Assert.Equal("Admin slay", ScpSl15DamageInfo.FormatLocalizedDeathCause(customReason));

        // 抛异常属性绝不向外冒泡，安全降级为空日志文本
        var throwing = ScpSl15DamageInfo.DescribeDamageHandler(new ThrowingDamageHandler());
        Assert.Equal("throwingdamagehandler", throwing.CauseCode);
        Assert.Equal("", throwing.ServerLogsText);
        Assert.Equal("throwingdamagehandler", ScpSl15DamageInfo.FormatLocalizedDeathCause(throwing));

        // null 与仅 HandlerType 兜底
        Assert.Equal("", ScpSl15DamageInfo.FormatLocalizedDeathCause(null!));
        Assert.Equal("SomeHandler", ScpSl15DamageInfo.FormatLocalizedDeathCause(new DamageCauseInfo("SomeHandler", "", "", "")));

        // 未来新增枚举值规整为小写保留
        Assert.Equal("tailwhip", ScpSl15DamageInfo.NormalizeScp953Detail(" TailWhip "));
        Assert.Equal("", ScpSl15DamageInfo.NormalizeScp953Detail("  "));
        Assert.Equal("overcharge", ScpSl15DamageInfo.NormalizeTeslaDetail(" Overcharge "));
        Assert.Equal("", ScpSl15DamageInfo.NormalizeTeslaDetail(null));
    }
}
