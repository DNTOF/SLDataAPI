// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using LabApi.Events.Arguments.PlayerEvents;
using Newtonsoft.Json.Linq;
using PlayerRoles;
using PlayerStatsSystem;
using SLDataAPI.Services;
using Player = LabApi.Features.Wrappers.Player;

namespace SLDataAPI.Capture;

/// <summary>
/// 命中部位统计游戏层桥接：订阅 LabAPI <c>PlayerEvents.Hurt</c>、协调
/// <see cref="HitboxFineHintPatch"/> 与纯逻辑 <see cref="HitboxStatsService"/>。
/// 独立于 <c>Plugin</c> 构造函数，不污染 15.0 兼容壳 IL。
/// </summary>
public static class HitboxStatsBridge
{
    public static readonly HitboxStatsService Service = new HitboxStatsService();

    private static bool _registered;

    private static bool IsEnabled => Plugin.Instance?.Config?.HitboxStatsEnabled ?? false;

    /// <summary>插件启用时调用：安装细分区 Harmony 补丁（启用时）并订阅受击事件。</summary>
    public static void Enable(bool enabled)
    {
        if (enabled)
            HitboxFineHintPatch.Init();

        if (!_registered)
        {
            LabApi.Events.Handlers.PlayerEvents.Hurt += OnPlayerHurt;
            _registered = true;
        }
    }

    /// <summary>配置热重载时调用：若由关闭切换为开启，按需初始化 Harmony 补丁。</summary>
    public static void OnConfigReloaded(bool enabled)
    {
        if (enabled)
            HitboxFineHintPatch.Init();
    }

    /// <summary>插件停用时调用：退订受击事件、卸载 Harmony 补丁并清空当前回合统计。</summary>
    public static void Disable()
    {
        if (_registered)
        {
            LabApi.Events.Handlers.PlayerEvents.Hurt -= OnPlayerHurt;
            _registered = false;
        }

        HitboxFineHintPatch.Shutdown();
        Service.Reset();
    }

    /// <summary>清空本局统计（等待玩家 / 回合开始时调用；回合结束不清空以便赛后查询）。</summary>
    public static void Reset() => Service.Reset();

    /// <summary>构建 <c>GET /get_hitbox_stats</c> JSON 快照（不触碰游戏主线程）。</summary>
    public static JObject BuildSnapshot(int? filterPlayerId, string? filterUserId, bool includeRecent)
    {
        bool enabled = IsEnabled;
        bool roundStarted = DataCollector.CachedData?.round_started ?? false;
        string fineCapture = HitboxFineHintPatch.GetStatus(enabled);
        return Service.BuildSnapshot(
            filterPlayerId: filterPlayerId,
            filterUserId: filterUserId,
            includeRecent: includeRecent,
            enabled: enabled,
            fineCaptureStatus: fineCapture,
            roundStarted: roundStarted);
    }

    /// <summary>构建 <c>/get_sl_data.hitbox_summary</c> 精简摘要（不触碰游戏主线程）。</summary>
    public static JObject BuildCompactSummary() => Service.BuildCompactSummary(IsEnabled);

    private static void OnPlayerHurt(PlayerHurtEventArgs ev)
    {
        try
        {
            if (!IsEnabled || ev == null)
                return;

            Player? victim = ev.Player;
            Player? attacker = ev.Attacker;
            if (victim == null || attacker == null)
                return;

            // 忽略自伤；允许假人（dummy）参与统计
            if (ReferenceEquals(attacker, victim) || ReferenceEquals(attacker.ReferenceHub, victim.ReferenceHub))
                return;

            if (ev.DamageHandler is not FirearmDamageHandler firearmHandler)
                return;

            // 仅统计人类受击者（排除 SCP、观察者、15.0 载具角色 DrivableChaosCar 等非人类角色）
            if (!victim.IsHuman)
                return;
            if (victim.ReferenceHub != null && !victim.ReferenceHub.IsHuman())
                return;
            if (HitboxStatsPolicy.IsExcludedVictimRole(victim.Role.ToString()))
                return;

            double damage = firearmHandler.TotalDamageDealt;
            if (!HitboxStatsPolicy.IsFinite(damage) || damage <= 0.0)
                return;

            HitboxCoarse coarse = MapCoarse(firearmHandler.Hitbox);
            HitboxFineHintPatch.TryTakeHint(firearmHandler, out HitboxFineHint? hint);

            var attackerKey = new HitboxPlayerKey(
                attacker.PlayerId,
                attacker.UserId,
                SanitizeNickname(attacker.Nickname));
            var victimKey = new HitboxPlayerKey(
                victim.PlayerId,
                victim.UserId,
                SanitizeNickname(victim.Nickname));

            Service.RecordHit(
                attackerKey,
                victimKey,
                firearmHandler.WeaponType.ToString(),
                damage,
                coarse,
                hint);
        }
        catch (Exception ex)
        {
            Log.Debug($"命中部位统计 Hurt 事件处理异常（忽略）: {ex.Message}");
        }
    }

    private static HitboxCoarse MapCoarse(HitboxType nativeType)
    {
        switch (nativeType)
        {
            case HitboxType.Headshot: return HitboxCoarse.Head;
            case HitboxType.Limb: return HitboxCoarse.Limb;
            default: return HitboxCoarse.Body;
        }
    }

    private static string SanitizeNickname(string? nickname) =>
        (nickname ?? "").Replace("\n", "").Replace("\r", "").Trim();
}
