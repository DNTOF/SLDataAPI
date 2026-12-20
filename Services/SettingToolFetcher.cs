// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>Setting 配置助手运行平台分类。</summary>
public enum SettingToolPlatform
{
    Unknown = 0,
    Windows = 1,
    Linux = 2,
}

/// <summary>Setting 配置助手云端拉取结果状态。</summary>
public enum SettingToolFetchStatus
{
    Downloaded = 0,
    Updated = 1,
    UpToDate = 2,
    SkippedUnsupportedPlatform = 3,
    ChecksumMismatch = 4,
    Failed = 5,
}

/// <summary>平台对应的目标文件名与权限要求。</summary>
public readonly struct SettingToolTarget
{
    public SettingToolPlatform Platform { get; }
    public string FileName { get; }
    public bool RequiresExecutableBit { get; }

    public SettingToolTarget(SettingToolPlatform platform, string fileName, bool requiresExecutableBit)
    {
        Platform = platform;
        FileName = fileName ?? "";
        RequiresExecutableBit = requiresExecutableBit;
    }
}

/// <summary>单次 Setting 配置助手云端拉取结果（绝不向外抛出未捕获异常）。</summary>
public sealed class SettingToolFetchResult
{
    public SettingToolFetchStatus Status { get; }
    public SettingToolPlatform Platform { get; }
    public string TargetPath { get; }
    public string DownloadUrl { get; }
    public string ExpectedSha256 { get; }
    public string ActualSha256 { get; }
    public long BytesWritten { get; }
    public bool ExecutablePermissionApplied { get; }
    public string Message { get; }
    public Exception? Exception { get; }

    public bool Succeeded =>
        Status is SettingToolFetchStatus.Downloaded
            or SettingToolFetchStatus.Updated
            or SettingToolFetchStatus.UpToDate
            or SettingToolFetchStatus.SkippedUnsupportedPlatform;

    public SettingToolFetchResult(
        SettingToolFetchStatus status,
        SettingToolPlatform platform,
        string targetPath,
        string downloadUrl,
        string expectedSha256,
        string actualSha256,
        long bytesWritten,
        bool executablePermissionApplied,
        string message,
        Exception? exception = null)
    {
        Status = status;
        Platform = platform;
        TargetPath = targetPath ?? "";
        DownloadUrl = downloadUrl ?? "";
        ExpectedSha256 = expectedSha256 ?? "";
        ActualSha256 = actualSha256 ?? "";
        BytesWritten = bytesWritten;
        ExecutablePermissionApplied = executablePermissionApplied;
        Message = message ?? "";
        Exception = exception;
    }
}

/// <summary>
/// 从 GitHub Releases 后台按平台自动拉取 Setting 配置助手（纯 .NET，无 Unity / LabAPI 依赖）。
/// 支持 HTTPS 与域名白名单、逐跳重定向校验（最多 5 次）、流式限长、SHA-256 校验、原子写入与 Linux 0755。
/// </summary>
public static class SettingToolFetcher
{
    public const string WindowsFileName = "Setting.exe";
    public const string LinuxFileName = "Setting";
    public const string DefaultReleasesApiUrl = "https://api.github.com/repos/DNTOF/SLDataAPI/releases/latest";
    public const string UserAgent = "SLDataAPI-SettingFetcher";

    public const int MaxRedirects = 5;
    public const int MaxReleaseJsonBytes = 2 * 1024 * 1024;
    public const int MaxChecksumFileBytes = 256 * 1024;
    public const int DefaultMaxAssetBytes = 16 * 1024 * 1024;

    /// <summary>Unix 可执行权限：0755 (rwxr-xr-x)。</summary>
    public const uint LinuxExecutableMode = 0x1EDu;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    private const int DownloadBufferSize = 8192;
    private const int ChmodFallbackTimeoutMs = 5000;
    private const string GithubUserContentSuffix = ".githubusercontent.com";

    private static readonly HashSet<string> AllowedExactHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "raw.githubusercontent.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "codeload.github.com",
    };

    private static readonly Lazy<HttpClient> DefaultHttp = new(() =>
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, true)
        {
            Timeout = DefaultTimeout,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    });

    private static readonly object Gate = new();
    private static CancellationTokenSource? _cts;
    private static int _inFlight;

    /// <summary>识别当前运行平台（兼容 .NET Framework 4.8、Unity Mono 与 .NET 8）。</summary>
    public static SettingToolPlatform DetectPlatform()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return SettingToolPlatform.Windows;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return SettingToolPlatform.Linux;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return SettingToolPlatform.Unknown;
        }
        catch { /* 旧版 Mono 缺少 RuntimeInformation 时回退 Environment.OSVersion.Platform */ }

#if NETFRAMEWORK
        PlatformID pid = Environment.OSVersion.Platform;
        if (pid is PlatformID.Win32NT or PlatformID.Win32Windows or PlatformID.Win32S or PlatformID.WinCE)
            return SettingToolPlatform.Windows;
        int raw = (int)pid;
        if (raw == 4 || raw == 128)
            return Directory.Exists("/System/Library/CoreServices") ? SettingToolPlatform.Unknown : SettingToolPlatform.Linux;
#endif
        return SettingToolPlatform.Unknown;
    }

    /// <summary>根据平台解析目标文件名与是否需要可执行权限。</summary>
    public static bool TryResolveTarget(SettingToolPlatform platform, out SettingToolTarget target)
    {
        switch (platform)
        {
            case SettingToolPlatform.Windows:
                target = new SettingToolTarget(SettingToolPlatform.Windows, WindowsFileName, false);
                return true;
            case SettingToolPlatform.Linux:
                target = new SettingToolTarget(SettingToolPlatform.Linux, LinuxFileName, true);
                return true;
            default:
                target = default;
                return false;
        }
    }

    /// <summary>校验下载地址：经 OutboundUrlGuard 语法校验、强制 HTTPS、拒绝 IP 字面量并命中 GitHub Releases 白名单。</summary>
    public static bool ValidateAllowedDownloadUrl(string? url, out string reason)
    {
        OutboundUrlCheckResult syntax = OutboundUrlGuard.ValidateSyntax(url);
        if (!syntax.Allowed || syntax.FinalUri == null)
        {
            reason = string.IsNullOrWhiteSpace(syntax.Message) ? "URL 语法校验未通过" : syntax.Message;
            return false;
        }

        Uri uri = syntax.FinalUri;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"仅允许 HTTPS 协议（实际为 {uri.Scheme}）";
            return false;
        }
        if (!uri.IsDefaultPort)
        {
            reason = $"仅允许默认 HTTPS 端口 443（实际为 {uri.Port}）";
            return false;
        }

        string host = (uri.DnsSafeHost ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0)
        {
            reason = "URL 缺少有效主机名";
            return false;
        }
        if (IPAddress.TryParse(host, out _))
        {
            reason = $"不允许使用 IP 地址直接拉取（{host}）";
            return false;
        }
        if (AllowedExactHosts.Contains(host) || IsValidSubdomain(host, GithubUserContentSuffix))
        {
            reason = "";
            return true;
        }

        reason = $"主机名不在 GitHub Releases 白名单内（{host}）";
        return false;
    }

    /// <summary>启动后台非阻塞拉取任务；若已有任务运行中返回 false。</summary>
    public static bool StartBackgroundFetch(
        string? configDir,
        Action<string>? warnLog = null,
        Action<string>? infoLog = null,
        Action<string>? debugLog = null,
        bool force = false) =>
        TryStartBackgroundWork(ct => FetchAsync(configDir, null, null, null, null, null, force, warnLog, infoLog, debugLog, ct));

    /// <summary>取消并释放在途拉取令牌，不等待在途 HTTP。</summary>
    public static void Stop()
    {
        CancellationTokenSource? cts;
        lock (Gate) { cts = _cts; _cts = null; }
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    internal static bool TryStartBackgroundWork(Func<CancellationToken, Task> work)
    {
        if (work == null) throw new ArgumentNullException(nameof(work));
        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return false;

        var cts = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (Gate) { previous = _cts; _cts = cts; }
        try { previous?.Cancel(); } catch { }
        try { previous?.Dispose(); } catch { }

        try
        {
            _ = Task.Run(async () =>
            {
                try { await work(cts.Token).ConfigureAwait(false); }
                catch { /* 后台任务绝不产生未观察异常 */ }
                finally { ReleaseBackgroundRun(cts); }
            });
            return true;
        }
        catch
        {
            ReleaseBackgroundRun(cts);
            return false;
        }
    }

    private static void ReleaseBackgroundRun(CancellationTokenSource cts)
    {
        lock (Gate) { if (ReferenceEquals(_cts, cts)) _cts = null; }
        try { cts.Dispose(); } catch { }
        Interlocked.Exchange(ref _inFlight, 0);
    }

    /// <summary>计算字节数组的 SHA-256（小写 64 位十六进制）。</summary>
    public static string ComputeSha256Hex(byte[] data)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        using SHA256 sha = SHA256.Create();
        return ToLowerHex(sha.ComputeHash(data));
    }

    /// <summary>计算文件的 SHA-256（小写 64 位十六进制）。</summary>
    public static string ComputeFileSha256Hex(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("文件路径不能为空", nameof(filePath));
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using SHA256 sha = SHA256.Create();
        return ToLowerHex(sha.ComputeHash(stream));
    }

    /// <summary>从 GitHub Releases 拉取当前平台 Setting 配置助手并原子落盘，绝不向外抛出异常。</summary>
    public static async Task<SettingToolFetchResult> FetchAsync(
        string? configDir,
        SettingToolPlatform? platform = null,
        string? releasesApiUrl = null,
        int? maxAssetBytes = null,
        HttpClient? httpClient = null,
        HttpMessageHandler? httpMessageHandler = null,
        bool force = false,
        Action<string>? warnLog = null,
        Action<string>? infoLog = null,
        Action<string>? debugLog = null,
        CancellationToken cancellationToken = default)
    {
        SettingToolPlatform effPlatform = SettingToolPlatform.Unknown;
        string targetPath = "", downloadUrl = "", expected = "", actual = "";
        HttpClient? ownedClient = null;

        try
        {
            effPlatform = platform ?? DetectPlatform();
            if (!TryResolveTarget(effPlatform, out SettingToolTarget target))
            {
                string skipMsg = $"当前平台 ({effPlatform}) 暂不自动拉取 Setting 配置助手，已跳过。";
                SafeLog(debugLog ?? infoLog, skipMsg);
                return Result(SettingToolFetchStatus.SkippedUnsupportedPlatform, effPlatform, "", "", "", "", 0, false, skipMsg);
            }

            if (string.IsNullOrWhiteSpace(configDir))
                return Fail(warnLog, effPlatform, "", "", "", "", "拉取 Setting 配置助手失败：配置目录为空，已跳过（不影响插件启动）。");

            string dir = Path.GetFullPath(configDir!.Trim());
            targetPath = Path.Combine(dir, target.FileName);
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(dir))
                return Fail(warnLog, effPlatform, targetPath, "", "", "", $"拉取 Setting 配置助手失败：配置目录为符号链接或重解析点 ({dir})，已拒绝。");
            if (File.Exists(dir))
                return Fail(warnLog, effPlatform, targetPath, "", "", "", $"拉取 Setting 配置助手失败：配置目录路径已被同名文件占用 ({dir})，已跳过。");

            Directory.CreateDirectory(dir);
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(targetPath))
                return Fail(warnLog, effPlatform, targetPath, "", "", "", $"拉取 Setting 配置助手失败：目标路径为符号链接或重解析点 ({targetPath})，已拒绝。");
            if (Directory.Exists(targetPath))
                return Fail(warnLog, effPlatform, targetPath, "", "", "", $"拉取 Setting 配置助手失败：目标路径已被同名目录占用 ({targetPath})，已跳过。");

            bool existed = File.Exists(targetPath);
            bool needChmod = target.RequiresExecutableBit && DetectPlatform() == SettingToolPlatform.Linux;
            int assetLimit = maxAssetBytes is > 0 ? maxAssetBytes.Value : DefaultMaxAssetBytes;

            HttpClient client = httpClient ?? (httpMessageHandler != null
                ? (ownedClient = CreateClient(httpMessageHandler))
                : DefaultHttp.Value);

            string apiUrl = string.IsNullOrWhiteSpace(releasesApiUrl) ? DefaultReleasesApiUrl : releasesApiUrl!.Trim();
            var rel = await DownloadBoundedAsync(client, apiUrl, MaxReleaseJsonBytes, true, cancellationToken).ConfigureAwait(false);
            if (!rel.Ok)
                return Fail(warnLog, effPlatform, targetPath, apiUrl, "", "", $"拉取 Setting 配置助手失败（保留本地现有文件）: 无法获取 Release 信息 — {rel.Error}");

            JObject releaseObj;
            try { releaseObj = JObject.Parse(StripBom(Encoding.UTF8.GetString(rel.Data))); }
            catch (Exception ex)
            {
                return Fail(warnLog, effPlatform, targetPath, apiUrl, "", "", $"拉取 Setting 配置助手失败（保留本地现有文件）: Release JSON 解析失败 ({ex.Message})", ex);
            }

            JObject? targetAsset = FindAsset(releaseObj, target.FileName);
            if (targetAsset == null)
                return Fail(warnLog, effPlatform, targetPath, apiUrl, "", "", $"拉取 Setting 配置助手失败（保留本地现有文件）: Release 中未找到匹配当前平台的资产 {target.FileName}。");

            downloadUrl = targetAsset["browser_download_url"]?.ToString()?.Trim() ?? "";
            if (!ValidateAllowedDownloadUrl(downloadUrl, out string urlReason))
                return Fail(warnLog, effPlatform, targetPath, downloadUrl, "", "", $"拉取 Setting 配置助手失败（保留本地现有文件）: 资产下载地址未通过安全校验 — {urlReason}");

            var sum = await ResolveExpectedSha256Async(client, releaseObj, targetAsset, target.FileName, cancellationToken).ConfigureAwait(false);
            if (sum.Failed)
                return Fail(warnLog, effPlatform, targetPath, downloadUrl, "", "", $"拉取 Setting 配置助手失败（保留本地现有文件）: {sum.Error}");

            expected = sum.Sha256;
            if (expected.Length == 0)
                return Fail(warnLog, effPlatform, targetPath, downloadUrl, "", "", "拉取 Setting 配置助手失败（保留本地现有文件）: Release 缺失有效的 SHA-256 校验和，拒绝安装未经校验的可执行文件。");

            if (existed)
            {
                actual = ComputeFileSha256Hex(targetPath);
                if (!force && string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    bool execApplied = needChmod &&
                                       !PathPermissionHardener.IsSymbolicLinkOrReparsePoint(targetPath) &&
                                       TryEnsureLinuxExecutablePermission(targetPath, warnLog);
                    string msg = $"Setting 配置助手已是最新，跳过下载: {targetPath} (sha256={expected})";
                    SafeLog(debugLog, msg);
                    return Result(SettingToolFetchStatus.UpToDate, effPlatform, targetPath, downloadUrl, expected, actual, 0, execApplied, msg);
                }
            }

            var asset = await DownloadBoundedAsync(client, downloadUrl, assetLimit, false, cancellationToken).ConfigureAwait(false);
            if (!asset.Ok)
                return Fail(warnLog, effPlatform, targetPath, downloadUrl, expected, "", $"拉取 Setting 配置助手失败（保留本地现有文件）: {asset.Error}");

            downloadUrl = asset.FinalUrl;
            if (asset.Data.Length == 0)
                return Fail(warnLog, effPlatform, targetPath, downloadUrl, expected, "", "拉取 Setting 配置助手失败（保留本地现有文件）: 下载内容为空。");

            actual = ComputeSha256Hex(asset.Data);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                string mismatch = $"Setting 配置助手 SHA-256 校验失败，已拒绝替换并保留原文件: {targetPath} (expected={expected}, actual={actual})";
                SafeLog(warnLog, mismatch);
                return Result(SettingToolFetchStatus.ChecksumMismatch, effPlatform, targetPath, downloadUrl, expected, actual, 0, false, mismatch);
            }

            string tempPath = Path.Combine(dir, $".{target.FileName}.{Guid.NewGuid():N}.tmp");
            bool finalExec = false;
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(asset.Data, 0, asset.Data.Length);
                    fs.Flush(true);
                }
                if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(tempPath) ||
                    !string.Equals(ComputeFileSha256Hex(tempPath), expected, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(warnLog, effPlatform, targetPath, downloadUrl, expected, actual, "拉取 Setting 配置助手失败（保留本地现有文件）: 临时文件在安装前被替换或校验不一致。");
                }
                if (needChmod) finalExec = TryEnsureLinuxExecutablePermission(tempPath, warnLog);
                if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(targetPath))
                    return Fail(warnLog, effPlatform, targetPath, downloadUrl, expected, actual, "拉取 Setting 配置助手失败（保留本地现有文件）: 目标路径变为符号链接，已拒绝覆盖。");
                ReplaceFileAtomically(tempPath, targetPath);
            }
            finally
            {
                try { if (!PathPermissionHardener.IsSymbolicLinkOrReparsePoint(tempPath) && File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }

            SettingToolFetchStatus status = existed ? SettingToolFetchStatus.Updated : SettingToolFetchStatus.Downloaded;
            string verb = existed ? "已更新" : "已从云端下载";
            string doneMsg = $"{verb} Setting 配置助手: {targetPath} ({asset.Data.Length} 字节, sha256={actual})";
            SafeLog(infoLog, doneMsg);
            return Result(status, effPlatform, targetPath, downloadUrl, expected, actual, asset.Data.LongLength, finalExec, doneMsg);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            const string msg = "Setting 配置助手拉取任务已取消。";
            SafeLog(debugLog, msg);
            return Result(SettingToolFetchStatus.Failed, effPlatform, targetPath, downloadUrl, expected, actual, 0, false, msg, ex);
        }
        catch (OperationCanceledException ex)
        {
            return Fail(warnLog, effPlatform, targetPath, downloadUrl, expected, actual, $"拉取 Setting 配置助手超时（保留本地现有文件）: {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            return Fail(warnLog, effPlatform, targetPath, downloadUrl, expected, actual, $"拉取 Setting 配置助手失败（保留本地现有文件）: {ex.GetType().Name}: {ex.Message}", ex);
        }
        finally
        {
            ownedClient?.Dispose();
        }
    }

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var c = new HttpClient(handler, disposeHandler: false) { Timeout = DefaultTimeout };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return c;
    }

    private static async Task<(bool Ok, byte[] Data, string FinalUrl, string Error)> DownloadBoundedAsync(
        HttpClient client, string initialUrl, int maxBytes, bool acceptGitHubJson, CancellationToken ct)
    {
        string currentUrl = initialUrl;
        for (int hop = 0; ; hop++)
        {
            if (!ValidateAllowedDownloadUrl(currentUrl, out string reason))
                return (false, Array.Empty<byte>(), "", $"下载地址未通过安全校验（{reason}）");

            var uri = new Uri(currentUrl, UriKind.Absolute);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (req.Headers.UserAgent.Count == 0) req.Headers.UserAgent.ParseAdd(UserAgent);
            if (acceptGitHubJson) req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 || (code is >= 300 and < 400 && resp.Headers.Location != null))
            {
                if (hop >= MaxRedirects) return (false, Array.Empty<byte>(), "", $"重定向次数超过上限（{MaxRedirects} 次）");
                Uri? loc = resp.Headers.Location;
                if (loc == null) return (false, Array.Empty<byte>(), "", $"HTTP {code} 重定向响应缺少 Location 头");
                try { currentUrl = (loc.IsAbsoluteUri ? loc : new Uri(uri, loc)).AbsoluteUri; }
                catch { return (false, Array.Empty<byte>(), "", $"HTTP {code} 重定向目标地址无效"); }
                continue;
            }

            if (!resp.IsSuccessStatusCode)
                return (false, Array.Empty<byte>(), "", $"HTTP {code} ({resp.ReasonPhrase})");

            long? contentLen = resp.Content.Headers.ContentLength;
            if (contentLen.HasValue && contentLen.Value > maxBytes)
                return (false, Array.Empty<byte>(), "", $"响应大小 {contentLen.Value} 字节超过上限 {maxBytes} 字节");

#if NETFRAMEWORK
            using Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
#else
            using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
#endif
            using var ms = new MemoryStream();
            var buf = new byte[DownloadBufferSize];
            long total = 0;
            while (true)
            {
                int read = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
                if (total > maxBytes)
                    return (false, Array.Empty<byte>(), "", $"下载大小超过上限 {maxBytes} 字节（已读取 {total} 字节）");
                ms.Write(buf, 0, read);
            }
            if (contentLen.HasValue && total != contentLen.Value)
                return (false, Array.Empty<byte>(), "", $"下载中断或不完整（预期 {contentLen.Value} 字节，实际 {total} 字节）");
            return (true, ms.ToArray(), uri.AbsoluteUri, "");
        }
    }

    private static async Task<(bool Failed, string Sha256, string Error)> ResolveExpectedSha256Async(
        HttpClient client, JObject releaseObj, JObject targetAsset, string targetFileName, CancellationToken ct)
    {
        JToken? digestToken = targetAsset["digest"];
        if (digestToken != null && digestToken.Type != JTokenType.Null)
        {
            if (digestToken.Type != JTokenType.String || !TryParseSha256Digest(digestToken.Value<string>(), out string fromDigest))
                return (true, "", $"资产 {targetFileName} 的 digest 字段格式非法");
            return (false, fromDigest, "");
        }

        JObject? sidecar = FindAsset(releaseObj, targetFileName + ".sha256");
        if (sidecar != null)
        {
            var r = await TryFetchChecksumTextAsync(client, sidecar, targetFileName + ".sha256", ct).ConfigureAwait(false);
            if (r.Failed) return (true, "", r.Error);
            if (TryParseSidecarSha256(r.Text, targetFileName, out string hash))
                return (false, hash, "");
            return (true, "", $"校验和资产 {targetFileName}.sha256 解析失败或格式非法");
        }

        JObject? sums = FindAsset(releaseObj, "SHA256SUMS.txt") ?? FindAsset(releaseObj, "SHA256SUMS");
        if (sums != null)
        {
            string label = sums["name"]?.ToString() ?? "SHA256SUMS";
            var r = await TryFetchChecksumTextAsync(client, sums, label, ct).ConfigureAwait(false);
            if (r.Failed) return (true, "", r.Error);
            if (TryParseSha256Sums(r.Text, targetFileName, out string hash))
                return (false, hash, "");
            return (true, "", $"校验和资产 {label} 中未找到 {targetFileName} 的有效 SHA-256 条目");
        }

        return (false, "", "");
    }

    private static async Task<(bool Failed, string Text, string Error)> TryFetchChecksumTextAsync(
        HttpClient client, JObject asset, string label, CancellationToken ct)
    {
        string url = asset["browser_download_url"]?.ToString()?.Trim() ?? "";
        if (url.Length == 0) return (false, "", "");
        var o = await DownloadBoundedAsync(client, url, MaxChecksumFileBytes, false, ct).ConfigureAwait(false);
        return o.Ok
            ? (false, StripBom(Encoding.UTF8.GetString(o.Data)), "")
            : (true, "", $"校验和资产 {label} 获取失败 — {o.Error}");
    }

    private static JObject? FindAsset(JObject releaseObj, string fileName)
    {
        if (releaseObj["assets"] is not JArray assets) return null;
        foreach (JToken t in assets)
        {
            if (t is JObject obj && string.Equals(obj["name"]?.ToString(), fileName, StringComparison.OrdinalIgnoreCase))
                return obj;
        }
        return null;
    }

    internal static bool TryParseSha256Digest(string? raw, out string hexLower)
    {
        hexLower = "";
        const string Prefix = "sha256:";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw!.Trim();
        if (!s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        string cand = s.Substring(Prefix.Length).Trim();
        if (!IsValidSha256Hex(cand)) return false;
        hexLower = cand.ToLowerInvariant();
        return true;
    }

    internal static bool TryParseSidecarSha256(string? content, string targetFileName, out string hexLower)
    {
        hexLower = "";
        if (string.IsNullOrWhiteSpace(content)) return false;
        if (TryParseSha256Sums(content, targetFileName, out hexLower)) return true;

        foreach (string raw in content!.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (TryParseSha256Digest(line, out hexLower)) return true;
            if (IsValidSha256Hex(line)) { hexLower = line.ToLowerInvariant(); return true; }
        }
        return false;
    }

    internal static bool TryParseSha256Sums(string? content, string targetFileName, out string hexLower)
    {
        hexLower = "";
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(targetFileName)) return false;

        foreach (string raw in content!.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length < 66 || line[0] == '#') continue;
            string hash = line.Substring(0, 64);
            if (!IsValidSha256Hex(hash) || !char.IsWhiteSpace(line[64])) continue;

            string name = line.Substring(64).Trim();
            if (name.StartsWith("*", StringComparison.Ordinal)) name = name.Substring(1);
            if (name.StartsWith("./", StringComparison.Ordinal) || name.StartsWith(".\\", StringComparison.Ordinal))
                name = name.Substring(2);

            if (string.Equals(name, targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                hexLower = hash.ToLowerInvariant();
                return true;
            }
        }
        return false;
    }

    private static bool IsValidSha256Hex(string? s)
    {
        if (s == null || s.Length != 64) return false;
        for (int i = 0; i < 64; i++)
        {
            char c = s[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        }
        return true;
    }

    private static bool IsValidSubdomain(string host, string suffix)
    {
        if (!host.EndsWith(suffix, StringComparison.Ordinal)) return false;
        string prefix = host.Substring(0, host.Length - suffix.Length);
        if (prefix.Length == 0) return false;

        foreach (string label in prefix.Split('.'))
        {
            if (label.Length is 0 or > 63 || !IsAsciiAlNum(label[0]) || !IsAsciiAlNum(label[label.Length - 1]))
                return false;
            for (int i = 0; i < label.Length; i++)
                if (!IsAsciiAlNum(label[i]) && label[i] != '-')
                    return false;
        }
        return true;
    }

    private static bool IsAsciiAlNum(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
    private static string StripBom(string text) => text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;

    private static SettingToolFetchResult Result(
        SettingToolFetchStatus status, SettingToolPlatform platform, string targetPath, string downloadUrl,
        string expected, string actual, long bytes, bool execApplied, string message, Exception? ex = null) =>
        new(status, platform, targetPath, downloadUrl, expected, actual, bytes, execApplied, message, ex);

    private static SettingToolFetchResult Fail(
        Action<string>? warnLog, SettingToolPlatform platform, string targetPath, string downloadUrl,
        string expected, string actual, string message, Exception? ex = null)
    {
        SafeLog(warnLog, message);
        return Result(SettingToolFetchStatus.Failed, platform, targetPath, downloadUrl, expected, actual, 0, false, message, ex);
    }

    private static void ReplaceFileAtomically(string tempPath, string targetPath)
    {
#if !NETFRAMEWORK
        File.Move(tempPath, targetPath, overwrite: true);
#else
        if (File.Exists(targetPath))
        {
            try { File.Replace(tempPath, targetPath, null, true); return; }
            catch (PlatformNotSupportedException) { File.Delete(targetPath); }
        }
        File.Move(tempPath, targetPath);
#endif
    }

    /// <summary>在 Linux 平台为目标文件设置 0755 可执行权限：优先 libc chmod，失败时回退 chmod 进程。</summary>
    internal static bool TryEnsureLinuxExecutablePermission(string path, Action<string>? warnLog = null)
    {
        string? nativeErr = null;
        try
        {
            if (NativeChmod(path, LinuxExecutableMode) == 0) return true;
            nativeErr = "libc errno=" + Marshal.GetLastWin32Error();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            nativeErr = ex.GetType().Name;
        }
        catch (Exception ex)
        {
            SafeLog(warnLog, $"设置 Setting 可执行权限 (0755) 异常: {path} ({ex.GetType().Name}: {ex.Message})");
            return false;
        }

        if (TryChmodViaProcess(path, out string? fallbackErr)) return true;
        SafeLog(warnLog, $"设置 Setting 可执行权限 (0755) 失败: {path} ({nativeErr}; {fallbackErr})");
        return false;
    }

    private static bool TryChmodViaProcess(string path, out string? error)
    {
        error = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = File.Exists("/bin/chmod") ? "/bin/chmod" : "chmod",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
#if !NETFRAMEWORK
            psi.ArgumentList.Add("0755");
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(path);
#else
            psi.Arguments = "0755 -- \"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
#endif
            using Process? proc = Process.Start(psi);
            if (proc == null) { error = "chmod 进程启动返回 null"; return false; }
            if (!proc.WaitForExit(ChmodFallbackTimeoutMs))
            {
                try { proc.Kill(); } catch { }
                error = "chmod 进程执行超时";
                return false;
            }
            if (proc.ExitCode == 0) return true;
            string stderr = "";
            try { stderr = proc.StandardError.ReadToEnd().Trim(); } catch { }
            error = $"chmod exit={proc.ExitCode}" + (stderr.Length == 0 ? "" : $", stderr={stderr}");
            return false;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static void SafeLog(Action<string>? logger, string message)
    {
        if (logger == null) return;
        try { logger(message); } catch { }
    }

    private static string ToLowerHex(byte[] bytes)
    {
        const string Hex = "0123456789abcdef";
        char[] c = new char[bytes.Length * 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            c[i * 2] = Hex[bytes[i] >> 4];
            c[i * 2 + 1] = Hex[bytes[i] & 0x0F];
        }
        return new string(c);
    }

    [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
    private static extern int NativeChmod([MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, uint mode);
}
