// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Threading;

namespace SLDataAPI.Services;

/// <summary>
/// 控制台日志降噪门面：
///  - 控制通道（/ws/control）逐连接 INFO 默认不输出，改为按 <c>log_summary_interval_minutes</c> 输出聚合摘要，
///    每个来源地址每小时仅首次连接输出一行 INFO；<c>developer_mode: true</c> 时恢复逐连接日志；
///  - 鉴权失败 / 危险区门控拒绝 / 端点未授权等 WARN 按 来源 IP + 类别 限频（<c>log_throttle_seconds</c>），
///    窗口结束后的下一条附带 <c>（已抑制 N 条相同告警）</c>。
/// 仅影响控制台日志；控制审计 / 危险区审计 / 终端审计文件仍完整记录每一次请求。
/// </summary>
public static class LogNoiseService
{
    private static readonly object Gate = new object();
    private static LogThrottle _warnThrottle = new LogThrottle();
    private static LogThrottle _firstSeenThrottle = new LogThrottle();
    private static ConnectionAggregator _aggregator = new ConnectionAggregator();
    private static Timer? _timer;

    private static readonly TimeSpan FirstSeenWindow = TimeSpan.FromHours(1);

    public static bool DeveloperMode => Plugin.Instance?.Config.DeveloperMode == true;

    private static TimeSpan WarnWindow
    {
        get
        {
            int s = Plugin.Instance?.Config.LogThrottleSeconds ?? 60;
            if (s <= 0) return TimeSpan.Zero;
            return TimeSpan.FromSeconds(Math.Min(s, 86400));
        }
    }

    private static TimeSpan SummaryInterval
    {
        get
        {
            int m = Plugin.Instance?.Config.LogSummaryIntervalMinutes ?? 5;
            return TimeSpan.FromMinutes(Math.Min(Math.Max(m, 1), 1440));
        }
    }

    private static bool SummaryEnabled => (Plugin.Instance?.Config.LogSummaryIntervalMinutes ?? 5) > 0;

    public static void Init()
    {
        lock (Gate)
        {
            _timer?.Dispose();
            _warnThrottle = new LogThrottle();
            _firstSeenThrottle = new LogThrottle();
            _aggregator = new ConnectionAggregator();
            _timer = new Timer(_ => Tick(), null, 30_000, 30_000);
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
        try { EmitSummary(force: true); } catch { /* ignore */ }
    }

    private static void Tick()
    {
        try { EmitSummary(force: false); } catch { /* 日志降噪自身绝不影响服务 */ }
    }

    private static void EmitSummary(bool force)
    {
        if (!SummaryEnabled && !force)
            return;

        if (_aggregator.TryTakeSummary(SummaryInterval, force, out int count, out int addrs, out TimeSpan span))
        {
            int minutes = Math.Max(1, (int)Math.Round(span.TotalMinutes));
            Log.Info(Localization.F(
                "[SLDataAPI][WsControl] 控制通道 {0} 分钟内建立 {1} 次，来自 {2} 个地址",
                "[SLDataAPI][WsControl] Control channel: {1} connection(s) in {0} min from {2} address(es)",
                minutes, count, addrs));
        }
    }

    /// <summary>控制通道已建立：计入聚合；开发者模式逐条输出，否则仅每个 IP 每小时首次输出。</summary>
    public static void ControlChannelOpened(string remoteIp, int current, int max)
    {
        _aggregator.Record(remoteIp);

        if (DeveloperMode)
        {
            Log.Info($"[SLDataAPI][WsControl] 控制通道已建立 from {remoteIp}（当前 {current}/{max}）");
            return;
        }

        if (_firstSeenThrottle.TryAcquire("ws-first|" + remoteIp, FirstSeenWindow, out _))
        {
            Log.Info(Localization.F(
                "[SLDataAPI][WsControl] 新的控制通道来源 {0}（当前 {1}/{2}；后续连接仅输出聚合摘要）",
                "[SLDataAPI][WsControl] Control channel from {0} (now {1}/{2}; later connections are summarized)",
                remoteIp, current, max));
        }
    }

    /// <summary>仅开发者模式输出的详细 INFO（逐连接断开 / 空闲超时等）。</summary>
    public static void Verbose(string message)
    {
        if (DeveloperMode)
            Log.Info(message);
    }

    /// <summary>
    /// 限频 WARN：键 = 来源 IP + 类别（如 <c>auth</c> / <c>gate:danger_zone_tls_required</c> / <c>acl</c>）。
    /// </summary>
    public static void Warn(string? remoteIp, string category, string message)
    {
        string key = (remoteIp ?? "?") + "|" + category;
        if (_warnThrottle.TryAcquire(key, WarnWindow, out int suppressed))
        {
            if (suppressed > 0)
                message += Localization.F("（已抑制 {0} 条相同告警）", " ({0} identical warning(s) suppressed)", suppressed);
            Log.Warn(message);
        }
    }
}