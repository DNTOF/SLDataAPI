// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>
/// SCP:SL 15.0 / LabAPI 1.2 新增低频 WebSocket 事件载荷构造器（纯逻辑，无 Unity / LabAPI 依赖，可单测）。
/// 统一规整浮点非有限值、空字符串与枚举列表，且绝不包含 IP 等敏感字段。
/// </summary>
public static class WsEvent15Payloads
{
    /// <summary>构造 CASSIE 播报生命周期事件载荷（queued / played / finished / cancelled）。</summary>
    public static JObject BuildCassieAnnouncement(
        string? content,
        float priority,
        bool playBackground,
        float glitchScale)
    {
        return new JObject
        {
            ["content"] = content ?? "",
            ["priority"] = SanitizeFloat(priority, digits: 3),
            ["play_background"] = playBackground,
            ["glitch_scale"] = SanitizeFloat(glitchScale, digits: 3),
        };
    }

    /// <summary>构造 SCP-079 扫描事件载荷（scan_started / scan_successful / scan_failed）。</summary>
    public static JObject BuildScp079Scan(
        IEnumerable<string?>? teams,
        IEnumerable<string?>? zones)
    {
        return new JObject
        {
            ["teams"] = ToCleanArray(teams),
            ["zones"] = ToCleanArray(zones),
        };
    }

    /// <summary>构造 SCP-079 信号丢失状态变更载荷。</summary>
    public static JObject BuildScp079LostSignal(bool lost, float lockoutDuration)
    {
        double clamped = SanitizeFloat(lockoutDuration, digits: 2);
        if (clamped < 0.0)
            clamped = 0.0;

        return new JObject
        {
            ["lost"] = lost,
            ["lockout_duration"] = clamped,
        };
    }

    /// <summary>构造 SCP-096 攻击事件载荷（player / door / window）。</summary>
    public static JObject BuildScp096Attack(
        string? attackType,
        bool? isTracked = null,
        string? doorName = null)
    {
        var o = new JObject
        {
            ["attack_type"] = attackType ?? "",
        };
        if (isTracked.HasValue)
            o["is_tracked"] = isTracked.Value;
        if (doorName != null)
            o["door"] = doorName;
        return o;
    }

    /// <summary>构造 SCP-106 攻击玩家事件载荷。</summary>
    public static JObject BuildScp106Attack(bool isTraumatized, bool isCorroding)
    {
        return new JObject
        {
            ["is_traumatized"] = isTraumatized,
            ["is_corroding"] = isCorroding,
        };
    }

    /// <summary>构造 15.0 投掷门禁卡开门事件载荷（thrown_keycard_interacted_door）。</summary>
    public static JObject BuildThrownKeycardDoor(
        string? doorName,
        string? keycardType,
        string? roomName = null)
    {
        var o = new JObject
        {
            ["door"] = doorName?.Trim() ?? "",
            ["keycard_type"] = keycardType?.Trim() ?? "",
        };
        if (!string.IsNullOrWhiteSpace(roomName))
            o["room"] = roomName!.Trim();
        return o;
    }

    private static double SanitizeFloat(float value, int digits)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return 0.0;
        return Math.Round((double)value, digits);
    }

    private static JArray ToCleanArray(IEnumerable<string?>? items)
    {
        var arr = new JArray();
        if (items == null)
            return arr;

        foreach (string? item in items)
        {
            if (string.IsNullOrWhiteSpace(item))
                continue;
            arr.Add(item!.Trim());
        }
        return arr;
    }
}
