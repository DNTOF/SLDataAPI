// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Newtonsoft.Json;
using SLDataAPI.Data;

namespace SLDataAPI.Services;

/// <summary>
/// SCP-953 完整状态快照（用于 <c>/control/player/data</c> 的 <c>scp953</c> 扩展块）。
/// 无 Unity / LabAPI 依赖，纯逻辑与单元测试共用。
/// </summary>
public sealed class Scp953StateSnapshot
{
    public bool is_disguised { get; set; }
    public bool fully_disguised { get; set; }
    public bool fully_revealed { get; set; }
    public bool transitioning { get; set; }
    public double disguise_progress { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? disguise_role { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? disguise_name { get; set; }

    public bool inventory_enabled { get; set; }
    public bool has_stolen_nickname { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? stolen_nickname { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public int? stolen_unit_id { get; set; }

    public double essence { get; set; }
    public double max_essence { get; set; }
    public bool essence_regen_allowed { get; set; }
    public bool is_last_scp_standing { get; set; }
    public double drain_cooldown { get; set; }
    public bool flashbang_immunity { get; set; }
    public bool is_hunting { get; set; }
    public bool fox_hunt_fully_active { get; set; }
    public double fox_hunt_cooldown { get; set; }
    public bool bewitch_can_activate { get; set; }
    public double bewitch_cooldown { get; set; }
    public string pounce_state { get; set; } = "None";

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? grapple_decision { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? grappled_target_nickname { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? grappled_target_role { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public int? grappled_target_player_id { get; set; }

    /// <summary>生成用于 <c>/get_sl_data</c> 的精简摘要，避免轮询响应膨胀。</summary>
    public Scp953Summary ToSummary() => new Scp953Summary
    {
        is_disguised = is_disguised,
        disguise_role = disguise_role,
        essence = essence,
        max_essence = max_essence,
        is_hunting = is_hunting,
        pounce_state = pounce_state,
    };
}

/// <summary>
/// SCP:SL 15.0 <c>Scp953Role</c> 状态安全反射探测（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 反射元数据按具体 <see cref="Type"/> 进程级缓存，避免每次请求或每周期刷新重复查表；
/// 在 14.x 或非 <c>Scp953Role</c> 实例上零异常返回 <c>null</c>。
/// 应在游戏主线程调用（避免与游戏更新子例程状态并发竞争）。
/// </summary>
public static class Scp953StateProbe
{
    public const string RoleTypeFullName = "PlayerRoles.PlayableScps.Scp953.Scp953Role";
    public const string RoleTypeShortName = "Scp953Role";

    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed class RoleAccessors
    {
        public readonly MemberInfo? TargetDisguised;
        public readonly MemberInfo? FullyDisguised;
        public readonly MemberInfo? FullyRevealed;
        public readonly MemberInfo? CurDisguiseProcess;
        public readonly MemberInfo? TargetDisguiseSafe;
        public readonly MemberInfo? FlashbangImmunity;
        public readonly MemberInfo? SubroutineModule;

        public RoleAccessors(Type t)
        {
            TargetDisguised = FindInstanceMember(t, "TargetDisguised");
            FullyDisguised = FindInstanceMember(t, "FullyDisguised");
            FullyRevealed = FindInstanceMember(t, "FullyRevealed");
            CurDisguiseProcess = FindInstanceMember(t, "CurDisguiseProcess");
            TargetDisguiseSafe = FindInstanceMember(t, "TargetDisguiseSafe");
            FlashbangImmunity = FindInstanceMember(t, "FlashbangImmunity");
            SubroutineModule = FindInstanceMember(t, "SubroutineModule");
        }
    }

    private sealed class ProcessAccessors
    {
        public readonly MemberInfo? Target;
        public readonly MemberInfo? InProgress;
        public readonly MemberInfo? Progress;

        public ProcessAccessors(Type t)
        {
            Target = FindInstanceMember(t, "Target");
            InProgress = FindInstanceMember(t, "InProgress");
            Progress = FindInstanceMember(t, "Progress");
        }
    }

    private sealed class DisguiseAccessors
    {
        public readonly bool IsRevealForm;
        public readonly MemberInfo? TargetRole;
        public readonly MemberInfo? DisplayName;
        public readonly MemberInfo? InventoryEnabled;

        public DisguiseAccessors(Type t)
        {
            IsRevealForm = IsRevealFormType(t);
            TargetRole = FindInstanceMember(t, "TargetRole");
            DisplayName = FindInstanceMember(t, "DisplayName");
            InventoryEnabled = FindInstanceMember(t, "InventoryEnabled");
        }

        private static bool IsRevealFormType(Type? t)
        {
            while (t != null)
            {
                if (string.Equals(t.Name, "Scp953RevealForm", StringComparison.Ordinal))
                    return true;
                t = t.BaseType;
            }
            return false;
        }
    }

    private sealed class DisguiseControllerAccessors
    {
        public readonly MemberInfo? CurrentDisguise;
        public readonly MemberInfo? HasStolenNickname;
        public readonly MemberInfo? HasStolenUnitId;
        public readonly MemberInfo? StolenUnitId;
        public readonly MemberInfo? CurrentNickname;

        public DisguiseControllerAccessors(Type t)
        {
            CurrentDisguise = FindInstanceMember(t, "CurrentDisguise");
            HasStolenNickname = FindInstanceMember(t, "HasStolenNickname");
            HasStolenUnitId = FindInstanceMember(t, "HasStolenUnitId");
            StolenUnitId = FindInstanceMember(t, "StolenUnitId");
            CurrentNickname = FindInstanceMember(t, "CurrentNickname");
        }
    }

    private sealed class EssenceControllerAccessors
    {
        public readonly MemberInfo? Essence;
        public readonly MemberInfo? IsEssenceRegenerationAllowed;
        public readonly MemberInfo? IsLastScpStanding;
        public readonly MemberInfo? DrainCooldown;

        public EssenceControllerAccessors(Type t)
        {
            Essence = FindInstanceMember(t, "Essence");
            IsEssenceRegenerationAllowed = FindInstanceMember(t, "IsEssenceRegenerationAllowed");
            IsLastScpStanding = FindInstanceMember(t, "IsLastScpStanding");
            DrainCooldown = FindInstanceMember(t, "DrainCooldown");
        }
    }

    private sealed class StatAccessors
    {
        public readonly MemberInfo? CurValue;
        public readonly MemberInfo? MaxValue;

        public StatAccessors(Type t)
        {
            CurValue = FindInstanceMember(t, "CurValue");
            MaxValue = FindInstanceMember(t, "MaxValue");
        }
    }

    private sealed class FoxHuntAccessors
    {
        public readonly MemberInfo? IsHunting;
        public readonly MemberInfo? Cooldown;

        public FoxHuntAccessors(Type t)
        {
            IsHunting = FindInstanceMember(t, "IsHunting");
            Cooldown = FindInstanceMember(t, "Cooldown");
        }
    }

    private sealed class SmoothBoolAccessors
    {
        public readonly MemberInfo? TargetState;
        public readonly MemberInfo? FullyTrue;

        public SmoothBoolAccessors(Type t)
        {
            TargetState = FindInstanceMember(t, "TargetState");
            FullyTrue = FindInstanceMember(t, "FullyTrue");
        }
    }

    private sealed class CooldownAccessors
    {
        public readonly MemberInfo? Remaining;

        public CooldownAccessors(Type t)
        {
            Remaining = FindInstanceMember(t, "Remaining");
        }
    }

    private sealed class BewitchAccessors
    {
        public readonly MemberInfo? CanActivate;
        public readonly MemberInfo? Cooldown;

        public BewitchAccessors(Type t)
        {
            CanActivate = FindInstanceMember(t, "CanActivate");
            Cooldown = FindInstanceMember(t, "Cooldown");
        }
    }

    private sealed class PounceAccessors
    {
        public readonly MemberInfo? State;

        public PounceAccessors(Type t)
        {
            State = FindInstanceMember(t, "State");
        }
    }

    private sealed class GrappleAccessors
    {
        public readonly MemberInfo? GrappleDecision;
        public readonly MemberInfo? GrappledPlayerFootprint;

        public GrappleAccessors(Type t)
        {
            GrappleDecision = FindInstanceMember(t, "_grappleDecision") ?? FindInstanceMember(t, "GrappleDecision");
            GrappledPlayerFootprint = FindInstanceMember(t, "_grappledPlayerFootprint") ?? FindInstanceMember(t, "GrappledPlayerFootprint");
        }
    }

    private sealed class FootprintAccessors
    {
        public readonly MemberInfo? IsSet;
        public readonly MemberInfo? PlayerId;
        public readonly MemberInfo? Role;
        public readonly MemberInfo? Nickname;
        public readonly MemberInfo? DisplayName;

        public FootprintAccessors(Type t)
        {
            IsSet = FindInstanceMember(t, "IsSet");
            PlayerId = FindInstanceMember(t, "PlayerId");
            Role = FindInstanceMember(t, "Role");
            Nickname = FindInstanceMember(t, "Nickname");
            DisplayName = FindInstanceMember(t, "DisplayName");
        }
    }

    private static readonly ConcurrentDictionary<Type, RoleAccessors> RoleCache = new();
    private static readonly ConcurrentDictionary<Type, MemberInfo?> AllSubroutinesCache = new();
    private static readonly ConcurrentDictionary<Type, ProcessAccessors> ProcessCache = new();
    private static readonly ConcurrentDictionary<Type, DisguiseAccessors> DisguiseCache = new();
    private static readonly ConcurrentDictionary<Type, DisguiseControllerAccessors> DisguiseCtrlCache = new();
    private static readonly ConcurrentDictionary<Type, EssenceControllerAccessors> EssenceCtrlCache = new();
    private static readonly ConcurrentDictionary<Type, StatAccessors> StatCache = new();
    private static readonly ConcurrentDictionary<Type, FoxHuntAccessors> FoxHuntCache = new();
    private static readonly ConcurrentDictionary<Type, SmoothBoolAccessors> SmoothBoolCache = new();
    private static readonly ConcurrentDictionary<Type, CooldownAccessors> CooldownCache = new();
    private static readonly ConcurrentDictionary<Type, BewitchAccessors> BewitchCache = new();
    private static readonly ConcurrentDictionary<Type, PounceAccessors> PounceCache = new();
    private static readonly ConcurrentDictionary<Type, GrappleAccessors> GrappleCache = new();
    private static readonly ConcurrentDictionary<Type, FootprintAccessors> FootprintCache = new();

    /// <summary>判断给定对象是否属于 SCP-953 角色类型（支持真实游戏类型及单测替身）。</summary>
    public static bool IsScp953Role(object? roleBase)
    {
        if (roleBase == null)
            return false;

        Type? t = roleBase.GetType();
        while (t != null)
        {
            if (string.Equals(t.FullName, RoleTypeFullName, StringComparison.Ordinal) ||
                string.Equals(t.Name, RoleTypeShortName, StringComparison.Ordinal))
                return true;
            t = t.BaseType;
        }
        return false;
    }

    /// <summary>
    /// 从 <c>Scp953Role</c> 实例读取完整伪装、Essence 与技能状态快照；
    /// 非 SCP-953 角色、14.x 或读取失败时安全返回 <c>null</c>。
    /// </summary>
    public static Scp953StateSnapshot? TryRead(object? roleBase)
    {
        if (!IsScp953Role(roleBase))
            return null;

        try
        {
            Type roleType = roleBase!.GetType();
            RoleAccessors roleAcc = RoleCache.GetOrAdd(roleType, t => new RoleAccessors(t));

            var snap = new Scp953StateSnapshot
            {
                is_disguised = ReadBool(roleAcc.TargetDisguised, roleBase),
                fully_disguised = ReadBool(roleAcc.FullyDisguised, roleBase),
                fully_revealed = ReadBool(roleAcc.FullyRevealed, roleBase),
                flashbang_immunity = ReadBool(roleAcc.FlashbangImmunity, roleBase),
            };

            // 1. 伪装过渡进程（CurDisguiseProcess）
            object? procObj = ReadObj(roleAcc.CurDisguiseProcess, roleBase);
            object? disguiseObj = null;
            if (procObj != null)
            {
                ProcessAccessors procAcc = ProcessCache.GetOrAdd(procObj.GetType(), t => new ProcessAccessors(t));
                snap.transitioning = ReadBool(procAcc.InProgress, procObj);
                double rawProg = ReadDouble(procAcc.Progress, procObj, snap.transitioning ? 0.0 : 1.0);
                snap.disguise_progress = RoundClamped(rawProg, 0.0, 1.0, 2);
                disguiseObj = ReadObj(procAcc.Target, procObj);
            }
            else
            {
                snap.disguise_progress = 1.0;
            }

            if (disguiseObj == null)
                disguiseObj = ReadObj(roleAcc.TargetDisguiseSafe, roleBase);

            // 2. 子例程（DisguiseController / EssenceController / FoxHunt / Bewitch / Pounce / Grapple）
            object? disguiseCtrl = null;
            object? essenceCtrl = null;
            object? foxHunt = null;
            object? bewitch = null;
            object? pounce = null;
            object? grapple = null;

            object? subModule = ReadObj(roleAcc.SubroutineModule, roleBase);
            if (subModule != null)
            {
                MemberInfo? allMember = AllSubroutinesCache.GetOrAdd(
                    subModule.GetType(),
                    t => FindInstanceMember(t, "AllSubroutines"));
                if (ReadObj(allMember, subModule) is IEnumerable subs)
                {
                    foreach (object? sub in subs)
                    {
                        if (sub == null) continue;
                        string name = sub.GetType().Name;
                        if (disguiseCtrl == null && string.Equals(name, "Scp953DisguiseController", StringComparison.Ordinal))
                            disguiseCtrl = sub;
                        else if (essenceCtrl == null && string.Equals(name, "Scp953EssenceController", StringComparison.Ordinal))
                            essenceCtrl = sub;
                        else if (foxHunt == null && string.Equals(name, "Scp953FoxHuntAbility", StringComparison.Ordinal))
                            foxHunt = sub;
                        else if (bewitch == null && string.Equals(name, "Scp953BewitchAbility", StringComparison.Ordinal))
                            bewitch = sub;
                        else if (pounce == null && string.Equals(name, "Scp953PounceAbility", StringComparison.Ordinal))
                            pounce = sub;
                        else if (grapple == null && string.Equals(name, "Scp953GrappleHandler", StringComparison.Ordinal))
                            grapple = sub;
                    }
                }
            }

            // 3. 伪装控制器（窃取昵称 / 部队编号 / 当前伪装对象兜底）
            if (disguiseCtrl != null)
            {
                DisguiseControllerAccessors dcAcc = DisguiseCtrlCache.GetOrAdd(
                    disguiseCtrl.GetType(), t => new DisguiseControllerAccessors(t));

                if (disguiseObj == null)
                    disguiseObj = ReadObj(dcAcc.CurrentDisguise, disguiseCtrl);

                bool hasStolenNick = ReadBool(dcAcc.HasStolenNickname, disguiseCtrl);
                snap.has_stolen_nickname = hasStolenNick;
                if (hasStolenNick)
                {
                    string? nick = CleanOptionalString(ReadObj(dcAcc.CurrentNickname, disguiseCtrl)?.ToString());
                    if (nick != null)
                        snap.stolen_nickname = nick;
                }

                if (ReadBool(dcAcc.HasStolenUnitId, disguiseCtrl))
                {
                    object? unitRaw = ReadObj(dcAcc.StolenUnitId, disguiseCtrl);
                    if (unitRaw != null &&
                        GameEntityLogic.TryConvertFiniteDouble(unitRaw, out double unitVal) &&
                        unitVal >= int.MinValue && unitVal <= int.MaxValue)
                        snap.stolen_unit_id = (int)Math.Round(unitVal);
                }
            }

            // 4. 当前伪装目标详情
            if (disguiseObj != null)
            {
                DisguiseAccessors dAcc = DisguiseCache.GetOrAdd(disguiseObj.GetType(), t => new DisguiseAccessors(t));
                snap.inventory_enabled = ReadBool(dAcc.InventoryEnabled, disguiseObj);

                if (dAcc.IsRevealForm)
                {
                    // 15.0 Scp953Role.TargetDisguised 实现为 !(CurDisguiseProcess.Target is Scp953RevealForm)：
                    // 刚生成首帧或对象池重置后 CurDisguiseProcess.Target 为 null 时会误返 true，
                    // 而 TargetDisguiseSafe 已安全回退为 Scp953RevealForm，此处统一按显形形态校正，避免矛盾状态。
                    snap.is_disguised = false;
                    snap.fully_disguised = false;
                    snap.fully_revealed = !snap.transitioning;
                }
                else if (snap.is_disguised)
                {
                    string? targetRole = CleanOptionalString(ReadObj(dAcc.TargetRole, disguiseObj)?.ToString());
                    if (targetRole != null &&
                        !string.Equals(targetRole, "None", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(targetRole, "Scp953", StringComparison.OrdinalIgnoreCase))
                    {
                        snap.disguise_role = targetRole;
                    }

                    snap.disguise_name = CleanOptionalString(ReadObj(dAcc.DisplayName, disguiseObj)?.ToString());
                }
            }
            else if (snap.is_disguised)
            {
                // 未能解析到任何伪装目标对象（如未初始化的默认 CurDisguiseProcess），避免输出无目标的假伪装状态
                snap.is_disguised = false;
                snap.fully_disguised = false;
                snap.fully_revealed = !snap.transitioning;
            }

            // 5. Essence 控制器与 EssenceStat
            if (essenceCtrl != null)
            {
                EssenceControllerAccessors ecAcc = EssenceCtrlCache.GetOrAdd(
                    essenceCtrl.GetType(), t => new EssenceControllerAccessors(t));

                snap.essence_regen_allowed = ReadBool(ecAcc.IsEssenceRegenerationAllowed, essenceCtrl);
                snap.is_last_scp_standing = ReadBool(ecAcc.IsLastScpStanding, essenceCtrl);
                snap.drain_cooldown = RoundNonNegative(ReadDouble(ecAcc.DrainCooldown, essenceCtrl, 0.0), 1);

                object? essenceStat = ReadObj(ecAcc.Essence, essenceCtrl);
                if (essenceStat != null)
                {
                    StatAccessors sAcc = StatCache.GetOrAdd(essenceStat.GetType(), t => new StatAccessors(t));
                    snap.essence = RoundNonNegative(ReadDouble(sAcc.CurValue, essenceStat, 0.0), 1);
                    snap.max_essence = RoundNonNegative(ReadDouble(sAcc.MaxValue, essenceStat, 0.0), 1);
                }
            }

            // 6. FoxHunt 猎杀状态
            if (foxHunt != null)
            {
                FoxHuntAccessors fhAcc = FoxHuntCache.GetOrAdd(foxHunt.GetType(), t => new FoxHuntAccessors(t));
                object? huntingObj = ReadObj(fhAcc.IsHunting, foxHunt);
                if (huntingObj != null)
                {
                    SmoothBoolAccessors sbAcc = SmoothBoolCache.GetOrAdd(
                        huntingObj.GetType(), t => new SmoothBoolAccessors(t));
                    snap.is_hunting = ReadBool(sbAcc.TargetState, huntingObj);
                    snap.fox_hunt_fully_active = ReadBool(sbAcc.FullyTrue, huntingObj);
                }
                snap.fox_hunt_cooldown = ReadCooldownRemaining(ReadObj(fhAcc.Cooldown, foxHunt));
            }

            // 7. Bewitch 魅惑技能
            if (bewitch != null)
            {
                BewitchAccessors bwAcc = BewitchCache.GetOrAdd(bewitch.GetType(), t => new BewitchAccessors(t));
                snap.bewitch_can_activate = ReadBool(bwAcc.CanActivate, bewitch);
                snap.bewitch_cooldown = ReadCooldownRemaining(ReadObj(bwAcc.Cooldown, bewitch));
            }

            // 8. Pounce 扑击与 Grapple 擒拿状态
            if (pounce != null)
            {
                PounceAccessors pAcc = PounceCache.GetOrAdd(pounce.GetType(), t => new PounceAccessors(t));
                string? stateStr = CleanOptionalString(ReadObj(pAcc.State, pounce)?.ToString());
                if (stateStr != null)
                    snap.pounce_state = stateStr;
            }

            if (grapple != null && string.Equals(snap.pounce_state, "LandGrapple", StringComparison.Ordinal))
            {
                GrappleAccessors gAcc = GrappleCache.GetOrAdd(grapple.GetType(), t => new GrappleAccessors(t));
                snap.grapple_decision = CleanOptionalString(ReadObj(gAcc.GrappleDecision, grapple)?.ToString());

                object? fp = ReadObj(gAcc.GrappledPlayerFootprint, grapple);
                if (fp != null)
                {
                    FootprintAccessors fpAcc = FootprintCache.GetOrAdd(fp.GetType(), t => new FootprintAccessors(t));
                    if (ReadBool(fpAcc.IsSet, fp))
                    {
                        string? nick = CleanOptionalString(ReadObj(fpAcc.DisplayName, fp)?.ToString())
                            ?? CleanOptionalString(ReadObj(fpAcc.Nickname, fp)?.ToString());
                        if (nick != null && !string.Equals(nick, "(null)", StringComparison.Ordinal))
                            snap.grappled_target_nickname = nick;

                        string? role = CleanOptionalString(ReadObj(fpAcc.Role, fp)?.ToString());
                        if (role != null && !string.Equals(role, "None", StringComparison.OrdinalIgnoreCase))
                            snap.grappled_target_role = role;

                        object? pidRaw = ReadObj(fpAcc.PlayerId, fp);
                        if (pidRaw != null &&
                            GameEntityLogic.TryConvertFiniteDouble(pidRaw, out double pidVal) &&
                            pidVal > 0 && pidVal <= int.MaxValue)
                            snap.grappled_target_player_id = (int)Math.Round(pidVal);
                    }
                }
            }

            return snap;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>快速提取 SCP-953 当前伪装目标角色名（供回放采样使用，未伪装或非 953 时返回 <c>null</c>）。</summary>
    public static string? TryReadDisguiseRole(object? roleBase)
    {
        if (!IsScp953Role(roleBase))
            return null;

        try
        {
            RoleAccessors roleAcc = RoleCache.GetOrAdd(roleBase!.GetType(), t => new RoleAccessors(t));
            if (!ReadBool(roleAcc.TargetDisguised, roleBase))
                return null;

            object? disguiseObj = null;
            object? procObj = ReadObj(roleAcc.CurDisguiseProcess, roleBase);
            if (procObj != null)
            {
                ProcessAccessors procAcc = ProcessCache.GetOrAdd(procObj.GetType(), t => new ProcessAccessors(t));
                disguiseObj = ReadObj(procAcc.Target, procObj);
            }
            if (disguiseObj == null)
                disguiseObj = ReadObj(roleAcc.TargetDisguiseSafe, roleBase);

            if (disguiseObj == null)
                return null;

            DisguiseAccessors dAcc = DisguiseCache.GetOrAdd(disguiseObj.GetType(), t => new DisguiseAccessors(t));
            if (dAcc.IsRevealForm)
                return null;

            string? targetRole = CleanOptionalString(ReadObj(dAcc.TargetRole, disguiseObj)?.ToString());
            if (targetRole == null ||
                string.Equals(targetRole, "None", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(targetRole, "Scp953", StringComparison.OrdinalIgnoreCase))
                return null;

            return targetRole;
        }
        catch
        {
            return null;
        }
    }

    private static double ReadCooldownRemaining(object? cooldownObj)
    {
        if (cooldownObj == null)
            return 0.0;

        CooldownAccessors acc = CooldownCache.GetOrAdd(cooldownObj.GetType(), t => new CooldownAccessors(t));
        return RoundNonNegative(ReadDouble(acc.Remaining, cooldownObj, 0.0), 1);
    }

    private static MemberInfo? FindInstanceMember(Type type, string name)
    {
        Type? cur = type;
        while (cur != null && cur != typeof(object))
        {
            PropertyInfo? p = cur.GetProperty(name, AnyInstance | BindingFlags.DeclaredOnly);
            if (p != null && p.GetIndexParameters().Length == 0)
                return p;
            FieldInfo? f = cur.GetField(name, AnyInstance | BindingFlags.DeclaredOnly);
            if (f != null)
                return f;
            cur = cur.BaseType;
        }
        return null;
    }

    private static object? ReadObj(MemberInfo? member, object target)
    {
        if (member == null)
            return null;
        try
        {
            return member switch
            {
                PropertyInfo p => p.GetValue(target, null),
                FieldInfo f => f.GetValue(target),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool ReadBool(MemberInfo? member, object target) =>
        ReadObj(member, target) is bool b && b;

    private static double ReadDouble(MemberInfo? member, object target, double fallback)
    {
        object? raw = ReadObj(member, target);
        return GameEntityLogic.TryConvertFiniteDouble(raw, out double v) ? v : fallback;
    }

    private static double RoundNonNegative(double val, int digits)
    {
        if (double.IsNaN(val) || double.IsInfinity(val) || val < 0.0)
            return 0.0;
        double r = Math.Round(val, digits, MidpointRounding.AwayFromZero);
        return r == 0.0 ? 0.0 : r;
    }

    private static double RoundClamped(double val, double min, double max, int digits)
    {
        if (double.IsNaN(val) || double.IsInfinity(val))
            return min;
        if (val < min) val = min;
        if (val > max) val = max;
        double r = Math.Round(val, digits, MidpointRounding.AwayFromZero);
        return r == 0.0 ? 0.0 : r;
    }

    private static string? CleanOptionalString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        string cleaned = raw!.Replace("\r", "").Replace("\n", "").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }
}
