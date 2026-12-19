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
        if (string.Equals(path, "/control/admin/display", StringComparison.Ordinal))
        {
#if SCPSL15
            result = DisplayKitControlHandler.HandleDisplayAction(body, actor);
#else
            result = (501, SLDataAPI.Control.ControlController.FormatJson(false, Localization.T("当前 SCP:SL 版本不支持 DisplayKit", "DisplayKit is not supported on this SCP:SL version"), code: Localization.CodeNotImplemented));
#endif
            return true;
        }
        result = default;
        return false;
    }

    public object? GetCompactStatus()
    {
#if SCPSL15
        return DisplayKitService.GetCompactStatus();
#else
        return null;
#endif
    }

    public void OnWaitingForPlayers()
    {
#if SCPSL15
        DisplayKitService.ClearRoundScoped();
#endif
    }

    public void OnPlayerLeft(Player player)
    {
#if SCPSL15
        if (player != null)
            DisplayKitService.OnPlayerLeft(player);
#endif
    }

    public override void Shutdown()
    {
#if SCPSL15
        DisplayKitService.Shutdown();
#endif
    }
}
