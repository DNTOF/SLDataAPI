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
            defaultConfigDir: dir,
            encoding: config.TerminalEncoding);
    }

    /// <summary>
    /// 初始化 / 热重载终端设置。<paramref name="announce"/>=true（启动）时输出一条精简高危告警；
    /// 热重载只在"终端启用状态"变化时由调用方再次告警。详细限额与审计路径见启动横幅（developer_mode）。
    /// </summary>
    public static void Init(Config config, string configDir, bool announce = true)
    {
        _configDir = configDir ?? "";
        var settings = BuildSettings(config, _configDir);
        _settings = settings;

        if (settings.Enabled)
        {
            TerminalAuditLogger.Configure(settings.AuditLogPath);

            TerminalEncoding.Resolve(settings.EncodingSetting, TerminalPolicy.IsWindowsPlatform(), out _, out bool encodingValid);
            if (!encodingValid)
                Log.Warn($"[SLDataAPI] terminal_encoding 值无法识别或当前运行时不支持: \"{settings.EncodingSetting}\"，终端按 UTF-8 处理。");

            if (announce)
            {
                Log.Warn(Localization.T(
                    "[SLDataAPI] 高危功能：危险区终端已启用 —— root Key + 原生 TLS 可无沙箱访问文件系统并远程执行命令；非必要请关闭，并妥善保管 root Key 与证书私钥。",
                    "[SLDataAPI] High risk: danger-zone terminal is ON -- root key over native TLS can reach the whole filesystem and run commands remotely; keep it off unless needed and protect the root key and certificate private key."));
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
