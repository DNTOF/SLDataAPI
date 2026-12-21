// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>
/// 2.6.4 转正功能的默认值与热重载归类：adapted_plugin_actions / file_root_ws / round_replay 默认开启，
/// 回放保留与帧上限的默认值，以及危险区默认全部关闭（新功能默认开启不得顺带打开危险区）。
/// </summary>
public sealed class Config26xDefaultsTests
{
    [Fact]
    public void PromotedFeatures_DefaultOn()
    {
        var c = new Config();
        Assert.True(c.AdaptedPluginActions);
        Assert.True(c.FileRootWs);
        Assert.True(c.RoundReplay);
    }

    [Fact]
    public void ReplayLimits_HaveDocumentedDefaults()
    {
        var c = new Config();
        Assert.Equal(5, c.ReplayMaxRounds);
        Assert.Equal(32L * 1024 * 1024, c.ReplayMaxFrameBytes);
    }

    [Fact]
    public void DangerZoneAndSubSwitches_StayOffByDefault()
    {
        var c = new Config();
        Assert.False(c.DangerZoneEnabled);
        Assert.False(c.DangerFilesEnabled);
        Assert.False(c.DangerTerminalEnabled);
        Assert.False(c.DangerRecordingsEnabled);
        Assert.False(c.DangerPluginsEnabled);
        Assert.False(c.DangerReplaysEnabled);
    }

    [Fact]
    public void TlsMode_DefaultsToOptional()
    {
        Assert.Equal("optional", new Config().TlsMode);
    }

    [Fact]
    public void AutoInstallModulesFromAudit_DefaultsOn_AndRequiresRestart()
    {
        Assert.True(new Config().AutoInstallModulesFromAudit);
        Assert.Equal("auto_install_modules_from_audit", ConfigReloadDiff.ToYamlKey(nameof(Config.AutoInstallModulesFromAudit)));
        Assert.Contains("auto_install_modules_from_audit", ConfigReloadDiff.RestartOnly);
    }

    [Fact]
    public void NoBetaPrefixedSwitchesRemain()
    {
        var beta = typeof(Config).GetProperties()
            .Select(p => ConfigReloadDiff.ToYamlKey(p.Name))
            .Where(k => k.StartsWith("beta_", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(beta);
    }

    [Theory]
    [InlineData(nameof(Config.AdaptedPluginActions), "adapted_plugin_actions")]
    [InlineData(nameof(Config.FileRootWs), "file_root_ws")]
    [InlineData(nameof(Config.RoundReplay), "round_replay")]
    [InlineData(nameof(Config.ReplayMaxRounds), "replay_max_rounds")]
    [InlineData(nameof(Config.ReplayMaxFrameBytes), "replay_max_frame_bytes")]
    public void PromotedSwitches_UseStableYamlKeys(string property, string yaml)
    {
        Assert.Equal(yaml, ConfigReloadDiff.ToYamlKey(property));
    }

    [Fact]
    public void ReplaySettings_RequireRestart_WhileAdaptedAndFileRootWsApplyLive()
    {
        var before = new Config();
        var after = new Config
        {
            RoundReplay = false,
            ReplayMaxRounds = 9,
            ReplayMaxFrameBytes = 1024L * 1024,
            AdaptedPluginActions = false,
            FileRootWs = false,
        };

        var r = ConfigReloadDiff.Compare(before, after);

        Assert.Contains("round_replay", r.RestartRequired);
        Assert.Contains("replay_max_rounds", r.RestartRequired);
        Assert.Contains("replay_max_frame_bytes", r.RestartRequired);
        Assert.Contains("adapted_plugin_actions", r.Applied);
        Assert.Contains("file_root_ws", r.Applied);
    }
}
