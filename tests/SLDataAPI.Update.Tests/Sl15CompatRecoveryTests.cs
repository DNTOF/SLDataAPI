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
        Assert.True(Sl15CompatRecovery.IsVersion15String("15"));
        Assert.True(Sl15CompatRecovery.IsVersion15String("15-beta.1"));
        Assert.False(Sl15CompatRecovery.IsVersion15String("150.0.0"));
        Assert.False(Sl15CompatRecovery.IsVersion15String("14.2.9"));
        Assert.False(Sl15CompatRecovery.IsVersion15String("14.15.0"));
        Assert.False(Sl15CompatRecovery.IsVersion15String(""));
        Assert.False(Sl15CompatRecovery.IsVersion15String(null));
    }

    [Fact]
    public void EvaluateIsIncompatible15Runtime_InjectedAssemblyNamesAndVersioning()
    {
        // 1) Northwood.SCPSL / DigitalDust 直接命中（忽略大小写），不调用反射回调
        int versioningReadCount = 0;
        Assert.True(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "mscorlib", "northwood.scpsl", "Northwood.Versioning" },
            readVersioningVersion: () => { versioningReadCount++; return "14.2.9"; }));
        Assert.Equal(0, versioningReadCount);

        Assert.True(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "LabApi", "DIGITALDUST" },
            readVersioningVersion: () => { versioningReadCount++; return null; }));
        Assert.Equal(0, versioningReadCount);

        // 2) 仅 Northwood.Versioning 存在时，按反射读取的游戏版本是否以 15 开头判定
        Assert.True(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "mscorlib", "Northwood.Versioning" },
            readVersioningVersion: () => { versioningReadCount++; return "15.0.0-beta.2"; }));
        Assert.Equal(1, versioningReadCount);

        Assert.False(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "mscorlib", "northwood.versioning" },
            readVersioningVersion: () => "14.2.9"));

        Assert.False(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "mscorlib", "Northwood.Versioning" },
            readVersioningVersion: () => throw new InvalidOperationException("reflection unavailable")));

        // 3) 14.2.x 程序集列表：返回 false 且不触发 versioning 回调
        int called14 = 0;
        Assert.False(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "mscorlib", "Assembly-CSharp", "Assembly-CSharp-firstpass", "LabApi", "Mirror" },
            readVersioningVersion: () => { called14++; return "15.0.0"; }));
        Assert.Equal(0, called14);

        // 4) 空列表 / 兜底版本读取
        Assert.False(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(null));
        Assert.True(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "mscorlib" },
            readFallbackVersion: () => "15.0.0"));
        Assert.False(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            new[] { "mscorlib" },
            readFallbackVersion: () => throw new Exception("ignore")));

        // 5) 当前测试进程非 15.0 运行时：带缓存探测稳定返回 false 且绝不抛异常
        Assert.False(Sl15CompatRecovery.IsIncompatible15Runtime());
        Assert.False(Sl15CompatRecovery.IsIncompatible15Runtime());
        Assert.False(Sl15CompatRecovery.Is15Runtime());
    }

    [Fact]
    public async Task CtorDecisionHelper_NoOpOn14_AndSingleFlightWithWarnOn15()
    {
        // 1) 14.2.x：完全无操作（不改标志、不打日志、不触发回调）
        int flag14 = 0;
        var logs14 = new List<string>();
        int starts14 = 0;
        Assert.False(Sl15CompatRecovery.TryRunCtorCompatDecision(
            isIncompatible15Runtime: false,
            ref flag14,
            new Version(2, 6, 4),
            logs14.Add,
            () => starts14++));
        Assert.Equal(0, flag14);
        Assert.Empty(logs14);
        Assert.Equal(0, starts14);

        // 2) 15.0：首次命中先输出 [SLDataAPI] 告警再启动后台；二次调用（如 LoadConfigs 兜底）静默跳过
        int flag15 = 0;
        var events = new List<string>();
        var warns = new List<string>();
        bool first = Sl15CompatRecovery.TryRunCtorCompatDecision(
            isIncompatible15Runtime: true,
            ref flag15,
            new Version(2, 6, 4),
            msg => { warns.Add(msg); events.Add("warn"); },
            () => events.Add("start"));
        bool second = Sl15CompatRecovery.TryRunCtorCompatDecision(
            isIncompatible15Runtime: true,
            ref flag15,
            new Version(2, 6, 4),
            msg => { warns.Add(msg); events.Add("warn"); },
            () => events.Add("start"));

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1, flag15);
        Assert.Equal(new[] { "warn", "start" }, events);
        Assert.Single(warns);
        Assert.DoesNotContain("[SLDataAPI]", warns[0]);
        Assert.Contains("15.0", warns[0]);
        Assert.Contains("GitHub", warns[0]);

        // 3) 多线程并发竞争（模拟 ctor / LoadConfigs / Enable 竞态）：严格单次触发
        int concurrentFlag = 0;
        int concurrentStarts = 0;
        int concurrentLogs = 0;
        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => Sl15CompatRecovery.TryRunCtorCompatDecision(
                isIncompatible15Runtime: true,
                ref concurrentFlag,
                new Version(2, 6, 4),
                _ => Interlocked.Increment(ref concurrentLogs),
                () => Interlocked.Increment(ref concurrentStarts))))
            .ToArray();
        bool[] results = await Task.WhenAll(tasks);
        Assert.Equal(1, results.Count(r => r));
        Assert.Equal(1, concurrentLogs);
        Assert.Equal(1, concurrentStarts);

        // 4) 日志与启动回调抛异常也不得向外传播（构造函数绝不抛出）
        int errFlag = 0;
        Assert.True(Sl15CompatRecovery.TryRunCtorCompatDecision(
            isIncompatible15Runtime: true,
            ref errFlag,
            new Version(2, 6, 4),
            _ => throw new InvalidOperationException("logger not ready"),
            () => throw new InvalidOperationException("threadpool failure")));

        // 5) 非 15.0 测试环境下调用 TryTriggerEarlyRecovery：近空操作、不调用路径提供者、不输出日志
        var earlyLogs = new List<string>();
        int providerCalls = 0;
        Assert.False(Sl15CompatRecovery.TryTriggerEarlyRecovery(
            new Version(2, 6, 4),
            () => { providerCalls++; return "/should/not/be/called"; },
            earlyLogs.Add,
            earlyLogs.Add));
        Assert.Equal(0, providerCalls);
        Assert.Empty(earlyLogs);
    }

    [Fact]
    public void ResolveSelfPath_FallbackOrder_CodeBaseDecoding_AndHostAssemblyGuard()
    {
        const string primary = "/plugins/global/SLDataAPI.dll";
        const string lazy = "/plugins/7777/SLDataAPI.dll";
        const string location = "/fallback/SLDataAPI.dll";
        const string codeBaseUri = "file:///opt/my%20server/%E6%8F%92%E4%BB%B6/SLDataAPI.dll";
        const string codeBaseDecoded = "/opt/my server/插件/SLDataAPI.dll";
        const string hashCodeBaseUri = "file:///opt/srv#1/SLDataAPI.dll";
        const string hashCodeBaseDecoded = "/opt/srv#1/SLDataAPI.dll";
        const string hostLabApiUri = "file:///opt/scpsl/Managed/LabApi.dll";
        const string hostLabApiDecoded = "/opt/scpsl/Managed/LabApi.dll";
        const string renamedCodeBaseUri = "file:///opt/plugins/SLDataAPI-264.dll";
        const string renamedDecoded = "/opt/plugins/SLDataAPI-264.dll";

        // URI 解码（含 %20 空格、UTF-8 中文、# 片段与非法非 file URI）
        Assert.Equal(codeBaseDecoded, Sl15CompatRecovery.TryDecodeCodeBasePath(codeBaseUri));
        // 含 # 的路径由目录 + 文件名重新拼接，Windows 上分隔符为 \，统一成 / 再比较，保证本地 Windows 与 CI Linux 结果一致
        Assert.Equal(hashCodeBaseDecoded, Sl15CompatRecovery.TryDecodeCodeBasePath(hashCodeBaseUri)?.Replace('\\', '/'));
        Assert.Null(Sl15CompatRecovery.TryDecodeCodeBasePath("https://example.com/SLDataAPI.dll"));
        Assert.Null(Sl15CompatRecovery.TryDecodeCodeBasePath(""));
        Assert.Null(Sl15CompatRecovery.TryDecodeCodeBasePath(null));

        // 优先级 1：primaryPath 存在时直接命中
        var existing = new HashSet<string>(StringComparer.Ordinal)
        {
            primary, lazy, location, codeBaseDecoded, hostLabApiDecoded, renamedDecoded
        };
        Assert.Equal(primary, Sl15CompatRecovery.ResolveSelfPath(
            primary, lazy, location, codeBaseUri, existing.Contains, expectedAssemblyName: "SLDataAPI"));

        // 优先级 2：primary 为空（构造时尚未赋值）时使用 lazyProviderPath
        Assert.Equal(lazy, Sl15CompatRecovery.ResolveSelfPath(
            null, lazy, location, codeBaseUri, existing.Contains, expectedAssemblyName: "SLDataAPI"));

        // 优先级 3：FilePath 均缺失时回退 Assembly.Location
        Assert.Equal(location, Sl15CompatRecovery.ResolveSelfPath(
            "", "", location, codeBaseUri, existing.Contains, expectedAssemblyName: "SLDataAPI"));

        // 优先级 4：字节加载导致 Location 为空时回退 URI 解码后的 CodeBase
        Assert.Equal(codeBaseDecoded, Sl15CompatRecovery.ResolveSelfPath(
            null, null, "", codeBaseUri, existing.Contains, expectedAssemblyName: "SLDataAPI"));

        // 安全防线：字节加载时 CodeBase 可能指向调用方 LabApi.dll / mscorlib.dll，必须拒绝覆盖宿主程序集
        Assert.Null(Sl15CompatRecovery.ResolveSelfPath(
            null, null, "", hostLabApiUri, existing.Contains,
            expectedAssemblyName: "SLDataAPI",
            readAssemblyName: _ => "LabApi"));

        // 磁盘文件名被改名但程序集名仍为 SLDataAPI 时允许回退命中
        Assert.Equal(renamedDecoded, Sl15CompatRecovery.ResolveSelfPath(
            null, null, "", renamedCodeBaseUri, existing.Contains,
            expectedAssemblyName: "SLDataAPI",
            readAssemblyName: p => p == renamedDecoded ? "SLDataAPI" : "Other"));

        // 全部路径均不存在 -> null
        Assert.Null(Sl15CompatRecovery.ResolveSelfPath(
            primary, lazy, location, codeBaseUri, _ => false, expectedAssemblyName: "SLDataAPI"));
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

        // 15.0 原生构建运行在 15.0 上：绝不误触发“旧版不兼容 15.0”恢复
        Assert.False(Sl15CompatRecovery.ShouldTriggerRecovery(genericMissing, is15Runtime: true, isCurrentBuildFor15: true));
        Assert.False(Sl15CompatRecovery.ShouldTriggerRecovery(missingAc, is15Runtime: true, isCurrentBuildFor15: true));
        Assert.True(Sl15CompatRecovery.ShouldTriggerRecovery(genericMissing, is15Runtime: true, isCurrentBuildFor15: false));
    }

    [Fact]
    public void EvaluateIsIncompatible15Runtime_Native15BuildOn15Host_ReturnsFalse()
    {
        // 1) 15.0 原生构建（引用 Northwood.SCPSL 或 DigitalDust）在 15.0 宿主上应视为兼容（返回 false，不误触发下载）
        Assert.True(Sl15CompatRecovery.IsBuildTargeting15(new[] { "mscorlib", "Northwood.SCPSL", "LabApi" }));
        Assert.True(Sl15CompatRecovery.IsBuildTargeting15(new[] { "mscorlib", "digitaldust" }));
        Assert.False(Sl15CompatRecovery.IsBuildTargeting15(new[] { "mscorlib", "Assembly-CSharp", "Assembly-CSharp-firstpass", "LabApi" }));
        Assert.False(Sl15CompatRecovery.IsBuildTargeting15(null));

        int callbackCount = 0;
        Assert.False(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            assemblyNames: new[] { "mscorlib", "Northwood.SCPSL", "Northwood.Versioning", "DigitalDust", "LabApi" },
            readVersioningVersion: () => { callbackCount++; return "15.0.0-public-beta-early-750ba439"; },
            readFallbackVersion: () => { callbackCount++; return "15.0.0"; },
            pluginReferencedAssemblies: new[] { "mscorlib", "Northwood.SCPSL", "Northwood.Versioning", "DigitalDust", "LabApi" }));
        Assert.Equal(0, callbackCount);

        // 2) 14.x 构建（仅引用 Assembly-CSharp）落在 15.0 宿主上仍判定为不兼容（true）
        Assert.True(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            assemblyNames: new[] { "mscorlib", "Northwood.SCPSL", "Northwood.Versioning", "LabApi" },
            pluginReferencedAssemblies: new[] { "mscorlib", "Assembly-CSharp", "Assembly-CSharp-firstpass", "LabApi" }));

        // 3) 真实 15.0 版本字符串 15.0.0-public-beta-early-750ba439 通过 Northwood.Versioning 探测命中
        Assert.True(Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            assemblyNames: new[] { "mscorlib", "Northwood.Versioning" },
            readVersioningVersion: () => "15.0.0-public-beta-early-750ba439",
            pluginReferencedAssemblies: new[] { "Assembly-CSharp" }));

        // 4) 当前测试程序集未引用 15.0 游戏程序集
        Assert.False(Sl15CompatRecovery.IsCurrentBuildTargeting15());
    }

    [Theory]
    // (宿主是否 15.0, 构建是否 15.0, 预期 IsIncompatible15Runtime, 通用缺成员异常是否触发恢复, 常规更新首选资产, 恢复通道选资产)
    [InlineData(false, false, false, false, "SLDataAPI.dll", "SLDataAPI.dll")]
    [InlineData(true, false, true, true, "SLDataAPI-15.dll", "SLDataAPI-15.dll")]
    [InlineData(true, true, false, false, "SLDataAPI-15.dll", "SLDataAPI-15.dll")]
    [InlineData(false, true, false, false, "SLDataAPI.dll", "SLDataAPI.dll")]
    public void FourQuadrantMatrix_HostByBuild_CompatRecoveryAndUpdaterDecision(
        bool hostIs15,
        bool buildIs15,
        bool expectedIncompatible15,
        bool expectedGenericRecovery,
        string expectedUpdaterAsset,
        string expectedRecoveryAsset)
    {
        string[] hostAssemblies = hostIs15
            ? new[] { "mscorlib", "Northwood.SCPSL", "Northwood.Versioning", "DigitalDust", "LabApi" }
            : new[] { "mscorlib", "Assembly-CSharp", "Assembly-CSharp-firstpass", "LabApi", "Mirror" };
        string[] buildReferences = buildIs15
            ? new[] { "mscorlib", "Northwood.SCPSL", "Northwood.Versioning", "DigitalDust", "LabApi" }
            : new[] { "mscorlib", "Assembly-CSharp", "Assembly-CSharp-firstpass", "LabApi", "Mirror" };

        // 1) 宿主识别与构建识别相互独立
        bool detectedHost15 = Sl15CompatRecovery.EvaluateIs15Runtime(hostAssemblies);
        bool detectedBuild15 = Sl15CompatRecovery.IsBuildTargeting15(buildReferences);
        bool incompatible15 = Sl15CompatRecovery.EvaluateIsIncompatible15Runtime(
            hostAssemblies,
            pluginReferencedAssemblies: buildReferences);

        Assert.Equal(hostIs15, detectedHost15);
        Assert.Equal(buildIs15, detectedBuild15);
        Assert.Equal(expectedIncompatible15, incompatible15);

        // 2) 异常恢复触发门控（通用加载失败 / 业务异常 / 提及 Assembly-CSharp）
        var genericMissing = new MissingMethodException("SomeType", "SomeMethod");
        var legacyMention = new TypeLoadException("Could not load type from Assembly-CSharp");
        var nonCompat = new InvalidOperationException("Assembly-CSharp logic error");

        Assert.Equal(expectedGenericRecovery,
            Sl15CompatRecovery.ShouldTriggerRecovery(genericMissing, detectedHost15, detectedBuild15));
        Assert.Equal(!buildIs15,
            Sl15CompatRecovery.ShouldTriggerRecovery(legacyMention, detectedHost15, detectedBuild15));
        Assert.False(Sl15CompatRecovery.ShouldTriggerRecovery(nonCompat, detectedHost15, detectedBuild15));

        // 3) 常规 UpdateChecker 在双资产正式版下始终按宿主运行时（detectedHost15）挑选资产
        var dualRelease = MakeRelease(
            "v2.6.5",
            prerelease: false,
            draft: false,
            assets: new[]
            {
                ("SLDataAPI.dll", "https://example.test/v2.6.5/SLDataAPI.dll"),
                ("SLDataAPI-15.dll", "https://example.test/v2.6.5/SLDataAPI-15.dll"),
            });

        string? updaterUrl = UpdateCheckLogic.TrySelectReleaseAssetUrl(
            dualRelease,
            "SLDataAPI.dll",
            preferSl15Asset: detectedHost15,
            out string pickedUpdaterAsset);
        Assert.NotNull(updaterUrl);
        Assert.Equal(expectedUpdaterAsset, pickedUpdaterAsset);

        // 4) 兼容恢复候选选择同样严格跟随宿主运行时（14.x 宿主绝不选 SLDataAPI-15.dll）
        var recoveryPick = Sl15CompatRecovery.SelectRecoveryCandidate(
            dualRelease,
            null,
            new Version(2, 6, 4),
            is15: detectedHost15);
        Assert.NotNull(recoveryPick);
        Assert.Equal(expectedRecoveryAsset, recoveryPick!.AssetName);
        Assert.Equal(hostIs15, recoveryPick.IsSl15Asset);

        // 5) 2.6.5-preview 预发布构建看到同号正式版 v2.6.5 触发升级，看到预发布 v2.6.5-preview 跳过
        bool is265Pre = UpdateCheckLogic.IsPreReleaseInformationalVersion("2.6.5-preview");
        Assert.True(is265Pre);
        Assert.Equal(UpdateCheckOutcome.UpdateAvailable,
            UpdateCheckLogic.EvaluateLatestRelease(
                dualRelease.ToString(),
                new Version(2, 6, 5),
                out Version? remoteVer,
                out _,
                currentIsPreRelease: is265Pre));
        Assert.Equal(new Version(2, 6, 5), remoteVer);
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

        // 默认策略（allowPreRelease=false）不选预发布
        Assert.Null(Sl15CompatRecovery.SelectRecoveryCandidate(latest, list, new Version(2, 6, 4, 0), is15: true));

        // 显式开启 allowPreRelease=true 时，即使传入 4 位版本号 2.6.4.0，也能正确与 2.6.4 归一比较并选中预发布 15.0 资产
        var pick = Sl15CompatRecovery.SelectRecoveryCandidate(latest, list, new Version(2, 6, 4, 0), is15: true, allowPreRelease: true);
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

        var pick = Sl15CompatRecovery.SelectRecoveryCandidate(null, list, new Version(2, 6, 4), is15: true, allowPreRelease: true);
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
                logWarn: warns.Add,
                policy: new CompatRecoveryPolicy(autoUpdateInstall: true, allowPreRelease: true));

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
                Assert.All(warns, m => Assert.DoesNotContain("[SLDataAPI]", m));
                Assert.Contains(warns, m => m.Contains("已扫描 0 个发布") && m.Contains("offline"));
            }
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    [Fact]
    public async Task ForceCompatibilityUpdate_NoNewerOrNo15Asset_LogsScanSummaryWithPrefix()
    {
        // 1) 15.0 运行时：latest 为同版本 14.x，列表含 3 个非草稿发布与 1 个草稿，均无 SLDataAPI-15.dll
        string latestJson = MakeRelease("v2.6.4_Profundis", prerelease: false, draft: false,
            assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll") }).ToString();
        string listJson = new JArray
        {
            MakeRelease("v2.7.0-draft", prerelease: true, draft: true,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/draft/SLDataAPI-15.dll") }),
            MakeRelease("v2.6.4_Profundis", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll") }),
            MakeRelease("v2.6.4-preview_Profundis", prerelease: true, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4-pre/SLDataAPI.dll") }),
            MakeRelease("v2.6.3_Saluton", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.3/SLDataAPI.dll") }),
        }.ToString();

        using (var http = new HttpClient(new StubHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                return JsonResponse(latestJson);
            if (url == Sl15CompatRecovery.ReleasesListApiUrl)
                return JsonResponse(listJson);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        })))
        {
            var warns = new List<string>();
            var infos = new List<string>();
            var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                new Version(2, 6, 4), selfPath: null, is15: true, http, logWarn: warns.Add, logInfo: infos.Add);

            Assert.Equal(CompatUpdateOutcome.NoCompatibleRelease, outcome);
            Assert.Single(warns);
            Assert.DoesNotContain("[SLDataAPI]", warns[0]);
            Assert.Contains("GitHub 上暂无 15.0 兼容构建", warns[0]);
            Assert.Contains("没有比当前版本（v2.6.4）更新的发布", warns[0]);
            Assert.Contains("已扫描 3 个发布", warns[0]);
            Assert.Contains("最新标签：v2.6.4_Profundis", warns[0]);
        }

        // 2) 仅预发布仓库（/releases/latest 返回 404，/releases?per_page=10 返回 2 个预发布，无 15.0 资产）
        string preOnlyList = new JArray
        {
            MakeRelease("v2.6.4-preview_Profundis", prerelease: true, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/264-pre/SLDataAPI.dll") }),
            MakeRelease("v2.6.3-preview", prerelease: true, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/263-pre/SLDataAPI.dll") }),
        }.ToString();

        using (var http = new HttpClient(new StubHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (url == Sl15CompatRecovery.ReleasesListApiUrl)
                return JsonResponse(preOnlyList);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        })))
        {
            var warns = new List<string>();
            var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                new Version(2, 6, 4), selfPath: null, is15: true, http, logWarn: warns.Add);

            Assert.Equal(CompatUpdateOutcome.NoCompatibleRelease, outcome);
            Assert.Single(warns);
            Assert.DoesNotContain("[SLDataAPI]", warns[0]);
            Assert.Contains("已扫描 2 个发布", warns[0]);
            Assert.Contains("最新标签：v2.6.4-preview_Profundis", warns[0]);
        }

        // 3) 两个端点均返回 HTTP 403（限流）-> 清晰说明扫描 0 个发布及错误原因
        using (var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))))
        {
            var warns = new List<string>();
            var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                new Version(2, 6, 4), selfPath: null, is15: true, http, logWarn: warns.Add);

            Assert.Equal(CompatUpdateOutcome.NoCompatibleRelease, outcome);
            Assert.Single(warns);
            Assert.DoesNotContain("[SLDataAPI]", warns[0]);
            Assert.Contains("已扫描 0 个发布", warns[0]);
            Assert.Contains("403", warns[0]);
        }
    }

    [Fact]
    public async Task ForceCompatibilityUpdate_LazySelfPathProvider_ResolvesAfterCtorAndLogsFullOutcome()
    {
        string dir = CreateTempDir();
        try
        {
            string selfPath = Path.Combine(dir, "SLDataAPI.dll");
            byte[] payload = Encoding.UTF8.GetBytes("sl15-compat-lazy-path-test-bytes");
            File.WriteAllBytes(selfPath, payload);

            string latestJson = MakeRelease("v2.7.0", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.7.0/SLDataAPI-15.dll") }).ToString();

            // 1) 构造阶段 FilePath 尚未赋值（selfPath=null），后台延迟轮询第 3 次读到真实路径
            int calls = 0;
            using (var http = new HttpClient(new StubHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                if (url == "https://example.test/v2.7.0/SLDataAPI-15.dll")
                    return BytesResponse(payload);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            })))
            {
                var warns = new List<string>();
                var infos = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4),
                    selfPath: null,
                    is15: true,
                    http,
                    logWarn: warns.Add,
                    logInfo: infos.Add,
                    selfPathProvider: () => ++calls >= 3 ? selfPath : null,
                    allowAssemblyFallback: false);

                Assert.Equal(CompatUpdateOutcome.SkippedIdentical, outcome);
                Assert.True(calls >= 3);
                Assert.All(infos, m => Assert.DoesNotContain("[SLDataAPI]", m));
                Assert.All(warns, m => Assert.DoesNotContain("[SLDataAPI]", m));
                Assert.Contains(infos, m => m.Contains("已扫描 1 个发布") && m.Contains("v2.7.0") && m.Contains("SLDataAPI-15.dll"));
                Assert.Contains(infos, m => m.Contains("下载完成") && m.Contains("SHA-256"));
                Assert.Contains(warns, m => m.Contains("SHA-256") && m.Contains("跳过"));
            }

            // 2) 发现兼容发布但所有路径来源均不可用 -> 输出清晰告警并返回 Failed
            using (var http = new HttpClient(new StubHandler(req =>
            {
                if (req.RequestUri!.ToString() == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                return BytesResponse(payload);
            })))
            {
                var warns = new List<string>();
                var infos = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4),
                    selfPath: null,
                    is15: true,
                    http,
                    logWarn: warns.Add,
                    logInfo: infos.Add,
                    selfPathProvider: null,
                    allowAssemblyFallback: false);

                Assert.Equal(CompatUpdateOutcome.Failed, outcome);
                Assert.All(infos, m => Assert.DoesNotContain("[SLDataAPI]", m));
                Assert.All(warns, m => Assert.DoesNotContain("[SLDataAPI]", m));
                Assert.Contains(warns, m => m.Contains("找不到自身 DLL 路径") && m.Contains("v2.7.0"));
            }
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    // ──────────────────── L-5：auto_update_install 与预发布独立开关 ────────────────────

    [Fact]
    public async Task AutoUpdateInstallDisabled_OnlyWarnsAndSkipsDownloadAndInstall()
    {
        // 1) 构造/早期决策阶段：auto_update_install=false 时仅打告警，绝不触发后台任务
        int flag = 0;
        var ctorWarns = new List<string>();
        int bgStarts = 0;
        bool handled = Sl15CompatRecovery.TryRunCtorCompatDecision(
            isIncompatible15Runtime: true,
            ref flag,
            new Version(2, 6, 5),
            new CompatRecoveryPolicy(autoUpdateInstall: false, allowPreRelease: true),
            ctorWarns.Add,
            () => bgStarts++);

        Assert.True(handled);
        Assert.Equal(0, bgStarts);
        Assert.Single(ctorWarns);
        Assert.Contains("auto_update_install=false", ctorWarns[0]);
        Assert.Contains("不自动安装", ctorWarns[0]);

        // 2) 异步执行入口同样遵守 auto_update_install=false：零 HTTP 请求、不触碰磁盘、返回 SkippedInstallDisabled
        int httpCalls = 0;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            httpCalls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var asyncWarns = new List<string>();
        var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
            new Version(2, 6, 5),
            selfPath: "/does/not/matter/SLDataAPI.dll",
            is15: true,
            http,
            logWarn: asyncWarns.Add,
            policy: new CompatRecoveryPolicy(autoUpdateInstall: false, allowPreRelease: true));

        Assert.Equal(CompatUpdateOutcome.SkippedInstallDisabled, outcome);
        Assert.Equal(0, httpCalls);
        Assert.Single(asyncWarns);
        Assert.Contains("auto_update_install=false", asyncWarns[0]);
    }

    [Fact]
    public async Task DefaultPolicy_InstallsStableOnly_AndSkipsPrereleaseUnlessExplicitlyEnabled()
    {
        string dir = CreateTempDir();
        try
        {
            string selfPath = Path.Combine(dir, "SLDataAPI.dll");
            byte[] payload = Encoding.UTF8.GetBytes("compat-policy-payload");
            File.WriteAllBytes(selfPath, payload);

            string latestJson = MakeRelease("v2.6.4_Profundis", prerelease: false, draft: false,
                assets: new[] { ("SLDataAPI.dll", "https://example.test/v2.6.4/SLDataAPI.dll") }).ToString();
            string listWithPreOnly = new JArray
            {
                MakeRelease("v2.6.5-preview_SL15", prerelease: true, draft: false,
                    assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.6.5-pre/SLDataAPI-15.dll") }),
            }.ToString();

            // 1) 默认策略（auto_update_install=true, allowPreRelease=false）：跳过预发布 15.0 资产，不发起下载
            int downloadCalls = 0;
            using (var http = new HttpClient(new StubHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url == Sl15CompatRecovery.LatestReleaseApiUrl)
                    return JsonResponse(latestJson);
                if (url == Sl15CompatRecovery.ReleasesListApiUrl)
                    return JsonResponse(listWithPreOnly);
                downloadCalls++;
                return BytesResponse(payload);
            })))
            {
                var warns = new List<string>();
                var outcome = await Sl15CompatRecovery.RunCompatibilityUpdateForTestAsync(
                    new Version(2, 6, 4),
                    selfPath,
                    is15: true,
                    http,
                    logWarn: warns.Add,
                    policy: CompatRecoveryPolicy.Default);

                Assert.Equal(CompatUpdateOutcome.NoCompatibleRelease, outcome);
                Assert.Equal(0, downloadCalls);
                Assert.Contains(warns, w => w.Contains("auto_update_compat_allow_prerelease"));
            }

            // 2) 若列表中存在正式版 15.0 资产，默认策略（allowPreRelease=false）正常选中正式版
            var mixedList = new JArray
            {
                MakeRelease("v2.7.0-preview", prerelease: true, draft: false,
                    assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.7.0-pre/SLDataAPI-15.dll") }),
                MakeRelease("v2.6.6", prerelease: false, draft: false,
                    assets: new[] { ("SLDataAPI-15.dll", "https://example.test/v2.6.6/SLDataAPI-15.dll") }),
            };
            var stablePick = Sl15CompatRecovery.SelectRecoveryCandidate(null, mixedList, new Version(2, 6, 4), is15: true);
            Assert.NotNull(stablePick);
            Assert.Equal("v2.6.6", stablePick!.TagName);
            Assert.False(stablePick.IsPreRelease);

            // 3) 显式开启 allowPreRelease=true 后才允许选中预发布 v2.7.0-preview
            var prePick = Sl15CompatRecovery.SelectRecoveryCandidate(null, mixedList, new Version(2, 6, 4), is15: true, allowPreRelease: true);
            Assert.NotNull(prePick);
            Assert.Equal("v2.7.0-preview", prePick!.TagName);
            Assert.True(prePick.IsPreRelease);
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    [Fact]
    public void ConfigYamlAndResolveRecoveryPolicy_ParsesKeysAndRespectsPrecedence()
    {
        // 解析含注释与引号的 YAML 配置
        string yaml = @"
# SLDataAPI config
auto_update_install: false # 管理员禁用自动安装
auto_update_compat_allow_prerelease: 'true'
nested:
  auto_update_install: true
";
        Assert.True(Sl15CompatRecovery.TryReadPolicyFromConfigYaml(yaml, out CompatRecoveryPolicy parsed));
        Assert.False(parsed.AutoUpdateInstall);
        Assert.True(parsed.AllowPreRelease);

        // 缺失键保持安全默认值（install=true, allowPre=false）
        Assert.False(Sl15CompatRecovery.TryReadPolicyFromConfigYaml("debug: true\n", out CompatRecoveryPolicy defaults));
        Assert.True(defaults.AutoUpdateInstall);
        Assert.False(defaults.AllowPreRelease);

        // 优先级：已加载 Config > 磁盘 config.yml > 默认策略
        var liveCfg = new Config { AutoUpdateInstall = false, AutoUpdateCompatAllowPrerelease = false };
        var fromLive = Sl15CompatRecovery.ResolveRecoveryPolicy(
            configProvider: () => liveCfg,
            configPathProvider: () => "/cfg/config.yml",
            readFileText: _ => "auto_update_install: true\nauto_update_compat_allow_prerelease: true\n");
        Assert.False(fromLive.AutoUpdateInstall);
        Assert.False(fromLive.AllowPreRelease);

        var fromDisk = Sl15CompatRecovery.ResolveRecoveryPolicy(
            configProvider: () => null,
            configPathProvider: () => "/cfg/config.yml",
            readFileText: _ => "auto_update_install: false\nauto_update_compat_allow_prerelease: false\n");
        Assert.False(fromDisk.AutoUpdateInstall);
        Assert.False(fromDisk.AllowPreRelease);

        var fallback = Sl15CompatRecovery.ResolveRecoveryPolicy(
            configProvider: () => null,
            configPathProvider: () => null);
        Assert.Equal(CompatRecoveryPolicy.Default, fallback);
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
