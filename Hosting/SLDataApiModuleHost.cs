// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using LabApi.Features.Wrappers;
using Newtonsoft.Json;
using SLDataAPI.Data;
using SLDataAPI.Integrations;
using SLDataAPI.Services;

namespace SLDataAPI.Modules;

/// <summary>
/// SLDataAPI 仓内模块宿主：负责发现、加载、管理仓内独立子模块（DangerZone / Replay / DisplayKit / Map / WebDav）
/// 的生命周期与能力钩子；模块未加载时为 Core 提供统一的 503 module_not_loaded 响应与安全降级。
/// </summary>
public static class SLDataApiModuleHost
{
    public const string CodeModuleNotLoaded = "module_not_loaded";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, ISLDataApiModule> ModulesById =
        new(StringComparer.OrdinalIgnoreCase);

    private static volatile IDangerZoneModule? _dangerZone;
    private static volatile IReplayModule? _replay;
    private static volatile IDisplayKitModule? _displayKit;
    private static volatile IMapModule? _map;
    private static volatile IWebDavModule? _webDav;
    private static SLDataApiModuleContext? _lastContext;

    public static IDangerZoneModule? DangerZone => _dangerZone;
    public static IReplayModule? Replay => _replay;
    public static IDisplayKitModule? DisplayKit => _displayKit;
    public static IMapModule? Map => _map;
    public static IWebDavModule? WebDav => _webDav;

    /// <summary>注册一个仓内模块实例；若宿主已初始化则立即调用其 Initialize。</summary>
    public static bool Register(ISLDataApiModule module)
    {
        if (module == null || string.IsNullOrWhiteSpace(module.Id))
            return false;

        SLDataApiModuleContext? ctx;
        lock (Gate)
        {
            if (ModulesById.ContainsKey(module.Id))
                return false;

            ModulesById[module.Id] = module;
            if (module is IDangerZoneModule dz) _dangerZone = dz;
            if (module is IReplayModule rp) _replay = rp;
            if (module is IDisplayKitModule dk) _displayKit = dk;
            if (module is IMapModule map) _map = map;
            if (module is IWebDavModule wd) _webDav = wd;
            ctx = _lastContext;
        }

        if (ctx != null)
        {
            try
            {
                module.Initialize(ctx);
            }
            catch (Exception ex)
            {
                Log.Error($"[SLDataAPI][ModuleHost] 模块 {module.Id} 初始化失败: {ex.Message}");
            }
        }

        Log.Info($"[SLDataAPI][ModuleHost] 已加载仓内模块: {module.Id} ({module.Name} {module.Version})");
        return true;
    }

    /// <summary>注销指定模块。</summary>
    public static bool Unregister(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        ISLDataApiModule? removed;
        lock (Gate)
        {
            if (!ModulesById.TryGetValue(id, out removed))
                return false;

            ModulesById.Remove(id);
            if (ReferenceEquals(_dangerZone, removed)) _dangerZone = null;
            if (ReferenceEquals(_replay, removed)) _replay = null;
            if (ReferenceEquals(_displayKit, removed)) _displayKit = null;
            if (ReferenceEquals(_map, removed)) _map = null;
            if (ReferenceEquals(_webDav, removed)) _webDav = null;
        }

        try { removed.Shutdown(); }
        catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] 模块 {id} 卸载异常: {ex.Message}"); }
        return true;
    }

    /// <summary>
    /// 从插件所在目录及同级 modules/ 子目录自动发现并加载 SLDataAPI.Module.*.dll。
    /// 已在当前 AppDomain 中加载的模块也会一并扫描。
    /// </summary>
    public static void DiscoverAndInitialize(SLDataApiModuleContext context, string? baseDirectory = null)
    {
        if (context == null) throw new ArgumentNullException(nameof(context));

        lock (Gate)
        {
            _lastContext = context;
        }

        // 1. 扫描磁盘上的 SLDataAPI.Module.*.dll（同目录及 modules 子目录）
        var searchDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(baseDirectory) && Directory.Exists(baseDirectory))
        {
            searchDirs.Add(baseDirectory!);
            string sub = Path.Combine(baseDirectory!, "modules");
            if (Directory.Exists(sub)) searchDirs.Add(sub);
        }

        try
        {
            string? asmLoc = typeof(SLDataApiModuleHost).Assembly.Location;
            string? asmDir = string.IsNullOrWhiteSpace(asmLoc) ? null : Path.GetDirectoryName(asmLoc);
            if (!string.IsNullOrWhiteSpace(asmDir) && Directory.Exists(asmDir))
            {
                searchDirs.Add(asmDir!);
                string sub = Path.Combine(asmDir!, "modules");
                if (Directory.Exists(sub)) searchDirs.Add(sub);
            }
        }
        catch { /* 忽略程序集路径读取异常 */ }

        var loadedNames = new HashSet<string>(
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name ?? ""),
            StringComparer.OrdinalIgnoreCase);

        foreach (string dir in searchDirs)
        {
            string[] dlls;
            try { dlls = Directory.GetFiles(dir, "SLDataAPI.Module.*.dll", SearchOption.TopDirectoryOnly); }
            catch { continue; }

            foreach (string dll in dlls)
            {
                string fileNoExt = Path.GetFileNameWithoutExtension(dll);
                if (loadedNames.Contains(fileNoExt))
                    continue;
                try
                {
                    Assembly.LoadFrom(dll);
                    loadedNames.Add(fileNoExt);
                }
                catch (Exception ex)
                {
                    Log.Warn($"[SLDataAPI][ModuleHost] 加载模块程序集失败 ({Path.GetFileName(dll)}): {ex.Message}");
                }
            }
        }

        // 2. 扫描 AppDomain 中所有实现 ISLDataApiModule 的类型并实例化注册
        var moduleInterface = typeof(ISLDataApiModule);
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            string asmName = asm.GetName().Name ?? "";
            if (!asmName.StartsWith("SLDataAPI.Module.", StringComparison.OrdinalIgnoreCase))
                continue;

            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException rtle)
            {
                types = rtle.Types.Where(t => t != null).ToArray()!;
            }
            catch { continue; }

            foreach (var t in types)
            {
                if (t == null || t.IsAbstract || t.IsInterface || !moduleInterface.IsAssignableFrom(t))
                    continue;
                try
                {
                    if (Activator.CreateInstance(t) is ISLDataApiModule instance)
                        Register(instance);
                }
                catch (Exception ex)
                {
                    Log.Warn($"[SLDataAPI][ModuleHost] 实例化模块 {t.FullName} 失败: {ex.Message}");
                }
            }
        }
    }

    public static void NotifyConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir)
    {
        List<ISLDataApiModule> snapshot;
        lock (Gate) { snapshot = ModulesById.Values.ToList(); }

        foreach (var mod in snapshot)
        {
            try { mod.OnConfigReloaded(before, after, appliedKeys, configDir); }
            catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] 模块 {mod.Id} 配置重载异常: {ex.Message}"); }
        }
    }

    public static void OnWaitingForPlayers()
    {
        try { _displayKit?.OnWaitingForPlayers(); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] DisplayKit OnWaitingForPlayers 异常: {ex.Message}"); }
        try { _map?.OnWaitingForPlayers(); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] Map OnWaitingForPlayers 异常: {ex.Message}"); }
        try { _replay?.OnWaitingForPlayers(); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] Replay OnWaitingForPlayers 异常: {ex.Message}"); }
    }

    public static void OnRoundStarted()
    {
        // Map 布局采集必须在 ReplayRecorder.BeginRound() 之前执行，保证回放能拿到本回合布局
        try { _map?.OnRoundStarted(); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] Map OnRoundStarted 异常: {ex.Message}"); }
        try { _replay?.OnRoundStarted(); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] Replay OnRoundStarted 异常: {ex.Message}"); }
    }

    public static void OnRoundEnded()
    {
        try { _replay?.OnRoundEnded(); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] Replay OnRoundEnded 异常: {ex.Message}"); }
    }

    public static void OnPlayerLeft(Player player)
    {
        try { _displayKit?.OnPlayerLeft(player); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] DisplayKit OnPlayerLeft 异常: {ex.Message}"); }
    }

    /// <summary>向 WebDAV 模块投递待上传文件；模块未加载或未启用时静默跳过。</summary>
    public static void EnqueueWebDavUpload(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        try { _webDav?.Enqueue(filePath); }
        catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] WebDAV Enqueue 异常: {ex.Message}"); }
    }

    public static void ShutdownAll()
    {
        List<ISLDataApiModule> snapshot;
        lock (Gate)
        {
            snapshot = ModulesById.Values.ToList();
            ModulesById.Clear();
            _dangerZone = null;
            _replay = null;
            _displayKit = null;
            _map = null;
            _webDav = null;
            _lastContext = null;
        }

        // 先停回放与业务模块，再停 WebDAV，最后停危险区审计
        foreach (var mod in snapshot.Reverse<ISLDataApiModule>())
        {
            try { mod.Shutdown(); }
            catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] 模块 {mod.Id} 关闭异常: {ex.Message}"); }
        }
    }

    public static IReadOnlyList<string> GetLoadedModuleIds()
    {
        lock (Gate)
        {
            return ModulesById.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public static object GetStatusSnapshot()
    {
        return new
        {
            loaded = GetLoadedModuleIds(),
            danger_zone = _dangerZone != null,
            replay = _replay != null,
            display_kit = _displayKit != null,
            map = _map != null,
            webdav = _webDav != null,
            webdav_enabled = _webDav?.IsEnabled == true,
        };
    }

    /// <summary>
    /// 统一构造模块/独立插件未加载时的 503 module_not_loaded JSON 响应。
    /// </summary>
    public static (int status, string json) BuildModuleNotLoadedResponse(string moduleName, string? endpoint = null)
    {
        string msg = Localization.F(
            "模块 {0} 未加载，请安装对应模块或独立插件后再试",
            "Module {0} is not loaded; install the corresponding module or standalone plugin",
            moduleName);

        string json = JsonConvert.SerializeObject(new ControlResponse
        {
            success = false,
            message = msg,
            code = CodeModuleNotLoaded,
            data = new
            {
                code = CodeModuleNotLoaded,
                module = moduleName,
                endpoint = endpoint ?? "",
            },
        });
        return (503, json);
    }

    /// <summary>
    /// 尝试将独立插件能力（如 EchoExpress / HitINF）通过 PluginEndpointRegistry 桥接转发；
    /// 未注册对应插件时返回 false，由调用方安全降级或返回 503 module_not_loaded。
    /// </summary>
    public static bool TryBridgeExternalAction(
        string[] candidatePluginIds,
        string actionName,
        string bodyJson,
        string? actor,
        string transport,
        out (int status, string json) result)
    {
        result = default;
        if (candidatePluginIds == null || candidatePluginIds.Length == 0 || string.IsNullOrWhiteSpace(actionName))
            return false;

        foreach (string pluginId in candidatePluginIds)
        {
            if (string.IsNullOrWhiteSpace(pluginId))
                continue;
            if (!PluginEndpointRegistry.TryGet(pluginId, out _))
                continue;

            var dispatched = MainThreadExecutor.RunOnMainThread(() =>
                PluginEndpointRegistry.HandleActionOnMainThread(pluginId, actionName, bodyJson ?? "{}", actor ?? "", transport), out _);
            if (dispatched.status > 0)
            {
                result = (dispatched.status, dispatched.json ?? "{}");
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 尝试将只读查询（如 /get_hitbox_stats）通过 PluginEndpointRegistry 桥接转发到独立插件路由。
    /// </summary>
    public static bool TryBridgeExternalRoute(
        string[] candidatePluginIds,
        string routePath,
        out int status,
        out string json)
    {
        status = 0;
        json = "";
        if (candidatePluginIds == null || candidatePluginIds.Length == 0 || string.IsNullOrWhiteSpace(routePath))
            return false;

        foreach (string pluginId in candidatePluginIds)
        {
            if (string.IsNullOrWhiteSpace(pluginId))
                continue;
            if (!PluginEndpointRegistry.TryGet(pluginId, out _))
                continue;

            var dispatched = MainThreadExecutor.RunOnMainThread(() =>
                PluginEndpointRegistry.HandleRouteOnMainThread(pluginId, routePath), out _);
            if (dispatched.status > 0)
            {
                status = dispatched.status;
                json = dispatched.json ?? "{}";
                return true;
            }
        }
        return false;
    }
}
