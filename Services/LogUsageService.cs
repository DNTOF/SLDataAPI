// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SLDataAPI.Control;

namespace SLDataAPI.Services;

/// <summary>
/// 日志空间使用周期监控服务：每 60 秒在后台线程枚举四个日志分类的磁盘占用，
/// 状态变化时向所有已鉴权且有权读取 <c>/control/logs/status</c> 的 <c>/ws/control</c> 会话推送 <c>logs.size_warning</c> 事件。
/// </summary>
public static class LogUsageService
{
    private const int ScanIntervalMs = 60_000;

    private static readonly object Gate = new object();
    private static readonly LogUsageTransitionTracker Tracker = new LogUsageTransitionTracker();

    private static Config? _config;
    private static string _configDir = "";
    private static Timer? _timer;
    private static volatile LogUsageStatusReport? _latest;
    private static int _scanning;

    public static void Init(Config config, string configDir)
    {
        Stop();
        lock (Gate)
        {
            _config = config;
            _configDir = configDir ?? "";
        }

        // 启动时同步建基线（避免无连接时无谓广播；WS 建连后会读 _latest）
        try
        {
            var initial = EvaluateCurrent();
            _latest = initial;
            Tracker.Seed(initial);
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] 日志占用初始扫描失败（忽略）: {ex.Message}");
        }

        lock (Gate)
        {
            _timer = new Timer(_ => BackgroundTick(), null, ScanIntervalMs, ScanIntervalMs);
        }
    }

    public static void Stop()
    {
        Timer? t;
        lock (Gate)
        {
            t = _timer;
            _timer = null;
        }
        try { t?.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>供 /ws/control 建连时读取最近一次扫描结果（若尚未扫描则立即执行一次）。</summary>
    public static LogUsageStatusReport? GetLatestOrScan()
    {
        var cur = _latest;
        if (cur != null)
            return cur;
        return ScanNow(broadcastIfChanged: false);
    }

    /// <summary>立即扫描四个日志分类并评估阈值；状态变化时可推送 WS 事件。</summary>
    public static LogUsageStatusReport ScanNow(bool broadcastIfChanged = true)
    {
        var report = EvaluateCurrent();
        _latest = report;

        if (Tracker.Update(report) && broadcastIfChanged)
        {
            try
            {
                WsControlService.BroadcastLogUsageWarning(report.ToDataJObject());
            }
            catch (Exception ex)
            {
                Log.Debug($"[SLDataAPI] 广播 logs.size_warning 异常（忽略）: {ex.Message}");
            }
        }

        return report;
    }

    private static void BackgroundTick()
    {
        if (Interlocked.CompareExchange(ref _scanning, 1, 0) != 0)
            return;
        try
        {
            ScanNow(broadcastIfChanged: true);
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] 日志占用后台扫描异常（忽略）: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _scanning, 0);
        }
    }

    private static LogUsageStatusReport EvaluateCurrent()
    {
        Config? cfg;
        string cfgDir;
        lock (Gate)
        {
            cfg = _config ?? Plugin.Instance?.Config;
            cfgDir = _configDir;
        }

        var limits = cfg != null
            ? new LogUsageLimits(cfg.LogWarnTotalBytes, cfg.LogWarnFileBytes, cfg.LogWarnFileCount)
            : LogUsageLimits.Default;

        string controlAuditPath = ControlLogService.FilePath;
        if (string.IsNullOrWhiteSpace(controlAuditPath) && !string.IsNullOrWhiteSpace(cfgDir))
            controlAuditPath = Path.Combine(cfgDir, "control_log.json");

        string terminalAuditPath = TerminalService.CurrentSettings.AuditLogPath;
        if (string.IsNullOrWhiteSpace(terminalAuditPath))
            terminalAuditPath = TerminalPolicy.ResolveAuditLogPath(cfg?.TerminalAuditLog, cfgDir);

        var controlFiles = new List<string>();
        if (!string.IsNullOrWhiteSpace(controlAuditPath))
            controlFiles.Add(controlAuditPath);

        var terminalFiles = new List<string>();
        if (!string.IsNullOrWhiteSpace(terminalAuditPath))
            terminalFiles.Add(terminalAuditPath);

        var controlMeasurement = LogUsagePolicy.MeasureFiles(LogUsagePolicy.CategoryControlAudit, controlFiles);
        var terminalMeasurement = LogUsagePolicy.MeasureFiles(LogUsagePolicy.CategoryTerminalAudit, terminalFiles);

        // sldataapi 自身日志文件（配置目录内除 control_audit / terminal_audit 以外的 .log 文件，无则为 0）
        var sldataDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(cfgDir))
            sldataDirs.Add(cfgDir);
        var excludeAudit = new List<string>();
        excludeAudit.AddRange(controlFiles);
        excludeAudit.AddRange(terminalFiles);

        var sldataMeasurement = LogUsagePolicy.MeasureDirectories(
            LogUsagePolicy.CategorySlDataApi,
            sldataDirs,
            excludeAudit,
            filePath => string.Equals(Path.GetExtension(filePath), ".log", StringComparison.OrdinalIgnoreCase));

        // server 日志：复用 ServerLogService 的目录清单（.log / .txt）
        var serverDirs = ServerLogService.GetLogDirectories();
        var serverMeasurement = LogUsagePolicy.MeasureDirectories(
            LogUsagePolicy.CategoryServer,
            serverDirs,
            excludeAudit,
            filePath =>
            {
                string ext = Path.GetExtension(filePath);
                return string.Equals(ext, ".log", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase);
            });

        var map = new Dictionary<string, LogCategoryMeasurement>(StringComparer.Ordinal)
        {
            [LogUsagePolicy.CategoryControlAudit] = controlMeasurement,
            [LogUsagePolicy.CategoryTerminalAudit] = terminalMeasurement,
            [LogUsagePolicy.CategorySlDataApi] = sldataMeasurement,
            [LogUsagePolicy.CategoryServer] = serverMeasurement,
        };

        return LogUsagePolicy.Evaluate(map, limits);
    }
}
