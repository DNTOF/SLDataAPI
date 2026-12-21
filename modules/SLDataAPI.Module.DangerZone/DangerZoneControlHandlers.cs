// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using SLDataAPI.Data;
using SLDataAPI.Integrations;
using SLDataAPI.Modules;
using SLDataAPI.Services;
using Server = LabApi.Features.Wrappers.Server;

namespace SLDataAPI.Module.DangerZone;

internal static class DangerZoneControlHandlers
{
    public static (int, string) DangerFilesAction(string body, string kind)
    {
        JObject req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
        }
        catch
        {
            return (400, ControlController.FormatJson(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeBadRequest));
        }

        var cfg = Plugin.Instance?.Config;
        DangerLimits limits = cfg != null
            ? new DangerLimits(cfg.DangerMaxWholeFileBytes, cfg.DangerMaxChunkBytes, cfg.DangerMaxBodyBytes)
            : DangerLimits.Default;

        DangerFileResult res;
        switch (kind)
        {
            case "list":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                res = DangerFileService.List(p);
                break;
            }

            case "stat":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                res = DangerFileService.Stat(p);
                break;
            }

            case "read":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                res = DangerFileService.Read(p, limits);
                break;
            }

            case "read_chunk":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                if (!TryReadOptionalInt64(req, "offset", 0L, out long offset) ||
                    !TryReadOptionalNullableInt32(req, "length", out int? length))
                {
                    return (400, ControlController.FormatJson(false, Localization.T("offset 或 length 参数格式非法", "Invalid offset or length parameter"),
                        code: Localization.CodeBadRequest));
                }
                res = DangerFileService.ReadChunk(p, offset, length, limits);
                break;
            }

            case "write":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                if (!TryReadOptionalBool(req, "overwrite", false, out bool overwrite))
                    return InvalidParam("overwrite");
                if (!TryReadOptionalString(req, "data_base64", out string? dataB64))
                    return InvalidParam("data_base64");
                res = DangerFileService.Write(p, dataB64, overwrite, limits);
                break;
            }

            case "write_chunk":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                if (!TryReadOptionalInt64(req, "offset", 0L, out long offset))
                {
                    return (400, ControlController.FormatJson(false, Localization.T("offset 参数格式非法", "Invalid offset parameter"),
                        code: Localization.CodeBadRequest));
                }
                if (!TryReadOptionalBool(req, "truncate", false, out bool truncate))
                    return InvalidParam("truncate");
                if (!TryReadOptionalString(req, "data_base64", out string? dataB64))
                    return InvalidParam("data_base64");

                bool hasUploadId = req["upload_id"] != null && req["upload_id"]!.Type != JTokenType.Null;
                bool hasUploadOnlyField =
                    (req["final"] != null && req["final"]!.Type != JTokenType.Null) ||
                    (req["sha256"] != null && req["sha256"]!.Type != JTokenType.Null);
                if (!hasUploadId && hasUploadOnlyField)
                {
                    return (400, ControlController.FormatJson(false, Localization.T(
                        "final / sha256 仅能与 upload_id 一起使用",
                        "final / sha256 can only be used together with upload_id"),
                        code: Localization.CodeBadRequest));
                }

                if (hasUploadId)
                {
                    if (!TryReadOptionalString(req, "upload_id", out string? uploadId))
                        return InvalidParam("upload_id");
                    if (!TryReadOptionalString(req, "sha256", out string? sha256))
                        return InvalidParam("sha256");
                    if (!TryReadOptionalBool(req, "final", false, out bool finalChunk) ||
                        !TryReadOptionalBool(req, "overwrite", false, out bool overwriteOnCommit))
                    {
                        return (400, ControlController.FormatJson(false, Localization.T("final 或 overwrite 参数格式非法", "Invalid final or overwrite parameter"),
                            code: Localization.CodeBadRequest));
                    }
                    res = DangerFileService.WriteChunkUpload(
                        p,
                        uploadId,
                        offset,
                        dataB64,
                        finalChunk,
                        sha256,
                        overwriteOnCommit,
                        limits);
                    break;
                }

                res = DangerFileService.WriteChunk(p, offset, dataB64, truncate, limits);
                break;
            }

            case "upload_status":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                if (!TryReadOptionalString(req, "upload_id", out string? uploadId))
                    return InvalidParam("upload_id");
                res = DangerFileService.UploadStatus(p, uploadId);
                break;
            }

            case "upload_abort":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                if (!TryReadOptionalString(req, "upload_id", out string? uploadId))
                    return InvalidParam("upload_id");
                res = DangerFileService.UploadAbort(p, uploadId);
                break;
            }

            case "delete":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                if (!TryReadOptionalBool(req, "recursive", false, out bool recursive))
                    return InvalidParam("recursive");
                res = DangerFileService.Delete(p, recursive);
                break;
            }

            case "mkdir":
            {
                if (!TryReadOptionalString(req, "path", out string? p))
                    return InvalidParam("path");
                res = DangerFileService.Mkdir(p);
                break;
            }

            case "move":
            {
                if (!TryReadOptionalString(req, "from", out string? fromPath))
                    return InvalidParam("from");
                if (!TryReadOptionalString(req, "to", out string? toPath))
                    return InvalidParam("to");
                if (!TryReadOptionalBool(req, "overwrite", false, out bool overwrite))
                    return InvalidParam("overwrite");
                res = DangerFileService.Move(fromPath, toPath, overwrite);
                break;
            }

            default:
                return (400, ControlController.FormatJson(false, Localization.T("未知文件操作", "Unknown file operation"), code: Localization.CodeBadRequest));
        }

        return (res.Status, ControlController.FormatJson(res.Success, res.Message, res.Data!, code: res.Code));
    }

    private static (int, string) InvalidParam(string fieldName) =>
        (400, ControlController.FormatJson(false,
            Localization.F("{0} 参数格式非法", "Invalid {0} parameter", fieldName),
            code: Localization.CodeBadRequest));

    private static bool TryReadOptionalString(JObject obj, string key, out string? value)
    {
        value = null;
        JToken? tok = obj[key];
        if (tok == null || tok.Type == JTokenType.Null)
            return true;
        if (tok.Type != JTokenType.String)
            return false;
        value = tok.Value<string>();
        return true;
    }

    private static bool TryReadOptionalBool(JObject obj, string key, bool defaultValue, out bool value)
    {
        value = defaultValue;
        JToken? tok = obj[key];
        if (tok == null || tok.Type == JTokenType.Null)
            return true;
        if (tok.Type != JTokenType.Boolean)
            return false;
        value = tok.Value<bool>();
        return true;
    }

    private static bool TryReadOptionalInt64(JObject obj, string key, long defaultValue, out long value)
    {
        value = defaultValue;
        JToken? tok = obj[key];
        if (tok == null || tok.Type == JTokenType.Null)
            return true;
        if (tok.Type != JTokenType.Integer)
            return false;
        try
        {
            value = tok.Value<long>();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadOptionalNullableInt32(JObject obj, string key, out int? value)
    {
        value = null;
        JToken? tok = obj[key];
        if (tok == null || tok.Type == JTokenType.Null)
            return true;
        if (tok.Type != JTokenType.Integer)
            return false;
        try
        {
            value = tok.Value<int>();
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------
    // /control/danger/status 与 /control/whoami —— 任意已鉴权 Key 可调用的探测端点（不写审计）
    // ------------------------------------------------------------------
    public static (int, string) DangerStatusAction(string? actor, bool isTls)
    {
        var cfg = Plugin.Instance?.Config;
        bool master = cfg?.DangerZoneEnabled == true;
        bool isRoot = false;
        if (!string.IsNullOrEmpty(actor) && ApiKeyService.TryGetTemplate(actor, out string tmpl))
            isRoot = RootKeyPolicy.IsRootTemplate(tmpl);

        DangerLimits limits = cfg != null
            ? new DangerLimits(cfg.DangerMaxWholeFileBytes, cfg.DangerMaxChunkBytes, cfg.DangerMaxBodyBytes, cfg.DangerRecordingChunkBytes, cfg.DangerPluginMaxBytes)
            : DangerLimits.Default;

        return (200, ControlController.FormatJson(true, "ok", new
        {
            enabled = master,
            files_enabled = master && cfg?.DangerFilesEnabled == true,
            terminal_enabled = master && cfg?.DangerTerminalEnabled == true,
            recordings_enabled = master && cfg?.DangerRecordingsEnabled == true,
            plugins_enabled = master && cfg?.DangerPluginsEnabled == true,
            replays_enabled = master && cfg?.DangerReplaysEnabled == true,
            replay_recording_enabled = cfg?.RoundReplay == true,
            native_tls = isTls,
            root_key_exists = ApiKeyService.RootKeyExists,
            caller_is_root = isRoot,
            limits = new
            {
                whole_file_bytes = limits.MaxWholeFileBytes,
                chunk_bytes = limits.MaxChunkBytes,
                body_bytes = limits.MaxBodyBytes,
                recording_chunk_bytes = limits.RecordingChunkBytes,
                plugin_max_bytes = limits.PluginMaxBytes,
                replay_chunk_bytes = limits.RecordingChunkBytes,
                replay_max_frame_bytes = SLDataApiModuleHost.Replay?.ClampMaxFrameBytes(cfg?.ReplayMaxFrameBytes ?? 262144) ?? (cfg?.ReplayMaxFrameBytes ?? 262144),
                replay_max_frames = 600,
            },
        }));
    }


    public static (int, string) DangerPluginsAction(string body, string kind, string? actor, string? remoteAddress)
    {
        JObject req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
        }
        catch
        {
            return (400, ControlController.FormatJson(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeBadRequest));
        }

        if (kind == "restart")
        {
            string? confirm = req["confirm"]?.Type == JTokenType.String ? req["confirm"]!.Value<string>() : null;
            if (!PluginInspector.IsRestartConfirmed(confirm))
            {
                return (400, ControlController.FormatJson(false,
                    PluginInspector.RestartConfirmationRequiredMessage(),
                    new { code = Localization.CodeRestartConfirmationRequired },
                    code: Localization.CodeRestartConfirmationRequired));
            }

            SchedulePluginServerRestart("manual", PluginInspector.RestartDelaySeconds, actor, remoteAddress);
            return (200, ControlController.FormatJson(true,
                Localization.F("已计划在 {0} 秒后重启服务器", "Server restart scheduled in {0} seconds", PluginInspector.RestartDelaySeconds),
                new
                {
                    restart_scheduled = true,
                    restart_in_seconds = PluginInspector.RestartDelaySeconds,
                }));
        }

        var cfg = Plugin.Instance?.Config;
        DangerLimits limits = cfg != null
            ? new DangerLimits(cfg.DangerMaxWholeFileBytes, cfg.DangerMaxChunkBytes, cfg.DangerMaxBodyBytes, cfg.DangerRecordingChunkBytes, cfg.DangerPluginMaxBytes)
            : DangerLimits.Default;
        string stagingDir = PluginInspector.ResolveStagingDir(ApiKeyService.ConfigDirectory);

        PluginOperationResult res;
        switch (kind)
        {
            case "upload_chunk":
            {
                long offset;
                bool finalChunk;
                try
                {
                    offset = req["offset"] != null && req["offset"]!.Type != JTokenType.Null
                        ? req["offset"]!.Value<long>()
                        : 0L;
                    finalChunk = req["final"]?.Value<bool?>() ?? false;
                }
                catch
                {
                    return (400, ControlController.FormatJson(false, Localization.T("offset 或 final 参数格式非法", "Invalid offset or final parameter"),
                        code: Localization.CodeBadRequest));
                }

                string? dataB64 = req["data_base64"]?.Type == JTokenType.String
                    ? req["data_base64"]!.Value<string>()
                    : null;

                res = PluginInspector.UploadChunk(
                    stagingDir,
                    req["upload_id"]?.ToString(),
                    offset,
                    dataB64,
                    finalChunk,
                    req["sha256"]?.ToString(),
                    limits);
                break;
            }

            case "upload_status":
                res = PluginInspector.UploadStatus(stagingDir, req["upload_id"]?.ToString());
                break;

            case "upload_abort":
                res = PluginInspector.UploadAbort(stagingDir, req["upload_id"]?.ToString());
                break;

            case "inspect":
            {
                string? selfPath = Plugin.Instance?.FilePath;
                string? labApiDir = string.IsNullOrWhiteSpace(selfPath) ? null : Path.GetDirectoryName(selfPath);
                string? exiledDir = ExiledInterop.GetPluginsDirectory();
                res = PluginInspector.InspectStaged(
                    stagingDir,
                    req["upload_id"]?.ToString(),
                    req["target"]?.ToString(),
                    labApiDir,
                    exiledDir,
                    selfPath);
                break;
            }

            case "install":
            {
                bool overwrite;
                bool restart;
                try
                {
                    overwrite = req["overwrite"]?.Value<bool?>() ?? false;
                    restart = req["restart"]?.Value<bool?>() ?? false;
                }
                catch
                {
                    return (400, ControlController.FormatJson(false, Localization.T("overwrite 或 restart 参数格式非法", "Invalid overwrite or restart parameter"),
                        code: Localization.CodeBadRequest));
                }

                string? confirm = req["confirm"]?.Type == JTokenType.String ? req["confirm"]!.Value<string>() : null;
                string? expectedSha256 = req["expected_sha256"]?.Type == JTokenType.String
                    ? req["expected_sha256"]!.Value<string>()
                    : null;

                string? selfPath = Plugin.Instance?.FilePath;
                string? labApiDir = string.IsNullOrWhiteSpace(selfPath) ? null : Path.GetDirectoryName(selfPath);
                string? exiledDir = ExiledInterop.GetPluginsDirectory();

                res = PluginInspector.InstallStaged(
                    stagingDir,
                    req["upload_id"]?.ToString(),
                    req["target"]?.ToString(),
                    overwrite,
                    expectedSha256,
                    restart,
                    confirm,
                    labApiDir,
                    exiledDir,
                    selfPath);

                if (res.Success && res.Install != null)
                {
                    DangerAuditService.Record(
                        keyId: actor,
                        ip: remoteAddress,
                        endpoint: PluginInspector.AuditEndpointInstall,
                        body: PluginInspector.BuildInstallAuditBody(res.Install),
                        success: true,
                        status: 200,
                        message: res.Message);

                    Log.Warn($"[SLDataAPI][DangerPlugins] 已安装插件 {res.Install.Name} v{res.Install.Version} -> {res.Install.TargetPath} (sha256={res.Install.Sha256}, replaced={res.Install.Replaced}, by={TerminalRedactor.SanitizeKeyId(actor)})。");

                    if (res.Install.RestartScheduled)
                    {
                        SchedulePluginServerRestart(
                            "plugin_install",
                            PluginInspector.RestartDelaySeconds,
                            actor,
                            remoteAddress,
                            res.Install.UploadId,
                            res.Install.Name);
                    }
                }
                break;
            }

            default:
                return (404, ControlController.FormatJson(false, Localization.NotFound, code: Localization.CodeNotFound));
        }

        return (res.Status, ControlController.FormatJson(res.Success, res.Message, res.Data!, code: res.Code));
    }

    private static void SchedulePluginServerRestart(
        string reason,
        int delaySeconds,
        string? actor,
        string? remoteAddress,
        string? uploadId = null,
        string? pluginName = null)
    {
        string byKeyId = TerminalRedactor.SanitizeKeyId(actor);
        try
        {
            WsControlService.BroadcastServerRestartScheduled(
                PluginInspector.BuildRestartScheduledEventData(reason, delaySeconds, byKeyId));
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI][DangerPlugins] 广播 server.restart_scheduled 异常（忽略）: {ex.Message}");
        }

        Log.Warn($"[SLDataAPI][DangerPlugins] 已由 {byKeyId} 计划在 {delaySeconds} 秒后重启服务器（原因: {reason}）。");

        DangerAuditService.Record(
            keyId: actor,
            ip: remoteAddress,
            endpoint: PluginInspector.AuditEndpointRestart,
            body: PluginInspector.BuildRestartAuditBody(reason, delaySeconds, byKeyId, uploadId, pluginName),
            success: true,
            status: 200,
            message: Localization.F("已计划在 {0} 秒后重启服务器", "Server restart scheduled in {0} seconds", delaySeconds));

        Action triggerRestart = () =>
        {
            try
            {
                Log.Warn($"[SLDataAPI][DangerPlugins] 正在执行计划的服务器重启（原因: {reason}，触发者: {byKeyId}）...");
                Server.Restart();
            }
            catch (Exception ex)
            {
                Log.Error($"[SLDataAPI][DangerPlugins] 执行计划的服务器重启失败: {ex}");
            }
        };

        try
        {
            MEC.Timing.CallDelayed((float)delaySeconds, triggerRestart);
        }
        catch
        {
            System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(delaySeconds)).ContinueWith(_ =>
            {
                MainThreadExecutor.RunOnMainThread(triggerRestart, out var err);
                if (err != null)
                    Log.Error($"[SLDataAPI][DangerPlugins] 派发主线程重启失败: {err}");
            });
        }
    }

    // ------------------------------------------------------------------
    // /control/danger/audit/{query|export} —— 危险区全量合并审计检索与导出（仅 root + 原生 TLS）
    // ------------------------------------------------------------------
    public static (int, string) DangerAuditQueryAction(string body)
    {
        if (!DangerAuditQuery.TryParseQueryFilter(body, out var filter, out string parseErr))
            return (400, ControlController.FormatJson(false, parseErr, code: Localization.CodeBadRequest));

        var items = DangerAuditQuery.LoadFromFiles(
            ControlLogService.FilePath,
            TerminalService.CurrentSettings.AuditLogPath,
            DangerAuditService.FilePath);

        if (!DangerAuditQuery.TryExecuteQuery(items, filter, out var page, out string queryErr) || page == null)
            return (400, ControlController.FormatJson(false, queryErr, code: Localization.CodeBadRequest));

        return (200, ControlController.FormatJson(true, "ok", page.ToDataJObject()));
    }

    public static (int, string) DangerAuditExportAction()
    {
        var items = DangerAuditQuery.LoadFromFiles(
            ControlLogService.FilePath,
            TerminalService.CurrentSettings.AuditLogPath,
            DangerAuditService.FilePath);

        var exported = DangerAuditQuery.ExecuteExport(items, DateTime.UtcNow);
        return (200, ControlController.FormatJson(true, "ok", exported.ToDataJObject()));
    }

    // ------------------------------------------------------------------
    // /control/danger/terminal/exec —— 危险区远程系统命令单次执行（仅 root + 原生 TLS）
    // ------------------------------------------------------------------
    public static (int, string) TerminalExecAction(string body, string? actor, string? remoteAddress)
    {
        var cfg = Plugin.Instance?.Config;
        TerminalSettings settings = cfg != null ? TerminalService.BuildSettings(cfg) : TerminalService.CurrentSettings;
        if (!settings.Enabled)
        {
            return (404, ControlController.FormatJson(false, Localization.DangerTerminalDisabled,
                new { code = Localization.CodeDangerTerminalDisabled },
                code: Localization.CodeDangerTerminalDisabled));
        }

        TerminalExecRequest? req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? null : JsonConvert.DeserializeObject<TerminalExecRequest>(body);
        }
        catch
        {
            return (400, ControlController.FormatJson(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeInvalidArgument));
        }

        if (req == null || string.IsNullOrWhiteSpace(req.command))
            return (400, ControlController.FormatJson(false, Localization.T("缺少 command 字段", "Missing command field"),
                code: Localization.CodeInvalidArgument));

        int? requestedTimeout = req.timeout_seconds ?? req.timeout;
        if (!TerminalPolicy.TryResolveExecTimeout(requestedTimeout, settings.ExecTimeoutSeconds,
                out int effectiveTimeout, out string timeoutErr))
        {
            return (400, ControlController.FormatJson(false, timeoutErr, code: Localization.CodeInvalidArgument));
        }

        bool ran = TerminalRunner.TryExecute(
            settings,
            req.command,
            effectiveTimeout,
            out TerminalExecResult? result,
            out string runErr,
            out string runErrCode);

        if (!ran || result == null)
        {
            if (!TerminalAuditLogger.TryAppendToFile(settings.AuditLogPath, new TerminalAuditEntry
                {
                    Utc = DateTime.UtcNow,
                    Event = TerminalAuditLogger.EventExec,
                    KeyId = actor ?? "",
                    RemoteAddress = remoteAddress ?? "unknown",
                    SessionId = null,
                    Command = req.command,
                    ExitCode = null,
                    DurationMs = 0,
                    TimedOut = false,
                    Truncated = false,
                    Reason = TerminalPolicy.AuditReasonForFailure(runErrCode),
                }, out string? failAuditErr) && !string.IsNullOrEmpty(failAuditErr))
            {
                Log.Warn($"[SLDataAPI][Terminal] 写入终端审计日志失败: {failAuditErr}");
            }

            if (runErrCode == Localization.CodeTooManyRequests)
            {
                return (429, ControlController.FormatJson(false, runErr,
                    new { code = Localization.CodeTooManyRequests, max_sessions = settings.MaxSessions },
                    code: Localization.CodeTooManyRequests));
            }

            if (runErrCode == Localization.CodeDangerZoneDisabled)
            {
                return (404, ControlController.FormatJson(false, runErr,
                    new { code = Localization.CodeDangerZoneDisabled },
                    code: Localization.CodeDangerZoneDisabled));
            }

            int failStatus = runErrCode == Localization.CodeInvalidArgument ? 400 : 500;
            return (failStatus, ControlController.FormatJson(false, runErr, code: runErrCode));
        }

        if (!TerminalAuditLogger.TryAppendToFile(settings.AuditLogPath, new TerminalAuditEntry
            {
                Utc = DateTime.UtcNow,
                Event = TerminalAuditLogger.EventExec,
                KeyId = actor ?? "",
                RemoteAddress = remoteAddress ?? "unknown",
                SessionId = null,
                Command = req.command,
                ExitCode = result.ExitCode,
                DurationMs = result.DurationMs,
                TimedOut = result.TimedOut,
                Truncated = result.Truncated,
            }, out string? auditErr) && !string.IsNullOrEmpty(auditErr))
        {
            Log.Warn($"[SLDataAPI][Terminal] 写入终端审计日志失败: {auditErr}");
        }

        return (200, ControlController.FormatJson(true, "ok", new
        {
            stdout = result.Stdout,
            stderr = result.Stderr,
            exit_code = result.ExitCode,
            timed_out = result.TimedOut,
            truncated = result.Truncated,
            duration_ms = result.DurationMs,
        }));
    }

    // ------------------------------------------------------------------
    // adapted_plugin_actions：POST /control/adapted/<plugin_id>/<action>
    // 鉴权 / ACL 已在传输层完成（HttpServer / WsControlService：API Key + EndpointAcl，默认拒绝）；
    // 一律按写操作计（IsWriteOperation 默认 true），经 Handle 统一写入 control_log。
    // 处理器在主线程执行（MainThreadExecutor，超时 3s）。
    // ------------------------------------------------------------------
    internal const string AdaptedActionPrefix = "/control/adapted/";
}

/// <summary>POST /control/danger/terminal/exec —— 危险区远程单次系统命令执行请求。</summary>
internal sealed class TerminalExecRequest
{
    public string command { get; set; } = "";
    public int? timeout_seconds { get; set; }
    public int? timeout { get; set; }
}
