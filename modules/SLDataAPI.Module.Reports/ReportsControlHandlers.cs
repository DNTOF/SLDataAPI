// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Control;
using SLDataAPI.Services;

namespace SLDataAPI.Module.Reports;

/// <summary>POST /control/reports —— 举报记录管理（需 report_enabled=true）</summary>
public class ReportRequest
{
    /// <summary>action：list（读取全部未处理记录）| handle（标记已处理，需 id）。</summary>
    public string action { get; set; } = "";

    /// <summary>action=handle 时：举报记录 id（list 返回中的 id 字段）。</summary>
    public string id { get; set; } = "";
}

internal static class ReportsControlHandlers
{
    // ------------------------------------------------------------------
    // /control/reports —— 举报记录管理（v2.5.4 推出，代号 GIS,GNSS,RS!；需 report_enabled=true）
    //   action=list   → 返回全部未处理（pending）记录（举报人/被举报人 steam64、IP、原因、时间）
    //   action=handle → 按 id 将记录标记为已处理（handled）
    // ------------------------------------------------------------------
    public static (int, string) ReportsAction(string body)
    {
        var req = ControlController.ParseJsonPublic<ReportRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, ControlController.FormatJson(false, Localization.T("缺少 action 字段（支持 list / handle）",
                "Missing action field (supported: list / handle)"), code: Localization.CodeInvalidArgument));

        switch (req.action.Trim().ToLowerInvariant())
        {
            case "list":
                return (200, ControlController.FormatJson(true, "ok", ReportService.ListPending()));
            case "handle":
                if (string.IsNullOrWhiteSpace(req.id))
                    return (400, ControlController.FormatJson(false, Localization.T("缺少 id 字段（举报记录 id）",
                    "Missing id field (report record id)"), code: Localization.CodeInvalidArgument));
                return ReportService.MarkHandled(req.id.Trim())
                    ? (200, ControlController.FormatJson(true, Localization.T("已标记为已处理", "Marked as handled")))
                    : (404, ControlController.FormatJson(false, Localization.T("未找到该记录或该记录已处理",
                        "Record not found or already handled"), code: Localization.CodeNotFound));
            default:
                return (400, ControlController.FormatJson(false, Localization.F("未知 action: {0}（支持 list / handle）",
                    "Unknown action: {0} (supported: list / handle)", req.action), code: Localization.CodeInvalidArgument));
        }
    }
}
