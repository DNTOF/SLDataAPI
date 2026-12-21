// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SLDataAPI.Modules;
using System.Threading.Tasks;
using SLDataAPI.Control;

namespace SLDataAPI.Services;

/// <summary>
/// 日志空间使用周期监控服务：每 60 秒在后台线程枚举五个日志分类的磁盘占用，
/// 状态变化时向所有已鉴权且有权读取 <c>/control/logs/status</c> 的 <c>/ws/control</c> 会话推送 <c>logs.size_warning</c> 事件。
/// </summary>
public static class LogUsageService
{
    private const int ScanIntervalMs = 60_000;

    private static readonly object Gate = new object();
    private static readonly object ScanLock = new object();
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

    /// <summary>状态跃迁（如危险区审计写失败或恢复）时在线程池异步触发立即扫描与 WS 广播，绝不阻塞调用方。</summary>
    public static void NotifyStateChange()
    {
        try
        {
            Task.Run(() =>
            {
                try
                {
                    ScanNow(broadcastIfChanged: true);
                }
                catch (Exception ex)
                {
                    Log.Debug($"[SLDataAPI] 状态变更触发 logs.size_warning 扫描异常（忽略）: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] 派发 logs.size_warning 异步扫描异常（忽略）: {ex.Message}");
        }
    }

    /// <summary>立即扫描五个日志分类并评估阈值；状态变化时可推送 WS 事件。</summary>
    public static LogUsageStatusReport ScanNow(bool broadcastIfChanged = true)
    {
        LogUsageStatusReport report;
        bool shouldBroadcast;
        lock (ScanLock)
        {
            report = EvaluateCurrent();
            _latest = report;
            shouldBroadcast = Tracker.Update(report) && broadcastIfChanged;
        }

        if (shouldBroadcast)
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
            // 仅在危险区审计处于写失败激活态时执行 0 字节可写性恢复探测
            SLDataApiModuleHost.DangerZone?.TryProbeAuditRecoveryIfActive();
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
            cfg = Plugin.Instance?.Config ?? _config; // 实时配置优先（热重载后阈值立即生效）
            cfgDir = _configDir;
        }

        var limits = cfg != null
            ? new LogUsageLimits(cfg.LogWarnTotalBytes, cfg.LogWarnFileBytes, cfg.LogWarnFileCount)
            : LogUsageLimits.Default;

        string controlAuditPath = ControlLogService.FilePath;
        if (string.IsNullOrWhiteSpace(controlAuditPath) && !string.IsNullOrWhiteSpace(cfgDir))
            controlAuditPath = Path.Combine(cfgDir, "control_log.json");

        string terminalAuditPath = SLDataApiModuleHost.DangerZone?.GetTerminalAuditLogPath(cfg, cfgDir) ?? "";
        string dangerAuditPath = SLDataApiModuleHost.DangerZone?.GetDangerAuditLogPath(cfg, cfgDir) ?? "";

        var controlFiles = new List<string>();
        if (!string.IsNullOrWhiteSpace(controlAuditPath))
            controlFiles.Add(controlAuditPath);

        var terminalFiles = new List<string>();
        if (!string.IsNullOrWhiteSpace(terminalAuditPath))
            terminalFiles.Add(terminalAuditPath);

        var dangerFiles = new List<string>();
        if (!string.IsNullOrWhiteSpace(dangerAuditPath))
            dangerFiles.Add(dangerAuditPath);

        var controlMeasurement = LogUsagePolicy.MeasureFiles(LogUsagePolicy.CategoryControlAudit, controlFiles);
        var terminalMeasurement = LogUsagePolicy.MeasureFiles(LogUsagePolicy.CategoryTerminalAudit, terminalFiles);
        var dangerMeasurement = LogUsagePolicy.MeasureFiles(LogUsagePolicy.CategoryDangerAudit, dangerFiles);

        // sldataapi 自身日志文件（配置目录内排除 control_audit / terminal_audit / danger_audit 三类审计文件后的 .log 文件，避免重复计数）
        var sldataDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(cfgDir))
            sldataDirs.Add(cfgDir);
        var excludeAudit = new List<string>();
        excludeAudit.AddRange(controlFiles);
        excludeAudit.AddRange(terminalFiles);
        excludeAudit.AddRange(dangerFiles);

        var sldataMeasurement = LogUsagePolicy.MeasureDirectories(
            LogUsagePolicy.CategorySlDataApi,
            sldataDirs,
            excludeAudit,
            filePath => string.Equals(Path.GetExtension(filePath), ".log", StringComparison.OrdinalIgnoreCase) &&
                        !IsKnownAuditFileName(Path.GetFileName(filePath)));

        // server 日志：复用 ServerLogService 的目录清单（.log / .txt），排除全部受保护审计文件
        var serverDirs = ServerLogService.GetLogDirectories();
        var serverMeasurement = LogUsagePolicy.MeasureDirectories(
            LogUsagePolicy.CategoryServer,
            serverDirs,
            excludeAudit,
            filePath =>
            {
                if (AuditFileGuard.IsProtected(filePath))
                    return false;
                string ext = Path.GetExtension(filePath);
                return string.Equals(ext, ".log", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase);
            });

        var map = new Dictionary<string, LogCategoryMeasurement>(StringComparer.Ordinal)
        {
            [LogUsagePolicy.CategoryControlAudit] = controlMeasurement,
            [LogUsagePolicy.CategoryTerminalAudit] = terminalMeasurement,
            [LogUsagePolicy.CategoryDangerAudit] = dangerMeasurement,
            [LogUsagePolicy.CategorySlDataApi] = sldataMeasurement,
            [LogUsagePolicy.CategoryServer] = serverMeasurement,
        };

        return LogUsagePolicy.Evaluate(map, limits, SLDataApiModuleHost.DangerZone?.GetAuditHealthSnapshot() ?? DangerAuditHealthSnapshot.Healthy);
    }

    private static bool IsKnownAuditFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;
        string name = fileName!.Trim();
        if (name.Equals("control_log.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("terminal-audit.log", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("danger-audit.log", StringComparison.OrdinalIgnoreCase))
            return true;

        if (name.StartsWith("control_log", StringComparison.OrdinalIgnoreCase) &&
            (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (name.StartsWith("terminal-audit", StringComparison.OrdinalIgnoreCase) &&
            (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (name.StartsWith("danger-audit", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }
}
