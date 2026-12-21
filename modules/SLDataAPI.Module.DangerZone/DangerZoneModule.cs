// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net.Sockets;
using SLDataAPI.Control;
using SLDataAPI.Modules;
using SLDataAPI.Services;

namespace SLDataAPI.Module.DangerZone;

/// <summary>
/// 危险区仓内模块（与 SLDataAPI Core 强绑定，复用 Core 的鉴权、root Key 与原生 TLS）：
/// 承载危险区文件读写、分块续传、远程终端（HTTP Exec + WS 交互式终端）、独立审计日志与插件热更新。
/// </summary>
public sealed class DangerZoneModule : SLDataApiModuleBase, IDangerZoneModule
{
    public const string ModuleId = "sldataapi.module.dangerzone";

    public override string Id => ModuleId;
    public override string Name => "SLDataAPI DangerZone Module";

    public override void Initialize(SLDataApiModuleContext context)
    {
        TerminalService.Init(context.Config, context.ConfigDirectory);
        DangerAuditService.Init(context.Config, context.ConfigDirectory);
        DangerUploadCleanupService.Init(context.Config, context.ConfigDirectory);
    }

    public override void OnConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir)
    {
        bool terminalWasOn = before.DangerZoneEnabled && before.DangerTerminalEnabled;
        TerminalService.Init(after, configDir, announce: !terminalWasOn);

        if (!after.ControlEnabled || !after.DangerZoneEnabled || !after.DangerTerminalEnabled)
        {
            WsTerminalService.DisconnectAll(TerminalPolicy.ReasonKeyInvalidated);
            TerminalRunner.KillAllActiveExecs();
        }

        if (appliedKeys.Contains("danger_zone_enabled") ||
            appliedKeys.Contains("danger_files_enabled") ||
            appliedKeys.Contains("danger_plugins_enabled") ||
            appliedKeys.Contains("danger_upload_part_max_age_hours"))
        {
            DangerUploadCleanupService.Init(after, configDir);
        }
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
            case "/control/files/list":
                result = FileManagementControlHandlers.FilesAction(body, "list");
                return true;
            case "/control/files/read":
                result = FileManagementControlHandlers.FilesAction(body, "read");
                return true;
            case "/control/files/write":
                result = FileManagementControlHandlers.FilesAction(body, "write");
                return true;
            case "/control/files/stat":
                result = FileManagementControlHandlers.FilesChunkAction(body, "stat", actor);
                return true;
            case "/control/files/read_chunk":
                result = FileManagementControlHandlers.FilesChunkAction(body, "read_chunk", actor);
                return true;
            case "/control/files/write_chunk":
                result = FileManagementControlHandlers.FilesChunkAction(body, "write_chunk", actor);
                return true;
            case "/control/danger/files/list":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "list");
                return true;
            case "/control/danger/files/stat":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "stat");
                return true;
            case "/control/danger/files/read":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "read");
                return true;
            case "/control/danger/files/read_chunk":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "read_chunk");
                return true;
            case "/control/danger/files/write":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "write");
                return true;
            case "/control/danger/files/write_chunk":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "write_chunk");
                return true;
            case "/control/danger/files/delete":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "delete");
                return true;
            case "/control/danger/files/mkdir":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "mkdir");
                return true;
            case "/control/danger/files/move":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "move");
                return true;
            case "/control/danger/files/upload_status":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "upload_status");
                return true;
            case "/control/danger/files/upload_abort":
                result = DangerZoneControlHandlers.DangerFilesAction(body, "upload_abort");
                return true;
            case DangerZoneGate.StatusPath:
                result = DangerZoneControlHandlers.DangerStatusAction(actor, isTls);
                return true;
            case "/control/danger/terminal/exec":
                result = DangerZoneControlHandlers.TerminalExecAction(body, actor, remoteAddress);
                return true;
            case "/control/danger/terminal/ws":
                result = (400, ControlController.FormatJson(false,
                    Localization.T("该端点仅支持 WebSocket GET 升级（请通过原生 TLS 连接 /control/danger/terminal/ws）", "This endpoint only supports WebSocket GET upgrade (connect to /control/danger/terminal/ws over native TLS)"),
                    code: Localization.CodeBadRequest));
                return true;
            case "/control/danger/audit/query":
                result = DangerZoneControlHandlers.DangerAuditQueryAction(body);
                return true;
            case "/control/danger/audit/export":
                result = DangerZoneControlHandlers.DangerAuditExportAction();
                return true;
            case "/control/danger/plugins/upload_chunk":
                result = DangerZoneControlHandlers.DangerPluginsAction(body, "upload_chunk", actor, remoteAddress);
                return true;
            case "/control/danger/plugins/upload_status":
                result = DangerZoneControlHandlers.DangerPluginsAction(body, "upload_status", actor, remoteAddress);
                return true;
            case "/control/danger/plugins/upload_abort":
                result = DangerZoneControlHandlers.DangerPluginsAction(body, "upload_abort", actor, remoteAddress);
                return true;
            case "/control/danger/plugins/inspect":
                result = DangerZoneControlHandlers.DangerPluginsAction(body, "inspect", actor, remoteAddress);
                return true;
            case "/control/danger/plugins/install":
                result = DangerZoneControlHandlers.DangerPluginsAction(body, "install", actor, remoteAddress);
                return true;
            case "/control/danger/plugins/restart":
                result = DangerZoneControlHandlers.DangerPluginsAction(body, "restart", actor, remoteAddress);
                return true;
            default:
                result = default;
                return false;
        }
    }

    public bool TryHandleHttpUpgrade(
        TcpClient client,
        Stream stream,
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        string remoteIp,
        Config config,
        bool isTls)
    {
        return WsTerminalService.TryHandle(client, stream, method, path, query, headers, remoteIp, config, isTls);
    }

    public DangerGateResult EvaluateGate(
        string path,
        Config? config,
        bool authenticated,
        bool isNativeTls,
        bool isRoot)
    {
        DangerZoneDecision decision = DangerZoneGate.EvaluateForPath(
            path,
            authenticated: authenticated,
            dangerZoneEnabled: config?.DangerZoneEnabled == true,
            filesEnabled: config?.DangerFilesEnabled == true,
            terminalEnabled: config?.DangerTerminalEnabled == true,
            recordingsEnabled: config?.DangerRecordingsEnabled == true,
            pluginsEnabled: config?.DangerPluginsEnabled == true,
            replaysEnabled: config?.DangerReplaysEnabled == true,
            isNativeTls: isNativeTls,
            isRoot: isRoot);
        return new DangerGateResult(decision.Allowed, decision.Status, decision.Code, decision.Message);
    }

    public bool IsLargeBodyDangerPath(string? path) => DangerLimits.IsLargeBodyDangerPath(path);

    public int ClampMaxBodyBytes(long configuredBytes) => DangerLimits.ClampBodyBytes(configuredBytes);

    public void DisconnectTerminalByIp(string? remoteIp, string reason)
    {
        WsTerminalService.DisconnectByIp(remoteIp, reason);
    }

    public void RecordAudit(string? actor, string? remoteIp, string path, string body, bool success, int status, string message)
    {
        DangerAuditService.Record(actor, remoteIp, path, body, success, status, message);
    }

    public void RecordGateDenial(DangerGateResult gate, string? actor, string? remoteIp, string path, string body)
    {
        var decision = new DangerZoneDecision(gate.Allowed, gate.Status, gate.Code, gate.Message);
        DangerAuditService.RecordGateDenial(decision, actor, remoteIp, path, body);
    }

    public void TryProbeAuditRecoveryIfActive()
    {
        DangerAuditService.TryProbeRecoveryIfActive();
    }

    public DangerAuditHealthSnapshot GetAuditHealthSnapshot()
    {
        return DangerAuditService.HealthSnapshot();
    }

    public string GetTerminalAuditLogPath(Config? config, string configDir)
    {
        string path = TerminalService.CurrentSettings.AuditLogPath;
        if (string.IsNullOrWhiteSpace(path))
            path = TerminalPolicy.ResolveAuditLogPath(config?.TerminalAuditLog, configDir);
        return path;
    }

    public string GetDangerAuditLogPath(Config? config, string configDir)
    {
        string path = DangerAuditService.FilePath;
        if (string.IsNullOrWhiteSpace(path))
            path = DangerAuditStore.ResolveLogPath(config?.DangerAuditLog, configDir);
        return path;
    }

    public string GetDangerUploadIndexPath(string configDir)
    {
        return DangerUploadIndex.ResolveIndexPath(configDir);
    }

    public string GetPluginStagingDir(string configDir)
    {
        return PluginInspector.ResolveStagingDir(configDir);
    }

    public DangerZoneBannerInfo GetBannerInfo(Config? config)
    {
        var term = TerminalService.CurrentSettings;
        return new DangerZoneBannerInfo
        {
            TerminalAuditPath = term.AuditLogPath,
            DangerAuditPath = DangerAuditService.FilePath,
            TerminalShell = term.Shell,
            TerminalEncoding = term.EncodingSetting,
            TerminalMaxSessions = term.MaxSessions,
            TerminalExecTimeoutSeconds = term.ExecTimeoutSeconds,
            TerminalIdleTimeoutSeconds = term.IdleTimeoutSeconds,
            TerminalMaxSessionSeconds = term.MaxSessionSeconds,
            TerminalMaxOutputBytes = term.MaxOutputBytes,
            DangerMaxWholeFileBytes = DangerLimits.ClampWholeFileBytes(config?.DangerMaxWholeFileBytes ?? 0),
            DangerMaxChunkBytes = DangerLimits.ClampChunkBytes(config?.DangerMaxChunkBytes ?? 0),
            DangerMaxBodyBytes = DangerLimits.ClampBodyBytes(config?.DangerMaxBodyBytes ?? 0),
            DangerPluginMaxBytes = DangerLimits.ClampPluginMaxBytes(config?.DangerPluginMaxBytes ?? 0),
            DangerRecordingChunkBytes = DangerLimits.ClampRecordingChunkBytes(config?.DangerRecordingChunkBytes ?? 0),
        };
    }

    public override void Shutdown()
    {
        WsTerminalService.ShutdownAll();
        TerminalService.Shutdown();
        DangerUploadCleanupService.Stop();
        DangerAuditService.Shutdown();
        FileManagementControlHandlers.ClearFileUploads();
    }
}
