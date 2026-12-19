// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using SLDataAPI.Map;
using SLDataAPI.Modules;

namespace SLDataAPI.Module.Map;

/// <summary>
/// 地图布局、导出与设施控制仓内模块：独立承载 MapLayoutService 与 MapExportService，
/// 接管全部 /control/map/* 控制端点与回合地图生命周期钩子。
/// </summary>
public sealed class MapModule : SLDataApiModuleBase, IMapModule
{
    public const string ModuleId = "sldataapi.module.map";

    public override string Id => ModuleId;
    public override string Name => "SLDataAPI Map Module";

    public bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result)
    {
        switch ((path ?? "").ToLowerInvariant())
        {
            case "/control/map/layout":
                result = MapControlHandlers.MapLayoutAction();
                return true;
            case "/control/map/export":
                result = MapControlHandlers.MapExportAction();
                return true;
            case "/control/map/seed":
                result = MapControlHandlers.MapSeedAction();
                return true;
            case "/control/map/status":
                result = MapControlHandlers.MapStatusAction();
                return true;
            case "/control/map/facility":
                result = MapControlHandlers.MapFacilityAction(body);
                return true;
            default:
                result = default;
                return false;
        }
    }

    public object? GetLayout() => MapLayoutService.GetLayout();

    public int ReadSeed() => MapLayoutService.ReadSeed();

    public List<Dictionary<string, object?>> ExportRooms() => MapLayoutService.ExportRooms();

    public void OnWaitingForPlayers()
    {
        MapLayoutService.Clear();
        MapLayoutService.CaptureLayout();
    }

    public void OnRoundStarted()
    {
        MapLayoutService.CaptureLayout();
    }

    public void Clear() => MapLayoutService.Clear();

    public override void Shutdown()
    {
        MapLayoutService.Clear();
    }
}
