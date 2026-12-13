// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using SLDataAPI.Services;

namespace SLDataAPI.Auth;

/// <summary>内存中已合并权限的 Key 视图（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。</summary>
public sealed class ApiKeyPrincipal
{
    public string Id { get; set; } = "";
    public string Template { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public DateTime? ExpiresAtUtc { get; set; }
    public long Generation { get; set; }
    public bool IsRoot => RootKeyPolicy.IsRootTemplate(Template);
    public IReadOnlyDictionary<string, EndpointGrant> Grants { get; set; } =
        new Dictionary<string, EndpointGrant>();

    /// <summary>判断该 Key 在指定 UTC 时刻是否已过期（<c>ExpiresAtUtc == null</c> 表示永不过期）。</summary>
    public bool IsExpiredAt(DateTime utcNow)
    {
        if (!ExpiresAtUtc.HasValue)
            return false;
        return ApiKeySessionPolicy.NormalizeUtc(utcNow) >= ApiKeySessionPolicy.NormalizeUtc(ExpiresAtUtc.Value);
    }

    public bool Allows(string path, bool wantWrite) =>
        IsRoot ? !string.IsNullOrEmpty(path) : EndpointAcl.IsAllowed(Grants, path, wantWrite);
}

/// <summary>API Key 集合发生变更的原因。</summary>
public enum ApiKeyChangeReason
{
    Initialized = 0,
    Created = 1,
    Revoked = 2,
    Updated = 3,
    Expired = 4,
    Reloaded = 5,
}

/// <summary><see cref="ApiKeyService.KeysChanged"/> 事件参数。</summary>
public sealed class ApiKeyChangeEventArgs : EventArgs
{
    public long Generation { get; }
    public ApiKeyChangeReason Reason { get; }
    public string? AffectedKeyId { get; }
    public DateTime OccurredUtc { get; }

    public ApiKeyChangeEventArgs(long generation, ApiKeyChangeReason reason, string? affectedKeyId, DateTime occurredUtc)
    {
        Generation = generation;
        Reason = reason;
        AffectedKeyId = affectedKeyId;
        OccurredUtc = ApiKeySessionPolicy.NormalizeUtc(occurredUtc);
    }
}

/// <summary>长连接会话 API Key 复验失败原因。</summary>
public enum ApiKeySessionInvalidReason
{
    None = 0,
    RevokedOrDeleted = 1,
    Expired = 2,
    PermissionDowngraded = 3,
    RequiredPermissionMissing = 4,
}

/// <summary>长连接会话 API Key 复验结果。</summary>
public readonly struct ApiKeySessionCheckResult
{
    public bool IsValid { get; }
    public ApiKeySessionInvalidReason Reason { get; }
    public ApiKeyPrincipal? CurrentPrincipal { get; }

    private ApiKeySessionCheckResult(bool isValid, ApiKeySessionInvalidReason reason, ApiKeyPrincipal? currentPrincipal)
    {
        IsValid = isValid;
        Reason = reason;
        CurrentPrincipal = currentPrincipal;
    }

    public static ApiKeySessionCheckResult Valid(ApiKeyPrincipal current) =>
        new ApiKeySessionCheckResult(true, ApiKeySessionInvalidReason.None, current);

    public static ApiKeySessionCheckResult Invalid(ApiKeySessionInvalidReason reason) =>
        new ApiKeySessionCheckResult(false, reason, null);

    public string GetCloseReasonText() =>
        Reason switch
        {
            ApiKeySessionInvalidReason.Expired =>
                Localization.T("API Key 已过期，连接已断开", "API key has expired; session closed"),
            ApiKeySessionInvalidReason.PermissionDowngraded =>
                Localization.T("API Key 权限已下调，请重新连接", "API key permissions were downgraded; reconnect required"),
            ApiKeySessionInvalidReason.RequiredPermissionMissing =>
                Localization.T("API Key 已失去该通道所需权限，连接已断开", "API key lost required permission for this channel; session closed"),
            _ =>
                Localization.T("API Key 已被吊销或删除，连接已断开", "API key was revoked or deleted; session closed"),
        };
}

/// <summary>
/// API Key 过期解析、权限降级检测与长连接会话有效性判定（纯逻辑，无 Unity / LabAPI 依赖）。
/// </summary>
public static class ApiKeySessionPolicy
{
    /// <summary>Key 失效断开长连接时使用的标准 WebSocket 关闭码（1008 Policy Violation）。</summary>
    public const int InvalidatedWsCloseCode = 1008;

    public static DateTime NormalizeUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : dt.ToUniversalTime();

    /// <summary>
    /// 解析可选的 <c>expires_at</c> ISO-8601 UTC 字符串。
    /// 空或纯空白返回 true 且 <paramref name="expiresAtUtc"/> 为 null（永不过期）；
    /// 非空但格式非法返回 false（调用方应 fail-closed 拒绝该 Key）。
    /// </summary>
    public static bool TryParseExpiresAtUtc(string? raw, out DateTime? expiresAtUtc)
    {
        expiresAtUtc = null;
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        if (DateTime.TryParse(
                raw!.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out DateTime parsed))
        {
            expiresAtUtc = NormalizeUtc(parsed);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 检测 Key 的最新权限集合相较会话建立时的基线权限是否发生降级：
    ///   - root → 非 root 视为降级；
    ///   - 非 root → root 视为升级（非降级）；
    ///   - 普通模板间比较所有基线与当前端点规则的并集，只要任一读或写权限从允许变为拒绝即视为降级。
    /// </summary>
    public static bool IsPermissionDowngraded(ApiKeyPrincipal? baseline, ApiKeyPrincipal? current)
    {
        if (baseline == null || current == null)
            return true;

        if (baseline.IsRoot)
            return !current.IsRoot;

        if (current.IsRoot)
            return false;

        var allKeys = new HashSet<string>(StringComparer.Ordinal);
        if (baseline.Grants != null)
        {
            foreach (string k in baseline.Grants.Keys)
            {
                if (!string.IsNullOrEmpty(k))
                    allKeys.Add(k);
            }
        }
        if (current.Grants != null)
        {
            foreach (string k in current.Grants.Keys)
            {
                if (!string.IsNullOrEmpty(k))
                    allKeys.Add(k);
            }
        }

        foreach (string probePath in allKeys)
        {
            if (baseline.Allows(probePath, wantWrite: false) && !current.Allows(probePath, wantWrite: false))
                return true;
            if (baseline.Allows(probePath, wantWrite: true) && !current.Allows(probePath, wantWrite: true))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 评估既有长连接会话在当前 Key 快照与当前时刻下是否仍有效。
    /// 任一吊销/删除/更换密钥/过期/丧失通道必需权限/权限降级场景均判定无效（调用方以 1008 断连）。
    /// </summary>
    public static ApiKeySessionCheckResult EvaluateSession(
        ApiKeyPrincipal? baseline,
        ApiKeyPrincipal? current,
        DateTime utcNow,
        bool requireRoot = false,
        string? requiredReadPath = null)
    {
        if (baseline == null || current == null)
            return ApiKeySessionCheckResult.Invalid(ApiKeySessionInvalidReason.RevokedOrDeleted);

        if (!string.Equals(baseline.Id, current.Id, StringComparison.OrdinalIgnoreCase))
            return ApiKeySessionCheckResult.Invalid(ApiKeySessionInvalidReason.RevokedOrDeleted);

        if (!string.IsNullOrEmpty(baseline.Fingerprint) &&
            !string.Equals(baseline.Fingerprint, current.Fingerprint, StringComparison.OrdinalIgnoreCase))
            return ApiKeySessionCheckResult.Invalid(ApiKeySessionInvalidReason.RevokedOrDeleted);

        if (current.IsExpiredAt(utcNow))
            return ApiKeySessionCheckResult.Invalid(ApiKeySessionInvalidReason.Expired);

        if (requireRoot && !current.IsRoot)
            return ApiKeySessionCheckResult.Invalid(ApiKeySessionInvalidReason.RequiredPermissionMissing);

        if (!string.IsNullOrEmpty(requiredReadPath) && !current.Allows(requiredReadPath!, wantWrite: false))
            return ApiKeySessionCheckResult.Invalid(ApiKeySessionInvalidReason.RequiredPermissionMissing);

        if (IsPermissionDowngraded(baseline, current))
            return ApiKeySessionCheckResult.Invalid(ApiKeySessionInvalidReason.PermissionDowngraded);

        return ApiKeySessionCheckResult.Valid(current);
    }
}

/// <summary>
/// API Key 活跃索引、单调递增 <see cref="Generation"/> 计数、<see cref="KeysChanged"/> 事件与定时过期清扫核心状态机
/// （纯逻辑，时钟可注入，无 Unity / LabAPI / YamlDotNet 依赖）。
/// </summary>
public sealed class ApiKeyStateStore
{
    private readonly object _gate = new object();
    private readonly Func<DateTime> _utcNow;
    private Dictionary<string, ApiKeyPrincipal> _byFingerprint =
        new Dictionary<string, ApiKeyPrincipal>(StringComparer.OrdinalIgnoreCase);
    private long _generation;

    public ApiKeyStateStore(Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>单调递增的密钥表版本号（每次加载、创建、更新、吊销、过期、重载均严格递增）。</summary>
    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>当前内存中未过期且可鉴权的 Key 数量。</summary>
    public int ActiveCount
    {
        get
        {
            lock (_gate)
                return _byFingerprint.Count;
        }
    }

    /// <summary>Key 集合发生变更（吊销、过期、更新、重载、创建）时触发；回调始终在锁外按订阅者逐项异常隔离执行。</summary>
    public event Action<ApiKeyChangeEventArgs>? KeysChanged;

    /// <summary>
    /// 原子替换活跃 Key 索引并递增 <see cref="Generation"/>，返回待在锁外派发的事件对象。
    /// 供 <see cref="ApiKeyService"/> 在自身持久化锁内保持顺序一致、解锁后再调用 <see cref="NotifyChanged"/>。
    /// </summary>
    public ApiKeyChangeEventArgs CommitIndex(
        IReadOnlyDictionary<string, ApiKeyPrincipal> principals,
        ApiKeyChangeReason reason,
        string? affectedKeyId = null)
    {
        DateTime now = NowUtc();
        var next = new Dictionary<string, ApiKeyPrincipal>(StringComparer.OrdinalIgnoreCase);

        long newGen;
        lock (_gate)
        {
            newGen = Interlocked.Increment(ref _generation);
            if (principals != null)
            {
                foreach (var kv in principals)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null)
                        continue;
                    if (kv.Value.IsExpiredAt(now))
                        continue;
                    kv.Value.Generation = newGen;
                    next[kv.Key] = kv.Value;
                }
            }
            _byFingerprint = next;
        }

        return new ApiKeyChangeEventArgs(newGen, reason, affectedKeyId, now);
    }

    /// <summary>替换活跃索引、递增 Generation 并立即触发 <see cref="KeysChanged"/> 事件。</summary>
    public long ReplaceAll(
        IReadOnlyDictionary<string, ApiKeyPrincipal> principals,
        ApiKeyChangeReason reason,
        string? affectedKeyId = null)
    {
        ApiKeyChangeEventArgs ev = CommitIndex(principals, reason, affectedKeyId);
        NotifyChanged(ev);
        return ev.Generation;
    }

    /// <summary>在锁外安全派发 <see cref="KeysChanged"/>（单订阅者异常不影响其他订阅者）。</summary>
    public void NotifyChanged(ApiKeyChangeEventArgs ev)
    {
        if (ev == null) return;
        Action<ApiKeyChangeEventArgs>? handler = KeysChanged;
        if (handler == null) return;

        foreach (Delegate d in handler.GetInvocationList())
        {
            try
            {
                ((Action<ApiKeyChangeEventArgs>)d)(ev);
            }
            catch
            {
                // 逐订阅者异常隔离：某个通道断连异常不得阻断其他通道收到 Key 失效通知
            }
        }
    }

    /// <summary>常量时间按指纹查找并校验是否过期；若命中已过期 Key 会立即清扫并触发 <see cref="ApiKeyChangeReason.Expired"/>。</summary>
    public bool TryAuthenticateByFingerprint(string? fingerprint, out ApiKeyPrincipal? principal, out bool expiredNow)
    {
        principal = null;
        expiredNow = false;
        if (string.IsNullOrEmpty(fingerprint))
            return false;

        DateTime now = NowUtc();
        ApiKeyPrincipal? hit = null;
        lock (_gate)
        {
            foreach (var kv in _byFingerprint)
            {
                if (ConstantTimeEquals(kv.Key, fingerprint!))
                    hit = kv.Value;
            }
        }

        if (hit == null)
            return false;

        if (hit.IsExpiredAt(now))
        {
            expiredNow = true;
            SweepExpired();
            return false;
        }

        principal = hit;
        return true;
    }

    /// <summary>按已认证会话持有的精确指纹实时查询最新 Key 状态；若已过期会顺带触发过期清扫与事件。</summary>
    public bool TryGetActivePrincipal(string? fingerprint, out ApiKeyPrincipal? principal)
    {
        principal = null;
        if (string.IsNullOrEmpty(fingerprint))
            return false;

        DateTime now = NowUtc();
        ApiKeyPrincipal? hit;
        lock (_gate)
        {
            if (!_byFingerprint.TryGetValue(fingerprint!, out hit))
                return false;
        }

        if (hit.IsExpiredAt(now))
        {
            SweepExpired();
            return false;
        }

        principal = hit;
        return true;
    }

    /// <summary>
    /// 扫描并移除所有在当前时刻已过期的 Key。
    /// 若至少移除 1 把 Key，递增 <see cref="Generation"/> 并在锁外触发 <see cref="KeysChanged"/>（<see cref="ApiKeyChangeReason.Expired"/>）。
    /// </summary>
    public int SweepExpired()
    {
        DateTime now = NowUtc();
        ApiKeyChangeEventArgs? ev = null;
        int removedCount = 0;

        lock (_gate)
        {
            List<string>? expiredFps = null;
            string? firstExpiredId = null;
            foreach (var kv in _byFingerprint)
            {
                if (kv.Value.IsExpiredAt(now))
                {
                    (expiredFps ??= new List<string>()).Add(kv.Key);
                    firstExpiredId ??= kv.Value.Id;
                }
            }

            if (expiredFps != null && expiredFps.Count > 0)
            {
                var next = new Dictionary<string, ApiKeyPrincipal>(_byFingerprint, StringComparer.OrdinalIgnoreCase);
                foreach (string fp in expiredFps)
                    next.Remove(fp);
                _byFingerprint = next;
                removedCount = expiredFps.Count;
                long newGen = Interlocked.Increment(ref _generation);
                ev = new ApiKeyChangeEventArgs(
                    newGen,
                    ApiKeyChangeReason.Expired,
                    removedCount == 1 ? firstExpiredId : null,
                    now);
            }
        }

        if (ev != null)
            NotifyChanged(ev);

        return removedCount;
    }

    private DateTime NowUtc() => ApiKeySessionPolicy.NormalizeUtc(_utcNow());

    private static bool ConstantTimeEquals(string a, string b)
    {
        int diff = a.Length ^ b.Length;
        int max = Math.Max(a.Length, b.Length);
        for (int i = 0; i < max; i++)
        {
            char ca = i < a.Length ? char.ToLowerInvariant(a[i]) : '\0';
            char cb = i < b.Length ? char.ToLowerInvariant(b[i]) : '\0';
            diff |= ca ^ cb;
        }
        return diff == 0;
    }
}
