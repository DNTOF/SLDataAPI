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
            enabled: config.TerminalEnabled,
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
                "[SLDataAPI] 高危功能已启用：远程系统终端（terminal_enabled: true）！" +
                "持有 admin API Key 的客户端将以当前服务器操作系统用户权限执行任意命令。" +
                $"并发上限(exec+WS)={settings.MaxSessions}，单次超时={settings.ExecTimeoutSeconds}s，" +
                $"空闲超时={settings.IdleTimeoutSeconds}s，最长会话={settings.MaxSessionSeconds}s，" +
                $"输出上限={settings.MaxOutputBytes}B，审计文件={settings.AuditLogPath}。" +
                "非必要请关闭，生产环境务必配合 tls_mode: required 与可信网络白名单！");

            // 硬编码策略：远程终端只允许在普通（非管理员 / 非 root）用户权限下使用，无配置覆盖
            if (TerminalRunner.IsHostProcessPrivileged())
            {
                Log.Warn(
                    "[SLDataAPI] 远程系统终端将拒绝所有请求：SLDataAPI 进程正以管理员/root 权限运行。" +
                    "远程终端硬性要求以普通用户权限运行（无配置覆盖），请改用专用的低权限操作系统账户运行游戏服务器。");
            }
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
