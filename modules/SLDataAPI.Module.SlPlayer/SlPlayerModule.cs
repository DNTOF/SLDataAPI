// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Modules;

namespace SLDataAPI.Module.SlPlayer;

/// <summary>
/// SLPlayer 音乐控制仓内模块：独立承载 SlPlayerController 与 /control/plugins/slplayer 控制端点。
/// </summary>
public sealed class SlPlayerModule : SLDataApiModuleBase, ISlPlayerModule
{
    public const string ModuleId = "sldataapi.module.slplayer";

    public override string Id => ModuleId;
    public override string Name => "SLDataAPI SlPlayer Module";

    public bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result)
    {
        if (string.Equals(path, "/control/plugins/slplayer", System.StringComparison.OrdinalIgnoreCase))
        {
            result = SlPlayerControlHandlers.SlPlayerAction(body);
            return true;
        }

        result = default;
        return false;
    }
}
