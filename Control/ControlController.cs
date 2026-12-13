// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Features.Enums;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;
using LabApi.Loader.Features.Plugins.Configuration;
using LabApi.Loader.Features.Yaml;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlayerRoles;
using RemoteAdmin;
using SLDataAPI.Auth;
using SLDataAPI.Capture;
using SLDataAPI.Data;
using SLDataAPI.Integrations;
using SLDataAPI.Map;
using SLDataAPI.Replay;
using SLDataAPI.Services;
using SLDataAPI.Voice;
using UnityEngine;
using VoiceChat;
// 游戏原生的封禁系统（全局命名空间的类型）
using GameBanHandler = global::BanHandler;
using GameBanDetails = global::BanDetails;
using GameBanType = global::BanHandler.BanType;
using LabPlugin = LabApi.Loader.Features.Plugins.Plugin;
using Player = LabApi.Features.Wrappers.Player;
using Door = LabApi.Features.Wrappers.Door;
using Elevator = LabApi.Features.Wrappers.Elevator;
using Room = LabApi.Features.Wrappers.Room;
using Server = LabApi.Features.Wrappers.Server;
using Round = LabApi.Features.Wrappers.Round;
using Warhead = LabApi.Features.Wrappers.Warhead;
using ElevatorGroup = Interactables.Interobjects.ElevatorGroup;

namespace SLDataAPI.Control;

/// <summary>
/// 控制接口的业务逻辑层。所有会触碰游戏 / Mirror 网络状态的调用
/// 都通过 MainThreadExecutor 派发到主线程执行，HTTP 线程同步等待结果。
/// </summary>
public static partial class ControlController
{
    public static (int status, string json) Handle(string path, string body, string? actor = null, string? remoteAddress = null, bool isTls = false)
    {
        bool isDanger = DangerZoneGate.RequiresGate(path);
        bool dangerGatePassed = !isDanger;
        try
        {
            // 纵深防御：任何通向危险区路径的调用都再次校验 DangerZoneGate（原生 TLS + danger_zone_enabled + root Key）
            if (isDanger)
            {
                bool dzEnabled = Plugin.Instance?.Config.DangerZoneEnabled == true;
                bool isRoot = !string.IsNullOrEmpty(actor) &&
                              ApiKeyService.TryGetTemplate(actor, out string actorTmpl) &&
                              RootKeyPolicy.IsRootTemplate(actorTmpl);
                var dzCfg = Plugin.Instance?.Config;
                DangerZoneDecision gate = DangerZoneGate.EvaluateForPath(
                    path,
                    authenticated: !string.IsNullOrEmpty(actor),
                    dangerZoneEnabled: dzEnabled,
                    filesEnabled: dzCfg?.DangerFilesEnabled == true,
                    terminalEnabled: dzCfg?.DangerTerminalEnabled == true,
                    recordingsEnabled: dzCfg?.DangerRecordingsEnabled == true,
                    pluginsEnabled: dzCfg?.DangerPluginsEnabled == true,
                    replaysEnabled: dzCfg?.DangerReplaysEnabled == true,
                    isNativeTls: isTls,
                    isRoot: isRoot);
                if (!gate.Allowed)
                {
                    DangerAuditService.RecordGateDenial(gate, actor, remoteAddress, path, body);
                    return (gate.Status, Json(false, gate.Message, new { code = gate.Code }, code: gate.Code));
                }
                dangerGatePassed = true;
            }

            var (status, json) = path switch
            {
                // PLAYER
                "/control/player/data" => PlayerDataAction(body),
                "/control/player/role" => PlayerAction(body, "role"),
                "/control/player/effects" => PlayerAction(body, "effect"),
                "/control/player/inventory" => PlayerInventoryAction(body),
                "/control/player/candy" => PlayerCandyAction(body),
                // SERVER · Moderation
                "/control/moderation/kick" => PlayerAction(body, "kick"),
                "/control/moderation/ban" => PlayerAction(body, "ban"),
                "/control/moderation/mute" => PlayerAction(body, "mute"),
                "/control/moderation/msg" => PlayerAction(body, "msg"),
                "/control/moderation/ban_list" => BanListAction(),
                "/control/moderation/ban/add" => BanAddAction(body),
                "/control/moderation/ban/revoke" => BanRevokeAction(body),
                // SERVER · Administration
                "/control/admin/teleport" => PlayerAction(body, "teleport"),
                "/control/admin/state" => PlayerAction(body, "state"),
#if SCPSL15
                "/control/admin/outline" => PlayerOutlineAction(body),
                "/control/admin/display" => DisplayAction(body, actor),
#endif
                // SERVER · Broadcasting / Staff Chat
                "/control/broadcast" => BroadcastAction(body),
                "/control/staffchat" => StaffChatAction(body),
                // GAME
                "/control/round" => RoundAction(body),
                "/control/round/warhead" => WarheadAction(body),
                "/control/round/wave" => WaveAction(body),
                "/control/dummies" => DummiesAction(body),
                "/control/map/facility" => MapFacilityAction(body),
                "/control/map/layout" => MapLayoutAction(),
                "/control/map/export" => MapExportAction(),
                "/control/map/seed" => MapSeedAction(),
                "/control/map/status" => MapStatusAction(),
                "/control/cassie" => CassieAction(body, actor),
                // 扩展
                "/control/console/command" => RunCommand(body),
                "/control/plugins" => PluginsAction(body),
                "/control/plugins/slplayer" => SlPlayerAction(body),
                "/control/files/list" => FilesAction(body, "list"),
                "/control/files/read" => FilesAction(body, "read"),
                "/control/files/write" => FilesAction(body, "write"),
                "/control/logs" => LogsAction(body),
                "/control/logs/status" => LogsStatusAction(),
                "/control/reports" => ReportsAction(body),
                "/control/audit/list" => AuditListAction(body, actor),
                // 危险区（仅限 danger_zone_enabled=true + 原生 TLS + root Key）
                "/control/danger/files/list" => DangerFilesAction(body, "list"),
                "/control/danger/files/stat" => DangerFilesAction(body, "stat"),
                "/control/danger/files/read" => DangerFilesAction(body, "read"),
                "/control/danger/files/read_chunk" => DangerFilesAction(body, "read_chunk"),
                "/control/danger/files/write" => DangerFilesAction(body, "write"),
                "/control/danger/files/write_chunk" => DangerFilesAction(body, "write_chunk"),
                "/control/danger/files/delete" => DangerFilesAction(body, "delete"),
                "/control/danger/files/mkdir" => DangerFilesAction(body, "mkdir"),
                "/control/danger/files/move" => DangerFilesAction(body, "move"),
                "/control/danger/files/upload_status" => DangerFilesAction(body, "upload_status"),
                "/control/danger/files/upload_abort" => DangerFilesAction(body, "upload_abort"),
                DangerZoneGate.StatusPath => DangerStatusAction(actor, isTls),
                DangerZoneGate.WhoAmIPath => WhoAmIAction(actor),
                "/control/danger/terminal/exec" => TerminalExecAction(body, actor, remoteAddress),
                "/control/danger/terminal/ws" => (400, Json(false, Localization.T("该端点仅支持 WebSocket GET 升级（请通过原生 TLS 连接 /control/danger/terminal/ws）", "This endpoint only supports WebSocket GET upgrade (connect to /control/danger/terminal/ws over native TLS)"), code: Localization.CodeBadRequest)),
                "/control/danger/audit/query" => DangerAuditQueryAction(body),
                "/control/danger/audit/export" => DangerAuditExportAction(),
                "/control/danger/recordings/list" => DangerRecordingsAction(body, "list"),
                "/control/danger/recordings/timeline" => DangerRecordingsAction(body, "timeline"),
                "/control/danger/recordings/read_chunk" => DangerRecordingsAction(body, "read_chunk"),
                "/control/danger/recordings/stream" => (405, Json(false, Localization.T("Method Not Allowed（该端点仅支持原生 TLS HTTP GET / HEAD 字节流）", "Method Not Allowed (this endpoint only supports native TLS HTTP GET / HEAD streaming)"), code: Localization.CodeMethodNotAllowed)),
                "/control/danger/replays/list" => DangerReplaysAction(body, "list"),
                "/control/danger/replays/frames" => DangerReplaysAction(body, "frames"),
                "/control/danger/replays/map" => DangerReplaysAction(body, "map"),
                "/control/danger/replays/read_chunk" => DangerReplaysAction(body, "read_chunk"),
                "/control/danger/replays/stream" => (405, Json(false, Localization.T("Method Not Allowed（该端点仅支持原生 TLS HTTP GET / HEAD 字节流）", "Method Not Allowed (this endpoint only supports native TLS HTTP GET / HEAD streaming)"), code: Localization.CodeMethodNotAllowed)),
                "/control/danger/plugins/upload_chunk" => DangerPluginsAction(body, "upload_chunk", actor, remoteAddress),
                "/control/danger/plugins/upload_status" => DangerPluginsAction(body, "upload_status", actor, remoteAddress),
                "/control/danger/plugins/upload_abort" => DangerPluginsAction(body, "upload_abort", actor, remoteAddress),
                "/control/danger/plugins/inspect" => DangerPluginsAction(body, "inspect", actor, remoteAddress),
                "/control/danger/plugins/install" => DangerPluginsAction(body, "install", actor, remoteAddress),
                "/control/danger/plugins/restart" => DangerPluginsAction(body, "restart", actor, remoteAddress),
                // file_root_ws：分块读写 + stat（HTTP / WS call 共用）
                "/control/files/stat" => FilesChunkAction(body, "stat", actor),
                "/control/files/read_chunk" => FilesChunkAction(body, "read_chunk", actor),
                "/control/files/write_chunk" => FilesChunkAction(body, "write_chunk", actor),
                // adapted_plugin_actions：适配插件写 / 动作路由
                _ when path.StartsWith(AdaptedActionPrefix, StringComparison.Ordinal) => AdaptedPluginAction(path, body, actor),
                _ => (404, Json(false, Localization.T("未知控制端点（2.6 已移除旧路径别名，请使用 RA 对齐新路径）", "Unknown control endpoint (legacy path aliases were removed in 2.6; use the RA-aligned paths)"), code: Localization.CodeNotFound)),
            };

            // ★ 最终兜底：任何端点漏检查主线程派发错误而泄漏 (0, null) 时，
            //   统一转 500（否则 HTTP 端回 "HTTP/1.1 0" 非法响应=平台 STATUS=000，WS 端抛 JValue 异常）
            if (status <= 0 || string.IsNullOrEmpty(json))
            {
                Log.Error($"[SLDataAPI][Control] 端点 {path} 返回了无效结果 (status={status})——内部错误未正确传播，已兜底为 500");
                if (isDanger && dangerGatePassed)
                    DangerAuditService.Record(actor, remoteAddress, path, body, success: false, status: 500, message: Localization.InternalError);
                return (500, Json(false, Localization.InternalError, code: Localization.CodeInternalError));
            }

            // 统一补齐错误 code（未显式指定时按状态码 + 文案推断），保证所有错误响应都有稳定机器码。
            json = ErrorCodeEnvelope.EnsureErrorCode(status, json);

            // 审计记录分流：
            //   - 全部 /control/danger/* 调用（含只读端点）写入独立的 danger-audit.log，绝不进入 control_log.json；
            //   - 常规控制面主动侵入性写操作写入 control_log.json。
            if (isDanger)
            {
                bool ok = status >= 200 && status < 300;
                string msg = "";
                try { msg = JObject.Parse(json)["message"]?.ToString() ?? ""; } catch { /* 解析失败留空 */ }
                DangerAuditService.Record(actor, remoteAddress, path, body, ok, status, msg);
            }
            else if (!IsReadOnlyOperation(path, body))
            {
                bool ok = status >= 200 && status < 300;
                string msg = "";
                try { msg = JObject.Parse(json)["message"]?.ToString() ?? ""; } catch { /* 解析失败留空 */ }
                ControlLogService.Record(path, AuditBody(path, body), ok, msg, actor, remoteAddress);
            }

            return (status, json);
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI][Control] 顶层异常: {ex}");
            if (isDanger && dangerGatePassed)
                DangerAuditService.Record(actor, remoteAddress, path, body, success: false, status: 500, message: Localization.InternalError);
            // 不向客户端回显异常细节（可能含服务器路径等敏感信息），细节只进服务器日志
            return (500, Json(false, Localization.InternalError, code: Localization.CodeInternalError));
        }
    }

    /// <summary>
    /// 判断一次控制调用是否只读（自动化/查询类，不进审计日志）。
    /// 读/写按端点 + 请求体语义判定：写操作（命令、玩家管理、回合/播报/核弹/波次、
    /// 门/电梯/灯光、举报处理、插件启停、封禁、文件写入、SLPlayer 播放）一律记录。
    /// 判定失败时按写操作处理（保守：宁可多记不可漏记）。
    /// </summary>
    private static bool IsReadOnlyOperation(string path, string body)
    {
        try
        {
            switch (path)
            {
                case "/control/map/layout":
                case "/control/map/export":
                case "/control/map/seed":
                case "/control/moderation/ban_list":
                case "/control/logs":
                case "/control/logs/status":
                case "/control/whoami":
                case "/control/danger/status":
                case "/control/files/list":
                case "/control/files/read":
                case "/control/audit/list":
                case "/control/player/data":
                case "/control/map/status":
                case "/control/files/stat":
                case "/control/files/read_chunk":
                    return true;
                case "/control/map/facility":
                    return false; // 门/梯/灯
                case "/control/reports":
                    return Parse<ReportRequest>(body)?.action == "list";
                case "/control/player/inventory":
                    return FeatureInputRules.IsInventoryAction(Parse<InventoryRequest>(body)?.action, out var invAct) && invAct == "list";
                case "/control/dummies":
                    return FeatureInputRules.IsDummyAction(Parse<DummiesRequest>(body)?.action, out var dumAct) && dumAct == "list";
                case "/control/admin/state":
                    var st = Parse<PlayerActionRequest>(body);
                    return st != null && st.godmode == null && st.bypass == null && st.health == null && st.intercom == null;
                case "/control/round/wave":
                    return Parse<WaveRequest>(body)?.action == "status";
#if SCPSL15
                case "/control/cassie":
                    return string.Equals(Parse<CassieRequest>(body)?.action?.Trim(), "status", StringComparison.OrdinalIgnoreCase);
                case "/control/admin/outline":
                    return string.Equals(Parse<OutlineRequest>(body)?.action?.Trim(), "list", StringComparison.OrdinalIgnoreCase);
                case "/control/admin/display":
                    return string.Equals(Parse<DisplayRequest>(body)?.action?.Trim(), "list", StringComparison.OrdinalIgnoreCase);
#endif
                case "/control/plugins/slplayer":
                    return Parse<SlPlayerRequest>(body)?.action is "status" or "list";
                case "/control/plugins":
                    return string.IsNullOrWhiteSpace(Parse<PluginsRequest>(body)?.action);
                default:
                    return false;
            }
        }
        catch
        {
            return false; // 解析异常按写操作记录（保守）
        }
    }

    // ------------------------------------------------------------------
    // /control/wave —— 重生波次控制（v2.5.4-preview 推出，代号 ENIGMA；v2.5.4 正式版，代号 GIS,GNSS,RS!）
    // action: instant（立即生成）| set（倒计时与代币）| status（查询）
    // faction: mtf | chaos；elevator 式双命名不需要，波次只有主波两类
    // ------------------------------------------------------------------
    private static (int, string) WaveAction(string body)
    {
        var req = Parse<WaveRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.T("缺少 action 字段", "Missing action field"), code: Localization.CodeInvalidArgument));

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            LabApi.Features.Wrappers.RespawnWave? wave = (req.faction ?? "").Trim().ToLowerInvariant() switch
            {
                "mtf" => LabApi.Features.Wrappers.RespawnWaves.PrimaryMtfWave,
                "chaos" => LabApi.Features.Wrappers.RespawnWaves.PrimaryChaosWave,
                _ => throw new InvalidOperationException(Localization.F("未知阵营: {0}（支持 mtf / chaos）",
                    "Unknown faction: {0} (supported: mtf / chaos)", req.faction)),
            };
            if (wave == null)
                throw new InvalidOperationException(Localization.T("该阵营当前没有待生成的波次",
                    "No pending respawn wave for this faction"));

            string action = req.action.Trim().ToLowerInvariant();
            switch (action)
            {
                case "instant":
                    wave.InstantRespawn();
                    break;
                case "set":
                    if (req.seconds >= 0) wave.TimeLeft = req.seconds;
                    break;
                case "status":
                    break;
                default:
                    throw new InvalidOperationException(Localization.F("未知 action: {0}（支持 instant / set / status）",
                        "Unknown action: {0} (supported: instant / set / status)", req.action));
            }

            var payload = new Dictionary<string, object?>
            {
                ["faction"] = req.faction,
                ["time_left"] = Math.Max(0f, wave.TimeLeft),
            };
            int tokens;
            try { tokens = wave.RespawnTokens; } catch { tokens = -1; }
            if (tokens >= 0) payload["tokens"] = tokens;

            return (200, Json(true, "ok", payload));
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));
        return (status, json);
    }

    // ------------------------------------------------------------------
    // /control/reports —— 举报记录管理（v2.5.4 推出，代号 GIS,GNSS,RS!；需 report_enabled=true）
    //   action=list   → 返回全部未处理（pending）记录（举报人/被举报人 steam64、IP、原因、时间）
    //   action=handle → 按 id 将记录标记为已处理（handled）
    // ------------------------------------------------------------------
    private static (int, string) ReportsAction(string body)
    {
        var req = Parse<ReportRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.T("缺少 action 字段（支持 list / handle）",
                "Missing action field (supported: list / handle)"), code: Localization.CodeInvalidArgument));

        switch (req.action.Trim().ToLowerInvariant())
        {
            case "list":
                return (200, Json(true, "ok", ReportService.ListPending()));
            case "handle":
                if (string.IsNullOrWhiteSpace(req.id))
                    return (400, Json(false, Localization.T("缺少 id 字段（举报记录 id）",
                    "Missing id field (report record id)"), code: Localization.CodeInvalidArgument));
                return ReportService.MarkHandled(req.id.Trim())
                    ? (200, Json(true, Localization.T("已标记为已处理", "Marked as handled")))
                    : (404, Json(false, Localization.T("未找到该记录或该记录已处理",
                        "Record not found or already handled"), code: Localization.CodeNotFound));
            default:
                return (400, Json(false, Localization.F("未知 action: {0}（支持 list / handle）",
                    "Unknown action: {0} (supported: list / handle)", req.action), code: Localization.CodeInvalidArgument));
        }
    }

    // ------------------------------------------------------------------
    // /control/command —— 任意服务器控制台命令。
    // ★ 安全警告：这等价于本机控制台权限（大多数 RA 命令通过 GameConsoleCommandHandler
    //   同时注册，可以在这里执行）。ControlToken 一旦泄露即完全沦陷，务必只在受信内网/
    //   反向代理白名单后暴露。
    // ------------------------------------------------------------------
    private static (int, string) RunCommand(string body)
    {
        var req = Parse<CommandRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.command))
            return (400, Json(false, Localization.T("缺少 command 字段", "Missing command field"), code: Localization.CodeInvalidArgument));

        // SLDataAPI 自身的管理 CLI 一律不经远程控制通道执行（所有子命令，不只 apikey）。
        // 远程通道只能证明"持有某把 Key"，无法证明操作者身份；放行等于任何拿到 console 授权的 Key
        // 都能无限增发新 Key 并从同一条通道取回明文。这里连命令都不派发，直接回控制面错误。
        if (RemoteCommandGuard.IsManagementCommand(req.command))
        {
            Log.Warn($"[SLDataAPI][Control] 已拒绝远程执行 SLDataAPI 管理命令: {req.command}");
            return (403, Json(false, RemoteCommandGuard.RemoteDenyMessage,
                new { code = RemoteCommandGuard.RemoteDenyCode }));
        }

        Log.Info($"[SLDataAPI][Control] 执行服务器命令: {req.command}");

        // 在 Unity 主线程命令执行上下文内开启发送者/线程隔离捕获，避免排队期间无关日志混入及并发串号
        string output = "";
        string consoleOutput = "";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (cmdOutput, cmdConsole) = MainThreadExecutor.RunOnMainThread(
            () => ExecuteConsoleCommandWithCapture(req.command),
            out var err);
        sw.Stop();
        if (err != null)
        {
            Log.Error($"[SLDataAPI][Control] 命令执行失败（{sw.ElapsedMilliseconds}ms）: {err.GetType().Name}: {err.Message}");
            return (500, Json(false, Localization.F("命令执行失败: {0}", "Command execution failed: {0}", err.Message), code: Localization.CodeOperationFailed));
        }

        output = cmdOutput ?? "";
        consoleOutput = cmdConsole ?? "";

        // 全链路诊断（不受 debug 开关限制——控制台回显是核心功能，问题要能一眼定位）
        LogNoiseService.Verbose($"[SLDataAPI][Control] 命令完成（{sw.ElapsedMilliseconds}ms）：output 长度 {output.Length}，console 长度 {consoleOutput.Length}");

        return (200, Json(true, Localization.T("已执行", "Executed"), new { output, console = consoleOutput }));
    }

    private static readonly char[] SpaceSeparator = { ' ' };

    /// <summary>
    /// 远程控制通道执行服务器控制台命令的唯一入口：先过管理 CLI 硬拒绝，再在主线程隔离上下文内捕获本次执行回显。
    /// </summary>
    private static (string Output, string ConsoleOutput) ExecuteConsoleCommandWithCapture(string command)
    {
        // 兜底：任何走到这里的命令都来自远程控制通道（HTTP /control/* 与 WS call 同源），
        // 管理 CLI 在此二次硬拦，并标记远程执行上下文。
        if (RemoteCommandGuard.IsManagementCommand(command))
        {
            Log.Warn($"[SLDataAPI][Control] 已拒绝远程执行 SLDataAPI 管理命令（兜底）: {command}");
            return (RemoteCommandGuard.RemoteDenyMessage, "");
        }

        using var remoteScope = RemoteCommandGuard.RemoteExecutionScope.Enter();
        return ExecuteConsoleCommandCore(command);
    }

    /// <summary>
    /// 执行服务器控制台命令。点命令（客户端命令，如 .m 系列）走专用通道：
    /// 当前游戏版本里 TypeCommand 会把点命令路由到 GameConsoleTransmission.SendToServer，
    /// 而专用服上 NetworkClient 未激活，该路径是死胡同——命令根本不执行、更没有回显
    /// （旧版可用是 EXILED 补丁的副作用，迁移 LabAPI 后消失）。
    /// 这里直接在 QueryProcessor.DotCommandHandler 上以主机玩家身份执行，
    /// 复刻原生 ProcessGameConsoleQuery 的语义（含 LabAPI 命令事件），响应文本直接返回。
    /// 普通命令使用独立 <see cref="global::ServerConsoleSender"/> 实例，配合 <see cref="CommandOutputCapture.BeginSession"/>
    /// 按发送者与执行线程隔离回显，防止无关控制台输出混入。
    /// </summary>
    private static (string Output, string ConsoleOutput) ExecuteConsoleCommandCore(string command)
    {
        string trimmed = command.TrimStart();
        if (!trimmed.StartsWith(".") || trimmed.Length <= 1)
        {
            var consoleSender = new global::ServerConsoleSender();
            using var capture = CommandOutputCapture.BeginSession(consoleSender);
            string directOut = Server.RunCommand(command, consoleSender);
            string captured = capture.Complete();
            return (directOut ?? "", captured);
        }

        string[] array = trimmed.Substring(1).Trim().Split(SpaceSeparator, StringSplitOptions.RemoveEmptyEntries);
        if (array.Length == 0)
            return (Localization.T("命令为空", "Command is empty"), "");

        bool found = QueryProcessor.DotCommandHandler.TryGetCommand(array[0], out var dotCommand);
        var arguments = new ArraySegment<string>(array, 1, array.Length - 1);

        // 原生玩家路径以玩家身份执行（大量插件命令会取 sender.Player），专用服用主机玩家等效代替
        if (!ReferenceHub.TryGetLocalHub(out var hub) || hub == null)
            return (Localization.T("主机玩家不存在，无法以玩家身份执行点命令",
                "The host player does not exist; cannot execute dot commands as a player"), "");
        var sender = new PlayerCommandSender(hub);

        using var dotCapture = CommandOutputCapture.BeginSession(sender);

        // 与原生路径一致：触发 LabAPI 命令事件（监听/审计命令的插件可见）
        var executing = new CommandExecutingEventArgs(sender, CommandType.Client, found, dotCommand, arguments);
        LabApi.Events.Handlers.ServerEvents.OnCommandExecuting(executing);
        if (!executing.IsAllowed)
            return ("Command execution failed! Reason: Forcefully cancelled by a plugin.", dotCapture.Complete());
        if (!executing.CommandFound)
            return ($"Command {array[0]} does not exist!", dotCapture.Complete());

        arguments = executing.Arguments;
        dotCommand = executing.Command!;

        string response;
        bool success;
        try
        {
            success = dotCommand.Execute(arguments, sender, out response);
            response = StripRichText(response);
        }
        catch (Exception ex)
        {
            success = false;
            response = "Command execution failed! Error: " + ErrorMessageSanitizer.SanitizeException(ex);
        }

        LabApi.Events.Handlers.ServerEvents.OnCommandExecuted(
            new CommandExecutedEventArgs(sender, CommandType.Client, dotCommand, arguments, success, response));
        return (response ?? "", dotCapture.Complete());
    }

    /// <summary>去除客户端控制台的 rich text 标签（对应原生 CloseAllRichTextTags，避免 WebUI 显示原始标签）。</summary>
    private static string StripRichText(string? text) =>
        string.IsNullOrEmpty(text) ? "" : Regex.Replace(text, "</?[a-zA-Z][^>]*>", string.Empty);

    // ------------------------------------------------------------------
    // /control/player/{kick|ban|role|teleport}
    // ------------------------------------------------------------------

    /// <summary>
    /// 多方式解析玩家标识（与旧 EXILED Player.Get 的行为对齐）：
    /// 数字 PlayerId → UserId 精确 → IP 精确 → 昵称（先精确后包含）。
    /// </summary>
    private static Player? FindPlayer(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return null;

        if (int.TryParse(target.Trim(), out int playerId))
        {
            var byId = Player.Get(playerId);
            if (byId != null) return byId;
        }

        return Player.List.FirstOrDefault(p =>
                   string.Equals(p.UserId, target, StringComparison.OrdinalIgnoreCase))
               ?? Player.List.FirstOrDefault(p =>
                   string.Equals(p.IpAddress, target, StringComparison.OrdinalIgnoreCase))
               ?? Player.GetByNickname(target, requireFullMatch: true)
               ?? Player.GetByNickname(target);
    }

    private static (int, string) PlayerAction(string body, string kind)
    {
        var req = Parse<PlayerActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.T("缺少 target 字段", "Missing target field"), code: Localization.CodeInvalidArgument));

        MainThreadExecutor.RunOnMainThread(() =>
        {
            var player = FindPlayer(req.target);
            if (player == null)
                throw new InvalidOperationException(Localization.F("找不到玩家: {0}", "Player not found: {0}", req.target));

            switch (kind)
            {
                case "kick":
                    player.Kick(string.IsNullOrWhiteSpace(req.reason)
                        ? Localization.T("由管理端踢出", "Kicked by the administration")
                        : req.reason);
                    break;

                case "ban":
                    // 请求单位是分钟；LabAPI 的 Ban 按秒计，0 = 永久。
                    // X-08：负数 duration 语义未定义，钳制为 0（永久）
                    player.Ban(
                        string.IsNullOrWhiteSpace(req.reason)
                            ? Localization.T("由管理端封禁", "Banned by the administration")
                            : req.reason,
                        (long)Math.Max(0, req.duration) * 60);
                    break;

                case "role":
                    if (!Enum.TryParse<RoleTypeId>(req.role, true, out var roleId))
                        throw new InvalidOperationException(Localization.F("无效角色名: {0}", "Invalid role name: {0}", req.role));
                    player.SetRole(roleId);
                    break;

                case "teleport":
                    player.Position = new Vector3(req.x, req.y, req.z);
                    break;

                case "mute":
                {
                    if (req.mute == null)
                        throw new InvalidOperationException(Localization.T("缺少 mute 字段（true=语音禁言 / false=解除）",
                            "Missing mute field (true = mute voice / false = unmute)"));

                    // 四档化（v2.5.4-preview 推出，代号 ENIGMA；v2.5.4 正式版，代号 GIS,GNSS,RS!）：
                    // voice（全局语音）/ intercom（对讲机）× persistent（持久写入本地静音存储）
                    bool intercom = string.Equals(req.mute_scope?.Trim(), "intercom", StringComparison.OrdinalIgnoreCase);
                    bool persistent = req.persistent == true;

                    if (req.mute == true)
                    {
                        if (intercom) player.IntercomMute(isTemporary: !persistent);
                        else player.Mute(isTemporary: !persistent);
                    }
                    else
                    {
                        if (intercom) player.IntercomUnmute(revokeMute: persistent);
                        else player.Unmute(revokeMute: persistent);
                    }
                    break;
                }

                case "msg":
                    if (!ControlMessageValidation.TryValidateAndSanitizeMessage(req.message, out string cleanPlayerMsg, out string playerMsgErr))
                        throw new InvalidOperationException(playerMsgErr);
                    float dur = ControlMessageValidation.ClampDurationSeconds(req.duration_seconds);
                    if (req.msg_type == "broadcast")
                        player.SendBroadcast(cleanPlayerMsg, (ushort)Math.Ceiling(dur));
                    else
                        player.SendHint(cleanPlayerMsg, dur);
                    break;

                case "effect":
                    if (req.effect_intensity < 0 || req.effect_intensity > 255)
                        throw new InvalidOperationException(Localization.F("effect_intensity 超出范围: {0}（0-255，0=关闭）",
                            "effect_intensity is out of range: {0} (0-255; 0 disables the effect)", req.effect_intensity));
                    if (!TryEnableEffect(player, req.effect, Math.Max(0.1f, req.effect_duration), (byte)req.effect_intensity))
                        throw new InvalidOperationException(Localization.F("无效效果名: {0}", "Invalid effect name: {0}", req.effect));
                    break;

                case "state":
                    if (req.godmode.HasValue)
                        player.IsGodModeEnabled = req.godmode.Value;
                    if (req.bypass.HasValue)
                        player.IsBypassEnabled = req.bypass.Value;
                    if (req.health.HasValue)
                        player.Health = Math.Max(0f, req.health.Value);
                    if (req.intercom.HasValue)
                        SetVoiceChannel(player, req.intercom.Value);
                    break;
            }
        }, out var err);

        if (err is HolidayGateException hg)
            return (hg.Result.Status, Json(false, hg.Result.Message, hg.Result.ToData()));
        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] player/{kind} target={req.target}");
        return (200, Json(true, Localization.T("操作完成", "Operation completed")));
    }

    /// <summary>
    /// 按名称给玩家上效果：先直接匹配，再走 <see cref="ScpSl15Compat.ResolveEffectCanonicalName"/> 别名表（兼容 14.x 旧别名与 15.0 新效果别名），最后按效果类名兜底。
    /// intensity 默认 1（旧行为）；0 = 关闭该效果。
    /// </summary>
    private static bool TryEnableEffect(Player player, string? name, float duration, byte intensity = 1)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        string effect = name!.Trim();

        if (player.TryGetEffect(effect, out var statusEffect))
        {
            EnsureEffectAvailable(statusEffect, intensity);
            ApplyEffect(player, statusEffect, intensity, duration);
            return true;
        }

        string? canonical = ScpSl15Compat.ResolveEffectCanonicalName(effect);
        if (canonical != null &&
            player.TryGetEffect(canonical, out statusEffect))
        {
            EnsureEffectAvailable(statusEffect, intensity);
            ApplyEffect(player, statusEffect, intensity, duration);
            return true;
        }

        try
        {
            var byClass = player.ActiveEffects.FirstOrDefault(e =>
                string.Equals(e.GetType().Name, effect, StringComparison.OrdinalIgnoreCase));
            if (byClass != null)
            {
                EnsureEffectAvailable(byClass, intensity);
                ApplyEffect(player, byClass, intensity, duration);
                return true;
            }
        }
        catch { /* ActiveEffects 不可用时忽略，走失败路径 */ }

        return false;
    }

    private static void ApplyEffect(Player player, CustomPlayerEffects.StatusEffectBase effect, byte intensity, float duration)
    {
        if (intensity == 0)
            effect.ServerDisable();
        else
            player.EnableEffect(effect, intensity, duration);
    }

    /// <summary>
    /// 强制切换玩家对讲机广播权限（15.0 / LabAPI 1.2 直接走 <c>Player.IsGlobalIntercomEnabled</c>，
    /// 避免反射写 <c>VoiceModuleBase.CurrentChannel</c> 触发 15.0 的 <c>ServerIsSending = true</c> 副作用；
    /// 14.x 维持原有 <c>CurrentChannel</c> 反射路径不变）。
    /// </summary>
    private static void SetVoiceChannel(Player player, bool intercom)
    {
#if SCPSL15
        try
        {
            player.IsGlobalIntercomEnabled = intercom;
            return;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Localization.F("切换全局对讲机状态失败: {0}",
                "Failed to toggle global intercom: {0}", ex.Message));
        }
#else
        var channel = intercom ? VoiceChatChannel.Intercom : VoiceChatChannel.Proximity;
        try
        {
            var module = player.VoiceModule;
            if (module == null)
                throw new InvalidOperationException(Localization.T("玩家语音模块未初始化",
                    "Player voice module is not initialized"));
            var prop = typeof(PlayerRoles.Voice.VoiceModuleBase)
                .GetProperty("CurrentChannel", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (prop == null || !prop.CanWrite)
                throw new InvalidOperationException(Localization.T("CurrentChannel 属性不可写",
                    "The CurrentChannel property is not writable"));
            prop.SetValue(module, channel);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Localization.F("切换语音通道失败: {0}",
                "Failed to switch voice channel: {0}", ex.Message));
        }
#endif
    }

    // ------------------------------------------------------------------
    // /control/broadcast —— 全服屏幕中央广播（LabAPI Server.SendBroadcast）
    // ------------------------------------------------------------------
    private static (int, string) BroadcastAction(string body)
    {
        var req = Parse<BroadcastRequest>(body);
        if (!ControlMessageValidation.TryValidateAndSanitizeMessage(req?.message, out string cleanMessage, out string msgErr))
            return (400, Json(false, msgErr));

        float dur = ControlMessageValidation.ClampDurationSeconds(req!.duration_seconds);
        ushort seconds = (ushort)Math.Ceiling(dur);
        bool clear = req.clear_previous;

        MainThreadExecutor.RunOnMainThread(() =>
        {
            // LabAPI 1.1.7：Server.SendBroadcast(message, duration, flags=Normal, shouldClearPrevious)
            // 等价于 RA Broadcasting，发到全体在线玩家（Broadcast.Singleton.RpcAddElement）。
            Server.SendBroadcast(cleanMessage, seconds, shouldClearPrevious: clear);
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] broadcast duration={seconds} clear={clear}");
        return (200, Json(true, Localization.T("全服广播已发送", "Server-wide broadcast sent"),
            new { duration_seconds = seconds, clear_previous = clear }));
    }

    // ------------------------------------------------------------------
    // /control/staffchat —— RA 管理聊天（LabAPI Server.SendAdminChatMessage）
    // 仅 UserGroup 含 PlayerPermissions.AdminChat 的玩家可见，普通玩家收不到。
    // ------------------------------------------------------------------
    private static (int, string) StaffChatAction(string body)
    {
        var req = Parse<StaffChatRequest>(body);
        if (!ControlMessageValidation.TryValidateAndSanitizeMessage(req?.message, out string cleanMessage, out string msgErr))
            return (400, Json(false, msgErr));

        bool silent = req!.is_silent;

        MainThreadExecutor.RunOnMainThread(() =>
        {
            if (Server.Host == null)
                throw new InvalidOperationException(Localization.T("服务器主机未就绪，无法发送管理聊天",
                    "Server host is not ready; admin chat cannot be sent"));

            // LabAPI 1.1.7：SendAdminChatMessage 过滤 ReadyList 中具备 AdminChat 权限的玩家，
            // 走 EncryptedChannel.AdminChat（RA Staff Chat）。isSilent=true 时不附带屏幕广播提示。
            Server.SendAdminChatMessage(cleanMessage, isSilent: silent);
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] staffchat silent={silent}");
        return (200, Json(true, Localization.T("管理聊天已发送", "Admin chat sent"), new { is_silent = silent }));
    }

    // ------------------------------------------------------------------
    // /control/round —— action: restart | end | start
    // ------------------------------------------------------------------
    private static (int, string) RoundAction(string body)
    {
        var req = Parse<RoundActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.T("缺少 action 字段", "Missing action field"), code: Localization.CodeInvalidArgument));

        MainThreadExecutor.RunOnMainThread(() =>
        {
            switch (req.action.ToLowerInvariant())
            {
                case "restart":
                    // 保持无参调用以兼容 14.x（3 参含 fastRestart）与 15.0 / LabAPI 1.2（2 参已移除 fastRestart）双目标编译
                    Round.Restart();
                    break;
                case "end":
                    Round.End(force: true);
                    break;
                case "start":
                    Round.Start();
                    break;
                default:
                    throw new InvalidOperationException(Localization.F("未知 action: {0}（支持 restart / end / start）",
                        "Unknown action: {0} (supported: restart / end / start)", req.action));
            }
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] round action={req.action}");
        return (200, Json(true, Localization.T("回合操作完成", "Round operation completed")));
    }

    // ------------------------------------------------------------------
    // /control/cassie
    // ------------------------------------------------------------------
    private static readonly CassieAdmissionGuard CassieGuard = new();

    /// <summary>插件停用时清空 CASSIE 按 Key 限频计数。</summary>
    public static void ResetCassieGuard() => CassieGuard.Reset();

    /// <summary>统计游戏当前全局待播 CASSIE 队列条目数（仅在 Unity 主线程调用，兼容 14.x 与 15.0）。</summary>
    private static int CountPendingCassieAnnouncements()
    {
        try
        {
            var preview = global::Cassie.CassieAnnouncementDispatcher.AllAnnouncementsPreview;
            if (preview == null)
                return 0;
            int count = 0;
            foreach (var ann in preview)
            {
                if (ann != null)
                    count++;
            }
            return count;
        }
        catch
        {
            return 0;
        }
    }

    private static (int, string) CassieAction(string body, string? actor)
    {
        var req = Parse<CassieRequest>(body);
#if SCPSL15
        string? rawAction = req?.action;
        if (!ScpSl15FacilityLogic.TryNormalizeCassieAction(rawAction, out string cassieAction))
            return (400, Json(false, Localization.F("未知 action: {0}（支持 send / clear / status）",
                "Unknown action: {0} (supported: send / clear / status)", rawAction), code: Localization.CodeInvalidArgument));

        if (cassieAction == "status")
        {
            var snap = MainThreadExecutor.RunOnMainThread(ReadCassieStatus, out var stErr);
            if (stErr != null)
                return (400, Json(false, stErr.Message));
            return (200, Json(true, "ok", snap));
        }

        if (cassieAction == "clear")
        {
            MainThreadExecutor.RunOnMainThread(() => LabApi.Features.Wrappers.Announcer.Clear(), out var clrErr);
            if (clrErr != null)
                return (400, Json(false, clrErr.Message));
            return (200, Json(true, Localization.T("CASSIE 播报队列已清空", "CASSIE announcement queue cleared")));
        }

        if (req == null || string.IsNullOrWhiteSpace(req.message))
            return (400, Json(false, Localization.T("缺少 message 字段", "Missing message field"), code: Localization.CodeInvalidArgument));
        if (req.message.Length > CassiePolicy.MaxMessageLength)
            return (400, Json(false, Localization.F("message 过长（{0} 字符，上限 {1}）",
                "message is too long ({0} characters; limit {1})", req.message.Length, CassiePolicy.MaxMessageLength), code: Localization.CodeInvalidArgument));
        if (!CassiePolicy.TrySanitizeTranslation(req.translation, out string translation, out string transErr))
            return (400, Json(false, transErr,
                new { code = CassiePolicy.CodeInvalidTranslation, max_length = CassiePolicy.MaxTranslationLength },
                code: CassiePolicy.CodeInvalidTranslation));
        if (!ScpSl15FacilityLogic.TryNormalizeCassieParams(req.priority, req.glitch_scale, out float priority, out float glitchScale))
            return (400, Json(false, Localization.T("无效的 priority 或 glitch_scale 数值",
                "Invalid priority or glitch_scale value"), code: Localization.CodeInvalidArgument));

        var (cassieStatus, cassieJson) = MainThreadExecutor.RunOnMainThread(() =>
        {
            int pending = CountPendingCassieAnnouncements();
            CassieAdmissionDecision admission = CassieGuard.TryAdmit(actor, pending);
            if (!admission.Allowed)
            {
                return (admission.Status, Json(false, admission.Message, new
                {
                    code = admission.Code,
                    pending = admission.PendingCount,
                    max_pending = admission.MaxPending,
                    retry_after_seconds = admission.RetryAfterSeconds,
                }, code: admission.Code));
            }

            var subtitleMode = ScpSl15FacilityLogic.SelectCassieSubtitleMode(translation, req.isSubtitles);
            if (subtitleMode == CassieSubtitleSelection.Custom)
            {
                LabApi.Features.Wrappers.Announcer.Message(
                    req.message,
                    translation,
                    playBackground: req.isNoisy,
                    priority: priority,
                    glitchScale: glitchScale);
            }
            else
            {
                var payload = new global::Cassie.CassieTtsPayload(
                    req.message,
                    autoGenerateSubtitles: subtitleMode == CassieSubtitleSelection.Automatic,
                    playBackground: req.isNoisy);
                LabApi.Features.Wrappers.Announcer.Message(payload, priority: priority, glitchScale: glitchScale);
            }

            return (200, Json(true, Localization.T("CASSIE 播报已触发", "CASSIE announcement triggered")));
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        return (cassieStatus, cassieJson);
#else
        if (req == null || string.IsNullOrWhiteSpace(req.message))
            return (400, Json(false, Localization.T("缺少 message 字段", "Missing message field"), code: Localization.CodeInvalidArgument));
        if (req.message.Length > CassiePolicy.MaxMessageLength)
            return (400, Json(false, Localization.F("message 过长（{0} 字符，上限 {1}）",
                "message is too long ({0} characters; limit {1})", req.message.Length, CassiePolicy.MaxMessageLength), code: Localization.CodeInvalidArgument));
        if (!CassiePolicy.TrySanitizeTranslation(req.translation, out string translation, out string transErr))
            return (400, Json(false, transErr,
                new { code = CassiePolicy.CodeInvalidTranslation, max_length = CassiePolicy.MaxTranslationLength },
                code: CassiePolicy.CodeInvalidTranslation));

        var (cassieStatus, cassieJson) = MainThreadExecutor.RunOnMainThread(() =>
        {
            int pending = CountPendingCassieAnnouncements();
            CassieAdmissionDecision admission = CassieGuard.TryAdmit(actor, pending);
            if (!admission.Allowed)
            {
                return (admission.Status, Json(false, admission.Message, new
                {
                    code = admission.Code,
                    pending = admission.PendingCount,
                    max_pending = admission.MaxPending,
                    retry_after_seconds = admission.RetryAfterSeconds,
                }, code: admission.Code));
            }

            // LabAPI 1.1.7 把 Cassie.Message(msg, isHeld, isNoisy, isSubtitles) 标记为错误级过时
            // （新版游戏 CASSIE 已改为 TTS 队列体系），这里用官方推荐的非过时重载：
            //   - 无 translation：isNoisy → playBackground；isHeld/isSubtitles 在新 API 中无对应开关（忽略）
            //   - 有 translation：message 播报原文（含 PITCH_0.5 等音效代码），translation 作为字幕文本
            //     （纯文本，不解析音效代码）——实现"英文播报 + 中文字幕"
            LabApi.Features.Wrappers.Announcer.Message(
                req.message,
                translation,
                playBackground: req.isNoisy,
                priority: 0f,
                glitchScale: 1f);

            return (200, Json(true, Localization.T("CASSIE 播报已触发", "CASSIE announcement triggered")));
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        return (cassieStatus, cassieJson);
#endif
    }

    // ------------------------------------------------------------------
    // /control/warhead —— action: start | stop | detonate
    // ------------------------------------------------------------------
    private static (int, string) WarheadAction(string body)
    {
        var req = Parse<WarheadActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.T("缺少 action 字段", "Missing action field"), code: Localization.CodeInvalidArgument));

        MainThreadExecutor.RunOnMainThread(() =>
        {
            switch (req.action.ToLowerInvariant())
            {
                case "start":
                    Warhead.Start();
                    break;
                case "stop":
                    Warhead.Stop();
                    break;
                case "detonate":
                    Warhead.Detonate();
                    break;
                default:
                    throw new InvalidOperationException(Localization.F("未知 action: {0}（支持 start / stop / detonate）",
                        "Unknown action: {0} (supported: start / stop / detonate)", req.action));
            }
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] warhead action={req.action}");
        return (200, Json(true, Localization.T("核弹操作完成", "Warhead operation completed")));
    }

    // ------------------------------------------------------------------
    // /control/slplayer —— 直接控制 SLPlayer_GUI 音乐播放（反射调用 MusicController）
    // ------------------------------------------------------------------
    private static (int, string) SlPlayerAction(string body)
    {
        var req = Parse<SlPlayerRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.T("缺少 action 字段", "Missing action field"),
                code: Localization.CodeInvalidArgument));

        string action = req.action.ToLowerInvariant();

        // fetch 走服务器命令通道（.m fetch）—— 复用命令输出捕获，
        // YAML 解析由 SLPlayer 自己完成，这里不重复实现；
        // 发起命令前通过 OutboundUrlGuard 完成 URL 语法、全部 DNS 地址与逐跳重定向 SSRF 防护校验。
        if (action == "fetch")
        {
            OutboundUrlCheckResult urlCheck = OutboundUrlGuard.ValidateForSlPlayerFetch(req.url);
            if (!urlCheck.Allowed)
            {
                return (400, Json(false, urlCheck.Message, new { code = urlCheck.Code }, code: urlCheck.Code));
            }

            return RunConsoleCommand($".m fetch {urlCheck.FinalUrl}", Localization.T("正在拉取云端歌单...", "Fetching remote playlist..."));
        }

        var (slStatus, slJson) = MainThreadExecutor.RunOnMainThread(() =>
        {
            object controller = SlPlayerController.GetController();

            switch (action)
            {
                case "status":
                    return (200, Json(true, "ok", SlPlayerController.Status(controller)));

                case "list":
                    return (200, Json(true, "ok", new { songs = SlPlayerController.ListSongs(controller) }));

                case "play":
                    if (req.index < 0)
                        return (400, Json(false, Localization.T("缺少 index 字段", "Missing index field"), code: Localization.CodeInvalidArgument));
                    return (200, Json(true, SlPlayerController.Play(controller, req.index)));

                case "next":
                    return (200, Json(true, SlPlayerController.PlayNext(controller)));

                case "stop":
                    return (200, Json(true, SlPlayerController.Stop(controller)));

                case "volume":
                    if (req.volume < 0 || req.volume > 100)
                        return (400, Json(false, Localization.T("volume 需在 0-100 之间", "volume must be between 0 and 100"),
                            code: Localization.CodeInvalidArgument));
                    return (200, Json(true, SlPlayerController.SetVolume(controller, req.volume)));

                case "shuffle":
                    return (200, Json(true, SlPlayerController.SetShuffle(controller, req.shuffle ?? "toggle")));

                case "reload":
                    return (200, Json(true, SlPlayerController.Reload(controller)));

                default:
                    return (404, Json(false, Localization.F("未知 action: {0}（支持 status/list/play/next/stop/volume/shuffle/reload/fetch）",
                        "Unknown action: {0} (supported: status/list/play/next/stop/volume/shuffle/reload/fetch)", req.action),
                        code: Localization.CodeNotFound));
            }
        }, out var err);

        // ★ 补 err 检查（与 MapAction 同款缺陷）：lambda 内异常（如 SLPlayer 插件未加载）
        //   会让 RunOnMainThread 返回 (0, null) 泄漏，触发顶层兜底 500 + ERROR 刷屏——
        //   改为明确的业务错误 400（平台端可据此识别"该服务器无 SLPlayer"并停止轮询）
        if (err != null)
            return (400, Json(false, err.Message));
        return (slStatus, slJson);
    }

    /// <summary>通过服务器控制台执行命令并捕获输出（fetch 用）。</summary>
    private static (int, string) RunConsoleCommand(string command, string okText)
    {
        var (output, consoleOutput) = MainThreadExecutor.RunOnMainThread(
            () => ExecuteConsoleCommandWithCapture(command),
            out var err);

        if (err != null)
            return (500, Json(false, Localization.F("命令执行失败: {0}", "Command execution failed: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        string effectiveOutput = !string.IsNullOrWhiteSpace(output) ? output : (consoleOutput ?? "");
        return (200, Json(true, okText, new { output = effectiveOutput }));
    }

    // ------------------------------------------------------------------
    // /control/plugins —— 插件列表与启停
    // 列出 LabAPI 原生插件；服务器若同时装有 EXILED，一并反射列出其插件。
    // ------------------------------------------------------------------
    // 插件启停暂存（内存态，重启清零）：name -> 目标 enabled
    // 设计：点击启用/禁用只暂存（不写文件），全部设置好后点"保存并重载"统一写入。
    //
    // ★ LabAPI 语义变化（相对旧 EXILED 版本）：
    //   - apply 写入每个插件的 properties.yml（LabAPI 的启停配置），重启服务器后生效；
    //     LabAPI 没有运行时重载插件本体的公开 API。
    //   - reload 仅热重载各插件的配置文件（等价控制台 reload configs），
    //     不会重载插件 DLL，也不会应用启停变更。
    //   - 同服的 EXILED 插件在 apply 后会立即 ReloadPlugins 生效（走 EXILED 自身机制）。
    // 并发安全：WS/HTTP 多请求可同时 stage/clear/apply（普通 Dictionary 并发写会抛竞态异常）
    private static readonly ConcurrentDictionary<string, bool> PluginStaged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>是否 SLDataAPI 自身（禁止禁用）。</summary>
    private static bool IsSelfPlugin(LabPlugin p) =>
        p.GetType().Assembly == typeof(ControlController).Assembly;

    private static LabPlugin? FindLabPlugin(string name) =>
        PluginLoader.Plugins.Keys.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static (int, string) PluginsAction(string body)
    {
        // 支持：
        //   {}                          → 列表（enabled 读配置文件 properties.yml / EXILED 的 is_enabled）
        //   { action: "reload" }        → 热重载全部插件配置（reload configs）
        //   { action: "stage", name, enabled }  → 暂存启停（不写文件）
        //   { action: "clear" }         → 清空暂存
        //   { action: "apply" }         → 一次性写入全部暂存配置（LabAPI 插件重启生效；EXILED 插件立即重载）
        var req = Parse<PluginsRequest>(body);

        string json = MainThreadExecutor.RunOnMainThread(() =>
        {
            if (req?.action == "reload")
            {
                int count = 0;
                foreach (var p in PluginLoader.Plugins.Keys.ToList())
                {
                    if (IsSelfPlugin(p)) continue; // 自身配置被 HTTP 服务持有，热重载会得到半旧半新的状态
                    try { p.LoadConfigs(); count++; }
                    catch { /* 单个插件失败不影响其余 */ }
                }
                return Json(true, Localization.F("已热重载 {0} 个插件的配置（插件本体与启停状态需重启服务器生效）",
                    "Reloaded configs for {0} plugin(s) (plugin assemblies and enabled state require a server restart)", count));
            }

            if (req?.action == "stage")
            {
                if (string.IsNullOrWhiteSpace(req.name))
                    throw new InvalidOperationException(Localization.T("缺少 name 字段", "Missing name field"));
                bool found = FindLabPlugin(req.name) != null || ExiledInterop.FindPlugin(req.name) != null;
                if (!found)
                    throw new InvalidOperationException(Localization.F("未找到插件: {0}", "Plugin not found: {0}", req.name));
                var labSelf = FindLabPlugin(req.name);
                if (labSelf != null && IsSelfPlugin(labSelf))
                    throw new InvalidOperationException(Localization.T("禁止禁用 SLDataAPI 自身", "SLDataAPI itself cannot be disabled"));
                PluginStaged[req.name.Trim()] = req.enabled;
                string stagedAction = req.enabled
                    ? Localization.T("启用", "enable")
                    : Localization.T("禁用", "disable");
                return Json(true,
                    Localization.F("已暂存{0}插件 {1}（点\"保存并重载\"统一生效）",
                        "Staged {0} for plugin {1} (apply with \"Save and reload\")", stagedAction, req.name.Trim()),
                    new { staged = StagedSnapshot() });
            }

            if (req?.action == "clear")
            {
                PluginStaged.Clear();
                return Json(true, Localization.T("已清空暂存", "Staged changes cleared"), new { staged = StagedSnapshot() });
            }

            if (req?.action == "apply")
            {
                var applied = new List<object>();
                var failed = new List<object>();
                bool exiledTouched = false;
                foreach (var kv in PluginStaged)
                {
                    var labPlugin = FindLabPlugin(kv.Key);
                    if (labPlugin != null)
                    {
                        if (IsSelfPlugin(labPlugin))
                        {
                            failed.Add(new { name = kv.Key, reason = Localization.T("禁止禁用 SLDataAPI 自身", "SLDataAPI itself cannot be disabled") });
                            continue;
                        }
                        try
                        {
                            WriteLabPluginEnabled(labPlugin, kv.Value);
                            applied.Add(new { name = kv.Key, enabled = kv.Value,
                                note = Localization.T("重启服务器后生效", "Takes effect after a server restart") });
                        }
                        catch (Exception ex)
                        {
                            failed.Add(new { name = kv.Key, reason = ErrorMessageSanitizer.SanitizeException(ex) });
                        }
                        continue;
                    }

                    var exiledPlugin = ExiledInterop.FindPlugin(kv.Key);
                    if (exiledPlugin != null)
                    {
                        string? errReason = ExiledInterop.SetPluginEnabled(exiledPlugin, kv.Value);
                        if (errReason == null)
                        {
                            applied.Add(new { name = kv.Key, enabled = kv.Value,
                                note = Localization.T("EXILED 插件已重载生效", "EXILED plugin reloaded and applied") });
                            exiledTouched = true;
                        }
                        else
                        {
                            failed.Add(new { name = kv.Key, reason = ErrorMessageSanitizer.SanitizeForClient(errReason) });
                        }
                        continue;
                    }

                    failed.Add(new { name = kv.Key, reason = Localization.T("插件不存在", "Plugin does not exist") });
                }
                PluginStaged.Clear();

                if (exiledTouched)
                    ExiledInterop.ReloadPlugins();

                return Json(true,
                    Localization.F("已保存 {0} 个插件的启停设置", "Saved enabled state for {0} plugin(s)", applied.Count) +
                    (failed.Count > 0
                        ? Localization.F("（{0} 个失败）", " ({0} failed)", failed.Count)
                        : "") +
                    Localization.T("。LabAPI 插件需重启服务器生效。",
                        ". LabAPI plugins require a server restart."),
                    new { applied, failed });
            }

            if (req != null && !string.IsNullOrEmpty(req.action) && req.action != "list")
                throw new InvalidOperationException(Localization.F("未知 action: {0}", "Unknown action: {0}", req.action));

            // 列表：enabled 读【配置文件】（LabAPI properties.yml / EXILED is_enabled），
            // 而非运行时状态 —— 运行时可能被全局禁用/重载中，不代表配置文件里的启停设置
            var plugins = new List<object>();

            foreach (var p in PluginLoader.Plugins.Keys)
            {
                plugins.Add(new
                {
                    name = p.Name,
                    author = p.Author,
                    version = p.Version.ToString(),
                    prefix = "",
                    priority = p.Priority.ToString(),
                    enabled = p.Properties?.IsEnabled ?? true,
                    self = IsSelfPlugin(p),
                    staged = PluginStaged.TryGetValue(p.Name, out bool target) ? target : (bool?)null,
                    source = "labapi",
                });
            }

            foreach (var p in ExiledInterop.GetPlugins())
            {
                var info = ExiledInterop.GetInfo(p);
                if (info == null) continue;
                string name = info.Value.Name;
                plugins.Add(new
                {
                    name,
                    author = info.Value.Author,
                    version = info.Value.Version,
                    prefix = info.Value.Prefix,
                    priority = info.Value.Priority,
                    enabled = ExiledInterop.GetIsEnabled(p) ?? true,
                    self = false,
                    staged = PluginStaged.TryGetValue(name, out bool target) ? target : (bool?)null,
                    source = "exiled",
                });
            }

            return Json(true, "ok", new { count = plugins.Count, plugins });
        }, out var err);

        if (err != null)
            return (500, Json(false, Localization.F("插件操作失败: {0}", "Plugin operation failed: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        return (200, json);
    }

    /// <summary>把 LabAPI 插件的启停写入其 properties.yml（LabAPI/configs/&lt;端口&gt;/&lt;插件名&gt;/properties.yml）。</summary>
    private static void WriteLabPluginEnabled(LabPlugin plugin, bool enabled)
    {
        string path = ConfigurationLoader.GetConfigPath(plugin, "properties.yml");
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // 沿用 LabAPI 自己的 YAML 序列化器，保证命名/格式与其加载器兼容
        string yaml = YamlConfigParser.Serializer.Serialize(new Properties { IsEnabled = enabled });
        File.WriteAllText(path, yaml, Encoding.UTF8);

        // 同步内存态，列表展示立即反映
        if (plugin.Properties != null)
            plugin.Properties.IsEnabled = enabled;
    }

    // ------------------------------------------------------------------
    // /control/ban_list —— 封禁列表
    // ------------------------------------------------------------------
    private static (int, string) BanListAction()
    {
        string json = MainThreadExecutor.RunOnMainThread(() =>
        {
            // 游戏封禁分两类：按 UserId（Steam）和按 IP，分别读取后合并
            var list = new List<object>();
            list.AddRange(GameBanHandler.GetBans(GameBanType.UserId).Select(b => ToBanDto(b, "steam")));
            list.AddRange(GameBanHandler.GetBans(GameBanType.IP).Select(b => ToBanDto(b, "ip")));

            return Json(true, "ok", new { count = list.Count, bans = list });
        }, out var err);

        if (err != null)
            return (500, Json(false, Localization.F("封禁列表读取失败: {0}", "Failed to read ban list: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        return (200, json);
    }

    /// <summary>BanDetails → 对外 DTO。Expires/IssuanceTime 是 unix 秒（0 表示永久/未知）。</summary>
    private static object ToBanDto(GameBanDetails b, string banType)
    {
        return new
        {
            user_id = b.Id,
            original_name = b.OriginalName,
            reason = b.Reason,
            issuer = b.Issuer,
            ban_type = banType,
            expires = b.Expires,
            issuance_time = b.IssuanceTime
        };
    }

    // ------------------------------------------------------------------
    // /control/ban/revoke —— 解除封禁
    // ------------------------------------------------------------------
    private static (int, string) BanRevokeAction(string body)
    {
        var req = Parse<BanRevokeRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.user_id))
            return (400, Json(false, Localization.T("缺少 user_id 字段", "Missing user_id field"),
                code: Localization.CodeInvalidArgument));

        bool ok = MainThreadExecutor.RunOnMainThread(() =>
        {
            GameBanType bt = req.ban_type == "ip" ? GameBanType.IP : GameBanType.UserId;
            GameBanDetails? ban = GameBanHandler.GetBans(bt)
                .FirstOrDefault(b => b.Id == req.user_id);
            if (ban == null)
                return false;
            GameBanHandler.RemoveBan(ban.Id, bt, false);
            return true;
        }, out var err);

        if (err != null)
            return (500, Json(false, Localization.F("解除封禁失败: {0}", "Failed to revoke ban: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        if (!ok)
            return (404, Json(false, Localization.F("未找到该封禁记录: {0}", "Ban record not found: {0}", req.user_id),
                code: Localization.CodeNotFound));

        Log.Info($"[SLDataAPI][Control] 解除封禁 user_id={req.user_id}");
        return (200, Json(true, Localization.T("已解除封禁", "Ban revoked")));
    }

    // ------------------------------------------------------------------
    // /control/ban/add —— 新增封禁（支持离线玩家，按 UserId 或 IP）
    // ------------------------------------------------------------------
    private static (int, string) BanAddAction(string body)
    {
        var req = Parse<BanAddRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.user_id))
            return (400, Json(false, Localization.T("缺少 user_id 字段", "Missing user_id field"),
                code: Localization.CodeInvalidArgument));

        string userId = req.user_id.Trim();
        GameBanType bt = req.ban_type == "ip" ? GameBanType.IP : GameBanType.UserId;

        bool ok = MainThreadExecutor.RunOnMainThread(() =>
        {
            var details = new GameBanDetails
            {
                Id = userId,
                OriginalName = req.original_name ?? "",
                Reason = req.reason ?? "",
                Issuer = "WebUI",
                // unix 秒；0 = 永久
                Expires = req.duration <= 0
                    ? 0
                    : DateTimeOffset.UtcNow.AddMinutes(req.duration).ToUnixTimeSeconds(),
                IssuanceTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            return GameBanHandler.IssueBan(details, bt, false);
        }, out var err);

        if (err != null)
            return (500, Json(false, Localization.F("封禁失败: {0}", "Ban failed: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        if (!ok)
            return (400, Json(false, Localization.T("封禁写入失败（IssueBan 返回 false）",
                    "Failed to write ban (IssueBan returned false)"), code: Localization.CodeOperationFailed));

        Log.Info($"[SLDataAPI][Control] 新增封禁 user_id={userId} type={req.ban_type} duration={req.duration}min");
        return (200, Json(true, Localization.T("已封禁", "Banned")));
    }

    // ------------------------------------------------------------------
    // /control/logs —— 服务器日志尾部
    // 纯 IO，直接在当前线程读，不派发主线程。
    // ------------------------------------------------------------------
    private static (int, string) LogsAction(string body)
    {
        var req = Parse<LogsRequest>(body);
        try
        {
            // action=list → 列出所有可用日志文件（前端选择器用）
            if (req?.action == "list")
            {
                object list = ServerLogService.ListLogFiles();
                return (200, Json(true, "ok", list));
            }
            // 其余：尾部读取（path 非空时读取指定日志文件，路径经白名单校验）
            object data = ServerLogService.Tail(req?.lines ?? 200, req?.filter ?? "", req?.path);
            return (200, Json(true, "ok", data));
        }
        catch (ProtectedAuditFileException ex)
        {
            return (403, Json(false, ex.Message, code: Localization.CodeForbidden));
        }
        catch (Exception ex)
        {
            return (400, Json(false, ex.Message));
        }
    }

    // ------------------------------------------------------------------
    // /control/logs/status —— 五分类日志占用状态与告警阈值评估（只读，duty/admin/root 均可读）
    // ------------------------------------------------------------------
    private static (int, string) LogsStatusAction()
    {
        try
        {
            LogUsageStatusReport report = LogUsageService.ScanNow(broadcastIfChanged: true);
            JObject data = report.ToDataJObject();
            var recStatus = RecordingUsageService.GetLatestOrScan();
            if (recStatus != null)
                data["recordings"] = recStatus.ToWsEventPayload();
            string json = JsonConvert.SerializeObject(new ControlResponse
            {
                success = true,
                message = "ok",
                data = data,
                code = LogUsagePolicy.CodeLogsSizeWarning,
            });
            return (200, json);
        }
        catch (Exception ex)
        {
            return (500, Json(false, ex.Message, code: Localization.CodeInternalError));
        }
    }

    // ------------------------------------------------------------------
    // /control/files/{list|read|write} —— 文件管理（受 FileRoot 白名单约束）
    // 纯 IO，直接在当前线程执行，不派发主线程。
    // ------------------------------------------------------------------
    private static (int, string) FilesAction(string body, string kind)
    {
        var req = Parse<FilesRequest>(body);
        string root = Plugin.Instance?.Config.FileRoot ?? "";
        if (!FileService.IsEnabled(root))
            return (404, Json(false, Localization.FileRootNotConfigured, code: Localization.CodeServiceUnavailable));

        try
        {
            object data = kind switch
            {
                "list" => FileService.List(root, req?.path ?? ""),
                "read" => FileService.Read(root, req?.path ?? ""),
                "write" => FileService.Write(root, req?.path ?? "", req?.content ?? ""),
                _ => throw new InvalidOperationException(Localization.T("未知文件操作", "Unknown file operation"))
            };
            return (200, Json(true, "ok", data));
        }
        catch (ProtectedAuditFileException ex)
        {
            return (403, Json(false, ex.Message, code: Localization.CodeForbidden));
        }
        catch (Exception ex)
        {
            return (400, Json(false, ex.Message));
        }
    }

    // ------------------------------------------------------------------
    // file_root_ws：/control/files/{stat|read_chunk|write_chunk}
    // 与 files/list|read|write 同一套：FileRoot 沙箱（含 symlink/junction 拒绝）、ACL（/control/files/ 前缀）、
    // 审计（write_chunk 记录，块数据在审计里只记长度）。纯 IO，不派发主线程。
    // ------------------------------------------------------------------
    private static readonly FileUploadSessions FileUploads = new(FileService.MaxWriteBytesLimit);

    /// <summary>插件停用时清空未完成的分块上传（内存态）。</summary>
    public static void ClearFileUploads() => FileUploads.Clear();

    private static (int, string) FilesChunkAction(string body, string kind, string? actor)
    {
        if (Plugin.Instance?.Config.FileRootWs != true)
            return (404, Json(false, Localization.T("功能未开启（config: file_root_ws: false）",
                    "Feature is disabled (config: file_root_ws: false)"), code: Localization.CodeNotFound));

        string root = Plugin.Instance?.Config.FileRoot ?? "";
        if (!FileService.IsEnabled(root))
            return (404, Json(false, Localization.FileRootNotConfigured, code: Localization.CodeServiceUnavailable));

        JObject req;
        try { req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body); }
        catch { return (400, Json(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeInvalidArgument)); }
        string relPath = req["path"]?.ToString() ?? "";
        string who = actor ?? "";

        try
        {
            switch (kind)
            {
                case "stat":
                    return (200, Json(true, "ok", FileService.Stat(root, relPath)));

                case "read_chunk":
                {
                    long offset = req["offset"]?.Value<long?>() ?? 0;
                    int length = req["length"]?.Value<int?>() ?? FileService.DefaultChunkBytes;
                    return (200, Json(true, "ok", FileService.ReadChunk(root, relPath, offset, length)));
                }

                case "write_chunk":
                {
                    string action = (req["action"]?.ToString() ?? "append").Trim().ToLowerInvariant();
                    string uploadId = req["upload_id"]?.ToString() ?? "";

                    if (action == "abort")
                    {
                        bool removed = FileUploads.Abort(uploadId, who);
                        return (200, Json(true, removed
                            ? Localization.T("已取消上传", "Upload cancelled")
                            : Localization.T("会话不存在或已过期", "Session does not exist or has expired"),
                        new { upload_id = uploadId, aborted = removed }));
                    }
                    if (action != "append")
                        return (400, Json(false, Localization.F("未知 action: {0}（支持 append / abort）",
                        "Unknown action: {0} (supported: append / abort)", action), code: Localization.CodeInvalidArgument));

                    long offset = req["offset"]?.Value<long?>() ?? 0;
                    bool final = req["final"]?.Value<bool?>() ?? false;
                    string? sha = req["sha256"]?.ToString();
                    byte[] chunk;
                    try { chunk = Convert.FromBase64String(req["data"]?.ToString() ?? ""); }
                    catch { return (400, Json(false, Localization.T("data 不是合法 base64", "data is not valid base64"),
                    code: Localization.CodeInvalidArgument)); }

                    if (string.IsNullOrEmpty(uploadId))
                    {
                        if (offset != 0)
                            return (400, Json(false, Localization.T("新上传必须从 offset 0 开始（或携带 upload_id 续传）",
                                "A new upload must start at offset 0 (or include upload_id to resume)"),
                                code: Localization.CodeInvalidArgument));
                        FileService.PreflightWrite(root, relPath); // 开会话前就跑完全部写入防线，越界/受保护路径立即拒绝
                        uploadId = FileUploads.Begin(who, relPath);
                    }

                    long received = FileUploads.Append(uploadId, who, relPath, offset, chunk);
                    if (!final)
                        return (200, Json(true, "ok", new { upload_id = uploadId, received, committed = false }));

                    byte[] all = FileUploads.Complete(uploadId, who, relPath, sha);
                    object written = FileService.WriteBytes(root, relPath, all);
                    return (200, Json(true, Localization.T("已写入", "Written"),
                        new { upload_id = uploadId, received, committed = true, file = written }));
                }

                default:
                    return (400, Json(false, Localization.T("未知文件操作", "Unknown file operation"), code: Localization.CodeInvalidArgument));
            }
        }
        catch (ProtectedAuditFileException ex)
        {
            return (403, Json(false, ex.Message, code: Localization.CodeForbidden));
        }
        catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException ||
                                   ex is UnauthorizedAccessException || ex is FormatException || ex is OverflowException)
        {
            return (400, Json(false, ex.Message));
        }
    }

    /// <summary>
    /// 控制审计落盘前整形：write_chunk 的 base64 块只记长度。
    /// 危险区路径已分流至 <see cref="DangerAuditService"/> / <see cref="DangerAuditStore.PrepareAuditBody"/>。
    /// 其余端点原样（ControlLogService 仍会做密钥打码）。
    /// </summary>
    private static string AuditBody(string path, string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return body;
        if (path == "/control/files/write_chunk")
        {
            try
            {
                var o = JObject.Parse(body);
                if (o["data"] is JValue v && v.Type == JTokenType.String)
                    o["data"] = $"<base64 {((string?)v)?.Length ?? 0} chars>";
                return o.ToString(Formatting.None);
            }
            catch
            {
                return "<unparsable body>";
            }
        }
#if SCPSL15
        if (path == "/control/admin/display")
        {
            try
            {
                var o = JObject.Parse(body);
                if (o["text"] is JValue v && v.Type == JTokenType.String)
                {
                    string? rawText = (string?)v;
                    if (rawText != null && rawText.Length > 200)
                        o["text"] = DisplayKitPolicy.SummarizeAuditText(rawText, maxPreview: 120);
                }
                return o.ToString(Formatting.None);
            }
            catch
            {
                return body;
            }
        }
#endif
        return body;
    }

    // ------------------------------------------------------------------
    // /control/danger/files/* —— 危险区无沙箱全文件系统（仅 root + 原生 TLS）
    // ------------------------------------------------------------------
    private static (int, string) DangerFilesAction(string body, string kind)
    {
        JObject req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
        }
        catch
        {
            return (400, Json(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeBadRequest));
        }

        var cfg = Plugin.Instance?.Config;
        DangerLimits limits = cfg != null
            ? new DangerLimits(cfg.DangerMaxWholeFileBytes, cfg.DangerMaxChunkBytes, cfg.DangerMaxBodyBytes)
            : DangerLimits.Default;

        DangerFileResult res;
        switch (kind)
        {
            case "list":
                res = DangerFileService.List(req["path"]?.ToString());
                break;

            case "stat":
                res = DangerFileService.Stat(req["path"]?.ToString());
                break;

            case "read":
                res = DangerFileService.Read(req["path"]?.ToString(), limits);
                break;

            case "read_chunk":
            {
                long offset;
                int? length = null;
                try
                {
                    offset = req["offset"] != null && req["offset"]!.Type != JTokenType.Null
                        ? req["offset"]!.Value<long>()
                        : 0L;
                    if (req["length"] != null && req["length"]!.Type != JTokenType.Null)
                        length = req["length"]!.Value<int>();
                }
                catch
                {
                    return (400, Json(false, Localization.T("offset 或 length 参数格式非法", "Invalid offset or length parameter"),
                        code: Localization.CodeBadRequest));
                }
                res = DangerFileService.ReadChunk(req["path"]?.ToString(), offset, length, limits);
                break;
            }

            case "write":
            {
                bool overwrite = req["overwrite"]?.Value<bool?>() ?? false;
                string? dataB64 = req["data_base64"]?.Type == JTokenType.String
                    ? req["data_base64"]!.Value<string>()
                    : null;
                res = DangerFileService.Write(req["path"]?.ToString(), dataB64, overwrite, limits);
                break;
            }

            case "write_chunk":
            {
                long offset;
                try
                {
                    offset = req["offset"] != null && req["offset"]!.Type != JTokenType.Null
                        ? req["offset"]!.Value<long>()
                        : 0L;
                }
                catch
                {
                    return (400, Json(false, Localization.T("offset 参数格式非法", "Invalid offset parameter"),
                        code: Localization.CodeBadRequest));
                }
                bool truncate = req["truncate"]?.Value<bool?>() ?? false;
                string? dataB64 = req["data_base64"]?.Type == JTokenType.String
                    ? req["data_base64"]!.Value<string>()
                    : null;

                bool hasUploadId = req["upload_id"] != null && req["upload_id"]!.Type != JTokenType.Null;
                bool hasUploadOnlyField =
                    (req["final"] != null && req["final"]!.Type != JTokenType.Null) ||
                    (req["sha256"] != null && req["sha256"]!.Type != JTokenType.Null);
                if (!hasUploadId && hasUploadOnlyField)
                {
                    return (400, Json(false, Localization.T(
                        "final / sha256 仅能与 upload_id 一起使用",
                        "final / sha256 can only be used together with upload_id"),
                        code: Localization.CodeBadRequest));
                }

                if (hasUploadId)
                {
                    bool finalChunk;
                    bool overwriteOnCommit;
                    try
                    {
                        finalChunk = req["final"]?.Value<bool?>() ?? false;
                        overwriteOnCommit = req["overwrite"]?.Value<bool?>() ?? false;
                    }
                    catch
                    {
                        return (400, Json(false, Localization.T("final 或 overwrite 参数格式非法", "Invalid final or overwrite parameter"),
                            code: Localization.CodeBadRequest));
                    }
                    res = DangerFileService.WriteChunkUpload(
                        req["path"]?.ToString(),
                        req["upload_id"]?.ToString(),
                        offset,
                        dataB64,
                        finalChunk,
                        req["sha256"]?.ToString(),
                        overwriteOnCommit,
                        limits);
                    break;
                }

                res = DangerFileService.WriteChunk(req["path"]?.ToString(), offset, dataB64, truncate, limits);
                break;
            }

            case "upload_status":
                res = DangerFileService.UploadStatus(req["path"]?.ToString(), req["upload_id"]?.ToString());
                break;

            case "upload_abort":
                res = DangerFileService.UploadAbort(req["path"]?.ToString(), req["upload_id"]?.ToString());
                break;

            case "delete":
            {
                bool recursive = req["recursive"]?.Value<bool?>() ?? false;
                res = DangerFileService.Delete(req["path"]?.ToString(), recursive);
                break;
            }

            case "mkdir":
                res = DangerFileService.Mkdir(req["path"]?.ToString());
                break;

            case "move":
            {
                bool overwrite = req["overwrite"]?.Value<bool?>() ?? false;
                res = DangerFileService.Move(req["from"]?.ToString(), req["to"]?.ToString(), overwrite);
                break;
            }

            default:
                return (400, Json(false, Localization.T("未知文件操作", "Unknown file operation"), code: Localization.CodeBadRequest));
        }

        return (res.Status, Json(res.Success, res.Message, res.Data!, code: res.Code));
    }

    // ------------------------------------------------------------------
    // /control/danger/status 与 /control/whoami —— 任意已鉴权 Key 可调用的探测端点（不写审计）
    // ------------------------------------------------------------------
    private static (int, string) DangerStatusAction(string? actor, bool isTls)
    {
        var cfg = Plugin.Instance?.Config;
        bool master = cfg?.DangerZoneEnabled == true;
        bool isRoot = false;
        if (!string.IsNullOrEmpty(actor) && ApiKeyService.TryGetTemplate(actor, out string tmpl))
            isRoot = RootKeyPolicy.IsRootTemplate(tmpl);

        DangerLimits limits = cfg != null
            ? new DangerLimits(cfg.DangerMaxWholeFileBytes, cfg.DangerMaxChunkBytes, cfg.DangerMaxBodyBytes, cfg.DangerRecordingChunkBytes, cfg.DangerPluginMaxBytes)
            : DangerLimits.Default;

        return (200, Json(true, "ok", new
        {
            enabled = master,
            files_enabled = master && cfg?.DangerFilesEnabled == true,
            terminal_enabled = master && cfg?.DangerTerminalEnabled == true,
            recordings_enabled = master && cfg?.DangerRecordingsEnabled == true,
            plugins_enabled = master && cfg?.DangerPluginsEnabled == true,
            replays_enabled = master && cfg?.DangerReplaysEnabled == true,
            replay_recording_enabled = cfg?.RoundReplay == true,
            native_tls = isTls,
            root_key_exists = ApiKeyService.RootKeyExists,
            caller_is_root = isRoot,
            limits = new
            {
                whole_file_bytes = limits.MaxWholeFileBytes,
                chunk_bytes = limits.MaxChunkBytes,
                body_bytes = limits.MaxBodyBytes,
                recording_chunk_bytes = limits.RecordingChunkBytes,
                plugin_max_bytes = limits.PluginMaxBytes,
                replay_chunk_bytes = limits.RecordingChunkBytes,
                replay_max_frame_bytes = ReplayFiles.ClampMaxFrameBytes(cfg?.ReplayMaxFrameBytes ?? ReplayFiles.DefaultMaxFrameBytes),
                replay_max_frames = ReplayCatalog.MaxFramesPerRequest,
            },
        }));
    }

    private static (int, string) WhoAmIAction(string? actor)
    {
        if (string.IsNullOrEmpty(actor) || !ApiKeyService.TryGetTemplate(actor, out string tmpl))
            return (401, Json(false, Localization.T("API Key 无效或缺失", "API key is invalid or missing"), code: Localization.CodeUnauthorized));

        return (200, Json(true, "ok", new { key_id = actor, role = (tmpl ?? "").Trim().ToLowerInvariant() }));
    }

    // ------------------------------------------------------------------
    // /control/danger/recordings/* —— 危险区语音录音只读 API（仅 root + 原生 TLS + danger_recordings_enabled）
    // ------------------------------------------------------------------
    private static readonly object RecordingCatalogLock = new object();
    private static RecordingCatalog? _recordingCatalog;
    private static string _recordingCatalogRawDir = "";

    internal static RecordingCatalog GetRecordingCatalog()
    {
        string dir = VoiceRecorder.EffectiveDir;
        lock (RecordingCatalogLock)
        {
            if (_recordingCatalog == null || !string.Equals(_recordingCatalogRawDir, dir, StringComparison.Ordinal))
            {
                _recordingCatalog = new RecordingCatalog(dir);
                _recordingCatalogRawDir = dir;
            }
            return _recordingCatalog;
        }
    }

    private static (int, string) DangerRecordingsAction(string body, string kind)
    {
        JObject req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
        }
        catch
        {
            return (400, Json(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeBadRequest));
        }

        var cfg = Plugin.Instance?.Config;
        RecordingCatalog catalog = GetRecordingCatalog();
        string currentRound = VoiceRecorder.CurrentRoundBase;

        RecordingCatalogResult res;
        switch (kind)
        {
            case "list":
            {
                int? limit = null;
                if (req["limit"] != null && req["limit"]!.Type != JTokenType.Null)
                {
                    if (req["limit"]!.Type != JTokenType.Integer)
                    {
                        return (400, Json(false, Localization.T("limit 参数格式非法", "Invalid limit parameter"),
                            code: Localization.CodeInvalidArgument));
                    }
                    try
                    {
                        limit = req["limit"]!.Value<int>();
                    }
                    catch
                    {
                        return (400, Json(false, Localization.T("limit 参数格式非法", "Invalid limit parameter"),
                            code: Localization.CodeInvalidArgument));
                    }
                }

                bool recordingEnabled = cfg != null && cfg.VoiceEnabled && cfg.VoiceRecordEnabled;
                res = catalog.List(limit, recordingEnabled, currentRound);
                break;
            }

            case "timeline":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                if (!TryParseTrackSelectorArray(req["include"], out List<string>? include) ||
                    !TryParseTrackSelectorArray(req["exclude"], out List<string>? exclude))
                {
                    return (400, Json(false,
                        Localization.T("无效的 include 或 exclude 参数（需为字符串或整数数组）", "Invalid include or exclude parameter (must be an array of strings or integers)"),
                        code: Localization.CodeInvalidArgument));
                }
                res = catalog.GetTimeline(id, include, exclude, currentRound);
                break;
            }

            case "read_chunk":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                string? file = req["file"]?.Type == JTokenType.String ? req["file"]!.Value<string>() : null;
                string? trackId = null;
                if (req["track_id"] != null && req["track_id"]!.Type != JTokenType.Null)
                {
                    if (req["track_id"]!.Type != JTokenType.String)
                    {
                        return (400, Json(false,
                            Localization.T("缺少或无效的 track_id 参数（需匹配 p<PlayerId> 或 n<netId>）", "Missing or invalid track_id parameter (must match p<PlayerId> or n<netId>)"),
                            code: Localization.CodeInvalidArgument));
                    }
                    trackId = req["track_id"]!.Value<string>();
                }
                if (!TryParseTrackSelectorArray(req["include"], out List<string>? include) ||
                    !TryParseTrackSelectorArray(req["exclude"], out List<string>? exclude))
                {
                    return (400, Json(false,
                        Localization.T("无效的 include 或 exclude 参数（需为字符串或整数数组）", "Invalid include or exclude parameter (must be an array of strings or integers)"),
                        code: Localization.CodeInvalidArgument));
                }
                long offset;
                int? length = null;
                try
                {
                    offset = req["offset"] != null && req["offset"]!.Type != JTokenType.Null
                        ? req["offset"]!.Value<long>()
                        : 0L;
                    if (req["length"] != null && req["length"]!.Type != JTokenType.Null)
                        length = req["length"]!.Value<int>();
                }
                catch
                {
                    return (400, Json(false, Localization.T("offset 或 length 参数格式非法", "Invalid offset or length parameter"),
                        code: Localization.CodeBadRequest));
                }

                int cap = cfg != null
                    ? DangerLimits.ClampRecordingChunkBytes(cfg.DangerRecordingChunkBytes)
                    : DangerLimits.DefaultRecordingChunkBytes;
                res = catalog.ReadChunk(id, file, offset, length, cap, trackId, include, exclude, currentRound);
                break;
            }

            default:
                return (404, Json(false, Localization.NotFound, code: Localization.CodeNotFound));
        }

        return (res.Status, Json(res.Success, res.Message, res.Data!, code: res.Code));
    }

    private static bool TryParseTrackSelectorArray(JToken? token, out List<string>? selectors)
    {
        selectors = null;
        if (token == null || token.Type == JTokenType.Null)
            return true;
        if (token is not JArray arr)
            return false;

        var list = new List<string>(arr.Count);
        for (int i = 0; i < arr.Count; i++)
        {
            JToken item = arr[i];
            if (item.Type == JTokenType.String)
            {
                list.Add(item.Value<string>() ?? "");
            }
            else if (item.Type == JTokenType.Integer)
            {
                try { list.Add(item.Value<long>().ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                catch { return false; }
            }
            else
            {
                return false;
            }
        }
        selectors = list;
        return true;
    }

    // ------------------------------------------------------------------
    // /control/danger/replays/* —— 危险区回合移动回放只读 API（仅 root + 原生 TLS + danger_replays_enabled）
    // ------------------------------------------------------------------
    private static readonly object ReplayCatalogLock = new object();
    private static ReplayCatalog? _replayCatalog;
    private static string _replayCatalogRawDir = "";

    internal static ReplayCatalog GetReplayCatalog()
    {
        string dir = ReplayRecorder.EffectiveDir;
        lock (ReplayCatalogLock)
        {
            if (_replayCatalog == null || !string.Equals(_replayCatalogRawDir, dir, StringComparison.Ordinal))
            {
                _replayCatalog = new ReplayCatalog(dir);
                _replayCatalogRawDir = dir;
            }
            return _replayCatalog;
        }
    }

    private static (int, string) DangerReplaysAction(string body, string kind)
    {
        JObject req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
        }
        catch
        {
            return (400, Json(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeBadRequest));
        }

        var cfg = Plugin.Instance?.Config;
        ReplayCatalog catalog = GetReplayCatalog();
        string currentRound = ReplayRecorder.CurrentRoundBase;

        ReplayCatalogResult res;
        switch (kind)
        {
            case "list":
            {
                int? limit = null;
                if (req["limit"] != null && req["limit"]!.Type != JTokenType.Null)
                {
                    if (req["limit"]!.Type != JTokenType.Integer)
                    {
                        return (400, Json(false, Localization.T("limit 参数格式非法", "Invalid limit parameter"),
                            code: Localization.CodeInvalidArgument));
                    }
                    try
                    {
                        limit = req["limit"]!.Value<int>();
                    }
                    catch
                    {
                        return (400, Json(false, Localization.T("limit 参数格式非法", "Invalid limit parameter"),
                            code: Localization.CodeInvalidArgument));
                    }
                }

                res = catalog.List(limit, cfg?.RoundReplay == true, currentRound);
                break;
            }

            case "frames":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                long fromMs = 0L;
                long? toMs = null;
                int? maxFrames = null;
                try
                {
                    if (req["from_ms"] != null && req["from_ms"]!.Type != JTokenType.Null)
                    {
                        if (req["from_ms"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        fromMs = req["from_ms"]!.Value<long>();
                    }
                    if (req["to_ms"] != null && req["to_ms"]!.Type != JTokenType.Null)
                    {
                        if (req["to_ms"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        toMs = req["to_ms"]!.Value<long>();
                    }
                    if (req["max_frames"] != null && req["max_frames"]!.Type != JTokenType.Null)
                    {
                        if (req["max_frames"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        maxFrames = req["max_frames"]!.Value<int>();
                    }
                }
                catch
                {
                    return (400, Json(false, Localization.T("from_ms、to_ms 或 max_frames 参数格式非法", "Invalid from_ms, to_ms, or max_frames parameter"),
                        code: Localization.CodeInvalidArgument));
                }

                res = catalog.GetFrames(id, fromMs, toMs, maxFrames, currentRound);
                break;
            }

            case "map":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                res = catalog.GetMap(id, currentRound);
                break;
            }

            case "read_chunk":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                string? file = req["file"]?.Type == JTokenType.String ? req["file"]!.Value<string>() : null;
                long offset;
                int? length = null;
                try
                {
                    offset = req["offset"] != null && req["offset"]!.Type != JTokenType.Null
                        ? req["offset"]!.Value<long>()
                        : 0L;
                    if (req["length"] != null && req["length"]!.Type != JTokenType.Null)
                        length = req["length"]!.Value<int>();
                }
                catch
                {
                    return (400, Json(false, Localization.T("offset 或 length 参数格式非法", "Invalid offset or length parameter"),
                        code: Localization.CodeBadRequest));
                }

                int cap = cfg != null
                    ? DangerLimits.ClampRecordingChunkBytes(cfg.DangerRecordingChunkBytes)
                    : DangerLimits.DefaultRecordingChunkBytes;
                res = catalog.ReadChunk(id, file, offset, length, cap, currentRound);
                break;
            }

            default:
                return (404, Json(false, Localization.NotFound, code: Localization.CodeNotFound));
        }

        return (res.Status, Json(res.Success, res.Message, res.Data!, code: res.Code));
    }

    // ------------------------------------------------------------------
    // /control/danger/plugins/* —— 危险区插件上传 / 检查 / 安装 / 确认重启（仅 root + 原生 TLS + danger_plugins_enabled）
    // ------------------------------------------------------------------
    private static (int, string) DangerPluginsAction(string body, string kind, string? actor, string? remoteAddress)
    {
        JObject req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
        }
        catch
        {
            return (400, Json(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeBadRequest));
        }

        if (kind == "restart")
        {
            string? confirm = req["confirm"]?.Type == JTokenType.String ? req["confirm"]!.Value<string>() : null;
            if (!PluginInspector.IsRestartConfirmed(confirm))
            {
                return (400, Json(false,
                    PluginInspector.RestartConfirmationRequiredMessage(),
                    new { code = Localization.CodeRestartConfirmationRequired },
                    code: Localization.CodeRestartConfirmationRequired));
            }

            SchedulePluginServerRestart("manual", PluginInspector.RestartDelaySeconds, actor, remoteAddress);
            return (200, Json(true,
                Localization.F("已计划在 {0} 秒后重启服务器", "Server restart scheduled in {0} seconds", PluginInspector.RestartDelaySeconds),
                new
                {
                    restart_scheduled = true,
                    restart_in_seconds = PluginInspector.RestartDelaySeconds,
                }));
        }

        var cfg = Plugin.Instance?.Config;
        DangerLimits limits = cfg != null
            ? new DangerLimits(cfg.DangerMaxWholeFileBytes, cfg.DangerMaxChunkBytes, cfg.DangerMaxBodyBytes, cfg.DangerRecordingChunkBytes, cfg.DangerPluginMaxBytes)
            : DangerLimits.Default;
        string stagingDir = PluginInspector.ResolveStagingDir(ApiKeyService.ConfigDirectory);

        PluginOperationResult res;
        switch (kind)
        {
            case "upload_chunk":
            {
                long offset;
                bool finalChunk;
                try
                {
                    offset = req["offset"] != null && req["offset"]!.Type != JTokenType.Null
                        ? req["offset"]!.Value<long>()
                        : 0L;
                    finalChunk = req["final"]?.Value<bool?>() ?? false;
                }
                catch
                {
                    return (400, Json(false, Localization.T("offset 或 final 参数格式非法", "Invalid offset or final parameter"),
                        code: Localization.CodeBadRequest));
                }

                string? dataB64 = req["data_base64"]?.Type == JTokenType.String
                    ? req["data_base64"]!.Value<string>()
                    : null;

                res = PluginInspector.UploadChunk(
                    stagingDir,
                    req["upload_id"]?.ToString(),
                    offset,
                    dataB64,
                    finalChunk,
                    req["sha256"]?.ToString(),
                    limits);
                break;
            }

            case "upload_status":
                res = PluginInspector.UploadStatus(stagingDir, req["upload_id"]?.ToString());
                break;

            case "upload_abort":
                res = PluginInspector.UploadAbort(stagingDir, req["upload_id"]?.ToString());
                break;

            case "inspect":
            {
                string? selfPath = Plugin.Instance?.FilePath;
                string? labApiDir = string.IsNullOrWhiteSpace(selfPath) ? null : Path.GetDirectoryName(selfPath);
                string? exiledDir = ExiledInterop.GetPluginsDirectory();
                res = PluginInspector.InspectStaged(
                    stagingDir,
                    req["upload_id"]?.ToString(),
                    req["target"]?.ToString(),
                    labApiDir,
                    exiledDir,
                    selfPath);
                break;
            }

            case "install":
            {
                bool overwrite;
                bool restart;
                try
                {
                    overwrite = req["overwrite"]?.Value<bool?>() ?? false;
                    restart = req["restart"]?.Value<bool?>() ?? false;
                }
                catch
                {
                    return (400, Json(false, Localization.T("overwrite 或 restart 参数格式非法", "Invalid overwrite or restart parameter"),
                        code: Localization.CodeBadRequest));
                }

                string? confirm = req["confirm"]?.Type == JTokenType.String ? req["confirm"]!.Value<string>() : null;
                string? expectedSha256 = req["expected_sha256"]?.Type == JTokenType.String
                    ? req["expected_sha256"]!.Value<string>()
                    : null;

                string? selfPath = Plugin.Instance?.FilePath;
                string? labApiDir = string.IsNullOrWhiteSpace(selfPath) ? null : Path.GetDirectoryName(selfPath);
                string? exiledDir = ExiledInterop.GetPluginsDirectory();

                res = PluginInspector.InstallStaged(
                    stagingDir,
                    req["upload_id"]?.ToString(),
                    req["target"]?.ToString(),
                    overwrite,
                    expectedSha256,
                    restart,
                    confirm,
                    labApiDir,
                    exiledDir,
                    selfPath);

                if (res.Success && res.Install != null)
                {
                    DangerAuditService.Record(
                        keyId: actor,
                        ip: remoteAddress,
                        endpoint: PluginInspector.AuditEndpointInstall,
                        body: PluginInspector.BuildInstallAuditBody(res.Install),
                        success: true,
                        status: 200,
                        message: res.Message);

                    Log.Warn($"[SLDataAPI][DangerPlugins] 已安装插件 {res.Install.Name} v{res.Install.Version} -> {res.Install.TargetPath} (sha256={res.Install.Sha256}, replaced={res.Install.Replaced}, by={TerminalRedactor.SanitizeKeyId(actor)})。");

                    if (res.Install.RestartScheduled)
                    {
                        SchedulePluginServerRestart(
                            "plugin_install",
                            PluginInspector.RestartDelaySeconds,
                            actor,
                            remoteAddress,
                            res.Install.UploadId,
                            res.Install.Name);
                    }
                }
                break;
            }

            default:
                return (404, Json(false, Localization.NotFound, code: Localization.CodeNotFound));
        }

        return (res.Status, Json(res.Success, res.Message, res.Data!, code: res.Code));
    }

    private static void SchedulePluginServerRestart(
        string reason,
        int delaySeconds,
        string? actor,
        string? remoteAddress,
        string? uploadId = null,
        string? pluginName = null)
    {
        string byKeyId = TerminalRedactor.SanitizeKeyId(actor);
        try
        {
            WsControlService.BroadcastServerRestartScheduled(
                PluginInspector.BuildRestartScheduledEventData(reason, delaySeconds, byKeyId));
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI][DangerPlugins] 广播 server.restart_scheduled 异常（忽略）: {ex.Message}");
        }

        Log.Warn($"[SLDataAPI][DangerPlugins] 已由 {byKeyId} 计划在 {delaySeconds} 秒后重启服务器（原因: {reason}）。");

        DangerAuditService.Record(
            keyId: actor,
            ip: remoteAddress,
            endpoint: PluginInspector.AuditEndpointRestart,
            body: PluginInspector.BuildRestartAuditBody(reason, delaySeconds, byKeyId, uploadId, pluginName),
            success: true,
            status: 200,
            message: Localization.F("已计划在 {0} 秒后重启服务器", "Server restart scheduled in {0} seconds", delaySeconds));

        Action triggerRestart = () =>
        {
            try
            {
                Log.Warn($"[SLDataAPI][DangerPlugins] 正在执行计划的服务器重启（原因: {reason}，触发者: {byKeyId}）...");
                Server.Restart();
            }
            catch (Exception ex)
            {
                Log.Error($"[SLDataAPI][DangerPlugins] 执行计划的服务器重启失败: {ex}");
            }
        };

        try
        {
            MEC.Timing.CallDelayed((float)delaySeconds, triggerRestart);
        }
        catch
        {
            System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(delaySeconds)).ContinueWith(_ =>
            {
                MainThreadExecutor.RunOnMainThread(triggerRestart, out var err);
                if (err != null)
                    Log.Error($"[SLDataAPI][DangerPlugins] 派发主线程重启失败: {err}");
            });
        }
    }

    // ------------------------------------------------------------------
    // /control/danger/audit/{query|export} —— 危险区全量合并审计检索与导出（仅 root + 原生 TLS）
    // ------------------------------------------------------------------
    private static (int, string) DangerAuditQueryAction(string body)
    {
        if (!DangerAuditQuery.TryParseQueryFilter(body, out var filter, out string parseErr))
            return (400, Json(false, parseErr, code: Localization.CodeBadRequest));

        var items = DangerAuditQuery.LoadFromFiles(
            ControlLogService.FilePath,
            TerminalService.CurrentSettings.AuditLogPath,
            DangerAuditService.FilePath);

        if (!DangerAuditQuery.TryExecuteQuery(items, filter, out var page, out string queryErr) || page == null)
            return (400, Json(false, queryErr, code: Localization.CodeBadRequest));

        return (200, Json(true, "ok", page.ToDataJObject()));
    }

    private static (int, string) DangerAuditExportAction()
    {
        var items = DangerAuditQuery.LoadFromFiles(
            ControlLogService.FilePath,
            TerminalService.CurrentSettings.AuditLogPath,
            DangerAuditService.FilePath);

        var exported = DangerAuditQuery.ExecuteExport(items, DateTime.UtcNow);
        return (200, Json(true, "ok", exported.ToDataJObject()));
    }

    // ------------------------------------------------------------------
    // /control/danger/terminal/exec —— 危险区远程系统命令单次执行（仅 root + 原生 TLS）
    // ------------------------------------------------------------------
    private static (int, string) TerminalExecAction(string body, string? actor, string? remoteAddress)
    {
        var cfg = Plugin.Instance?.Config;
        TerminalSettings settings = cfg != null ? TerminalService.BuildSettings(cfg) : TerminalService.CurrentSettings;
        if (!settings.Enabled)
        {
            return (404, Json(false, Localization.DangerTerminalDisabled,
                new { code = Localization.CodeDangerTerminalDisabled },
                code: Localization.CodeDangerTerminalDisabled));
        }

        TerminalExecRequest? req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? null : JsonConvert.DeserializeObject<TerminalExecRequest>(body);
        }
        catch
        {
            return (400, Json(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeInvalidArgument));
        }

        if (req == null || string.IsNullOrWhiteSpace(req.command))
            return (400, Json(false, Localization.T("缺少 command 字段", "Missing command field"),
                code: Localization.CodeInvalidArgument));

        int? requestedTimeout = req.timeout_seconds ?? req.timeout;
        if (!TerminalPolicy.TryResolveExecTimeout(requestedTimeout, settings.ExecTimeoutSeconds,
                out int effectiveTimeout, out string timeoutErr))
        {
            return (400, Json(false, timeoutErr, code: Localization.CodeInvalidArgument));
        }

        bool ran = TerminalRunner.TryExecute(
            settings,
            req.command,
            effectiveTimeout,
            out TerminalExecResult? result,
            out string runErr,
            out string runErrCode);

        if (!ran || result == null)
        {
            if (!TerminalAuditLogger.TryAppendToFile(settings.AuditLogPath, new TerminalAuditEntry
                {
                    Utc = DateTime.UtcNow,
                    Event = TerminalAuditLogger.EventExec,
                    KeyId = actor ?? "",
                    RemoteAddress = remoteAddress ?? "unknown",
                    SessionId = null,
                    Command = req.command,
                    ExitCode = null,
                    DurationMs = 0,
                    TimedOut = false,
                    Truncated = false,
                    Reason = TerminalPolicy.AuditReasonForFailure(runErrCode),
                }, out string? failAuditErr) && !string.IsNullOrEmpty(failAuditErr))
            {
                Log.Warn($"[SLDataAPI][Terminal] 写入终端审计日志失败: {failAuditErr}");
            }

            if (runErrCode == Localization.CodeTooManyRequests)
            {
                return (429, Json(false, runErr,
                    new { code = Localization.CodeTooManyRequests, max_sessions = settings.MaxSessions },
                    code: Localization.CodeTooManyRequests));
            }

            if (runErrCode == Localization.CodeDangerZoneDisabled)
            {
                return (404, Json(false, runErr,
                    new { code = Localization.CodeDangerZoneDisabled },
                    code: Localization.CodeDangerZoneDisabled));
            }

            int failStatus = runErrCode == Localization.CodeInvalidArgument ? 400 : 500;
            return (failStatus, Json(false, runErr, code: runErrCode));
        }

        if (!TerminalAuditLogger.TryAppendToFile(settings.AuditLogPath, new TerminalAuditEntry
            {
                Utc = DateTime.UtcNow,
                Event = TerminalAuditLogger.EventExec,
                KeyId = actor ?? "",
                RemoteAddress = remoteAddress ?? "unknown",
                SessionId = null,
                Command = req.command,
                ExitCode = result.ExitCode,
                DurationMs = result.DurationMs,
                TimedOut = result.TimedOut,
                Truncated = result.Truncated,
            }, out string? auditErr) && !string.IsNullOrEmpty(auditErr))
        {
            Log.Warn($"[SLDataAPI][Terminal] 写入终端审计日志失败: {auditErr}");
        }

        return (200, Json(true, "ok", new
        {
            stdout = result.Stdout,
            stderr = result.Stderr,
            exit_code = result.ExitCode,
            timed_out = result.TimedOut,
            truncated = result.Truncated,
            duration_ms = result.DurationMs,
        }));
    }

    // ------------------------------------------------------------------
    // adapted_plugin_actions：POST /control/adapted/<plugin_id>/<action>
    // 鉴权 / ACL 已在传输层完成（HttpServer / WsControlService：API Key + EndpointAcl，默认拒绝）；
    // 一律按写操作计（IsWriteOperation 默认 true），经 Handle 统一写入 control_log。
    // 处理器在主线程执行（MainThreadExecutor，超时 3s）。
    // ------------------------------------------------------------------
    internal const string AdaptedActionPrefix = "/control/adapted/";

    private static (int, string) AdaptedPluginAction(string path, string body, string? actor)
    {
        if (Plugin.Instance?.Config.AdaptedPluginActions != true)
            return (404, Json(false, Localization.T("功能未开启（config: adapted_plugin_actions: false）",
                    "Feature is disabled (config: adapted_plugin_actions: false)"), code: Localization.CodeNotFound));

        string rest = path.Substring(AdaptedActionPrefix.Length);
        string[] segs = rest.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length != 2)
            return (404, Json(false, Localization.T("路径不存在（需要 /control/adapted/<plugin_id>/<action>）",
                "Path not found (expected /control/adapted/<plugin_id>/<action>)"), code: Localization.CodeNotFound));

        string pluginId = segs[0];
        string actionPath = segs[1];
        if (pluginId.Contains("..") || actionPath.Contains(".."))
            return (400, Json(false, Localization.T("invalid path", "invalid path"), code: Localization.CodeInvalidArgument));

        if (!string.IsNullOrWhiteSpace(body))
        {
            try { JToken.Parse(body); }
            catch { return (400, Json(false, Localization.T("请求体不是合法 JSON", "Request body is not valid JSON"),
                code: Localization.CodeInvalidArgument)); }
        }

        string transport = RuntimeSettings.ControlTransport;
        var (st, data) = MainThreadExecutor.RunOnMainThread(
            () => PluginEndpointRegistry.HandleActionOnMainThread(pluginId, actionPath, body ?? "", actor ?? "", transport),
            out var err,
            timeoutMs: PluginEndpointRegistry.ActionTimeoutMs);

        if (err != null)
        {
            Log.Warn($"[SLDataAPI][Control] adapted action dispatch failed {pluginId}/{actionPath}: {err.Message}");
            return (504, Json(false, Localization.T("动作超时或派发失败", "Action timed out or dispatch failed"),
                code: Localization.CodeTimeout));
        }

        if (st >= 200 && st < 300)
        {
            JToken? token = null;
            if (!string.IsNullOrEmpty(data))
            {
                try { token = JToken.Parse(data!); } catch { token = JValue.CreateString(data); }
            }
            return (200, Json(true, "ok", new { plugin_id = pluginId, action = actionPath, result = token }));
        }

        // 插件 / 注册表返回的错误体形如 {"success":false,"message":...}，统一转成 ControlResponse
        string msg = Localization.T("动作失败", "Action failed");
        try { msg = JObject.Parse(data ?? "{}")["message"]?.ToString() ?? msg; } catch { /* 留默认 */ }
        return (st <= 0 ? 500 : st, Json(false, msg, code: Localization.ErrorCodeFor(st <= 0 ? 500 : st, msg)));
    }

    // ------------------------------------------------------------------
    // 2.6 辅助：占位 / 玩家档案只读 / 审计列表 / 地图路径拆分
    // ------------------------------------------------------------------
    private static (int, string) Stub501(string name) =>
        (501, Json(false, Localization.F("端点尚未实现: {0}", "Endpoint not implemented: {0}", name),
            code: Localization.CodeNotImplemented));

    private static (int, string) PlayerDataAction(string body)
    {
        var req = Parse<PlayerActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.T("缺少 target 字段", "Missing target field"), code: Localization.CodeInvalidArgument));

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            // 不按 IP 匹配：UserId 精确 → PlayerId → UserId（忽略大小写）→ 昵称精确 → 昵称模糊
            var p = Player.Get(req.target) ?? FindPlayerWithoutIp(req.target);
            if (p == null)
                throw new InvalidOperationException(Localization.F("未找到玩家: {0}", "Player not found: {0}", req.target));
            // 14.2.8：PlayerEffectsController.EnabledEffects（旧版自动回落），效果可提供开门权限（TemporaryBypass）
            var enabled = HolidayFeatures.EnabledEffects(p.ReferenceHub);
            var effectDoor = Interactables.Interobjects.DoorUtils.DoorPermissionFlags.None;
            foreach (var e in enabled)
                effectDoor |= HolidayFeatures.EffectDoorPermissions(e);
            bool isChaosCar = ScpSl15EntityBridge.TryGetChaosCarState(
                p, includeDriver: true, out var carSnap, out var carPos, out _, out var carRoom, out var carZone);
            var effectivePos = isChaosCar ? carPos : p.Position;
            Room? effectiveRoomObj = isChaosCar ? carRoom : p.Room;
            string? effectiveZoneOverride = isChaosCar ? carZone.ToString() : null;
#if SCPSL15
            if (!isChaosCar && effectiveRoomObj == null && p.IsAlive &&
                ScpSl15FacilityProbe.TryResolveRoomAtPosition(effectivePos, out var fallbackRoom) && fallbackRoom != null)
            {
                effectiveRoomObj = fallbackRoom;
                if (p.Zone == MapGeneration.FacilityZone.None)
                    effectiveZoneOverride = fallbackRoom.Zone.ToString();
            }
#endif
            string effectiveRoom = effectiveRoomObj?.Name.ToString() ?? "";
            string? roomSublevel = null;
#if SCPSL15
            try
            {
                if (effectiveRoomObj?.Base is global::MapGeneration.Rooms.MultiLevelRoomIdentifier mlr &&
                    mlr.TryGetLevel(effectivePos, out var levelName))
                    roomSublevel = levelName.ToString();
            }
            catch { /* 多层房间子层读取失败时省略 */ }
#endif

            var data = new Dictionary<string, object?>
            {
                ["nickname"] = p.Nickname,
                ["userid"] = p.UserId,
                ["player_id"] = p.PlayerId,
                ["role"] = p.Role.ToString(),
                ["health"] = p.Health,
                ["position"] = new { x = effectivePos.x, y = effectivePos.y, z = effectivePos.z },
                ["room"] = effectiveRoom,
                ["effects"] = enabled.Select(HolidayFeatures.DescribeEffect).ToList(),
                ["temporary_bypass"] = HolidayFeatures.DescribeTemporaryBypass(enabled),
                ["effect_door_permissions"] = effectDoor.ToString(),
            };
            // 扩展字段（逐项容错，读取失败为 null；不含 IP）
            foreach (var kv in PlayerDataExtras(p, carSnap, effectiveZoneOverride, roomSublevel))
                data[kv.Key] = kv.Value;
            return (200, Json(true, "ok", data));
        }, out var err);
        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    private static (int, string) AuditListAction(string body, string? actor)
    {
        try
        {
            int limit = 100;
            try
            {
                var jo = string.IsNullOrWhiteSpace(body) ? null : JObject.Parse(body);
                if (jo?["limit"] != null) limit = Math.Max(1, Math.Min(500, (int)jo["limit"]!));
            }
            catch { /* 忽略 body 解析，用默认 limit */ }

            string template = "";
            if (!string.IsNullOrEmpty(actor))
                ApiKeyService.TryGetTemplate(actor, out template);

            string scope = ControlAuditView.ScopeForViewer(template);
            bool includeIp = ControlAuditView.CanSeeIp(template);

            // 先过滤掉历史可能残留的危险区/终端条目，再按查看者权限过滤（duty / admin 仅看自己，root 看全量），按新→旧取 limit 条
            var raw = ControlLogService.LoadAll()
                .AsEnumerable()
                .Reverse()
                .Where(e => ControlAuditView.IsControlAuditEndpoint(e.endpoint) &&
                            ControlAuditView.CanSeeEntry(e.actor, actor, template))
                .Take(limit)
                .ToList();

            var entries = new JArray();
            foreach (var e in raw)
            {
                var item = new JObject
                {
                    ["time"] = e.time,
                    ["actor"] = e.actor,
                    ["endpoint"] = e.endpoint,
                    ["body"] = ControlAuditView.BodyForViewer(e.body, e.actor, actor, template),
                    ["success"] = e.success,
                    ["message"] = e.message,
                };
                if (includeIp)
                    item["ip"] = e.ip ?? "";
                entries.Add(item);
            }
            return (200, Json(true, "ok", new { scope, count = entries.Count, entries }));
        }
        catch (Exception ex)
        {
            return (500, Json(false, ex.Message));
        }
    }

    private static (int, string) MapLayoutAction()
    {
        object? layout = MapLayoutService.GetLayout();
        if (layout == null)
            return (200, Json(true, "ok", new { ready = false, count = 0, rooms = new object[0] }));
        return (200, Json(true, "ok", layout));
    }

    private static (int, string) MapSeedAction()
    {
        return (200, Json(true, "ok", new
        {
            ready = MapLayoutService.GetLayout() != null,
            seed = MapLayoutService.ReadSeed()
        }));
    }

    // ------------------------------------------------------------------
    // /control/map/facility —— 门/电梯/灯光控制（2.6；原 /control/map）
    // layout/seed 已拆到独立路径；此处仅 doors/elevators/lights。
    // ------------------------------------------------------------------
    private static (int, string) MapFacilityAction(string body)
    {
        var req = Parse<MapControlRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
#if SCPSL15
            return (400, Json(false, Localization.T("缺少 action 字段（doors / elevators / lights / intercom）",
                "Missing action field (doors / elevators / lights / intercom)"), code: Localization.CodeInvalidArgument));
#else
            return (400, Json(false, Localization.T("缺少 action 字段（doors / elevators / lights）",
                "Missing action field (doors / elevators / lights)"), code: Localization.CodeInvalidArgument));
#endif

        string action = req.action.Trim().ToLowerInvariant();
        if (action is "layout" or "seed")
            return (400, Json(false, Localization.T("layout/seed 请分别调用 /control/map/layout 与 /control/map/seed",
                "Call /control/map/layout and /control/map/seed separately for layout/seed"),
                code: Localization.CodeInvalidArgument));

        // lights 新参数预校验（color / flicker_seconds），非法值直接 400，不进主线程
        float lr = 0f, lg = 0f, lb = 0f, la = 0f, flicker = 0f;
        bool colorReset = false;
        if (action == "lights")
        {
            if (req.color != null &&
                !FeatureInputRules.TryParseColor(req.color, out lr, out lg, out lb, out la, out colorReset))
                return (400, Json(false, Localization.F("无效颜色: {0}（#RGB / #RRGGBB / #RRGGBBAA / reset）",
                    "Invalid color: {0} (#RGB / #RRGGBB / #RRGGBBAA / reset)", req.color),
                    new { code = "invalid_color" }, code: "invalid_color"));
            if (req.flicker_seconds.HasValue && !FeatureInputRules.TryClampFlicker(req.flicker_seconds.Value, out flicker))
                return (400, Json(false, Localization.T("无效 flicker_seconds", "Invalid flicker_seconds"),
                    new { code = "invalid_flicker" }, code: "invalid_flicker"));
        }
#if SCPSL15
        string? intercomDisplayText = null;
        float? intercomCooldown = null;
        if (action == "intercom")
        {
            if (req.display_text != null)
            {
                if (!ScpSl15FacilityLogic.TrySanitizeIntercomDisplayText(req.display_text, out string cleanText))
                    return (400, Json(false, Localization.F(
                        "无效 display_text 或超出长度上限（{0} 字符）",
                        "Invalid display_text or exceeds max length ({0} chars)",
                        ScpSl15FacilityLogic.MaxIntercomDisplayTextLength),
                        new { code = "invalid_display_text", max_length = ScpSl15FacilityLogic.MaxIntercomDisplayTextLength },
                        code: "invalid_display_text"));
                intercomDisplayText = cleanText;
            }

            if (req.cooldown_seconds.HasValue)
            {
                if (!ScpSl15FacilityLogic.TryNormalizeIntercomCooldown(req.cooldown_seconds, out float cd))
                    return (400, Json(false, Localization.F(
                        "无效 cooldown_seconds（需为非负有限秒数，上限 {0}）",
                        "Invalid cooldown_seconds (must be a non-negative finite number, max {0})",
                        ScpSl15FacilityLogic.MaxIntercomCooldownSeconds),
                        code: Localization.CodeInvalidArgument));
                intercomCooldown = cd;
            }

            if (intercomDisplayText == null && !req.reset && !intercomCooldown.HasValue)
                return (400, Json(false, Localization.T(
                    "action=intercom 至少需要提供 display_text / reset / cooldown_seconds 之一",
                    "action=intercom requires at least one of display_text / reset / cooldown_seconds"),
                    code: Localization.CodeInvalidArgument));
        }
#endif

        var (mapStatus, mapJson) = MainThreadExecutor.RunOnMainThread(() =>
        {
            switch (action)
            {
                case "doors":
                {
                    // scope: type（默认，按 door_type 单门）| all | all_not_list
                    string scope = string.IsNullOrWhiteSpace(req.scope)
                        ? "type"
                        : req.scope.Trim().ToLowerInvariant();

                    List<Door> targets;
#if SCPSL15
                    int skipped = 0;
#endif
                    if (scope == "all")
                    {
#if SCPSL15
                        var allDoors = Door.List.Where(d => d != null && !d.IsDestroyed).ToList();
                        targets = new List<Door>(allDoors.Count);
                        foreach (var d in allDoors)
                        {
                            if (ScpSl15FacilityProbe.ShouldSkipInBulkDoorScope(d))
                            {
                                skipped++;
                                continue;
                            }
                            targets.Add(d);
                        }
#else
                        targets = Door.List.ToList();
#endif
                    }
                    else if (scope == "all_not_list")
                    {
                        // 除 DoorType 枚举能匹配到的门之外的所有门（机关门/随机门等未列出的门）
#if SCPSL15
                        var unmapped = Door.List.Where(d => d != null && !d.IsDestroyed && d.DoorName == DoorName.None).ToList();
                        targets = new List<Door>(unmapped.Count);
                        foreach (var d in unmapped)
                        {
                            if (ScpSl15FacilityProbe.ShouldSkipInBulkDoorScope(d))
                            {
                                skipped++;
                                continue;
                            }
                            targets.Add(d);
                        }
#else
                        targets = Door.List.Where(d => d.DoorName == DoorName.None).ToList();
#endif
                    }
                    else
                    {
                        Door? door = FindDoor(req.door_type);
                        if (door == null)
                            throw new InvalidOperationException(Localization.F("未找到门: {0}", "Door not found: {0}", req.door_type));
                        targets = new List<Door> { door };
                    }

                    if (targets.Count == 0)
                        throw new InvalidOperationException(
                            scope == "type"
                                ? Localization.F("未找到门: {0}", "Door not found: {0}", req.door_type)
                                : Localization.T("未找到任何符合条件的门", "No matching doors found"));

                    // 逐门操作并防御：单门失败（已销毁/网络同步异常）不中断整批
                    int locked = 0, unlocked = 0, opened = 0, closed = 0, failed = 0;
                    foreach (var d in targets)
                    {
                        try
                        {
                            if (req.lock_door == true) { d.Lock(Interactables.Interobjects.DoorUtils.DoorLockReason.AdminCommand, true); locked++; }
                            else if (req.lock_door == false) { d.Lock(Interactables.Interobjects.DoorUtils.DoorLockReason.AdminCommand, false); unlocked++; }
                            if (req.open_door.HasValue)
                            {
                                d.IsOpened = req.open_door.Value;
                                if (req.open_door.Value) opened++; else closed++;
                            }
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            Log.Warn($"[SLDataAPI][Control] 门操作失败 ({d.NameTag}): {ex.Message}");
                        }
                    }

                    return (200, Json(true,
                        Localization.F("已处理 {0} 扇门（锁定 {1}/解锁 {2}/开 {3}/关 {4}/失败 {5}）",
                            "Processed {0} door(s) (locked {1}/unlocked {2}/opened {3}/closed {4}/failed {5})",
                            targets.Count, locked, unlocked, opened, closed, failed),
                        new
                        {
                            scope,
                            door_type = req.door_type,
                            count = targets.Count,
                            locked,
                            unlocked,
                            opened,
                            closed,
                            failed,
#if SCPSL15
                            skipped,
#endif
                        }));
                }

                case "elevators":
                {
                    // scope: type（默认，按 elevator_type 匹配组）| all
                    string escope = string.IsNullOrWhiteSpace(req.scope)
                        ? "type"
                        : req.scope.Trim().ToLowerInvariant();

                    List<Elevator> targets;
#if SCPSL15
                    int skipped = 0;
#endif
                    if (escope == "all")
                    {
#if SCPSL15
                        var allElevators = Elevator.List.Where(e => e != null && !e.IsDestroyed && !e.IsPrefab).ToList();
                        targets = new List<Elevator>(allElevators.Count);
                        foreach (var e in allElevators)
                        {
                            if (ScpSl15FacilityProbe.ShouldSkipInBulkElevatorScope(e))
                            {
                                skipped++;
                                continue;
                            }
                            targets.Add(e);
                        }
#else
                        targets = Elevator.List.ToList();
#endif
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(req.elevator_type))
                            throw new InvalidOperationException(Localization.T("缺少 elevator_type 字段", "Missing elevator_type field"));

                        string typeKey = req.elevator_type.Trim();
                        // 1) 当前 ElevatorGroup 枚举名直接匹配（如 Nuke01/LczA01/GateA01/LczC01/Scp914——单轿厢粒度）
                        bool asGroup = Enum.TryParse<ElevatorGroup>(typeKey, true, out var group);
                        // 2) 跨版本别名（Nuke/GateA/GateB/Scp049/LczA/LczB/LczC/Scp914/ServerRoom/SzMiniwave——整组操作）
                        bool asAlias = TryResolveElevatorAlias(typeKey, out var aliasGroups);

                        if (!asGroup && !asAlias)
                            throw new InvalidOperationException(Localization.F(
                                "未知电梯类型: {0}（支持当前 ElevatorGroup 名如 Nuke01/LczA01/GateA01，或别名 Nuke/GateA/GateB/Scp049/LczA/LczB/LczC/Scp914/ServerRoom）",
                                "Unknown elevator type: {0} (use a current ElevatorGroup name such as Nuke01/LczA01/GateA01, or an alias such as Nuke/GateA/GateB/Scp049/LczA/LczB/LczC/Scp914/ServerRoom)",
                                req.elevator_type));

                        targets = Elevator.List
#if SCPSL15
                            .Where(e => e != null && !e.IsDestroyed && !e.IsPrefab &&
                                        ((asGroup && e.Group == group) ||
                                         (asAlias && aliasGroups.Contains(e.Group))))
#else
                            .Where(e => (asGroup && e.Group == group) ||
                                        (asAlias && aliasGroups.Contains(e.Group)))
#endif
                            .ToList();
                        if (targets.Count == 0)
                            throw new InvalidOperationException(Localization.F("未找到电梯: {0}", "Elevator not found: {0}", req.elevator_type));
                    }

                    if (targets.Count == 0)
                        throw new InvalidOperationException(Localization.T("未找到任何电梯", "No elevators found"));

                    string cmd = (req.command ?? "").Trim().ToLowerInvariant();
                    bool sendMode = cmd == "send";
                    int delta = cmd switch
                    {
                        "up" => 1,
                        "down" => -1,
                        "send" => 0,
                        _ => throw new InvalidOperationException(Localization.F("未知 command: {0}（支持 up / down / send）",
                            "Unknown command: {0} (supported: up / down / send)", req.command)),
                    };
                    if (sendMode && req.level < 0)
                        throw new InvalidOperationException(Localization.T("command=send 需要 level 字段（非负整数目标楼层）",
                        "command=send requires the level field (a non-negative target floor)"));

                    int moved = 0, invalid = 0;
                    foreach (var el in targets)
                    {
                        try
                        {
                            // 楼层数只取一次（el.Doors = 该组电梯的楼层门数，即可用层数）
                            int floorCount = el.Doors.Count();
                            if (floorCount <= 0)
                            {
                                invalid++;
                                Log.Warn($"[SLDataAPI][Control] 电梯 {el.Group} 无可用楼层门（共 0 层），已跳过");
                                continue;
                            }

                            if (sendMode)
                            {
                                // 直达目标楼层（对齐 RA elevator send）：校验楼层存在
                                if (req.level >= floorCount)
                                {
                                    invalid++;
                                    Log.Warn($"[SLDataAPI][Control] 电梯 {el.Group} 无楼层 {req.level}（共 {floorCount} 层），已跳过");
                                    continue;
                                }
                                el.SetDestination(req.level, force: false);
                            }
                            else
                            {
                                // ★ up/down 必须按楼层数钳制：越界目标会让电梯状态机
                                //   每帧执行 _floorDoors[越界] 抛异常，状态机损坏后表现为
                                //   "自动触发/复位"怪象（ServerRoom 电梯仅 2 层，up 一次即顶天，
                                //   是重灾区；层数多的电梯不易触发）
                                int targetLevel = Math.Max(0, Math.Min(el.CurrentDestinationLevel + delta, floorCount - 1));
                                el.SetDestination(targetLevel, force: false);
                            }
                            moved++;
                        }
                        catch (Exception ex)
                        {
                            Log.Warn($"[SLDataAPI][Control] 电梯操作失败 ({el.Group}): {ex.Message}");
                        }
                    }

                    return (200, Json(true,
                        Localization.F("已向 {0}/{1} 部电梯发送 {2} 指令",
                            "Sent {2} command to {0}/{1} elevator(s)",
                            moved, targets.Count,
                            sendMode
                                ? Localization.F("直达 {0} 层", "direct to floor {0}", req.level)
                                : cmd),
                        new
                        {
                            scope = escope,
                            elevator_type = req.elevator_type,
                            command = cmd,
                            level = sendMode ? req.level : (int?)null,
                            moved,
                            invalid,
                            total = targets.Count,
#if SCPSL15
                            skipped,
#endif
                        }));
                }

                case "lights":
                {
                    // scope=all：全部房间（忽略 room_type）；否则按 room_type
                    bool allRooms = string.Equals(req.scope?.Trim(), "all", StringComparison.OrdinalIgnoreCase);
                    List<Room> rooms;
                    if (allRooms)
                    {
                        rooms = Room.List.Where(r => r != null).ToList();
                    }
                    else
                    {
                        if (!TryParseRoomName(req.room_type, out var roomName))
                            throw new InvalidOperationException(Localization.F("无效房间类型: {0}", "Invalid room type: {0}", req.room_type));
                        // ★ N-05：同名房间可能有多处（Room.Get 返回集合），统一全部处理（此前只处理第一间）
                        rooms = Room.Get(roomName).ToList();
                    }
                    if (rooms.Count == 0)
                        throw new InvalidOperationException(Localization.F("未找到房间: {0}", "Room not found: {0}", req.room_type));

                    bool hasColor = req.color != null;
                    bool hasFlicker = req.flicker_seconds.HasValue;
                    int controllers = 0;
                    foreach (var room in rooms)
                    {
                        foreach (var lc in room.AllLightControllers)
                        {
                            controllers++;
                            if (hasColor)
                                lc.OverrideLightsColor = colorReset ? Color.clear : new Color(lr, lg, lb, la);

                            if (req.lights_off == true)
                                lc.FlickerLights(Math.Max(1f, req.duration));
                            else if (hasFlicker)
                                lc.FlickerLights(flicker);
                            else if (req.lights_off == false || !hasColor)
                                lc.LightsEnabled = true; // 旧行为：未给 color/flicker 时 = 立即恢复照明
                        }
                    }

                    return (200, Json(true, "ok", new
                    {
                        room_type = allRooms ? "all" : req.room_type,
                        rooms = rooms.Count,
                        light_controllers = controllers,
                        lights_off = req.lights_off == true,
                        color = hasColor ? (colorReset ? "reset" : req.color) : null,
                        flicker_seconds = req.lights_off != true && hasFlicker ? flicker : (float?)null,
                    }));
                }

#if SCPSL15
                case "intercom":
                {
                    var icomRoom = LabApi.Features.Wrappers.IntercomRoom.Instance;
                    if (icomRoom == null || icomRoom.IntercomBase == null)
                        return (409, Json(false, Localization.T("当前地图未找到广播台房间（IntercomRoom）",
                            "Intercom room not found on the current map"),
                            new { code = "intercom_not_found" }, code: "intercom_not_found"));

                    if (intercomDisplayText != null)
                    {
                        if (icomRoom.DisplayBase == null)
                            return (409, Json(false, Localization.T("广播台显示屏（IntercomDisplay）尚未就绪",
                                "Intercom display is not ready"),
                                new { code = "intercom_display_unavailable" }, code: "intercom_display_unavailable"));
                        icomRoom.OverrideDisplayText = intercomDisplayText;
                    }

                    if (req.reset)
                    {
                        icomRoom.State = PlayerRoles.Voice.IntercomState.Ready;
                        icomRoom.StateCooldown = 0.0;
                    }
                    else if (intercomCooldown.HasValue)
                    {
                        if (intercomCooldown.Value <= 0f)
                        {
                            icomRoom.State = PlayerRoles.Voice.IntercomState.Ready;
                            icomRoom.StateCooldown = 0.0;
                        }
                        else
                        {
                            icomRoom.State = PlayerRoles.Voice.IntercomState.Cooldown;
                            icomRoom.StateCooldown = intercomCooldown.Value;
                        }
                    }

                    return (200, Json(true, Localization.T("已更新广播台状态", "Updated intercom state"), ReadIntercomStatus()));
                }
#endif

                default:
#if SCPSL15
                    return (404, Json(false, Localization.F("未知 action: {0}（支持 doors/elevators/lights/intercom）",
                        "Unknown action: {0} (supported: doors/elevators/lights/intercom)", req.action),
                        code: Localization.CodeNotFound));
#else
                    return (404, Json(false, Localization.F("未知 action: {0}（支持 layout/doors/elevators/lights）",
                        "Unknown action: {0} (supported: layout/doors/elevators/lights)", req.action),
                        code: Localization.CodeNotFound));
#endif
            }
        }, out var err);

        // ★ 必须检查 err：lambda 内任何异常都会使 RunOnMainThread 返回 (0, null)，
        //   漏检查会让非法结果泄漏出去（HTTP 端表现为 STATUS=000 断连、WS 端 JValue 异常）
        if (err != null)
            return (400, Json(false, err.Message));

        return (mapStatus, mapJson);
    }

    /// <summary>
    /// 电梯类型别名解析：经 <see cref="ScpSl15Compat.ResolveElevatorGroupNames"/> 映射并动态解析为
    /// 当前运行版本实际存在的 <see cref="ElevatorGroup"/> 枚举值（14.x 与 15.0 共用，无编译期硬编码新增枚举成员）。
    /// </summary>
    private static bool TryResolveElevatorAlias(string typeKey, out HashSet<ElevatorGroup> resolved)
    {
        resolved = new HashSet<ElevatorGroup>();
        var candidateNames = ScpSl15Compat.ResolveElevatorGroupNames(typeKey);
        for (int i = 0; i < candidateNames.Count; i++)
        {
            if (Enum.TryParse<ElevatorGroup>(candidateNames[i], true, out var parsed))
                resolved.Add(parsed);
        }
        return resolved.Count > 0;
    }

    /// <summary>
    /// 房间枚举名解析：自动双向兼容 14.x <c>Outside</c> 与 15.0 <c>SzExterior</c>。
    /// </summary>
    private static bool TryParseRoomName(string? input, out MapGeneration.RoomName roomName)
    {
        roomName = default;
        var candidates = ScpSl15Compat.ResolveRoomNameCandidates(input);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (Enum.TryParse<MapGeneration.RoomName>(candidates[i], true, out roomName))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 解析门标识：优先 LabAPI 的 DoorName 枚举（旧 EXILED DoorType 名称大多一致），
    /// 再按 NameTag 精确 / 包含匹配；仍未命中时按游戏对象名与 15.0 新增房间名（如 SzGarage / Garage / LczCheckpointC）兜底。
    /// </summary>
    private static Door? FindDoor(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        string tag = input!.Trim();

        if (Enum.TryParse<DoorName>(tag, true, out var doorName) && doorName != DoorName.None)
        {
            var byEnum = Door.Get(doorName);
            if (byEnum != null) return byEnum;
        }

        Door? direct = Door.Get(tag)
               ?? Door.List.FirstOrDefault(d => string.Equals(d.NameTag, tag, StringComparison.OrdinalIgnoreCase))
               ?? Door.List.FirstOrDefault(d =>
                   !string.IsNullOrEmpty(d.NameTag) &&
                   d.NameTag!.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0);
#if SCPSL15
        if (direct != null)
            return direct;

        var doors = Door.List.Where(d => d != null && !d.IsDestroyed).ToList();
        if (doors.Count == 0)
            return null;

        var candidates = new List<DoorCandidate>(doors.Count);
        for (int i = 0; i < doors.Count; i++)
        {
            var d = doors[i];
            string wrapperType = d.GetType().Name;
            string objName = "";
            try { objName = d.GameObject != null ? d.GameObject.name : ""; } catch { }
            string roomName = "";
            try
            {
                var firstRoom = d.Rooms.FirstOrDefault(r => r != null);
                if (firstRoom != null)
                    roomName = firstRoom.Name.ToString();
            }
            catch { }

            candidates.Add(new DoorCandidate(
                index: i,
                doorName: d.DoorName.ToString(),
                nameTag: d.NameTag,
                objectName: objName,
                wrapperType: wrapperType,
                roomName: roomName,
                isDummy: string.Equals(wrapperType, "DummyDoor", StringComparison.OrdinalIgnoreCase)));
        }

        var roomCandidates = ScpSl15Compat.ResolveRoomNameCandidates(tag);
        int matchedIndex = ScpSl15FacilityLogic.SelectDoorCandidateIndex(tag, candidates, roomCandidates);
        return matchedIndex >= 0 && matchedIndex < doors.Count ? doors[matchedIndex] : null;
#else
        return direct;
#endif
    }

    // ------------------------------------------------------------------
    // /control/map/export —— 导出地图生成数据（seed 重建方案的数据采集）
    // 输出：Atlas 图集（RGBA base64）+ GlyphShapePair 表 + 各区域候选房间权重。
    // 在服务器上跑一次，把响应保存为 JSON 交给开发者即可。
    // ------------------------------------------------------------------
    private static (int, string) MapExportAction()
    {
        string json = MainThreadExecutor.RunOnMainThread(() =>
        {
            try
            {
                return Json(true, "ok", MapExportService.Export());
            }
            catch (Exception ex)
            {
                return Json(false, Localization.F("导出失败: {0}", "Export failed: {0}", ex.Message),
                    code: Localization.CodeOperationFailed);
            }
        }, out var err);

        if (err != null)
            return (500, Json(false, Localization.F("导出失败: {0}", "Export failed: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        return (200, json);
    }

    private static T? Parse<T>(string body) where T : class
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            return JsonConvert.DeserializeObject<T>(body);
        }
        catch
        {
            return null;
        }
    }

    private static string Json(bool success, string message, object data = null!, string? code = null) =>
        JsonConvert.SerializeObject(new ControlResponse
        {
            success = success,
            message = success ? message : ErrorMessageSanitizer.SanitizeForClient(message),
            data = data,
            code = success ? null : code,
        });

    /// <summary>清空插件启停暂存（插件重载时调用，X-05）。</summary>
    public static void ClearPluginStaged() => PluginStaged.Clear();

    /// <summary>暂存清单快照（name → 目标 enabled）。</summary>
    private static object StagedSnapshot() =>
        PluginStaged.Select(kv => new { name = kv.Key, enabled = kv.Value }).ToList();
}
