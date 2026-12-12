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
}
