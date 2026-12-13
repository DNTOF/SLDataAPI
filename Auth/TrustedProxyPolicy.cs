// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace SLDataAPI.Auth;

/// <summary>
/// 单个可信代理地址或 CIDR 网段（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
/// IPv4 映射 IPv6 地址（<c>::ffff:a.b.c.d</c> 及 <c>::ffff:0:0/96+</c>）自动规整为 IPv4。
/// </summary>
public readonly struct IpNetworkRange
{
    public AddressFamily AddressFamily { get; }
    public int PrefixLength { get; }
    private readonly byte[] _networkBytes;

    private IpNetworkRange(AddressFamily family, byte[] networkBytes, int prefixLength)
    {
        AddressFamily = family;
        _networkBytes = networkBytes;
        PrefixLength = prefixLength;
    }

    public static bool TryParse(string? raw, out IpNetworkRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string text = raw!.Trim();
        int slash = text.IndexOf('/');
        if (slash < 0)
        {
            if (!TrustedProxyPolicy.TryParseStrictIp(text, out IPAddress? single) || single == null)
                return false;

            int bits = single.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            range = new IpNetworkRange(single.AddressFamily, single.GetAddressBytes(), bits);
            return true;
        }

        // 禁止出现多个 '/'
        if (text.IndexOf('/', slash + 1) >= 0)
            return false;

        string ipPart = text.Substring(0, slash).Trim();
        string prefixPart = text.Substring(slash + 1).Trim();
        if (ipPart.Length == 0 || prefixPart.Length == 0)
            return false;

        if (!int.TryParse(prefixPart, NumberStyles.None, CultureInfo.InvariantCulture, out int prefixLen))
            return false;

        if (!TrustedProxyPolicy.TryParseStrictIpRaw(ipPart, out IPAddress? parsed) || parsed == null)
            return false;

        if (parsed.AddressFamily == AddressFamily.InterNetwork)
        {
            if (prefixLen < 0 || prefixLen > 32)
                return false;
            byte[] masked = MaskBytes(parsed.GetAddressBytes(), prefixLen);
            range = new IpNetworkRange(AddressFamily.InterNetwork, masked, prefixLen);
            return true;
        }

        if (parsed.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (prefixLen < 0 || prefixLen > 128)
                return false;

            byte[] bytes = parsed.GetAddressBytes();
            // 将 IPv4 映射 IPv6 CIDR（如 ::ffff:10.0.0.0/104 或 ::ffff:0:0/96）统一映射为 IPv4 网段
            if (prefixLen >= 96 && IsIpv4MappedBytes(bytes))
            {
                int v4Prefix = prefixLen - 96;
                byte[] v4Bytes = new byte[4];
                Array.Copy(bytes, 12, v4Bytes, 0, 4);
                range = new IpNetworkRange(AddressFamily.InterNetwork, MaskBytes(v4Bytes, v4Prefix), v4Prefix);
                return true;
            }

            range = new IpNetworkRange(AddressFamily.InterNetworkV6, MaskBytes(bytes, prefixLen), prefixLen);
            return true;
        }

        return false;
    }

    public bool Contains(IPAddress? address)
    {
        if (address == null || _networkBytes == null)
            return false;

        IPAddress norm = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (norm.AddressFamily != AddressFamily)
            return false;

        byte[] candidate = norm.GetAddressBytes();
        if (candidate.Length != _networkBytes.Length)
            return false;

        int fullBytes = PrefixLength / 8;
        int remBits = PrefixLength % 8;
        for (int i = 0; i < fullBytes; i++)
        {
            if (candidate[i] != _networkBytes[i])
                return false;
        }

        if (remBits > 0)
        {
            byte mask = (byte)(0xFF << (8 - remBits));
            if ((candidate[fullBytes] & mask) != _networkBytes[fullBytes])
                return false;
        }

        return true;
    }

    private static bool IsIpv4MappedBytes(byte[] bytes)
    {
        if (bytes.Length != 16) return false;
        for (int i = 0; i < 10; i++)
        {
            if (bytes[i] != 0) return false;
        }
        return bytes[10] == 0xFF && bytes[11] == 0xFF;
    }

    private static byte[] MaskBytes(byte[] src, int prefixLength)
    {
        byte[] result = new byte[src.Length];
        int fullBytes = prefixLength / 8;
        int remBits = prefixLength % 8;
        for (int i = 0; i < fullBytes && i < src.Length; i++)
            result[i] = src[i];
        if (remBits > 0 && fullBytes < src.Length)
        {
            byte mask = (byte)(0xFF << (8 - remBits));
            result[fullBytes] = (byte)(src[fullBytes] & mask);
        }
        return result;
    }
}

/// <summary>不可变可信代理集合（解析并缓存 CIDR 与单 IP 规则）。</summary>
public sealed class TrustedProxyList
{
    public static readonly TrustedProxyList Empty = new TrustedProxyList(Array.Empty<IpNetworkRange>());

    private readonly IpNetworkRange[] _ranges;

    private TrustedProxyList(IpNetworkRange[] ranges)
    {
        _ranges = ranges;
    }

    public int Count => _ranges.Length;
    public bool IsEmpty => _ranges.Length == 0;

    public static TrustedProxyList Parse(IEnumerable<string>? entries, Action<string>? onInvalidEntry = null)
    {
        if (entries == null)
            return Empty;

        List<IpNetworkRange>? list = null;
        foreach (string raw in entries)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            if (IpNetworkRange.TryParse(raw, out IpNetworkRange range))
            {
                (list ??= new List<IpNetworkRange>()).Add(range);
            }
            else
            {
                onInvalidEntry?.Invoke(raw.Trim());
            }
        }

        return list == null || list.Count == 0 ? Empty : new TrustedProxyList(list.ToArray());
    }

    public bool IsTrusted(string? rawIp)
    {
        if (_ranges.Length == 0)
            return false;
        if (!TrustedProxyPolicy.TryParseStrictIp(rawIp, out IPAddress? addr) || addr == null)
            return false;
        return IsTrusted(addr);
    }

    public bool IsTrusted(IPAddress? address)
    {
        if (_ranges.Length == 0 || address == null)
            return false;

        for (int i = 0; i < _ranges.Length; i++)
        {
            if (_ranges[i].Contains(address))
                return true;
        }
        return false;
    }
}

/// <summary>
/// 可信反向代理与客户端真实 IP 解析、以及鉴权限流/封禁键聚合策略（纯逻辑，无 Unity / LabAPI 依赖）。
///
/// 规则：
///   - 仅当 TCP 直连来源 IP 命中 <c>trusted_proxies</c> 时，才解析 <c>X-Forwarded-For</c>；
///   - 解析 <c>X-Forwarded-For</c> 时严格从最右侧向左扫描，取第一个不属于可信代理的合法 IP 作为客户端 IP；
///     若中途遇到非法条目或全部条目均属可信代理，则回退使用 TCP 来源 IP（fail-closed）；
///   - TCP 来源未命中 <c>trusted_proxies</c> 时一律忽略 <c>X-Forwarded-For</c>，直接使用 TCP 来源 IP；
///   - 命中 <c>trusted_proxies</c> 的地址本身永不被鉴权临时锁定或自动封禁；
///   - 鉴权失败锁定与 IP 封禁计数键：IPv4 按完整地址，IPv6 按 <c>/64</c> 前缀聚合（如 <c>2001:db8::/64</c>）。
/// </summary>
public static class TrustedProxyPolicy
{
    private static volatile TrustedProxyList _runtimeTrustedProxies = TrustedProxyList.Empty;

    /// <summary>当前生效的运行时可信代理集合（由插件启动与配置热重载同步刷新）。</summary>
    public static TrustedProxyList RuntimeTrustedProxies => _runtimeTrustedProxies;

    /// <summary>更新运行时可信代理集合（供 Plugin.EnableCore / ApplyConfigReload / DisableCore 与单测调用）。</summary>
    public static void SetRuntimeTrustedProxies(IEnumerable<string>? entries, Action<string>? onInvalidEntry = null)
    {
        _runtimeTrustedProxies = TrustedProxyList.Parse(entries, onInvalidEntry);
    }

    /// <summary>判断原始 IP 是否命中当前运行时可信代理配置（在 /64 聚合前按精确地址判定）。</summary>
    public static bool IsRuntimeTrustedProxy(string? rawIp) =>
        _runtimeTrustedProxies.IsTrusted(rawIp);

    /// <summary>
    /// 按 <paramref name="trustedProxies"/> 规则解析最终客户端 IP（配置字符串列表重载）。
    /// 当列表为空或 TCP 来源未命中时直接返回规范化后的 TCP 来源 IP，完全忽略 <c>X-Forwarded-For</c>。
    /// </summary>
    public static string ResolveClientIp(
        string? tcpRemoteIp,
        string? xForwardedForHeader,
        IEnumerable<string>? trustedProxies)
    {
        if (trustedProxies == null)
            return ResolveClientIp(tcpRemoteIp, xForwardedForHeader, TrustedProxyList.Empty);

        // 快速路径：空集合不分配
        if (trustedProxies is ICollection<string> col && col.Count == 0)
            return ResolveClientIp(tcpRemoteIp, xForwardedForHeader, TrustedProxyList.Empty);

        return ResolveClientIp(tcpRemoteIp, xForwardedForHeader, TrustedProxyList.Parse(trustedProxies));
    }

    /// <summary>
    /// 按已编译的 <see cref="TrustedProxyList"/> 解析客户端 IP：
    ///   1. TCP 来源未命中可信代理 → 忽略 XFF，直接返回规范化 TCP 来源 IP；
    ///   2. TCP 来源命中可信代理 → 从最右侧向左解析 XFF，返回第一个不属于可信代理的合法 IP；
    ///      若 XFF 为空、遇到非法段或全部均为可信代理 → 回退返回规范化 TCP 来源 IP。
    /// </summary>
    public static string ResolveClientIp(
        string? tcpRemoteIp,
        string? xForwardedForHeader,
        TrustedProxyList? trustedProxies)
    {
        if (!TryParseStrictIp(tcpRemoteIp, out IPAddress? tcpAddr) || tcpAddr == null)
            return string.IsNullOrWhiteSpace(tcpRemoteIp) ? "unknown" : tcpRemoteIp!.Trim();

        string normalizedTcp = tcpAddr.ToString().ToLowerInvariant();
        if (trustedProxies == null || trustedProxies.IsEmpty || !trustedProxies.IsTrusted(tcpAddr))
            return normalizedTcp;

        if (string.IsNullOrWhiteSpace(xForwardedForHeader))
            return normalizedTcp;

        string[] parts = xForwardedForHeader!.Split(',');
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            string token = parts[i].Trim();
            if (token.Length >= 2 && token[0] == '"' && token[token.Length - 1] == '"')
                token = token.Substring(1, token.Length - 2).Trim();

            // 遇到空段或非法 IP 立即停止（fail-closed），绝不越过非法段采信左侧伪造值
            if (!TryParseStrictIp(token, out IPAddress? hopAddr) || hopAddr == null)
                return normalizedTcp;

            if (trustedProxies.IsTrusted(hopAddr))
                continue;

            return hopAddr.ToString().ToLowerInvariant();
        }

        // XFF 链中全部地址均属于可信代理，回退至 TCP 来源 IP（仍属可信代理，受豁免保护）
        return normalizedTcp;
    }

    /// <summary>
    /// 生成鉴权失败锁定与 IP 封禁的统一计数键：
    ///   - IPv4（含 <c>::ffff:a.b.c.d</c> 映射形式）→ 完整 IPv4 地址（如 <c>203.0.113.5</c>）；
    ///   - 原生 IPv6（及显式 <c>/64</c> 形式）→ <c>/64</c> 前缀聚合键（如 <c>2001:db8:abcd:12::/64</c>）；
    ///   - 空串、<c>unknown</c> 或非法格式返回 false。
    /// </summary>
    public static bool TryNormalizeRateLimitKey(string? rawIpOrPrefix, out string key)
    {
        key = "";
        if (string.IsNullOrWhiteSpace(rawIpOrPrefix))
            return false;

        string candidate = StripBracketsAndScope(rawIpOrPrefix!);
        if (candidate.Length == 0 || candidate.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            return false;

        // 兼容已聚合的 IPv6 /64 字符串（如控制台 ipban unban 2001:db8::/64 或读取 ip-bans.json）
        int slash = candidate.IndexOf('/');
        if (slash >= 0)
        {
            if (candidate.IndexOf('/', slash + 1) >= 0)
                return false;
            string prefixPart = candidate.Substring(slash + 1).Trim();
            if (!string.Equals(prefixPart, "64", StringComparison.Ordinal))
                return false;
            string addrPart = candidate.Substring(0, slash).Trim();
            if (!TryParseStrictIp(addrPart, out IPAddress? v6Addr) ||
                v6Addr == null ||
                v6Addr.AddressFamily != AddressFamily.InterNetworkV6)
                return false;

            key = FormatIpv6Slash64(v6Addr);
            return true;
        }

        if (!TryParseStrictIp(candidate, out IPAddress? addr) || addr == null)
            return false;

        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            key = addr.ToString();
            return true;
        }

        if (addr.AddressFamily == AddressFamily.InterNetworkV6)
        {
            key = FormatIpv6Slash64(addr);
            return true;
        }

        return false;
    }

    /// <summary>生成限流键（非法输入回退为规整小写字符串或 <c>unknown</c>）。</summary>
    public static string NormalizeRateLimitKey(string? rawIp)
    {
        if (TryNormalizeRateLimitKey(rawIp, out string key))
            return key;
        return string.IsNullOrWhiteSpace(rawIp) ? "unknown" : rawIp!.Trim().ToLowerInvariant();
    }

    /// <summary>严格解析单 IP（拒绝 .NET IPAddress.TryParse 默认放行的单整数/简写 IPv4），并把 IPv4 映射 IPv6 规整为 IPv4。</summary>
    public static bool TryParseStrictIp(string? raw, out IPAddress? normalizedAddress)
    {
        normalizedAddress = null;
        if (!TryParseStrictIpRaw(raw, out IPAddress? parsed) || parsed == null)
            return false;

        if (parsed.IsIPv4MappedToIPv6)
            parsed = parsed.MapToIPv4();
        else if (parsed.AddressFamily == AddressFamily.InterNetworkV6 && parsed.ScopeId != 0)
            parsed = new IPAddress(parsed.GetAddressBytes());

        normalizedAddress = parsed;
        return true;
    }

    /// <summary>严格解析单 IP（保留 IPv4 映射 IPv6 原始族以便 CIDR /96+ 解析），剔除方括号与 IPv6 ScopeId。</summary>
    internal static bool TryParseStrictIpRaw(string? raw, out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string candidate = StripBracketsAndScope(raw!);
        if (candidate.Length == 0 || candidate.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            return false;

        if (candidate.IndexOf(':') >= 0)
        {
            if (!IPAddress.TryParse(candidate, out IPAddress? v6) ||
                v6.AddressFamily != AddressFamily.InterNetworkV6)
                return false;

            address = v6.ScopeId != 0 ? new IPAddress(v6.GetAddressBytes()) : v6;
            return true;
        }

        if (!IsStrictIpv4DottedQuad(candidate))
            return false;

        if (!IPAddress.TryParse(candidate, out IPAddress? v4) ||
            v4.AddressFamily != AddressFamily.InterNetwork)
            return false;

        address = v4;
        return true;
    }

    private static bool IsStrictIpv4DottedQuad(string s)
    {
        string[] segs = s.Split('.');
        if (segs.Length != 4)
            return false;

        for (int i = 0; i < 4; i++)
        {
            string seg = segs[i];
            if (seg.Length == 0 || seg.Length > 3)
                return false;
            // 拒绝前导零（如 010），避免八进制/十进制歧义
            if (seg.Length > 1 && seg[0] == '0')
                return false;

            int val = 0;
            for (int j = 0; j < seg.Length; j++)
            {
                char c = seg[j];
                if (c < '0' || c > '9')
                    return false;
                val = val * 10 + (c - '0');
            }
            if (val > 255)
                return false;
        }
        return true;
    }

    private static string FormatIpv6Slash64(IPAddress v6)
    {
        byte[] bytes = v6.GetAddressBytes();
        for (int i = 8; i < 16; i++)
            bytes[i] = 0;
        return new IPAddress(bytes).ToString().ToLowerInvariant() + "/64";
    }

    internal static string StripBracketsAndScope(string raw)
    {
        string s = raw.Trim();
        if (s.StartsWith("[", StringComparison.Ordinal))
        {
            int close = s.IndexOf(']');
            if (close > 1 && close == s.Length - 1)
                s = s.Substring(1, close - 1).Trim();
            else
                return ""; // 拒绝 [ip]:port 或畸形未闭合方括号
        }
        int pct = s.IndexOf('%');
        if (pct >= 0)
            s = s.Substring(0, pct).Trim();
        return s;
    }
}
