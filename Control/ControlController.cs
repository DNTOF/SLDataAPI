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
using SLDataAPI.Modules;
using SLDataAPI.Services;
using UnityEngine;
using VoiceChat;
// 游戏原生的封禁系统（全局命名空间的类型）
using GameBanHandler = global::BanHandler;
using GameBanDetails = global::BanDetails;
using GameBanType = global::BanHandler.BanType;
using LabPlugin = LabApi.Loader.Features.Plugins.Plugin;
using Player = LabApi.Features.Wrappers.Player;
using Room = LabApi.Features.Wrappers.Room;
using Server = LabApi.Features.Wrappers.Server;
using Round = LabApi.Features.Wrappers.Round;
using Warhead = LabApi.Features.Wrappers.Warhead;

namespace SLDataAPI.Control;

/// <summary>
/// 控制接口的业务逻辑层。所有会触碰游戏 / Mirror 网络状态的调用
/// 都通过 MainThreadExecutor 派发到主线程执行，HTTP 线程同步等待结果。
/// </summary>
public static partial class ControlController
{
    public static (int status, string json) Handle(string path, string body, string? actor = null, string? remoteAddress = null, bool isTls = false)
    {
        path ??= "";
        bool isDanger = SLDataApiModuleHost.RequiresDangerGate(path);
        bool dangerGatePassed = !isDanger;
        try
        {
            if (Plugin.Instance?.Config is { ControlEnabled: false })
                return (404, Json(false, Localization.B(42), code: Localization.CodeNotFound));

            // 纵深防御：任何通向危险区路径的调用都再次校验 DangerZoneGate（原生 TLS + danger_zone_enabled + root Key）
            if (isDanger)
            {
                if (SLDataApiModuleHost.DangerZone == null)
                    return SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.DangerZone", path);

                bool isRoot = !string.IsNullOrEmpty(actor) &&
                              ApiKeyService.TryGetTemplate(actor, out string actorTmpl) &&
                              RootKeyPolicy.IsRootTemplate(actorTmpl);
                DangerGateResult gate = SLDataApiModuleHost.EvaluateDangerGate(
                    path, Plugin.Instance?.Config, !string.IsNullOrEmpty(actor), isTls, isRoot);
                if (!gate.Allowed)
                {
                    SLDataApiModuleHost.TryRecordDangerGateDenial(gate, actor, remoteAddress, path, body);
                    return ErrCode(gate.Status, gate.Message, gate.Code);
                }
                dangerGatePassed = true;
            }

            string normalizedPath = path.ToLowerInvariant();
            var (status, json) = normalizedPath switch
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
                "/control/admin/outline" => PlayerOutlineAction(body),
                "/control/admin/display" => DisplayAction(body, actor, remoteAddress, isTls),
                // SERVER · Broadcasting / Staff Chat
                "/control/broadcast" => BroadcastAction(body),
                "/control/staffchat" => StaffChatAction(body),
                // GAME
                "/control/round" => RoundAction(body),
                "/control/round/warhead" => WarheadAction(body),
                "/control/round/wave" => WaveAction(body),
                "/control/dummies" => DummiesAction(body),
                "/control/map/facility"
                    or "/control/map/layout"
                    or "/control/map/export"
                    or "/control/map/seed"
                    or "/control/map/status" => DispatchModuleControl("SLDataAPI.Module.Map", SLDataApiModuleHost.Map is { } mapMod ? mapMod.TryHandleControl : null, normalizedPath, path, body, actor, remoteAddress, isTls),
                "/control/cassie" => CassieAction(body, actor),
                // 扩展
                "/control/console/command" => RunCommand(body),
                "/control/plugins" => PluginsAction(body),
                "/control/plugins/slplayer" => DispatchModuleControl("SLDataAPI.Module.SlPlayer", SLDataApiModuleHost.SlPlayer is { } slpMod ? slpMod.TryHandleControl : null, normalizedPath, path, body, actor, remoteAddress, isTls),
                "/control/logs" => LogsAction(body),
                "/control/logs/status" => LogsStatusAction(),
                "/control/reports" => DispatchModuleControl("SLDataAPI.Module.Reports", SLDataApiModuleHost.Reports is { } repMod ? repMod.TryHandleControl : null, normalizedPath, path, body, actor, remoteAddress, isTls),
                "/control/audit/list" => AuditListAction(body, actor),
                // 危险区 / 回放 / 文件管理：委托仓内模块宿主，未加载统一返回 503 module_not_loaded
                SLDataApiModuleHost.WhoAmIPath => WhoAmIAction(actor),
                "/control/danger/replays/list"
                    or "/control/danger/replays/frames"
                    or "/control/danger/replays/map"
                    or "/control/danger/replays/read_chunk"
                    or "/control/danger/replays/stream" => DispatchModuleControl("SLDataAPI.Module.Replay", SLDataApiModuleHost.Replay is { } rpMod ? rpMod.TryHandleControl : null, normalizedPath, path, body, actor, remoteAddress, isTls),
                _ when normalizedPath.StartsWith("/control/danger/", StringComparison.Ordinal) => DispatchModuleControl("SLDataAPI.Module.DangerZone", SLDataApiModuleHost.DangerZone is { } dzMod ? dzMod.TryHandleControl : null, normalizedPath, path, body, actor, remoteAddress, isTls),
                // 文件管理（含 file_root_ws 分块读写与 stat）：委托 SLDataAPI.Module.DangerZone，未加载返回 503 module_not_loaded
                _ when SLDataApiModuleHost.IsFileManagementPath(normalizedPath) => DispatchModuleControl("SLDataAPI.Module.DangerZone", SLDataApiModuleHost.DangerZone is { } fileMod ? fileMod.TryHandleControl : null, normalizedPath, path, body, actor, remoteAddress, isTls),
                // adapted_plugin_actions：适配插件写 / 动作路由
                _ when normalizedPath.StartsWith(AdaptedActionPrefix, StringComparison.Ordinal) => AdaptedPluginAction(path, body, actor),
                _ => (404, Json(false, Localization.B(157), code: Localization.CodeNotFound)),
            };

            // ★ 最终兜底：任何端点漏检查主线程派发错误而泄漏 (0, null) 时，
            //   统一转 500（否则 HTTP 端回 "HTTP/1.1 0" 非法响应=平台 STATUS=000，WS 端抛 JValue 异常）
            if (status <= 0 || string.IsNullOrEmpty(json))
            {
                Log.Error($"[SLDataAPI][Control] 端点 {path} 返回了无效结果 (status={status})——内部错误未正确传播，已兜底为 500");
                if (isDanger && dangerGatePassed)
                    SLDataApiModuleHost.TryRecordDangerAudit(actor, remoteAddress, path, body, success: false, status: 500, message: Localization.InternalError);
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
                SLDataApiModuleHost.TryRecordDangerAudit(actor, remoteAddress, path, body, ok, status, TryExtractJsonMessage(json));
            }
            else if (!IsReadOnlyOperation(path, body))
            {
                bool ok = status >= 200 && status < 300;
                ControlLogService.Record(path, AuditBody(path, body), ok, TryExtractJsonMessage(json), actor, remoteAddress);
            }

            return (status, json);
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI][Control] 顶层异常: {ex}");
            if (isDanger && dangerGatePassed)
                SLDataApiModuleHost.TryRecordDangerAudit(actor, remoteAddress, path, body, success: false, status: 500, message: Localization.InternalError);
            // 不向客户端回显异常细节（可能含服务器路径等敏感信息），细节只进服务器日志
            return (500, Json(false, Localization.InternalError, code: Localization.CodeInternalError));
        }
    }

    /// <summary>
    /// 判断一次控制调用是否只读（不写入 control_log.json）。
    /// /control/danger/status 与 /control/whoami 绕过 ACL 且恒不写审计；其余端点统一委托 EndpointAcl.IsWriteOperation。
    /// </summary>
    private static bool IsReadOnlyOperation(string path, string body) =>
        SLDataApiModuleHost.IsAuthOnlyPath(path) || !EndpointAcl.IsWriteOperation(path, body);

    // ------------------------------------------------------------------
    // /control/wave —— 重生波次控制（v2.5.4-preview 推出，代号 ENIGMA；v2.5.4 正式版，代号 GIS,GNSS,RS!）
    // action: instant（立即生成）| set（倒计时与代币）| status（查询）
    // faction: mtf | chaos；elevator 式双命名不需要，波次只有主波两类
    // ------------------------------------------------------------------
    private static (int, string) WaveAction(string body)
    {
        var req = Parse<WaveRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.B(158), code: Localization.CodeInvalidArgument));

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            LabApi.Features.Wrappers.RespawnWave? wave = (req.faction ?? "").Trim().ToLowerInvariant() switch
            {
                "mtf" => LabApi.Features.Wrappers.RespawnWaves.PrimaryMtfWave,
                "chaos" => LabApi.Features.Wrappers.RespawnWaves.PrimaryChaosWave,
                _ => throw new InvalidOperationException(Localization.BF(159, req.faction)),
            };
            if (wave == null)
                throw new InvalidOperationException(Localization.B(160));

            string action = req.action.Trim().ToLowerInvariant();
            switch (action)
            {
                case "instant":
                    wave.InstantRespawn();
                    break;
                case "set":
                    if (!FeatureInputRules.TryValidateWaveSeconds(req.seconds))
                        throw new InvalidOperationException(Localization.T("无效的 seconds 数值", "Invalid seconds value"));
                    if (req.seconds >= 0) wave.TimeLeft = req.seconds;
                    break;
                case "status":
                    break;
                default:
                    throw new InvalidOperationException(Localization.BF(161, req.action));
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
    // /control/command —— 任意服务器控制台命令。
    // ★ 安全警告：这等价于本机控制台权限（大多数 RA 命令通过 GameConsoleCommandHandler
    //   同时注册，可以在这里执行）。API Key 一旦泄露即完全沦陷，务必只在受信内网/
    //   反向代理白名单后暴露。
    // ------------------------------------------------------------------
    private static (int, string) RunCommand(string body)
    {
        var req = Parse<CommandRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.command))
            return (400, Json(false, Localization.B(178), code: Localization.CodeInvalidArgument));

        // SLDataAPI 自身的管理 CLI 一律不经远程控制通道执行（所有子命令，不只 apikey）。
        // 远程通道只能证明"持有某把 Key"，无法证明操作者身份；放行等于任何拿到 console 授权的 Key
        // 都能无限增发新 Key 并从同一条通道取回明文。这里连命令都不派发，直接回控制面错误。
        if (RemoteCommandGuard.IsManagementCommand(req.command))
        {
            Log.Warn($"[SLDataAPI][Control] 已拒绝远程执行 SLDataAPI 管理命令: {req.command}");
            return ErrCode(403, RemoteCommandGuard.RemoteDenyMessage, RemoteCommandGuard.RemoteDenyCode, setTopLevelCode: false);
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
            return (500, Json(false, Localization.BF(163, err.Message), code: Localization.CodeOperationFailed));
        }

        output = cmdOutput ?? "";
        consoleOutput = cmdConsole ?? "";

        // 全链路诊断（不受 debug 开关限制——控制台回显是核心功能，问题要能一眼定位）
        LogNoiseService.Verbose($"[SLDataAPI][Control] 命令完成（{sw.ElapsedMilliseconds}ms）：output 长度 {output.Length}，console 长度 {consoleOutput.Length}");

        return Ok(new Dictionary<string, object?> { ["output"] = output, ["console"] = consoleOutput }, Localization.B(164));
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
            return (Localization.B(165), "");

        bool found = QueryProcessor.DotCommandHandler.TryGetCommand(array[0], out var dotCommand);
        var arguments = new ArraySegment<string>(array, 1, array.Length - 1);

        // 原生玩家路径以玩家身份执行（大量插件命令会取 sender.Player），专用服用主机玩家等效代替
        if (!ReferenceHub.TryGetLocalHub(out var hub) || hub == null)
            return (Localization.B(166), "");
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
    private static Player? FindPlayer(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return null;

        string t = target!.Trim();
        if (int.TryParse(t, out int playerId))
        {
            var byId = Player.Get(playerId);
            if (byId != null) return byId;
        }

        return Player.List.FirstOrDefault(p =>
                   string.Equals(p.UserId, t, StringComparison.OrdinalIgnoreCase))
               ?? Player.List.FirstOrDefault(p =>
                   string.Equals(p.IpAddress, t, StringComparison.OrdinalIgnoreCase))
               ?? Player.GetByNickname(t, requireFullMatch: true)
               ?? Player.GetByNickname(t);
    }

    private static (int, string) PlayerAction(string body, string kind)
    {
        var req = Parse<PlayerActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.B(107), code: Localization.CodeInvalidArgument));

        MainThreadExecutor.RunOnMainThread(() =>
        {
            var player = FindPlayer(req.target);
            if (player == null)
                throw new InvalidOperationException(Localization.BF(112, req.target));

            switch (kind)
            {
                case "kick":
                    player.Kick(string.IsNullOrWhiteSpace(req.reason)
                        ? Localization.B(168)
                        : req.reason);
                    break;

                case "ban":
                    // 请求单位是分钟；LabAPI 的 Ban 按秒计，0 = 永久。
                    // X-08：负数 duration 语义未定义，钳制为 0（永久）
                    player.Ban(
                        string.IsNullOrWhiteSpace(req.reason)
                            ? Localization.B(169)
                            : req.reason,
                        (long)Math.Max(0, req.duration) * 60);
                    break;

                case "role":
                    if (string.IsNullOrWhiteSpace(req.role) ||
                        !Enum.TryParse<RoleTypeId>(req.role.Trim(), true, out var roleId) ||
                        !Enum.IsDefined(typeof(RoleTypeId), roleId))
                        throw new InvalidOperationException(Localization.BF(146, req.role));
                    player.SetRole(roleId);
                    break;

                case "teleport":
                    if (!FeatureInputRules.TryValidateCoordinates(req.x, req.y, req.z))
                        throw new InvalidOperationException(Localization.T("无效的坐标数值（x / y / z 必须为有限数）", "Invalid coordinates (x / y / z must be finite numbers)"));
                    player.Position = new Vector3(req.x, req.y, req.z);
                    break;

                case "mute":
                {
                    if (req.mute == null)
                        throw new InvalidOperationException(Localization.B(170));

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
                    if (!FeatureInputRules.TryNormalizeMsgType(req.msg_type, out string msgType))
                        throw new InvalidOperationException(Localization.F("无效的 msg_type: {0}（支持 hint / broadcast）", "Invalid msg_type: {0} (supported: hint / broadcast)", req.msg_type));
                    if (!ControlMessageValidation.TryValidateAndSanitizeMessage(req.message, out string cleanPlayerMsg, out string playerMsgErr))
                        throw new InvalidOperationException(playerMsgErr);
                    float dur = ControlMessageValidation.ClampDurationSeconds(req.duration_seconds);
                    if (msgType == "broadcast")
                        player.SendBroadcast(cleanPlayerMsg, (ushort)Math.Ceiling(dur));
                    else
                        player.SendHint(cleanPlayerMsg, dur);
                    break;

                case "effect":
                    if (req.effect_intensity < 0 || req.effect_intensity > 255)
                        throw new InvalidOperationException(Localization.BF(171, req.effect_intensity));
                    if (!FeatureInputRules.TryNormalizeEffectDuration(req.effect_duration, out float effDuration))
                        throw new InvalidOperationException(Localization.T("无效的 effect_duration 数值", "Invalid effect_duration value"));
                    if (!TryEnableEffect(player, req.effect, effDuration, (byte)req.effect_intensity))
                        throw new InvalidOperationException(Localization.BF(172, req.effect));
                    break;

                case "state":
                    if (req.godmode.HasValue)
                        player.IsGodModeEnabled = req.godmode.Value;
                    if (req.bypass.HasValue)
                        player.IsBypassEnabled = req.bypass.Value;
                    if (req.health.HasValue)
                    {
                        if (!FeatureInputRules.TryNormalizeNonNegativeFinite(req.health.Value, out float safeHealth))
                            throw new InvalidOperationException(Localization.T("无效的 health 数值", "Invalid health value"));
                        player.Health = safeHealth;
                    }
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
        return (200, Json(true, Localization.B(173)));
    }

    /// <summary>
    /// 按名称给玩家上效果：先直接匹配，再走 <see cref="GameEntityLogic.ResolveEffectCanonicalName"/> 别名表（兼容 14.x 旧别名与 15.0 新效果别名），最后按效果类名兜底。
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

        string? canonical = GameEntityLogic.ResolveEffectCanonicalName(effect);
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
        try
        {
            player.IsGlobalIntercomEnabled = intercom;
            return;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Localization.BF(174, ex.Message));
        }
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
        return Ok(new Dictionary<string, object?> { ["duration_seconds"] = seconds, ["clear_previous"] = clear }, Localization.B(175));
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
                throw new InvalidOperationException(Localization.B(176));

            // LabAPI 1.1.7：SendAdminChatMessage 过滤 ReadyList 中具备 AdminChat 权限的玩家，
            // 走 EncryptedChannel.AdminChat（RA Staff Chat）。isSilent=true 时不附带屏幕广播提示。
            Server.SendAdminChatMessage(cleanMessage, isSilent: silent);
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] staffchat silent={silent}");
        return Ok(new Dictionary<string, object?> { ["is_silent"] = silent }, Localization.B(177));
    }

    // ------------------------------------------------------------------
    // /control/round —— action: restart | end | start
    // ------------------------------------------------------------------
    private static (int, string) RoundAction(string body)
    {
        var req = Parse<RoundActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.B(158), code: Localization.CodeInvalidArgument));

        MainThreadExecutor.RunOnMainThread(() =>
        {
            switch (req.action.Trim().ToLowerInvariant())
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
                    throw new InvalidOperationException(Localization.BF(179, req.action));
            }
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] round action={req.action}");
        return (200, Json(true, Localization.B(180)));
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
        string? rawAction = req?.action;
        if (!FacilityLogic.TryNormalizeCassieAction(rawAction, out string cassieAction))
            return (400, Json(false, Localization.BF(181, rawAction), code: Localization.CodeInvalidArgument));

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
            return (200, Json(true, Localization.B(182)));
        }

        if (req == null || string.IsNullOrWhiteSpace(req.message))
            return (400, Json(false, Localization.B(185), code: Localization.CodeInvalidArgument));
        if (req.message.Length > CassiePolicy.MaxMessageLength)
            return (400, Json(false, Localization.BF(183, req.message.Length, CassiePolicy.MaxMessageLength), code: Localization.CodeInvalidArgument));
        if (!CassiePolicy.TrySanitizeTranslation(req.translation, out string translation, out string transErr))
            return ErrCode(400, transErr, CassiePolicy.CodeInvalidTranslation, "max_length", CassiePolicy.MaxTranslationLength);
        if (!FacilityLogic.TryNormalizeCassieParams(req.priority, req.glitch_scale, out float priority, out float glitchScale))
            return (400, Json(false, Localization.B(214), code: Localization.CodeInvalidArgument));

        var (cassieStatus, cassieJson) = MainThreadExecutor.RunOnMainThread(() =>
        {
            int pending = CountPendingCassieAnnouncements();
            CassieAdmissionDecision admission = CassieGuard.TryAdmit(actor, pending);
            if (!admission.Allowed)
            {
                return (admission.Status, Json(false, admission.Message, new Dictionary<string, object?> { ["code"] = admission.Code,
                ["pending"] = admission.PendingCount,
                ["max_pending"] = admission.MaxPending,
                ["retry_after_seconds"] = admission.RetryAfterSeconds }, code: admission.Code));
            }

            var subtitleMode = FacilityLogic.SelectCassieSubtitleMode(translation, req.isSubtitles);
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

            return (200, Json(true, Localization.B(184)));
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        return (cassieStatus, cassieJson);
    }

    // ------------------------------------------------------------------
    // /control/warhead —— action: start | stop | detonate
    // ------------------------------------------------------------------
    private static (int, string) WarheadAction(string body)
    {
        var req = Parse<WarheadActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, Json(false, Localization.B(158), code: Localization.CodeInvalidArgument));

        MainThreadExecutor.RunOnMainThread(() =>
        {
            switch (req.action.Trim().ToLowerInvariant())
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
                    throw new InvalidOperationException(Localization.BF(186, req.action));
            }
        }, out var err);

        if (err != null)
            return (400, Json(false, err.Message));

        Log.Info($"[SLDataAPI][Control] warhead action={req.action}");
        return (200, Json(true, Localization.B(187)));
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
        if (!FeatureInputRules.TryNormalizePluginAction(req?.action, out string pluginAction))
            return (400, Json(false, Localization.BF(118, req?.action), code: Localization.CodeInvalidArgument));
        if (pluginAction == "stage" && string.IsNullOrWhiteSpace(req?.name))
            return (400, Json(false, Localization.B(189), code: Localization.CodeInvalidArgument));

        string json = MainThreadExecutor.RunOnMainThread(() =>
        {
            if (pluginAction == "reload")
            {
                int count = 0;
                foreach (var p in PluginLoader.Plugins.Keys.ToList())
                {
                    if (IsSelfPlugin(p)) continue; // 自身配置被 HTTP 服务持有，热重载会得到半旧半新的状态
                    try { p.LoadConfigs(); count++; }
                    catch { /* 单个插件失败不影响其余 */ }
                }
                return Json(true, Localization.BF(188, count));
            }

            if (pluginAction == "stage")
            {
                string pluginName = req!.name.Trim();
                bool found = FindLabPlugin(pluginName) != null || ExiledInterop.FindPlugin(pluginName) != null;
                if (!found)
                    throw new InvalidOperationException(Localization.BF(190, pluginName));
                var labSelf = FindLabPlugin(pluginName);
                if (labSelf != null && IsSelfPlugin(labSelf))
                    throw new InvalidOperationException(Localization.B(191));
                PluginStaged[pluginName] = req.enabled;
                string stagedAction = req.enabled
                    ? Localization.B(192)
                    : Localization.B(193);
                return Json(true,
                    Localization.BF(194, stagedAction, pluginName),
                    new Dictionary<string, object?> { ["staged"] = StagedSnapshot() });
            }

            if (pluginAction == "clear")
            {
                PluginStaged.Clear();
                return Json(true, Localization.B(195), new Dictionary<string, object?> { ["staged"] = StagedSnapshot() });
            }

            if (pluginAction == "apply")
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
                            failed.Add(new Dictionary<string, object?> { ["name"] = kv.Key, ["reason"] = Localization.B(191) });
                            continue;
                        }
                        try
                        {
                            WriteLabPluginEnabled(labPlugin, kv.Value);
                            applied.Add(new Dictionary<string, object?> { ["name"] = kv.Key,
                ["enabled"] = kv.Value,
                ["note"] = Localization.B(196) });
                        }
                        catch (Exception ex)
                        {
                            failed.Add(new Dictionary<string, object?> { ["name"] = kv.Key, ["reason"] = ErrorMessageSanitizer.SanitizeException(ex) });
                        }
                        continue;
                    }

                    var exiledPlugin = ExiledInterop.FindPlugin(kv.Key);
                    if (exiledPlugin != null)
                    {
                        string? errReason = ExiledInterop.SetPluginEnabled(exiledPlugin, kv.Value);
                        if (errReason == null)
                        {
                            applied.Add(new Dictionary<string, object?> { ["name"] = kv.Key,
                ["enabled"] = kv.Value,
                ["note"] = Localization.B(197) });
                            exiledTouched = true;
                        }
                        else
                        {
                            failed.Add(new Dictionary<string, object?> { ["name"] = kv.Key, ["reason"] = ErrorMessageSanitizer.SanitizeForClient(errReason) });
                        }
                        continue;
                    }

                    failed.Add(new Dictionary<string, object?> { ["name"] = kv.Key, ["reason"] = Localization.B(198) });
                }
                PluginStaged.Clear();

                if (exiledTouched)
                    ExiledInterop.ReloadPlugins();

                return Json(true,
                    Localization.BF(199, applied.Count) +
                    (failed.Count > 0
                        ? Localization.BF(200, failed.Count)
                        : "") +
                    Localization.B(201),
                    new Dictionary<string, object?> { ["applied"] = applied, ["failed"] = failed });
            }

            // 列表：enabled 读【配置文件】（LabAPI properties.yml / EXILED is_enabled），
            // 而非运行时状态 —— 运行时可能被全局禁用/重载中，不代表配置文件里的启停设置
            var plugins = new List<object>();

            foreach (var p in PluginLoader.Plugins.Keys)
            {
                plugins.Add(new Dictionary<string, object?> { ["name"] = p.Name,
                ["author"] = p.Author,
                ["version"] = p.Version.ToString(),
                ["prefix"] = "",
                ["priority"] = p.Priority.ToString(),
                ["enabled"] = p.Properties?.IsEnabled ?? true,
                ["self"] = IsSelfPlugin(p),
                ["staged"] = PluginStaged.TryGetValue(p.Name, out bool target) ? target : (bool?)null,
                ["source"] = "labapi" });
            }

            foreach (var p in ExiledInterop.GetPlugins())
            {
                var info = ExiledInterop.GetInfo(p);
                if (info == null) continue;
                string name = info.Value.Name;
                plugins.Add(new Dictionary<string, object?> { ["name"] = name,
                ["author"] = info.Value.Author,
                ["version"] = info.Value.Version,
                ["prefix"] = info.Value.Prefix,
                ["priority"] = info.Value.Priority,
                ["enabled"] = ExiledInterop.GetIsEnabled(p) ?? true,
                ["self"] = false,
                ["staged"] = PluginStaged.TryGetValue(name, out bool target) ? target : (bool?)null,
                ["source"] = "exiled" });
            }

            return Json(true, "ok", new Dictionary<string, object?> { ["count"] = plugins.Count, ["plugins"] = plugins });
        }, out var err);

        if (err is InvalidOperationException)
            return (400, Json(false, err.Message));
        if (err != null)
            return (500, Json(false, Localization.BF(202, err.Message),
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

            return Json(true, "ok", new Dictionary<string, object?> { ["count"] = list.Count, ["bans"] = list });
        }, out var err);

        if (err != null)
            return (500, Json(false, Localization.BF(203, err.Message),
                code: Localization.CodeOperationFailed));

        return (200, json);
    }

    /// <summary>BanDetails → 对外 DTO。Expires/IssuanceTime 是 unix 秒（0 表示永久/未知）。</summary>
    private static object ToBanDto(GameBanDetails b, string banType)
    {
        return new Dictionary<string, object?> { ["user_id"] = b.Id,
                ["original_name"] = b.OriginalName,
                ["reason"] = b.Reason,
                ["issuer"] = b.Issuer,
                ["ban_type"] = banType,
                ["expires"] = b.Expires,
                ["issuance_time"] = b.IssuanceTime };
    }

    // ------------------------------------------------------------------
    // /control/ban/revoke —— 解除封禁
    // ------------------------------------------------------------------
    private static (int, string) BanRevokeAction(string body)
    {
        var req = Parse<BanRevokeRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.user_id))
            return (400, Json(false, Localization.B(204),
                code: Localization.CodeInvalidArgument));
        if (!FeatureInputRules.TryNormalizeBanType(req.ban_type, out string banType))
            return (400, Json(false, Localization.F("无效的 ban_type: {0}（支持 steam / ip）", "Invalid ban_type: {0} (supported: steam / ip)", req.ban_type),
                code: Localization.CodeInvalidArgument));

        string userId = req.user_id.Trim();
        bool ok = MainThreadExecutor.RunOnMainThread(() =>
        {
            GameBanType bt = banType == "ip" ? GameBanType.IP : GameBanType.UserId;
            GameBanDetails? ban = GameBanHandler.GetBans(bt)
                .FirstOrDefault(b => string.Equals(b.Id, userId, StringComparison.OrdinalIgnoreCase));
            if (ban == null)
                return false;
            GameBanHandler.RemoveBan(ban.Id, bt, false);
            return true;
        }, out var err);

        if (err != null)
            return (500, Json(false, Localization.BF(205, err.Message),
                code: Localization.CodeOperationFailed));

        if (!ok)
            return (404, Json(false, Localization.BF(206, userId),
                code: Localization.CodeNotFound));

        Log.Info($"[SLDataAPI][Control] 解除封禁 user_id={userId}");
        return (200, Json(true, Localization.B(207)));
    }

    // ------------------------------------------------------------------
    // /control/ban/add —— 新增封禁（支持离线玩家，按 UserId 或 IP）
    // ------------------------------------------------------------------
    private static (int, string) BanAddAction(string body)
    {
        var req = Parse<BanAddRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.user_id))
            return (400, Json(false, Localization.B(204),
                code: Localization.CodeInvalidArgument));
        if (!FeatureInputRules.TryNormalizeBanType(req.ban_type, out string banType))
            return (400, Json(false, Localization.F("无效的 ban_type: {0}（支持 steam / ip）", "Invalid ban_type: {0} (supported: steam / ip)", req.ban_type),
                code: Localization.CodeInvalidArgument));

        string userId = req.user_id.Trim();
        GameBanType bt = banType == "ip" ? GameBanType.IP : GameBanType.UserId;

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
            return (500, Json(false, Localization.BF(208, err.Message),
                code: Localization.CodeOperationFailed));

        if (!ok)
            return (400, Json(false, Localization.B(209), code: Localization.CodeOperationFailed));

        Log.Info($"[SLDataAPI][Control] 新增封禁 user_id={userId} type={req.ban_type} duration={req.duration}min");
        return (200, Json(true, Localization.B(210)));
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
            if (string.Equals(req?.action?.Trim(), "list", StringComparison.OrdinalIgnoreCase))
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
            RecordingUsageBridge.AttachToLogsStatus(data);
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

    /// <summary>
    /// 控制审计落盘前整形：write_chunk 的 base64 块只记长度。
    /// 危险区路径已分流至 <see cref="DangerAuditService"/> / <see cref="DangerAuditStore.PrepareAuditBody"/>。
    /// 其余端点原样（ControlLogService 仍会做密钥打码）。
    /// </summary>
    private static string AuditBody(string path, string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return body;
        if (string.Equals(path, "/control/files/write_chunk", StringComparison.OrdinalIgnoreCase))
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
        if (string.Equals(path, "/control/admin/display", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var o = JObject.Parse(body);
                if (o["text"] is JValue v && v.Type == JTokenType.String)
                {
                    string? rawText = (string?)v;
                    if (rawText != null && rawText.Length > 200)
                        o["text"] = rawText.Substring(0, 120) + "...(len=" + rawText.Length + ")";
                }
                return o.ToString(Formatting.None);
            }
            catch
            {
                return body;
            }
        }
        return body;
    }

    // ------------------------------------------------------------------
    // /control/whoami —— 查询当前 API Key 标识与角色
    // ------------------------------------------------------------------
    private static (int, string) WhoAmIAction(string? actor)
    {
        if (string.IsNullOrEmpty(actor) || !ApiKeyService.TryGetTemplate(actor, out string tmpl))
            return (401, Json(false, Localization.B(211), code: Localization.CodeUnauthorized));

        return Ok(new Dictionary<string, object?> { ["key_id"] = actor, ["role"] = (tmpl ?? "").Trim().ToLowerInvariant() });
    }

    // ------------------------------------------------------------------
    // 仓内模块与外部独立插件桥接分发
    // ------------------------------------------------------------------
    private delegate bool ModuleControlTryHandle(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result);

    private static (int, string) DispatchModuleControl(
        string moduleName,
        ModuleControlTryHandle? handler,
        string dispatchPath,
        string originalPath,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls)
    {
        if (handler == null)
            return SLDataApiModuleHost.BuildModuleNotLoadedResponse(moduleName, originalPath);
        return handler(dispatchPath, body, actor, remoteAddress, isTls, out var res)
            ? res
            : (404, Json(false, Localization.NotFound, code: Localization.CodeNotFound));
    }

    public static string FormatJson(bool success, string message, object data = null!, string? code = null) =>
        Json(success, message, data, code);

    public static T? ParseJsonPublic<T>(string body) where T : class => Parse<T>(body);

    public static Player? FindPlayerWithoutIpPublic(string? query) => FindPlayerWithoutIp(query);

    public static (string Output, string ConsoleOutput) ExecuteConsoleCommandWithCapturePublic(string command) =>
        ExecuteConsoleCommandWithCapture(command);

    internal const string AdaptedActionPrefix = "/control/adapted/";

    private static (int, string) AdaptedPluginAction(string path, string body, string? actor)
    {
        if (Plugin.Instance?.Config.AdaptedPluginActions != true)
            return (404, Json(false, Localization.B(213), code: Localization.CodeNotFound));

        if (!FeatureInputRules.TrySplitAdaptedActionPath(path, AdaptedActionPrefix, out string pluginId, out string actionPath, out bool invalidSegmentChars))
        {
            if (invalidSegmentChars)
                return (400, Json(false, Localization.B(39), code: Localization.CodeInvalidArgument));
            return (404, Json(false, Localization.T("路径不存在（需要 /control/adapted/<plugin_id>/<action>）",
                "Path not found (expected /control/adapted/<plugin_id>/<action>)"), code: Localization.CodeNotFound));
        }

        if (!string.IsNullOrWhiteSpace(body))
        {
            try { JToken.Parse(body); }
            catch { return (400, Json(false, Localization.B(215),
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
            return (504, Json(false, Localization.B(216),
                code: Localization.CodeTimeout));
        }

        if (st >= 200 && st < 300)
        {
            JToken? token = null;
            if (!string.IsNullOrEmpty(data))
            {
                try { token = JToken.Parse(data!); } catch { token = JValue.CreateString(data); }
            }
            return Ok(new Dictionary<string, object?> { ["plugin_id"] = pluginId, ["action"] = actionPath, ["result"] = token });
        }

        // 插件 / 注册表返回的错误体形如 {"success":false,"message":...}，统一转成 ControlResponse
        string msg = TryExtractJsonMessage(data, Localization.B(217));
        return (st <= 0 ? 500 : st, Json(false, msg, code: Localization.ErrorCodeFor(st <= 0 ? 500 : st, msg)));
    }

    // ------------------------------------------------------------------
    // 玩家档案只读与审计列表
    // ------------------------------------------------------------------

    private static (int, string) PlayerDataAction(string body)
    {
        var req = Parse<PlayerActionRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.B(107), code: Localization.CodeInvalidArgument));

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            // 不按 IP 匹配：UserId 精确 → PlayerId → UserId（忽略大小写）→ 昵称精确 → 昵称模糊
            var p = Player.Get(req.target) ?? FindPlayerWithoutIp(req.target);
            if (p == null)
                throw new InvalidOperationException(Localization.BF(131, req.target));
            // 14.2.8：PlayerEffectsController.EnabledEffects（旧版自动回落），效果可提供开门权限（TemporaryBypass）
            var enabled = HolidayFeatures.EnabledEffects(p.ReferenceHub);
            var effectDoor = Interactables.Interobjects.DoorUtils.DoorPermissionFlags.None;
            foreach (var e in enabled)
                effectDoor |= HolidayFeatures.EffectDoorPermissions(e);
            bool isChaosCar = DataCollector.TryGetChaosCarState(
                p, includeDriver: true, out var carSnap, out var carPos, out _, out var carRoom, out var carZone);
            var effectivePos = isChaosCar ? carPos : p.Position;
            Room? effectiveRoomObj = isChaosCar ? carRoom : p.Room;
            string? effectiveZoneOverride = isChaosCar ? carZone.ToString() : null;
            if (!isChaosCar && effectiveRoomObj == null && p.IsAlive &&
                FacilityProbe.TryResolveRoomAtPosition(effectivePos, out var fallbackRoom) && fallbackRoom != null)
            {
                effectiveRoomObj = fallbackRoom;
                if (p.Zone == MapGeneration.FacilityZone.None)
                    effectiveZoneOverride = fallbackRoom.Zone.ToString();
            }
            string effectiveRoom = effectiveRoomObj?.Name.ToString() ?? "";
            string? roomSublevel = null;
            try
            {
                if (effectiveRoomObj?.Base is global::MapGeneration.Rooms.MultiLevelRoomIdentifier mlr &&
                    mlr.TryGetLevel(effectivePos, out var levelName))
                    roomSublevel = levelName.ToString();
            }
            catch { /* 多层房间子层读取失败时省略 */ }

            var data = new Dictionary<string, object?>
            {
                ["nickname"] = p.Nickname,
                ["userid"] = p.UserId,
                ["player_id"] = p.PlayerId,
                ["role"] = p.Role.ToString(),
                ["health"] = p.Health,
                ["position"] = new Dictionary<string, object?> { ["x"] = effectivePos.x, ["y"] = effectivePos.y, ["z"] = effectivePos.z },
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
            return Ok(new Dictionary<string, object?> { ["scope"] = scope, ["count"] = entries.Count, ["entries"] = entries });
        }
        catch (Exception ex)
        {
            return (500, Json(false, ex.Message));
        }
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

    private static string TryExtractJsonMessage(string? json, string fallback = "")
    {
        if (string.IsNullOrWhiteSpace(json))
            return fallback;
        try
        {
            return JObject.Parse(json!)["message"]?.ToString() ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static (int, string) Ok(object? data = null, string message = "ok") =>
        (200, Json(true, message, data!));

    private static (int, string) ErrCode(int status, string message, string code, string? extraKey = null, object? extraValue = null, bool setTopLevelCode = true)
    {
        var data = new Dictionary<string, object?> { ["code"] = code };
        if (extraKey != null) data[extraKey] = extraValue;
        return (status, Json(false, message, data, setTopLevelCode ? code : null));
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
        PluginStaged.Select(kv => new Dictionary<string, object?> { ["name"] = kv.Key, ["enabled"] = kv.Value }).ToList();
}
