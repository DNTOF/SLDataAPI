// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class OutboundUrlGuardTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.254")]
    [InlineData("100.64.0.1")]
    [InlineData("100.100.100.200")]
    [InlineData("100.127.255.254")]
    [InlineData("169.254.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("224.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:192.168.1.10")]
    [InlineData("::ffff:100.64.0.1")]
    [InlineData("fc00::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("fe80::1")]
    [InlineData("febf::ffff")]
    [InlineData("ff02::1")]
    [InlineData("2002:7f00:0001::1")]
    [InlineData("2002:0a00:0001::1")]
    [InlineData("2002:a9fe:a9fe::1")]
    [InlineData("64:ff9b::169.254.169.254")]
    [InlineData("64:ff9b::10.0.0.1")]
    [InlineData("2001:0000:4136:e378:8000:63bf:3fff:fdd2")]
    public void IsDisallowedIpAddress_BlocksPrivateLoopbackLinkLocalMetadataAndTunnelAddresses(string ipText)
    {
        IPAddress ip = IPAddress.Parse(ipText);
        Assert.True(OutboundUrlGuard.IsDisallowedIpAddress(ip, out string reason), $"Expected blocked: {ipText}");
        Assert.False(string.IsNullOrEmpty(reason));
    }

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("93.184.216.34")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946")]
    public void IsDisallowedIpAddress_AllowsPublicUnicastAddresses(string ipText)
    {
        IPAddress ip = IPAddress.Parse(ipText);
        Assert.False(OutboundUrlGuard.IsDisallowedIpAddress(ip, out string reason), $"Unexpectedly blocked: {ipText} ({reason})");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/list.yml")]
    [InlineData("https://example.com/a b.yml")]
    [InlineData("https://example.com/a\nb.yml")]
    [InlineData("https://user:pass@example.com/list.yml")]
    public void ValidateSyntax_RejectsInvalidSchemeWhitespaceOrCredentials(string url)
    {
        var res = OutboundUrlGuard.ValidateSyntax(url);
        Assert.False(res.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeInvalidUrl, res.Code);
    }

    [Theory]
    [InlineData("http://localhost/songs.yml")]
    [InlineData("http://sub.localhost/songs.yml")]
    [InlineData("http://metadata.google.internal/computeMetadata/v1/")]
    [InlineData("http://service.local/songs.yml")]
    public void ValidateSyntax_BlocksLocalHostnamesBeforeDns(string url)
    {
        var res = OutboundUrlGuard.ValidateSyntax(url);
        Assert.False(res.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeSsrfBlocked, res.Code);
    }

    [Fact]
    public void ValidateUrlAndDns_ChecksAllResolvedAddresses_AndFailsClosedOnDnsError()
    {
        // 双记录混含一个公网 + 一个私网地址：必须整体拦截
        var mixed = OutboundUrlGuard.ValidateUrlAndDns(
            "https://dual.example.test/playlist.yml",
            _ => new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5") });
        Assert.False(mixed.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeSsrfBlocked, mixed.Code);

        // 全部解析为公网 IPv4/IPv6：放行
        var clean = OutboundUrlGuard.ValidateUrlAndDns(
            "https://public.example.test/playlist.yml",
            _ => new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("2606:2800:220:1:248:1893:25c8:1946") });
        Assert.True(clean.Allowed);
        Assert.Equal("https://public.example.test/playlist.yml", clean.FinalUrl);

        // DNS 抛出异常或返回空数组：fail-closed 拒绝
        var err = OutboundUrlGuard.ValidateUrlAndDns(
            "https://nxdomain.example.test/playlist.yml",
            _ => throw new InvalidOperationException("dns failure"));
        Assert.False(err.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeSsrfBlocked, err.Code);

        var empty = OutboundUrlGuard.ValidateUrlAndDns(
            "https://empty.example.test/playlist.yml",
            _ => Array.Empty<IPAddress>());
        Assert.False(empty.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeSsrfBlocked, empty.Code);

        // 直接 IP 字面量（169.254.169.254 / [::1]）：不走 DNS 即直接拦截
        int dnsCalls = 0;
        var metadata = OutboundUrlGuard.ValidateUrlAndDns(
            "http://169.254.169.254/latest/meta-data/",
            _ => { dnsCalls++; return new[] { IPAddress.Parse("93.184.216.34") }; });
        Assert.False(metadata.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeSsrfBlocked, metadata.Code);
        Assert.Equal(0, dnsCalls);
    }

    [Fact]
    public async Task ValidateUrlWithRedirects_BlocksRedirectToPrivateMetadataOrNonHttpScheme()
    {
        var dnsMap = new Dictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["public.example.test"] = new[] { IPAddress.Parse("93.184.216.34") },
            ["cdn.example.test"] = new[] { IPAddress.Parse("1.1.1.1") },
            ["evil-internal.example.test"] = new[] { IPAddress.Parse("192.168.1.20") },
        };

        // 1) 公网 302 跳转到云元数据 169.254.169.254 -> 拦截
        var toMetadata = await OutboundUrlGuard.ValidateUrlWithRedirectsAsync(
            "https://public.example.test/start.yml",
            host => dnsMap[host],
            (uri, _) =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data/");
                return Task.FromResult(r);
            },
            allowRedirects: true);
        Assert.False(toMetadata.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeSsrfBlocked, toMetadata.Code);
        Assert.Equal(1, toMetadata.RedirectCount);

        // 2) 公网 302 跳转到解析为内网 IP 的域名 -> 拦截
        var toPrivateHost = await OutboundUrlGuard.ValidateUrlWithRedirectsAsync(
            "https://public.example.test/start.yml",
            host => dnsMap[host],
            (uri, _) =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("http://evil-internal.example.test/admin");
                return Task.FromResult(r);
            },
            allowRedirects: true);
        Assert.False(toPrivateHost.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeSsrfBlocked, toPrivateHost.Code);

        // 3) 公网 302 跳转到 file:// -> 拦截
        var toFile = await OutboundUrlGuard.ValidateUrlWithRedirectsAsync(
            "https://public.example.test/start.yml",
            host => dnsMap[host],
            (uri, _) =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("file:///etc/passwd");
                return Task.FromResult(r);
            },
            allowRedirects: true);
        Assert.False(toFile.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeInvalidUrl, toFile.Code);

        // 4) 公网 -> 公网合法重定向 -> 返回最终校验通过的 URL
        var okRedirect = await OutboundUrlGuard.ValidateUrlWithRedirectsAsync(
            "https://public.example.test/old.yml",
            host => dnsMap[host],
            (uri, _) =>
            {
                if (uri.Host == "public.example.test")
                {
                    var r = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                    r.Headers.Location = new Uri("https://cdn.example.test/final.yml");
                    return Task.FromResult(r);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            },
            allowRedirects: true);
        Assert.True(okRedirect.Allowed);
        Assert.Equal("https://cdn.example.test/final.yml", okRedirect.FinalUrl);
        Assert.Equal(1, okRedirect.RedirectCount);

        // 5) 禁止跟随重定向模式：即使目标为公网也拦截
        var noRedirect = await OutboundUrlGuard.ValidateUrlWithRedirectsAsync(
            "https://public.example.test/old.yml",
            host => dnsMap[host],
            (uri, _) =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("https://cdn.example.test/final.yml");
                return Task.FromResult(r);
            },
            allowRedirects: false);
        Assert.False(noRedirect.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeRedirectBlocked, noRedirect.Code);

        // 6) 重定向死循环超上限 -> 拦截
        var loop = await OutboundUrlGuard.ValidateUrlWithRedirectsAsync(
            "https://public.example.test/loop",
            host => dnsMap[host],
            (uri, _) =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                r.Headers.Location = new Uri("https://public.example.test/loop");
                return Task.FromResult(r);
            },
            allowRedirects: true,
            maxRedirects: 2);
        Assert.False(loop.Allowed);
        Assert.Equal(OutboundUrlGuard.CodeRedirectBlocked, loop.Code);
        Assert.Equal(2, loop.RedirectCount);
    }
}
