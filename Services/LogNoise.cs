// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;

namespace SLDataAPI.Services;

/// <summary>
/// 相同日志键的限频闸门（纯逻辑，时钟可注入）：窗口内首条放行，其后相同键被抑制并计数；
/// 窗口结束后的下一条放行并返回"期间被抑制的条数"，供日志附带 <c>（已抑制 N 条相同告警）</c>。
/// </summary>
public sealed class LogThrottle
{
    private sealed class Entry
    {
        public DateTime WindowStartUtc;
        public int Suppressed;
    }

    private readonly Func<DateTime> _clock;
    private readonly int _maxKeys;
    private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private readonly object _gate = new object();

    public LogThrottle(Func<DateTime>? clock = null, int maxKeys = 2048)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
        _maxKeys = Math.Max(16, maxKeys);
    }

    /// <summary>
    /// 是否应当输出该键的日志。<paramref name="window"/> ≤ 0 表示不限频（总是放行）。
    /// 放行时 <paramref name="suppressed"/> 为上一窗口内被抑制的条数（首次为 0）。
    /// </summary>
    public bool TryAcquire(string key, TimeSpan window, out int suppressed)
    {
        suppressed = 0;
        if (window <= TimeSpan.Zero)
            return true;

        DateTime now = _clock();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out Entry? e))
            {
                if (now - e.WindowStartUtc < window)
                {
                    e.Suppressed++;
                    return false;
                }

                suppressed = e.Suppressed;
                e.WindowStartUtc = now;
                e.Suppressed = 0;
                return true;
            }

            if (_entries.Count >= _maxKeys)
                PruneUnlocked(now, window);

            _entries[key] = new Entry { WindowStartUtc = now };
            return true;
        }
    }

    private void PruneUnlocked(DateTime now, TimeSpan window)
    {
        var dead = new List<string>();
        foreach (var kv in _entries)
        {
            if (now - kv.Value.WindowStartUtc >= window)
                dead.Add(kv.Key);
        }

        foreach (string k in dead)
            _entries.Remove(k);

        // 仍然超限（全部在窗口内）：整体清空，宁可偶尔多放行也不无限增长
        if (_entries.Count >= _maxKeys)
            _entries.Clear();
    }

    public int TrackedKeys
    {
        get { lock (_gate) return _entries.Count; }
    }
}

/// <summary>
/// 控制通道建立次数聚合（纯逻辑，时钟可注入）：按固定间隔输出一行摘要，
/// 例如 <c>控制通道 5 分钟内建立 37 次，来自 1 个地址</c>。
/// </summary>
public sealed class ConnectionAggregator
{
    private readonly Func<DateTime> _clock;
    private readonly object _gate = new object();
    private readonly HashSet<string> _ips = new HashSet<string>(StringComparer.Ordinal);
    private int _count;
    private DateTime _startUtc;

    public ConnectionAggregator(Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
        _startUtc = _clock();
    }

    public void Record(string? ip)
    {
        lock (_gate)
        {
            if (_count == 0)
                _startUtc = _clock();
            _count++;
            _ips.Add(string.IsNullOrEmpty(ip) ? "?" : ip!);
        }
    }

    /// <summary>
    /// 自本统计周期开始已满 <paramref name="interval"/> 且有记录时，取出摘要并开启新周期。
    /// <paramref name="force"/>=true 时不等间隔（停服兜底输出）。
    /// </summary>
    public bool TryTakeSummary(TimeSpan interval, bool force, out int count, out int distinctAddresses, out TimeSpan span)
    {
        lock (_gate)
        {
            count = _count;
            distinctAddresses = _ips.Count;
            DateTime now = _clock();
            span = now - _startUtc;

            if (_count == 0)
                return false;
            if (!force && span < interval)
                return false;

            _count = 0;
            _ips.Clear();
            _startUtc = now;
            return true;
        }
    }
}