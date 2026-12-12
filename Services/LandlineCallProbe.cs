// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Reflection;

namespace SLDataAPI.Services;

/// <summary>
/// SCP:SL 15.0 座机电话状态反射探测（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 15.0 在 <c>Northwood.SCPSL.dll</c> 新增 <c>PlayerRoles.Voice.LandlinePhones.LandlineCallManager</c>，
/// 其静态字典 <c>SyncPhoneUsers</c>（<c>Dictionary&lt;ReferenceHub, float&gt;</c>）维护当前处于座机通话中的玩家。
/// 14.x 或该成员不可用时所有探测方法返回 <c>null</c>，调用方据此省略字段，绝不报错或改变 14.x 接口结构。
/// </summary>
public static class LandlineCallProbe
{
    public const string ManagerTypeName = "PlayerRoles.Voice.LandlinePhones.LandlineCallManager";
    public const string SyncPhoneUsersMemberName = "SyncPhoneUsers";

    /// <summary>当前运行时是否探测到座机通话管理器的 <c>SyncPhoneUsers</c> 成员。</summary>
    public static bool IsAvailable => ResolveSyncPhoneUsersMember() != null;

    /// <summary>
    /// 探测指定玩家（传入 <c>ReferenceHub</c>）是否正在使用座机电话通话。
    /// 不可用（14.x / 类型缺失 / 传入 null / 读取异常）时返回 <c>null</c>；可用时返回 <c>true</c> / <c>false</c>。
    /// 应在游戏主线程调用（避免与游戏更新字典并发修改）。
    /// </summary>
    public static bool? TryIsOnLandline(object? referenceHub)
    {
        if (referenceHub == null)
            return null;

        MemberInfo? member = ResolveSyncPhoneUsersMember();
        if (member == null)
            return null;

        if (!ReflectionLookup.TryGetValue(member, null, out object? dictObj))
            return null;

        return EvaluateIsOnLandline(dictObj, referenceHub);
    }

    /// <summary>探测当前正在使用座机电话的玩家数量；不可用时返回 <c>null</c>。</summary>
    public static int? TryGetActiveUserCount()
    {
        MemberInfo? member = ResolveSyncPhoneUsersMember();
        if (member == null)
            return null;

        if (!ReflectionLookup.TryGetValue(member, null, out object? dictObj))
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

            MethodInfo? containsKey = syncPhoneUsersObj.GetType().GetMethod(
                "ContainsKey",
                BindingFlags.Public | BindingFlags.Instance);
            if (containsKey != null && containsKey.GetParameters().Length == 1)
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

            PropertyInfo? countProp = syncPhoneUsersObj.GetType().GetProperty(
                "Count",
                BindingFlags.Public | BindingFlags.Instance);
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

    private static MemberInfo? ResolveSyncPhoneUsersMember()
    {
        Type? managerType = ReflectionLookup.FindType(ManagerTypeName);
        if (managerType == null)
            return null;

        return ReflectionLookup.FindMember(managerType, SyncPhoneUsersMemberName);
    }
}
