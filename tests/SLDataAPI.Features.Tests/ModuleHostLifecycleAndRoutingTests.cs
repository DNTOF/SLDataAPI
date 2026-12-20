// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using LabApi.Features.Wrappers;
using Newtonsoft.Json.Linq;
using SLDataAPI.Modules;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ModuleHostLifecycleAndRoutingTests : IDisposable
{
    public ModuleHostLifecycleAndRoutingTests()
    {
        Localization.SetLanguage("zh-CN");
        SLDataApiModuleHost.ShutdownAll();
        Log.Clear();
    }

    public void Dispose()
    {
        SLDataApiModuleHost.ShutdownAll();
        SLDataAPI.Integrations.PluginEndpointRegistry.ResetStubOverrides();
        MainThreadExecutor.NextErrorFactory = null;
        Localization.SetLanguage("zh-CN");
        Log.Clear();
    }

    private sealed class StubDangerModule : SLDataApiModuleBase, IDangerZoneModule
    {
        public override string Id { get; }
        public override string Name => "Stub DangerZone";
        public bool ThrowOnInit { get; set; }
        public bool ThrowOnShutdown { get; set; }
        public int InitCount { get; private set; }
        public int ShutdownCount { get; private set; }
        public Action<string>? OnShutdownCallback { get; set; }
        public Action? OnInitCallback { get; set; }

        public StubDangerModule(string id = "stub.dangerzone") => Id = id;

        public override void Initialize(SLDataApiModuleContext context)
        {
            InitCount++;
            OnInitCallback?.Invoke();
            if (ThrowOnInit) throw new InvalidOperationException("init failed");
        }

        public override void Shutdown()
        {
            ShutdownCount++;
            OnShutdownCallback?.Invoke(Id);
            if (ThrowOnShutdown) throw new InvalidOperationException("shutdown failed");
        }

        public bool TryHandleControl(string path, string body, string? actor, string? remoteAddress, bool isTls, out (int status, string json) result)
        {
            result = (200, "{\"success\":true}");
            return true;
        }

        public bool TryHandleHttpUpgrade(TcpClient client, Stream stream, string method, string path, string query, Dictionary<string, string> headers, string remoteIp, Config config, bool isTls) => false;
        public DangerGateResult EvaluateGate(string path, Config? config, bool authenticated, bool isNativeTls, bool isRoot) => DangerGateResult.Allow();
        public bool IsLargeBodyDangerPath(string? path) => false;
        public int ClampMaxBodyBytes(long configuredBytes) => DangerLimits.ClampBodyBytes(configuredBytes);
        public void DisconnectTerminalByIp(string? remoteIp, string reason) { }
        public void RecordAudit(string? actor, string? remoteIp, string path, string body, bool success, int status, string message) { }
        public void RecordGateDenial(DangerGateResult gate, string? actor, string? remoteIp, string path, string body) { }
        public void TryProbeAuditRecoveryIfActive() { }
        public DangerAuditHealthSnapshot GetAuditHealthSnapshot() => DangerAuditHealthSnapshot.Healthy;
        public string GetTerminalAuditLogPath(Config? config, string configDir) => "";
        public string GetDangerAuditLogPath(Config? config, string configDir) => "";
        public string GetDangerUploadIndexPath(string configDir) => "";
        public string GetPluginStagingDir(string configDir) => "";
        public DangerZoneBannerInfo GetBannerInfo(Config? config) => new();
    }

    private sealed class StubReplayModule : SLDataApiModuleBase, IReplayModule
    {
        public override string Id { get; }
        public override string Name => "Stub Replay";
        public bool ThrowOnInit { get; set; }
        public bool ThrowOnHooks { get; set; }
        public int InitCount { get; private set; }
        public int ShutdownCount { get; private set; }
        public int RoundEndedCount { get; private set; }
        public int WaitingCount { get; private set; }
        public Action<string>? OnShutdownCallback { get; set; }

        public StubReplayModule(string id = "stub.replay") => Id = id;

        public override void Initialize(SLDataApiModuleContext context)
        {
            InitCount++;
            if (ThrowOnInit) throw new InvalidOperationException("replay init failed");
        }

        public override void OnConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir)
        {
            if (ThrowOnHooks) throw new InvalidOperationException("reload boom");
        }

        public override void Shutdown()
        {
            ShutdownCount++;
            OnShutdownCallback?.Invoke(Id);
        }

        public string EffectiveDir => "";
        public int ClampMaxRounds(int maxRounds) => maxRounds;
        public long ClampMaxFrameBytes(long maxFrameBytes) => maxFrameBytes;
        public bool TryHandleControl(string path, string body, string? actor, string? remoteAddress, bool isTls, out (int status, string json) result) { result = default; return false; }
        public bool TryHandleHttpStream(Stream stream, string method, string path, string query, Dictionary<string, string> headers, string remoteIp, Config config, bool isTls) => false;
        public void OnWaitingForPlayers() { WaitingCount++; if (ThrowOnHooks) throw new InvalidOperationException("waiting boom"); }
        public void OnRoundStarted() { if (ThrowOnHooks) throw new InvalidOperationException("started boom"); }
        public void OnRoundEnded() { RoundEndedCount++; if (ThrowOnHooks) throw new InvalidOperationException("ended boom"); }
    }

    private sealed class StubWebDavModule : SLDataApiModuleBase, IWebDavModule
    {
        public override string Id { get; }
        public override string Name => "Stub WebDav";
        public bool EnabledFlag { get; set; } = true;
        public bool ThrowOnEnqueue { get; set; }
        public int ShutdownCount { get; private set; }
        public List<string> EnqueuedPaths { get; } = new();
        public Action<string>? OnShutdownCallback { get; set; }

        public StubWebDavModule(string id = "stub.webdav") => Id = id;

        public bool IsEnabled => EnabledFlag;

        public void Enqueue(string filePath)
        {
            if (ThrowOnEnqueue) throw new InvalidOperationException("enqueue boom");
            EnqueuedPaths.Add(filePath);
        }

        public override void Shutdown()
        {
            ShutdownCount++;
            OnShutdownCallback?.Invoke(Id);
        }
    }

    private sealed class StubMapModule : SLDataApiModuleBase, IMapModule
    {
        public override string Id { get; }
        public override string Name => "Stub Map";
        public int InitCount { get; private set; }
        public int ShutdownCount { get; private set; }
        public int ConfigReloadCount { get; private set; }
        public bool ThrowOnInit { get; set; }
        public Action<string>? OnShutdownCallback { get; set; }

        public StubMapModule(string id = "stub.map") => Id = id;

        public override void Initialize(SLDataApiModuleContext context)
        {
            InitCount++;
            if (ThrowOnInit) throw new InvalidOperationException("map init boom");
        }

        public override void OnConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir) => ConfigReloadCount++;
        public override void Shutdown() { ShutdownCount++; OnShutdownCallback?.Invoke(Id); }
        public bool TryHandleControl(string path, string body, string? actor, string? remoteAddress, bool isTls, out (int status, string json) result) { result = default; return false; }
        public object? GetLayout() => null;
        public int ReadSeed() => 0;
        public List<Dictionary<string, object?>> ExportRooms() => new();
        public void OnWaitingForPlayers() { }
        public void OnRoundStarted() { }
        public void Clear() { }
    }

    private sealed class StubDisplayKitModule : SLDataApiModuleBase, IDisplayKitModule
    {
        public override string Id { get; }
        public override string Name => "Stub DisplayKit";
        public int WaitingCount { get; private set; }
        public int LeftCount { get; private set; }
        public int ShutdownCount { get; private set; }
        public bool ThrowOnWaiting { get; set; }
        public Action<string>? OnShutdownCallback { get; set; }

        public StubDisplayKitModule(string id = "stub.displaykit") => Id = id;

        public bool TryHandleControl(string path, string body, string? actor, string? remoteAddress, bool isTls, out (int status, string json) result)
        {
            if (string.Equals(path, "/control/admin/display", StringComparison.OrdinalIgnoreCase))
            {
                result = (200, "{\"success\":true}");
                return true;
            }
            result = default;
            return false;
        }

        public object? GetCompactStatus() => new { available = true, managed_count = 0 };
        public void OnWaitingForPlayers() { WaitingCount++; if (ThrowOnWaiting) throw new InvalidOperationException("dk waiting boom"); }
        public void OnPlayerLeft(Player player) => LeftCount++;
        public override void Shutdown() { ShutdownCount++; OnShutdownCallback?.Invoke(Id); }
    }

    [Fact]
    public void Register_WhenInitializeThrows_RollsBackAndIsolatesBrokenModule()
    {
        var ctx = new SLDataApiModuleContext(new Config(), "", "2.6.5-preview");
        SLDataApiModuleHost.DiscoverAndInitialize(ctx);

        var broken = new StubDangerModule("broken.danger") { ThrowOnInit = true };
        Assert.False(SLDataApiModuleHost.Register(broken));
        Assert.Equal(1, broken.InitCount);
        Assert.Equal(1, broken.ShutdownCount);

        // 故障模块必须被彻底隔离，不留在注册表与能力槽位中
        Assert.Null(SLDataApiModuleHost.DangerZone);
        Assert.DoesNotContain("broken.danger", SLDataApiModuleHost.GetLoadedModuleIds());

        // 路由门控仍 fail-closed 返回 503 module_not_loaded
        var gate = SLDataApiModuleHost.EvaluateDangerGate(
            "/control/danger/files/list",
            new Config { DangerZoneEnabled = true, DangerFilesEnabled = true },
            authenticated: true,
            isNativeTls: true,
            isRoot: true);
        Assert.False(gate.Allowed);
        Assert.Equal(503, gate.Status);
        Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, gate.Code);

        // 同 ID 后续可重新注册健康模块
        var healthy = new StubDangerModule("broken.danger");
        Assert.True(SLDataApiModuleHost.Register(healthy));
        Assert.Same(healthy, SLDataApiModuleHost.DangerZone);
    }

    [Fact]
    public void DiscoverAndInitialize_InitializesPreRegisteredModules_AndIsolatesFaultyPreRegistered()
    {
        var healthyMap = new StubMapModule("pre.map");
        var faultyMap = new StubMapModule("pre.faulty.map") { ThrowOnInit = true };
        Assert.True(SLDataApiModuleHost.Register(healthyMap));
        Assert.True(SLDataApiModuleHost.Register(faultyMap));
        Assert.Equal(0, healthyMap.InitCount);
        Assert.Equal(0, faultyMap.InitCount);

        var ctx = new SLDataApiModuleContext(new Config(), "", "2.6.5-preview");
        SLDataApiModuleHost.DiscoverAndInitialize(ctx);

        Assert.Equal(1, healthyMap.InitCount);
        Assert.Equal(1, faultyMap.InitCount);
        Assert.Equal(1, faultyMap.ShutdownCount);

        // 故障预注册模块被剔除后，健康模块恢复接管能力槽位
        Assert.Same(healthyMap, SLDataApiModuleHost.Map);
        Assert.Contains("pre.map", SLDataApiModuleHost.GetLoadedModuleIds());
        Assert.DoesNotContain("pre.faulty.map", SLDataApiModuleHost.GetLoadedModuleIds());

        // 再次调用 DiscoverAndInitialize 不重复初始化已初始化模块
        SLDataApiModuleHost.DiscoverAndInitialize(ctx);
        Assert.Equal(1, healthyMap.InitCount);
    }

    [Fact]
    public void Register_NullOrBlankId_RejectedSafely()
    {
        Assert.False(SLDataApiModuleHost.Register(null!));
        Assert.False(SLDataApiModuleHost.Register(new StubMapModule("")));
        Assert.False(SLDataApiModuleHost.Register(new StubMapModule("   ")));
        Assert.False(SLDataApiModuleHost.Unregister(""));
        Assert.False(SLDataApiModuleHost.Unregister("   "));
        Assert.False(SLDataApiModuleHost.Unregister("nonexistent"));
    }

    [Fact]
    public void ShutdownAll_StopsBusinessAndReplayFirst_ThenWebDav_ThenDangerZoneLast()
    {
        var order = new List<string>();
        // 故意先注册 DangerZone，再注册 WebDav，最后注册 Replay 与 Map，验证与注册顺序无关
        var dz = new StubDangerModule("mod.danger") { OnShutdownCallback = id => order.Add(id) };
        var wd = new StubWebDavModule("mod.webdav") { OnShutdownCallback = id => order.Add(id) };
        var rp = new StubReplayModule("mod.replay") { OnShutdownCallback = id => order.Add(id) };
        var mp = new StubMapModule("mod.map") { OnShutdownCallback = id => order.Add(id) };
        var dk = new StubDisplayKitModule("mod.displaykit") { OnShutdownCallback = id => order.Add(id) };

        Assert.True(SLDataApiModuleHost.Register(dz));
        Assert.True(SLDataApiModuleHost.Register(wd));
        Assert.True(SLDataApiModuleHost.Register(rp));
        Assert.True(SLDataApiModuleHost.Register(mp));
        Assert.True(SLDataApiModuleHost.Register(dk));

        SLDataApiModuleHost.ShutdownAll();

        Assert.Equal(5, order.Count);
        int webdavIdx = order.IndexOf("mod.webdav");
        int dangerIdx = order.IndexOf("mod.danger");
        int replayIdx = order.IndexOf("mod.replay");
        int mapIdx = order.IndexOf("mod.map");
        int dkIdx = order.IndexOf("mod.displaykit");

        Assert.True(replayIdx < webdavIdx, "Replay should shut down before WebDav");
        Assert.True(mapIdx < webdavIdx, "Map should shut down before WebDav");
        Assert.True(dkIdx < webdavIdx, "DisplayKit should shut down before WebDav");
        Assert.True(webdavIdx < dangerIdx, "WebDav should shut down before DangerZone audit");
        Assert.Equal(4, dangerIdx);
    }

    [Fact]
    public void Unregister_WhenMultipleModulesShareCapability_FallsBackToRemainingModule()
    {
        var map1 = new StubMapModule("map.first");
        var map2 = new StubMapModule("map.second");
        Assert.True(SLDataApiModuleHost.Register(map1));
        Assert.True(SLDataApiModuleHost.Register(map2));
        Assert.Same(map2, SLDataApiModuleHost.Map);

        Assert.True(SLDataApiModuleHost.Unregister("map.second"));
        Assert.Same(map1, SLDataApiModuleHost.Map);
        Assert.True(SLDataApiModuleHost.Unregister("map.first"));
        Assert.Null(SLDataApiModuleHost.Map);
    }

    [Fact]
    public void LifecycleHooks_IsolateExceptionsAcrossAllModules()
    {
        var dk = new StubDisplayKitModule("dk") { ThrowOnWaiting = true };
        var rp = new StubReplayModule("rp") { ThrowOnHooks = true };
        var mp = new StubMapModule("mp");
        var wd = new StubWebDavModule("wd") { ThrowOnEnqueue = true };
        var dz = new StubDangerModule("dz") { ThrowOnShutdown = true };

        Assert.True(SLDataApiModuleHost.Register(dk));
        Assert.True(SLDataApiModuleHost.Register(rp));
        Assert.True(SLDataApiModuleHost.Register(mp));
        Assert.True(SLDataApiModuleHost.Register(wd));
        Assert.True(SLDataApiModuleHost.Register(dz));

        // 任一模块抛异常都不影响其它模块执行
        SLDataApiModuleHost.OnWaitingForPlayers();
        Assert.Equal(1, dk.WaitingCount);
        Assert.Equal(1, rp.WaitingCount);

        SLDataApiModuleHost.OnRoundEnded();
        Assert.Equal(1, rp.RoundEndedCount);

        SLDataApiModuleHost.NotifyConfigReloaded(new Config(), new Config(), Array.Empty<string>(), "");
        Assert.Equal(1, mp.ConfigReloadCount);

        // WebDav 异常与空路径均静默兜底
        SLDataApiModuleHost.EnqueueWebDavUpload("");
        SLDataApiModuleHost.EnqueueWebDavUpload("/tmp/voice_round_1.zip");

        // ShutdownAll 隔离单项 Shutdown 异常
        SLDataApiModuleHost.ShutdownAll();
        Assert.Equal(1, dz.ShutdownCount);
        Assert.Equal(1, mp.ShutdownCount);
        Assert.Empty(SLDataApiModuleHost.GetLoadedModuleIds());
    }

    [Fact]
    public async Task ConcurrentRegisterUnregisterSnapshotAndShutdown_IsThreadSafe()
    {
        var ctx = new SLDataApiModuleContext(new Config(), "", "2.6.5-preview");
        SLDataApiModuleHost.DiscoverAndInitialize(ctx);

        var errors = new ConcurrentQueue<Exception>();
        int workers = 8;
        using var start = new ManualResetEventSlim(false);
        var tasks = new Task[workers];

        for (int w = 0; w < workers; w++)
        {
            int workerId = w;
            tasks[w] = Task.Run(() =>
            {
                start.Wait();
                try
                {
                    for (int i = 0; i < 40; i++)
                    {
                        string id = $"conc.map.{workerId}.{i % 5}";
                        SLDataApiModuleHost.Register(new StubMapModule(id));
                        _ = SLDataApiModuleHost.GetLoadedModuleIds();
                        _ = SLDataApiModuleHost.GetStatusSnapshot();
                        SLDataApiModuleHost.NotifyConfigReloaded(new Config(), new Config(), Array.Empty<string>(), "");
                        if (i % 3 == 0)
                            SLDataApiModuleHost.Unregister(id);
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            });
        }

        start.Set();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(errors);

        SLDataApiModuleHost.ShutdownAll();
        Assert.Empty(SLDataApiModuleHost.GetLoadedModuleIds());
        Assert.Null(SLDataApiModuleHost.Map);
    }

    [Fact]
    public async Task ConcurrentShutdownDuringSlowInitialize_AbortsPublicationAndShutsDownModule()
    {
        var ctx = new SLDataApiModuleContext(new Config(), "", "2.6.5-preview");
        SLDataApiModuleHost.DiscoverAndInitialize(ctx);

        using var enteredInit = new ManualResetEventSlim(false);
        using var allowInitExit = new ManualResetEventSlim(false);

        var slowDanger = new StubDangerModule("slow.danger")
        {
            OnInitCallback = () =>
            {
                enteredInit.Set();
                allowInitExit.Wait(TimeSpan.FromSeconds(5));
            },
        };

        var regTask = Task.Run(() => SLDataApiModuleHost.Register(slowDanger));
        Assert.True(enteredInit.Wait(TimeSpan.FromSeconds(5)));

        // 初始化尚未完成期间宿主停机
        SLDataApiModuleHost.ShutdownAll();
        allowInitExit.Set();

        bool registered = await regTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(registered);
        Assert.Null(SLDataApiModuleHost.DangerZone);
        Assert.Equal(1, slowDanger.ShutdownCount);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en")]
    public void UnloadedModules_BuildModuleNotLoadedResponse_CoversAllSevenModulesAndEndpoints(string lang)
    {
        Localization.SetLanguage(lang);

        var matrix = new (string Module, string[] Endpoints)[]
        {
            ("SLDataAPI.Module.DangerZone", new[]
            {
                "/control/danger/status",
                "/control/danger/files/list",
                "/control/danger/files/stat",
                "/control/danger/files/read",
                "/control/danger/files/read_chunk",
                "/control/danger/files/write",
                "/control/danger/files/write_chunk",
                "/control/danger/files/delete",
                "/control/danger/files/mkdir",
                "/control/danger/files/move",
                "/control/danger/files/upload_status",
                "/control/danger/files/upload_abort",
                "/control/danger/terminal/exec",
                "/control/danger/terminal/ws",
                "/control/danger/audit/query",
                "/control/danger/audit/export",
                "/control/danger/plugins/upload_chunk",
                "/control/danger/plugins/upload_status",
                "/control/danger/plugins/upload_abort",
                "/control/danger/plugins/inspect",
                "/control/danger/plugins/install",
                "/control/danger/plugins/restart",
                "/control/files/list",
                "/control/files/read",
                "/control/files/write",
                "/control/files/stat",
                "/control/files/read_chunk",
                "/control/files/write_chunk",
            }),
            ("SLDataAPI.Module.Replay", new[]
            {
                "/control/danger/replays/list",
                "/control/danger/replays/frames",
                "/control/danger/replays/map",
                "/control/danger/replays/read_chunk",
                "/control/danger/replays/stream",
            }),
            ("SLDataAPI.Module.Map", new[]
            {
                "/control/map/facility",
                "/control/map/layout",
                "/control/map/export",
                "/control/map/seed",
                "/control/map/status",
            }),
            ("SLDataAPI.Module.DisplayKit", new[] { "/control/admin/display" }),
            ("SLDataAPI.Module.Reports", new[] { "/control/reports" }),
            ("SLDataAPI.Module.SlPlayer", new[] { "/control/plugins/slplayer" }),
        };

        var snap = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.False(snap["danger_zone"]!.Value<bool>());
        Assert.False(snap["replay"]!.Value<bool>());
        Assert.False(snap["display_kit"]!.Value<bool>());
        Assert.False(snap["map"]!.Value<bool>());
        Assert.False(snap["slplayer"]!.Value<bool>());
        Assert.False(snap["webdav"]!.Value<bool>());
        Assert.False(snap["webdav_enabled"]!.Value<bool>());
        Assert.False(snap["reports"]!.Value<bool>());

        foreach (var (moduleName, endpoints) in matrix)
        {
            foreach (string ep in endpoints)
            {
                var (status, json) = SLDataApiModuleHost.BuildModuleNotLoadedResponse(moduleName, ep);
                Assert.Equal(503, status);
                var obj = JObject.Parse(json);
                Assert.False(obj["success"]!.Value<bool>());
                Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, obj["code"]!.ToString());
                Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, obj["data"]!["code"]!.ToString());
                Assert.Equal(moduleName, obj["data"]!["module"]!.ToString());
                Assert.Equal(ep, obj["data"]!["endpoint"]!.ToString());
                Assert.Contains(moduleName, obj["message"]!.ToString());
            }
        }
    }

    [Fact]
    public void WebDavModuleStatus_ReflectsIsEnabledStateAndEnqueueDegradesSafelyWhenUnloaded()
    {
        // 未加载时 EnqueueWebDavUpload 静默跳过
        SLDataApiModuleHost.EnqueueWebDavUpload("/tmp/voice_round_99.zip");
        Assert.Null(SLDataApiModuleHost.WebDav);

        var disabledWd = new StubWebDavModule("wd.disabled") { EnabledFlag = false };
        Assert.True(SLDataApiModuleHost.Register(disabledWd));
        var snapOff = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.True(snapOff["webdav"]!.Value<bool>());
        Assert.False(snapOff["webdav_enabled"]!.Value<bool>());

        disabledWd.EnabledFlag = true;
        var snapOn = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.True(snapOn["webdav_enabled"]!.Value<bool>());

        SLDataApiModuleHost.EnqueueWebDavUpload("/tmp/voice_round_100.zip");
        Assert.Equal(new[] { "/tmp/voice_round_100.zip" }, disabledWd.EnqueuedPaths);
    }

    [Fact]
    public void TryBridgeExternalRoute_ForwardsQueryMapsInvalidArgument400HandlesTimeout504AndFallsBackCandidates()
    {
        string[] candidates = { "hitinf", "dntof.hitinf" };

        // 1. 未加载任何候选插件 -> false (调用方转 503 module_not_loaded)
        Assert.False(SLDataApiModuleHost.TryBridgeExternalRoute(candidates, "stats", "player_id=10", out _, out _));

        // 2. 第一个候选已注册但无 stats 路由（404），自动回退到第二个候选并透传 query
        string? seenQuery = null;
        SLDataAPI.Integrations.PluginEndpointRegistry.TryGetOverride = id => id == "hitinf" || id == "dntof.hitinf";
        SLDataAPI.Integrations.PluginEndpointRegistry.HandleRouteOverride = (id, route, q) =>
        {
            if (id == "hitinf") return (404, "{\"success\":false,\"code\":\"not_found\"}");
            seenQuery = q;
            return (200, "{\"success\":true,\"summary\":{\"total_hits\":3}}");
        };

        Assert.True(SLDataApiModuleHost.TryBridgeExternalRoute(candidates, "stats", "player_id=10&recent=1", out int stOk, out string jsonOk));
        Assert.Equal(200, stOk);
        Assert.Equal("player_id=10&recent=1", seenQuery);
        Assert.Equal(3, JObject.Parse(jsonOk)["summary"]!["total_hits"]!.Value<int>());

        // 3. 插件返回 success=false, code=invalid_argument -> 映射为 HTTP 400
        SLDataAPI.Integrations.PluginEndpointRegistry.HandleRouteOverride = (_, _, _) =>
            (200, "{\"success\":false,\"code\":\"invalid_argument\",\"message\":\"bad player_id\"}");
        Assert.True(SLDataApiModuleHost.TryBridgeExternalRoute(candidates, "stats", "player_id=abc", out int stBad, out string jsonBad));
        Assert.Equal(400, stBad);
        Assert.Equal("invalid_argument", JObject.Parse(jsonBad)["code"]!.ToString());

        // 4. 插件路由处理器抛异常 -> 返回 500 不崩溃
        SLDataAPI.Integrations.PluginEndpointRegistry.HandleRouteOverride = (_, _, _) =>
            (500, "{\"success\":false,\"code\":\"internal_error\",\"message\":\"route handler error\"}");
        Assert.True(SLDataApiModuleHost.TryBridgeExternalRoute(candidates, "stats", null, out int stErr, out _));
        Assert.Equal(500, stErr);

        // 5. 主线程派发超时 -> 返回 504 timeout，不误报 503 module_not_loaded
        MainThreadExecutor.NextErrorFactory = () => new TimeoutException("main thread timeout");
        Assert.True(SLDataApiModuleHost.TryBridgeExternalRoute(candidates, "stats", null, out int stTimeout, out string jsonTimeout));
        Assert.Equal(504, stTimeout);
        Assert.Equal(Localization.CodeTimeout, JObject.Parse(jsonTimeout)["code"]!.ToString());
    }

    [Theory]
    [InlineData("SLDataAPI.Module.DangerZone", "/control/danger/files/list")]
    [InlineData("SLDataAPI.Module.DangerZone", "/control/danger/status")]
    [InlineData("SLDataAPI.Module.DangerZone", "/control/files/list")]
    [InlineData("SLDataAPI.Module.Replay", "/control/danger/replays/list")]
    [InlineData("SLDataAPI.Module.Replay", "/control/danger/replays/stream")]
    [InlineData("SLDataAPI.Module.DisplayKit", "/control/admin/display")]
    [InlineData("SLDataAPI.Module.Map", "/control/map/layout")]
    [InlineData("SLDataAPI.Module.SlPlayer", "/control/plugins/slplayer")]
    [InlineData("SLDataAPI.Module.Reports", "/control/reports")]
    [InlineData("HitINF", "/get_hitbox_stats")]
    public void BuildModuleNotLoadedResponse_CoversAllDependentModulesAndBilingualMessages(
        string moduleName, string endpoint)
    {
        string prevLang = Localization.Language;
        try
        {
            Localization.SetLanguage("zh-CN");
            var (stZh, jsonZh) = SLDataApiModuleHost.BuildModuleNotLoadedResponse(moduleName, endpoint);
            Assert.Equal(503, stZh);
            var objZh = JObject.Parse(jsonZh);
            Assert.False(objZh["success"]!.Value<bool>());
            Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, objZh["code"]!.ToString());
            Assert.Equal(moduleName, objZh["data"]!["module"]!.ToString());
            Assert.Equal(endpoint, objZh["data"]!["endpoint"]!.ToString());
            Assert.Contains(moduleName, objZh["message"]!.ToString());

            Localization.SetLanguage("en");
            var (stEn, jsonEn) = SLDataApiModuleHost.BuildModuleNotLoadedResponse(moduleName, endpoint);
            Assert.Equal(503, stEn);
            var objEn = JObject.Parse(jsonEn);
            Assert.False(objEn["success"]!.Value<bool>());
            Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, objEn["code"]!.ToString());
            Assert.Equal(moduleName, objEn["data"]!["module"]!.ToString());
            Assert.Equal(endpoint, objEn["data"]!["endpoint"]!.ToString());
            Assert.Contains(moduleName, objEn["message"]!.ToString());
            Assert.NotEqual(objZh["message"]!.ToString(), objEn["message"]!.ToString());
        }
        finally
        {
            Localization.SetLanguage(prevLang);
        }
    }

    private sealed class ThrowingGateDangerModule : SLDataApiModuleBase, IDangerZoneModule
    {
        public override string Id => "stub.throwing.danger";
        public override string Name => "Throwing Danger";
        public bool TryHandleControl(string path, string body, string? actor, string? remoteAddress, bool isTls, out (int status, string json) result) { result = default; return false; }
        public bool TryHandleHttpUpgrade(TcpClient client, Stream stream, string method, string path, string query, Dictionary<string, string> headers, string remoteIp, Config config, bool isTls) => false;
        public DangerGateResult EvaluateGate(string path, Config? config, bool authenticated, bool isNativeTls, bool isRoot) => throw new InvalidOperationException("gate boom");
        public bool IsLargeBodyDangerPath(string? path) => throw new InvalidOperationException("large boom");
        public int ClampMaxBodyBytes(long configuredBytes) => DangerLimits.ClampBodyBytes(configuredBytes);
        public void DisconnectTerminalByIp(string? remoteIp, string reason) => throw new InvalidOperationException("disconnect boom");
        public void RecordAudit(string? actor, string? remoteIp, string path, string body, bool success, int status, string message) => throw new InvalidOperationException("audit boom");
        public void RecordGateDenial(DangerGateResult gate, string? actor, string? remoteIp, string path, string body) => throw new InvalidOperationException("denial boom");
        public void TryProbeAuditRecoveryIfActive() { }
        public DangerAuditHealthSnapshot GetAuditHealthSnapshot() => DangerAuditHealthSnapshot.Healthy;
        public string GetTerminalAuditLogPath(Config? config, string configDir) => "";
        public string GetDangerAuditLogPath(Config? config, string configDir) => "";
        public string GetDangerUploadIndexPath(string configDir) => "";
        public string GetPluginStagingDir(string configDir) => "";
        public DangerZoneBannerInfo GetBannerInfo(Config? config) => new();
    }

    [Fact]
    public void ModuleHost_IsolatesThrowingDangerGateAndAudit_AndValidatesCandidateDlls()
    {
        Assert.True(SLDataApiModuleHost.Register(new ThrowingGateDangerModule()));

        DangerGateResult gate = SLDataApiModuleHost.EvaluateDangerGate(
            "/control/danger/files/list", new Config { DangerZoneEnabled = true }, true, true, true);
        Assert.False(gate.Allowed);
        Assert.Equal(500, gate.Status);
        Assert.False(SLDataApiModuleHost.IsLargeBodyDangerPathSafe("/control/danger/files/write"));
        SLDataApiModuleHost.TryRecordDangerAudit("root", "127.0.0.1", "/control/danger/files/list", "{}", false, 500, "err");
        SLDataApiModuleHost.TryRecordDangerGateDenial(gate, "root", "127.0.0.1", "/control/danger/files/list", "{}");

        string dir = Path.Combine(Path.GetTempPath(), "sld_modhost_sec_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string rogueDll = Path.Combine(dir, "SLDataAPI.Module.Rogue.dll");
            File.Copy(typeof(ModuleHostLifecycleAndRoutingTests).Assembly.Location, rogueDll);
            Assert.False(SLDataApiModuleHost.ValidateCandidateModuleDll(dir, rogueDll, null, out _, out string rogueReason));
            Assert.Contains("白名单", rogueReason);

            string escapeDll = Path.Combine(dir, "..", "SLDataAPI.Module.Map.dll");
            Assert.False(SLDataApiModuleHost.ValidateCandidateModuleDll(dir, escapeDll, null, out _, out _));

            if (!OperatingSystem.IsWindows())
            {
                string symDll = Path.Combine(dir, "SLDataAPI.Module.Map.dll");
                File.CreateSymbolicLink(symDll, typeof(ModuleHostLifecycleAndRoutingTests).Assembly.Location);
                Assert.False(SLDataApiModuleHost.ValidateCandidateModuleDll(dir, symDll, null, out _, out string symReason));
                Assert.Contains("符号链接", symReason);
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PluginInspector_BlocksOfficialModuleOverwrite_AndTerminalRunnerRejectsNullByte()
    {
        Assert.True(PluginInspector.IsSelfOverwrite("SLDataAPI.Module.DangerZone", "SLDataAPI.Module.DangerZone.dll"));
        Assert.True(PluginInspector.IsSelfOverwrite("OtherName", "SLDataAPI.Module.WebDav.dll"));
        Assert.True(PluginInspector.IsSelfOverwrite("OtherName", "other.dll", "/plugins/SLDataAPI.Module.Replay.dll"));
        Assert.False(PluginInspector.IsSelfOverwrite("MyCustomPlugin", "MyCustomPlugin.dll"));

        var settings = new TerminalSettings(
            enabled: true,
            shell: "auto",
            workingDirectory: Path.GetTempPath(),
            execTimeoutSeconds: 5,
            idleTimeoutSeconds: 30,
            maxSessionSeconds: 60,
            maxSessions: 2,
            maxOutputBytes: 4096,
            auditLog: "",
            defaultConfigDir: null,
            encoding: "auto");

        bool ok = TerminalRunner.TryExecute(settings, "echo hi\0whoami", 5, out _, out _, out string errCode);
        Assert.False(ok);
        Assert.Equal(Localization.CodeInvalidArgument, errCode);
    }

    [Fact]
    public void DangerAuditStore_RejectsSymlinkAuditLogTarget()
    {
        if (OperatingSystem.IsWindows())
            return;

        string dir = Path.Combine(Path.GetTempPath(), "sld_audit_sym_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string victim = Path.Combine(dir, "victim.txt");
            File.WriteAllText(victim, "intact");
            string symAudit = Path.Combine(dir, "danger-audit.log");
            File.CreateSymbolicLink(symAudit, victim);

            var store = new DangerAuditStore(symAudit, maxRecords: 100);
            var entry = new DangerAuditEntry
            {
                Utc = DateTime.UtcNow,
                KeyId = "root",
                Ip = "127.0.0.1",
                Endpoint = "/control/danger/files/list",
                Body = "{}",
                Success = true,
                Status = 200,
                Message = "ok",
            };
            Assert.False(store.TryAppend(entry, out _));
            Assert.False(store.TryProbeWritable(out _));
            Assert.Equal("intact", File.ReadAllText(victim));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ModuleHost_IsTrustedLoadedModuleAssembly_EnforcesPublicKeyTokenStrongNameAndSymlink()
    {
        byte[] coreToken = { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88 };
        byte[] wrongToken = { 0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff, 0x00, 0x11 };

        var rogue = new System.Reflection.AssemblyName("SLDataAPI.Module.Rogue");
        Assert.False(SLDataApiModuleHost.IsTrustedLoadedModuleAssembly(rogue, null, coreToken, out string rogueReason));
        Assert.Equal("", rogueReason);

        var unsignedOfficial = new System.Reflection.AssemblyName("SLDataAPI.Module.DangerZone");
        Assert.False(SLDataApiModuleHost.IsTrustedLoadedModuleAssembly(unsignedOfficial, null, coreToken, out string unsignedReason));
        Assert.Contains("公钥令牌", unsignedReason);

        var wrongSigned = new System.Reflection.AssemblyName("SLDataAPI.Module.DangerZone");
        wrongSigned.SetPublicKeyToken(wrongToken);
        Assert.False(SLDataApiModuleHost.IsTrustedLoadedModuleAssembly(wrongSigned, null, coreToken, out string wrongReason));
        Assert.Contains("公钥令牌", wrongReason);

        var matchingSigned = new System.Reflection.AssemblyName("SLDataAPI.Module.DangerZone");
        matchingSigned.SetPublicKeyToken(coreToken);

        string dir = Path.Combine(Path.GetTempPath(), "sld_loaded_mod_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string realDll = Path.Combine(dir, "SLDataAPI.Module.DangerZone.dll");
            File.WriteAllBytes(realDll, new byte[] { 0x4D, 0x5A });

            Assert.False(SLDataApiModuleHost.IsTrustedLoadedModuleAssembly(
                matchingSigned, realDll, coreToken, out string badSigReason, _ => StrongNameVerifyStatus.Invalid));
            Assert.Contains("强名称", badSigReason);

            Assert.True(SLDataApiModuleHost.IsTrustedLoadedModuleAssembly(
                matchingSigned, realDll, coreToken, out string okReason, _ => StrongNameVerifyStatus.Verified));
            Assert.Equal("", okReason);

            if (!OperatingSystem.IsWindows())
            {
                string symDll = Path.Combine(dir, "link.dll");
                File.CreateSymbolicLink(symDll, realDll);
                Assert.False(SLDataApiModuleHost.IsTrustedLoadedModuleAssembly(
                    matchingSigned, symDll, coreToken, out string symReason, _ => StrongNameVerifyStatus.Verified));
                Assert.Contains("符号链接", symReason);
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
