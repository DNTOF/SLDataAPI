// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Update.Tests;

/// <summary>
/// 自动更新逻辑的边界与失败路径回归测试：
/// 覆盖多段版本比较、SemVer 构建元数据预发布/补丁判定、畸形 Release 元数据降级、
/// SHA-256 校验、HTTPS/白名单/重定向链/限长流式下载、目标路径穿越拦截与临时文件清理。
/// </summary>
public sealed class UpdateBoundaryAndInstallTests : IDisposable
{
    private readonly string _tempDir;

    public UpdateBoundaryAndInstallTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "slda-upd-boundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        public StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) =>
            _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }

    [Fact]
    public void CompareVersions_NormalizesMissingSegments()
    {
        // 3 段与 4 段等值（.NET 原生 Version 判定 2.6.5 < 2.6.5.0）
        Assert.Equal(0, UpdateCheckLogic.CompareVersions(new Version(2, 6, 5), new Version(2, 6, 5, 0)));
        Assert.Equal(0, UpdateCheckLogic.CompareVersions(new Version(2, 6), new Version(2, 6, 0, 0)));
        Assert.True(UpdateCheckLogic.CompareVersions(new Version(2, 6, 5, 1), new Version(2, 6, 5)) > 0);
        Assert.True(UpdateCheckLogic.CompareVersions(new Version(2, 6, 5), new Version(2, 6, 5, 1)) < 0);
        Assert.Equal(0, UpdateCheckLogic.CompareVersions(null, null));
        Assert.True(UpdateCheckLogic.CompareVersions(null, new Version(1, 0)) < 0);
        Assert.True(UpdateCheckLogic.CompareVersions(new Version(1, 0), null) > 0);
    }

    [Fact]
    public void TryParseVersion_SupportsFourSegmentAndSemVerBuildMetadata()
    {
        Assert.True(UpdateCheckLogic.TryParseVersion("v2.6.5.1", out Version v4));
        Assert.Equal(new Version(2, 6, 5, 1), v4);

        Assert.True(UpdateCheckLogic.TryParseVersion("v2.6.5+build15", out Version vBuild));
        Assert.Equal(0, UpdateCheckLogic.CompareVersions(vBuild, new Version(2, 6, 5, 0)));

        // SemVer +build 元数据不得遮蔽预发布或补丁标识
        Assert.True(UpdateCheckLogic.IsPreReleaseTag("v2.6.5-preview+build15"));
        Assert.False(UpdateCheckLogic.TryParseVersion("v2.6.5-preview+build15", out _));
        Assert.True(UpdateCheckLogic.IsPatchTag("v2.6.5-patch+build15"));
        Assert.True(UpdateCheckLogic.IsPreReleaseInformationalVersion("2.6.5-rc1+abc123"));
        Assert.True(UpdateCheckLogic.IsPatchInformationalVersion("2.6.5-patch+abc123"));
    }

    [Fact]
    public void EvaluateLatestRelease_FourSegmentCurrentVsThreeSegmentRemote()
    {
        const string stableJson = "{\"tag_name\":\"v2.6.5\",\"prerelease\":false,\"draft\":false}";

        // 当前 4 段正式版 2.6.5.0 面对 3 段 v2.6.5 → UpToDate
        Assert.Equal(UpdateCheckOutcome.UpToDate,
            UpdateCheckLogic.EvaluateLatestRelease(stableJson, new Version(2, 6, 5, 0), out _, out _));

        // 当前 4 段预发布构建 2.6.5.0-preview 面对 3 段正式 v2.6.5 → UpdateAvailable
        Assert.Equal(UpdateCheckOutcome.UpdateAvailable,
            UpdateCheckLogic.EvaluateLatestRelease(stableJson, new Version(2, 6, 5, 0), out Version? remote, out _, currentIsPreRelease: true));
        Assert.NotNull(remote);

        // 4 段远端 v2.6.5.1 高于 2.6.5.0 → UpdateAvailable
        const string fourSegJson = "{\"tag_name\":\"v2.6.5.1\",\"prerelease\":false,\"draft\":false}";
        Assert.Equal(UpdateCheckOutcome.UpdateAvailable,
            UpdateCheckLogic.EvaluateLatestRelease(fourSegJson, new Version(2, 6, 5, 0), out remote, out _));
        Assert.Equal(new Version(2, 6, 5, 1), remote);
    }

    [Theory]
    [InlineData("{\"tag_name\":null,\"prerelease\":false,\"draft\":false}")]
    [InlineData("{\"tag_name\":[\"v2.7.0\"],\"prerelease\":false,\"draft\":false}")]
    [InlineData("{\"tag_name\":\"v2.7.0\",\"prerelease\":\"yes\",\"draft\":false}")]
    [InlineData("{\"tag_name\":\"v2.7.0\",\"prerelease\":{},\"draft\":false}")]
    [InlineData("{\"tag_name\":\"v2.7.0\",\"prerelease\":false,\"draft\":[]}")]
    [InlineData("{\"tag_name\":\"v2.7.0\",\"prerelease\":1,\"draft\":false}")]
    [InlineData("[1,2,3]")]
    public void EvaluateLatestRelease_MalformedMetadataTypes_FailsGracefullyWithoutThrowing(string json)
    {
        var outcome = UpdateCheckLogic.EvaluateLatestRelease(json, new Version(2, 6, 0), out Version? remote, out string detail);
        Assert.Equal(UpdateCheckOutcome.Failed, outcome);
        Assert.Null(remote);
        Assert.NotEmpty(detail);
    }

    [Fact]
    public void EvaluateLatestRelease_NullPrereleaseAndDraft_TreatedAsFalse()
    {
        const string json = "{\"tag_name\":\"v2.7.0\",\"prerelease\":null,\"draft\":null}";
        var outcome = UpdateCheckLogic.EvaluateLatestRelease(json, new Version(2, 6, 0), out Version? remote, out _);
        Assert.Equal(UpdateCheckOutcome.UpdateAvailable, outcome);
        Assert.Equal(new Version(2, 7, 0), remote);
    }

    [Fact]
    public void FindAsset_AndSha256Digest_HandleMalformedAssetsAndDigests()
    {
        string validHash = new string('a', 64);
        var release = JObject.Parse(@"{
            ""assets"": [
                null,
                123,
                ""not-an-object"",
                { ""name"": 456, ""browser_download_url"": ""https://github.com/a"" },
                { ""name"": ""SLDataAPI.dll"", ""browser_download_url"": ""https://github.com/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll"", ""digest"": ""SHA256:" + validHash.ToUpperInvariant() + @""" }
            ]
        }");

        JObject? asset = UpdateCheckLogic.FindAsset(release, "SLDataAPI.dll");
        Assert.NotNull(asset);
        Assert.Equal(
            "https://github.com/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll",
            UpdateCheckLogic.FindAssetDownloadUrl(release, "SLDataAPI.dll"));

        Assert.True(UpdateCheckLogic.TryExtractAssetSha256(asset, out string extracted));
        Assert.Equal(validHash, extracted);

        // 缺失或 null/空 digest 必须 fail-closed 返回 false
        Assert.False(UpdateCheckLogic.TryExtractAssetSha256(JObject.Parse("{\"name\":\"a.dll\"}"), out string empty1));
        Assert.Equal("", empty1);
        Assert.False(UpdateCheckLogic.TryExtractAssetSha256(JObject.Parse("{\"digest\":null}"), out string empty2));
        Assert.Equal("", empty2);
        Assert.False(UpdateCheckLogic.TryExtractAssetSha256(JObject.Parse("{\"digest\":\"\"}"), out _));

        // 非法 digest 必须 fail-closed 返回 false
        Assert.False(UpdateCheckLogic.TryExtractAssetSha256(JObject.Parse("{\"digest\":\"md5:1234\"}"), out _));
        Assert.False(UpdateCheckLogic.TryExtractAssetSha256(JObject.Parse("{\"digest\":\"sha256:short\"}"), out _));
        Assert.False(UpdateCheckLogic.TryExtractAssetSha256(JObject.Parse("{\"digest\":\"sha256:" + new string('z', 64) + "\"}"), out _));
        Assert.False(UpdateCheckLogic.TryExtractAssetSha256(JObject.Parse("{\"digest\":123}"), out _));

        byte[] sample = Encoding.UTF8.GetBytes("sldataapi-sha256-sample");
        string actual = UpdateCheckLogic.ComputeSha256Hex(sample);
        Assert.True(UpdateCheckLogic.VerifySha256IfExpected(sample, actual, out _));
        Assert.True(UpdateCheckLogic.VerifySha256IfExpected(sample, actual.ToUpperInvariant(), out _));
        Assert.False(UpdateCheckLogic.VerifySha256IfExpected(sample, null, out _));
        Assert.False(UpdateCheckLogic.VerifySha256IfExpected(sample, "", out _));
        Assert.False(UpdateCheckLogic.VerifySha256IfExpected(sample, new string('0', 64), out _));
        Assert.False(UpdateCheckLogic.VerifySha256IfExpected(sample, "not-hex", out _));
    }

    [Theory]
    [InlineData("https://api.github.com/repos/DNTOF/SLDataAPI/releases/latest", true)]
    [InlineData("https://github.com/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/123", true)]
    [InlineData("http://github.com/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll", false)]
    [InlineData("https://evil.example/SLDataAPI.dll", false)]
    [InlineData("https://github.com.evil.example/SLDataAPI.dll", false)]
    [InlineData("https://user:pass@github.com/SLDataAPI.dll", false)]
    [InlineData("https://127.0.0.1/SLDataAPI.dll", false)]
    [InlineData("https://[::1]/SLDataAPI.dll", false)]
    [InlineData("https://github.com:8443/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll", false)]
    [InlineData("https://github.com/path with space", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ValidateAllowedDownloadUrl_EnforcesHttpsAndGithubAllowlist(string? url, bool expected)
    {
        Assert.Equal(expected, UpdateCheckLogic.ValidateAllowedDownloadUrl(url, out _));
    }

    [Fact]
    public async Task DownloadDllBoundedAsync_FollowsAllowedRedirectAndRejectsBadRedirectsAndLimits()
    {
        var logs = new List<string>();
        byte[] expectedBody = Encoding.UTF8.GetBytes("payload-ok-bytes");

        // 1. 合法跳转：github.com → objects.githubusercontent.com
        using (var http = new HttpClient(new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "github.com")
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("https://objects.githubusercontent.com/file.dll");
                return Task.FromResult(r);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(expectedBody),
            });
        })))
        {
            byte[]? data = await UpdateCheckLogic.DownloadDllBoundedAsync(
                http, "https://github.com/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll", 1024, logs.Add);
            Assert.Equal(expectedBody, data);
        }

        // 2. 重定向到非白名单主机 → 拦截返回 null
        using (var http = new HttpClient(new StubHttpHandler((_, _) =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("https://evil.example/payload.dll");
            return Task.FromResult(r);
        })))
        {
            byte[]? data = await UpdateCheckLogic.DownloadDllBoundedAsync(
                http, "https://github.com/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll", 1024, logs.Add);
            Assert.Null(data);
        }

        // 3. 重定向循环超过 5 跳 → 拦截返回 null
        using (var http = new HttpClient(new StubHttpHandler((req, _) =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = req.RequestUri;
            return Task.FromResult(r);
        })))
        {
            byte[]? data = await UpdateCheckLogic.DownloadDllBoundedAsync(
                http, "https://github.com/loop", 1024, logs.Add);
            Assert.Null(data);
        }

        // 4. 超过 maxBytes 上限 → 拦截返回 null
        using (var http = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[256]),
            }))))
        {
            Assert.Null(await UpdateCheckLogic.DownloadDllBoundedAsync(http, "https://github.com/big", 64, logs.Add));
            Assert.Null(await UpdateCheckLogic.DownloadDllBoundedAsync(http, "https://github.com/big", 0, logs.Add));
        }

        // 5. HTTP 500 或空响应体 → 返回 null
        using (var http = new HttpClient(new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/500")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Array.Empty<byte>()),
            });
        })))
        {
            Assert.Null(await UpdateCheckLogic.DownloadDllBoundedAsync(http, "https://github.com/500", 1024, logs.Add));
            Assert.Null(await UpdateCheckLogic.DownloadDllBoundedAsync(http, "https://github.com/empty", 1024, logs.Add));
        }
    }

    [Fact]
    public void IsSafePluginTargetPath_RejectsTraversalNonDllAndDirectories()
    {
        string goodDll = Path.Combine(_tempDir, "SLDataAPI.dll");
        Assert.True(UpdateCheckLogic.IsSafePluginTargetPath(goodDll, out string resolved));
        Assert.Equal(Path.GetFullPath(goodDll), resolved);

        Assert.False(UpdateCheckLogic.IsSafePluginTargetPath(null, out _));
        Assert.False(UpdateCheckLogic.IsSafePluginTargetPath("", out _));
        Assert.False(UpdateCheckLogic.IsSafePluginTargetPath(Path.Combine(_tempDir, "..", "evil.dll"), out _));
        Assert.False(UpdateCheckLogic.IsSafePluginTargetPath("/plugins/../evil.dll", out _));
        Assert.False(UpdateCheckLogic.IsSafePluginTargetPath(Path.Combine(_tempDir, "SLDataAPI.exe"), out _));
        Assert.False(UpdateCheckLogic.IsSafePluginTargetPath(Path.Combine(_tempDir, ".dll"), out _));

        // 同名目录占用
        string dirAsDll = Path.Combine(_tempDir, "folder.dll");
        Directory.CreateDirectory(dirAsDll);
        Assert.False(UpdateCheckLogic.IsSafePluginTargetPath(dirAsDll, out _));
    }

    [Fact]
    public void VerifyAndInstallPluginDll_PreservesExistingFileAndCleansTmpOnFailures()
    {
        string targetPath = Path.Combine(_tempDir, "SLDataAPI.dll");
        byte[] originalContent = Encoding.UTF8.GetBytes("original-dll-sentinel");
        File.WriteAllBytes(targetPath, originalContent);
        var logs = new List<string>();

        // 1. 路径穿越 → 直接拒绝
        Assert.Equal(PluginDllInstallStatus.Failed, UpdateCheckLogic.VerifyAndInstallPluginDll(
            new byte[] { 1, 2, 3 }, targetPath, Path.Combine(_tempDir, "..", "escape.dll"),
            "SLDataAPI", null, logs.Add));

        // 2. SHA-256 缺失或不匹配 → 拒绝且不留 .tmp、不改动原文件
        Assert.Equal(PluginDllInstallStatus.Failed, UpdateCheckLogic.VerifyAndInstallPluginDll(
            Encoding.UTF8.GetBytes("missing-sha"), targetPath, targetPath,
            "SLDataAPI", null, logs.Add, expectedSha256Hex: null));
        Assert.Equal(PluginDllInstallStatus.Failed, UpdateCheckLogic.VerifyAndInstallPluginDll(
            Encoding.UTF8.GetBytes("tampered"), targetPath, targetPath,
            "SLDataAPI", null, logs.Add, expectedSha256Hex: new string('0', 64)));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        Assert.Equal(originalContent, File.ReadAllBytes(targetPath));

        // 3. 非法 PE 字节（即使提供正确 SHA-256）→ 拒绝并清理 .tmp
        byte[] notPe = Encoding.UTF8.GetBytes("not-a-pe-assembly");
        Assert.Equal(PluginDllInstallStatus.Failed, UpdateCheckLogic.VerifyAndInstallPluginDll(
            notPe, targetPath, targetPath,
            "SLDataAPI", null, logs.Add, expectedSha256Hex: UpdateCheckLogic.ComputeSha256Hex(notPe)));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        Assert.Equal(originalContent, File.ReadAllBytes(targetPath));

        // 4. 合法 .NET 程序集但名称不匹配 / 无正式签名令牌 → 拒绝并清理 .tmp
        byte[] realTestDll = File.ReadAllBytes(typeof(UpdateBoundaryAndInstallTests).Assembly.Location);
        string realTestSha = UpdateCheckLogic.ComputeSha256Hex(realTestDll);
        Assert.Equal(PluginDllInstallStatus.Failed, UpdateCheckLogic.VerifyAndInstallPluginDll(
            realTestDll, targetPath, targetPath,
            "SLDataAPI", null, logs.Add, expectedSha256Hex: realTestSha));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        Assert.Equal(originalContent, File.ReadAllBytes(targetPath));

        // 名称一致但不是正式公钥令牌 → 拒绝并清理 .tmp
        string testAsmName = typeof(UpdateBoundaryAndInstallTests).Assembly.GetName().Name!;
        var prevOverride = StrongNameVerifier.VerifyOverride;
        try
        {
            StrongNameVerifier.VerifyOverride = _ => StrongNameVerifyStatus.Verified;
            Assert.Equal(PluginDllInstallStatus.Failed, UpdateCheckLogic.VerifyAndInstallPluginDll(
                realTestDll, targetPath, targetPath,
                testAsmName, null, logs.Add, expectedSha256Hex: realTestSha));
        }
        finally
        {
            StrongNameVerifier.VerifyOverride = prevOverride;
        }
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        Assert.Equal(originalContent, File.ReadAllBytes(targetPath));
    }

    private sealed class TruncatedLengthContent : HttpContent
    {
        private readonly byte[] _actualBytes;
        private readonly long _declaredLength;

        public TruncatedLengthContent(byte[] actualBytes, long declaredLength)
        {
            _actualBytes = actualBytes;
            _declaredLength = declaredLength;
            Headers.ContentLength = declaredLength;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_actualBytes, 0, _actualBytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = _declaredLength;
            return true;
        }
    }

    [Fact]
    public async Task DownloadDllBoundedAsync_RejectsTruncatedContentLengthStream()
    {
        var logs = new List<string>();
        using var http = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new TruncatedLengthContent(Encoding.UTF8.GetBytes("short"), declaredLength: 100),
            })));

        byte[]? data = await UpdateCheckLogic.DownloadDllBoundedAsync(
            http, "https://github.com/DNTOF/SLDataAPI/releases/download/v2.7.0/SLDataAPI.dll", 1024, logs.Add);
        Assert.Null(data);
        Assert.NotEmpty(logs);
    }

    [Fact]
    public void VerifyAndInstallPluginDll_RejectsSymlinkTargetPath()
    {
        if (OperatingSystem.IsWindows())
            return;

        string outsideTarget = Path.Combine(_tempDir, "outside.dll");
        File.WriteAllBytes(outsideTarget, Encoding.UTF8.GetBytes("keep-outside"));
        string symlinkTarget = Path.Combine(_tempDir, "SLDataAPI.dll");
        File.CreateSymbolicLink(symlinkTarget, outsideTarget);

        byte[] sample = Encoding.UTF8.GetBytes("payload");
        var logs = new List<string>();
        var status = UpdateCheckLogic.VerifyAndInstallPluginDll(
            sample,
            outsideTarget,
            symlinkTarget,
            "SLDataAPI",
            null,
            logs.Add,
            expectedSha256Hex: UpdateCheckLogic.ComputeSha256Hex(sample));

        Assert.Equal(PluginDllInstallStatus.Failed, status);
        Assert.Equal("keep-outside", File.ReadAllText(outsideTarget));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }
}
