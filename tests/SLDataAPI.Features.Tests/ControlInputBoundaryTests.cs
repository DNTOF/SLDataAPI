// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using SLDataAPI.Control;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>
/// RA 控制面入参校验与边界/失败路径回归测试：
/// 覆盖坐标/血量/效果时长/波次倒计时/封禁类型/消息类型/插件管理动作/适配插件路径拆分与玩家查找。
/// </summary>
public class ControlInputBoundaryTests
{
    private sealed class FakePlayer
    {
        public int Id { get; init; }
        public string? UserId { get; init; }
        public string? Ip { get; init; }
        public string? Nickname { get; init; }
    }

    [Theory]
    [InlineData(0f, 0f, 0f, true)]
    [InlineData(-123.5f, 999.25f, 45.75f, true)]
    [InlineData(float.NaN, 0f, 0f, false)]
    [InlineData(0f, float.PositiveInfinity, 0f, false)]
    [InlineData(0f, 0f, float.NegativeInfinity, false)]
    [InlineData(float.NaN, float.NaN, float.NaN, false)]
    public void TryValidateCoordinates_RejectsNonFinite(float x, float y, float z, bool expected)
    {
        Assert.Equal(expected, FeatureInputRules.TryValidateCoordinates(x, y, z));
    }

    [Theory]
    [InlineData(0f, true, 0f)]
    [InlineData(100f, true, 100f)]
    [InlineData(-10f, true, 0f)]
    [InlineData(float.NaN, false, 0f)]
    [InlineData(float.PositiveInfinity, false, 0f)]
    [InlineData(float.NegativeInfinity, false, 0f)]
    public void TryNormalizeNonNegativeFinite_ClampsAndRejectsNonFinite(float raw, bool ok, float expected)
    {
        Assert.Equal(ok, FeatureInputRules.TryNormalizeNonNegativeFinite(raw, out float val));
        if (ok)
            Assert.Equal(expected, val);
    }

    [Theory]
    [InlineData(0f, true, 0.1f)]
    [InlineData(-5f, true, 0.1f)]
    [InlineData(0.05f, true, 0.1f)]
    [InlineData(0.1f, true, 0.1f)]
    [InlineData(30f, true, 30f)]
    [InlineData(float.NaN, false, 0f)]
    [InlineData(float.PositiveInfinity, false, 0f)]
    [InlineData(float.NegativeInfinity, false, 0f)]
    public void TryNormalizeEffectDuration_ClampsFloorAndRejectsNonFinite(float raw, bool ok, float expected)
    {
        Assert.Equal(ok, FeatureInputRules.TryNormalizeEffectDuration(raw, out float val));
        if (ok)
            Assert.Equal(expected, val, 3);
    }

    [Theory]
    [InlineData(-1f, true)]
    [InlineData(0f, true)]
    [InlineData(120.5f, true)]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    [InlineData(float.NegativeInfinity, false)]
    public void TryValidateWaveSeconds_RejectsNonFinite(float seconds, bool expected)
    {
        Assert.Equal(expected, FeatureInputRules.TryValidateWaveSeconds(seconds));
    }

    [Theory]
    [InlineData(null, true, "steam")]
    [InlineData("", true, "steam")]
    [InlineData("   ", true, "steam")]
    [InlineData("steam", true, "steam")]
    [InlineData("STEAM", true, "steam")]
    [InlineData("  ip  ", true, "ip")]
    [InlineData("IP", true, "ip")]
    [InlineData("userid", false, "")]
    [InlineData("all", false, "")]
    public void TryNormalizeBanType_NormalizesAndRejectsUnknown(string? raw, bool ok, string expected)
    {
        Assert.Equal(ok, FeatureInputRules.TryNormalizeBanType(raw, out string normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null, true, "hint")]
    [InlineData("", true, "hint")]
    [InlineData("  ", true, "hint")]
    [InlineData("hint", true, "hint")]
    [InlineData("HINT", true, "hint")]
    [InlineData("broadcast", true, "broadcast")]
    [InlineData("  Broadcast ", true, "broadcast")]
    [InlineData("toast", false, "")]
    [InlineData("console", false, "")]
    public void TryNormalizeMsgType_NormalizesAndRejectsUnknown(string? raw, bool ok, string expected)
    {
        Assert.Equal(ok, FeatureInputRules.TryNormalizeMsgType(raw, out string normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null, true, "list")]
    [InlineData("", true, "list")]
    [InlineData("   ", true, "list")]
    [InlineData("list", true, "list")]
    [InlineData("LIST", true, "list")]
    [InlineData(" reload ", true, "reload")]
    [InlineData("STAGE", true, "stage")]
    [InlineData("clear", true, "clear")]
    [InlineData("Apply", true, "apply")]
    [InlineData("delete", false, "")]
    [InlineData("unload", false, "")]
    public void TryNormalizePluginAction_NormalizesAndRejectsUnknown(string? raw, bool ok, string expected)
    {
        Assert.Equal(ok, FeatureInputRules.TryNormalizePluginAction(raw, out string normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("/control/adapted/com.example.shop/grant", "/control/adapted/", "com.example.shop", "grant")]
    [InlineData("/control/Adapted/HitINF/reset", "/control/adapted/", "HitINF", "reset")]
    [InlineData("/plugins/my.plugin/status", "/plugins/", "my.plugin", "status")]
    [InlineData("/Plugins/EchoExpress/catalog", "/plugins/", "EchoExpress", "catalog")]
    public void TrySplitAdaptedActionPath_ValidTwoSegments(
        string path, string prefix, string expectedPlugin, string expectedAction)
    {
        Assert.True(FeatureInputRules.TrySplitAdaptedActionPath(
            path, prefix, out string pluginId, out string actionPath, out bool badChars));
        Assert.False(badChars);
        Assert.Equal(expectedPlugin, pluginId);
        Assert.Equal(expectedAction, actionPath);
    }

    [Theory]
    [InlineData("/control/adapted/", "/control/adapted/", false)]
    [InlineData("/control/adapted/only-plugin", "/control/adapted/", false)]
    [InlineData("/control/adapted/a/b/c", "/control/adapted/", false)]
    [InlineData("/other/a/b", "/control/adapted/", false)]
    [InlineData(null, "/control/adapted/", false)]
    [InlineData("/control/adapted//a/b", "/control/adapted/", true)]
    [InlineData("/control/adapted/a//b", "/control/adapted/", true)]
    [InlineData("/control/adapted/a/b/", "/control/adapted/", true)]
    [InlineData("/control/adapted/../b", "/control/adapted/", true)]
    [InlineData("/control/adapted/a/..", "/control/adapted/", true)]
    [InlineData("/control/adapted/./b", "/control/adapted/", true)]
    [InlineData("/control/adapted/a/.", "/control/adapted/", true)]
    [InlineData("/control/adapted/a%2Fb/c", "/control/adapted/", true)]
    [InlineData("/control/adapted/a/b%2e%2e", "/control/adapted/", true)]
    [InlineData("/control/adapted/a\\b/c", "/control/adapted/", true)]
    [InlineData("/plugins/a//b", "/plugins/", true)]
    [InlineData("/plugins/a/b/", "/plugins/", true)]
    public void TrySplitAdaptedActionPath_RejectsMalformedAndTraversal(
        string? path, string prefix, bool expectedBadChars)
    {
        Assert.False(FeatureInputRules.TrySplitAdaptedActionPath(
            path, prefix, out string pluginId, out string actionPath, out bool badChars));
        Assert.Equal(expectedBadChars, badChars);
        Assert.Equal("", pluginId);
        Assert.Equal("", actionPath);
    }

    [Fact]
    public void PlayerLookup_HandlesTrimPriorityIpGateAndNulls()
    {
        var players = new List<FakePlayer>
        {
            null!,
            new FakePlayer { Id = 7, UserId = "76561198000000001@steam", Ip = "192.0.2.10", Nickname = "Alpha" },
            new FakePlayer { Id = 8, UserId = "76561198000000002@steam", Ip = "192.0.2.20", Nickname = "7" },
        };

        // 空白自动裁剪，且 PlayerId 优先级高于昵称 "7"
        var byId = PlayerLookup.Find("  7  ", players, p => p.Id, p => p.UserId, p => p.Ip, p => p.Nickname, allowIp: true);
        Assert.NotNull(byId);
        Assert.Equal("Alpha", byId!.Nickname);

        // UserId 大小写不敏感匹配
        var byUser = PlayerLookup.Find(" 76561198000000002@STEAM ", players, p => p.Id, p => p.UserId, p => p.Ip, p => p.Nickname, allowIp: false);
        Assert.NotNull(byUser);
        Assert.Equal(8, byUser!.Id);

        // allowIp = false 时不允许用 IP 定位（防 /control/player/data 借 IP 探测）
        var blockedIp = PlayerLookup.Find("192.0.2.10", players, p => p.Id, p => p.UserId, p => p.Ip, p => p.Nickname, allowIp: false);
        Assert.Null(blockedIp);

        var allowedIp = PlayerLookup.Find(" 192.0.2.10 ", players, p => p.Id, p => p.UserId, p => p.Ip, p => p.Nickname, allowIp: true);
        Assert.NotNull(allowedIp);
        Assert.Equal(7, allowedIp!.Id);

        // 空目标与空列表安全返回 null
        Assert.Null(PlayerLookup.Find(null, players, p => p.Id, p => p.UserId, p => p.Ip, p => p.Nickname, allowIp: true));
        Assert.Null(PlayerLookup.Find("   ", players, p => p.Id, p => p.UserId, p => p.Ip, p => p.Nickname, allowIp: true));
        Assert.Null(PlayerLookup.Find<FakePlayer>("Alpha", null!, p => p.Id, p => p.UserId, p => p.Ip, p => p.Nickname, allowIp: true));
    }
}
