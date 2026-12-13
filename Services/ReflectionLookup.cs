// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SLDataAPI.Services;

/// <summary>
/// 按名称查找游戏类型 / 成员并缓存结果（包括“找不到”）。
/// 兼容 SCP:SL 14.x（<c>Assembly-CSharp</c> / <c>Assembly-CSharp-firstpass</c>）与
/// 15.0 拆包程序集（<c>Northwood.SCPSL</c> / <c>Northwood.Versioning</c> / <c>DigitalDust</c> 等）：
/// 传入旧版程序集限定名（如 <c>"GameCore.Version, Assembly-CSharp"</c>）或已迁移命名空间的类型名时，
/// 会自动剥离旧程序集后缀并在新旧游戏程序集中按优先级跨程序集解析；
/// 未来游戏版本删除或改名类型时，调用方得到 <c>null</c> 并安全降级，而不是抛出 <c>TypeLoadException</c>。
/// 纯 .NET 反射，无 Unity 依赖，可单测。
/// </summary>
public static class ReflectionLookup
{
    /// <summary>
    /// 游戏及框架程序集优先探测顺序（同时覆盖 15.0 拆包程序集与 14.x 旧程序集）。
    /// </summary>
    public static readonly string[] GameAssemblySearchOrder =
    {
        "Northwood.SCPSL",
        "Northwood.Versioning",
        "DigitalDust",
        "Northwood.Centrals",
        "Northwood.UnityTools",
        "Northwood.Snake",
        "SteamUtils",
        "Assembly-CSharp",
        "Assembly-CSharp-firstpass",
        "LabApi",
        "Mirror",
        "CommandSystem.Core",
        "NorthwoodLib",
    };

    // 14.x <-> 15.0 已确认发生命名空间迁移或包装类改名的类型双向映射表
    private static readonly Dictionary<string, string[]> MovedTypeAliases =
        new(StringComparer.Ordinal)
        {
            ["ItemType"] = new[] { "InventorySystem.Items.ItemType" },
            ["InventorySystem.Items.ItemType"] = new[] { "ItemType" },
            ["ItemCategory"] = new[] { "InventorySystem.Items.ItemCategory" },
            ["InventorySystem.Items.ItemCategory"] = new[] { "ItemCategory" },
            ["LabApi.Features.Wrappers.Scp914"] = new[] { "LabApi.Features.Wrappers.Scp914Room" },
            ["LabApi.Features.Wrappers.Scp914Room"] = new[] { "LabApi.Features.Wrappers.Scp914" },
            ["LabApi.Features.Wrappers.ParticleDisruptorItem"] = new[] { "LabApi.Features.Wrappers.ParticleDisruptorFirearm" },
            ["LabApi.Features.Wrappers.ParticleDisruptorFirearm"] = new[] { "LabApi.Features.Wrappers.ParticleDisruptorItem" },
            ["LabApi.Features.Wrappers.PocketDimension"] = new[] { "LabApi.Features.Wrappers.PocketDimensionRoom" },
            ["LabApi.Features.Wrappers.PocketDimensionRoom"] = new[] { "LabApi.Features.Wrappers.PocketDimension" },
            ["PlayerStatsSystem.TeslaDamageHandler"] = new[] { "_Scripts.Multiplayer_Core.PlayerStats.TeslaDamageHandler" },
            ["_Scripts.Multiplayer_Core.PlayerStats.TeslaDamageHandler"] = new[] { "PlayerStatsSystem.TeslaDamageHandler" },
            ["CentralServer"] = new[] { "Centrals.CentralServer" },
            ["Centrals.CentralServer"] = new[] { "CentralServer" },
            ["InventorySystem.Items.ItemIdentifier"] = new[] { "InventorySystem.Items.Identifiers.ItemIdentifier" },
            ["InventorySystem.Items.Identifiers.ItemIdentifier"] = new[] { "InventorySystem.Items.ItemIdentifier" },
            ["InventorySystem.Items.ItemSerialGenerator"] = new[] { "InventorySystem.Items.Identifiers.ItemSerialGenerator" },
            ["InventorySystem.Items.Identifiers.ItemSerialGenerator"] = new[] { "InventorySystem.Items.ItemSerialGenerator" },
            ["PlayerRoles.PlayableScps.HumanTracker.LastHumanTracker"] = new[] { "PlayerRoles.PlayableScps.Trackers.LastHumanTracker" },
            ["PlayerRoles.PlayableScps.Trackers.LastHumanTracker"] = new[] { "PlayerRoles.PlayableScps.HumanTracker.LastHumanTracker" },
            ["BreakableWindow"] = new[] { "MapGeneration.Spawnables.BreakableGlass" },
            ["MapGeneration.Spawnables.BreakableGlass"] = new[] { "BreakableWindow" },
            ["ItemTierFlags"] = new[] { "InventorySystem.Items.ItemFlags" },
            ["InventorySystem.Items.ItemFlags"] = new[] { "ItemTierFlags" },
            ["LightContainmentZoneDecontamination.DecontaminationController+DecontaminationStatus"] = new[] { "LightContainmentZoneDecontamination.DecontaminationStatus" },
            ["LightContainmentZoneDecontamination.DecontaminationStatus"] = new[] { "LightContainmentZoneDecontamination.DecontaminationController+DecontaminationStatus" },
            ["LightContainmentZoneDecontamination.DecontaminationController+DecontaminationPhase"] = new[] { "LightContainmentZoneDecontamination.DecontaminationPhase" },
            ["LightContainmentZoneDecontamination.DecontaminationPhase"] = new[] { "LightContainmentZoneDecontamination.DecontaminationController+DecontaminationPhase" },
            ["LightContainmentZoneDecontamination.DecontaminationController+DecontaminationPhase+PhaseFunction"] = new[] { "LightContainmentZoneDecontamination.PhaseFunction" },
            ["LightContainmentZoneDecontamination.PhaseFunction"] = new[] { "LightContainmentZoneDecontamination.DecontaminationController+DecontaminationPhase+PhaseFunction" },
        };

    private static readonly ConcurrentDictionary<string, Type?> Types = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, MemberInfo?> Members = new(StringComparer.Ordinal);

    /// <summary>查找次数（含缓存未命中），供单测确认缓存生效。</summary>
    internal static int ResolveCount;

    /// <summary>判断程序集短名称是否属于 15.0 拆分前的旧版游戏程序集。</summary>
    public static bool IsLegacySplitGameAssembly(string? assemblyShortName)
    {
        if (string.IsNullOrWhiteSpace(assemblyShortName))
            return false;
        string trimmed = assemblyShortName!.Trim();
        return string.Equals(trimmed, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "Assembly-CSharp-firstpass", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 拆解完整类型名或程序集限定名（例如 <c>"GameCore.Version, Assembly-CSharp, Version=0.0.0.0"</c>），
    /// 保留泛型参数方括号内部内容不误切，输出纯类型名与可选短程序集名。
    /// </summary>
    public static void ParseTypeQuery(string? rawName, out string typeName, out string? assemblyShortName)
    {
        typeName = "";
        assemblyShortName = null;
        if (string.IsNullOrWhiteSpace(rawName))
            return;

        string trimmed = rawName!.Trim();
        int bracketDepth = 0;
        int topLevelComma = -1;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '[')
            {
                bracketDepth++;
            }
            else if (c == ']' && bracketDepth > 0)
            {
                bracketDepth--;
            }
            else if (c == ',' && bracketDepth == 0)
            {
                topLevelComma = i;
                break;
            }
        }

        if (topLevelComma < 0)
        {
            typeName = trimmed;
            return;
        }

        typeName = trimmed.Substring(0, topLevelComma).Trim();
        string asmPart = trimmed.Substring(topLevelComma + 1).Trim();
        if (asmPart.Length == 0)
            return;

        int nextComma = asmPart.IndexOf(',');
        string shortName = (nextComma >= 0 ? asmPart.Substring(0, nextComma) : asmPart).Trim();
        if (shortName.Length > 0)
            assemblyShortName = shortName;
    }

    /// <summary>
    /// 展开候选完整类型名（原名优先，随后附加已知的 14.x ↔ 15.0 迁移别名）。
    /// </summary>
    public static IReadOnlyList<string> ExpandCandidateTypeNames(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return Array.Empty<string>();

        string clean = typeName!.Trim();
        if (MovedTypeAliases.TryGetValue(clean, out string[]? aliases) && aliases.Length > 0)
        {
            var list = new List<string>(1 + aliases.Length) { clean };
            for (int i = 0; i < aliases.Length; i++)
            {
                if (!string.Equals(aliases[i], clean, StringComparison.Ordinal))
                    list.Add(aliases[i]);
            }
            return list;
        }

        return new[] { clean };
    }

    /// <summary>
    /// 按完整类型名（或带旧程序集后缀的程序集限定名）在已加载程序集中查找（结果缓存，找不到也缓存为 null）。
    /// 当传入 <c>"Type, Assembly-CSharp"</c> 且原程序集已退化为空壳时，自动跨 15.0 新程序集重映射解析。
    /// </summary>
    public static Type? FindType(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return null;
        return Types.GetOrAdd(fullName, name =>
        {
            System.Threading.Interlocked.Increment(ref ResolveCount);
            try
            {
                var t = Type.GetType(name, throwOnError: false);
                if (t != null) return t;
                return ResolveTypeInAssemblies(name, AppDomain.CurrentDomain.GetAssemblies());
            }
            catch { /* 查找失败按缺失处理 */ }
            return null;
        });
    }

    /// <summary>
    /// 纯逻辑/可测试核心：在指定程序集集合内按优先级解析类型名（自动处理程序集限定后缀与 14.x ↔ 15.0 迁移别名）。
    /// </summary>
    public static Type? ResolveTypeInAssemblies(string? query, IEnumerable<Assembly?>? assemblies)
    {
        if (string.IsNullOrWhiteSpace(query) || assemblies == null)
            return null;

        ParseTypeQuery(query, out string typeName, out string? asmHint);
        if (string.IsNullOrWhiteSpace(typeName))
            return null;

        IReadOnlyList<string> candidates = ExpandCandidateTypeNames(typeName);
        if (candidates.Count == 0)
            return null;

        var loaded = new List<Assembly>();
        foreach (var asm in assemblies)
        {
            if (asm != null)
                loaded.Add(asm);
        }
        if (loaded.Count == 0)
            return null;

        var tried = new HashSet<Assembly>();

        // 1) 若指定了非旧拆包程序集，先查指定程序集
        if (!string.IsNullOrEmpty(asmHint))
        {
            for (int i = 0; i < loaded.Count; i++)
            {
                var asm = loaded[i];
                if (string.Equals(SafeShortName(asm), asmHint, StringComparison.OrdinalIgnoreCase))
                {
                    tried.Add(asm);
                    var hit = TryGetAnyType(asm, candidates);
                    if (hit != null) return hit;
                }
            }
        }

        // 2) 未指定程序集、或指定程序集为 14.x 旧拆包程序集（Assembly-CSharp / Assembly-CSharp-firstpass）时，
        //    按 15.0 与 14.x 游戏程序集优先级扫描
        if (string.IsNullOrEmpty(asmHint) || IsLegacySplitGameAssembly(asmHint))
        {
            for (int p = 0; p < GameAssemblySearchOrder.Length; p++)
            {
                string preferred = GameAssemblySearchOrder[p];
                for (int i = 0; i < loaded.Count; i++)
                {
                    var asm = loaded[i];
                    if (tried.Contains(asm))
                        continue;
                    if (!string.Equals(SafeShortName(asm), preferred, StringComparison.OrdinalIgnoreCase))
                        continue;

                    tried.Add(asm);
                    var hit = TryGetAnyType(asm, candidates);
                    if (hit != null) return hit;
                }
            }
        }

        // 3) 兜底扫描剩余全部已加载程序集
        for (int i = 0; i < loaded.Count; i++)
        {
            var asm = loaded[i];
            if (tried.Contains(asm))
                continue;
            tried.Add(asm);
            var hit = TryGetAnyType(asm, candidates);
            if (hit != null) return hit;
        }

        return null;
    }

    /// <summary>按顺序查找首个存在的类型（复用 <see cref="FindType"/> 缓存）。</summary>
    public static Type? FindFirstType(params string[] candidateNames)
    {
        if (candidateNames == null || candidateNames.Length == 0)
            return null;
        for (int i = 0; i < candidateNames.Length; i++)
        {
            string? name = candidateNames[i];
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var t = FindType(name!);
            if (t != null)
                return t;
        }
        return null;
    }

    /// <summary>查找公开/非公开的实例或静态属性/字段（缓存；自动沿基类链回退查找私有成员，跳过索引器）。</summary>
    public static MemberInfo? FindMember(Type? type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name)) return null;
        string typeKey = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
        string key = typeKey + "::" + name;
        return Members.GetOrAdd(key, _ =>
        {
            System.Threading.Interlocked.Increment(ref ResolveCount);
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.Instance | BindingFlags.Static;
            try
            {
                PropertyInfo? prop = TryGetNonIndexerProperty(type, name, flags);
                if (prop != null) return prop;

                FieldInfo? field = type.GetField(name, flags);
                if (field != null) return field;

                // .NET 反射默认不会在子类上返回基类声明的 private 成员，沿基类链显式补查
                Type? cur = type.BaseType;
                while (cur != null && cur != typeof(object))
                {
                    const BindingFlags declaredFlags = flags | BindingFlags.DeclaredOnly;
                    PropertyInfo? baseProp = TryGetNonIndexerProperty(cur, name, declaredFlags);
                    if (baseProp != null) return baseProp;

                    FieldInfo? baseField = cur.GetField(name, declaredFlags);
                    if (baseField != null) return baseField;

                    cur = cur.BaseType;
                }
            }
            catch { return null; }
            return null;
        });
    }

    /// <summary>
    /// 查找可安全用于 Harmony 补丁的非抽象具体方法：
    /// 1) 优先按 <paramref name="exactParamTypes"/> 精确匹配签名；
    /// 2) 若精确匹配失败且提供了 <paramref name="requiredPrefixParamTypes"/>，仅当存在唯一一个非抽象重载
    ///    满足前缀参数类型完全匹配且额外尾参全部为可选参数（<see cref="ParameterInfo.IsOptional"/>）时返回该重载，
    ///    避免因游戏新增可选尾参导致补丁静默失效，同时杜绝重载歧义或误补丁抽象方法。
    /// </summary>
    public static MethodInfo? FindConcreteMethod(
        Type? type,
        string methodName,
        Type[]? exactParamTypes,
        Type[]? requiredPrefixParamTypes = null,
        bool? isStatic = null)
    {
        if (type == null || string.IsNullOrEmpty(methodName))
            return null;

        BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                             (isStatic.HasValue
                                 ? (isStatic.Value ? BindingFlags.Static : BindingFlags.Instance)
                                 : (BindingFlags.Static | BindingFlags.Instance));

        try
        {
            if (exactParamTypes != null)
            {
                MethodInfo? exact = type.GetMethod(methodName, flags, null, exactParamTypes, null);
                if (exact != null && !exact.IsAbstract && (!isStatic.HasValue || exact.IsStatic == isStatic.Value))
                    return exact;
            }

            if (requiredPrefixParamTypes == null)
                return null;

            MethodInfo? matched = null;
            MethodInfo[] all = type.GetMethods(flags);
            for (int i = 0; i < all.Length; i++)
            {
                MethodInfo candidate = all[i];
                if (!string.Equals(candidate.Name, methodName, StringComparison.Ordinal))
                    continue;
                if (candidate.IsAbstract)
                    continue;
                if (isStatic.HasValue && candidate.IsStatic != isStatic.Value)
                    continue;

                ParameterInfo[] pars = candidate.GetParameters();
                if (pars.Length < requiredPrefixParamTypes.Length)
                    continue;

                bool ok = true;
                for (int p = 0; p < requiredPrefixParamTypes.Length; p++)
                {
                    if (pars[p].ParameterType != requiredPrefixParamTypes[p])
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok)
                    continue;

                for (int p = requiredPrefixParamTypes.Length; p < pars.Length; p++)
                {
                    if (!pars[p].IsOptional)
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok)
                    continue;

                if (matched != null)
                    return null; // 多个兼容重载存在歧义，宁可不补丁也不误补
                matched = candidate;
            }

            return matched;
        }
        catch
        {
            return null;
        }
    }

    private static PropertyInfo? TryGetNonIndexerProperty(Type type, string name, BindingFlags flags)
    {
        try
        {
            PropertyInfo? prop = type.GetProperty(name, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0)
                return prop;
        }
        catch (AmbiguousMatchException)
        {
            return type.GetProperties(flags)
                .FirstOrDefault(p => p.Name == name && p.GetIndexParameters().Length == 0);
        }
        return null;
    }

    /// <summary>按顺序查找首个存在的属性或字段（用于跨版本改名成员，如 ElapsedTime / ServerTime）。</summary>
    public static MemberInfo? FindFirstMember(Type? type, params string[] candidateNames)
    {
        if (type == null || candidateNames == null || candidateNames.Length == 0)
            return null;
        for (int i = 0; i < candidateNames.Length; i++)
        {
            string? name = candidateNames[i];
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var m = FindMember(type, name!);
            if (m != null)
                return m;
        }
        return null;
    }

    /// <summary>读取成员值；成员缺失或读取抛异常时返回 false（fail-closed）。target 为 null 表示静态成员。</summary>
    public static bool TryGetValue(MemberInfo? member, object? target, out object? value)
    {
        value = null;
        try
        {
            switch (member)
            {
                case PropertyInfo p when p.CanRead:
                    value = p.GetValue(target, null);
                    return true;
                case FieldInfo f:
                    value = f.GetValue(target);
                    return true;
            }
        }
        catch { /* 反射调用异常按不可用处理 */ }
        return false;
    }

    /// <summary>对象是否实现了指定完整名的接口（按名称比较，接口类型被删除时返回 false）。</summary>
    public static Type? GetImplementedInterface(object? obj, string interfaceFullName)
    {
        if (obj == null) return null;
        try
        {
            return obj.GetType().GetInterfaces().FirstOrDefault(i => i.FullName == interfaceFullName);
        }
        catch { return null; }
    }

    /// <summary>清空缓存（仅单测使用）。</summary>
    internal static void ResetForTests()
    {
        Types.Clear();
        Members.Clear();
        ResolveCount = 0;
    }

    private static string? SafeShortName(Assembly asm)
    {
        try { return asm.GetName().Name; }
        catch { return null; }
    }

    private static Type? TryGetAnyType(Assembly asm, IReadOnlyList<string> candidates)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            try
            {
                var t = asm.GetType(candidates[i], throwOnError: false);
                if (t != null) return t;
            }
            catch { /* 动态/损坏程序集：跳过 */ }
        }
        return null;
    }
}
