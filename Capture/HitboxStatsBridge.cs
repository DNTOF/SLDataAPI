// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
#if SCPSL15
using System.Collections.Generic;
using System.Reflection;
#endif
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
#if SCPSL15
    private static readonly HitboxFineEventQueue HitregHintQueue = new HitboxFineEventQueue();
    // volatile：BuildSnapshot 与 HitboxFineHintPatch.OnDamagePrefix 读取，ConfigureFineCapture/Disable 在主线程修改
    private static volatile bool _hitregEventRegistered;
    private static readonly PropertyInfo? BuckshotActivePatternProp =
        typeof(InventorySystem.Items.Firearms.Modules.BuckshotHitreg)
            .GetProperty("ActivePattern", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>当前是否实际处于 LabAPI 1.2 <c>PlayerEvents.HitregApplyingDamage</c> 激活状态（订阅失败回退时为 false）。</summary>
    internal static bool IsHitregEventActive => _hitregEventRegistered;
#endif

    private static bool IsEnabled => Plugin.Instance?.Config?.HitboxStatsEnabled ?? false;

    /// <summary>插件启用时调用：按配置初始化细分区采集路径并订阅受击事件。</summary>
    public static void Enable(bool enabled, bool useLabApiHitregEvent = false)
    {
        ConfigureFineCapture(enabled, useLabApiHitregEvent);

        if (!_registered)
        {
            LabApi.Events.Handlers.PlayerEvents.Hurt += OnPlayerHurt;
            _registered = true;
        }
    }

    /// <summary>配置热重载时调用：按需初始化或切换细分区采集路径。</summary>
    public static void OnConfigReloaded(bool enabled, bool useLabApiHitregEvent = false)
    {
        ConfigureFineCapture(enabled, useLabApiHitregEvent);
    }

    /// <summary>插件停用时调用：退订受击事件、卸载细分区采集并清空当前回合统计。</summary>
    public static void Disable()
    {
        if (_registered)
        {
            try { LabApi.Events.Handlers.PlayerEvents.Hurt -= OnPlayerHurt; }
            catch { /* 退订异常兜底忽略 */ }
            _registered = false;
        }

#if SCPSL15
        DisableHitregEventCapture();
#endif

        HitboxFineHintPatch.Shutdown();
        Service.Reset();
    }

    /// <summary>清空本局统计（等待玩家 / 回合开始时调用；回合结束不清空以便赛后查询）。</summary>
    public static void Reset()
    {
#if SCPSL15
        HitregHintQueue.Clear();
#endif
        Service.Reset();
    }

    /// <summary>构建 <c>GET /get_hitbox_stats</c> JSON 快照（不触碰游戏主线程）。</summary>
    public static JObject BuildSnapshot(int? filterPlayerId, string? filterUserId, bool includeRecent)
    {
        bool enabled = IsEnabled;
        bool roundStarted = DataCollector.CachedData?.round_started ?? false;
        string fineCapture = ResolveFineCaptureStatus(enabled);
        return Service.BuildSnapshot(
            filterPlayerId: filterPlayerId,
            filterUserId: filterUserId,
            includeRecent: includeRecent,
            enabled: enabled,
            fineCaptureStatus: fineCapture,
            roundStarted: roundStarted);
    }

    private static void ConfigureFineCapture(bool enabled, bool useLabApiHitregEvent)
    {
        if (!enabled)
        {
#if SCPSL15
            DisableHitregEventCapture();
#endif
            return;
        }

#if SCPSL15
        if (useLabApiHitregEvent)
        {
            if (!_hitregEventRegistered)
            {
                try
                {
                    LabApi.Events.Handlers.PlayerEvents.HitregApplyingDamage += OnHitregApplyingDamage;
                    _hitregEventRegistered = true;
                    // 仅在原生事件订阅成功后卸载 Harmony 补丁，避免订阅失败时双路径全灭
                    if (HitboxFineHintPatch.IsPatched)
                        HitboxFineHintPatch.Shutdown();
                    Log.Info("枪械命中细分区已切换至 LabAPI 1.2 原生事件路径（PlayerEvents.HitregApplyingDamage）。");
                    return;
                }
                catch (Exception ex)
                {
                    _hitregEventRegistered = false;
                    Log.Warn($"订阅 PlayerEvents.HitregApplyingDamage 失败，回退至 Harmony 细分区路径: {ex.Message}");
                }
            }
            else
            {
                if (HitboxFineHintPatch.IsPatched)
                    HitboxFineHintPatch.Shutdown();
                return;
            }
        }

        DisableHitregEventCapture();
#else
        _ = useLabApiHitregEvent;
#endif
        HitboxFineHintPatch.Init();
    }

    private static string ResolveFineCaptureStatus(bool enabled)
    {
        if (!enabled)
            return "disabled";
#if SCPSL15
        if (_hitregEventRegistered)
            return "active";
#endif
        return HitboxFineHintPatch.GetStatus(enabled);
    }

#if SCPSL15
    private static void DisableHitregEventCapture()
    {
        if (_hitregEventRegistered)
        {
            try { LabApi.Events.Handlers.PlayerEvents.HitregApplyingDamage -= OnHitregApplyingDamage; }
            catch { /* LabAPI 1.2 LabEvent.Remove 异常兜底忽略 */ }
            _hitregEventRegistered = false;
        }
        HitregHintQueue.Clear();
    }

    /// <summary>
    /// LabAPI 1.2 原生细分区备选路径：在 <c>HitscanHitregModuleBase.ServerApplyDamage</c>
    /// 逐条调用 <c>IDestructible.Damage</c> 前，采集每个命中 <see cref="HitboxIdentity"/> 的骨骼名称与几何提示。
    /// 同步镜像游戏底层前置过滤（排除 <c>DisruptorHitregModule</c>、攻击者物品消耗阻塞、已死亡/无敌/出生保护受击者，
    /// 以及 <c>BuckshotHitreg</c> 单目标 <c>MaxHits</c> 上限），避免不会触发 <c>FirearmDamageHandler</c> 的
    /// 命中产生幻影条目污染队列。
    /// </summary>
    private static void OnHitregApplyingDamage(PlayerHitregApplyingDamageEventArgs ev)
    {
        try
        {
            if (!IsEnabled || ev == null || !ev.IsAllowed)
                return;

            // DisruptorHitregModule 产出 DisruptorDamageHandler（非 FirearmDamageHandler），不会被 OnPlayerHurt 消费
            if (ev.HitregModuleBase is InventorySystem.Items.Firearms.Modules.DisruptorHitregModule)
                return;

            ReferenceHub? attackerHub = ev.Player?.ReferenceHub;
            if (attackerHub == null)
                return;

            if (attackerHub.interCoordinator != null &&
                attackerHub.interCoordinator.AnyBlocker(Interactables.BlockedInteraction.ItemConsumption))
                return;

            var destructibles = ev.HitscanResult?.Destructibles;
            if (destructibles == null || destructibles.Count == 0)
                return;

            int buckshotMaxHits = 0;
            Dictionary<uint, int>? buckshotCounter = null;
            if (ev.HitregModuleBase is InventorySystem.Items.Firearms.Modules.BuckshotHitreg buckshot)
            {
                buckshotMaxHits = ReadBuckshotMaxHits(buckshot);
                if (buckshotMaxHits > 0)
                    buckshotCounter = new Dictionary<uint, int>();
            }

            uint attackerNetId = attackerHub.netId;
            for (int i = 0; i < destructibles.Count; i++)
            {
                var pair = destructibles[i];
                if (pair.Destructible is not HitboxIdentity hitbox)
                    continue;

                // 直接经空安全链读取 CharacterModel?.OwnerHub，避免 CharacterModel 为 null 时 HitboxIdentity.TargetHub 抛 NRE 中断整次散弹遍历
                ReferenceHub? victimHub = hitbox.CharacterModel?.OwnerHub;
                if (victimHub == null || ReferenceEquals(attackerHub, victimHub))
                    continue;

                uint victimNetId = victimHub.netId;
                if (buckshotCounter != null)
                {
                    int used = buckshotCounter.TryGetValue(victimNetId, out int cur) ? cur : 0;
                    if (used >= buckshotMaxHits)
                        continue;
                    buckshotCounter[victimNetId] = used + 1;
                }

                // 镜像 HitscanHitregModuleBase.ServerApplyDestructibleDamage 与 PlayerStats.DealDamage 早退条件
                if (!victimHub.IsAlive())
                    continue;
                if (victimHub.characterClassManager != null && victimHub.characterClassManager.GodMode)
                    continue;
                if (victimHub.playerEffectsController != null &&
                    victimHub.playerEffectsController.TryGetEffect<CustomPlayerEffects.SpawnProtected>(out var sp) &&
                    sp != null && sp.IsEnabled)
                    continue;

                HitboxFineHint? hint = HitboxFineHintPatch.TryBuildHint(hitbox, pair.Hit.point);
                if (hint != null)
                    HitregHintQueue.Enqueue(attackerNetId, victimNetId, hint, MapCoarse(hitbox.HitboxType));
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"命中细分区 HitregApplyingDamage 事件处理异常（忽略）: {ex.Message}");
        }
    }

    private static int ReadBuckshotMaxHits(InventorySystem.Items.Firearms.Modules.BuckshotHitreg buckshot)
    {
        try
        {
            if (BuckshotActivePatternProp?.GetValue(buckshot, null) is InventorySystem.Items.Firearms.Modules.Misc.BuckshotSettings active &&
                active.MaxHits > 0)
                return active.MaxHits;
        }
        catch { /* 忽略，回退 BasePattern */ }

        try { return buckshot.BasePattern.MaxHits; }
        catch { return 0; }
    }
#endif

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

            HitboxCoarse coarse = MapCoarse(firearmHandler.Hitbox);
            HitboxFineHint? hint = null;
#if SCPSL15
            // 先于 damage <= 0 早退消费队首匹配提示：友伤关闭 / 极限衰减致零伤时 Hurt 仍会触发，
            // 若提前 return 而不消费，会遗留幻影条目错配到后续射击。
            if (_hitregEventRegistered && attacker.ReferenceHub != null && victim.ReferenceHub != null)
                HitregHintQueue.TryDequeue(attacker.ReferenceHub.netId, victim.ReferenceHub.netId, coarse, out hint);
#endif

            double damage = firearmHandler.TotalDamageDealt;
            if (!HitboxStatsPolicy.IsFinite(damage) || damage <= 0.0)
                return;

            if (hint == null)
                HitboxFineHintPatch.TryTakeHint(firearmHandler, out hint);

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
