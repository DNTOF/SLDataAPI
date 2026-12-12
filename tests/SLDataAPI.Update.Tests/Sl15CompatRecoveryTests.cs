// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Update.Tests;

public class Sl15CompatRecoveryTests
{
    // ──────────────────── 异常分类（直接 / 包装 / 嵌套 / 非兼容） ────────────────────

    [Fact]
    public void IsCompatFailure_DirectExceptions_ReturnsTrue()
    {
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new FileNotFoundException("missing", "Assembly-CSharp.dll")));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new FileLoadException("load failed")));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new TypeLoadException("Could not load type")));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new MissingMethodException("Foo", "Bar")));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new MissingFieldException("Foo", "Baz")));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new MissingMemberException("Foo", "Qux")));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new BadImageFormatException("bad image")));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(
            new ReflectionTypeLoadException(Array.Empty<Type?>(), new Exception[] { new TypeLoadException("t") })));
    }

    [Fact]
    public void IsCompatFailure_WrappedExceptions_UnwrapsSingleAndNested()
    {
        var leaf = new MissingMethodException("GameCore.Console", "ConsoleCommandHandler");

        Assert.True(Sl15CompatRecovery.IsCompatFailure(new TypeInitializationException("SLDataAPI.DataCollector", leaf)));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new TargetInvocationException(leaf)));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(new AggregateException(new InvalidOperationException("noise"), leaf)));

        // 多层嵌套包装：AggregateException -> TargetInvocationException -> TypeInitializationException -> MissingFieldException
        var nested = new AggregateException(
            new TargetInvocationException(
                new TypeInitializationException("SLDataAPI.Foo",
                    new MissingFieldException("ServerConsole", "Port"))));
        Assert.True(Sl15CompatRecovery.IsCompatFailure(nested));
    }

    [Fact]
    public void IsCompatFailure_NonCompatAndNull_ReturnsFalse()
    {
        Assert.False(Sl15CompatRecovery.IsCompatFailure(null));
        Assert.False(Sl15CompatRecovery.IsCompatFailure(new InvalidOperationException("boom")));
        Assert.False(Sl15CompatRecovery.IsCompatFailure(new ArgumentNullException("x")));
        Assert.False(Sl15CompatRecovery.IsCompatFailure(new IOException("disk full")));

        // 包装器内部是非兼容异常 -> false
        Assert.False(Sl15CompatRecovery.IsCompatFailure(
            new TargetInvocationException(new InvalidOperationException("not compat"))));
        Assert.False(Sl15CompatRecovery.IsCompatFailure(
            new TypeInitializationException("Foo", new ArgumentException("bad arg"))));
        Assert.False(Sl15CompatRecovery.IsCompatFailure(
            new AggregateException(new InvalidOperationException("a"), new TimeoutException("b"))));

        // 非白名单外层异常不展开（避免误伤业务异常）
        Assert.False(Sl15CompatRecovery.IsCompatFailure(
            new InvalidOperationException("wrapped", new TypeLoadException("inner"))));
    }

    [Fact]
    public void IsCompatFailure_ExcessiveNesting_BoundedAndDoesNotOverflow()
    {
        Exception ex = new TypeLoadException("deep leaf");
        for (int i = 0; i < 25; i++)
            ex = new TargetInvocationException(ex);

        // 深度超过上限时有界停止，不发生 StackOverflowException
        Assert.False(Sl15CompatRecovery.IsCompatFailure(ex));
    }

    // ──────────────────── 15.0 运行时识别与触发门控 ────────────────────

    [Fact]
    public void RuntimeDetection_AssemblyNamesAndVersionStrings()
    {
        Assert.True(Sl15CompatRecovery.Has15RuntimeAssemblyName(new[] { "mscorlib", "Northwood.SCPSL" }));
        Assert.True(Sl15CompatRecovery.Has15RuntimeAssemblyName(new[] { "LabApi", "DigitalDust" }));
        Assert.True(Sl15CompatRecovery.Has15RuntimeAssemblyName(new[] { "northwood.scpsl" }));
        Assert.False(Sl15CompatRecovery.Has15RuntimeAssemblyName(new[] { "Assembly-CSharp", "Assembly-CSharp-firstpass", "LabApi" }));
        Assert.False(Sl15CompatRecovery.Has15RuntimeAssemblyName(null));

        Assert.True(Sl15CompatRecovery.IsVersion15String("15.0.0"));
        Assert.True(Sl15CompatRecovery.IsVersion15String("15.0.0-beta.1"));
        Assert.True(Sl15CompatRecovery.IsVersion15String("v15.1.0"));
        Assert.False(Sl15CompatRecovery.IsVersion15String("14.2.9"));
        Assert.False(Sl15CompatRecovery.IsVersion15String("14.15.0"));
        Assert.False(Sl15CompatRecovery.IsVersion15String(""));
        Assert.False(Sl15CompatRecovery.IsVersion15String(null));
    }

    [Fact]
    public void ShouldTriggerRecovery_Respects15RuntimeAndLegacyAssemblyMentions()
    {
        var genericMissing = new MissingMethodException("SomeType", "SomeMethod");
        Assert.True(Sl15CompatRecovery.ShouldTriggerRecovery(genericMissing, is15Runtime: true));
        Assert.False(Sl15CompatRecovery.ShouldTriggerRecovery(genericMissing, is15Runtime: false));

        // 即使未能探测 15.0 运行时，若异常明确提及 Assembly-CSharp 或 MEC，仍触发恢复
        var missingAc = new FileNotFoundException("Could not load file", "Assembly-CSharp, Version=0.0.0.0");
        Assert.True(Sl15CompatRecovery.ShouldTriggerRecovery(missingAc, is15Runtime: false));

        var missingFirstpass = new TypeLoadException("Could not load type 'MEC.Timing' from assembly 'Assembly-CSharp-firstpass'.");
        Assert.True(Sl15CompatRecovery.ShouldTriggerRecovery(missingFirstpass, is15Runtime: false));

        var missingMecOnly = new TypeLoadException("Could not load type 'MEC.CoroutineHandle'.");
        Assert.True(Sl15CompatRecovery.ShouldTriggerRecovery(missingMecOnly, is15Runtime: false));

        // ReflectionTypeLoadException.LoaderExceptions 提及 Assembly-CSharp 也应识别
        var rtle = new ReflectionTypeLoadException(
            Array.Empty<Type?>(),
            new Exception[] { new TypeLoadException("Failed loading type from Assembly-CSharp") });
        Assert.True(Sl15CompatRecovery.ShouldTriggerRecovery(rtle, is15Runtime: false));

        // 不相关依赖缺失（含 "mechanism" 不应误匹配 "MEC"）在 14.x 上不触发
        var unrelated = new FileNotFoundException("Missing mechanism helper in 0Harmony.dll", "0Harmony.dll");
        Assert.False(Sl15CompatRecovery.ShouldTriggerRecovery(unrelated, is15Runtime: false));

        // 非兼容异常即使在 15.0 且消息含 Assembly-CSharp 也不触发
        var nonCompat = new InvalidOperationException("Assembly-CSharp unexpected state");
        Assert.False(Sl15CompatRecovery.ShouldTriggerRecovery(nonCompat, is15Runtime: true));
    }

    // ──────────────────── 15.0 vs 14.x 发布与资产选择 ────────────────────

    [Fact]
    public void SelectRecoveryCandidate_PrefersSl15Asset_On15Runtime_AndStandardOn14()
    {
        var latest = MakeRelease(
            "v2.7.0_Nova",
            prerelease: false,
            draft: false,
            assets: new[]
            {
                ("SLDataAPI.dll", "https://example.test/v2.7.0/SLDataAPI.dll"),
                ("SLDataAPI-15.dll", "https://example.test/v2.7.0/SLDataAPI-15.dll"),
            });

        var pick15 = Sl15CompatRecovery.SelectRecoveryCandidate(latest, null, new Version(2, 6, 4), is15: true);
        Assert.NotNull(pick15);
        Assert.Equal("SLDataAPI-15.dll", pick15!.AssetName);
        Assert.Equal("https://example.test/v2.7.0/SLDataAPI-15.dll", pick15.DownloadUrl);
        Assert.True(pick15.IsSl15Asset);

        // 14.x 运行时绝不选择 SLDataAPI-15.dll，仅选 SLDataAPI.dll
        var pick14 = Sl15CompatRecovery.SelectRecoveryCandidate(latest, null, new Version(2, 6, 4), is15: false);
        Assert.NotNull(pick14);
        Assert.Equal("SLDataAPI.dll", pick14!.AssetName);
        Assert.Equal("https://example.test/v2.7.0/SLDataAPI.dll", pick14.DownloadUrl);
        Assert.False(pick14.IsSl15Asset);
    }

    [Fact]
    public void SelectRecoveryCandidate_SameVersionLatest_WithSl15Asset_PickedOn15_SkippedOn14()
    {
        var latest = MakeRelease(
            "v2.6.4_Profundis",
            prerelease: false,
            draft: false,
            assets: new[]
            {
                ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll"),
                ("SLDataAPI-15.dll", "https://example.test/v2.6.4/SLDataAPI-15.dll"),
            });

        // 15.0：同版本带 SLDataAPI-15.dll 可直接下载切换
        var pick15 = Sl15CompatRecovery.SelectRecoveryCandidate(latest, null, new Version(2, 6, 4), is15: true);
        Assert.NotNull(pick15);
        Assert.Equal("SLDataAPI-15.dll", pick15!.AssetName);

        // 14.x：同版本不重复下载 SLDataAPI.dll，且不选 SLDataAPI-15.dll
        var pick14 = Sl15CompatRecovery.SelectRecoveryCandidate(latest, null, new Version(2, 6, 4), is15: false);
        Assert.Null(pick14);
    }

    [Fact]
    public void SelectRecoveryCandidate_SkipsSameVersionLatest_AndFallsBackToPrereleaseInList()
    {
        // latest 是同版本 14.x（仅有 SLDataAPI.dll），绝不可重复下载
        var latest = MakeRelease(
            "v2.6.4_Profundis",
            prerelease: false,
            draft: false,
            assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll") });

        // list 中包含 draft（跳过）、旧版（跳过）以及带 SLDataAPI-15.dll 的 prerelease（命中）
        var list = new JArray
        {
            MakeRelease("v2.7.0-draft", prerelease: true, draft: true,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/draft/SLDataAPI-15.dll") }),
            MakeRelease("v2.6.5-preview_SL15", prerelease: true, draft: false,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.6.5-pre/SLDataAPI-15.dll") }),
            MakeRelease("v2.6.4_Profundis", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll") }),
            MakeRelease("v2.6.3_Saluton", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.3/SLDataAPI.dll") }),
        };

        // 即使传入 4 位版本号 2.6.4.0，也能正确与 2.6.4 归一比较，不会误判 2.6.4 > 2.6.4
        var pick = Sl15CompatRecovery.SelectRecoveryCandidate(latest, list, new Version(2, 6, 4, 0), is15: true);
        Assert.NotNull(pick);
        Assert.Equal("v2.6.5-preview_SL15", pick!.TagName);
        Assert.Equal(new Version(2, 6, 5), pick.Version);
        Assert.Equal("SLDataAPI-15.dll", pick.AssetName);
        Assert.True(pick.IsPreRelease);
        Assert.True(pick.IsSl15Asset);
    }

    [Fact]
    public void SelectRecoveryCandidate_SkipsDrafts_AndPicksNewestCompatibleFromList()
    {
        var list = new JArray
        {
            MakeRelease("v3.0.0", prerelease: false, draft: true,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/draft/SLDataAPI-15.dll") }),
            MakeRelease("v2.6.5-preview_Old", prerelease: true, draft: false,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/265/SLDataAPI-15.dll") },
                publishedAt: "2026-12-01T00:00:00Z"),
            MakeRelease("v2.6.6-preview_New", prerelease: true, draft: false,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/266/SLDataAPI-15.dll") },
                publishedAt: "2026-12-10T00:00:00Z"),
        };

        var pick = Sl15CompatRecovery.SelectRecoveryCandidate(null, list, new Version(2, 6, 4), is15: true);
        Assert.NotNull(pick);
        Assert.Equal("v2.6.6-preview_New", pick!.TagName);
        Assert.Equal(new Version(2, 6, 6), pick.Version);
    }

    [Fact]
    public void SelectRecoveryCandidate_LatestOnlyHasStandardNewerVersion_PickedOn15()
    {
        // 未来 15.0 原生发布若仅提供 SLDataAPI.dll 且版本号更高，latest 阶段直接命中
        var latest = MakeRelease(
            "v2.7.0",
            prerelease: false,
            draft: false,
            assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.7.0/SLDataAPI.dll") });

        var pick = Sl15CompatRecovery.SelectRecoveryCandidate(latest, null, new Version(2, 6, 4), is15: true);
        Assert.NotNull(pick);
        Assert.Equal("v2.7.0", pick!.TagName);
        Assert.Equal("SLDataAPI.dll", pick.AssetName);
        Assert.False(pick.IsSl15Asset);
    }

    [Fact]
    public void SelectRecoveryCandidate_NoNewerAndNoSl15Asset_ReturnsNull()
    {
        var latest = MakeRelease(
            "v2.6.4",
            prerelease: false,
            draft: false,
            assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll") });
        var list = new JArray
        {
            latest,
            MakeRelease("v2.6.4-preview_Profundis", prerelease: true, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4-pre/SLDataAPI.dll") }),
            MakeRelease("v2.6.3_Saluton", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.3/SLDataAPI.dll") }),
        };

        Assert.Null(Sl15CompatRecovery.SelectRecoveryCandidate(latest, list, new Version(2, 6, 4), is15: true));
    }

    [Fact]
    public void NormalUpdatePath_RemainsStableOnly_AndPrefersSl15AssetOnlyWhen15()
    {
        // 常规更新通道仍然严格跳过预发布，即使携带 SLDataAPI-15.dll
        var preRelease = MakeRelease(
            "v2.7.0-preview_SL15",
            prerelease: true,
            draft: false,
            assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.7.0-pre/SLDataAPI-15.dll") });

        Assert.Equal(UpdateCheckOutcome.PreReleaseSkipped,
            UpdateCheckLogic.EvaluateLatestRelease(preRelease.ToString(), new Version(2, 6, 4), out _, out _));

        // 稳定版常规更新：15.0 优先 SLDataAPI-15.dll（无则回退 SLDataAPI.dll）；14.x 始终 SLDataAPI.dll
        var stableDual = MakeRelease(
            "v2.7.0",
            prerelease: false,
            draft: false,
            assets: new[]
            {
                ("SLDataAPI.dll", "https://example.test/v2.7.0/SLDataAPI.dll"),
                ("SLDataAPI-15.dll", "https://example.test/v2.7.0/SLDataAPI-15.dll"),
            });
        Assert.Equal("https://example.test/v2.7.0/SLDataAPI-15.dll",
            UpdateCheckLogic.TrySelectReleaseAssetUrl(stableDual, "SLDataAPI.dll", preferSl15Asset: true, out string a15));
        Assert.Equal("SLDataAPI-15.dll", a15);

        Assert.Equal("https://example.test/v2.7.0/SLDataAPI.dll",
            UpdateCheckLogic.TrySelectReleaseAssetUrl(stableDual, "SLDataAPI.dll", preferSl15Asset: false, out string a14));
        Assert.Equal("SLDataAPI.dll", a14);

        var stableOnlyDefault = MakeRelease(
            "v2.7.0",
            prerelease: false,
            draft: false,
            assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.7.0/SLDataAPI.dll") });
        Assert.Equal("https://example.test/v2.7.0/SLDataAPI.dll",
            UpdateCheckLogic.TrySelectReleaseAssetUrl(stableOnlyDefault, "SLDataAPI.dll", preferSl15Asset: true, out string fallback));
        Assert.Equal("SLDataAPI.dll", fallback);
    }

    // ──────────────────── SHA-256 一致跳过与端到端恢复流 ────────────────────

    [Fact]
    public void IdenticalSha256_SkipsOverwrite_WithoutTouchingDisk()
    {
        string dir = CreateTempDir();
        try
        {
            string selfPath = Path.Combine(dir, "SLDataAPI.dll");
            byte[] payload = Encoding.UTF8.GetBytes("identical-plugin-binary-bytes-for-sha256-test");
            File.WriteAllBytes(selfPath, payload);

            Assert.True(UpdateCheckLogic.IsSameFileSha256(payload, selfPath));
            Assert.False(UpdateCheckLogic.IsSameFileSha256(Encoding.UTF8.GetBytes("different-bytes"), selfPath));
            Assert.False(UpdateCheckLogic.IsSameFileSha256(payload, Path.Combine(dir, "missing.dll")));
            Assert.False(UpdateCheckLogic.IsSameFileSha256(Array.Empty<byte>(), selfPath));

            DateTime mtimeBefore = File.GetLastWriteTimeUtc(selfPath);
            var logs = new List<string>();
            var status = UpdateCheckLogic.VerifyAndInstallPluginDll(
                payload,
                selfPath,
                selfPath,
                expectedAsmName: "SLDataAPI",
                currentPublicKeyToken: null,
                skipIfSameSha256: true,
                logWarn: logs.Add);

            Assert.Equal(PluginDllInstallStatus.SkippedIdentical, status);
            Assert.Equal(mtimeBefore, File.GetLastWriteTimeUtc(selfPath));
            Assert.False(File.Exists(selfPath + ".tmp"));
            Assert.False(File.Exists(selfPath + ".bak"));
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    [Fact]
    public async Task ForceCompatibilityUpdate_FallsBackToList_AndSkipsWhenSha256Identical()
    {
        string dir = CreateTempDir();
        try
        {
            string selfPath = Path.Combine(dir, "SLDataAPI.dll");
            byte[] currentBytes = Encoding.UTF8.GetBytes("same-dll-content");
            File.WriteAllBytes(selfPath, currentBytes);

            string latestJson = MakeRelease("v2.6.4_Profundis", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll") }).ToString();
            string listJson = new JArray
            {
                MakeRelease("v2.6.5-preview_SL15", prerelease: true, draft: false,
                    assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.6.5-pre/SLDataAPI-15.dll") }),
            }.ToString();

            var requestedUrls = new List<string>();
            using var http = new HttpClient(new StubHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                requestedUrls.Add(url);
                if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                if (url == Sl15CompatRecovery.ReleasesListApiUrl)
                    return JsonResponse(listJson);
                if (url == "https://example.test/v2.6.5-pre/SLDataAPI-15.dll")
                    return BytesResponse(currentBytes);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

            var warns = new List<string>();
            var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                new Version(2, 6, 4),
                selfPath,
                is15: true,
                http,
                logWarn: warns.Add);

            Assert.Equal(CompatUpdateOutcome.SkippedIdentical, outcome);
            Assert.Contains(Sl15CompatRecovery.LatestReleaseApiUrl, requestedUrls);
            Assert.Contains(Sl15CompatRecovery.ReleasesListApiUrl, requestedUrls);
            Assert.Contains("https://example.test/v2.6.5-pre/SLDataAPI-15.dll", requestedUrls);
            Assert.Contains(warns, m => m.Contains("SHA-256", StringComparison.OrdinalIgnoreCase) && m.Contains("跳过"));
            Assert.Equal(currentBytes, File.ReadAllBytes(selfPath));
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    [Fact]
    public async Task ForceCompatibilityUpdate_SecurityChecksStillEnforced_RejectsInvalidAndWrongAssembly()
    {
        string dir = CreateTempDir();
        try
        {
            string selfPath = Path.Combine(dir, "SLDataAPI.dll");
            byte[] original = Encoding.UTF8.GetBytes("original-dll");
            File.WriteAllBytes(selfPath, original);

            // 1) 非法程序集字节 -> 拒绝并清理 .tmp
            string latestJson = MakeRelease("v2.7.0", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.7.0/SLDataAPI-15.dll") }).ToString();
            using (var http = new HttpClient(new StubHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                return BytesResponse(Encoding.UTF8.GetBytes("not-a-valid-dotnet-assembly"));
            })))
            {
                var warns = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4), selfPath, is15: true, http, logWarn: warns.Add,
                    expectedAsmName: "SLDataAPI", useCustomPublicKeyToken: true, customPublicKeyToken: null);

                Assert.Equal(CompatUpdateOutcome.Failed, outcome);
                Assert.Contains(warns, m => m.Contains("不是合法程序集"));
                Assert.False(File.Exists(selfPath + ".tmp"));
                Assert.Equal(original, File.ReadAllBytes(selfPath));
            }

            // 2) 合法 .NET 程序集但名称不是 SLDataAPI（使用 Newtonsoft.Json.dll）-> 拒绝
            byte[] realOtherDll = File.ReadAllBytes(typeof(JObject).Assembly.Location);
            using (var http = new HttpClient(new StubHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                return BytesResponse(realOtherDll);
            })))
            {
                var warns = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4), selfPath, is15: true, http, logWarn: warns.Add,
                    expectedAsmName: "SLDataAPI", useCustomPublicKeyToken: true, customPublicKeyToken: null);

                Assert.Equal(CompatUpdateOutcome.Failed, outcome);
                Assert.Contains(warns, m => m.Contains("名称") && m.Contains("不一致"));
                Assert.False(File.Exists(selfPath + ".tmp"));
                Assert.Equal(original, File.ReadAllBytes(selfPath));
            }

            // 3) 合法程序集且名称匹配，但非正式发布公钥令牌 -> fail-closed 拒绝
            using (var http = new HttpClient(new StubHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                return BytesResponse(realOtherDll);
            })))
            {
                var warns = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4), selfPath, is15: true, http, logWarn: warns.Add,
                    expectedAsmName: "Newtonsoft.Json", useCustomPublicKeyToken: true, customPublicKeyToken: null);

                Assert.Equal(CompatUpdateOutcome.Failed, outcome);
                Assert.Contains(warns, m => m.Contains("正式发布令牌"));
                Assert.False(File.Exists(selfPath + ".tmp"));
                Assert.Equal(original, File.ReadAllBytes(selfPath));
            }
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    [Fact]
    public async Task ForceCompatibilityUpdate_Enforces5MbMaxDllCap_AndNeverThrowsOnNetworkError()
    {
        string dir = CreateTempDir();
        try
        {
            string selfPath = Path.Combine(dir, "SLDataAPI.dll");
            File.WriteAllBytes(selfPath, Encoding.UTF8.GetBytes("orig"));

            string latestJson = MakeRelease("v2.7.0", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/big.dll") }).ToString();

            // 超过 5MB 上限
            using (var http = new HttpClient(new StubHandler(req =>
            {
                if (req.RequestUri!.ToString() == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                return BytesResponse(new byte[UpdateCheckLogic.MaxDllBytes + 1024]);
            })))
            {
                var warns = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4), selfPath, is15: true, http, logWarn: warns.Add);

                Assert.Equal(CompatUpdateOutcome.Failed, outcome);
                Assert.Contains(warns, m => m.Contains("超过上限"));
            }

            // 网络抛异常 -> 绝不向外抛出
            using (var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("offline"))))
            {
                var warns = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4), selfPath, is15: true, http, logWarn: warns.Add);

                Assert.Equal(CompatUpdateOutcome.NoCompatibleRelease, outcome);
                Assert.NotEmpty(warns);
            }
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    // ──────────────────── 辅助方法 ────────────────────

    private static JObject MakeRelease(
        string tag,
        bool prerelease,
        bool draft,
        (string Name, string Url)[] assets,
        string? publishedAt = null)
    {
        var arr = new JArray();
        foreach (var (name, url) in assets)
        {
            arr.Add(new JObject
            {
                ["name"] = name,
                ["browser_download_url"] = url,
            });
        }
        var obj = new JObject
        {
            ["tag_name"] = tag,
            ["prerelease"] = prerelease,
            ["draft"] = draft,
            ["assets"] = arr,
        };
        if (publishedAt != null)
            obj["published_at"] = publishedAt;
        return obj;
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage BytesResponse(byte[] bytes) =>
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        };

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sldataapi-compat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* 测试清理 */ }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
