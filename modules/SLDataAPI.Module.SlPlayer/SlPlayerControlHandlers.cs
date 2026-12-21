// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using SLDataAPI.Control;
using SLDataAPI.Services;

namespace SLDataAPI.Module.SlPlayer;

/// <summary>POST /control/plugins/slplayer —— 直接控制 SLPlayer_GUI 音乐播放（不经过控制台命令）。</summary>
public class SlPlayerRequest
{
    /// <summary>
    /// 操作：status（完整状态+播放列表）| list | play | next | stop |
    /// volume | shuffle | reload | fetch。
    /// </summary>
    public string action { get; set; } = "";

    /// <summary>play 用：歌曲序号（播放列表中的 index）。</summary>
    public int index { get; set; } = -1;

    /// <summary>volume 用：0-100。</summary>
    public int volume { get; set; } = -1;

    /// <summary>shuffle 用："on" / "off" / "toggle"（默认 toggle）。</summary>
    public string shuffle { get; set; } = "toggle";

    /// <summary>fetch 用：YAML 歌单直链（http/https）。</summary>
    public string url { get; set; } = "";
}

internal static class SlPlayerControlHandlers
{
    // ------------------------------------------------------------------
    // /control/plugins/slplayer —— 直接控制 SLPlayer_GUI 音乐播放（反射调用 MusicController）
    // ------------------------------------------------------------------
    public static (int, string) SlPlayerAction(string body)
    {
        var req = ControlController.ParseJsonPublic<SlPlayerRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, ControlController.FormatJson(false, Localization.T("缺少 action 字段", "Missing action field"),
                code: Localization.CodeInvalidArgument));

        string action = req.action.Trim().ToLowerInvariant();

        // fetch 走服务器命令通道（.m fetch）—— 复用命令输出捕获，
        // YAML 解析由 SLPlayer 自己完成，这里不重复实现；
        // 发起命令前通过 OutboundUrlGuard 完成 URL 语法、全部 DNS 地址与逐跳重定向 SSRF 防护校验。
        if (action == "fetch")
        {
            OutboundUrlCheckResult urlCheck = OutboundUrlGuard.ValidateForSlPlayerFetch(req.url);
            if (!urlCheck.Allowed)
            {
                return (400, ControlController.FormatJson(
                    false,
                    urlCheck.Message,
                    new Dictionary<string, object?> { ["code"] = urlCheck.Code },
                    code: urlCheck.Code));
            }

            return RunConsoleCommand($".m fetch {urlCheck.FinalUrl}", Localization.T("正在拉取云端歌单...", "Fetching remote playlist..."));
        }

        var (slStatus, slJson) = MainThreadExecutor.RunOnMainThread(() =>
        {
            object controller = SlPlayerController.GetController();

            switch (action)
            {
                case "status":
                    return (200, ControlController.FormatJson(true, "ok", SlPlayerController.Status(controller)));

                case "list":
                    return (200, ControlController.FormatJson(true, "ok", new Dictionary<string, object?> { ["songs"] = SlPlayerController.ListSongs(controller) }));

                case "play":
                    if (req.index < 0)
                        return (400, ControlController.FormatJson(false, Localization.T("缺少 index 字段", "Missing index field"), code: Localization.CodeInvalidArgument));
                    return (200, ControlController.FormatJson(true, SlPlayerController.Play(controller, req.index)));

                case "next":
                    return (200, ControlController.FormatJson(true, SlPlayerController.PlayNext(controller)));

                case "stop":
                    return (200, ControlController.FormatJson(true, SlPlayerController.Stop(controller)));

                case "volume":
                    if (req.volume < 0 || req.volume > 100)
                        return (400, ControlController.FormatJson(false, Localization.T("volume 需在 0-100 之间", "volume must be between 0 and 100"),
                            code: Localization.CodeInvalidArgument));
                    return (200, ControlController.FormatJson(true, SlPlayerController.SetVolume(controller, req.volume)));

                case "shuffle":
                {
                    string shuffleMode = (req.shuffle ?? "toggle").Trim().ToLowerInvariant();
                    if (shuffleMode.Length == 0) shuffleMode = "toggle";
                    if (shuffleMode != "on" && shuffleMode != "off" && shuffleMode != "toggle")
                        return (400, ControlController.FormatJson(false, Localization.F("无效 shuffle 参数: {0}（支持 on / off / toggle）",
                            "Invalid shuffle parameter: {0} (supported: on / off / toggle)", req.shuffle),
                            code: Localization.CodeInvalidArgument));
                    return (200, ControlController.FormatJson(true, SlPlayerController.SetShuffle(controller, shuffleMode)));
                }

                case "reload":
                    return (200, ControlController.FormatJson(true, SlPlayerController.Reload(controller)));

                default:
                    return (404, ControlController.FormatJson(false, Localization.F("未知 action: {0}（支持 status/list/play/next/stop/volume/shuffle/reload/fetch）",
                        "Unknown action: {0} (supported: status/list/play/next/stop/volume/shuffle/reload/fetch)", req.action),
                        code: Localization.CodeNotFound));
            }
        }, out var err);

        // ★ 补 err 检查（与 MapAction 同款缺陷）：lambda 内异常（如 SLPlayer 插件未加载）
        //   会让 RunOnMainThread 返回 (0, null) 泄漏，触发顶层兜底 500 + ERROR 刷屏——
        //   改为明确的业务错误 400（平台端可据此识别"该服务器无 SLPlayer"并停止轮询）
        if (err != null)
            return (400, ControlController.FormatJson(false, err.Message));
        return (slStatus, slJson);
    }

    /// <summary>通过服务器控制台执行命令并捕获输出（fetch 用）。</summary>
    private static (int, string) RunConsoleCommand(string command, string okText)
    {
        var (output, consoleOutput) = MainThreadExecutor.RunOnMainThread(
            () => ControlController.ExecuteConsoleCommandWithCapturePublic(command),
            out var err);

        if (err != null)
            return (500, ControlController.FormatJson(false, Localization.F("命令执行失败: {0}", "Command execution failed: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        string effectiveOutput = !string.IsNullOrWhiteSpace(output) ? output : (consoleOutput ?? "");
        return (200, ControlController.FormatJson(true, okText, new Dictionary<string, object?> { ["output"] = effectiveOutput }));
    }
}
