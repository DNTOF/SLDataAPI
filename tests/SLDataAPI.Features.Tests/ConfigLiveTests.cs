// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Linq;
using System.Reflection;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class ConfigLiveTests
{
    // ────────────── ConfigAccessor：闸门读实时配置 ──────────────

    [Fact]
    public void Accessor_ReturnsLiveConfig_AndFollowsReplacement()
    {
        var startup = new Config { DangerZoneEnabled = false };
        Config? live = startup;
        var acc = new ConfigAccessor(() => live, startup);

        Assert.Same(startup, acc.Current);
        Assert.False(acc.Current.DangerZoneEnabled);

        // 模拟 labapi reload configs：插件换上新的 Config 实例
        live = new Config { DangerZoneEnabled = true, DangerPluginsEnabled = true };
        Assert.True(acc.Current.DangerZoneEnabled);
        Assert.True(acc.Current.DangerPluginsEnabled);
    }

    [Fact]
    public void Accessor_FallsBackToStartupConfig_WhenPluginGone()
    {
        var startup = new Config { DangerZoneEnabled = true };
        var acc = new ConfigAccessor(() => null, startup);
        Assert.Same(startup, acc.Current);
    }

    [Fact]
    public void Accessor_RejectsNulls()
    {
        Assert.Throws<ArgumentNullException>(() => new ConfigAccessor(null!, new Config()));
        Assert.Throws<ArgumentNullException>(() => new ConfigAccessor(() => null, null!));
    }

    // ────────────── RuntimeSettings：传输方式仅重启生效 ──────────────

    [Theory]
    [InlineData("ws", true)]
    [InlineData("WS", true)]
    [InlineData(" ws ", true)]
    [InlineData("http", false)]
    [InlineData("", false)]
    public void RuntimeSettings_CapturesTransportSnapshot(string configured, bool expectWs)
    {
        RuntimeSettings.Capture(new Config { ControlTransport = configured });
        Assert.Equal(expectWs, RuntimeSettings.IsWsTransport);

        // 之后即使配置对象被改成另一种，快照不变（需重启才生效）
        var later = new Config { ControlTransport = expectWs ? "http" : "ws" };
        Assert.Equal(expectWs, RuntimeSettings.IsWsTransport);
        Assert.NotEqual(later.ControlTransport, RuntimeSettings.ControlTransport);
        RuntimeSettings.Capture(new Config());
    }

    // ────────────── ConfigReloadDiff ──────────────

    [Fact]
    public void Diff_NoChange_IsEmpty()
    {
        ConfigReloadResult r = ConfigReloadDiff.Compare(new Config(), new Config());
        Assert.False(r.HasChanges);
    }

    [Fact]
    public void Diff_DangerGatesAndLimits_AreAppliedLive()
    {
        var before = new Config();
        var after = new Config
        {
            DangerZoneEnabled = true,
            DangerTerminalEnabled = true,
            DangerFilesEnabled = true,
            DangerMaxBodyBytes = 1024,
            TerminalMaxSessions = 4,
            AdaptedPluginActions = false,
            DeveloperMode = true,
            LogThrottleSeconds = 5,
            AuthBanThreshold = 20,
            VoiceRecordWarnTotalBytes = 1024L * 1024L * 512L,
        };

        ConfigReloadResult r = ConfigReloadDiff.Compare(before, after);
        Assert.Empty(r.RestartRequired);
        Assert.Contains("danger_zone_enabled", r.Applied);
        Assert.Contains("danger_terminal_enabled", r.Applied);
        Assert.Contains("danger_files_enabled", r.Applied);
        Assert.Contains("danger_max_body_bytes", r.Applied);
        Assert.Contains("terminal_max_sessions", r.Applied);
        Assert.Contains("adapted_plugin_actions", r.Applied);
        Assert.Contains("developer_mode", r.Applied);
        Assert.Contains("log_throttle_seconds", r.Applied);
        Assert.Contains("auth_ban_threshold", r.Applied);
        Assert.Contains("voice_record_warn_total_bytes", r.Applied);
        Assert.Equal(40, before.AuthBanThreshold);
        Assert.Equal(2147483648L, before.VoiceRecordWarnTotalBytes);
    }

    [Fact]
    public void Diff_StartupBoundSettings_RequireRestart()
    {
        var before = new Config();
        var after = new Config
        {
            HttpPort = before.HttpPort + 1,
            TlsMode = "required",
            ControlTransport = "ws",
            VoicePort = before.VoicePort + 1,
            VoiceEnabled = !before.VoiceEnabled,
            RoundReplay = false,
            DangerAuditLog = "x.log",
        };

        ConfigReloadResult r = ConfigReloadDiff.Compare(before, after);
        Assert.Empty(r.Applied);
        Assert.Equal(
            new[] { "control_transport", "danger_audit_log", "http_port", "round_replay", "tls_mode", "voice_enabled", "voice_port" },
            r.RestartRequired.ToArray());
    }

    [Fact]
    public void Diff_MixedChanges_AreSplitAndSorted()
    {
        var after = new Config { DangerZoneEnabled = true, HttpPort = 9999, DangerReplaysEnabled = true };
        ConfigReloadResult r = ConfigReloadDiff.Compare(new Config(), after);
        Assert.Equal(new[] { "danger_replays_enabled", "danger_zone_enabled" }, r.Applied.ToArray());
        Assert.Equal(new[] { "http_port" }, r.RestartRequired.ToArray());
    }

    [Fact]
    public void Diff_NeverContainsConfigValues()
    {
        var after = new Config { VerifyToken = "Sup3r$ecret!Value", WebdavPassword = "hunter2-hunter2" };
        ConfigReloadResult r = ConfigReloadDiff.Compare(new Config(), after);
        string all = string.Join(",", r.Applied.Concat(r.RestartRequired));
        Assert.DoesNotContain("Sup3r", all);
        Assert.DoesNotContain("hunter2", all);
        Assert.Contains("verify_token", all);
        Assert.Contains("webdav_password", all);
    }

    [Fact]
    public void Diff_NullInputs_AreEmpty()
    {
        Assert.False(ConfigReloadDiff.Compare(null, new Config()).HasChanges);
        Assert.False(ConfigReloadDiff.Compare(new Config(), null).HasChanges);
    }

    [Theory]
    [InlineData("DangerZoneEnabled", "danger_zone_enabled")]
    [InlineData("HttpPort", "http_port")]
    [InlineData("ApikeyCopyToClipboard", "apikey_copy_to_clipboard")]
    [InlineData("DeveloperMode", "developer_mode")]
    [InlineData("Debug", "debug")]
    public void ToYamlKey_ConvertsPascalToSnake(string prop, string expected)
    {
        Assert.Equal(expected, ConfigReloadDiff.ToYamlKey(prop));
    }

    [Fact]
    public void RestartOnlyKeys_AllMapToRealConfigProperties()
    {
        var keys = typeof(Config)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => ConfigReloadDiff.ToYamlKey(p.Name))
            .ToHashSet(StringComparer.Ordinal);

        foreach (string k in ConfigReloadDiff.RestartOnly)
            Assert.True(keys.Contains(k), $"RestartOnly 含有不存在的配置键: {k}");
    }

    [Fact]
    public void AllDangerSwitchesAndLimits_AreLive()
    {
        foreach (PropertyInfo p in typeof(Config).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            string key = ConfigReloadDiff.ToYamlKey(p.Name);
            if (key.StartsWith("danger_", StringComparison.Ordinal) && key != "danger_audit_log" && key != "danger_audit_max_records")
                Assert.False(ConfigReloadDiff.RestartOnly.Contains(key), $"{key} 应当热生效");
        }
    }

    [Fact]
    public void Clone_IsIndependentCopy()
    {
        var src = new Config { HttpPort = 18081, PushIntervalSeconds = 8, DangerZoneEnabled = true };
        Config copy = ConfigReloadDiff.Clone(src);
        Assert.NotSame(src, copy);
        Assert.Equal(18081, copy.HttpPort);
        Assert.Equal(8, copy.PushIntervalSeconds);
        Assert.True(copy.DangerZoneEnabled);
        src.HttpPort = 1;
        src.DangerZoneEnabled = false;
        Assert.Equal(18081, copy.HttpPort);
        Assert.True(copy.DangerZoneEnabled);
    }

    [Fact]
    public void Diff_RestartOnly_RevertingToStartup_IsNotWarned()
    {
        var startup = new Config { PushIntervalSeconds = 8, HttpPort = 8081 };
        var changed = ConfigReloadDiff.Clone(startup);
        changed.PushIntervalSeconds = 9;
        changed.DangerZoneEnabled = true;

        ConfigReloadResult r1 = ConfigReloadDiff.Compare(startup, changed, startup);
        Assert.Equal(new[] { "danger_zone_enabled" }, r1.Applied.ToArray());
        Assert.Equal(new[] { "push_interval_seconds" }, r1.RestartRequired.ToArray());

        var reverted = ConfigReloadDiff.Clone(changed);
        reverted.PushIntervalSeconds = 8;
        ConfigReloadResult r2 = ConfigReloadDiff.Compare(changed, reverted, startup);
        Assert.Empty(r2.Applied);
        Assert.Empty(r2.RestartRequired);
        Assert.False(r2.HasChanges);
    }

    [Fact]
    public void Diff_RestartOnly_StillDifferentFromStartup_IsWarned()
    {
        var startup = new Config { HttpPort = 8081 };
        var mid = ConfigReloadDiff.Clone(startup);
        mid.HttpPort = 8082;
        var later = ConfigReloadDiff.Clone(mid);
        later.HttpPort = 8083;

        Assert.Equal(new[] { "http_port" }, ConfigReloadDiff.Compare(startup, mid, startup).RestartRequired.ToArray());
        Assert.Equal(new[] { "http_port" }, ConfigReloadDiff.Compare(mid, later, startup).RestartRequired.ToArray());
    }

    [Fact]
    public void Capture_StoresStartupSnapshot()
    {
        var cfg = new Config { ControlTransport = "ws", PushIntervalSeconds = 8 };
        RuntimeSettings.Capture(cfg);
        try
        {
            Assert.True(RuntimeSettings.IsWsTransport);
            Assert.NotNull(RuntimeSettings.Startup);
            Assert.NotSame(cfg, RuntimeSettings.Startup);
            Assert.Equal(8, RuntimeSettings.Startup!.PushIntervalSeconds);
            cfg.PushIntervalSeconds = 99;
            Assert.Equal(8, RuntimeSettings.Startup.PushIntervalSeconds);
        }
        finally
        {
            RuntimeSettings.Capture(new Config());
        }
    }

    [Fact]
    public void HitboxFineUseHitregEvent_DefaultsFalse_AndIsLiveReloadable()
    {
        var before = new Config();
        Assert.False(before.HitboxFineUseHitregEvent);
        Assert.Equal("hitbox_fine_use_hitreg_event", ConfigReloadDiff.ToYamlKey(nameof(Config.HitboxFineUseHitregEvent)));
        Assert.DoesNotContain("hitbox_fine_use_hitreg_event", ConfigReloadDiff.RestartOnly);

        var after = new Config { HitboxFineUseHitregEvent = true };
        ConfigReloadResult diff = ConfigReloadDiff.Compare(before, after, before);
        Assert.Equal(new[] { "hitbox_fine_use_hitreg_event" }, diff.Applied.ToArray());
        Assert.Empty(diff.RestartRequired);
    }

    [Fact]
    public void TrustedProxiesAndWsControlMaxSessionsPerKey_HaveDefaults_DeepClone_AndApplyLive()
    {
        var before = new Config();
        Assert.NotNull(before.TrustedProxies);
        Assert.Empty(before.TrustedProxies);
        Assert.Equal(8, before.WsControlMaxSessionsPerKey);
        Assert.Equal("trusted_proxies", ConfigReloadDiff.ToYamlKey(nameof(Config.TrustedProxies)));
        Assert.Equal("ws_control_max_sessions_per_key", ConfigReloadDiff.ToYamlKey(nameof(Config.WsControlMaxSessionsPerKey)));
        Assert.DoesNotContain("trusted_proxies", ConfigReloadDiff.RestartOnly);
        Assert.DoesNotContain("ws_control_max_sessions_per_key", ConfigReloadDiff.RestartOnly);

        // 两个默认空列表实例对比无差异
        Assert.False(ConfigReloadDiff.Compare(new Config(), new Config()).HasChanges);

        // Clone 深拷贝 TrustedProxies，修改源列表不影响快照
        before.TrustedProxies.Add("10.0.0.0/8");
        Config cloned = ConfigReloadDiff.Clone(before);
        Assert.NotSame(before.TrustedProxies, cloned.TrustedProxies);
        Assert.False(ConfigReloadDiff.Compare(before, cloned).HasChanges);

        var after = ConfigReloadDiff.Clone(before);
        after.TrustedProxies.Add("127.0.0.1");
        after.WsControlMaxSessionsPerKey = 4;
        ConfigReloadResult diff = ConfigReloadDiff.Compare(before, after, before);
        Assert.Equal(new[] { "trusted_proxies", "ws_control_max_sessions_per_key" }, diff.Applied.ToArray());
        Assert.Empty(diff.RestartRequired);
    }

    [Fact]
    public void AutoUpdateCompatAllowPrerelease_DefaultsFalse_AndRequiresRestart()
    {
        var before = new Config();
        Assert.False(before.AutoUpdateCompatAllowPrerelease);
        Assert.Equal("auto_update_compat_allow_prerelease",
            ConfigReloadDiff.ToYamlKey(nameof(Config.AutoUpdateCompatAllowPrerelease)));
        Assert.Contains("auto_update_compat_allow_prerelease", ConfigReloadDiff.RestartOnly);

        var after = ConfigReloadDiff.Clone(before);
        after.AutoUpdateCompatAllowPrerelease = true;
        ConfigReloadResult diff = ConfigReloadDiff.Compare(before, after, before);
        Assert.Empty(diff.Applied);
        Assert.Equal(new[] { "auto_update_compat_allow_prerelease" }, diff.RestartRequired.ToArray());
    }
}