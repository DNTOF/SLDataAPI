// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// M-3 回归测试：/ws/control 单 Key 并发会话上限、root 预留名额保护、满额优先淘汰最旧低权限会话（1013）及无可淘汰对象时拒绝。
/// </summary>
public sealed class WsSessionAdmissionPolicyTests
{
    private static readonly DateTime T0 = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(-10, 8)]
    [InlineData(0, 8)]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    [InlineData(32, 32)]
    [InlineData(100, 32)]
    public void ClampMaxSessionsPerKey_EnforcesDefaultAndBounds(int configured, int expected)
    {
        Assert.Equal(expected, WsSessionAdmissionPolicy.ClampMaxSessionsPerKey(configured));
    }

    [Fact]
    public void PerKeyLimit_RejectsExcessConnectionsWith429_WithoutEvictingOthers()
    {
        var existing = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("key-a", "duty", T0, 1),
            new WsSessionDescriptor("key-a", "duty", T0.AddSeconds(1), 2),
            new WsSessionDescriptor("key-b", "duty", T0.AddSeconds(2), 3),
        };

        // 单 Key 上限为 2：key-a 第 3 个连接被拒（429），即使全局池仍有空位
        WsAdmissionDecision d1 = WsSessionAdmissionPolicy.Evaluate(
            existing, "key-a", "duty", globalMaxSessions: 16, maxSessionsPerKey: 2, rootReservedSlots: 2);
        Assert.False(d1.Allowed);
        Assert.Equal(WsAdmissionOutcome.RejectPerKeyLimit, d1.Outcome);
        Assert.Equal(429, d1.RejectHttpStatus);
        Assert.Equal(Localization.CodeTooManyRequests, d1.RejectErrorCode);
        Assert.Equal(-1, d1.EvictIndex);

        // key-b 仅 1 个连接，不受 key-a 影响，直接放行
        WsAdmissionDecision d2 = WsSessionAdmissionPolicy.Evaluate(
            existing, "key-b", "duty", globalMaxSessions: 16, maxSessionsPerKey: 2, rootReservedSlots: 2);
        Assert.True(d2.Allowed);
        Assert.Equal(WsAdmissionOutcome.Allow, d2.Outcome);
        Assert.Equal(-1, d2.EvictIndex);

        // root 本身同样受单 Key 上限约束，防单端无限建连
        var rootExisting = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("root", "root", T0, 1),
            new WsSessionDescriptor("root", "root", T0.AddSeconds(1), 2),
            new WsSessionDescriptor("key-duty", "duty", T0.AddSeconds(2), 3),
        };
        WsAdmissionDecision dRoot = WsSessionAdmissionPolicy.Evaluate(
            rootExisting, "root", "root", globalMaxSessions: 16, maxSessionsPerKey: 2, rootReservedSlots: 2);
        Assert.False(dRoot.Allowed);
        Assert.Equal(WsAdmissionOutcome.RejectPerKeyLimit, dRoot.Outcome);
        Assert.Equal(429, dRoot.RejectHttpStatus);
    }

    [Fact]
    public void RootReservedSlots_CannotBeConsumedByNonRoot_AndAllowRootImmediately()
    {
        // 全局 6 席，root 预留 2 席 => 非 root 最多占 4 席
        var existing = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("d1", "duty", T0, 1),
            new WsSessionDescriptor("d2", "duty", T0.AddSeconds(1), 2),
            new WsSessionDescriptor("d3", "duty", T0.AddSeconds(2), 3),
            new WsSessionDescriptor("d4", "duty", T0.AddSeconds(3), 4),
        };

        // 第 5 个 duty：触及非 root 上限 4，且无更低权限可淘汰 → 503 拒绝（保护 2 个 root 预留席位）
        WsAdmissionDecision dutyRejected = WsSessionAdmissionPolicy.Evaluate(
            existing, "d5", "duty", globalMaxSessions: 6, maxSessionsPerKey: 8, rootReservedSlots: 2);
        Assert.False(dutyRejected.Allowed);
        Assert.Equal(WsAdmissionOutcome.RejectCapacityFull, dutyRejected.Outcome);
        Assert.Equal(503, dutyRejected.RejectHttpStatus);

        // root 接入：直接使用预留名额，无需淘汰任何现有会话
        WsAdmissionDecision rootAllowed = WsSessionAdmissionPolicy.Evaluate(
            existing, "root", "root", globalMaxSessions: 6, maxSessionsPerKey: 8, rootReservedSlots: 2);
        Assert.True(rootAllowed.Allowed);
        Assert.Equal(WsAdmissionOutcome.Allow, rootAllowed.Outcome);
        Assert.Equal(-1, rootAllowed.EvictIndex);
    }

    [Fact]
    public void FullCapacity_EvictsLowestPrivilegeOldestSessionFirst_With1013AndReason()
    {
        // 全局 4 席，root 预留 1 席；已满：index 0 是较旧 admin，index 1 是较新 duty，index 2 是更旧 duty，index 3 是 root
        var existing = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("a1", "admin", T0, 1),
            new WsSessionDescriptor("d2", "duty", T0.AddSeconds(20), 2),
            new WsSessionDescriptor("d1", "duty", T0.AddSeconds(10), 3),
            new WsSessionDescriptor("root", "root", T0.AddSeconds(5), 4),
        };

        // root 接入（第 2 个 root 连接）：虽然 admin(index 0) 建连更早，但 duty 权限更低，应先淘汰最旧的 duty(index 2)
        WsAdmissionDecision rootEvictsDuty = WsSessionAdmissionPolicy.Evaluate(
            existing, "root", "root", globalMaxSessions: 4, maxSessionsPerKey: 8, rootReservedSlots: 1);
        Assert.True(rootEvictsDuty.Allowed);
        Assert.Equal(WsAdmissionOutcome.AllowWithEviction, rootEvictsDuty.Outcome);
        Assert.Equal(2, rootEvictsDuty.EvictIndex);
        Assert.Equal(1013, rootEvictsDuty.EvictCloseCode);
        Assert.False(string.IsNullOrWhiteSpace(rootEvictsDuty.EvictReason));

        // 两个 duty 同时刻建连时，按最小 Sequence 打破平局
        var tieExisting = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("d-late-seq", "duty", T0.AddSeconds(10), 99),
            new WsSessionDescriptor("d-early-seq", "duty", T0.AddSeconds(10), 12),
            new WsSessionDescriptor("a1", "admin", T0, 1),
        };
        WsAdmissionDecision tieDecision = WsSessionAdmissionPolicy.Evaluate(
            tieExisting, "admin2", "admin", globalMaxSessions: 4, maxSessionsPerKey: 8, rootReservedSlots: 1);
        Assert.True(tieDecision.Allowed);
        Assert.Equal(WsAdmissionOutcome.AllowWithEviction, tieDecision.Outcome);
        Assert.Equal(1, tieDecision.EvictIndex);
        Assert.Equal(1013, tieDecision.EvictCloseCode);
    }

    [Fact]
    public void FullCapacity_RootEvictsOldestAdminWhenNoDutyRemains_AndRejectsWhenAllRoot()
    {
        // 只剩 admin + root：root 满额时淘汰最旧 admin（index 1）
        var adminsAndRoot = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("a2", "admin", T0.AddSeconds(30), 1),
            new WsSessionDescriptor("a1", "admin", T0.AddSeconds(10), 2),
            new WsSessionDescriptor("root", "root", T0, 3),
        };

        WsAdmissionDecision d1 = WsSessionAdmissionPolicy.Evaluate(
            adminsAndRoot, "root", "root", globalMaxSessions: 3, maxSessionsPerKey: 8, rootReservedSlots: 1);
        Assert.True(d1.Allowed);
        Assert.Equal(WsAdmissionOutcome.AllowWithEviction, d1.Outcome);
        Assert.Equal(1, d1.EvictIndex);
        Assert.Equal(1013, d1.EvictCloseCode);

        // admin 接入时同级 admin 不可被淘汰，且 root 不可被淘汰 → 503 拒绝
        WsAdmissionDecision adminBlocked = WsSessionAdmissionPolicy.Evaluate(
            adminsAndRoot, "a3", "admin", globalMaxSessions: 3, maxSessionsPerKey: 8, rootReservedSlots: 1);
        Assert.False(adminBlocked.Allowed);
        Assert.Equal(WsAdmissionOutcome.RejectCapacityFull, adminBlocked.Outcome);
        Assert.Equal(503, adminBlocked.RejectHttpStatus);

        // 全是 root 且满额 → 无可淘汰对象 → 503 拒绝
        var allRoot = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("root", "root", T0, 1),
            new WsSessionDescriptor("root", "root", T0.AddSeconds(1), 2),
        };
        WsAdmissionDecision allRootBlocked = WsSessionAdmissionPolicy.Evaluate(
            allRoot, "root", "root", globalMaxSessions: 2, maxSessionsPerKey: 8, rootReservedSlots: 1);
        Assert.False(allRootBlocked.Allowed);
        Assert.Equal(WsAdmissionOutcome.RejectCapacityFull, allRootBlocked.Outcome);
        Assert.Equal(503, allRootBlocked.RejectHttpStatus);
    }

    [Fact]
    public void AdminCanEvictOldestDutyWhenNonRootCapFull_WhilePreservingRootReserve()
    {
        // 全局 5，root 预留 2 => 非 root 上限 3；当前 3 个 duty 占满非 root 席位
        var existing = new List<WsSessionDescriptor>
        {
            new WsSessionDescriptor("d-new", "duty", T0.AddSeconds(50), 3),
            new WsSessionDescriptor("d-old", "duty", T0.AddSeconds(10), 1),
            new WsSessionDescriptor("d-mid", "duty", T0.AddSeconds(30), 2),
        };

        // admin 接入：不可侵占 root 预留席位，但可以淘汰最旧的 duty（index 1）
        WsAdmissionDecision d = WsSessionAdmissionPolicy.Evaluate(
            existing, "ops-admin", "admin", globalMaxSessions: 5, maxSessionsPerKey: 8, rootReservedSlots: 2);
        Assert.True(d.Allowed);
        Assert.Equal(WsAdmissionOutcome.AllowWithEviction, d.Outcome);
        Assert.Equal(1, d.EvictIndex);
        Assert.Equal(1013, d.EvictCloseCode);
    }
}
