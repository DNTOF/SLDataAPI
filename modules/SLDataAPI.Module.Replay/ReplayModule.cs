// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using SLDataAPI.Control;
using SLDataAPI.Modules;
using SLDataAPI.Replay;
using SLDataAPI.Services;

namespace SLDataAPI.Module.Replay;

/// <summary>
/// 回合移动回放仓内模块：独立承载 ReplayRecorder / ReplayCatalog / ReplayFiles / ReplayFrameBuilder，
/// 接管 /control/danger/replays/* 控制端点与 /control/danger/replays/stream HTTP Range 流式端点。
/// </summary>
public sealed class ReplayModule : SLDataApiModuleBase, IReplayModule
{
    public const string ModuleId = "sldataapi.module.replay";

    public override string Id => ModuleId;
    public override string Name => "SLDataAPI Replay Module";

    public string EffectiveDir => ReplayRecorder.EffectiveDir;

    public int ClampMaxRounds(int maxRounds) => ReplayFiles.ClampMaxRounds(maxRounds);
    public long ClampMaxFrameBytes(long maxFrameBytes) => ReplayFiles.ClampMaxFrameBytes(maxFrameBytes);

    public override void Initialize(SLDataApiModuleContext context)
    {
        ReplayRecorder.Configure(
            context.Config.RoundReplay,
            context.Config.ReplayMaxRounds,
            context.Config.ReplayMaxFrameBytes);
    }

    public override void OnConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir)
    {
        ReplayRecorder.Configure(
            after.RoundReplay,
            after.ReplayMaxRounds,
            after.ReplayMaxFrameBytes);
    }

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
            case "/control/danger/replays/list":
                result = ReplayControlHandlers.DangerReplaysAction(body, "list");
                return true;
            case "/control/danger/replays/frames":
                result = ReplayControlHandlers.DangerReplaysAction(body, "frames");
                return true;
            case "/control/danger/replays/map":
                result = ReplayControlHandlers.DangerReplaysAction(body, "map");
                return true;
            case "/control/danger/replays/read_chunk":
                result = ReplayControlHandlers.DangerReplaysAction(body, "read_chunk");
                return true;
            case "/control/danger/replays/stream":
                result = (405, ControlController.FormatJson(false,
                    Localization.T("Method Not Allowed（该端点仅支持原生 TLS HTTP GET / HEAD 字节流）", "Method Not Allowed (this endpoint only supports native TLS HTTP GET / HEAD streaming)"),
                    code: Localization.CodeMethodNotAllowed));
                return true;
            default:
                result = default;
                return false;
        }
    }

    public bool TryHandleHttpStream(
        Stream stream,
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        string remoteIp,
        Config config,
        bool isTls)
    {
        return ReplayControlHandlers.TryHandleReplayStream(config, stream, method, path, query, headers, remoteIp, isTls);
    }

    public void OnWaitingForPlayers()
    {
        ReplayRecorder.EndRound();
    }

    public void OnRoundStarted()
    {
        ReplayRecorder.BeginRound();
    }

    public void OnRoundEnded()
    {
        ReplayRecorder.EndRound();
    }

    public override void Shutdown()
    {
        ReplayRecorder.EndRound(waitFinalize: true);
    }
}
