// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PlayerRoles;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerStatsSystem;
using SLDataAPI.Services;
using UnityEngine;

namespace SLDataAPI.Capture;

/// <summary>
/// 命中细分区采集 Harmony 前置补丁（独立 Harmony 实例，与 <see cref="CommandOutputCapture"/> 互不影响）。
///
/// 在 <c>HitboxIdentity.Damage(float, DamageHandlerBase, Vector3)</c> 执行前捕获
/// 受击 Hitbox 名称、索引、相对身高比例与受击者局部横向偏移，以当前 <see cref="DamageHandlerBase"/>
/// 实例为键存入 <see cref="ConditionalWeakTable{TKey, TValue}"/>，供随后的
/// <c>PlayerEvents.Hurt</c> 读取并消费；任何未消费的句柄会随 GC 自动回收，零泄漏。
///
/// 失败安全：目标方法缺失或 Patch 抛异常时仅记录一次 WARN 并降级为 <c>unavailable</c>，
/// 原生粗分区统计与插件其余功能继续正常运行。
/// </summary>
public static class HitboxFineHintPatch
{
    public const string HarmonyId = "com.dntof.sldataapi.hitbox";

    private static readonly object StateLock = new object();
    private static readonly object HintLock = new object();

    private static ConditionalWeakTable<DamageHandlerBase, HitboxFineHint> _hints =
        new ConditionalWeakTable<DamageHandlerBase, HitboxFineHint>();

    private static Harmony? _harmony;
    private static volatile bool _initialized;
    private static volatile bool _patched;

    public static bool IsPatched => _patched;

    /// <summary>返回对外公开的 <c>fine_capture</c> 状态：<c>disabled</c> / <c>active</c> / <c>unavailable</c>。</summary>
    public static string GetStatus(bool enabled)
    {
        if (!enabled)
            return "disabled";
        return _patched ? "active" : "unavailable";
    }

    /// <summary>安装 Harmony 前置补丁（幂等；多次调用仅初始化一次）。</summary>
    public static void Init()
    {
        lock (StateLock)
        {
            if (_initialized)
                return;
            _initialized = true;

            try
            {
                Type[] damageArgs = { typeof(float), typeof(DamageHandlerBase), typeof(Vector3) };
                MethodInfo? target = ReflectionLookup.FindConcreteMethod(
                    typeof(HitboxIdentity),
                    "Damage",
                    damageArgs,
                    requiredPrefixParamTypes: damageArgs,
                    isStatic: false);

                if (target == null)
                {
                    Log.Warn("未找到 HitboxIdentity.Damage(float, DamageHandlerBase, Vector3)，细分区采集不可用，将仅提供原生粗分区统计。");
                    _patched = false;
                    return;
                }

                MethodInfo? prefix = typeof(HitboxFineHintPatch).GetMethod(
                    nameof(OnDamagePrefix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (prefix == null)
                {
                    Log.Warn("未找到细分区采集前置方法，细分区采集不可用，将仅提供原生粗分区统计。");
                    _patched = false;
                    return;
                }

                _harmony = new Harmony(HarmonyId);
                _harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                _patched = true;
                Log.Debug("命中细分区采集 Harmony 前置已就绪。");
            }
            catch (Exception ex)
            {
                Log.Warn($"命中细分区采集初始化失败，将仅提供原生粗分区统计: {ex.Message}");
                if (_harmony != null)
                {
                    try { _harmony.UnpatchAll(HarmonyId); } catch { /* 忽略清理异常 */ }
                    _harmony = null;
                }
                _patched = false;
            }
        }
    }

    /// <summary>卸载独立 Harmony 补丁并清空提示表（在 <c>Plugin.Disable</c> 调用）。</summary>
    public static void Shutdown()
    {
        lock (StateLock)
        {
            if (_harmony != null)
            {
                try { _harmony.UnpatchAll(HarmonyId); }
                catch { /* 卸载期间异常忽略 */ }
                _harmony = null;
            }
            _patched = false;
            _initialized = false;
        }

        lock (HintLock)
        {
            _hints = new ConditionalWeakTable<DamageHandlerBase, HitboxFineHint>();
        }
    }

    /// <summary>取出并移除指定伤害处理器关联的细分区提示。</summary>
    public static bool TryTakeHint(DamageHandlerBase? handler, out HitboxFineHint? hint)
    {
        hint = null;
        if (handler == null)
            return false;

        lock (HintLock)
        {
            if (_hints.TryGetValue(handler, out hint))
            {
                _hints.Remove(handler);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 从受击 <see cref="HitboxIdentity"/> 与精确命中点构造细分区提示（供 Harmony 前置与 15.0
    /// <c>PlayerEvents.HitregApplyingDamage</c> 备选路径共用）。非人类或被排除角色返回 <c>null</c>。
    /// </summary>
    internal static HitboxFineHint? TryBuildHint(HitboxIdentity? hitbox, Vector3 exactPos)
    {
        if (hitbox == null)
            return null;

        CharacterModel? model = hitbox.CharacterModel;
        if (model == null)
            return null;

        ReferenceHub? victimHub = model.OwnerHub;
        if (victimHub == null || !victimHub.IsHuman())
            return null;
        if (HitboxStatsPolicy.IsExcludedVictimRole(victimHub.GetRoleId().ToString()))
            return null;

        string hitboxName = hitbox.name ?? "";
        int hitboxIndex = -1;
        try
        {
            hitboxIndex = hitbox.Index;
        }
        catch
        {
            hitboxIndex = -1;
        }

        double heightRatio = double.NaN;
        try { heightRatio = ComputeHeightRatio(model, exactPos); }
        catch { heightRatio = double.NaN; }

        double lateralMeters = double.NaN;
        try { lateralMeters = ComputeLateralMeters(model, exactPos); }
        catch { lateralMeters = double.NaN; }

        return new HitboxFineHint(hitboxName, hitboxIndex, heightRatio, lateralMeters);
    }

    /// <summary>
    /// Harmony 前置：对应 <c>HitboxIdentity.Damage(float damage, DamageHandlerBase handler, Vector3 exactPos)</c>。
    /// 必须永不抛异常、始终返回 <c>true</c>（不拦截游戏原有伤害流程）。
    /// </summary>
    private static bool OnDamagePrefix(HitboxIdentity __instance, DamageHandlerBase __1, Vector3 __2)
    {
        try
        {
            Config? cfg = Plugin.Instance?.Config;
            if (cfg == null || !cfg.HitboxStatsEnabled)
                return true;
#if SCPSL15
            // 仅在 LabAPI 1.2 原生事件路径实际处于激活态时跳过 Harmony 前置；
            // 若配置开启但原生事件订阅失败并回退至 Harmony，IsHitregEventActive 为 false，此处将继续正常采集。
            if (HitboxStatsBridge.IsHitregEventActive)
                return true;
#endif

            if (__instance == null || __1 is not FirearmDamageHandler)
                return true;

            HitboxFineHint? hint = TryBuildHint(__instance, __2);
            if (hint == null)
                return true;

            lock (HintLock)
            {
                _hints.Remove(__1);
                _hints.Add(__1, hint);
            }
        }
        catch
        {
            // 前置补丁绝不可向游戏主流程抛出异常
        }

        return true;
    }

    private static double ComputeHeightRatio(CharacterModel model, Vector3 exactPos)
    {
        if (!IsFinite(exactPos.y))
            return double.NaN;

        HitboxIdentity[]? hitboxes = model.Hitboxes;
        if (hitboxes == null || hitboxes.Length == 0)
            return double.NaN;

        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        bool anyBounds = false;

        for (int i = 0; i < hitboxes.Length; i++)
        {
            HitboxIdentity? hb = hitboxes[i];
            if (hb == null)
                continue;

            Collider[]? colliders = hb.TargetColliders;
            if (colliders == null)
                continue;

            for (int j = 0; j < colliders.Length; j++)
            {
                Collider? col = colliders[j];
                if (col == null || !col.enabled)
                    continue;

                Bounds b = col.bounds;
                // 跳过已退化的零体积碰撞体，避免原点 (0,0,0) 污染垂直包络
                if (b.size.sqrMagnitude <= 1e-8f)
                    continue;

                if (b.min.y < minY) minY = b.min.y;
                if (b.max.y > maxY) maxY = b.max.y;
                anyBounds = true;
            }
        }

        if (!anyBounds || !IsFinite(minY) || !IsFinite(maxY))
            return double.NaN;

        double span = (double)maxY - minY;
        if (span <= 0.05)
            return double.NaN;

        double ratio = ((double)exactPos.y - minY) / span;
        if (!HitboxStatsPolicy.IsFinite(ratio))
            return double.NaN;

        if (ratio < 0.0) return 0.0;
        if (ratio > 1.0) return 1.0;
        return ratio;
    }

    private static double ComputeLateralMeters(CharacterModel model, Vector3 exactPos)
    {
        if (!IsFinite(exactPos.x) || !IsFinite(exactPos.y) || !IsFinite(exactPos.z))
            return double.NaN;

        Transform? tr = model.CachedTransform;
        if (tr == null)
            tr = model.transform;
        if (tr == null)
            return double.NaN;

        Vector3 local = tr.InverseTransformPoint(exactPos);
        return IsFinite(local.x) ? (double)local.x : double.NaN;
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
