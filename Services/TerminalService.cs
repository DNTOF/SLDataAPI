// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;

namespace SLDataAPI.Services;

/// <summary>
/// 远程终端运行时服务：管理生效配置快照、审计日志初始化与停用清理。
/// </summary>
public static class TerminalService
{
    private static volatile string _configDir = "";
    private static volatile TerminalSettings _settings = new TerminalSettings(
        enabled: false,
        shell: "",
        workingDirectory: "",
        execTimeoutSeconds: TerminalSettings.DefaultExecTimeoutSeconds,
        idleTimeoutSeconds: TerminalSettings.DefaultIdleTimeoutSeconds,
        maxSessionSeconds: TerminalSettings.DefaultMaxSessionSeconds,
        maxSessions: TerminalSettings.DefaultMaxSessions,
        maxOutputBytes: TerminalSettings.DefaultMaxOutputBytes,
        auditLog: "");

    public static TerminalSettings CurrentSettings => _settings;

    public static TerminalSettings BuildSettings(Config? config, string? configDir = null)
    {
        string dir = string.IsNullOrWhiteSpace(configDir) ? _configDir : configDir!;
        if (config == null)
        {
            return new TerminalSettings(
                enabled: false,
                shell: "",
                workingDirectory: "",
                execTimeoutSeconds: TerminalSettings.DefaultExecTimeoutSeconds,
                idleTimeoutSeconds: TerminalSettings.DefaultIdleTimeoutSeconds,
                maxSessionSeconds: TerminalSettings.DefaultMaxSessionSeconds,
                maxSessions: TerminalSettings.DefaultMaxSessions,
                maxOutputBytes: TerminalSettings.DefaultMaxOutputBytes,
                auditLog: "",
                defaultConfigDir: dir);
        }

        return new TerminalSettings(
            enabled: config.DangerZoneEnabled && config.DangerTerminalEnabled,
            shell: config.TerminalShell,
            workingDirectory: config.TerminalWorkingDirectory,
            execTimeoutSeconds: config.TerminalExecTimeoutSeconds,
            idleTimeoutSeconds: config.TerminalIdleTimeoutSeconds,
            maxSessionSeconds: config.TerminalMaxSessionSeconds,
            maxSessions: config.TerminalMaxSessions,
            maxOutputBytes: config.TerminalMaxOutputBytes,
            auditLog: config.TerminalAuditLog,
            defaultConfigDir: dir);
    }

    public static void Init(Config config, string configDir)
    {
        _configDir = configDir ?? "";
        var settings = BuildSettings(config, _configDir);
        _settings = settings;

        if (settings.Enabled)
        {
            TerminalAuditLogger.Configure(settings.AuditLogPath);
            Log.Warn(
                "[SLDataAPI] 高危功能已启用：危险区终端（danger_zone_enabled: true 且 danger_terminal_enabled: true）！" +
                "持有 root API Key 且通过 SLDataAPI 原生 TLS 连接的客户端可访问无沙箱全文件系统、全量审计与无限制远程终端（以服务器进程当前权限运行）。" +
                $"终端并发上限(exec+WS)={settings.MaxSessions}，单次超时={settings.ExecTimeoutSeconds}s，" +
                $"空闲超时={settings.IdleTimeoutSeconds}s，最长会话={settings.MaxSessionSeconds}s，" +
                $"输出上限={settings.MaxOutputBytes}B，审计文件={settings.AuditLogPath}。" +
                "非必要请保持关闭，妥善保管 root Key 与自签证书私钥！");
        }
        else
        {
            TerminalAuditLogger.Configure("");
        }
    }

    public static void Shutdown()
    {
        _settings = BuildSettings(null, _configDir);
        TerminalRunner.KillAllActiveExecs();
        TerminalAuditLogger.Configure("");
    }
}
