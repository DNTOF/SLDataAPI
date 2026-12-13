// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SLDataAPI.Services;

/// <summary>出站 URL SSRF 安全校验结果。</summary>
public readonly struct OutboundUrlCheckResult
{
    public bool Allowed { get; }
    public Uri? FinalUri { get; }
    public string FinalUrl { get; }
    public string Code { get; }
    public string Message { get; }
    public int RedirectCount { get; }

    public OutboundUrlCheckResult(
        bool allowed,
        Uri? finalUri,
        string code,
        string message,
        int redirectCount = 0)
    {
        Allowed = allowed;
        FinalUri = finalUri;
        FinalUrl = finalUri?.AbsoluteUri ?? "";
        Code = code ?? "";
        Message = message ?? "";
        RedirectCount = redirectCount;
    }

    public static OutboundUrlCheckResult Allow(Uri finalUri, int redirectCount = 0) =>
        new OutboundUrlCheckResult(true, finalUri, "", "", redirectCount);

    public static OutboundUrlCheckResult Deny(string code, string message, int redirectCount = 0) =>
        new OutboundUrlCheckResult(false, null, code, message, redirectCount);
}

/// <summary>
/// 出站 HTTP/HTTPS URL SSRF 防护（纯逻辑 + 可注入 DNS 与探测回调，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 防护规则（用于 <c>slplayer fetch</c> 等远程拉取入口）：
///   1. 仅允许合法绝对 <c>http://</c> / <c>https://</c> 地址，禁止空白/控制字符、内嵌凭据（userinfo）与本地保留域名；
///   2. 发起请求前解析目标主机全部 DNS 记录（A / AAAA），fail-closed 拦截任何环回、私有网段
///      （<c>10/8</c>、<c>172.16/12</c>、<c>192.168/16</c>、<c>100.64/10</c>、<c>fc00::/7</c>）、
///      链路本地（<c>169.254/16</c> 含云元数据 <c>169.254.169.254</c>、<c>fe80::/10</c>）、
///      未指定地址（<c>0.0.0.0/8</c>、<c>::</c>）、组播/保留地址以及 IPv4 映射/兼容、6to4、NAT64、Teredo 封装内网地址；
///   3. 禁用自动跟随重定向，通过预检请求逐跳校验重定向目标（或按策略直接禁止重定向），防 3xx 跳转绕过内网拦截。
/// </summary>
public static class OutboundUrlGuard
{
    public const int MaxUrlLength = 2048;
    public const int DefaultMaxRedirects = 5;
    public static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(5);

    public const string CodeInvalidUrl = "invalid_url";
    public const string CodeSsrfBlocked = "ssrf_blocked";
    public const string CodeRedirectBlocked = "redirect_blocked";

    private static readonly Lazy<HttpClient> ProbeHttp = new Lazy<HttpClient>(() =>
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
        };
        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = DefaultProbeTimeout,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SLDataAPI-UrlGuard");
        return client;
    });

    /// <summary>校验 URL 语法：仅接受无空白/控制字符、无 userinfo 的 http/https 绝对地址，并拦截本地域名。</summary>
    public static OutboundUrlCheckResult ValidateSyntax(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return OutboundUrlCheckResult.Deny(CodeInvalidUrl, Localization.T("缺少 url 字段", "Missing url field"));

        string url = rawUrl!.Trim();
        if (url.Length > MaxUrlLength)
            return OutboundUrlCheckResult.Deny(CodeInvalidUrl,
                Localization.F("url 过长（上限 {0} 字符）", "url is too long (limit {0} characters)", MaxUrlLength));

        for (int i = 0; i < url.Length; i++)
        {
            if (char.IsWhiteSpace(url[i]) || char.IsControl(url[i]))
                return OutboundUrlCheckResult.Deny(CodeInvalidUrl,
                    Localization.T("url 不能包含空白或控制字符", "url cannot contain whitespace or control characters"));
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return OutboundUrlCheckResult.Deny(CodeInvalidUrl,
                Localization.T("url 必须是合法的 http:// 或 https:// 绝对地址",
                    "url must be a valid absolute http:// or https:// address"));
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return OutboundUrlCheckResult.Deny(CodeInvalidUrl,
                Localization.T("url 不允许包含凭据信息", "url must not contain embedded credentials"));
        }

        string host = uri.DnsSafeHost?.Trim() ?? "";
        if (string.IsNullOrEmpty(host))
        {
            return OutboundUrlCheckResult.Deny(CodeInvalidUrl,
                Localization.T("url 缺少有效主机名", "url is missing a valid host"));
        }

        if (IsDisallowedHostname(host))
        {
            return OutboundUrlCheckResult.Deny(CodeSsrfBlocked,
                Localization.T("目标地址属于本地或受限内部主机，已拦截",
                    "Target host is a local or restricted internal address and has been blocked"));
        }

        return OutboundUrlCheckResult.Allow(uri);
    }

    /// <summary>判断主机名是否为已知本地/内部保留域名（在 DNS 解析前先行拦截）。</summary>
    public static bool IsDisallowedHostname(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return true;

        string h = host!.Trim().TrimEnd('.').ToLowerInvariant();
        if (h.Length == 0)
            return true;

        return h == "localhost" ||
               h.EndsWith(".localhost", StringComparison.Ordinal) ||
               h.EndsWith(".local", StringComparison.Ordinal) ||
               h.EndsWith(".internal", StringComparison.Ordinal) ||
               h.EndsWith(".home.arpa", StringComparison.Ordinal) ||
               h == "metadata" ||
               h == "metadata.google.internal";
    }

    /// <summary>
    /// 判断单个 IP 地址是否属于禁止访问的环回、私有、链路本地、未指定、云元数据、组播、保留或内网封装地址。
    /// </summary>
    public static bool IsDisallowedIpAddress(IPAddress? address, out string reason)
    {
        if (address == null)
        {
            reason = "empty_ip";
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6)
                return IsDisallowedIpAddress(address.MapToIPv4(), out reason);

            byte[] b = address.GetAddressBytes();
            if (b.Length != 16)
            {
                reason = "invalid_ipv6";
                return true;
            }

            // :: 未指定地址
            bool allZero = true;
            for (int i = 0; i < 16; i++)
            {
                if (b[i] != 0) { allZero = false; break; }
            }
            if (allZero)
            {
                reason = "unspecified_ipv6";
                return true;
            }

            // ::1 环回地址
            bool first15Zero = true;
            for (int i = 0; i < 15; i++)
            {
                if (b[i] != 0) { first15Zero = false; break; }
            }
            if (first15Zero && b[15] == 1)
            {
                reason = "loopback_ipv6";
                return true;
            }

            // ::/96 废弃 IPv4 兼容地址
            bool first12Zero = true;
            for (int i = 0; i < 12; i++)
            {
                if (b[i] != 0) { first12Zero = false; break; }
            }
            if (first12Zero)
            {
                reason = "ipv4_compatible_ipv6";
                return true;
            }

            // ::ffff:0:0/96（兜底手工解包）
            bool first10Zero = true;
            for (int i = 0; i < 10; i++)
            {
                if (b[i] != 0) { first10Zero = false; break; }
            }
            if (first10Zero && b[10] == 0xFF && b[11] == 0xFF)
            {
                var embeddedV4 = new IPAddress(new[] { b[12], b[13], b[14], b[15] });
                return IsDisallowedIpAddress(embeddedV4, out reason);
            }

            // fc00::/7 唯一本地地址（ULA）
            if ((b[0] & 0xFE) == 0xFC)
            {
                reason = "private_ipv6_ula";
                return true;
            }

            // fe80::/10 链路本地地址
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
            {
                reason = "link_local_ipv6";
                return true;
            }

            // fec0::/10 废弃站点本地地址
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)
            {
                reason = "site_local_ipv6";
                return true;
            }

            // ff00::/8 组播地址
            if (b[0] == 0xFF)
            {
                reason = "multicast_ipv6";
                return true;
            }

            // 100::/64 丢弃前缀
            if (b[0] == 0x01 && b[1] == 0x00 && b[2] == 0 && b[3] == 0 &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
            {
                reason = "discard_ipv6";
                return true;
            }

            // 2001:db8::/32 文档保留地址
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
            {
                reason = "documentation_ipv6";
                return true;
            }

            // 2001:0000::/32 Teredo 隧道地址（可封装私有 IPv4）
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
            {
                reason = "teredo_ipv6";
                return true;
            }

            // 2002::/16 6to4：检查内嵌 IPv4
            if (b[0] == 0x20 && b[1] == 0x02)
            {
                var embeddedV4 = new IPAddress(new[] { b[2], b[3], b[4], b[5] });
                if (IsDisallowedIpAddress(embeddedV4, out string innerReason))
                {
                    reason = "6to4_" + innerReason;
                    return true;
                }
            }

            // 64:ff9b::/96（NAT64 知名）与 64:ff9b:1::/48（NAT64 本地使用）
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)
            {
                if (b[4] == 0x00 && b[5] == 0x01)
                {
                    reason = "nat64_local_ipv6";
                    return true;
                }

                if (b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                    b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
                {
                    var embeddedV4 = new IPAddress(new[] { b[12], b[13], b[14], b[15] });
                    if (IsDisallowedIpAddress(embeddedV4, out string innerReason))
                    {
                        reason = "nat64_" + innerReason;
                        return true;
                    }
                }
            }

            reason = "";
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            if (b.Length != 4)
            {
                reason = "invalid_ipv4";
                return true;
            }

            byte b0 = b[0], b1 = b[1], b2 = b[2];

            // 0.0.0.0/8 未指定 / 本网络
            if (b0 == 0)
            {
                reason = "unspecified_ipv4";
                return true;
            }

            // 10.0.0.0/8 私有网段
            if (b0 == 10)
            {
                reason = "private_10_8";
                return true;
            }

            // 100.64.0.0/10 共享地址空间（CGNAT / 云内网元数据如 100.100.100.200）
            if (b0 == 100 && b1 >= 64 && b1 <= 127)
            {
                reason = "shared_100_64_10";
                return true;
            }

            // 127.0.0.0/8 环回网段
            if (b0 == 127)
            {
                reason = "loopback_ipv4";
                return true;
            }

            // 169.254.0.0/16 链路本地（含云元数据 169.254.169.254）
            if (b0 == 169 && b1 == 254)
            {
                reason = "link_local_ipv4";
                return true;
            }

            // 172.16.0.0/12 私有网段
            if (b0 == 172 && b1 >= 16 && b1 <= 31)
            {
                reason = "private_172_16_12";
                return true;
            }

            // 192.168.0.0/16 私有网段
            if (b0 == 192 && b1 == 168)
            {
                reason = "private_192_168_16";
                return true;
            }

            // 192.0.0.0/24 与 TEST-NET（192.0.2.0/24、198.51.100.0/24、203.0.113.0/24）与基准网段（198.18.0.0/15）
            if ((b0 == 192 && b1 == 0 && (b2 == 0 || b2 == 2)) ||
                (b0 == 198 && (b1 == 18 || b1 == 19)) ||
                (b0 == 198 && b1 == 51 && b2 == 100) ||
                (b0 == 203 && b1 == 0 && b2 == 113))
            {
                reason = "reserved_ipv4";
                return true;
            }

            // 224.0.0.0/4 组播、240.0.0.0/4 保留与 255.255.255.255 广播
            if (b0 >= 224)
            {
                reason = "multicast_or_reserved_ipv4";
                return true;
            }

            reason = "";
            return false;
        }

        reason = "unsupported_address_family";
        return true;
    }

    /// <summary>
    /// 同步校验 URL 语法并解析目标主机全部 DNS 地址，任一解析结果命中禁连网段或解析失败即拒绝（fail-closed）。
    /// </summary>
    public static OutboundUrlCheckResult ValidateUrlAndDns(
        string? rawUrl,
        Func<string, IPAddress[]>? dnsResolver = null)
    {
        OutboundUrlCheckResult syntax = ValidateSyntax(rawUrl);
        if (!syntax.Allowed || syntax.FinalUri == null)
            return syntax;

        Uri uri = syntax.FinalUri;
        string host = uri.DnsSafeHost;

        if (IPAddress.TryParse(host, out IPAddress? literalIp))
        {
            if (IsDisallowedIpAddress(literalIp, out _))
            {
                return OutboundUrlCheckResult.Deny(CodeSsrfBlocked,
                    Localization.T("目标 IP 属于环回、私有、链路本地或受限网段，已拦截",
                        "Target IP belongs to a loopback, private, link-local, or restricted range and has been blocked"));
            }
            return OutboundUrlCheckResult.Allow(uri);
        }

        Func<string, IPAddress[]> resolver = dnsResolver ?? Dns.GetHostAddresses;
        IPAddress[]? resolved;
        try
        {
            resolved = resolver(host);
        }
        catch
        {
            return OutboundUrlCheckResult.Deny(CodeSsrfBlocked,
                Localization.T("目标主机 DNS 解析失败，已拒绝请求",
                    "DNS resolution failed for target host; request rejected"));
        }

        if (resolved == null || resolved.Length == 0)
        {
            return OutboundUrlCheckResult.Deny(CodeSsrfBlocked,
                Localization.T("目标主机未解析到任何可用 IP 地址，已拒绝请求",
                    "Target host did not resolve to any IP address; request rejected"));
        }

        for (int i = 0; i < resolved.Length; i++)
        {
            if (IsDisallowedIpAddress(resolved[i], out _))
            {
                return OutboundUrlCheckResult.Deny(CodeSsrfBlocked,
                    Localization.T("目标主机 DNS 解析包含环回、私有、链路本地或受限网段地址，已拦截",
                        "Target host resolved to a loopback, private, link-local, or restricted IP address and has been blocked"));
            }
        }

        return OutboundUrlCheckResult.Allow(uri);
    }

    /// <summary>
    /// 带逐跳重定向校验（或禁止重定向）的完整出站 URL 校验：
    ///   - 每一跳均执行语法 + 全部 DNS 地址校验；
    ///   - 探测请求严格禁用自动重定向；若收到 3xx 且 <paramref name="allowRedirects"/> 为 false 直接拦截；
    ///   - 若允许重定向，则解析 <c>Location</c> 并在下一轮循环重新校验协议与全部 DNS 地址，超过 <paramref name="maxRedirects"/> 跳拒绝。
    /// </summary>
    public static async Task<OutboundUrlCheckResult> ValidateUrlWithRedirectsAsync(
        string? rawUrl,
        Func<string, IPAddress[]>? dnsResolver = null,
        Func<Uri, CancellationToken, Task<HttpResponseMessage>>? probeSender = null,
        bool allowRedirects = true,
        int maxRedirects = DefaultMaxRedirects,
        CancellationToken ct = default)
    {
        int hopCap = maxRedirects < 0 ? 0 : maxRedirects;
        Func<Uri, CancellationToken, Task<HttpResponseMessage>> sender = probeSender ?? DefaultProbeSendAsync;

        string currentRaw = rawUrl ?? "";
        for (int hop = 0; ; hop++)
        {
            OutboundUrlCheckResult dnsCheck = ValidateUrlAndDns(currentRaw, dnsResolver);
            if (!dnsCheck.Allowed || dnsCheck.FinalUri == null)
                return OutboundUrlCheckResult.Deny(dnsCheck.Code, dnsCheck.Message, hop);

            Uri currentUri = dnsCheck.FinalUri;
            HttpResponseMessage resp;
            try
            {
                resp = await sender(currentUri, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return OutboundUrlCheckResult.Deny(CodeSsrfBlocked,
                    Localization.T("目标地址预检连接失败或超时，已拒绝拉取",
                        "Preflight connection to target URL failed or timed out; fetch rejected"),
                    hop);
            }

            using (resp)
            {
                int code = (int)resp.StatusCode;
                bool isRedirect = code == 301 || code == 302 || code == 303 || code == 307 || code == 308 ||
                                  (code >= 300 && code < 400 && resp.Headers.Location != null);

                if (!isRedirect)
                    return OutboundUrlCheckResult.Allow(currentUri, hop);

                if (!allowRedirects)
                {
                    return OutboundUrlCheckResult.Deny(CodeRedirectBlocked,
                        Localization.T("目标地址返回重定向，策略已禁止跟随重定向",
                            "Target URL returned a redirect; following redirects is forbidden by policy"),
                        hop);
                }

                if (hop >= hopCap)
                {
                    return OutboundUrlCheckResult.Deny(CodeRedirectBlocked,
                        Localization.F("目标地址重定向次数超过上限（{0} 跳），已拦截",
                            "Target URL exceeded maximum redirect hops ({0}) and was blocked", hopCap),
                        hop);
                }

                Uri? location = resp.Headers.Location;
                if (location == null)
                {
                    return OutboundUrlCheckResult.Deny(CodeRedirectBlocked,
                        Localization.T("重定向响应缺少 Location 头，已拦截",
                            "Redirect response is missing Location header and was blocked"),
                        hop);
                }

                Uri nextUri;
                try
                {
                    nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                }
                catch
                {
                    return OutboundUrlCheckResult.Deny(CodeRedirectBlocked,
                        Localization.T("重定向目标地址无效，已拦截",
                            "Redirect target URL is invalid and was blocked"),
                        hop);
                }

                currentRaw = nextUri.AbsoluteUri;
            }
        }
    }

    /// <summary>同步便捷入口（用于 HTTP/WS 后台请求线程，严禁在 Unity 主线程调用）。</summary>
    public static OutboundUrlCheckResult ValidateForSlPlayerFetch(string? rawUrl, bool allowRedirects = true)
    {
        try
        {
            return ValidateUrlWithRedirectsAsync(
                rawUrl,
                dnsResolver: null,
                probeSender: null,
                allowRedirects: allowRedirects,
                maxRedirects: DefaultMaxRedirects,
                ct: CancellationToken.None).GetAwaiter().GetResult();
        }
        catch
        {
            return OutboundUrlCheckResult.Deny(CodeSsrfBlocked,
                Localization.T("目标地址安全校验失败，已拒绝拉取",
                    "Target URL security validation failed; fetch rejected"));
        }
    }

    private static async Task<HttpResponseMessage> DefaultProbeSendAsync(Uri uri, CancellationToken ct)
    {
        HttpClient http = ProbeHttp.Value;
        using (var headReq = new HttpRequestMessage(HttpMethod.Head, uri))
        {
            HttpResponseMessage headResp = await http
                .SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (headResp.StatusCode != HttpStatusCode.MethodNotAllowed &&
                headResp.StatusCode != HttpStatusCode.NotImplemented)
            {
                return headResp;
            }
            headResp.Dispose();
        }

        using var getReq = new HttpRequestMessage(HttpMethod.Get, uri);
        return await http
            .SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
    }
}
