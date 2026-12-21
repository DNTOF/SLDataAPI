// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Features.Wrappers;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;
using LabApi.Loader.Features.Yaml;
using MEC;
using SLDataAPI.Auth;
using SLDataAPI.Capture;
using SLDataAPI.Control;
using SLDataAPI.Integrations;
using SLDataAPI.Modules;
using SLDataAPI.Services;

namespace SLDataAPI;

public class Plugin : LabApi.Loader.Features.Plugins.Plugin<Config>
{
    public static Plugin? Instance;
    private HttpServer? server;
    private string _configDir = "";
    internal string ConfigDir => _configDir;
    private volatile bool _enabledOnce;

    public override string Name => "SLDataAPI";
    public override string Description => "通过 HTTP API 向外部（WebUI / 机器人）提供服务器数据采集与远程控制能力（LabAPI 原生插件，v2.6.5-preview）";
    public override string Author => "DNT_OF";
    public override Version Version => new Version(2, 6, 5);
    public override Version RequiredApiVersion => new Version(2, 0, 0);

    private string? GetSelfFilePathSafe()
    {
        try { return FilePath; }
        catch { return null; }
    }

    public override void Enable()
    {
        Instance = this;

        // 接口输出语言：必须在任何 HTTP / WS 服务启动前生效。
        // zh-CN（默认）保持所有既有中文字段逐字不变；非法值回退 zh-CN 并告警。
        if (!Localization.SetLanguage(Config.Language))
        {
            Log.Warn($"配置 language 值非法: \"{Config.Language}\"（仅支持 zh-CN / en），本次按 zh-CN 处理。");
        }

        // 控制台日志降噪（聚合摘要 / 告警限频）；必须先于任何 HTTP / WS 服务启动
        LogNoiseService.Init();

        // 操作系统级目录与敏感文件权限收紧告警回调（不附加重复 [SLDataAPI] 前缀）
        PathPermissionHardener.WarnLogger = msg => Log.Warn(msg);

        LabApi.Events.Handlers.ServerEvents.WaitingForPlayers += OnWaitingForPlayers;
        LabApi.Events.Handlers.ServerEvents.RoundStarted    += OnRoundStarted;
        LabApi.Events.Handlers.ServerEvents.RoundEnded      += OnRoundEnded;
        LabApi.Events.Handlers.PlayerEvents.Joined             += OnPlayerJoined;
        LabApi.Events.Handlers.PlayerEvents.Left               += OnPlayerLeft;
        LabApi.Events.Handlers.PlayerEvents.Death              += OnPlayerDeath;
        LabApi.Events.Handlers.PlayerEvents.InteractedElevator += OnInteractedElevator;
        LabApi.Events.Handlers.PlayerEvents.InteractedDoor     += OnInteractedDoor;
        // WS 事件流扩展（封禁/踢出/波次/去污/核弹/发电机/收容播报/逃脱/角色变化/举报；仅低频事件）
        WsEventBridge.Register();

        // 节日门控测试钩子：仅当设置了环境变量时生效，且只会把节日功能判为“未开启”，不会放宽游戏限制
        try
        {
            string? holidayOverride = Environment.GetEnvironmentVariable(HolidayGate.OverrideEnvVar);
            if (!string.IsNullOrWhiteSpace(holidayOverride))
            {
                if (HolidayGate.SetTestOverride(holidayOverride))
                    Log.Warn($"测试钩子 {HolidayGate.OverrideEnvVar}={HolidayGate.TestOverride}：节日门控按该节日模拟判定（只收紧不放宽），勿用于生产服。");
                else
                    Log.Warn($"忽略无效的 {HolidayGate.OverrideEnvVar} 值（支持 None / Christmas / Halloween / AprilFools）。");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"读取 {HolidayGate.OverrideEnvVar} 失败（忽略）: {ex.Message}");
        }

        // 命令输出捕获（patch ServerConsole.AddLog）
        CommandOutputCapture.Init();


        ValidateConfigFileIntegrity();
        ValidateControlConfig();

        // 启动时一次性绑定的设置（control_transport 等）：热重载后仍按此快照运行，直到重启
        RuntimeSettings.Capture(Config);

        // 仓内模块宿主将在配置目录解析完成后自动发现并初始化全部模块（DangerZone / Replay / DisplayKit / WebDav）

        // 适配插件写操作开关（默认开启）：discovery 是否列出适配插件 actions；启动时明确打印，避免"以为开了其实没开"
        SLDataAPI.Integrations.PluginEndpointRegistry.ActionsEnabled = Config.AdaptedPluginActions;

        bool dataPlaneOk = ControlAuth.IsAcceptableVerifyToken(Config.VerifyToken);
        if (!dataPlaneOk)
        {
            string why = ControlAuth.DescribeVerifyTokenRejection(Config.VerifyToken);
            Log.Error(
                "verify_token 未通过 fail-closed 校验（" + why + "）。" +
                "必须设置强随机值（长度≥8，同时含大写/小写/数字/特殊符号，且不得为出厂默认 your_secret_token）。" +
                (Config.ControlEnabled
                    ? "数据口（/get_sl_data 等）将拒绝服务；HTTP 端口仅在控制面需要时绑定。"
                    : "本次不会绑定数据 HTTP 监听。"));
        }

        // 数据接口 token 的引号检测（控制 token 的检测在 ValidateControlConfig，更严格：直接禁用）
        if (ContainsQuoteChar(Config.VerifyToken))
            Log.Warn("VerifyToken 中检测到引号字符（可能是从聊天软件复制的弯引号 ‘ ’ “ ”）——" +
                     "引号会被当作 token 内容导致鉴权失败，请删除引号后重启服务器。");

        // 插件配置目录（configs/<port>/SLDataAPI/）：TLS 证书、举报、API Key、审计日志共用
        string reportConfigDir = "";
        try { reportConfigDir = Path.GetDirectoryName(ConfigurationLoader.GetConfigPath(this, ConfigFileName)) ?? ""; } catch { /* 目录获取失败则按禁用处理 */ }

        // 自签 TLS（contract v1）：必须在 HTTP / 语音监听启动前完成证书加载/生成
        _configDir = reportConfigDir;

        // 后台异步从 GitHub Releases 拉取当前平台对应的 Setting 配置助手（幂等，不阻塞主线程，异常兜底）
        SettingToolFetcher.StartBackgroundFetch(
            _configDir,
            warnLog: msg => Log.Warn(msg),
            infoLog: msg => Log.Info(msg),
            debugLog: msg => Log.Debug(msg));

        TlsCertificateService.Init(Config.TlsMode, reportConfigDir); // TLS 状态在启动横幅中统一展示（指纹仅 developer_mode）

        // 审计日志服务与受保护审计文件守卫：必须在 HTTP 服务接受请求前初始化，避免启动竞态
        // 控制操作审计日志（v2.5.5-preview 推出，代号 Everest C1）：主动侵入性操作记录，默认开启
        ControlLogService.Init(Config.ControlLogEnabled, Config.ControlLogMaxRecords, reportConfigDir);

        // 升级迁移：在模块发现之前按历史审计日志补齐缺失模块，使本次启动即可加载
        string? pluginBaseDir = TryGetDirectoryNameSafe(GetSelfFilePathSafe());
        try
        {
            string replayDir = ResolveReplayDirGuess(reportConfigDir);
            ModuleAuditMigration.RunOnStartup(
                Config.AutoInstallModulesFromAudit,
                reportConfigDir,
                pluginBaseDir,
                Version.ToString(),
                informationalVersion: typeof(Plugin).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                replayDir: replayDir,
                warnLog: msg => Log.Warn(msg),
                infoLog: msg => Log.Info(msg));
        }
        catch (Exception ex)
        {
            Log.Warn($"审计日志模块迁移失败（不影响启动）: {ex.Message}");
        }

        // 自动发现并初始化全部仓内模块（DangerZone / Replay / DisplayKit / WebDav / Map / SlPlayer / Reports）
        SLDataApiModuleHost.DiscoverAndInitialize(new SLDataApiModuleContext(Config, reportConfigDir, Version.ToString()), pluginBaseDir);

        // 可信代理集合：先于 IP 封禁服务与 HTTP/语音监听启动，确保首包即按 trusted_proxies 正确识别客户端 IP 并豁免代理自身
        TrustedProxyPolicy.SetRuntimeTrustedProxies(
            Config.TrustedProxies,
            invalid => Log.Warn($"配置 trusted_proxies 包含无效 IP/CIDR 条目，已忽略: {invalid}"));

        // API Key 与 IP 暴力破解封禁存储：先于文件守卫注册与 HTTP/语音监听启动，保证首包即生效且目录路径已就绪
        ApiKeyService.Init(reportConfigDir);
        IpBanService.Init(reportConfigDir);

        // 原子注册全部受保护路径与目录至 AuditFileGuard（审计日志、插件 DLL、TLS 证书/私钥、ip-bans.json、配置/数据目录、录音/回放/暂存目录）
        RegisterAuditFileGuardPaths(Config);

        // 尽最大努力收紧 SLDataAPI 专用目录与敏感文件的操作系统级权限（Windows NTFS ACL / Unix 0700 & 0600）
        HardenOwnedFileSystemPaths();

        // 弱/默认 verify_token：不绑定 HTTP，除非控制面已启用（同端口还要伺候 /control）。
        if (dataPlaneOk || Config.ControlEnabled)
        {
            server = new HttpServer(Config.HttpPort, Config);
            try
            {
                server.Start();
            }
            catch (Exception ex)
            {
                // X-03：端口绑定失败（被占用/权限）时明确报错并跳过 HTTP 相关初始化，
                // 其余功能（语音/采集/更新）继续——避免插件"半死"状态且无日志
                Log.Error($"HTTP 服务启动失败（端口 {Config.HttpPort} 可能被占用）: {ex.Message} —— 数据/控制接口不可用，其余功能继续");
                server = null;
            }
        }
        else
        {
            server = null;
        }

        // 语音转发（v2.3）：独立 WebSocket 端口，API Key 鉴权
        // 语音流与多轨录音已独立拆分为公开插件 EchoExpress，通过 PluginEndpointRegistry 桥接

        // 日志空间使用周期监控（每 60s 扫描五分类，状态变化时向已鉴权 /ws/control 会话推送 logs.size_warning）
        LogUsageService.Init(Config, reportConfigDir);

        // EchoExpress 录音占用状态桥接：状态跃迁（超限 / 恢复）时向有权读取 /control/logs/status 的 /ws/control 会话推送 recordings.size_warning
        RecordingUsageBridge.Changed -= OnRecordingUsageBridgeChanged;
        RecordingUsageBridge.Changed += OnRecordingUsageBridgeChanged;



        // 插件启用时立即采集一次真实数据，并启动定时循环
        DataCollector.InitData(Config.PushIntervalSeconds);

        if (Config.AutoUpdateCheck)
            UpdateChecker.Start(Version, Config.AutoUpdateInstall, Config.AutoUpdateCheckIntervalHours, reportConfigDir);

        LogStartupBanner(dataPlaneOk);
        _enabledOnce = true;
    }

    /// <summary>
    /// 启动横幅版本行：运行时反射探测 LabAPI 版本（LabApiProperties，不可用时回退已加载 LabApi 程序集元数据）
    /// 与 SCP:SL 游戏版本（GameCore.Version）；任一探测失败显示“未知”。任何异常都不影响插件启用。
    /// </summary>
    private string ProbeBannerVersionText()
    {
        GameVersionSnapshot? snap = null;
        try
        {
            snap = GameVersionInfo.ProbeCurrentRuntime();
        }
        catch { /* 探测失败按未知处理 */ }

        string pluginVer = GameVersionInfo.ReadAssemblyVersion(typeof(Plugin).Assembly);
        if (string.IsNullOrEmpty(pluginVer))
            pluginVer = Version.ToString(3);

        return StartupBannerContent.FormatVersionText(pluginVer, snap);
    }

    /// <summary>
    /// 启动横幅：'=' 画框的紧凑信息块，逐行一次日志调用（保证每行前缀一致、框体对齐）。
    /// developer_mode: false 时只含精简事实（不含完整指纹与长路径）；true 时追加完整细节，长值在框内换行。
    /// </summary>
    private void LogStartupBanner(bool dataPlaneOk)
    {
        try
        {
            var tlsMode = TlsCertificateService.Mode;
            var dzBanner = SLDataApiModuleHost.DangerZone?.GetBannerInfo(Config) ?? new DangerZoneBannerInfo();
            var echoExpress = EchoExpressBannerProbe.Capture();
            var facts = new BannerFacts
            {
                VersionText = ProbeBannerVersionText(),
                DeveloperMode = Config.DeveloperMode,
                Language = Localization.Language,
                ControlEnabled = Config.ControlEnabled,
                ControlTransport = RuntimeSettings.ControlTransport,
                HttpPort = Config.HttpPort,
                HttpBound = server != null,
                DataPlaneOk = dataPlaneOk,
                TlsMode = TlsPolicy.ToConfigString(tlsMode),
                TlsHasCertificate = TlsCertificateService.Current != null,
                TlsFingerprint = TlsCertificateService.Fingerprint ?? "",
                VoiceEnabled = echoExpress.Loaded && echoExpress.VoiceEnabled,
                VoicePort = echoExpress.Loaded ? echoExpress.VoicePort : 0,
                RecordEnabled = echoExpress.Loaded && echoExpress.RecordEnabled,
                RecordMaxRounds = echoExpress.Loaded ? echoExpress.RecordMaxRounds : 0,
                ReplayEnabled = Config.RoundReplay,
                ReplayMaxRounds = SLDataApiModuleHost.Replay?.ClampMaxRounds(Config.ReplayMaxRounds) ?? Config.ReplayMaxRounds,
                ReplayMaxFrameBytes = SLDataApiModuleHost.Replay?.ClampMaxFrameBytes(Config.ReplayMaxFrameBytes) ?? Config.ReplayMaxFrameBytes,
                DangerEnabled = Config.DangerZoneEnabled,
                DangerFiles = Config.DangerFilesEnabled,
                DangerTerminal = Config.DangerTerminalEnabled,
                DangerRecordings = Config.DangerRecordingsEnabled,
                DangerPlugins = Config.DangerPluginsEnabled,
                DangerReplays = Config.DangerReplaysEnabled,
                AdaptedActionsEnabled = Config.AdaptedPluginActions,
                FileRootWsEnabled = Config.FileRootWs,
                FileRootConfigured = !string.IsNullOrWhiteSpace(Config.FileRoot),
                WebdavEnabled = Config.WebdavUploadEnabled,
                ApiKeyCount = ApiKeyService.KeyCount,
                ApiKeyPath = ApiKeyService.ConfigPath ?? "",
                ConfigDir = _configDir,
                VoiceRecordDir = "",
                ReplayDir = SLDataApiModuleHost.Replay?.EffectiveDir ?? "",
                ControlLogPath = ControlLogService.FilePath,
                TerminalAuditPath = dzBanner.TerminalAuditPath,
                DangerAuditPath = dzBanner.DangerAuditPath,
                TerminalShell = dzBanner.TerminalShell,
                TerminalEncoding = dzBanner.TerminalEncoding,
                TerminalMaxSessions = dzBanner.TerminalMaxSessions,
                TerminalExecTimeoutSeconds = dzBanner.TerminalExecTimeoutSeconds,
                TerminalIdleTimeoutSeconds = dzBanner.TerminalIdleTimeoutSeconds,
                TerminalMaxSessionSeconds = dzBanner.TerminalMaxSessionSeconds,
                TerminalMaxOutputBytes = dzBanner.TerminalMaxOutputBytes,
                DangerMaxWholeFileBytes = dzBanner.DangerMaxWholeFileBytes > 0 ? dzBanner.DangerMaxWholeFileBytes : Config.DangerMaxWholeFileBytes,
                DangerMaxChunkBytes = dzBanner.DangerMaxChunkBytes > 0 ? dzBanner.DangerMaxChunkBytes : Config.DangerMaxChunkBytes,
                DangerMaxBodyBytes = dzBanner.DangerMaxBodyBytes > 0 ? dzBanner.DangerMaxBodyBytes : Config.DangerMaxBodyBytes,
                DangerPluginMaxBytes = dzBanner.DangerPluginMaxBytes > 0 ? dzBanner.DangerPluginMaxBytes : Config.DangerPluginMaxBytes,
                DangerRecordingChunkBytes = dzBanner.DangerRecordingChunkBytes > 0 ? dzBanner.DangerRecordingChunkBytes : Config.DangerRecordingChunkBytes,
                LogSummaryIntervalMinutes = Config.LogSummaryIntervalMinutes,
                LogThrottleSeconds = Config.LogThrottleSeconds,
            };

            foreach (string line in StartupBannerContent.Render(facts))
                Log.Info(line);
        }
        catch (Exception ex)
        {
            // 横幅只是展示，任何异常都不得影响插件启用
            Log.Warn($"启动横幅生成失败（忽略）: {ex.Message}");
        }
    }

    /// <summary>
    /// 覆盖 LabAPI 的 <c>LoadConfigs</c>：<c>labapi reload configs</c> 会换掉 <c>Config</c> 实例。
    /// 这里在换配置之后对比差异：危险区闸门 / 子开关 / 限额 / 终端 / 日志降噪等热生效，
    /// 端口、TLS、传输方式等启动时一次性绑定的设置仍需重启，并在日志里点名。
    /// </summary>
    public override void LoadConfigs()
    {
        Config? before = _enabledOnce ? Config : null;
        base.LoadConfigs();

        if (before == null || !_enabledOnce)
            return;

        try
        {
            ApplyConfigReload(before, Config);
        }
        catch (Exception ex)
        {
            Log.Error($"配置热重载处理异常（已兜底，部分改动可能需要重启）: {ex}");
        }
    }

    private void RegisterAuditFileGuardPaths(Config? cfg)
    {
        string? selfAssemblyLocation = null;
        try { selfAssemblyLocation = typeof(Plugin).Assembly.Location; } catch { /* 字节加载可能为空 */ }

        string? defaultDataDir = null;
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
                defaultDataDir = Path.Combine(appData, "SCP Secret Laboratory", "SLDataAPI");
        }
        catch { /* ignore */ }

        string terminalAuditPath = SLDataApiModuleHost.DangerZone?.GetTerminalAuditLogPath(Config, _configDir) ?? "";
        string dangerAuditPath = SLDataApiModuleHost.DangerZone?.GetDangerAuditLogPath(Config, _configDir) ?? "";
        if (!string.IsNullOrWhiteSpace(terminalAuditPath))
            AuditFileGuard.RegisterStickyAuditPath(terminalAuditPath);
        if (!string.IsNullOrWhiteSpace(dangerAuditPath))
            AuditFileGuard.RegisterStickyAuditPath(dangerAuditPath);

        var protectedPaths = new System.Collections.Generic.List<string?>
        {
            ControlLogService.FilePath,
            terminalAuditPath,
            dangerAuditPath,
            GetSelfFilePathSafe(),
            selfAssemblyLocation,
            TlsCertificateService.PfxPath,
            TlsCertificateService.PasswordPath,
            TryReadOptionalConfigPath(cfg, "TlsCertPath"),
            TryReadOptionalConfigPath(cfg, "TlsKeyPath"),
            IpBanService.FilePath,
        };
        foreach (string modDll in SLDataApiModuleHost.GetLoadedModuleAssemblyPaths())
            protectedPaths.Add(modDll);

        string? pluginModulesDir = null;
        string? selfDir = TryGetDirectoryNameSafe(GetSelfFilePathSafe()) ?? TryGetDirectoryNameSafe(selfAssemblyLocation);
        if (!string.IsNullOrWhiteSpace(selfDir))
            pluginModulesDir = Path.Combine(selfDir!, "modules");

        var protectedDirs = new[]
        {
            SLDataApiModuleHost.Replay?.EffectiveDir ?? "",
            SLDataApiModuleHost.DangerZone?.GetPluginStagingDir(_configDir) ?? "",
            ApiKeyService.ConfigDirectory,
            _configDir,
            defaultDataDir,
            pluginModulesDir,
        };

        AuditFileGuard.ReplaceRegistrations(protectedPaths, protectedDirs);
    }

    private void HardenOwnedFileSystemPaths()
    {
        string? defaultDataDir = null;
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
                defaultDataDir = Path.Combine(appData, "SCP Secret Laboratory", "SLDataAPI");
        }
        catch { /* ignore */ }

        string controlLogPath = ControlLogService.FilePath;
        string terminalAuditPath = SLDataApiModuleHost.DangerZone?.GetTerminalAuditLogPath(Config, _configDir) ?? "";
        string dangerAuditPath = SLDataApiModuleHost.DangerZone?.GetDangerAuditLogPath(Config, _configDir) ?? "";
        string dangerUploadIndexPath = SLDataApiModuleHost.DangerZone?.GetDangerUploadIndexPath(_configDir) ?? "";
        string tlsPfxPath = TlsCertificateService.PfxPath;
        string tlsPwdPath = TlsCertificateService.PasswordPath;

        var candidateDirs = new[]
        {
            ApiKeyService.ConfigDirectory,
            _configDir,
            defaultDataDir,
            TryGetDirectoryNameSafe(controlLogPath),
            TryGetDirectoryNameSafe(terminalAuditPath),
            TryGetDirectoryNameSafe(dangerAuditPath),
            TryGetDirectoryNameSafe(tlsPfxPath),
            TryGetDirectoryNameSafe(tlsPwdPath),
            SLDataApiModuleHost.Replay?.EffectiveDir ?? "",
            SLDataApiModuleHost.DangerZone?.GetPluginStagingDir(_configDir) ?? "",
        };

        var candidateFiles = new[]
        {
            ApiKeyService.ConfigPath,
            IpBanService.FilePath,
            tlsPfxPath,
            tlsPwdPath,
            controlLogPath,
            terminalAuditPath,
            dangerAuditPath,
            dangerUploadIndexPath,
        };

        PathPermissionHardener.HardenAll(
            candidateDirs,
            candidateFiles,
            scanDedicatedDirectoriesForSensitiveFiles: true);
    }

    private static string? TryGetDirectoryNameSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try { return Path.GetDirectoryName(path!.Trim()); }
        catch { return null; }
    }

    private static string ResolveReplayDirGuess(string? configDir)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(configDir))
            {
                string local = Path.Combine(configDir, "Replays");
                if (Directory.Exists(local))
                    return local;
                string? parent = Path.GetDirectoryName(configDir);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    string sibling = Path.Combine(parent, "Replays");
                    if (Directory.Exists(sibling))
                        return sibling;
                }
            }

            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory", "SLDataAPI", "Replays");
            return Directory.Exists(fallback) ? fallback : "";
        }
        catch
        {
            return "";
        }
    }

    private static string? TryReadOptionalConfigPath(Config? cfg, string propertyName)
    {
        if (cfg == null)
            return null;
        try
        {
            var prop = typeof(Config).GetProperty(propertyName);
            if (prop != null && prop.PropertyType == typeof(string))
            {
                string? val = prop.GetValue(cfg) as string;
                return string.IsNullOrWhiteSpace(val) ? null : val!.Trim();
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private void ApplyConfigReload(Config before, Config after)
    {
        // 热重载同步重读 apikey.config（若存在手工吊销/降权/改过期时间，立即触发 KeysChanged 并断开失效 WS 会话）
        if (!string.IsNullOrEmpty(ApiKeyService.ConfigPath))
            ApiKeyService.Reload();

        // 即使配置键无差异，热重载时也异步重扫录音目录总大小并刷新文件守卫注册

        ConfigReloadResult diff = ConfigReloadDiff.Compare(before, after, RuntimeSettings.Startup);
        if (!diff.HasChanges)
        {
            RegisterAuditFileGuardPaths(after);
            HardenOwnedFileSystemPaths();
            Log.Info(Localization.B(0));
            return;
        }

        if (diff.Applied.Contains("language") && !Localization.SetLanguage(after.Language))
            Log.Warn($"配置 language 值非法: \"{after.Language}\"（仅支持 zh-CN / en），已保持原语言。");

        if (diff.Applied.Contains("trusted_proxies"))
        {
            TrustedProxyPolicy.SetRuntimeTrustedProxies(
                after.TrustedProxies,
                invalid => Log.Warn($"配置 trusted_proxies 包含无效 IP/CIDR 条目，已忽略: {invalid}"));
        }

        SLDataAPI.Integrations.PluginEndpointRegistry.ActionsEnabled = after.AdaptedPluginActions;

        if (!after.ControlEnabled)
        {
            WsControlService.DisconnectAll(ApiKeySessionPolicy.InvalidatedWsCloseCode, Localization.B(42));
        }

        SLDataApiModuleHost.NotifyConfigReloaded(before, after, diff.Applied, _configDir);
        RegisterAuditFileGuardPaths(after);

        HardenOwnedFileSystemPaths();

        if (diff.Applied.Count > 0)
        {
            Log.Info(Localization.BF(1,
                diff.Applied.Count, string.Join(", ", diff.Applied)));
        }

        if (diff.RestartRequired.Count > 0)
        {
            Log.Warn(Localization.BF(2,
                diff.RestartRequired.Count, string.Join(", ", diff.RestartRequired)));
        }
    }
    public override void Disable()
    {
        if (!_enabledOnce)
        {
            Instance = null;
            return;
        }

        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.ServerEvents.WaitingForPlayers -= OnWaitingForPlayers);
        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.ServerEvents.RoundStarted    -= OnRoundStarted);
        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.ServerEvents.RoundEnded      -= OnRoundEnded);
        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.PlayerEvents.Joined             -= OnPlayerJoined);
        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.PlayerEvents.Left               -= OnPlayerLeft);
        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.PlayerEvents.Death              -= OnPlayerDeath);
        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.PlayerEvents.InteractedElevator -= OnInteractedElevator);
        SafeUnsubscribeEvent(() => LabApi.Events.Handlers.PlayerEvents.InteractedDoor     -= OnInteractedDoor);

        SafeUnsubscribeEvent(WsEventBridge.Unregister);
        HolidayGate.SetTestOverride(null);

        SLDataApiModuleHost.ShutdownAll();
        server?.Stop();
        ControlController.ClearPluginStaged(); // X-05：插件重载后清空启停暂存
        ControlController.ResetCassieGuard();  // 重置 CASSIE 限频窗口
        SLDataAPI.Integrations.PluginEndpointRegistry.ActionsEnabled = false;
        RecordingUsageBridge.Changed -= OnRecordingUsageBridgeChanged;
        RecordingUsageBridge.Clear();
        LogUsageService.Stop();
        WsControlService.ShutdownAll();
        ApiKeyService.Shutdown();
        TrustedProxyPolicy.SetRuntimeTrustedProxies(null);
        AuditFileGuard.ClearRegisteredPaths();
        DataCollector.StopTimer();
        UpdateChecker.Stop();
        SettingToolFetcher.Stop();
        CommandOutputCapture.Shutdown();

        _enabledOnce = false;
        LogNoiseService.Stop();
        PathPermissionHardener.WarnLogger = null;

        Instance = null;
    }

    private static void SafeUnsubscribeEvent(Action unsubscribe)
    {
        try { unsubscribe(); }
        catch { /* 停用阶段逐项退订兜底，避免单项异常阻断端口/协程/补丁清理 */ }
    }

    private static void OnRecordingUsageBridgeChanged(JObject payload)
    {
        try
        {
            WsControlService.BroadcastRecordingUsageWarning(payload);
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] 广播 {RecordingUsageBridge.WsEventName} 异常（忽略）: {ex.Message}");
        }
    }

    // ────────────── WS 事件流推送（订阅了事件的会话实时接收） ──────────────

    private void OnPlayerJoined(PlayerJoinedEventArgs ev)
    {
        var p = ev.Player;
        WsControlService.BroadcastEvent("player_joined", new JObject
        {
            ["nickname"] = p.Nickname ?? "?",
            ["userid"] = p.UserId ?? "",
        });
        SLDataApiModuleHost.OnPlayerJoined(p);
    }

    private void OnPlayerLeft(PlayerLeftEventArgs ev)
    {
        var p = ev.Player;
        WsControlService.BroadcastEvent("player_left", new JObject
        {
            ["nickname"] = p.Nickname ?? "?",
            ["userid"] = p.UserId ?? "",
        });
        SLDataApiModuleHost.OnPlayerLeft(p);
    }

    private void OnPlayerDeath(PlayerDeathEventArgs ev)
    {
        try
        {
            var p = ev.Player;
            var d = new JObject
            {
                ["nickname"] = p.Nickname ?? "?",
                ["userid"] = p.UserId ?? "",
                ["old_role"] = ev.OldRole.ToString(),
            };
            if (ev.Attacker != null)
            {
                d["attacker_nickname"] = ev.Attacker.Nickname ?? "?";
                d["attacker_userid"] = ev.Attacker.UserId ?? "";
            }
            var causeInfo = DamageCauseInfo.DescribeDamageHandler(ev.DamageHandler);
            if (!string.IsNullOrEmpty(causeInfo.HandlerType))
                d["damage_type"] = causeInfo.HandlerType;
            d["death_cause_code"] = causeInfo.CauseCode;
            if (!string.IsNullOrEmpty(causeInfo.DetailCode))
                d["death_cause_detail"] = causeInfo.DetailCode;
            string localizedCause = DamageCauseInfo.FormatLocalizedDeathCause(causeInfo);
            if (!string.IsNullOrEmpty(localizedCause))
                d["death_cause"] = localizedCause;
            WsControlService.BroadcastEvent("player_died", d);
        }
        catch (Exception ex)
        {
            // 事件链保护：推送失败只丢事件，不得影响游戏回合流程
            Log.Debug($"Death 事件推送异常（忽略）: {ex.Message}");
        }
    }

    private void OnInteractedElevator(PlayerInteractedElevatorEventArgs ev)
    {
        try
        {
            var p = ev.Player;
            WsControlService.BroadcastEvent("elevator_used", new JObject
            {
                ["nickname"] = p.Nickname ?? "?",
                ["userid"] = p.UserId ?? "",
                ["elevator_group"] = ev.Elevator?.Group.ToString() ?? "?",
            });
        }
        catch (Exception ex)
        {
            Log.Debug($"InteractedElevator 事件推送异常（忽略）: {ex.Message}");
        }
    }

    private void OnInteractedDoor(PlayerInteractedDoorEventArgs ev)
    {
        try
        {
            var p = ev.Player;
            WsControlService.BroadcastEvent("door_opened", new JObject
            {
                ["nickname"] = p.Nickname ?? "?",
                ["userid"] = p.UserId ?? "",
                ["door"] = ev.Door?.DoorName.ToString() ?? "?",
                ["can_open"] = ev.CanOpen,
            });
        }
        catch (Exception ex)
        {
            Log.Debug($"InteractedDoor 事件推送异常（忽略）: {ex.Message}");
        }
    }



    /// <summary>
    /// 启动时校验控制接口配置。2.6：ControlToken 已废弃（警告后忽略）；
    /// 连接方式仅接受 http / ws（非法值回落 http）——只影响运行时状态，不改写配置文件。
    /// </summary>
    private void ValidateControlConfig()
    {
        if (!string.IsNullOrEmpty(Config.ControlToken))
        {
            Log.Warn(
                "control_token 已在 v2.6.0（代号 PEAK）废弃，不再用于鉴权。" +
                "请改用 apikey.config + 命令 sldataapi apikey create；该字段将被忽略。");
        }

        if (!Config.ControlEnabled)
            return;

        string transport = (Config.ControlTransport ?? "http").Trim().ToLowerInvariant();
        if (transport != "http" && transport != "ws")
        {
            Log.Warn(
                $"ControlTransport 值非法: \"{Config.ControlTransport}\"" +
                "（仅支持 http / ws，二选一硬互斥），本次运行按 http 处理。");
            transport = "http";
        }
        Config.ControlTransport = transport;
    }

    /// <summary>
    /// token 值是否包含引号字符（ASCII 单双引号或弯引号 ‘ ’ “ ”）。
    /// 弯引号不是 YAML 引号语法，会被 YamlDotNet 当作普通字符并入 token 值，
    /// 表现为"配置看着对、格式校验通过、鉴权却必败且无任何日志"。
    /// </summary>
    private static bool ContainsQuoteChar(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return false;
        foreach (char c in s!) // net48 参考程序集缺 NotNullWhen 注解，编译器无法收窄，这里已判空
        {
            if (c == '\'' || c == '"' || c == '\u2018' || c == '\u2019' || c == '\u201C' || c == '\u201D')
                return true;
        }
        return false;
    }

    /// <summary>
    /// 配置文件完整性自检：用 LabAPI 同款反序列化器重读一遍配置文件。
    /// LabAPI 的 LoadConfigs 在任何值格式错误（布尔加引号变字符串 / Tab 缩进 / 行尾杂字符等）时，
    /// 会把【整个文件】静默回退到默认值且控制台无任何报错——鉴权失败、接口"未启用"
    /// 却找不到原因基本都是这个。这里把 YamlDotNet 的精确错误（含行号）暴露出来。
    /// </summary>
    private void ValidateConfigFileIntegrity()
    {
        try
        {
            string? path = ConfigurationLoader.GetConfigPath(this, ConfigFileName);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return; // 尚未生成配置文件（首次启动），属正常

            string text = File.ReadAllText(path);
            try
            {
                YamlConfigParser.Deserializer.Deserialize<Config>(text);
            }
            catch (Exception ex)
            {
                string detail = ex.Message.Replace("\n", " ");

                // YAML 特殊字符识别：token/路径以 * & ! 开头会被当成别名/锚点/tag——
                // * 开头直接解析失败，& 和 ! 开头值被吞成空（零报错）。给可读的排查提示
                if (detail.IndexOf("anchor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    detail.IndexOf("alias", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    detail.IndexOf("tag", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    detail += " —— 疑似配置值含有 YAML 特殊字符" +
                              "（token 以 * / & / ! 开头会被当作别名/锚点/tag），" +
                              "请用 ASCII 双引号包裹该值，如 control_token: \"你的token\"";
                }

                Log.Error(
                    "配置文件解析失败！LabAPI 已静默回退到全部默认值（当前正以默认配置运行，" +
                    $"鉴权必然失败）。请修正配置文件后重启服务器。错误位置：{detail}");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"配置自检异常（忽略）: {ex.Message}");
        }
    }

    private void OnWaitingForPlayers()
    {
        SLDataApiModuleHost.OnWaitingForPlayers();
        DataCollector.UpdateDataNow();
        Log.Info("SLDataAPI: Waiting for players.");
    }

    private void OnRoundStarted()
    {
        try
        {
            DataCollector.UpdateDataNow();
            SLDataApiModuleHost.OnRoundStarted();
            WsControlService.BroadcastEvent("round_started", new JObject
            {
                ["started_at"] = DateTime.UtcNow.ToString("o"),
            });
            Log.Info("SLDataAPI: Round started.");
        }
        catch (Exception ex)
        {
            // ★ 事件链保护：LabAPI 事件分发无 try-catch（InvokeEvent 裸调用），
            //   任何异常都会传播回游戏回合开始流程，导致回合初始化中断、
            //   玩家状态错乱（0 血/未注册/RA 查不到）——这里兜底并记录
            Log.Error($"RoundStarted 处理器异常（已兜底）: {ex}");
        }
    }

    private void OnRoundEnded(RoundEndedEventArgs ev)
    {
        try
        {
            DataCollector.UpdateDataNow();
            SLDataApiModuleHost.OnRoundEnded();
            WsControlService.BroadcastEvent("round_ended", new JObject
            {
                ["leading_team"] = ev.LeadingTeam.ToString(),
                ["ended_at"] = DateTime.UtcNow.ToString("o"),
            });
            Log.Info("SLDataAPI: Round ended.");
        }
        catch (Exception ex)
        {
            // 事件链保护：异常不得传播回游戏回合结束流程
            Log.Error($"RoundEnded 处理器异常（已兜底）: {ex}");
        }
    }
}
