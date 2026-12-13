// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;

namespace SLDataAPI.Services;

/// <summary>CASSIE 播报准入判定结果（全局待播队列上限 + 按 Key 限频）。</summary>
public readonly struct CassieAdmissionDecision
{
    public bool Allowed { get; }
    public int Status { get; }
    public string Code { get; }
    public string Message { get; }
    public int PendingCount { get; }
    public int MaxPending { get; }
    public int RetryAfterSeconds { get; }

    public CassieAdmissionDecision(
        bool allowed,
        int status,
        string code,
        string message,
        int pendingCount,
        int maxPending,
        int retryAfterSeconds)
    {
        Allowed = allowed;
        Status = status;
        Code = code ?? "";
        Message = message ?? "";
        PendingCount = pendingCount;
        MaxPending = maxPending;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public static CassieAdmissionDecision Allow(int pendingCount, int maxPending) =>
        new CassieAdmissionDecision(true, 200, "", "", pendingCount, maxPending, 0);
}

/// <summary>
/// CASSIE 播报入参校验与限流策略（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）：
///   - <c>translation</c>（字幕/翻译文本）限制长度（上限 <see cref="MaxTranslationLength"/>）并过滤控制字符与不可见 <c>Cf</c> 字符；
///   - 强制全局待播队列上限（默认 <see cref="DefaultMaxPendingQueue"/>），超限返回明确错误码 <see cref="CodeQueueFull"/>；
///   - 按调用方 API Key 施加滑动窗口限频（默认每 30 秒最多 5 次），超限返回明确错误码 <see cref="CodeRateLimited"/>。
/// </summary>
public static class CassiePolicy
{
    public const int MaxMessageLength = 500;
    public const int MaxTranslationLength = 500;
    public const int DefaultMaxPendingQueue = 16;
    public const int DefaultRateLimitCount = 5;
    public static readonly TimeSpan DefaultRateLimitWindow = TimeSpan.FromSeconds(30);

    public const string CodeInvalidTranslation = "cassie_invalid_translation";
    public const string CodeQueueFull = "cassie_queue_full";
    public const string CodeRateLimited = "cassie_rate_limited";

    /// <summary>
    /// 清洗并校验 CASSIE 字幕/翻译文本（<c>translation</c>）：
    ///   - 可选字段：null、空串或清除控制/不可见字符后为空白时返回 <c>true</c> 且 <paramref name="sanitized"/> 为空串；
    ///   - 过滤所有控制字符（换行/制表折叠为空格，其余剔除）与 Unicode <c>Cf</c> 不可见字符；
    ///   - 超过 <paramref name="maxLength"/>（默认 500）返回 <c>false</c> 与本地化错误文案。
    /// </summary>
    public static bool TrySanitizeTranslation(
        string? rawTranslation,
        out string sanitized,
        out string error,
        int maxLength = MaxTranslationLength)
    {
        sanitized = "";
        error = "";

        int limit = maxLength <= 0 ? MaxTranslationLength : maxLength;
        if (string.IsNullOrEmpty(rawTranslation))
            return true;

        string cleaned = RichTextSanitizer.StripControlAndFormatChars(
            rawTranslation,
            allowNewlines: false,
            allowTabs: false,
            maxOutputLength: limit * 2,
            out bool exceededBuffer);

        if (exceededBuffer)
        {
            error = Localization.F(
                "translation 过长（上限 {0} 字符）",
                "translation is too long (limit {0} characters)",
                limit);
            return false;
        }

        string trimmed = cleaned.Trim();
        if (trimmed.Length > limit)
        {
            error = Localization.F(
                "translation 过长（{0} 字符，上限 {1}）",
                "translation is too long ({0} characters; limit {1})",
                trimmed.Length,
                limit);
            return false;
        }

        sanitized = trimmed;
        return true;
    }
}

/// <summary>
/// CASSIE 播报全局待播队列上限 + 按调用方 API Key 滑动窗口限频守卫（线程安全，可注入时钟供单测使用）。
/// </summary>
public sealed class CassieAdmissionGuard
{
    private const int MaxTrackedKeys = 512;

    private readonly object _gate = new();
    private readonly int _maxPendingQueue;
    private readonly int _maxPerKeyInWindow;
    private readonly TimeSpan _rateWindow;
    private readonly Func<DateTime> _utcNow;
    private readonly Dictionary<string, List<DateTime>> _perKeyHits = new(StringComparer.Ordinal);

    public int MaxPendingQueue => _maxPendingQueue;
    public int MaxPerKeyInWindow => _maxPerKeyInWindow;
    public TimeSpan RateWindow => _rateWindow;

    public CassieAdmissionGuard(
        int maxPendingQueue = CassiePolicy.DefaultMaxPendingQueue,
        int maxPerKeyInWindow = CassiePolicy.DefaultRateLimitCount,
        TimeSpan? rateWindow = null,
        Func<DateTime>? utcNow = null)
    {
        _maxPendingQueue = maxPendingQueue <= 0 ? CassiePolicy.DefaultMaxPendingQueue : maxPendingQueue;
        _maxPerKeyInWindow = maxPerKeyInWindow <= 0 ? CassiePolicy.DefaultRateLimitCount : maxPerKeyInWindow;
        _rateWindow = rateWindow.HasValue && rateWindow.Value > TimeSpan.Zero
            ? rateWindow.Value
            : CassiePolicy.DefaultRateLimitWindow;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// 评估一次 CASSIE 播报发送请求是否放行：
    ///   1. 先检查全局待播队列数（<paramref name="currentPendingCount"/> &gt;= 上限时拒绝，不消耗该 Key 限频配额）；
    ///   2. 再按调用方 API Key 检查滑动窗口发送频次，超限返回 429 与明确错误码 <see cref="CassiePolicy.CodeRateLimited"/>；
    ///   3. 放行时记入当前时间戳。
    /// </summary>
    public CassieAdmissionDecision TryAdmit(string? actorKey, int currentPendingCount)
    {
        int pending = currentPendingCount < 0 ? 0 : currentPendingCount;
        if (pending >= _maxPendingQueue)
        {
            return new CassieAdmissionDecision(
                allowed: false,
                status: 429,
                code: CassiePolicy.CodeQueueFull,
                message: Localization.F(
                    "CASSIE 待播队列已达上限（{0}/{1}），请稍后重试或先清空队列",
                    "CASSIE pending queue is full ({0}/{1}); retry later or clear the queue",
                    pending,
                    _maxPendingQueue),
                pendingCount: pending,
                maxPending: _maxPendingQueue,
                retryAfterSeconds: 0);
        }

        string key = string.IsNullOrWhiteSpace(actorKey) ? "__anonymous__" : actorKey!.Trim();
        DateTime now = _utcNow();
        DateTime cutoff = now - _rateWindow;

        lock (_gate)
        {
            if (!_perKeyHits.TryGetValue(key, out List<DateTime>? hits))
            {
                if (_perKeyHits.Count >= MaxTrackedKeys)
                    PruneStaleKeysUnlocked(cutoff);

                hits = new List<DateTime>(_maxPerKeyInWindow);
                _perKeyHits[key] = hits;
            }
            else
            {
                PruneList(hits, cutoff);
            }

            if (hits.Count >= _maxPerKeyInWindow)
            {
                double waitSec = (hits[0] + _rateWindow - now).TotalSeconds;
                int retryAfter = Math.Max(1, (int)Math.Ceiling(waitSec));
                int windowSec = Math.Max(1, (int)Math.Round(_rateWindow.TotalSeconds));
                return new CassieAdmissionDecision(
                    allowed: false,
                    status: 429,
                    code: CassiePolicy.CodeRateLimited,
                    message: Localization.F(
                        "CASSIE 播报触发过于频繁（每 {0} 秒最多 {1} 次），请在 {2} 秒后重试",
                        "CASSIE announcement rate limit exceeded (max {1} per {0}s); retry in {2}s",
                        windowSec,
                        _maxPerKeyInWindow,
                        retryAfter),
                    pendingCount: pending,
                    maxPending: _maxPendingQueue,
                    retryAfterSeconds: retryAfter);
            }

            hits.Add(now);
            return CassieAdmissionDecision.Allow(pending, _maxPendingQueue);
        }
    }

    /// <summary>清空全部 Key 限频计数（插件卸载或单元测试重置）。</summary>
    public void Reset()
    {
        lock (_gate)
            _perKeyHits.Clear();
    }

    private static void PruneList(List<DateTime> hits, DateTime cutoff)
    {
        int removeCount = 0;
        while (removeCount < hits.Count && hits[removeCount] <= cutoff)
            removeCount++;
        if (removeCount > 0)
            hits.RemoveRange(0, removeCount);
    }

    private void PruneStaleKeysUnlocked(DateTime cutoff)
    {
        var empty = new List<string>();
        foreach (var kv in _perKeyHits)
        {
            PruneList(kv.Value, cutoff);
            if (kv.Value.Count == 0)
                empty.Add(kv.Key);
        }
        for (int i = 0; i < empty.Count; i++)
            _perKeyHits.Remove(empty[i]);
    }
}
