// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Net;
using System.Net.Http.Headers;

namespace SLDataAPI.Installer;

public sealed class SafeHttp : IDisposable
{
    public const int MaxRedirects = 5;
    public const int MaxJsonBytes = 2 * 1024 * 1024;
    public const int MaxChecksumBytes = 256 * 1024;
    public const int MaxAssetBytes = 32 * 1024 * 1024;
    public const string UserAgent = "SLDataAPI-Setup";

    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    };

    private readonly HttpClient _client;
    private readonly bool _allowLoopbackHttp;

    public SafeHttp(HttpMessageHandler? handler = null, bool allowLoopbackHttp = false)
    {
        _allowLoopbackHttp = allowLoopbackHttp;
        _client = handler == null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, disposeHandler: true)
            : new HttpClient(handler, disposeHandler: false);
        _client.Timeout = TimeSpan.FromSeconds(30);
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public void Dispose() => _client.Dispose();

    public bool ValidateUrl(string? url, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            reason = "URL 无效";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            reason = "URL 不允许包含用户信息";
            return false;
        }

        if (_allowLoopbackHttp && IsLoopbackHttp(uri))
            return true;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            reason = "仅允许 HTTPS";
            return false;
        }
        if (!uri.IsDefaultPort)
        {
            reason = "仅允许默认 HTTPS 端口";
            return false;
        }

        string host = (uri.DnsSafeHost ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || IPAddress.TryParse(host, out _))
        {
            reason = "主机名不合法";
            return false;
        }
        if (AllowedHosts.Contains(host) || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            return true;

        reason = "主机名不在 GitHub Releases 白名单内";
        return false;
    }

    public async Task<byte[]> DownloadAsync(string url, int maxBytes, CancellationToken cancellationToken)
    {
        string current = url;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!ValidateUrl(current, out string reason))
                throw new InstallerException("拒绝下载：" + reason);

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if ((int)response.StatusCode is >= 300 and <= 399)
            {
                Uri? location = response.Headers.Location;
                if (location == null)
                    throw new InstallerException("下载重定向缺少 Location。");
                current = location.IsAbsoluteUri ? location.AbsoluteUri : new Uri(new Uri(current), location).AbsoluteUri;
                continue;
            }

            if (!response.IsSuccessStatusCode)
                throw new InstallerException($"下载失败（HTTP {(int)response.StatusCode}）。");

            if (response.Content.Headers.ContentLength is long len && len > maxBytes)
                throw new InstallerException("下载内容超过大小上限。");

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + read > maxBytes)
                    throw new InstallerException("下载内容超过大小上限。");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }

        throw new InstallerException("下载重定向次数过多。");
    }

    public static bool TryEnableLoopbackFromEnvironment(out string? apiBase, out string? downloadBase)
    {
        apiBase = Environment.GetEnvironmentVariable("SLDATAAPI_SETUP_TEST_API_BASE");
        downloadBase = Environment.GetEnvironmentVariable("SLDATAAPI_SETUP_TEST_DOWNLOAD_BASE");
        if (string.IsNullOrWhiteSpace(apiBase) && string.IsNullOrWhiteSpace(downloadBase))
            return false;
        if (!IsLoopbackBase(apiBase) || (!string.IsNullOrWhiteSpace(downloadBase) && !IsLoopbackBase(downloadBase)))
            throw new InstallerException("测试下载基址只允许本机回环 HTTP。");
        return true;
    }

    private static bool IsLoopbackBase(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return true;
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && IsLoopbackHttp(uri);
    }

    private static bool IsLoopbackHttp(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return false;
        string host = uri.DnsSafeHost ?? "";
        return host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.Equals("::1", StringComparison.OrdinalIgnoreCase);
    }
}
