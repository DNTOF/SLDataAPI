// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;

namespace SLDataAPI.Services;

/// <summary>
/// SCP:SL 15.0 座机电话状态反射探测（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 15.0 在 <c>Northwood.SCPSL.dll</c> 新增 <c>PlayerRoles.Voice.LandlinePhones.LandlineCallManager</c>，
/// 其静态只读字典 <c>SyncPhoneUsers</c>（<c>Dictionary&lt;ReferenceHub, float&gt;</c>）维护当前处于座机通话中的玩家。
/// 探测结果按进程级缓存：
///   - 14.x 下首次探测后进入快速不可用状态（单次 volatile 读即返回 <c>null</c>，零字典查表与零内存分配）；
///   - 15.0 下若为静态只读 <see cref="IDictionary"/> 字段则直接缓存字典引用，避免语音热路径（~100 包/秒/人）重复反射。
/// </summary>
public static class LandlineCallProbe
{
    public const string ManagerTypeName = "PlayerRoles.Voice.LandlinePhones.LandlineCallManager";
    public const string SyncPhoneUsersMemberName = "SyncPhoneUsers";

    // 0 = 未探测，1 = 不可用（14.x / 类型缺失），2 = 已缓存静态只读 IDictionary，3 = 已缓存 MemberInfo
    private static int _cacheState;
    private static IDictionary? _cachedStaticDict;
    private static MemberInfo? _cachedMember;
    private static readonly ConcurrentDictionary<Type, MethodInfo?> FallbackContainsKeyCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> FallbackCountCache = new();

    /// <summary>当前运行时是否探测到座机通话管理器的 <c>SyncPhoneUsers</c> 成员。</summary>
    public static bool IsAvailable => EnsureProbed() >= 2;

    /// <summary>
    /// 探测指定玩家（传入 <c>ReferenceHub</c>）是否正在使用座机电话通话。
    /// 不可用（14.x / 类型缺失 / 传入 null / 读取异常）时返回 <c>null</c>；可用时返回 <c>true</c> / <c>false</c>。
    /// 应在游戏主线程调用（避免与游戏更新字典并发修改）。
    /// </summary>
    public static bool? TryIsOnLandline(object? referenceHub)
    {
        if (referenceHub == null)
            return null;

        int state = EnsureProbed();
        if (state == 1)
            return null;

        if (state == 2)
            return EvaluateIsOnLandline(_cachedStaticDict, referenceHub);

        if (!ReflectionLookup.TryGetValue(_cachedMember, null, out object? dictObj))
            return null;

        return EvaluateIsOnLandline(dictObj, referenceHub);
    }

    /// <summary>探测当前正在使用座机电话的玩家数量；不可用时返回 <c>null</c>。</summary>
    public static int? TryGetActiveUserCount()
    {
        int state = EnsureProbed();
        if (state == 1)
            return null;

        if (state == 2)
            return EvaluateActiveUserCount(_cachedStaticDict);

        if (!ReflectionLookup.TryGetValue(_cachedMember, null, out object? dictObj))
            return null;

        return EvaluateActiveUserCount(dictObj);
    }

    /// <summary>纯逻辑可测核心：在给定 <c>SyncPhoneUsers</c> 容器对象上判断玩家是否在通话中。</summary>
    public static bool? EvaluateIsOnLandline(object? syncPhoneUsersObj, object? referenceHub)
    {
        if (syncPhoneUsersObj == null || referenceHub == null)
            return null;

        try
        {
            if (syncPhoneUsersObj is IDictionary dict)
                return dict.Contains(referenceHub);

            MethodInfo? containsKey = FallbackContainsKeyCache.GetOrAdd(
                syncPhoneUsersObj.GetType(),
                t =>
                {
                    MethodInfo? m = t.GetMethod("ContainsKey", BindingFlags.Public | BindingFlags.Instance);
                    return m != null && m.GetParameters().Length == 1 ? m : null;
                });
            if (containsKey != null)
            {
                object? res = containsKey.Invoke(syncPhoneUsersObj, new[] { referenceHub });
                if (res is bool b)
                    return b;
            }
        }
        catch
        {
            // 并发修改、键类型不匹配或已销毁对象：按不可用降级
        }

        return null;
    }

    /// <summary>纯逻辑可测核心：读取 <c>SyncPhoneUsers</c> 容器元素数；不可用时返回 <c>null</c>。</summary>
    public static int? EvaluateActiveUserCount(object? syncPhoneUsersObj)
    {
        if (syncPhoneUsersObj == null)
            return null;

        try
        {
            if (syncPhoneUsersObj is ICollection col)
                return col.Count;

            PropertyInfo? countProp = FallbackCountCache.GetOrAdd(
                syncPhoneUsersObj.GetType(),
                t =>
                {
                    PropertyInfo? p = t.GetProperty("Count", BindingFlags.Public | BindingFlags.Instance);
                    return p != null && p.GetIndexParameters().Length == 0 ? p : null;
                });
            if (countProp?.GetValue(syncPhoneUsersObj) is int c)
                return c;
        }
        catch
        {
            /* 忽略 */
        }

        return null;
    }

    /// <summary>从指定类型反射读取 <c>SyncPhoneUsers</c> 并判定（便于单元测试隔离，不污染全局查找缓存）。</summary>
    internal static bool? EvaluateFromManagerType(Type? managerType, object? referenceHub)
    {
        if (managerType == null || referenceHub == null)
            return null;

        MemberInfo? member = ReflectionLookup.FindMember(managerType, SyncPhoneUsersMemberName);
        if (!ReflectionLookup.TryGetValue(member, null, out object? dictObj))
            return null;

        return EvaluateIsOnLandline(dictObj, referenceHub);
    }

    /// <summary>重置探测缓存（仅单测使用）。</summary>
    internal static void ResetCacheForTests()
    {
        _cachedStaticDict = null;
        _cachedMember = null;
        Volatile.Write(ref _cacheState, 0);
    }

    private static int EnsureProbed()
    {
        int state = Volatile.Read(ref _cacheState);
        if (state != 0)
            return state;

        Type? managerType = ReflectionLookup.FindType(ManagerTypeName);
        MemberInfo? member = managerType != null
            ? ReflectionLookup.FindMember(managerType, SyncPhoneUsersMemberName)
            : null;

        if (member == null)
        {
            Volatile.Write(ref _cacheState, 1);
            return 1;
        }

        // 15.0 中 SyncPhoneUsers 为 public static readonly Dictionary<ReferenceHub, float>：
        // 静态只读字段引用永不变更，直接缓存 IDictionary 消除高频语音包热路径的反射开销。
        if (member is FieldInfo fi && fi.IsStatic && fi.IsInitOnly &&
            ReflectionLookup.TryGetValue(fi, null, out object? raw) &&
            raw is IDictionary dict)
        {
            _cachedStaticDict = dict;
            _cachedMember = member;
            Volatile.Write(ref _cacheState, 2);
            return 2;
        }

        _cachedMember = member;
        Volatile.Write(ref _cacheState, 3);
        return 3;
    }
}
