// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using UnityEngine;
using LabApi.Features.Wrappers;
using SLDataAPI.Control;
using SLDataAPI.Services;

namespace SLDataAPI.Module.DisplayKit;

internal static class DisplayKitControlHandler
{

    // ------------------------------------------------------------------
    // /control/admin/display —— SCP:SL 15.0 DisplayKit 受控屏幕 UI 画布管理
    // ------------------------------------------------------------------
    public static (int, string) HandleDisplayAction(string body, string? actor)
    {
        var req = ControlController.ParseJsonPublic<DisplayRequest>(body);
        if (req == null)
            return (400, ControlController.FormatJson(false, Localization.T("请求体不是合法 JSON 对象或字段类型非法", "Request body is not a valid JSON object or has invalid field types"),
                code: Localization.CodeInvalidArgument));
        if (!DisplayKitPolicy.TryNormalizeAction(req.action, out string action))
            return (400, ControlController.FormatJson(false, Localization.F(
                "未知 action: {0}（支持 list / show / update / visibility / remove / clear）",
                "Unknown action: {0} (supported: list / show / update / visibility / remove / clear)",
                req?.action ?? ""), code: Localization.CodeInvalidArgument));

        string key = "";
        if (action is "show" or "update" or "visibility" or "remove")
        {
            if (!DisplayKitPolicy.TryValidateKey(req.key, out key))
                return (400, ControlController.FormatJson(false, Localization.T(
                    "无效或缺少 key（1..64 位，仅允许字母、数字、点、下划线、连字符与冒号）",
                    "Missing or invalid key (1..64 chars; allowed: letters, digits, '.', '_', '-', ':')"),
                    new { code = "invalid_display_key" }, code: "invalid_display_key"));
        }

        string? sanitizedText = null;
        DisplayNormalizedStyle? style = null;
        float duration = 0f;
        bool hasDuration = false;
        float? updateFontSize = null;
        Color? updateTextColor = null;
        bool updateBackground = false;
        Color? updateBackgroundColor = null;
        float? updateOpacity = null;
        int? updateSortOrder = null;
        bool? updateVisible = null;

        if (action == "show")
        {
            if (!DisplayKitPolicy.TrySanitizeText(req.text, allowEmpty: false, out string cleanText))
                return (400, ControlController.FormatJson(false, Localization.F(
                    "缺少有效 text 或超出长度上限（{0} 字符）",
                    "Missing valid text or exceeds max length ({0} chars)",
                    DisplayKitPolicy.MaxTextLength),
                    new { code = "invalid_display_text", max_length = DisplayKitPolicy.MaxTextLength },
                    code: "invalid_display_text"));
            sanitizedText = cleanText;

            if (!DisplayKitPolicy.TryNormalizeDuration(req.duration, out duration))
                return (400, ControlController.FormatJson(false, Localization.F(
                    "无效 duration（需为非负有限秒数，上限 {0}）",
                    "Invalid duration (must be a non-negative finite number of seconds, max {0})",
                    DisplayKitPolicy.MaxDurationSeconds), code: Localization.CodeInvalidArgument));

            if (!DisplayKitPolicy.TryNormalizeStyle(
                    req.anchor,
                    req.font,
                    req.font_style,
                    req.font_size,
                    req.color,
                    req.background_color,
                    req.border_color,
                    req.border_width,
                    req.border_radius,
                    req.padding,
                    req.max_width_percent,
                    req.opacity,
                    req.offset_x,
                    req.offset_y,
                    req.sort_order,
                    out DisplayNormalizedStyle normalizedStyle,
                    out string errField))
            {
                return (400, ControlController.FormatJson(false, Localization.F(
                    "无效的 DisplayKit 样式参数: {0}",
                    "Invalid DisplayKit style parameter: {0}", errField),
                    new { code = "invalid_display_style", field = errField },
                    code: "invalid_display_style"));
            }
            style = normalizedStyle;
        }
        else if (action == "update")
        {
            bool anyChange = false;
            if (req.text != null)
            {
                if (!DisplayKitPolicy.TrySanitizeText(req.text, allowEmpty: false, out string cleanText))
                    return (400, ControlController.FormatJson(false, Localization.F(
                        "无效 text 或超出长度上限（{0} 字符）",
                        "Invalid text or exceeds max length ({0} chars)",
                        DisplayKitPolicy.MaxTextLength),
                        new { code = "invalid_display_text", max_length = DisplayKitPolicy.MaxTextLength },
                        code: "invalid_display_text"));
                sanitizedText = cleanText;
                anyChange = true;
            }

            if (!string.IsNullOrWhiteSpace(req.color))
            {
                if (!DisplayKitPolicy.TryParseDisplayColor(req.color, allowTransparent: false, out _, out float tr, out float tg, out float tb, out float ta))
                    return (400, ControlController.FormatJson(false, Localization.F("无效颜色: {0}", "Invalid color: {0}", req.color),
                        new { code = "invalid_color" }, code: "invalid_color"));
                updateTextColor = new Color(tr, tg, tb, ta);
                anyChange = true;
            }

            if (!string.IsNullOrWhiteSpace(req.background_color))
            {
                if (!DisplayKitPolicy.TryParseDisplayColor(req.background_color, allowTransparent: true, out bool transparent, out float br, out float bg, out float bb, out float ba))
                    return (400, ControlController.FormatJson(false, Localization.F("无效背景色: {0}", "Invalid background color: {0}", req.background_color),
                        new { code = "invalid_color" }, code: "invalid_color"));
                updateBackground = true;
                updateBackgroundColor = transparent ? (Color?)null : new Color(br, bg, bb, ba);
                anyChange = true;
            }

            if (req.opacity.HasValue)
            {
                float op = req.opacity.Value;
                if (float.IsNaN(op) || float.IsInfinity(op))
                    return (400, ControlController.FormatJson(false, Localization.T("无效 opacity", "Invalid opacity"),
                        new { code = "invalid_display_style", field = "opacity" }, code: "invalid_display_style"));
                updateOpacity = Math.Max(DisplayKitPolicy.MinOpacity, Math.Min(DisplayKitPolicy.MaxOpacity, op));
                anyChange = true;
            }

            if (req.font_size.HasValue)
            {
                if (!DisplayKitPolicy.TryClampFontSize(req.font_size.Value, out float fs))
                    return (400, ControlController.FormatJson(false, Localization.T("无效 font_size", "Invalid font_size"),
                        new { code = "invalid_display_style", field = "font_size" }, code: "invalid_display_style"));
                updateFontSize = fs;
                anyChange = true;
            }

            if (req.sort_order.HasValue)
            {
                updateSortOrder = DisplayKitPolicy.ClampSortOrder(req.sort_order.Value);
                anyChange = true;
            }

            if (req.visible.HasValue)
            {
                updateVisible = req.visible.Value;
                anyChange = true;
            }

            if (req.duration.HasValue)
            {
                if (!DisplayKitPolicy.TryNormalizeDuration(req.duration, out duration))
                    return (400, ControlController.FormatJson(false, Localization.F(
                        "无效 duration（需为非负有限秒数，上限 {0}）",
                        "Invalid duration (must be a non-negative finite number of seconds, max {0})",
                        DisplayKitPolicy.MaxDurationSeconds), code: Localization.CodeInvalidArgument));
                hasDuration = true;
                anyChange = true;
            }

            if (!anyChange)
                return (400, ControlController.FormatJson(false, Localization.T(
                    "action=update 至少需要提供 text / font_size / color / background_color / opacity / sort_order / visible / duration 之一",
                    "action=update requires at least one of text / font_size / color / background_color / opacity / sort_order / visible / duration"),
                    code: Localization.CodeInvalidArgument));
        }
        else if (action == "visibility")
        {
            if (!req.visible.HasValue)
                return (400, ControlController.FormatJson(false, Localization.T(
                    "action=visibility 需要布尔字段 visible",
                    "action=visibility requires boolean field visible"),
                    code: Localization.CodeInvalidArgument));
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            if (action == "list")
                return (200, ControlController.FormatJson(true, "ok", DisplayKitService.GetListStatus(actor)));

            if (action == "clear")
            {
                int cleared = DisplayKitService.ClearOwner(actor);
                return (200, ControlController.FormatJson(true, Localization.F(
                    "已清除 {0} 个托管 DisplayKit 画布",
                    "Cleared {0} managed DisplayKit canvas(es)", cleared),
                    new
                    {
                        cleared,
                        status = DisplayKitService.GetCompactStatus(),
                    }));
            }

            if (action == "remove")
            {
                if (!DisplayKitService.TryRemove(actor, key, out int removedId))
                    return (404, ControlController.FormatJson(false, Localization.F("未找到托管画布: {0}", "Managed canvas not found: {0}", key),
                        new { code = "display_not_found", key }, code: "display_not_found"));

                return (200, ControlController.FormatJson(true, Localization.F("已移除托管画布: {0}", "Removed managed canvas: {0}", key),
                    new
                    {
                        key,
                        canvas_id = removedId,
                        removed = true,
                    }));
            }

            if (action == "visibility")
            {
                if (!DisplayKitService.TrySetVisibility(actor, key, req.visible!.Value, out DisplayKitEntryInfo? visInfo))
                    return (404, ControlController.FormatJson(false, Localization.F("未找到托管画布: {0}", "Managed canvas not found: {0}", key),
                        new { code = "display_not_found", key }, code: "display_not_found"));

                return (200, ControlController.FormatJson(true, req.visible.Value
                    ? Localization.F("已显示画布: {0}", "Shown canvas: {0}", key)
                    : Localization.F("已隐藏画布: {0}", "Hidden canvas: {0}", key),
                    visInfo!));
            }

            if (action == "update")
            {
                if (!DisplayKitService.TryUpdate(
                        actor,
                        key,
                        sanitizedText,
                        updateFontSize,
                        updateTextColor,
                        updateBackground,
                        updateBackgroundColor,
                        updateOpacity,
                        updateSortOrder,
                        updateVisible,
                        hasDuration ? duration : (float?)null,
                        out DisplayKitEntryInfo? updInfo))
                {
                    return (404, ControlController.FormatJson(false, Localization.F("未找到托管画布: {0}", "Managed canvas not found: {0}", key),
                        new { code = "display_not_found", key }, code: "display_not_found"));
                }

                return (200, ControlController.FormatJson(true, Localization.F("已更新托管画布: {0}", "Updated managed canvas: {0}", key), updInfo!));
            }

            // action == "show"
            if (!DisplayKitService.IsAvailable)
                return (503, ControlController.FormatJson(false, Localization.T(
                    "DisplayKit 运行时尚未就绪（DisplayKitManager 不可用或服务器未处于活动状态）",
                    "DisplayKit runtime is not ready (DisplayKitManager unavailable or server inactive)"),
                    new { code = "display_kit_unavailable" }, code: "display_kit_unavailable"));

            Player? targetPlayer = null;
            if (!DisplayKitPolicy.IsGlobalTarget(req.target))
            {
                targetPlayer = Player.Get(req.target!) ?? ControlController.FindPlayerWithoutIpPublic(req.target!);
                if (targetPlayer == null)
                    return (404, ControlController.FormatJson(false, Localization.F("未找到玩家: {0}", "Player not found: {0}", req.target),
                        code: Localization.CodeNotFound));

                if (!DisplayKitService.IsSupportedTargetPlayer(targetPlayer))
                    return (409, ControlController.FormatJson(false, Localization.T(
                        "目标玩家不支持单播 DisplayKit 画布（仅支持真实已连接客户端，不支持 Host / NPC / 假人）",
                        "Target player does not support unicast DisplayKit canvases (requires a connected human client; Host / NPC / Dummy unsupported)"),
                        new { code = "display_unsupported_target" }, code: "display_unsupported_target"));
            }

            bool initialVisible = req.visible ?? true;
            if (!DisplayKitService.TryShow(
                    actor,
                    key,
                    sanitizedText!,
                    targetPlayer,
                    style!,
                    duration,
                    initialVisible,
                    req.persist_across_rounds,
                    out DisplayKitEntryInfo? shownInfo,
                    out bool replaced,
                    out bool limitReached,
                    out bool targetLost))
            {
                if (targetLost)
                    return (409, ControlController.FormatJson(false, Localization.T(
                        "目标玩家已断开连接或不可作为 DisplayKit 观察者",
                        "Target player disconnected or cannot observe DisplayKit canvases"),
                        new { code = "display_unsupported_target" }, code: "display_unsupported_target"));

                if (limitReached)
                    return (409, ControlController.FormatJson(false, Localization.F(
                        "托管 DisplayKit 画布数已达上限（{0}）",
                        "Managed DisplayKit canvas limit reached ({0})", DisplayKitPolicy.MaxManagedCanvases),
                        new { code = "display_limit_reached", max = DisplayKitPolicy.MaxManagedCanvases },
                        code: "display_limit_reached"));

                return (500, ControlController.FormatJson(false, Localization.T("创建 DisplayKit 画布失败", "Failed to create DisplayKit canvas"),
                    code: Localization.CodeInternalError));
            }

            return (200, ControlController.FormatJson(true, replaced
                ? Localization.F("已替换托管画布: {0}", "Replaced managed canvas: {0}", key)
                : Localization.F("已创建托管画布: {0}", "Created managed canvas: {0}", key),
                new
                {
                    replaced,
                    entry = shownInfo,
                }));
        }, out var err);

        return err != null ? (400, ControlController.FormatJson(false, err.Message)) : (status, json);
    }
}

/// <summary>POST /control/admin/display —— SCP:SL 15.0 DisplayKit 受控屏幕 UI 画布管理请求。</summary>
internal sealed class DisplayRequest
{
    public string action { get; set; } = "";
    public string key { get; set; } = "";
    public string? target { get; set; }
    public string? text { get; set; }
    public bool? visible { get; set; }
    public float? duration { get; set; }
    public bool persist_across_rounds { get; set; }
    public string? anchor { get; set; }
    public string? font { get; set; }
    public string? font_style { get; set; }
    public float? font_size { get; set; }
    public string? color { get; set; }
    public string? background_color { get; set; }
    public string? border_color { get; set; }
    public float? border_width { get; set; }
    public float? border_radius { get; set; }
    public float? padding { get; set; }
    public float? max_width_percent { get; set; }
    public float? opacity { get; set; }
    public float? offset_x { get; set; }
    public float? offset_y { get; set; }
    public int? sort_order { get; set; }
}
