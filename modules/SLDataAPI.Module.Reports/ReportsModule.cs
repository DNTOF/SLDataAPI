// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using LabApi.Features.Wrappers;
using SLDataAPI.Modules;

namespace SLDataAPI.Module.Reports;

/// <summary>
/// 举报管理仓内模块：独立承载 ReportService、ReportStorage 与 /control/reports 控制端点，
/// 以及玩家加入/离开时的举报下拉刷新钩子。
/// </summary>
public sealed class ReportsModule : SLDataApiModuleBase, IReportsModule
{
    public const string ModuleId = "sldataapi.module.reports";

    public override string Id => ModuleId;
    public override string Name => "SLDataAPI Reports Module";

    public override void Initialize(SLDataApiModuleContext context)
    {
        var cfg = context.Config;
        ReportService.Init(
            cfg.ReportEnabled,
            cfg.ReportMaxRecords,
            cfg.ReportRateLimit,
            cfg.ReportRateWindowMinutes,
            context.ConfigDirectory);
    }

    public bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result)
    {
        if (string.Equals(path, "/control/reports", System.StringComparison.OrdinalIgnoreCase))
        {
            result = ReportsControlHandlers.ReportsAction(body);
            return true;
        }

        result = default;
        return false;
    }

    public void OnPlayerJoined(Player player)
    {
        _ = player;
        ReportService.OnPlayersChanged();
    }

    public void OnPlayerLeft(Player player)
    {
        _ = player;
        ReportService.OnPlayersChanged();
    }

    public override void Shutdown()
    {
        ReportService.Dispose();
    }
}
