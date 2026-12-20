// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class SettingToolFetcherTests : IDisposable
{
    private const string ApiUrl = "https://api.github.com/repos/DNTOF/SLDataAPI/releases/latest";
    private const string WindowsAssetUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/Setting.exe";
    private const string LinuxAssetUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/Setting";
    private const string CdnLinuxAssetUrl = "https://objects.githubusercontent.com/github-production-release-asset/Setting";
    private const string SidecarUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/Setting.sha256";
    private const string SumsUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/SHA256SUMS.txt";
    private const string SumsPlainUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/SHA256SUMS";

    private readonly string _tempRoot;

    public SettingToolFetcherTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sld_setting_fetch_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                if (OperatingSystem.IsLinux())
                {
                    try
                    {
                        File.SetUnixFileMode(
                            _tempRoot,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                    catch
                    {
                        // 清理兜底
                    }
                }
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // 测试清理兜底
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        public List<Uri> RequestedUris { get; } = new List<Uri>();

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public int CountRequests(string absoluteUrl)
        {
            int count = 0;
            foreach (Uri uri in RequestedUris)
            {
                if (string.Equals(uri.AbsoluteUri, absoluteUrl, StringComparison.OrdinalIgnoreCase))
                    count++;
            }
            return count;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != null)
                RequestedUris.Add(request.RequestUri);
            return _responder(request, cancellationToken);
        }
    }

    private sealed class NonLengthStreamContent : HttpContent
    {
        private readonly byte[] _data;

        public NonLengthStreamContent(byte[] data)
        {
            _data = data;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_data, 0, _data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage TextResponse(string text) =>
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(text, Encoding.UTF8, "text/plain"),
        };

    private static HttpResponseMessage BinaryResponse(byte[] bytes)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        };
        resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return resp;
    }

    private static HttpResponseMessage RedirectResponse(HttpStatusCode code, string location)
    {
        var resp = new HttpResponseMessage(code);
        resp.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return resp;
    }

    private static string BuildReleaseJson(params JObject[] assets)
    {
        var root = new JObject
        {
            ["tag_name"] = "v2.6.5",
            ["assets"] = new JArray(assets),
        };
        return root.ToString();
    }

    private static JObject Asset(string name, string url, string? digest = null)
    {
        var obj = new JObject
        {
            ["name"] = name,
            ["browser_download_url"] = url,
        };
        if (digest != null)
            obj["digest"] = digest;
        return obj;
    }

    private static UnixFileMode ExpectedLinuxMode =>
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    [Fact]
    public void TryResolveTarget_WindowsLinuxUnknown_ReturnExpectedTargets()
    {
        Assert.True(SettingToolFetcher.TryResolveTarget(SettingToolPlatform.Windows, out SettingToolTarget win));
        Assert.Equal(SettingToolPlatform.Windows, win.Platform);
        Assert.Equal("Setting.exe", win.FileName);
        Assert.False(win.RequiresExecutableBit);

        Assert.True(SettingToolFetcher.TryResolveTarget(SettingToolPlatform.Linux, out SettingToolTarget linux));
        Assert.Equal(SettingToolPlatform.Linux, linux.Platform);
        Assert.Equal("Setting", linux.FileName);
        Assert.True(linux.RequiresExecutableBit);

        Assert.False(SettingToolFetcher.TryResolveTarget(SettingToolPlatform.Unknown, out SettingToolTarget unknown));
        Assert.Equal(SettingToolPlatform.Unknown, unknown.Platform);
    }

    [Fact]
    public async Task FetchAsync_UnknownPlatform_SkipsSilentlyWithoutHttpCalls()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("Should not perform any HTTP request"));
        var warns = new List<string>();
        var debugs = new List<string>();

        SettingToolFetchResult result = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Unknown,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handler,
            warnLog: warns.Add,
            debugLog: debugs.Add);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolFetchStatus.SkippedUnsupportedPlatform, result.Status);
        Assert.Empty(handler.RequestedUris);
        Assert.Empty(warns);
        Assert.NotEmpty(debugs);
        Assert.Empty(Directory.GetFileSystemEntries(_tempRoot));
    }

    [Fact]
    public async Task FetchAsync_WithAssetDigest_DownloadsAtomicallyAndSetsLinuxMode()
    {
        byte[] payload = Encoding.UTF8.GetBytes("ELF-MOCK-BINARY-V1");
        string expectedHash = SettingToolFetcher.ComputeSha256Hex(payload);
        string releaseJson = BuildReleaseJson(
            Asset("Setting", LinuxAssetUrl, digest: "SHA256:" + expectedHash.ToUpperInvariant()));

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            if (url == LinuxAssetUrl) return Task.FromResult(BinaryResponse(payload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var warns = new List<string>();
        var infos = new List<string>();
        SettingToolFetchResult result = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handler,
            warnLog: warns.Add,
            infoLog: infos.Add);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Downloaded, result.Status);
        Assert.Equal(expectedHash, result.ExpectedSha256);
        Assert.Equal(expectedHash, result.ActualSha256);
        Assert.Equal(payload.LongLength, result.BytesWritten);
        Assert.Empty(warns);
        Assert.Single(infos);

        string targetPath = Path.Combine(_tempRoot, "Setting");
        Assert.True(File.Exists(targetPath));
        Assert.Equal(payload, File.ReadAllBytes(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));

        if (OperatingSystem.IsLinux())
        {
            Assert.True(result.ExecutablePermissionApplied);
            Assert.Equal(ExpectedLinuxMode, File.GetUnixFileMode(targetPath));
        }
    }

    [Fact]
    public async Task FetchAsync_WithSidecarSha256Asset_VerifiesAndDownloads()
    {
        byte[] payload = Encoding.UTF8.GetBytes("LINUX-SIDECAR-BINARY");
        string expectedHash = SettingToolFetcher.ComputeSha256Hex(payload);
        string releaseJson = BuildReleaseJson(
            Asset("Setting", LinuxAssetUrl),
            Asset("Setting.sha256", SidecarUrl));

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            if (url == SidecarUrl) return Task.FromResult(TextResponse($"\uFEFF{expectedHash}  ./Setting\n"));
            if (url == LinuxAssetUrl) return Task.FromResult(BinaryResponse(payload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var warns = new List<string>();
        SettingToolFetchResult result = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handler,
            warnLog: warns.Add);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Downloaded, result.Status);
        Assert.Equal(expectedHash, result.ExpectedSha256);
        Assert.Empty(warns);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(_tempRoot, "Setting")));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task FetchAsync_WithSha256SumsTxtAndPlain_MatchesExactFileName()
    {
        byte[] winPayload = Encoding.UTF8.GetBytes("MZ-WIN-BINARY");
        byte[] linuxPayload = Encoding.UTF8.GetBytes("ELF-LINUX-BINARY");
        string winHash = SettingToolFetcher.ComputeSha256Hex(winPayload);
        string linuxHash = SettingToolFetcher.ComputeSha256Hex(linuxPayload);

        // SHA256SUMS.txt: Setting.exe 在前，验证匹配 Setting 时不会误匹配 Setting.exe
        string sumsTxt =
            $"# Release checksums\n" +
            $"{winHash} *./Setting.exe\n" +
            $"{linuxHash}  ./Setting\n";

        string releaseTxt = BuildReleaseJson(
            Asset("Setting.exe", WindowsAssetUrl),
            Asset("Setting", LinuxAssetUrl),
            Asset("SHA256SUMS.txt", SumsUrl));

        var handlerTxt = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseTxt));
            if (url == SumsUrl) return Task.FromResult(TextResponse(sumsTxt));
            if (url == LinuxAssetUrl) return Task.FromResult(BinaryResponse(linuxPayload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        SettingToolFetchResult linuxRes = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handlerTxt);

        Assert.True(linuxRes.Succeeded);
        Assert.Equal(linuxHash, linuxRes.ExpectedSha256);
        Assert.Equal(linuxPayload, File.ReadAllBytes(Path.Combine(_tempRoot, "Setting")));

        // SHA256SUMS (无 .txt 后缀) 同样支持
        string releasePlain = BuildReleaseJson(
            Asset("Setting.exe", WindowsAssetUrl),
            Asset("SHA256SUMS", SumsPlainUrl));

        var handlerPlain = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releasePlain));
            if (url == SumsPlainUrl) return Task.FromResult(TextResponse($"{winHash}  Setting.exe\n"));
            if (url == WindowsAssetUrl) return Task.FromResult(BinaryResponse(winPayload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        SettingToolFetchResult winRes = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Windows,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handlerPlain);

        Assert.True(winRes.Succeeded);
        Assert.Equal(winHash, winRes.ExpectedSha256);
        Assert.Equal(winPayload, File.ReadAllBytes(Path.Combine(_tempRoot, "Setting.exe")));
    }

    [Fact]
    public async Task FetchAsync_LocalMatchesExpectedHash_SkipsBinaryDownloadAndRestoresLinuxMode()
    {
        byte[] payload = Encoding.UTF8.GetBytes("EXISTING-UP-TO-DATE-BINARY");
        string expectedHash = SettingToolFetcher.ComputeSha256Hex(payload);
        string targetPath = Path.Combine(_tempRoot, "Setting");
        File.WriteAllBytes(targetPath, payload);

        DateTime sentinelUtc = new DateTime(2021, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(targetPath, sentinelUtc);

        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(
                targetPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        string releaseJson = BuildReleaseJson(Asset("Setting", LinuxAssetUrl, digest: "sha256:" + expectedHash));
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            if (url == LinuxAssetUrl) throw new InvalidOperationException("Binary must not be downloaded when hash matches");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var warns = new List<string>();
        var debugs = new List<string>();
        SettingToolFetchResult result = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handler,
            warnLog: warns.Add,
            debugLog: debugs.Add);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolFetchStatus.UpToDate, result.Status);
        Assert.Equal(0, result.BytesWritten);
        Assert.Equal(0, handler.CountRequests(LinuxAssetUrl));
        Assert.Equal(sentinelUtc, File.GetLastWriteTimeUtc(targetPath));
        Assert.Empty(warns);
        Assert.NotEmpty(debugs);

        if (OperatingSystem.IsLinux())
        {
            Assert.True(result.ExecutablePermissionApplied);
            Assert.Equal(ExpectedLinuxMode, File.GetUnixFileMode(targetPath));
        }
    }

    [Fact]
    public async Task FetchAsync_LocalHashDiffers_AtomicallyUpdatesToNewVersion()
    {
        byte[] oldPayload = Encoding.UTF8.GetBytes("OLD-VERSION");
        byte[] newPayload = Encoding.UTF8.GetBytes("NEW-VERSION-BYTES");
        string newHash = SettingToolFetcher.ComputeSha256Hex(newPayload);

        string targetPath = Path.Combine(_tempRoot, "Setting.exe");
        File.WriteAllBytes(targetPath, oldPayload);

        string releaseJson = BuildReleaseJson(Asset("Setting.exe", WindowsAssetUrl, digest: "sha256:" + newHash));
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            if (url == WindowsAssetUrl) return Task.FromResult(BinaryResponse(newPayload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        SettingToolFetchResult result = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Windows,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handler);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Updated, result.Status);
        Assert.Equal(newHash, result.ActualSha256);
        Assert.Equal(newPayload, File.ReadAllBytes(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task FetchAsync_ChecksumMismatch_PreservesOriginalFileAndEmitsWarn()
    {
        byte[] originalPayload = Encoding.UTF8.GetBytes("KEEP-ME-INTACT");
        byte[] tamperedPayload = Encoding.UTF8.GetBytes("TAMPERED-CONTENT");
        string expectedHash = new string('a', 64);

        string targetPath = Path.Combine(_tempRoot, "Setting");
        File.WriteAllBytes(targetPath, originalPayload);

        string releaseJson = BuildReleaseJson(Asset("Setting", LinuxAssetUrl, digest: "sha256:" + expectedHash));
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            if (url == LinuxAssetUrl) return Task.FromResult(BinaryResponse(tamperedPayload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var warns = new List<string>();
        SettingToolFetchResult result = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: handler,
            warnLog: warns.Add);

        Assert.False(result.Succeeded);
        Assert.Equal(SettingToolFetchStatus.ChecksumMismatch, result.Status);
        Assert.Single(warns);
        Assert.Equal(originalPayload, File.ReadAllBytes(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public async Task FetchAsync_NetworkErrorsAndMissingAsset_DegradeSafelyAndPreserveLocalFile()
    {
        byte[] originalPayload = Encoding.UTF8.GetBytes("EXISTING-LOCAL-TOOL");
        string targetPath = Path.Combine(_tempRoot, "Setting");
        File.WriteAllBytes(targetPath, originalPayload);

        // 1. 网络超时（非调用方主动取消）
        using (var timeoutClient = new HttpClient(new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }))
        {
            Timeout = TimeSpan.FromMilliseconds(50),
        })
        {
            var warns = new List<string>();
            SettingToolFetchResult res = await SettingToolFetcher.FetchAsync(
                _tempRoot,
                platform: SettingToolPlatform.Linux,
                releasesApiUrl: ApiUrl,
                httpClient: timeoutClient,
                warnLog: warns.Add);

            Assert.False(res.Succeeded);
            Assert.Equal(SettingToolFetchStatus.Failed, res.Status);
            Assert.Single(warns);
            Assert.Equal(originalPayload, File.ReadAllBytes(targetPath));
        }

        // 2. HTTP 500
        {
            var warns = new List<string>();
            SettingToolFetchResult res = await SettingToolFetcher.FetchAsync(
                _tempRoot,
                platform: SettingToolPlatform.Linux,
                releasesApiUrl: ApiUrl,
                httpMessageHandler: new StubHttpMessageHandler((_, _) =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))),
                warnLog: warns.Add);

            Assert.False(res.Succeeded);
            Assert.Equal(SettingToolFetchStatus.Failed, res.Status);
            Assert.Single(warns);
            Assert.Equal(originalPayload, File.ReadAllBytes(targetPath));
        }

        // 3. HTTP 404
        {
            var warns = new List<string>();
            SettingToolFetchResult res = await SettingToolFetcher.FetchAsync(
                _tempRoot,
                platform: SettingToolPlatform.Linux,
                releasesApiUrl: ApiUrl,
                httpMessageHandler: new StubHttpMessageHandler((_, _) =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))),
                warnLog: warns.Add);

            Assert.False(res.Succeeded);
            Assert.Equal(SettingToolFetchStatus.Failed, res.Status);
            Assert.Single(warns);
            Assert.Equal(originalPayload, File.ReadAllBytes(targetPath));
        }

        // 4. Release 中无匹配当前平台的资产
        {
            string onlyWindows = BuildReleaseJson(Asset("Setting.exe", WindowsAssetUrl));
            var warns = new List<string>();
            SettingToolFetchResult res = await SettingToolFetcher.FetchAsync(
                _tempRoot,
                platform: SettingToolPlatform.Linux,
                releasesApiUrl: ApiUrl,
                httpMessageHandler: new StubHttpMessageHandler((_, _) =>
                    Task.FromResult(JsonResponse(onlyWindows))),
                warnLog: warns.Add);

            Assert.False(res.Succeeded);
            Assert.Equal(SettingToolFetchStatus.Failed, res.Status);
            Assert.Single(warns);
            Assert.Equal(originalPayload, File.ReadAllBytes(targetPath));
        }
    }

    [Fact]
    public async Task FetchAsync_ExceedingSizeLimits_IsBlockedAndPreservesExistingFile()
    {
        byte[] originalPayload = Encoding.UTF8.GetBytes("ORIGINAL-DATA");
        string targetPath = Path.Combine(_tempRoot, "Setting");
        File.WriteAllBytes(targetPath, originalPayload);

        byte[] oversizedPayload = new byte[256];
        string oversizedHash = SettingToolFetcher.ComputeSha256Hex(oversizedPayload);
        string releaseJson = BuildReleaseJson(Asset("Setting", LinuxAssetUrl, digest: "sha256:" + oversizedHash));

        // 1. Content-Length 超限
        var warns1 = new List<string>();
        SettingToolFetchResult res1 = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            maxAssetBytes: 128,
            httpMessageHandler: new StubHttpMessageHandler((req, _) =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
                if (url == LinuxAssetUrl) return Task.FromResult(BinaryResponse(oversizedPayload));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }),
            warnLog: warns1.Add);

        Assert.False(res1.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Failed, res1.Status);
        Assert.Single(warns1);
        Assert.Equal(originalPayload, File.ReadAllBytes(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));

        // 2. 无 Content-Length 的流式响应超限
        var warns2 = new List<string>();
        SettingToolFetchResult res2 = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            maxAssetBytes: 128,
            httpMessageHandler: new StubHttpMessageHandler((req, _) =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
                if (url == LinuxAssetUrl)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new NonLengthStreamContent(oversizedPayload),
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }),
            warnLog: warns2.Add);

        Assert.False(res2.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Failed, res2.Status);
        Assert.Single(warns2);
        Assert.Equal(originalPayload, File.ReadAllBytes(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Theory]
    [InlineData("http://github.com/DNTOF/SLDataAPI/releases/download/v1/Setting", false)]
    [InlineData("https://evil.example.com/Setting", false)]
    [InlineData("https://github.com.evil.com/Setting", false)]
    [InlineData("https://127.0.0.1/Setting", false)]
    [InlineData("https://169.254.169.254/latest/meta-data/", false)]
    [InlineData("https://localhost/Setting", false)]
    [InlineData("https://user:pass@github.com/DNTOF/SLDataAPI/releases/download/v1/Setting", false)]
    [InlineData("https://foo..githubusercontent.com/a/b", false)]
    [InlineData("https://.githubusercontent.com/a/b", false)]
    [InlineData("https://github.com:8443/DNTOF/SLDataAPI/releases/download/v2.6.5/Setting", false)]
    [InlineData("https://api.github.com/repos/DNTOF/SLDataAPI/releases/latest", true)]
    [InlineData("https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/Setting", true)]
    [InlineData("https://raw.githubusercontent.com/DNTOF/SLDataAPI/main/Setting", true)]
    [InlineData("https://objects.githubusercontent.com/asset/Setting", true)]
    [InlineData("https://release-assets.githubusercontent.com/asset/Setting", true)]
    [InlineData("https://codeload.github.com/DNTOF/SLDataAPI/tar.gz/v2.6.5", true)]
    [InlineData("https://custom-cdn.githubusercontent.com/asset/Setting", true)]
    public void ValidateAllowedDownloadUrl_EnforcesHttpsAndGitHubWhitelist(string url, bool expectedAllowed)
    {
        bool allowed = SettingToolFetcher.ValidateAllowedDownloadUrl(url, out string reason);
        Assert.Equal(expectedAllowed, allowed);
        if (!expectedAllowed)
            Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public async Task FetchAsync_Redirects_AllowsValidGitHubHopAndBlocksUnsafeOrExcessiveHops()
    {
        byte[] payload = Encoding.UTF8.GetBytes("REDIRECTED-BINARY");
        string expectedHash = SettingToolFetcher.ComputeSha256Hex(payload);
        string releaseJson = BuildReleaseJson(Asset("Setting", LinuxAssetUrl, digest: "sha256:" + expectedHash));

        // 1. 合法跳转：github.com -> objects.githubusercontent.com
        var okHandler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            if (url == LinuxAssetUrl) return Task.FromResult(RedirectResponse(HttpStatusCode.Found, CdnLinuxAssetUrl));
            if (url == CdnLinuxAssetUrl) return Task.FromResult(BinaryResponse(payload));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        string okDir = Path.Combine(_tempRoot, "redirect_ok");
        SettingToolFetchResult okRes = await SettingToolFetcher.FetchAsync(
            okDir,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: okHandler);

        Assert.True(okRes.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Downloaded, okRes.Status);
        Assert.Equal(CdnLinuxAssetUrl, okRes.DownloadUrl);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(okDir, "Setting")));

        // 2. 重定向到非白名单 / 内网 / HTTP 降级均必须在发包前拦截
        string[] blockedTargets =
        {
            "https://evil.example.com/Setting",
            "https://169.254.169.254/latest/meta-data/",
            "http://objects.githubusercontent.com/github-production-release-asset/Setting",
        };

        for (int i = 0; i < blockedTargets.Length; i++)
        {
            string blocked = blockedTargets[i];
            string blockedDir = Path.Combine(_tempRoot, "redirect_blocked_" + i);
            var blockHandler = new StubHttpMessageHandler((req, _) =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
                if (url == LinuxAssetUrl) return Task.FromResult(RedirectResponse(HttpStatusCode.Found, blocked));
                throw new InvalidOperationException("Must not follow disallowed redirect: " + url);
            });

            var warns = new List<string>();
            SettingToolFetchResult blockRes = await SettingToolFetcher.FetchAsync(
                blockedDir,
                platform: SettingToolPlatform.Linux,
                releasesApiUrl: ApiUrl,
                httpMessageHandler: blockHandler,
                warnLog: warns.Add);

            Assert.False(blockRes.Succeeded);
            Assert.Equal(SettingToolFetchStatus.Failed, blockRes.Status);
            Assert.Single(warns);
            Assert.Equal(0, blockHandler.CountRequests(blocked));
        }

        // 3. 重定向超过 5 次拦截
        string loopDir = Path.Combine(_tempRoot, "redirect_loop");
        var loopHandler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            return Task.FromResult(RedirectResponse(HttpStatusCode.Found, CdnLinuxAssetUrl));
        });

        var loopWarns = new List<string>();
        SettingToolFetchResult loopRes = await SettingToolFetcher.FetchAsync(
            loopDir,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: loopHandler,
            warnLog: loopWarns.Add);

        Assert.False(loopRes.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Failed, loopRes.Status);
        Assert.Single(loopWarns);
    }

    [Fact]
    public async Task FetchAsync_NoChecksumInRelease_FailsClosedEvenWhenForcedAndPreservesLocalFile()
    {
        byte[] existingPayload = Encoding.UTF8.GetBytes("EXISTING-NO-HASH");
        byte[] cloudPayload = Encoding.UTF8.GetBytes("CLOUD-NO-HASH-NEW");
        string targetPath = Path.Combine(_tempRoot, "Setting");
        File.WriteAllBytes(targetPath, existingPayload);

        string releaseJson = BuildReleaseJson(Asset("Setting", LinuxAssetUrl));

        // force = false 与 force = true 在缺失 SHA-256 时均必须 fail-closed 拒绝下载并保留本地文件
        foreach (bool forceFlag in new[] { false, true })
        {
            var handler = new StubHttpMessageHandler((req, _) =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
                if (url == LinuxAssetUrl) return Task.FromResult(BinaryResponse(cloudPayload));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            var warns = new List<string>();
            SettingToolFetchResult res = await SettingToolFetcher.FetchAsync(
                _tempRoot,
                platform: SettingToolPlatform.Linux,
                releasesApiUrl: ApiUrl,
                httpMessageHandler: handler,
                force: forceFlag,
                warnLog: warns.Add);

            Assert.False(res.Succeeded);
            Assert.Equal(SettingToolFetchStatus.Failed, res.Status);
            Assert.Equal(0, handler.CountRequests(LinuxAssetUrl));
            Assert.Single(warns);
            Assert.Equal(existingPayload, File.ReadAllBytes(targetPath));
        }

        // 畸形 digest 同样 fail-closed 拒绝
        string badDigestRelease = BuildReleaseJson(Asset("Setting", LinuxAssetUrl, digest: "md5:123456"));
        var badDigestHandler = new StubHttpMessageHandler((req, _) =>
            req.RequestUri!.AbsoluteUri == ApiUrl
                ? Task.FromResult(JsonResponse(badDigestRelease))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        SettingToolFetchResult badRes = await SettingToolFetcher.FetchAsync(
            _tempRoot,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: badDigestHandler);
        Assert.False(badRes.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Failed, badRes.Status);
        Assert.Equal(existingPayload, File.ReadAllBytes(targetPath));
    }

    private sealed class TruncatedContent : HttpContent
    {
        private readonly byte[] _partial;
        private readonly long _declared;

        public TruncatedContent(byte[] partial, long declared)
        {
            _partial = partial;
            _declared = declared;
            Headers.ContentLength = declared;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_partial, 0, _partial.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = _declared;
            return true;
        }
    }

    [Fact]
    public async Task FetchAsync_TruncatedDownloadAndSymlinkTarget_AreRejectedSafely()
    {
        byte[] payload = Encoding.UTF8.GetBytes("TRUNCATED-TEST-PAYLOAD-1234567890");
        string expectedHash = SettingToolFetcher.ComputeSha256Hex(payload);
        string releaseJson = BuildReleaseJson(Asset("Setting", LinuxAssetUrl, digest: "sha256:" + expectedHash));

        // 1. Content-Length 声明长于实际读取字节数 → 判定下载中断并拒绝
        string truncDir = Path.Combine(_tempRoot, "trunc");
        var truncHandler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
            if (url == LinuxAssetUrl)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new TruncatedContent(Encoding.UTF8.GetBytes("part"), payload.Length),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        SettingToolFetchResult truncRes = await SettingToolFetcher.FetchAsync(
            truncDir,
            platform: SettingToolPlatform.Linux,
            releasesApiUrl: ApiUrl,
            httpMessageHandler: truncHandler);
        Assert.False(truncRes.Succeeded);
        Assert.Equal(SettingToolFetchStatus.Failed, truncRes.Status);
        Assert.False(File.Exists(Path.Combine(truncDir, "Setting")));

        // 2. 目标路径是符号链接 → 拒绝覆盖指向目标
        if (!OperatingSystem.IsWindows())
        {
            string symDir = Path.Combine(_tempRoot, "sym");
            Directory.CreateDirectory(symDir);
            string victim = Path.Combine(_tempRoot, "victim.bin");
            File.WriteAllText(victim, "do-not-touch");
            File.CreateSymbolicLink(Path.Combine(symDir, "Setting"), victim);

            var okHandler = new StubHttpMessageHandler((req, _) =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url == ApiUrl) return Task.FromResult(JsonResponse(releaseJson));
                if (url == LinuxAssetUrl) return Task.FromResult(BinaryResponse(payload));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            SettingToolFetchResult symRes = await SettingToolFetcher.FetchAsync(
                symDir,
                platform: SettingToolPlatform.Linux,
                releasesApiUrl: ApiUrl,
                httpMessageHandler: okHandler);
            Assert.False(symRes.Succeeded);
            Assert.Equal(SettingToolFetchStatus.Failed, symRes.Status);
            Assert.Equal("do-not-touch", File.ReadAllText(victim));
        }
    }

    [Fact]
    public async Task BackgroundFetchGuard_PreventsConcurrentRunsAndStopCancelsToken()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        bool firstStarted = SettingToolFetcher.TryStartBackgroundWork(async ct =>
        {
            started.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                canceled.TrySetResult(true);
            }
        });

        Assert.True(firstStarted);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        bool secondStarted = SettingToolFetcher.TryStartBackgroundWork(_ => Task.CompletedTask);
        Assert.False(secondStarted);

        SettingToolFetcher.Stop();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
