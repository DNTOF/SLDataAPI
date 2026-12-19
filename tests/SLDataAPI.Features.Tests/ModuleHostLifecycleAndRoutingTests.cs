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
}
