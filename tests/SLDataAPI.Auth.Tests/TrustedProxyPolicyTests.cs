// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// M-2 回归测试：trusted_proxies CIDR/单 IP 匹配、右向左 X-Forwarded-For 防伪造与多跳解析、
/// 可信代理锁定/封禁豁免、IPv6 /64 前缀聚合以及非法输入容错。
/// </summary>
public sealed class TrustedProxyPolicyTests : IDisposable
{
    public TrustedProxyPolicyTests()
    {
        TrustedProxyPolicy.SetRuntimeTrustedProxies(null);
        ControlAuth.ClearAllFailures();
    }

    public void Dispose()
    {
        TrustedProxyPolicy.SetRuntimeTrustedProxies(null);
        ControlAuth.ClearAllFailures();
    }

    [Fact]
    public void Xff_IgnoredCompletely_WhenTrustedProxiesEmptyOrTcpNotTrusted()
    {
        // 默认空 trusted_proxies：一律忽略 XFF，直接返回 TCP 来源 IP
        Assert.Equal("198.51.100.5",
            TrustedProxyPolicy.ResolveClientIp("198.51.100.5", "127.0.0.1", Array.Empty<string>()));
        Assert.Equal("198.51.100.5",
            TrustedProxyPolicy.ResolveClientIp("198.51.100.5", "203.0.113.1, 8.8.8.8", (IEnumerable<string>?)null));

        // TCP 来源未命中可信代理：伪造 XFF（包括伪造可信代理或环回 IP）全部忽略
        var trusted = TrustedProxyList.Parse(new[] { "10.0.0.0/8", "127.0.0.1", "2001:db8:1::/48" });
        Assert.Equal("198.51.100.5",
            TrustedProxyPolicy.ResolveClientIp("198.51.100.5", "127.0.0.1, 10.0.0.1", trusted));
        Assert.Equal("198.51.100.5",
            TrustedProxyPolicy.ResolveClientIp("::ffff:198.51.100.5", "1.1.1.1", trusted));
    }

    [Fact]
    public void Xff_MultiHopRightToLeft_PicksFirstUntrustedAndBlocksSpoofing()
    {
        var trusted = TrustedProxyList.Parse(new[]
        {
            "127.0.0.1",
            "10.0.0.0/8",
            "172.16.0.0/12",
            "2001:db8:cafe::/48",
        });

        // 单跳代理：客户端伪造 1.1.1.1，代理追加真实 IP 203.0.113.9
        Assert.Equal("203.0.113.9",
            TrustedProxyPolicy.ResolveClientIp("127.0.0.1", "1.1.1.1, 203.0.113.9", trusted));

        // 多跳代理：最右起 10.0.0.2（可信）-> 172.20.1.5（可信）-> 203.0.113.44（第一个非可信）；左侧伪造 127.0.0.1 被忽略
        Assert.Equal("203.0.113.44",
            TrustedProxyPolicy.ResolveClientIp(
                "10.0.0.1",
                "127.0.0.1, 8.8.8.8, 203.0.113.44, 172.20.1.5, 10.0.0.2",
                trusted));

        // IPv4 映射 IPv6 TCP 来源同样命中 IPv4 可信代理
        Assert.Equal("203.0.113.44",
            TrustedProxyPolicy.ResolveClientIp(
                "::ffff:10.0.0.1",
                "1.2.3.4, ::ffff:203.0.113.44, 10.0.0.2",
                trusted));

        // IPv6 代理链 + IPv6 客户端
        Assert.Equal("2001:db8:9999::7",
            TrustedProxyPolicy.ResolveClientIp(
                "2001:db8:cafe::1",
                "1.1.1.1, [2001:db8:9999::7], 2001:db8:cafe:2::8",
                trusted));

        // XFF 全部都是可信代理 → 回退 TCP 来源 IP
        Assert.Equal("10.0.0.1",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "127.0.0.1, 10.0.0.2", trusted));

        // XFF 为空 → 回退 TCP 来源 IP
        Assert.Equal("10.0.0.1",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "   ", trusted));
    }

    [Fact]
    public void Xff_InvalidRightmostOrEmbeddedToken_FailsClosedToTcpRemoteIp()
    {
        var trusted = TrustedProxyList.Parse(new[] { "10.0.0.0/8" });

        // 遇到非法段立即停止并回退 TCP 来源 IP，绝不越过非法段采信左侧伪造值
        Assert.Equal("10.0.0.1",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "203.0.113.9, not-an-ip", trusted));
        Assert.Equal("10.0.0.1",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "203.0.113.9, 12345, 10.0.0.2", trusted));
        Assert.Equal("10.0.0.1",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "203.0.113.9, , 10.0.0.2", trusted));
        Assert.Equal("10.0.0.1",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "203.0.113.9, 198.51.100.1:443", trusted));
        Assert.Equal("10.0.0.1",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "unknown", trusted));

        // 只要最右侧存在真实客户端 IP，左侧客户端伪造的垃圾不会影响提取
        Assert.Equal("198.51.100.22",
            TrustedProxyPolicy.ResolveClientIp("10.0.0.1", "garbage, 12345, 198.51.100.22, 10.0.0.9", trusted));
    }

    [Theory]
    [InlineData("10.0.0.0/8", "10.255.255.254", true)]
    [InlineData("10.0.0.0/8", "11.0.0.1", false)]
    [InlineData("172.16.0.0/12", "172.31.255.1", true)]
    [InlineData("172.16.0.0/12", "172.32.0.1", false)]
    [InlineData("192.168.1.128/25", "192.168.1.200", true)]
    [InlineData("192.168.1.128/25", "192.168.1.127", false)]
    [InlineData("203.0.113.5/32", "203.0.113.5", true)]
    [InlineData("203.0.113.5/32", "203.0.113.6", false)]
    [InlineData("203.0.113.5", "::ffff:203.0.113.5", true)]
    [InlineData("::ffff:10.0.0.0/104", "10.1.2.3", true)]
    [InlineData("::ffff:10.0.0.0/104", "192.168.1.1", false)]
    [InlineData("2001:db8:abcd::/48", "2001:db8:abcd:ffff::1", true)]
    [InlineData("2001:db8:abcd::/48", "2001:db8:abce::1", false)]
    [InlineData("2001:db8::1", "[2001:DB8::1]", true)]
    [InlineData("2001:db8::1", "2001:db8::2", false)]
    [InlineData("0.0.0.0/0", "198.51.100.7", true)]
    [InlineData("0.0.0.0/0", "2001:db8::1", false)]
    [InlineData("::/0", "2001:db8::1", true)]
    public void CidrAndSingleIp_Matching_IsExact(string rule, string candidate, bool expected)
    {
        Assert.True(IpNetworkRange.TryParse(rule, out IpNetworkRange range));
        var list = TrustedProxyList.Parse(new[] { rule });
        Assert.Equal(expected, list.IsTrusted(candidate));
        Assert.Equal(expected, TrustedProxyPolicy.TryParseStrictIp(candidate, out var addr) && range.Contains(addr));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-ip")]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.0/-1")]
    [InlineData("10.0.0.0/abc")]
    [InlineData("10.0.0.0/8/16")]
    [InlineData("2001:db8::/129")]
    [InlineData("2001:db8::/-5")]
    [InlineData("12345")]
    [InlineData("127.1")]
    [InlineData("010.0.0.1")]
    [InlineData("999.0.0.1")]
    [InlineData("10.0.0.1:8080")]
    [InlineData("[2001:db8::1]:443")]
    public void InvalidCidrAndIpInputs_AreRejectedSafely(string? badInput)
    {
        Assert.False(IpNetworkRange.TryParse(badInput, out _));

        var invalidSeen = new List<string>();
        var list = TrustedProxyList.Parse(new[] { badInput ?? "" }, invalidSeen.Add);
        Assert.True(list.IsEmpty);
        if (!string.IsNullOrWhiteSpace(badInput))
            Assert.Single(invalidSeen);
    }

    [Fact]
    public void RateLimitKey_Ipv4UsesFullAddress_Ipv6AggregatesBySlash64()
    {
        // IPv4：完整地址，IPv4 映射 IPv6 归一化为完整 IPv4
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("203.0.113.10", out string v4a));
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("::ffff:203.0.113.10", out string v4b));
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("203.0.113.11", out string v4c));
        Assert.Equal("203.0.113.10", v4a);
        Assert.Equal(v4a, v4b);
        Assert.NotEqual(v4a, v4c);

        // IPv6：同一 /64 不同主机位归入同一键；不同 /64 分开计数
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("2001:db8:abcd:0012:0000:0000:0000:0001", out string v6a));
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("2001:DB8:ABCD:12:dead:beef:cafe:ffff", out string v6b));
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("[2001:db8:abcd:12::99%eth0]", out string v6c));
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("2001:db8:abcd:12::/64", out string v6d));
        Assert.True(TrustedProxyPolicy.TryNormalizeRateLimitKey("2001:db8:abcd:13::1", out string v6Other));

        Assert.Equal("2001:db8:abcd:12::/64", v6a);
        Assert.Equal(v6a, v6b);
        Assert.Equal(v6a, v6c);
        Assert.Equal(v6a, v6d);
        Assert.Equal("2001:db8:abcd:13::/64", v6Other);
        Assert.NotEqual(v6a, v6Other);

        // 非法键拒绝
        Assert.False(TrustedProxyPolicy.TryNormalizeRateLimitKey("2001:db8::/48", out _));
        Assert.False(TrustedProxyPolicy.TryNormalizeRateLimitKey("10.0.0.0/24", out _));
        Assert.False(TrustedProxyPolicy.TryNormalizeRateLimitKey("unknown", out _));
        Assert.False(TrustedProxyPolicy.TryNormalizeRateLimitKey("12345", out _));
    }

    [Fact]
    public void Ipv6Slash64Aggregation_LocksAndBansAcrossRotatingHostSuffixes()
    {
        DateTime clock = new DateTime(2026, 12, 13, 15, 0, 0, DateTimeKind.Utc);
        var banPolicy = new IpBanPolicy(utcNow: () => clock);

        // 攻击者在同一个 /64 网段内每次更换不同 IPv6 后缀，仍合并计次触发 ControlAuth 锁定（10 次）与 IpBanPolicy 封禁（12 次）
        for (int i = 1; i <= 12; i++)
        {
            string rotatingIp = $"2001:db8:feed:1::{i:x}";
            ControlAuth.RegisterControlFailure(rotatingIp);
            IpBanRecord? rec = banPolicy.RecordAuthRejection(rotatingIp, configuredThreshold: 12, out bool newlyBanned);
            if (i < 12)
            {
                Assert.False(newlyBanned);
                Assert.Null(rec);
            }
            else
            {
                Assert.True(newlyBanned);
                Assert.NotNull(rec);
                Assert.Equal("2001:db8:feed:1::/64", rec!.Ip);
            }
        }

        // 同 /64 的全新地址立即命中锁定与封禁
        Assert.True(ControlAuth.IsControlLocked("2001:db8:feed:1:abcd::9999", out _));
        Assert.True(banPolicy.IsBanned("2001:db8:feed:1:abcd::9999"));

        // 相邻 /64 不受波及
        Assert.False(ControlAuth.IsControlLocked("2001:db8:feed:2::1", out _));
        Assert.False(banPolicy.IsBanned("2001:db8:feed:2::1"));

        // 支持按单 IP 或 /64 形式解封并清除锁定
        Assert.True(banPolicy.Unban("2001:db8:feed:1::/64", out string? unbannedKey));
        Assert.Equal("2001:db8:feed:1::/64", unbannedKey);
        ControlAuth.ClearAllFailuresForIp("2001:db8:feed:1::/64");
        Assert.False(banPolicy.IsBanned("2001:db8:feed:1::1"));
        Assert.False(ControlAuth.IsControlLocked("2001:db8:feed:1::1", out _));
    }

    [Fact]
    public void TrustedProxy_IsNeverLockedOrBanned_EvenWithinBannedIpv6Slash64()
    {
        var trusted = TrustedProxyList.Parse(new[] { "10.0.0.0/8", "2001:db8:beef:1::1" });
        DateTime clock = new DateTime(2026, 12, 13, 16, 0, 0, DateTimeKind.Utc);
        var banPolicy = new IpBanPolicy(utcNow: () => clock, isTrustedProxy: trusted.IsTrusted);

        // 1. 可信 IPv4 代理经历大量失败永不被锁定或封禁
        for (int i = 0; i < 100; i++)
        {
            ControlAuth.RegisterControlFailure("10.20.30.40", trusted);
            Assert.False(ControlAuth.TryAuthenticate("10.20.30.40", "wrong", "Str0ng!Pass", out _, highPrivilege: false, trustedProxies: trusted));
            IpBanRecord? rec = banPolicy.RecordAuthRejection("10.20.30.40", configuredThreshold: 5, out bool newlyBanned);
            Assert.False(newlyBanned);
            Assert.Null(rec);
        }
        Assert.False(ControlAuth.IsControlLocked("10.20.30.40", out _, trusted));
        Assert.False(banPolicy.IsBanned("10.20.30.40"));
        Assert.Equal(0, banPolicy.GetAttemptsInWindow("10.20.30.40"));

        // 2. 同 /64 内的非代理主机被封禁/锁定后，精确配置的可信 IPv6 代理（2001:db8:beef:1::1）依然完全豁免
        for (int i = 0; i < 12; i++)
        {
            ControlAuth.RegisterControlFailure("2001:db8:beef:1::99", trusted);
            banPolicy.RecordAuthRejection("2001:db8:beef:1::99", configuredThreshold: 5, out _);
        }
        Assert.True(ControlAuth.IsControlLocked("2001:db8:beef:1::88", out _, trusted));
        Assert.True(banPolicy.IsBanned("2001:db8:beef:1::88"));

        // 可信代理本身绝不被锁定或封禁
        Assert.False(ControlAuth.IsControlLocked("2001:db8:beef:1::1", out _, trusted));
        Assert.False(banPolicy.IsBanned("2001:db8:beef:1::1"));
    }

    [Fact]
    public void LegacySingleIpv6EntryInBanFile_UpgradesToSlash64OnLoad()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "sld_m2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string banFile = Path.Combine(tempDir, "ip-bans.json");
            File.WriteAllText(banFile, """
            {
              "bans": [
                { "ip": "2001:db8:aaaa:bbbb::1234", "banned_at_utc": "2026-12-12T08:00:00Z", "hit_count": 40 }
              ]
            }
            """);

            var policy = new IpBanPolicy(banFile);
            Assert.True(policy.IsBanned("2001:db8:aaaa:bbbb::5678"));
            Assert.Equal("2001:db8:aaaa:bbbb::/64", policy.ListBans()[0].Ip);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
