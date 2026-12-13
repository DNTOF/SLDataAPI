// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace SLDataAPI.Services;

/// <summary>
/// 伤害处理器结构化摘要（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
/// </summary>
public sealed class DamageCauseInfo
{
    /// <summary>游戏底层伤害处理器短类名（如 <c>Scp953DamageHandler</c>、<c>TeslaDamageHandler</c>、<c>FirearmDamageHandler</c>）。</summary>
    public string HandlerType { get; }

    /// <summary>稳定死因代码（如 <c>scp953</c>、<c>tesla</c>、<c>firearm</c>、<c>warhead</c>、<c>unknown</c>）。</summary>
    public string CauseCode { get; }

    /// <summary>细分死因代码（如 SCP-953 的 <c>slash</c>/<c>pounce</c>/<c>grappled</c>，电门的 <c>player_triggering</c>/<c>scp079</c>/<c>scp2176</c>/<c>custom</c>；无细分时为空串）。</summary>
    public string DetailCode { get; }

    /// <summary>服务端原始日志描述（已清洗换行，缺失为空串）。</summary>
    public string ServerLogsText { get; }

    public DamageCauseInfo(string handlerType, string causeCode, string detailCode, string serverLogsText)
    {
        HandlerType = handlerType;
        CauseCode = causeCode;
        DetailCode = detailCode;
        ServerLogsText = serverLogsText;
    }
}

/// <summary>
/// SCP:SL 15.0 新增伤害处理器（<c>Scp953DamageHandler</c>、位于 <c>_Scripts.Multiplayer_Core.PlayerStats</c> 的
/// <c>TeslaDamageHandler</c>）及通用 <c>DamageHandlerBase</c> 分类与死亡原因解析辅助。
/// 反射元数据按具体 <see cref="Type"/> 进程级缓存；14.x 与 15.0 共用且安全降级。
/// </summary>
public static class ScpSl15DamageInfo
{
    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed class HandlerAccessors
    {
        public readonly MemberInfo? ServerLogsText;
        public readonly MemberInfo? DamageType;
        public readonly MemberInfo? TriggerReason;

        public HandlerAccessors(Type t)
        {
            ServerLogsText = FindInstanceMember(t, "ServerLogsText");
            DamageType = FindInstanceMember(t, "DamageType");
            TriggerReason = FindInstanceMember(t, "TriggerReason");
        }
    }

    private static readonly ConcurrentDictionary<Type, HandlerAccessors> AccessorCache = new();

    /// <summary>解析任意 <c>DamageHandlerBase</c> 实例为稳定死因摘要（传入 <c>null</c> 返回 <c>unknown</c>）。</summary>
    public static DamageCauseInfo DescribeDamageHandler(object? damageHandler)
    {
        if (damageHandler == null)
            return new DamageCauseInfo("", "unknown", "", "");

        try
        {
            Type t = damageHandler.GetType();
            string typeName = t.Name;
            HandlerAccessors acc = AccessorCache.GetOrAdd(t, type => new HandlerAccessors(type));
            string logsText = CleanText(ReadObj(acc.ServerLogsText, damageHandler)?.ToString());

            if (string.Equals(typeName, "Scp953DamageHandler", StringComparison.Ordinal))
            {
                string detail = NormalizeScp953Detail(ReadObj(acc.DamageType, damageHandler)?.ToString());
                return new DamageCauseInfo(typeName, "scp953", detail, logsText);
            }

            if (string.Equals(typeName, "TeslaDamageHandler", StringComparison.Ordinal))
            {
                string detail = NormalizeTeslaDetail(ReadObj(acc.TriggerReason, damageHandler)?.ToString());
                return new DamageCauseInfo(typeName, "tesla", detail, logsText);
            }

            string causeCode = MapStandardHandlerCauseCode(typeName);
            return new DamageCauseInfo(typeName, causeCode, "", logsText);
        }
        catch
        {
            return new DamageCauseInfo("", "unknown", "", "");
        }
    }

    /// <summary>结合 <see cref="Localization.DamageCauseText"/> 产出当前语言的死亡原因文本，未命中映射时回退原始日志或类名。</summary>
    public static string FormatLocalizedDeathCause(DamageCauseInfo info)
    {
        if (info == null)
            return "";

        string localized = Localization.DamageCauseText(info.CauseCode, info.DetailCode);
        if (!string.IsNullOrEmpty(localized) &&
            !string.Equals(localized, info.CauseCode, StringComparison.Ordinal))
        {
            return localized;
        }

        if (!string.IsNullOrEmpty(info.ServerLogsText))
            return info.ServerLogsText;

        if (!string.IsNullOrEmpty(localized))
            return localized;

        return info.HandlerType;
    }

    /// <summary>规整 <c>Scp953DamageType</c> 枚举名到稳定小写细分代码。</summary>
    public static string NormalizeScp953Detail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        return raw!.Trim() switch
        {
            "Slash" or "slash" => "slash",
            "Pounce" or "pounce" => "pounce",
            "Grappled" or "grappled" => "grappled",
            "None" or "none" => "",
            var other => other.ToLowerInvariant(),
        };
    }

    /// <summary>规整 <c>TeslaGate.TriggerReason</c> 枚举名到稳定小写细分代码。</summary>
    public static string NormalizeTeslaDetail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        return raw!.Trim() switch
        {
            "PlayerTriggering" or "playertriggering" or "player_triggering" => "player_triggering",
            "Scp079" or "scp079" => "scp079",
            "Scp2176" or "scp2176" => "scp2176",
            "Custom" or "custom" => "custom",
            "None" or "none" => "",
            var other => other.ToLowerInvariant(),
        };
    }

    private static string MapStandardHandlerCauseCode(string typeName) => typeName switch
    {
        "FirearmDamageHandler" => "firearm",
        "WarheadDamageHandler" => "warhead",
        "ExplosionDamageHandler" => "explosion",
        "MicroHidDamageHandler" => "micro_hid",
        "JailbirdDamageHandler" => "jailbird",
        "DisruptorDamageHandler" => "disruptor",
        "Scp018DamageHandler" => "scp018",
        "Scp049DamageHandler" => "scp049",
        "Scp096DamageHandler" => "scp096",
        "Scp939DamageHandler" => "scp939",
        "Scp3114DamageHandler" => "scp3114",
        "ScpDamageHandler" => "scp",
        "RecontainmentDamageHandler" => "recontainment",
        "UniversalDamageHandler" => "universal",
        "CustomReasonDamageHandler" => "custom",
        _ => string.IsNullOrWhiteSpace(typeName) ? "unknown" : typeName.ToLowerInvariant(),
    };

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

    private static string CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        return raw!.Replace("\r", "").Replace("\n", " ").Trim();
    }
}
