// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Auth;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// M-1 回归测试：ApiKeyStateStore 的 Generation 单调递增、KeysChanged 事件派发与异常隔离、
/// 定时过期清扫，以及 ApiKeySessionPolicy 的长连接会话有效性与权限降级判定。
/// </summary>
public sealed class ApiKeySessionPolicyTests
{
    private static ApiKeyPrincipal MakePrincipal(
        string id,
        string template,
        string secret,
        IDictionary<string, object>? overrides = null,
        DateTime? expiresAtUtc = null)
    {
        return new ApiKeyPrincipal
        {
            Id = id,
            Template = template,
            Fingerprint = EndpointAcl.Fingerprint(secret),
            ExpiresAtUtc = expiresAtUtc,
            Grants = EndpointAcl.MergeEffective(template, null, overrides),
        };
    }

    [Fact]
    public void StateStore_IncrementsGeneration_AndRaisesKeysChanged_OnLifecycleOperations()
    {
        DateTime clock = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);
        var store = new ApiKeyStateStore(() => clock);
        var events = new List<ApiKeyChangeEventArgs>();
        store.KeysChanged += ev => events.Add(ev);

        Assert.Equal(0, store.Generation);

        // 1. 初始化加载
        var admin = MakePrincipal("ops", "admin", "sld_live_ops_1");
        var duty = MakePrincipal("watch", "duty", "sld_duty_watch_1", expiresAtUtc: clock.AddMinutes(10));
        long g1 = store.ReplaceAll(
            new Dictionary<string, ApiKeyPrincipal>
            {
                [admin.Fingerprint] = admin,
                [duty.Fingerprint] = duty,
            },
            ApiKeyChangeReason.Initialized);
        Assert.Equal(1, g1);
        Assert.Equal(1, store.Generation);
        Assert.Equal(2, store.ActiveCount);

        // 2. 更新（权限变更）
        var adminDowngraded = MakePrincipal("ops", "duty", "sld_live_ops_1");
        long g2 = store.ReplaceAll(
            new Dictionary<string, ApiKeyPrincipal>
            {
                [adminDowngraded.Fingerprint] = adminDowngraded,
                [duty.Fingerprint] = duty,
            },
            ApiKeyChangeReason.Updated,
            affectedKeyId: "ops");
        Assert.Equal(2, g2);

        // 3. 吊销
        long g3 = store.ReplaceAll(
            new Dictionary<string, ApiKeyPrincipal>
            {
                [duty.Fingerprint] = duty,
            },
            ApiKeyChangeReason.Revoked,
            affectedKeyId: "ops");
        Assert.Equal(3, g3);
        Assert.Equal(1, store.ActiveCount);

        // 4. 重载
        long g4 = store.ReplaceAll(
            new Dictionary<string, ApiKeyPrincipal>
            {
                [duty.Fingerprint] = duty,
            },
            ApiKeyChangeReason.Reloaded);
        Assert.Equal(4, g4);

        // 5. 未过期时清扫为空操作，不递增 Generation 也不触发事件
        Assert.Equal(0, store.SweepExpired());
        Assert.Equal(4, store.Generation);
        Assert.Equal(4, events.Count);

        // 6. 时间推进至过期点：定时清扫移除过期 Key、递增 Generation 并触发 Expired 事件
        clock = clock.AddMinutes(10);
        Assert.Equal(1, store.SweepExpired());
        Assert.Equal(5, store.Generation);
        Assert.Equal(0, store.ActiveCount);
        Assert.Equal(5, events.Count);

        Assert.Equal(new[]
        {
            ApiKeyChangeReason.Initialized,
            ApiKeyChangeReason.Updated,
            ApiKeyChangeReason.Revoked,
            ApiKeyChangeReason.Reloaded,
            ApiKeyChangeReason.Expired,
        }, events.ConvertAll(e => e.Reason));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, events.ConvertAll(e => e.Generation));
        Assert.Equal("watch", events[4].AffectedKeyId);
    }

    [Fact]
    public void StateStore_KeysChanged_IsolatesThrowingSubscriber()
    {
        var store = new ApiKeyStateStore();
        int secondSubscriberCalls = 0;

        store.KeysChanged += _ => throw new InvalidOperationException("boom");
        store.KeysChanged += _ => secondSubscriberCalls++;

        store.ReplaceAll(new Dictionary<string, ApiKeyPrincipal>(), ApiKeyChangeReason.Reloaded);
        Assert.Equal(1, secondSubscriberCalls);
    }

    [Fact]
    public void StateStore_TryAuthenticateAndLiveLookup_DetectExpiryImmediatelyAndNotify()
    {
        DateTime clock = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var store = new ApiKeyStateStore(() => clock);
        var reasons = new List<ApiKeyChangeReason>();
        store.KeysChanged += ev => reasons.Add(ev.Reason);

        var key = MakePrincipal("temp", "admin", "sld_live_temp", expiresAtUtc: clock.AddSeconds(30));
        store.ReplaceAll(new Dictionary<string, ApiKeyPrincipal> { [key.Fingerprint] = key }, ApiKeyChangeReason.Created);

        // 过期前鉴权与实时复验均成功
        Assert.True(store.TryAuthenticateByFingerprint(key.Fingerprint, out var authP, out bool expiredBefore));
        Assert.False(expiredBefore);
        Assert.NotNull(authP);
        Assert.True(store.TryGetActivePrincipal(key.Fingerprint, out var liveP));
        Assert.NotNull(liveP);

        // 到期后 TryGetActivePrincipal 立即返回 false 并触发 Expired 事件
        clock = clock.AddSeconds(30);
        Assert.False(store.TryGetActivePrincipal(key.Fingerprint, out _));
        Assert.Equal(2, store.Generation);
        Assert.Contains(ApiKeyChangeReason.Expired, reasons);

        // 再次鉴权同样被拒
        Assert.False(store.TryAuthenticateByFingerprint(key.Fingerprint, out _, out _));
    }

    [Fact]
    public void TryParseExpiresAtUtc_ValidatesIso8601AndRejectsGarbage()
    {
        Assert.True(ApiKeySessionPolicy.TryParseExpiresAtUtc(null, out var n1));
        Assert.Null(n1);
        Assert.True(ApiKeySessionPolicy.TryParseExpiresAtUtc("   ", out var n2));
        Assert.Null(n2);

        Assert.True(ApiKeySessionPolicy.TryParseExpiresAtUtc("2026-12-31T23:59:59Z", out var valid));
        Assert.NotNull(valid);
        Assert.Equal(DateTimeKind.Utc, valid!.Value.Kind);
        Assert.Equal(new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc), valid.Value);

        Assert.False(ApiKeySessionPolicy.TryParseExpiresAtUtc("not-a-timestamp", out var bad));
        Assert.Null(bad);
    }

    [Fact]
    public void EvaluateSession_RejectsRevokedExpiredRotatedAndDowngradedSessions()
    {
        DateTime now = new DateTime(2026, 12, 13, 14, 0, 0, DateTimeKind.Utc);
        var adminBase = MakePrincipal("ops", "admin", "sld_live_ops");
        var rootBase = MakePrincipal("root", "root", "sld_root_secret");

        // 1. 被吊销/删除（current == null）
        var revoked = ApiKeySessionPolicy.EvaluateSession(adminBase, null, now);
        Assert.False(revoked.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.RevokedOrDeleted, revoked.Reason);
        Assert.Equal(1008, ApiKeySessionPolicy.InvalidatedWsCloseCode);

        // 2. 同 id 但指纹已更换（删旧建新）
        var rotated = MakePrincipal("ops", "admin", "sld_live_ops_NEW");
        var rotatedRes = ApiKeySessionPolicy.EvaluateSession(adminBase, rotated, now);
        Assert.False(rotatedRes.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.RevokedOrDeleted, rotatedRes.Reason);

        // 3. 已过期
        var expiredKey = MakePrincipal("ops", "admin", "sld_live_ops", expiresAtUtc: now.AddSeconds(-1));
        var expRes = ApiKeySessionPolicy.EvaluateSession(adminBase, expiredKey, now);
        Assert.False(expRes.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.Expired, expRes.Reason);

        // 4. 模板降权（admin -> duty）
        var downgradedTmpl = MakePrincipal("ops", "duty", "sld_live_ops");
        var downTmplRes = ApiKeySessionPolicy.EvaluateSession(adminBase, downgradedTmpl, now);
        Assert.False(downTmplRes.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.PermissionDowngraded, downTmplRes.Reason);

        // 5. 同模板下通过 endpoints_override 精细收紧（为 /control/admin/teleport 增加拒绝覆盖）
        var narrowedOverride = MakePrincipal("ops", "admin", "sld_live_ops",
            overrides: new Dictionary<string, object> { ["/control/admin/teleport"] = false });
        var narrowRes = ApiKeySessionPolicy.EvaluateSession(adminBase, narrowedOverride, now);
        Assert.False(narrowRes.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.PermissionDowngraded, narrowRes.Reason);

        // 6. 写权限被降为只读（read=true, write=false）
        var readOnlyOverride = MakePrincipal("ops", "admin", "sld_live_ops",
            overrides: new Dictionary<string, object>
            {
                ["/control/admin/"] = new Dictionary<string, object> { ["read"] = true, ["write"] = false },
            });
        var roRes = ApiKeySessionPolicy.EvaluateSession(adminBase, readOnlyOverride, now);
        Assert.False(roRes.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.PermissionDowngraded, roRes.Reason);

        // 7. 终端通道要求 root：若降为 admin 立即判失效
        var nonRoot = MakePrincipal("root", "admin", "sld_root_secret");
        var termRes = ApiKeySessionPolicy.EvaluateSession(rootBase, nonRoot, now, requireRoot: true);
        Assert.False(termRes.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.RequiredPermissionMissing, termRes.Reason);

        // 8. 语音通道要求 voice:/ws：失去 voice:/ws 立即判失效
        var voiceBase = MakePrincipal("v1", "duty", "sld_duty_v1",
            overrides: new Dictionary<string, object> { ["voice:/ws"] = true });
        var voiceLost = MakePrincipal("v1", "duty", "sld_duty_v1",
            overrides: new Dictionary<string, object> { ["voice:/ws"] = false });
        var voiceRes = ApiKeySessionPolicy.EvaluateSession(voiceBase, voiceLost, now, requiredReadPath: "voice:/ws");
        Assert.False(voiceRes.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.RequiredPermissionMissing, voiceRes.Reason);
    }

    [Fact]
    public void EvaluateSession_AllowsUnchangedOrUpgradedPermissions_AndReturnsLatestPrincipal()
    {
        DateTime now = new DateTime(2026, 12, 13, 14, 0, 0, DateTimeKind.Utc);
        var dutyBase = MakePrincipal("staff", "duty", "sld_duty_staff");

        // 权限未变：有效
        var dutySame = MakePrincipal("staff", "duty", "sld_duty_staff");
        var sameRes = ApiKeySessionPolicy.EvaluateSession(dutyBase, dutySame, now, requiredReadPath: "ws:subscribe_events");
        Assert.True(sameRes.IsValid);
        Assert.Same(dutySame, sameRes.CurrentPrincipal);

        // 权限升级（在原有基础上追加 /control/broadcast 写权限）：不误断连，且返回最新主体供 HandleCall 实时使用
        var dutyUpgraded = MakePrincipal("staff", "duty", "sld_duty_staff",
            overrides: new Dictionary<string, object> { ["/control/broadcast"] = true });
        var upRes = ApiKeySessionPolicy.EvaluateSession(dutyBase, dutyUpgraded, now, requiredReadPath: "ws:subscribe_events");
        Assert.True(upRes.IsValid);
        Assert.Same(dutyUpgraded, upRes.CurrentPrincipal);
        Assert.False(dutyBase.Allows("/control/broadcast", wantWrite: true));
        Assert.True(upRes.CurrentPrincipal!.Allows("/control/broadcast", wantWrite: true));
    }
}
