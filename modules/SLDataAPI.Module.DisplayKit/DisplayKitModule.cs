// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using LabApi.Features.Wrappers;
using SLDataAPI.Modules;
using SLDataAPI.Services;

namespace SLDataAPI.Module.DisplayKit;

/// <summary>
/// DisplayKit 显示扩展仓内模块：独立承载 DisplayKitService 与 DisplayKitPolicy，
/// 挂载 /control/admin/display 控制端点与回合/玩家生命周期钩子。
/// </summary>
public sealed class DisplayKitModule : SLDataApiModuleBase, IDisplayKitModule
{
    public const string ModuleId = "sldataapi.module.displaykit";

    public override string Id => ModuleId;
    public override string Name => "SLDataAPI DisplayKit Module";

    public bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result)
    {
        if (string.Equals(path, "/control/admin/display", StringComparison.OrdinalIgnoreCase))
        {
            result = DisplayKitControlHandler.HandleDisplayAction(body, actor);
            return true;
        }
        result = default;
        return false;
    }

    public object? GetCompactStatus()
    {
        return DisplayKitService.GetCompactStatus();
    }

    public void OnWaitingForPlayers()
    {
        DisplayKitService.ClearRoundScoped();
    }

    public void OnPlayerLeft(Player player)
    {
        if (player != null)
            DisplayKitService.OnPlayerLeft(player);
    }

    public override void Shutdown()
    {
        DisplayKitService.Shutdown();
    }
}
