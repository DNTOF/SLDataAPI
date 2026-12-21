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
/// SLDataAPI 仓内模块宿主：负责发现、加载、管理仓内独立子模块（DangerZone / Replay / DisplayKit / Map / SlPlayer / WebDav / Reports）
/// 的生命周期与能力钩子；模块未加载时为 Core 提供统一的 503 module_not_loaded 响应与安全降级。
/// </summary>
public static class SLDataApiModuleHost
{
    public const string CodeModuleNotLoaded = "module_not_loaded";
    public const string DangerZoneRootPath = "/control/danger";
    public const string DangerZonePrefixPath = "/control/danger/";
    public const string DangerStatusPath = "/control/danger/status";
    public const string WhoAmIPath = "/control/whoami";
    public const string FilesPrefixPath = "/control/files/";

    private static readonly HashSet<string> OfficialModuleAssemblyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SLDataAPI.Module.DangerZone",
        "SLDataAPI.Module.Replay",
        "SLDataAPI.Module.Map",
        "SLDataAPI.Module.DisplayKit",
        "SLDataAPI.Module.Reports",
        "SLDataAPI.Module.SlPlayer",
        "SLDataAPI.Module.WebDav",
    };

    private static readonly object Gate = new();
    private static readonly object DiscoveryLock = new();
    private static readonly Dictionary<string, ISLDataApiModule> ModulesById =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> InitializingIds =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<ISLDataApiModule> InitializedModules = new();
    private static readonly HashSet<string> LoadedModuleDllPaths =
        new(PathPermissionHardener.IsWindowsPlatform() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static long _hostGeneration;

    private static volatile IDangerZoneModule? _dangerZone;
    private static volatile IReplayModule? _replay;
    private static volatile IDisplayKitModule? _displayKit;
    private static volatile IMapModule? _map;
    private static volatile ISlPlayerModule? _slPlayer;
    private static volatile IWebDavModule? _webDav;
    private static volatile IReportsModule? _reports;
    private static SLDataApiModuleContext? _lastContext;

    public static IDangerZoneModule? DangerZone => _dangerZone;
    public static IReplayModule? Replay => _replay;
    public static IDisplayKitModule? DisplayKit => _displayKit;
    public static IMapModule? Map => _map;
    public static ISlPlayerModule? SlPlayer => _slPlayer;
    public static IWebDavModule? WebDav => _webDav;
    public static IReportsModule? Reports => _reports;

    /// <summary>注册一个仓内模块实例；若宿主已初始化则立即调用其 Initialize，初始化失败自动回滚隔离。</summary>
    public static bool Register(ISLDataApiModule module)
    {
        if (module == null || string.IsNullOrWhiteSpace(module.Id))
            return false;

        SLDataApiModuleContext? ctx;
        long gen;
        lock (Gate)
        {
            if (ModulesById.ContainsKey(module.Id) || InitializingIds.Contains(module.Id))
                return false;

            ctx = _lastContext;
            gen = _hostGeneration;
            if (ctx == null)
            {
                ModulesById[module.Id] = module;
                AssignCapabilitySlotsUnlocked(module);
            }
            else
            {
                InitializingIds.Add(module.Id);
            }
        }

        if (ctx != null)
        {
            try
            {
                module.Initialize(ctx);
            }
            catch (Exception ex)
            {
                lock (Gate)
                {
                    InitializingIds.Remove(module.Id);
                }
                try { module.Shutdown(); } catch { /* 清理半初始化状态 */ }
                Log.Error($"[SLDataAPI][ModuleHost] 模块 {module.Id} 初始化失败，已隔离: {ex.Message}");
                return false;
            }

            bool abortedByShutdown = false;
            lock (Gate)
            {
                InitializingIds.Remove(module.Id);
                if (gen != _hostGeneration || _lastContext == null || ModulesById.ContainsKey(module.Id))
                {
                    abortedByShutdown = true;
                }
                else
                {
                    ModulesById[module.Id] = module;
                    InitializedModules.Add(module);
                    AssignCapabilitySlotsUnlocked(module);
                }
            }

            if (abortedByShutdown)
            {
                try { module.Shutdown(); } catch { /* 忽略并发停机回滚异常 */ }
                return false;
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
            InitializedModules.Remove(removed);
            RebuildCapabilitySlotsUnlocked();
        }

        try { removed.Shutdown(); }
        catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] 模块 {id} 卸载异常: {ex.Message}"); }
        return true;
    }

    private static void AssignCapabilitySlotsUnlocked(ISLDataApiModule module)
    {
        if (module is IDangerZoneModule dz) _dangerZone = dz;
        if (module is IReplayModule rp) _replay = rp;
        if (module is IDisplayKitModule dk) _displayKit = dk;
        if (module is IMapModule map) _map = map;
        if (module is ISlPlayerModule slp) _slPlayer = slp;
        if (module is IWebDavModule wd) _webDav = wd;
        if (module is IReportsModule rep) _reports = rep;
    }

    private static void RebuildCapabilitySlotsUnlocked()
    {
        IDangerZoneModule? dz = null;
        IReplayModule? rp = null;
        IDisplayKitModule? dk = null;
        IMapModule? map = null;
        ISlPlayerModule? slp = null;
        IWebDavModule? wd = null;
        IReportsModule? rep = null;

        foreach (var mod in ModulesById.Values)
        {
            if (mod is IDangerZoneModule d) dz = d;
            if (mod is IReplayModule r) rp = r;
            if (mod is IDisplayKitModule k) dk = k;
            if (mod is IMapModule m) map = m;
            if (mod is ISlPlayerModule s) slp = s;
            if (mod is IWebDavModule w) wd = w;
            if (mod is IReportsModule p) rep = p;
        }

        _dangerZone = dz;
        _replay = rp;
        _displayKit = dk;
        _map = map;
        _slPlayer = slp;
        _webDav = wd;
        _reports = rep;
    }

    /// <summary>
    /// 从插件所在目录及同级 modules/ 子目录自动发现并加载 SLDataAPI.Module.*.dll。
    /// 已在当前 AppDomain 中加载的模块也会一并扫描；此前预注册但尚未初始化的模块也会一并初始化。
    /// </summary>
    public static void DiscoverAndInitialize(SLDataApiModuleContext context, string? baseDirectory = null)
    {
        if (context == null) throw new ArgumentNullException(nameof(context));

        lock (DiscoveryLock)
        {
            List<ISLDataApiModule> pendingInit;
            long gen;
            lock (Gate)
            {
                _lastContext = context;
                gen = _hostGeneration;
                pendingInit = ModulesById.Values.Where(m => !InitializedModules.Contains(m)).ToList();
            }

            foreach (var pre in pendingInit)
            {
                try
                {
                    pre.Initialize(context);
                    lock (Gate)
                    {
                        if (gen == _hostGeneration && ModulesById.TryGetValue(pre.Id, out var cur) && ReferenceEquals(cur, pre))
                            InitializedModules.Add(pre);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"[SLDataAPI][ModuleHost] 预注册模块 {pre.Id} 初始化失败，已隔离: {ex.Message}");
                    lock (Gate)
                    {
                        if (ModulesById.TryGetValue(pre.Id, out var cur) && ReferenceEquals(cur, pre))
                        {
                            ModulesById.Remove(pre.Id);
                            InitializedModules.Remove(pre);
                            RebuildCapabilitySlotsUnlocked();
                        }
                    }
                    try { pre.Shutdown(); } catch { /* 清理半初始化状态 */ }
                }
            }

            // 1. 扫描磁盘上的官方仓内模块 SLDataAPI.Module.*.dll（仅受信任同目录及非符号链接 modules 子目录）
            var searchDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddTrustedSearchRoot(string? rootDir)
            {
                if (string.IsNullOrWhiteSpace(rootDir))
                    return;
                string fullRoot;
                try { fullRoot = Path.GetFullPath(rootDir!.Trim()); }
                catch { return; }
                if (!Directory.Exists(fullRoot) || PathPermissionHardener.IsSymbolicLinkOrReparsePoint(fullRoot))
                    return;
                searchDirs.Add(fullRoot);
                string sub = Path.Combine(fullRoot, "modules");
                if (Directory.Exists(sub) && !PathPermissionHardener.IsSymbolicLinkOrReparsePoint(sub))
                    searchDirs.Add(sub);
            }

            AddTrustedSearchRoot(baseDirectory);

            try
            {
                string? asmLoc = typeof(SLDataApiModuleHost).Assembly.Location;
                string? asmDir = string.IsNullOrWhiteSpace(asmLoc) ? null : Path.GetDirectoryName(asmLoc);
                AddTrustedSearchRoot(asmDir);
            }
            catch { /* 忽略程序集路径读取异常 */ }

            var loadedNames = new HashSet<string>(
                AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name ?? ""),
                StringComparer.OrdinalIgnoreCase);
            byte[]? coreToken = typeof(SLDataApiModuleHost).Assembly.GetName().GetPublicKeyToken();

            foreach (string dir in searchDirs)
            {
                string[] dlls;
                try { dlls = Directory.GetFiles(dir, "SLDataAPI.Module.*.dll", SearchOption.TopDirectoryOnly); }
                catch { continue; }

                Array.Sort(dlls, StringComparer.OrdinalIgnoreCase);

                foreach (string dll in dlls)
                {
                    if (!ValidateCandidateModuleDll(dir, dll, coreToken, out string fileNoExt, out string rejectReason))
                    {
                        Log.Warn($"[SLDataAPI][ModuleHost] 已拒绝加载模块程序集 ({Path.GetFileName(dll)}): {rejectReason}");
                        continue;
                    }
                    if (loadedNames.Contains(fileNoExt))
                        continue;
                    try
                    {
                        Assembly.LoadFrom(dll);
                        loadedNames.Add(fileNoExt);
                        lock (Gate) LoadedModuleDllPaths.Add(Path.GetFullPath(dll));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"[SLDataAPI][ModuleHost] 加载模块程序集失败 ({Path.GetFileName(dll)}): {ex.Message}");
                    }
                }
            }

            // 2. 扫描 AppDomain 中属于官方白名单模块且实现 ISLDataApiModule 的类型并实例化注册
            var moduleInterface = typeof(ISLDataApiModule);
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                AssemblyName asmIdentity;
                try { asmIdentity = asm.GetName(); }
                catch { continue; }

                string? asmLocation = null;
                try { asmLocation = asm.IsDynamic ? null : asm.Location; }
                catch { asmLocation = null; }

                if (!IsTrustedLoadedModuleAssembly(asmIdentity, asmLocation, coreToken, out string loadedRejectReason))
                {
                    if (!string.IsNullOrEmpty(loadedRejectReason))
                        Log.Warn($"[SLDataAPI][ModuleHost] 已拒绝实例化 AppDomain 模块程序集 ({asmIdentity.Name}): {loadedRejectReason}");
                    continue;
                }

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

                    bool alreadyLoadedType;
                    lock (Gate)
                    {
                        alreadyLoadedType = ModulesById.Values.Any(m => m.GetType() == t);
                    }
                    if (alreadyLoadedType)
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

    public static void OnPlayerJoined(Player player)
    {
        try { _reports?.OnPlayerJoined(player); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] Reports OnPlayerJoined 异常: {ex.Message}"); }
    }

    public static void OnPlayerLeft(Player player)
    {
        try { _reports?.OnPlayerLeft(player); } catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] Reports OnPlayerLeft 异常: {ex.Message}"); }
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
            _hostGeneration++;
            snapshot = ModulesById.Values.ToList();
            ModulesById.Clear();
            InitializedModules.Clear();
            LoadedModuleDllPaths.Clear();
            _dangerZone = null;
            _replay = null;
            _displayKit = null;
            _map = null;
            _slPlayer = null;
            _webDav = null;
            _reports = null;
            _lastContext = null;
        }

        // 先停回放与业务模块，再停 WebDAV，最后停危险区审计
        var ordered = snapshot
            .Reverse<ISLDataApiModule>()
            .OrderBy(GetShutdownPriority)
            .ToList();

        foreach (var mod in ordered)
        {
            try { mod.Shutdown(); }
            catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] 模块 {mod.Id} 关闭异常: {ex.Message}"); }
        }
    }

    private static int GetShutdownPriority(ISLDataApiModule mod)
    {
        if (mod is IDangerZoneModule) return 2;
        if (mod is IWebDavModule) return 1;
        return 0;
    }

    public static IReadOnlyList<string> GetLoadedModuleIds()
    {
        lock (Gate)
        {
            return ModulesById.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>返回已从磁盘加载的仓内模块 DLL 绝对路径（供 AuditFileGuard 受保护路径注册）。</summary>
    public static IReadOnlyList<string> GetLoadedModuleAssemblyPaths()
    {
        lock (Gate)
        {
            return LoadedModuleDllPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>
    /// 校验磁盘候选模块 DLL 合法性：必须在白名单内、位于预期目录且非符号链接/重解析点；
    /// 若当前核心已强签名，则强制校验模块程序集公钥令牌一致且通过强名称验签（fail-closed）。
    /// </summary>
    internal static bool ValidateCandidateModuleDll(
        string expectedDirectory,
        string candidateDllPath,
        byte[]? corePublicKeyToken,
        out string assemblyShortName,
        out string rejectReason)
    {
        assemblyShortName = "";
        rejectReason = "";

        if (string.IsNullOrWhiteSpace(expectedDirectory) || string.IsNullOrWhiteSpace(candidateDllPath))
        {
            rejectReason = "路径为空";
            return false;
        }

        string fullDir;
        string fullDll;
        try
        {
            fullDir = Path.GetFullPath(expectedDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            fullDll = Path.GetFullPath(candidateDllPath);
        }
        catch
        {
            rejectReason = "路径规范化失败";
            return false;
        }

        StringComparison cmp = PathPermissionHardener.IsWindowsPlatform()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string? parentDir = Path.GetDirectoryName(fullDll)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(parentDir) || !string.Equals(parentDir, fullDir, cmp))
        {
            rejectReason = "DLL 不在允许的模块目录内";
            return false;
        }

        if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(fullDir) ||
            PathPermissionHardener.IsSymbolicLinkOrReparsePoint(fullDll))
        {
            rejectReason = "拒绝加载符号链接或重解析点模块";
            return false;
        }

        string fileNoExt = Path.GetFileNameWithoutExtension(fullDll);
        if (!OfficialModuleAssemblyNames.Contains(fileNoExt))
        {
            rejectReason = $"模块不在官方仓内白名单内 ({fileNoExt})";
            return false;
        }

        AssemblyName asmName;
        try
        {
            asmName = AssemblyName.GetAssemblyName(fullDll);
        }
        catch
        {
            rejectReason = "不是有效的 .NET 程序集";
            return false;
        }

        if (!string.Equals(asmName.Name, fileNoExt, StringComparison.OrdinalIgnoreCase))
        {
            rejectReason = $"程序集名 ({asmName.Name}) 与文件名 ({fileNoExt}) 不一致";
            return false;
        }

        if (UpdateCheckLogic.IsSignedPublicKeyToken(corePublicKeyToken))
        {
            byte[]? modToken = asmName.GetPublicKeyToken();
            if (!UpdateCheckLogic.PublicKeyTokensMatch(corePublicKeyToken, modToken))
            {
                rejectReason = "模块公钥令牌与核心 SLDataAPI 不一致";
                return false;
            }
            StrongNameVerifyStatus snStatus = StrongNameVerifier.VerifyFile(fullDll);
            if (snStatus != StrongNameVerifyStatus.Verified)
            {
                rejectReason = $"模块强名称验签未通过 ({snStatus})";
                return false;
            }
        }

        assemblyShortName = fileNoExt;
        return true;
    }

    /// <summary>
    /// 校验 AppDomain 中已加载的模块程序集：必须在官方模块白名单内；当 Core 启用强名称签名时，
    /// 必须与 Core 公钥令牌一致，若存在磁盘路径则同时拒绝符号链接并验证强名称签名。
    /// 非白名单程序集返回 false 且 <paramref name="rejectReason"/> 为空（静默跳过）。
    /// </summary>
    internal static bool IsTrustedLoadedModuleAssembly(
        AssemblyName? asmName,
        string? location,
        byte[]? coreToken,
        out string rejectReason,
        Func<string, StrongNameVerifyStatus>? strongNameVerifier = null)
    {
        rejectReason = "";
        string shortName = asmName?.Name ?? "";
        if (!OfficialModuleAssemblyNames.Contains(shortName))
            return false;

        if (!UpdateCheckLogic.IsSignedPublicKeyToken(coreToken))
            return true;

        byte[]? modToken;
        try { modToken = asmName!.GetPublicKeyToken(); }
        catch { modToken = null; }

        if (!UpdateCheckLogic.PublicKeyTokensMatch(coreToken, modToken))
        {
            rejectReason = "AppDomain 模块程序集公钥令牌与核心不一致";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(location))
        {
            string fullLoc;
            try { fullLoc = Path.GetFullPath(location!); }
            catch
            {
                rejectReason = "AppDomain 模块程序集路径非法";
                return false;
            }

            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(fullLoc))
            {
                rejectReason = "拒绝加载符号链接模块程序集";
                return false;
            }

            Func<string, StrongNameVerifyStatus> verify = strongNameVerifier ?? StrongNameVerifier.VerifyFile;
            StrongNameVerifyStatus verifyStatus = verify(fullLoc);
            if (verifyStatus != StrongNameVerifyStatus.Verified)
            {
                rejectReason = $"AppDomain 模块强名称签名校验失败 ({verifyStatus})";
                return false;
            }
        }

        return true;
    }

    public static object GetStatusSnapshot()
    {
        return new Dictionary<string, object?> { ["loaded"] = GetLoadedModuleIds(),
                ["danger_zone"] = _dangerZone != null,
                ["replay"] = _replay != null,
                ["display_kit"] = _displayKit != null,
                ["map"] = _map != null,
                ["slplayer"] = _slPlayer != null,
                ["webdav"] = _webDav != null,
                ["webdav_enabled"] = _webDav?.IsEnabled == true,
                ["reports"] = _reports != null };
    }

    /// <summary>路径是否属于危险区命名空间（/control/danger 或 /control/danger/*）。</summary>
    public static bool IsDangerZonePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string p = path!.Trim();
        return p.Equals(DangerZoneRootPath, StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith(DangerZonePrefixPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>仅需鉴权（任意有效 API Key）即可调用的探测端点：/control/danger/status 与 /control/whoami。</summary>
    public static bool IsAuthOnlyPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string p = path!.Trim();
        return p.Equals(DangerStatusPath, StringComparison.OrdinalIgnoreCase) ||
               p.Equals(WhoAmIPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>路径是否需要走危险区门控（危险区命名空间且不是仅需鉴权的探测端点）。</summary>
    public static bool RequiresDangerGate(string? path) =>
        IsDangerZonePath(path) && !IsAuthOnlyPath(path);

    /// <summary>路径是否属于文件管理命名空间（/control/files/*）。</summary>
    public static bool IsFileManagementPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        return path!.Trim().StartsWith(FilesPrefixPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>委托 DangerZone 模块评估危险区门控；模块未加载返回 503 module_not_loaded，模块异常时 fail-closed 返回 500。</summary>
    public static DangerGateResult EvaluateDangerGate(
        string path,
        Config? config,
        bool authenticated,
        bool isNativeTls,
        bool isRoot)
    {
        var dz = _dangerZone;
        if (dz == null)
        {
            string msg = Localization.BF(241,
                "SLDataAPI.Module.DangerZone");
            return new DangerGateResult(false, 503, CodeModuleNotLoaded, msg);
        }

        try
        {
            return dz.EvaluateGate(path, config, authenticated, isNativeTls, isRoot);
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI][ModuleHost] DangerZone EvaluateGate 异常（已 fail-closed 隔离）: {ex.Message}");
            return new DangerGateResult(false, 500, Localization.CodeInternalError, Localization.InternalError);
        }
    }

    public static bool IsLargeBodyDangerPathSafe(string? path)
    {
        var dz = _dangerZone;
        if (dz == null) return false;
        try { return dz.IsLargeBodyDangerPath(path); }
        catch (Exception ex)
        {
            Log.Warn($"[SLDataAPI][ModuleHost] DangerZone IsLargeBodyDangerPath 异常: {ex.Message}");
            return false;
        }
    }

    public static void TryRecordDangerAudit(
        string? actor,
        string? remoteIp,
        string path,
        string body,
        bool success,
        int status,
        string message)
    {
        var dz = _dangerZone;
        if (dz == null) return;
        try { dz.RecordAudit(actor, remoteIp, path, body, success, status, message); }
        catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] DangerZone RecordAudit 异常（已隔离）: {ex.Message}"); }
    }

    public static void TryRecordDangerGateDenial(
        DangerGateResult gate,
        string? actor,
        string? remoteIp,
        string path,
        string body)
    {
        var dz = _dangerZone;
        if (dz == null) return;
        try { dz.RecordGateDenial(gate, actor, remoteIp, path, body); }
        catch (Exception ex) { Log.Warn($"[SLDataAPI][ModuleHost] DangerZone RecordGateDenial 异常（已隔离）: {ex.Message}"); }
    }

    /// <summary>
    /// 统一构造模块/独立插件未加载时的 503 module_not_loaded JSON 响应。
    /// </summary>
    public static (int status, string json) BuildModuleNotLoadedResponse(string moduleName, string? endpoint = null)
    {
        string msg = Localization.BF(242,
            moduleName);

        string json = JsonConvert.SerializeObject(new ControlResponse
        {
            success = false,
            message = msg,
            code = CodeModuleNotLoaded,
            data = new Dictionary<string, object?> { ["code"] = CodeModuleNotLoaded,
                ["module"] = moduleName,
                ["endpoint"] = endpoint ?? "" },
        });
        return (503, json);
    }

    /// <summary>
    /// 尝试将只读查询（如 /get_hitbox_stats）通过 PluginEndpointRegistry 桥接转发到独立插件路由。
    /// </summary>
    public static bool TryBridgeExternalRoute(
        string[] candidatePluginIds,
        string routePath,
        out int status,
        out string json) =>
        TryBridgeExternalRoute(candidatePluginIds, routePath, query: null, out status, out json);

    /// <summary>
    /// 尝试将带查询串的只读查询通过 PluginEndpointRegistry 桥接转发到独立插件路由；
    /// 已注册但缺少目标路由时继续探测下一候选 ID，主线程超时返回 504 而非误报 module_not_loaded。
    /// </summary>
    public static bool TryBridgeExternalRoute(
        string[] candidatePluginIds,
        string routePath,
        string? query,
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

            var dispatched = MainThreadExecutor.RunOnMainThread(
                () => PluginEndpointRegistry.HandleRouteOnMainThread(pluginId, routePath, query),
                out Exception? dispatchEx,
                timeoutMs: PluginEndpointRegistry.RouteTimeoutMs);

            if (dispatchEx != null)
            {
                Log.Warn($"[SLDataAPI] 外部插件路由桥接超时或异常 {pluginId}/{routePath}: {dispatchEx.Message}");
                status = 504;
                json = JsonConvert.SerializeObject(new ControlResponse
                {
                    success = false,
                    message = Localization.B(40),
                    code = Localization.CodeTimeout,
                });
                return true;
            }

            if (dispatched.status == 404)
                continue;

            if (dispatched.status == 204)
            {
                status = 200;
                json = "{\"lang\":\"" + Localization.Language + "\"}";
                return true;
            }

            if (dispatched.status > 0)
            {
                string body = string.IsNullOrEmpty(dispatched.json) ? "{}" : dispatched.json;
                status = ResolveBridgedRouteStatus(dispatched.status, body);
                json = body;
                return true;
            }
        }
        return false;
    }

    internal static int ResolveBridgedRouteStatus(int rawStatus, string? body)
    {
        if (rawStatus != 200 || string.IsNullOrWhiteSpace(body))
            return rawStatus;

        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(body!);
            if (token is Newtonsoft.Json.Linq.JObject obj &&
                obj["success"] is Newtonsoft.Json.Linq.JValue sv &&
                sv.Value is bool ok && !ok)
            {
                string code = obj["code"] is Newtonsoft.Json.Linq.JValue cv && cv.Value is string s ? s : "";
                if (string.Equals(code, Localization.CodeInvalidArgument, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, Localization.CodeBadRequest, StringComparison.OrdinalIgnoreCase))
                    return 400;
                if (string.Equals(code, Localization.CodeNotFound, StringComparison.OrdinalIgnoreCase))
                    return 404;
                if (string.Equals(code, Localization.CodeForbidden, StringComparison.OrdinalIgnoreCase))
                    return 403;
            }
        }
        catch { }

        return rawStatus;
    }
}
