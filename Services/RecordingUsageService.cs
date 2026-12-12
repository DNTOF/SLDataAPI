// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Threading;
using System.Threading.Tasks;
using SLDataAPI.Control;
using SLDataAPI.Voice;

namespace SLDataAPI.Services;

/// <summary>
/// 录音目录总大小告警运行时服务：
/// 在启动时、每局录音定稿后以及配置热重载时于后台线程递归扫描录音目录（VoiceRecords），
/// 状态跃迁时输出日志并向有权读取 <c>/control/logs/status</c> 的已连接 <c>/ws/control</c> 客户端推送
/// <c>recordings.size_warning</c> 事件。
/// </summary>
public static class RecordingUsageService
{
    private static readonly object StateLock = new object();
    private static readonly object ScanLock = new object();
    private static readonly RecordingUsageTracker Tracker = new RecordingUsageTracker();

    private static Config? _fallbackConfig;
    private static volatile RecordingUsageStatus? _latest;
    private static volatile bool _running;
    private static int _workerActive;
    private static int _rescanPending;

    /// <summary>最近一次扫描结果（尚未扫描时为 null）。</summary>
    public static RecordingUsageStatus? Latest => _latest;

    /// <summary>由 Plugin.EnableCore 调用：重置状态并在后台线程触发启动扫描。</summary>
    public static void Init(Config config)
    {
        lock (StateLock)
        {
            _fallbackConfig = config;
            _running = true;
            _latest = null;
            Tracker.Reset();
            Interlocked.Exchange(ref _rescanPending, 0);
        }

        ScheduleScan();
    }

    /// <summary>由 Plugin.DisableCore 或出厂重置调用：停止后续后台扫描并清空状态。</summary>
    public static void Stop()
    {
        lock (StateLock)
        {
            _running = false;
            _latest = null;
            Tracker.Reset();
            Interlocked.Exchange(ref _rescanPending, 0);
        }
    }

    /// <summary>返回最近一次扫描结果；若尚未扫描则同步执行一次（供 /control/logs/status 读取）。</summary>
    public static RecordingUsageStatus? GetLatestOrScan()
    {
        var cur = _latest;
        if (cur != null)
            return cur;
        return ScanNow(broadcastIfChanged: true);
    }

    /// <summary>
    /// 在后台线程池异步触发一次录音目录扫描（不阻塞游戏主线程）。
    /// 并发触发时自动合并并在当前扫描完成后补跑一次，保证配置热重载或定稿事件不丢失。
    /// </summary>
    public static void ScheduleScan()
    {
        if (!_running)
            return;

        Interlocked.Exchange(ref _rescanPending, 1);
        if (Interlocked.CompareExchange(ref _workerActive, 1, 0) != 0)
            return;

        try
        {
            Task.Run(() =>
            {
                try
                {
                    while (_running && Interlocked.Exchange(ref _rescanPending, 0) == 1)
                    {
                        try
                        {
                            ScanNow(broadcastIfChanged: true);
                        }
                        catch (Exception ex)
                        {
                            Log.Debug($"录音目录总大小扫描异常（忽略）: {ex.Message}");
                        }
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _workerActive, 0);
                    // 竞态兜底：若退出前恰好有新触发置位，再拉起一次
                    if (_running && Volatile.Read(ref _rescanPending) == 1)
                        ScheduleScan();
                }
            });
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _workerActive, 0);
            Log.Debug($"派发录音目录大小异步扫描异常（忽略）: {ex.Message}");
        }
    }

    /// <summary>立即执行一次录音目录扫描与状态评估。</summary>
    public static RecordingUsageStatus? ScanNow(bool broadcastIfChanged = true)
    {
        if (!_running)
            return null;

        Config? cfg;
        lock (StateLock)
            cfg = Plugin.Instance?.Config ?? _fallbackConfig;

        long threshold = cfg?.VoiceRecordWarnTotalBytes ?? RecordingUsagePolicy.DefaultWarnTotalBytes;
        string dir = VoiceRecorder.EffectiveDir;

        RecordingUsageStatus status;
        RecordingUsageTransition transition;

        lock (ScanLock)
        {
            if (!_running)
                return null;

            RecordingUsageMeasurement measurement = RecordingUsagePolicy.ScanDirectory(dir);
            transition = Tracker.Update(measurement, threshold, out status);
            _latest = status;
        }

        if (transition == RecordingUsageTransition.Exceeded)
        {
            Log.Warn(
                $"录音目录总大小已达到告警阈值：{RecordingUsagePolicy.FormatBytes(status.TotalBytes)} / " +
                $"{RecordingUsagePolicy.FormatBytes(status.WarnTotalBytes)}（共 {status.FileCount} 个文件，目录：{dir}）");

            if (broadcastIfChanged)
                BroadcastSafe(status);
        }
        else if (transition == RecordingUsageTransition.Recovered)
        {
            if (status.WarnTotalBytes <= 0L)
            {
                Log.Info(
                    $"录音目录总大小告警已关闭（当前占用 {RecordingUsagePolicy.FormatBytes(status.TotalBytes)}，共 {status.FileCount} 个文件）。");
            }
            else
            {
                Log.Info(
                    $"录音目录总大小已回落至告警阈值以下：{RecordingUsagePolicy.FormatBytes(status.TotalBytes)} / " +
                    $"{RecordingUsagePolicy.FormatBytes(status.WarnTotalBytes)}（共 {status.FileCount} 个文件）。");
            }

            if (broadcastIfChanged)
                BroadcastSafe(status);
        }

        return status;
    }

    private static void BroadcastSafe(RecordingUsageStatus status)
    {
        try
        {
            WsControlService.BroadcastRecordingsSizeWarning(status.ToWsEventPayload());
        }
        catch (Exception ex)
        {
            Log.Debug($"广播 {RecordingUsagePolicy.WsEventName} 异常（忽略）: {ex.Message}");
        }
    }
}
