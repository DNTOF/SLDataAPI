// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public sealed class IpBanPolicyTests : IDisposable
{
    private readonly string _tempDir;

    public IpBanPolicyTests()
    {
        Localization.SetLanguage("zh-CN");
        ControlAuth.ClearAllFailures();
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_ipban_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        ControlAuth.ClearAllFailures();
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void AutoBan_TriggersAtThreshold_IncludingControlAuthLockedHits()
    {
        DateTime clock = new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
        string banFile = Path.Combine(_tempDir, "ip-bans.json");
        var policy = new IpBanPolicy(banFile, utcNow: () => clock);

        const string attackerIp = "203.0.113.55";
        int normalRejections = 0;
        int lockedRejections = 0;

        // 模拟真实暴力破解：前 10 次触发 ControlAuth 临时锁定，后 30 次在 auth_locked 锁定期间继续撞击，共 40 次
        for (int i = 1; i <= 40; i++)
        {
            if (ControlAuth.IsControlLocked(attackerIp, out _))
            {
                lockedRejections++;
            }
            else
            {
                ControlAuth.RegisterControlFailure(attackerIp);
                normalRejections++;
            }

            IpBanRecord? rec = policy.RecordAuthRejection(attackerIp, IpBanPolicy.DefaultThreshold, out bool newlyBanned);
            if (i < 40)
            {
                Assert.False(newlyBanned);
                Assert.Null(rec);
                Assert.False(policy.IsBanned(attackerIp));
            }
            else
            {
                Assert.True(newlyBanned);
                Assert.NotNull(rec);
                Assert.Equal(attackerIp, rec!.Ip);
                Assert.Equal(40, rec.HitCount);
                Assert.Equal(40, rec.Threshold);
                Assert.Equal(clock, rec.BannedAtUtc);
                Assert.True(policy.IsBanned(attackerIp));
            }

            clock = clock.AddSeconds(2);
        }

        Assert.Equal(10, normalRejections);
        Assert.Equal(30, lockedRejections);
        Assert.True(ControlAuth.IsControlLocked(attackerIp, out _));

        // 已封禁后重复记录不会再次触发 newlyBanned
        IpBanRecord? dup = policy.RecordAuthRejection(attackerIp, IpBanPolicy.DefaultThreshold, out bool dupNewly);
        Assert.False(dupNewly);
        Assert.NotNull(dup);
        Assert.Equal(1, policy.BannedCount);

        // 解封并清理 ControlAuth 临时锁定状态
        Assert.True(policy.Unban(attackerIp, out string? norm));
        Assert.Equal(attackerIp, norm);
        ControlAuth.ClearAllFailuresForIp(attackerIp);
        Assert.False(policy.IsBanned(attackerIp));
        Assert.False(ControlAuth.IsControlLocked(attackerIp, out _));
    }

    [Fact]
    public void SlidingWindow_ExpiresOldAttemptsOver5Minutes_NoBanWhenSpreadOut()
    {
        DateTime clock = new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);
        var policy = new IpBanPolicy(utcNow: () => clock);
        const string ip = "198.51.100.77";

        // t=0: 25 次失败（阈值 40）
        for (int i = 0; i < 25; i++)
        {
            policy.RecordAuthRejection(ip, 40, out bool banned);
            Assert.False(banned);
        }
        Assert.Equal(25, policy.GetAttemptsInWindow(ip));

        // 超过 5 分钟（5m01s）后再来 25 次 -> 前 25 次已滑出窗口，不封禁
        clock = clock.AddMinutes(5).AddSeconds(1);
        for (int i = 0; i < 25; i++)
        {
            policy.RecordAuthRejection(ip, 40, out bool banned);
            Assert.False(banned);
        }
        Assert.False(policy.IsBanned(ip));
        Assert.Equal(25, policy.GetAttemptsInWindow(ip));

        // 4 分 59 秒后（仍在 5 分钟窗口内）再来 15 次 -> 25 + 15 = 40，立即封禁
        clock = clock.AddMinutes(4).AddSeconds(59);
        for (int i = 0; i < 14; i++)
        {
            policy.RecordAuthRejection(ip, 40, out bool banned);
            Assert.False(banned);
        }
        IpBanRecord? rec = policy.RecordAuthRejection(ip, 40, out bool finalBanned);
        Assert.True(finalBanned);
        Assert.NotNull(rec);
        Assert.Equal(40, rec!.HitCount);
        Assert.True(policy.IsBanned(ip));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-999)]
    public void ThresholdZeroOrNegative_DisablesAutoBan(int threshold)
    {
        DateTime clock = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var policy = new IpBanPolicy(utcNow: () => clock);
        const string ip = "198.51.100.99";

        for (int i = 0; i < 200; i++)
        {
            IpBanRecord? rec = policy.RecordAuthRejection(ip, threshold, out bool banned);
            Assert.False(banned);
            Assert.Null(rec);
        }

        Assert.False(policy.IsBanned(ip));
        Assert.Equal(0, policy.BannedCount);
        Assert.Equal(0, policy.GetAttemptsInWindow(ip));
    }

    [Theory]
    [InlineData(-100, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(40, 40)]
    [InlineData(100000, 100000)]
    [InlineData(999999, 100000)]
    public void ClampThreshold_EnforcesBounds(int input, int expected)
    {
        Assert.Equal(expected, IpBanPolicy.ClampThreshold(input));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.5.6.7")]
    [InlineData("127.255.255.254")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    [InlineData("0:0:0:0:0:0:0:1")]
    [InlineData("::1%1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:127.5.6.7")]
    [InlineData("::ffff:7f00:1")]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    [InlineData("localhost.")]
    public void LoopbackAddresses_AreCompletelyImmune_EvenAfter1000Failures(string loopbackIp)
    {
        Assert.True(IpBanPolicy.IsLoopback(loopbackIp));

        DateTime clock = new DateTime(2026, 12, 12, 11, 0, 0, DateTimeKind.Utc);
        string banFile = Path.Combine(_tempDir, "loopback-bans.json");
        var policy = new IpBanPolicy(banFile, utcNow: () => clock);

        for (int i = 0; i < 1000; i++)
        {
            IpBanRecord? rec = policy.RecordAuthRejection(loopbackIp, configuredThreshold: 5, out bool newlyBanned);
            Assert.False(newlyBanned);
            Assert.Null(rec);
        }

        Assert.False(policy.IsBanned(loopbackIp));
        Assert.Equal(0, policy.GetAttemptsInWindow(loopbackIp));
        Assert.Equal(0, policy.BannedCount);
        Assert.False(File.Exists(banFile));
    }

    [Fact]
    public void LoopbackEntriesManuallyInjectedIntoDiskFile_AreIgnoredOnLoadAndNeverBanned()
    {
        string banFile = Path.Combine(_tempDir, "tampered-ip-bans.json");
        File.WriteAllText(banFile, """
        {
          "bans": [
            { "ip": "127.0.0.1", "banned_at_utc": "2026-12-12T08:00:00Z", "hit_count": 99 },
            { "ip": "::1", "banned_at_utc": "2026-12-12T08:00:00Z", "hit_count": 99 },
            { "ip": "::ffff:127.5.6.7", "banned_at_utc": "2026-12-12T08:00:00Z", "hit_count": 99 },
            { "ip": "localhost", "banned_at_utc": "2026-12-12T08:00:00Z", "hit_count": 99 },
            { "ip": "::ffff:203.0.113.88", "banned_at_utc": "2026-12-12T08:00:00Z", "hit_count": 40 }
          ]
        }
        """);

        var policy = new IpBanPolicy(banFile);
        Assert.False(policy.IsBanned("127.0.0.1"));
        Assert.False(policy.IsBanned("::1"));
        Assert.False(policy.IsBanned("::ffff:127.5.6.7"));
        Assert.False(policy.IsBanned("localhost"));
        Assert.True(policy.IsBanned("203.0.113.88"));
        Assert.True(policy.IsBanned("::ffff:203.0.113.88"));
        Assert.Equal(1, policy.BannedCount);
    }

    [Fact]
    public void Ipv4MappedIpv6_SharesNormalizedKey_ForCountingBanAndUnban()
    {
        DateTime clock = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        var policy = new IpBanPolicy(utcNow: () => clock);

        // 3 次 IPv4 + 2 次 IPv4 映射 IPv6 = 共 5 次 -> 触发封禁，键规整为 IPv4
        for (int i = 0; i < 3; i++)
            policy.RecordAuthRejection("203.0.113.10", 5, out _);

        policy.RecordAuthRejection("::ffff:203.0.113.10", 5, out bool b4);
        Assert.False(b4);

        IpBanRecord? rec = policy.RecordAuthRejection("::ffff:203.0.113.10", 5, out bool b5);
        Assert.True(b5);
        Assert.NotNull(rec);
        Assert.Equal("203.0.113.10", rec!.Ip);

        Assert.True(policy.IsBanned("203.0.113.10"));
        Assert.True(policy.IsBanned("::ffff:203.0.113.10"));

        // 通过 IPv4-mapped IPv6 形式也能解封
        Assert.True(policy.Unban("::ffff:203.0.113.10", out string? norm));
        Assert.Equal("203.0.113.10", norm);
        Assert.False(policy.IsBanned("203.0.113.10"));
        Assert.False(policy.IsBanned("::ffff:203.0.113.10"));
    }

    [Fact]
    public void Persistence_RoundTrip_Unban_Clear_AndCorruptFileTolerance()
    {
        DateTime clock = new DateTime(2026, 12, 12, 13, 30, 45, DateTimeKind.Utc);
        string banFile = Path.Combine(_tempDir, "persist", "ip-bans.json");

        var p1 = new IpBanPolicy(banFile, utcNow: () => clock);
        for (int i = 0; i < 3; i++)
            p1.RecordAuthRejection("198.51.100.1", 3, out _);
        clock = clock.AddSeconds(10);
        for (int i = 0; i < 3; i++)
            p1.RecordAuthRejection("2001:DB8::1", 3, out _);

        Assert.True(File.Exists(banFile));
        Assert.False(File.Exists(banFile + ".tmp"));

        // 重启后加载同一文件：两条记录完整保留且无自动过期；IPv6 按 /64 前缀聚合封禁
        clock = clock.AddDays(30);
        var p2 = new IpBanPolicy(banFile, utcNow: () => clock);
        Assert.Equal(2, p2.BannedCount);
        Assert.True(p2.IsBanned("198.51.100.1"));
        Assert.True(p2.IsBanned("2001:db8::1"));
        Assert.True(p2.IsBanned("2001:db8::9999"));
        var list = p2.ListBans();
        Assert.Equal("2001:db8::/64", list[0].Ip); // 最新在前（IPv6 按 /64 聚合）
        Assert.Equal(3, list[0].HitCount);
        Assert.Equal("198.51.100.1", list[1].Ip);
        Assert.Equal(new DateTime(2026, 12, 12, 13, 30, 45, DateTimeKind.Utc), list[1].BannedAtUtc);

        // 解封一个并验证持久化
        Assert.True(p2.Unban("198.51.100.1", out _));
        var p3 = new IpBanPolicy(banFile, utcNow: () => clock);
        Assert.Equal(1, p3.BannedCount);
        Assert.False(p3.IsBanned("198.51.100.1"));
        Assert.True(p3.IsBanned("2001:db8::1"));

        // 清空全部并验证持久化
        Assert.Equal(1, p3.ClearAll());
        var p4 = new IpBanPolicy(banFile, utcNow: () => clock);
        Assert.Equal(0, p4.BannedCount);
        Assert.False(p4.IsBanned("2001:db8::1"));

        // 损坏文件容错：不抛异常，输出告警，视为空封禁表
        string corruptFile = Path.Combine(_tempDir, "corrupt-ip-bans.json");
        File.WriteAllText(corruptFile, "{ this is not valid json !!!");
        var warns = new List<string>();
        var pCorrupt = new IpBanPolicy(corruptFile, utcNow: () => clock, logWarn: warns.Add);
        Assert.Equal(0, pCorrupt.BannedCount);
        Assert.NotEmpty(warns);

        // 缺失文件容错：不抛异常，无告警
        var missingWarns = new List<string>();
        var pMissing = new IpBanPolicy(Path.Combine(_tempDir, "does-not-exist.json"), logWarn: missingWarns.Add);
        Assert.Equal(0, pMissing.BannedCount);
        Assert.Empty(missingWarns);
    }

    [Fact]
    public void Unban_ClearsPartialWindowCounterEvenWhenNotYetBanned()
    {
        DateTime clock = new DateTime(2026, 12, 12, 14, 0, 0, DateTimeKind.Utc);
        var policy = new IpBanPolicy(utcNow: () => clock);
        const string ip = "198.51.100.42";

        for (int i = 0; i < 4; i++)
            policy.RecordAuthRejection(ip, 5, out _);
        Assert.Equal(4, policy.GetAttemptsInWindow(ip));

        Assert.False(policy.Unban(ip, out string? norm));
        Assert.Equal(ip, norm);
        Assert.Equal(0, policy.GetAttemptsInWindow(ip));

        // 之后再来 1 次不会立即触发阈值 5
        policy.RecordAuthRejection(ip, 5, out bool banned);
        Assert.False(banned);
        Assert.Equal(1, policy.GetAttemptsInWindow(ip));
    }

    [Fact]
    public void WsEvent_SecurityIpBanned_TargetsRootSessionsOnly_AndHasExpectedPayload()
    {
        var sessions = new[]
        {
            (Id: "s-duty", Template: "duty"),
            (Id: "s-admin", Template: "admin"),
            (Id: "s-root", Template: "root"),
            (Id: "s-root-upper", Template: "ROOT"),
            (Id: "s-custom", Template: "operator"),
            (Id: "s-empty", Template: ""),
        };

        var recipients = IpBanPolicy.FilterIpBannedRecipients(sessions, s => s.Template);
        Assert.Equal(new[] { "s-root", "s-root-upper" }, recipients.Select(s => s.Id).ToArray());

        Assert.True(IpBanPolicy.CanReceiveIpBannedEvent("root"));
        Assert.True(IpBanPolicy.CanReceiveIpBannedEvent(isRoot: true));
        Assert.False(IpBanPolicy.CanReceiveIpBannedEvent("admin"));
        Assert.False(IpBanPolicy.CanReceiveIpBannedEvent("duty"));
        Assert.False(IpBanPolicy.CanReceiveIpBannedEvent((string?)null));
        Assert.False(IpBanPolicy.CanReceiveIpBannedEvent(isRoot: false));

        var bannedAt = new DateTime(2026, 12, 12, 15, 20, 30, DateTimeKind.Utc);
        var record = new IpBanRecord("203.0.113.9", bannedAt, hitCount: 40, threshold: 40);
        JObject payload = IpBanPolicy.BuildWsEventPayload(record);

        Assert.Equal("security.ip_banned", IpBanPolicy.WsEventIpBanned);
        Assert.Equal("203.0.113.9", (string?)payload["ip"]);
        Assert.Equal(40, (int?)payload["attempts_in_window"]);
        Assert.Equal(300, (int?)payload["window_seconds"]);
        Assert.Equal(40, (int?)payload["threshold"]);
        Assert.Equal(bannedAt.ToString("o", CultureInfo.InvariantCulture), (string?)payload["banned_at_utc"]);
    }

    [Fact]
    public void Localization_IpBanned_HasStableCodeInBothLanguages()
    {
        Assert.Equal("ip_banned", Localization.CodeIpBanned);

        Localization.SetLanguage("zh-CN");
        string zh = Localization.IpBanned;
        Assert.Equal("ip_banned", Localization.ErrorCodeFor(403, zh));

        Localization.SetLanguage("en");
        string en = Localization.IpBanned;
        Assert.Equal("ip_banned", Localization.ErrorCodeFor(403, en));
        Assert.NotEqual(zh, en);
    }

    [Fact]
    public void ClearAllFailuresForIp_ClearsBothRawAndIpv4MappedControlAuthEntries()
    {
        const string mapped = "::ffff:198.51.100.200";
        const string v4 = "198.51.100.200";

        for (int i = 0; i < 12; i++)
            ControlAuth.RegisterControlFailure(mapped);
        Assert.True(ControlAuth.IsControlLocked(mapped, out _));

        // 通过规范化 IPv4 也能清掉 ::ffff: 形式的锁定
        ControlAuth.ClearAllFailuresForIp(v4);
        Assert.False(ControlAuth.IsControlLocked(mapped, out _));
    }
}
