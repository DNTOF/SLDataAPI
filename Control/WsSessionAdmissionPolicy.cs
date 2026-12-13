// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Auth;
using SLDataAPI.Services;

namespace SLDataAPI.Control;

/// <summary>活跃 <c>/ws/control</c> 会话的准入描述快照（纯逻辑，无 Socket / LabAPI 依赖）。</summary>
public readonly struct WsSessionDescriptor
{
    public string KeyId { get; }
    public string Template { get; }
    public int PrivilegeRank { get; }
    public DateTime ConnectedAtUtc { get; }
    public long Sequence { get; }

    public bool IsRoot => PrivilegeRank >= WsSessionAdmissionPolicy.RankRoot;

    public WsSessionDescriptor(string keyId, string template, DateTime connectedAtUtc, long sequence)
    {
        KeyId = keyId ?? "";
        Template = template ?? "";
        PrivilegeRank = WsSessionAdmissionPolicy.GetPrivilegeRank(Template);
        ConnectedAtUtc = connectedAtUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(connectedAtUtc, DateTimeKind.Utc)
            : connectedAtUtc.ToUniversalTime();
        Sequence = sequence;
    }
}

/// <summary>新连接准入与淘汰判定结果类别。</summary>
public enum WsAdmissionOutcome
{
    /// <summary>直接允许接入，无需淘汰既有会话。</summary>
    Allow = 0,
    /// <summary>满额后淘汰指定最旧低权限会话并允许新连接接入。</summary>
    AllowWithEviction = 1,
    /// <summary>单 Key 并发会话数已达上限，拒绝新连接（HTTP 429）。</summary>
    RejectPerKeyLimit = 2,
    /// <summary>全局连接池或非 root 席位已满且无可淘汰的低权限会话，拒绝新连接（HTTP 503）。</summary>
    RejectCapacityFull = 3,
}

/// <summary><see cref="WsSessionAdmissionPolicy.Evaluate"/> 的完整决策结果。</summary>
public readonly struct WsAdmissionDecision
{
    public WsAdmissionOutcome Outcome { get; }
    public bool Allowed => Outcome == WsAdmissionOutcome.Allow || Outcome == WsAdmissionOutcome.AllowWithEviction;
    public int EvictIndex { get; }
    public int EvictCloseCode { get; }
    public string EvictReason { get; }
    public int RejectHttpStatus { get; }
    public string RejectErrorCode { get; }
    public string RejectMessage { get; }

    private WsAdmissionDecision(
        WsAdmissionOutcome outcome,
        int evictIndex,
        int evictCloseCode,
        string evictReason,
        int rejectHttpStatus,
        string rejectErrorCode,
        string rejectMessage)
    {
        Outcome = outcome;
        EvictIndex = evictIndex;
        EvictCloseCode = evictCloseCode;
        EvictReason = evictReason;
        RejectHttpStatus = rejectHttpStatus;
        RejectErrorCode = rejectErrorCode;
        RejectMessage = rejectMessage;
    }

    public static WsAdmissionDecision AllowDirect() =>
        new WsAdmissionDecision(WsAdmissionOutcome.Allow, -1, 0, "", 200, "", "");

    public static WsAdmissionDecision AllowEvicting(int evictIndex, int closeCode, string reason) =>
        new WsAdmissionDecision(WsAdmissionOutcome.AllowWithEviction, evictIndex, closeCode, reason, 200, "", "");

    public static WsAdmissionDecision RejectPerKey(int perKeyLimit) =>
        new WsAdmissionDecision(
            WsAdmissionOutcome.RejectPerKeyLimit,
            -1,
            0,
            "",
            429,
            Localization.CodeTooManyRequests,
            Localization.F(
                "该 API Key 的控制 WebSocket 并发会话数已达上限（上限 {0}）",
                "Control WebSocket per-key concurrent session limit reached (max {0})",
                perKeyLimit));

    public static WsAdmissionDecision RejectCapacity(int globalLimit, bool incomingIsRoot, int rootReserved)
    {
        string msg = !incomingIsRoot && rootReserved > 0
            ? Localization.F(
                "控制 WebSocket 非 root 连接席位已满（全局上限 {0}，其中 {1} 个名额预留给 root）",
                "Control WebSocket non-root capacity reached (global max {0}, with {1} slot(s) reserved for root)",
                globalLimit, rootReserved)
            : Localization.F(
                "控制 WebSocket 连接数已满（上限 {0}）",
                "Control WebSocket connection limit reached (max {0})",
                globalLimit);

        return new WsAdmissionDecision(
            WsAdmissionOutcome.RejectCapacityFull,
            -1,
            0,
            "",
            503,
            Localization.CodeServiceUnavailable,
            msg);
    }
}

/// <summary>
/// <c>/ws/control</c> 并发会话准入、单 Key 上限、root 预留名额与满额淘汰选择策略（纯逻辑，无 Unity / LabAPI 依赖）。
///
/// 规则：
///   1. 权限分级：duty / 自定义模板（0） &lt; admin（1） &lt; root（2）；
///   2. 单 Key 并发上限：<c>ws_control_max_sessions_per_key</c>（默认 8，钳制 1..32），同 Key 触顶拒绝新连接（429）；
///   3. root 预留名额：全局连接池始终为 <c>root</c> 预留 <see cref="DefaultRootReservedSlots"/> 个席位，非 root 会话总数不得挤占预留名额；
///   4. 满额淘汰：当新连接未超单 Key 上限但触及全局/非 root 席位上限时，从既有会话中筛选权限严格低于新连接的候选集合，
///      按「权限等级最低优先 → 建连时间最早优先 → 序号最小优先」选出唯一淘汰对象（关闭码 1013 并说明原因）；
///      若无可淘汰的低权限会话则拒绝新连接（503）。
/// </summary>
public static class WsSessionAdmissionPolicy
{
    public const int RankDuty = 0;
    public const int RankAdmin = 1;
    public const int RankRoot = 2;

    public const int DefaultMaxSessionsPerKey = 8;
    public const int MaxSessionsPerKeyUpperBound = 32;
    public const int DefaultGlobalMaxSessions = 16;
    public const int GlobalMaxSessionsUpperBound = 32;
    public const int DefaultRootReservedSlots = 2;

    /// <summary>满额淘汰既有低权限会话时发送的 WebSocket 关闭码（1013 Try Again Later）。</summary>
    public const int EvictionCloseCode = 1013;

    /// <summary>钳制单 Key 并发会话上限（≤0 取默认值 8，上限 32）。</summary>
    public static int ClampMaxSessionsPerKey(int configured)
    {
        if (configured <= 0)
            return DefaultMaxSessionsPerKey;
        return configured > MaxSessionsPerKeyUpperBound ? MaxSessionsPerKeyUpperBound : configured;
    }

    /// <summary>结合单 Key 上限与 root 预留名额计算全局并发会话上限（不小于默认 16，不超过 32）。</summary>
    public static int ComputeGlobalMaxSessions(int clampedPerKeyLimit, int rootReservedSlots = DefaultRootReservedSlots)
    {
        int minForReserve = Math.Max(1, clampedPerKeyLimit) + Math.Max(0, rootReservedSlots);
        int cap = Math.Max(DefaultGlobalMaxSessions, minForReserve);
        return cap > GlobalMaxSessionsUpperBound ? GlobalMaxSessionsUpperBound : cap;
    }

    /// <summary>返回模板对应的权限等级（duty=0 &lt; admin=1 &lt; root=2）。</summary>
    public static int GetPrivilegeRank(string? template)
    {
        if (RootKeyPolicy.IsRootTemplate(template))
            return RankRoot;
        if (string.Equals((template ?? "").Trim(), "admin", StringComparison.OrdinalIgnoreCase))
            return RankAdmin;
        return RankDuty;
    }

    /// <summary>
    /// 评估新入 <c>/ws/control</c> 会话的准入与淘汰决策。
    /// </summary>
    public static WsAdmissionDecision Evaluate(
        IReadOnlyList<WsSessionDescriptor>? existingSessions,
        string incomingKeyId,
        string incomingTemplate,
        int globalMaxSessions = DefaultGlobalMaxSessions,
        int maxSessionsPerKey = DefaultMaxSessionsPerKey,
        int rootReservedSlots = DefaultRootReservedSlots)
    {
        int globalCap = Math.Max(1, globalMaxSessions);
        int perKeyCap = Math.Max(1, maxSessionsPerKey);
        int reserve = Math.Max(0, Math.Min(rootReservedSlots, globalCap));
        int nonRootCap = globalCap - reserve;

        int incomingRank = GetPrivilegeRank(incomingTemplate);
        bool incomingIsRoot = incomingRank >= RankRoot;
        string normalizedIncomingKey = (incomingKeyId ?? "").Trim();

        int totalCount = existingSessions?.Count ?? 0;
        int sameKeyCount = 0;
        int nonRootCount = 0;

        if (existingSessions != null)
        {
            for (int i = 0; i < existingSessions.Count; i++)
            {
                WsSessionDescriptor s = existingSessions[i];
                if (string.Equals(s.KeyId, normalizedIncomingKey, StringComparison.OrdinalIgnoreCase))
                    sameKeyCount++;
                if (!s.IsRoot)
                    nonRootCount++;
            }
        }

        // 1. 单 Key 并发会话上限优先判定
        if (sameKeyCount >= perKeyCap)
            return WsAdmissionDecision.RejectPerKey(perKeyCap);

        // 2. 全局连接数与 root 预留名额判定
        bool needsEviction = incomingIsRoot
            ? totalCount >= globalCap
            : (totalCount >= globalCap || nonRootCount >= nonRootCap);

        if (!needsEviction)
            return WsAdmissionDecision.AllowDirect();

        // 3. 满额时仅允许淘汰权限严格低于新连接的最旧低权限会话
        int victimIndex = SelectEvictionVictimIndex(existingSessions, incomingRank);
        if (victimIndex >= 0)
        {
            string reason = incomingIsRoot
                ? Localization.T(
                    "控制通道连接池已满，当前低权限会话已为 root 会话让出席位",
                    "Control channel capacity reached; lower-privilege session evicted for incoming root session")
                : Localization.T(
                    "控制通道连接池已满，当前低权限会话已为更高权限会话让出席位",
                    "Control channel capacity reached; lower-privilege session evicted for higher-privilege session");
            return WsAdmissionDecision.AllowEvicting(victimIndex, EvictionCloseCode, reason);
        }

        return WsAdmissionDecision.RejectCapacity(globalCap, incomingIsRoot, reserve);
    }

    /// <summary>
    /// 从既有会话中挑选淘汰对象索引：仅考虑 <c>PrivilegeRank &lt; incomingRank</c> 的低权限会话，
    /// 优先选权限等级最低者，同等级中选建连时间最早（时间相同按序号最小）者；无候选返回 -1。
    /// </summary>
    public static int SelectEvictionVictimIndex(IReadOnlyList<WsSessionDescriptor>? existingSessions, int incomingRank)
    {
        if (existingSessions == null || existingSessions.Count == 0)
            return -1;

        int bestIndex = -1;
        WsSessionDescriptor best = default;

        for (int i = 0; i < existingSessions.Count; i++)
        {
            WsSessionDescriptor candidate = existingSessions[i];
            if (candidate.PrivilegeRank >= incomingRank)
                continue;

            if (bestIndex < 0 || IsBetterEvictionCandidate(candidate, best))
            {
                bestIndex = i;
                best = candidate;
            }
        }

        return bestIndex;
    }

    private static bool IsBetterEvictionCandidate(WsSessionDescriptor candidate, WsSessionDescriptor currentBest)
    {
        if (candidate.PrivilegeRank != currentBest.PrivilegeRank)
            return candidate.PrivilegeRank < currentBest.PrivilegeRank;
        if (candidate.ConnectedAtUtc != currentBest.ConnectedAtUtc)
            return candidate.ConnectedAtUtc < currentBest.ConnectedAtUtc;
        return candidate.Sequence < currentBest.Sequence;
    }
}
