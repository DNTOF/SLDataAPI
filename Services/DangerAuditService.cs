// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Control;

namespace SLDataAPI.Services;

/// <summary>
/// 危险区专用审计运行时服务：包装纯逻辑 <see cref="DangerAuditStore"/>，在插件启用时初始化路径、保留上限与行数计数；
/// 任何写入失败仅记 Error 日志，绝不抛异常影响业务请求。
/// </summary>
public static class DangerAuditService
{
    private static readonly object StateLock = new object();

    private static volatile bool _enabled;
    private static volatile string _filePath = "";
    private static DangerAuditStore? _store;

    /// <summary>当前危险区审计日志落盘路径（供审计查询、出厂重置、日志占用监控与文件保护守卫使用）。</summary>
    public static string FilePath => _filePath;

    /// <summary>由 Plugin.Enable 调用：解析路径、钳制保留上限并扫描初始化内存行数计数。</summary>
    public static void Init(Config? config, string configDir)
    {
        string resolvedPath = DangerAuditStore.ResolveLogPath(config?.DangerAuditLog, configDir);
        int maxRecords = DangerAuditStore.ClampMaxRecords(config?.DangerAuditMaxRecords ?? DangerAuditStore.DefaultMaxRecords);
        var store = new DangerAuditStore(resolvedPath, maxRecords);
        store.Init();

        lock (StateLock)
        {
            _store = store;
            _filePath = store.FilePath;
            _enabled = true;
        }
    }

    /// <summary>由 Plugin.Disable 或出厂重置调用：停止后续写入（保留 FilePath 供收尾查询）。</summary>
    public static void Shutdown()
    {
        lock (StateLock)
        {
            _enabled = false;
            _store = null;
        }
    }

    /// <summary>记录一条危险区端点调用（含只读端点与失败调用）；写入失败只记 Error 日志，绝不中断请求。</summary>
    public static void Record(
        string? keyId,
        string? ip,
        string endpoint,
        string? body,
        bool success,
        int status,
        string? message)
    {
        DangerAuditStore? store;
        lock (StateLock)
        {
            if (!_enabled || _store == null)
                return;
            store = _store;
        }

        try
        {
            var entry = new DangerAuditEntry
            {
                Utc = DateTime.UtcNow,
                KeyId = keyId ?? "",
                Ip = ip ?? "",
                Endpoint = endpoint ?? "",
                Body = body ?? "",
                Success = success,
                Status = status,
                Message = message ?? "",
            };

            if (!store.TryAppend(entry, out string? error) && !string.IsNullOrEmpty(error))
            {
                Log.Error($"[SLDataAPI][DangerAudit] 写入危险区审计日志失败: {error}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI][DangerAudit] 写入危险区审计日志异常（已兜底）: {ex.Message}");
        }
    }

    /// <summary>
    /// 记录已鉴权的危险区门控 403 拒绝（<c>danger_zone_tls_required</c> / <c>danger_zone_root_required</c>）。
    /// 未鉴权 401 与 404 <c>danger_zone_disabled</c> 静默跳过，不落盘。
    /// </summary>
    public static void RecordGateDenial(
        DangerZoneDecision? gate,
        string? keyId,
        string? ip,
        string endpoint,
        string? body = "")
    {
        if (!DangerAuditStore.ShouldAuditGateDenial(gate))
            return;

        Record(
            keyId: keyId,
            ip: ip,
            endpoint: endpoint,
            body: body,
            success: false,
            status: gate!.Status,
            message: gate.Message);
    }
}
