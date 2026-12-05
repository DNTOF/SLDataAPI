// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Threading;

namespace SLDataAPI.Services;

/// <summary>
/// 危险区审计日志写入健康状态快照（纯值类型，不含任何错误文本以避免泄露路径信息）。
/// </summary>
public readonly struct DangerAuditHealthSnapshot
{
    public static DangerAuditHealthSnapshot Healthy => default;

    public bool Active { get; }
    public int FailureCount { get; }
    public long TotalFailures { get; }
    public DateTime? LastFailureUtc { get; }
    public DateTime? LastSuccessUtc { get; }

    public DangerAuditHealthSnapshot(
        bool active,
        int failureCount,
        long totalFailures,
        DateTime? lastFailureUtc,
        DateTime? lastSuccessUtc)
    {
        Active = active;
        FailureCount = active ? Math.Max(0, failureCount) : 0;
        TotalFailures = Math.Max(0L, totalFailures);
        LastFailureUtc = lastFailureUtc;
        LastSuccessUtc = lastSuccessUtc;
    }
}

/// <summary>
/// 危险区审计写入健康追踪器（纯逻辑，仅依赖 BCL，线程安全，可供单元测试直接链接）。
///
/// 性能约定：成功热路径先读 volatile <c>_active</c>，非激活态不获取任何锁。
/// 不保存任何异常/错误消息字符串，避免通过 <c>/control/logs/status</c> 向非 root 角色泄露磁盘路径。
/// </summary>
public sealed class DangerAuditHealth
{
    private readonly object _lock = new object();

    private volatile bool _active;
    private int _failureCount;
    private long _totalFailures;
    private DateTime? _lastFailureUtc;
    private long _lastSuccessUtcTicks;

    /// <summary>当前是否处于写失败告警激活态（无锁读取）。</summary>
    public bool IsActive => _active;

    /// <summary>记录一次审计写失败；仅在从非激活态跃迁到激活态时返回 true。</summary>
    public bool RecordFailure(DateTime utc)
    {
        DateTime normalized = NormalizeUtc(utc);
        lock (_lock)
        {
            bool transitioned = !_active;
            _active = true;
            _failureCount++;
            _totalFailures++;
            _lastFailureUtc = normalized;
            return transitioned;
        }
    }

    /// <summary>记录一次审计写成功（或可写性探测成功）；仅在从激活态清除故障时返回 true。</summary>
    public bool RecordSuccess(DateTime utc)
    {
        DateTime normalized = NormalizeUtc(utc);
        Interlocked.Exchange(ref _lastSuccessUtcTicks, normalized.Ticks);

        // 成功热路径：无故障时不加锁
        if (!_active)
            return false;

        lock (_lock)
        {
            if (!_active)
                return false;
            _active = false;
            _failureCount = 0;
            return true;
        }
    }

    /// <summary>返回当前健康状态快照（清除后仍保留 <c>TotalFailures</c> 与 <c>LastFailureUtc</c>）。</summary>
    public DangerAuditHealthSnapshot Snapshot()
    {
        long successTicks = Interlocked.Read(ref _lastSuccessUtcTicks);
        DateTime? lastSuccess = successTicks > 0 ? new DateTime(successTicks, DateTimeKind.Utc) : (DateTime?)null;

        lock (_lock)
        {
            return new DangerAuditHealthSnapshot(
                active: _active,
                failureCount: _active ? _failureCount : 0,
                totalFailures: _totalFailures,
                lastFailureUtc: _lastFailureUtc,
                lastSuccessUtc: lastSuccess);
        }
    }

    /// <summary>重置所有状态（供插件 Init / Shutdown 调用）。</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _active = false;
            _failureCount = 0;
            _totalFailures = 0;
            _lastFailureUtc = null;
            Interlocked.Exchange(ref _lastSuccessUtcTicks, 0L);
        }
    }

    private static DateTime NormalizeUtc(DateTime utc) =>
        utc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc)
            : utc.ToUniversalTime();
}
