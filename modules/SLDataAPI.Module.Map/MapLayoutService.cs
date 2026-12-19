// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Reflection;
using SLDataAPI.Services;
using UnityEngine;

namespace SLDataAPI.Map;

/// <summary>
/// 地图布局采集与缓存。
///
/// 说明（重要）：SCP:SL 的 LCZ/HCZ 每回合布局随机，由回合种子决定。
/// 本项目**不逆向游戏的种子生成算法**（房间权重/连接图/随机数流极其复杂，
/// 逐帧复刻不可维护），而是从游戏运行时直接读取已摆放好的房间
/// （MapGeneration.RoomIdentifier.AllRoomIdentifiers —— 游戏自己按种子摆好的结果），
/// 效果与"从种子还原"完全一致：每回合开始事件触发重新采集，布局自动更新。
/// WebUI 侧用方块/拐角等固定素材按房间形状拼出 2D 地图。
///
/// 采集必须在 Unity 主线程（触碰 Transform/Bounds）；读取缓存可在任意线程。
/// </summary>
public static class MapLayoutService
{
    private static readonly object Lock = new object();
    private static object? _cachedLayout;
    private static int _captureFailures;

    // WorldspaceBounds / Name / Zone / Shape 在游戏程序集里是 internal 成员，
    // 编译期不可直接访问，用反射读取（运行时可用，字段/属性名随游戏版本兜底）。
    private static readonly Type RoomIdType = typeof(global::MapGeneration.RoomIdentifier);
    private static readonly FieldInfo? NameField =
        RoomIdType.GetField("Name", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? ZoneField =
        RoomIdType.GetField("Zone", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? ShapeField =
        RoomIdType.GetField("Shape", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? GridScaleField =
        RoomIdType.GetField("GridScale", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly PropertyInfo? BoundsProp =
        RoomIdType.GetProperty("WorldspaceBounds", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly PropertyInfo? MainCoordsProp =
        RoomIdType.GetProperty("MainCoords", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? MainCoordsBackingField =
        RoomIdType.GetField("<MainCoords>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly PropertyInfo? NotAlignedWithGridProp =
        RoomIdType.GetProperty("NotAlignedWithGrid", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>回合开始/等待玩家事件调用（主线程）：采集本回合布局。
    /// 失败时自动重试（每 5 秒，最多 12 次）——新装服务器/自定义地图下
    /// 反射读取偶发失败时不再整回合无布局可用；外部调用重置重试计数。</summary>
    public static void CaptureLayout() => CaptureLayoutInternal(false);

    private static void CaptureLayoutInternal(bool fromRetry)
    {
        lock (Lock)
        {
            try
            {
                ScpSl15FacilityProbe.InvalidateRoundCache();
                _cachedLayout = BuildLayout();
                _captureFailures = 0;
            }
            catch (Exception ex)
            {
                _captureFailures = fromRetry ? _captureFailures + 1 : 1;
                Log.Warn($"[SLDataAPI] 地图布局采集失败（第 {_captureFailures} 次）: {ex}");
                _cachedLayout = null;
                if (_captureFailures <= 12)
                    MEC.Timing.CallDelayed(5f, () => CaptureLayoutInternal(true));
            }
        }
    }

    /// <summary>清空缓存（回合结束/等待玩家时调用，避免显示上一回合地图）。</summary>
    public static void Clear()
    {
        ScpSl15FacilityProbe.InvalidateRoundCache();
        lock (Lock)
        {
            _cachedLayout = null;
        }
    }

    /// <summary>返回缓存布局；无缓存（回合未开始）时返回 null。</summary>
    public static object? GetLayout()
    {
        lock (Lock)
        {
            return _cachedLayout;
        }
    }

    private static object BuildLayout()
    {
        var rooms = new List<object>();
        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;

        // 游戏网格单元尺寸（RoomIdentifier.GridScale，静态字段）
        float gridScale = 1f;
        try
        {
            if (GridScaleField?.GetValue(null) is Vector3 gv && Math.Abs(gv.x) > 0.01f)
                gridScale = gv.x;
        }
        catch { /* 反射失败用 1 兜底 */ }

        foreach (var id in global::MapGeneration.RoomIdentifier.AllRoomIdentifiers)
        {
            // WorldspaceBounds（internal，反射读）：中心 + 尺寸
            Bounds b = default;
            bool hasBounds = false;
            if (BoundsProp != null)
            {
                try
                {
                    b = (Bounds)BoundsProp.GetValue(id);
                    hasBounds = true;
                }
                catch { /* 反射失败回退到 transform */ }
            }

            float cx = hasBounds ? b.center.x : id.transform.position.x;
            float cz = hasBounds ? b.center.z : id.transform.position.z;

            // 15.0 新增 NotAlignedWithGrid（如地表 SzGateA/SzGateB/SzCassie/SzGarage/SzExterior）；
            // 14.x 该属性不存在，notAligned 恒为 false，保持原网格对齐公式完全不变。
            bool notAligned = false;
            try
            {
                if (NotAlignedWithGridProp?.GetValue(id) is bool na)
                    notAligned = na;
            }
            catch { }

            RoomLayoutRect rect = ScpSl15FacilityLogic.ComputeRoomLayoutRect(
                cx, cz,
                hasBounds ? b.size.x : 0.0,
                hasBounds ? b.size.z : 0.0,
                hasBounds,
                gridScale,
                notAligned);

            if ((float)rect.Left < minX) minX = (float)rect.Left;
            if ((float)rect.Right > maxX) maxX = (float)rect.Right;
            if ((float)rect.Top < minZ) minZ = (float)rect.Top;
            if ((float)rect.Bottom > maxZ) maxZ = (float)rect.Bottom;

            // 房间名：RoomName 枚举很多对象是 Unnamed（装饰/道具），回退到游戏对象名
            string roomName = NameField?.GetValue(id)?.ToString() ?? "";
            if (string.IsNullOrEmpty(roomName) || roomName == "Unnamed")
                roomName = id.gameObject.name;

            string zone = ZoneField?.GetValue(id)?.ToString() ?? "";
            string shape = ShapeField?.GetValue(id)?.ToString() ?? "";

#if SCPSL15
            bool hasGrid = ReadHasGrid(id, zone, notAligned, out _, out _);
            string[]? sublevels = ReadMultiLevelSublevels(id);
            var roomObj = new Dictionary<string, object?>
            {
                ["name"] = roomName,
                ["zone"] = zone,
                ["shape"] = shape,
                // 网格对齐矩形（非网格地表房间为真实边界矩形）
                ["ax"] = Math.Round(rect.Left, 1),
                ["az"] = Math.Round(rect.Top, 1),
                ["aw"] = Math.Round(rect.Width, 1),
                ["ad"] = Math.Round(rect.Depth, 1),
                ["grid_scale"] = Math.Round(gridScale, 3),
                // 原始中心/尺寸（备用）
                ["x"] = Math.Round(cx, 1),
                ["z"] = Math.Round(cz, 1),
                ["y"] = Math.Round(hasBounds ? b.center.y : id.transform.position.y, 1),
                ["w"] = hasBounds ? Math.Round(b.size.x, 1) : 4.0,
                ["d"] = hasBounds ? Math.Round(b.size.z, 1) : 4.0,
                ["has_grid"] = hasGrid,
                ["not_aligned_with_grid"] = notAligned,
            };
            if (sublevels != null && sublevels.Length > 0)
                roomObj["sublevels"] = sublevels;
            rooms.Add(roomObj);
#else
            rooms.Add(new
            {
                name = roomName,
                zone,
                shape,
                // 网格对齐矩形（世界坐标）：前端直接画，顶点落在网格线上
                ax = Math.Round(rect.Left, 1),
                az = Math.Round(rect.Top, 1),
                aw = Math.Round(rect.Width, 1),
                ad = Math.Round(rect.Depth, 1),
                grid_scale = Math.Round(gridScale, 3),
                // 原始中心/尺寸（备用）
                x = Math.Round(cx, 1),
                z = Math.Round(cz, 1),
                y = Math.Round(hasBounds ? b.center.y : id.transform.position.y, 1),
                w = hasBounds ? Math.Round(b.size.x, 1) : 4.0,
                d = hasBounds ? Math.Round(b.size.z, 1) : 4.0
            });
#endif
        }

        return new
        {
            // 回合种子：WebUI 用它做布局快照缓存（同一 seed 永远对应同一布局，
            // 之后服务端只发 seed，WebUI 从缓存渲染，无需重复传输房间数据）
            seed = ReadSeed(),
            ready = true,
            count = rooms.Count,
            bounds = new
            {
                min_x = minX == float.MaxValue ? 0f : Math.Round(minX, 1),
                max_x = maxX == float.MinValue ? 0f : Math.Round(maxX, 1),
                min_z = minZ == float.MaxValue ? 0f : Math.Round(minZ, 1),
                max_z = maxZ == float.MinValue ? 0f : Math.Round(maxZ, 1)
            },
            rooms
        };
    }

    /// <summary>读取当前回合种子（MapGeneration.SeedSynchronizer.Seed，静态属性）。</summary>
    public static int ReadSeed()
    {
        try
        {
            var t = typeof(global::MapGeneration.SeedSynchronizer);
            var p = t.GetProperty("Seed", BindingFlags.Public | BindingFlags.Static);
            return p?.GetValue(null) is int s ? s : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// 导出当前回合房间明细（含网格坐标 MainCoords 与朝向），
    /// 供 seed 重建算法验证用（seed → 生成布局 vs 实际布局逐房间比对）。
    /// 必须在主线程调用。
    /// </summary>
    public static List<Dictionary<string, object?>> ExportRooms()
    {
        var rooms = new List<Dictionary<string, object?>>();
        foreach (var id in global::MapGeneration.RoomIdentifier.AllRoomIdentifiers)
        {
            string name = NameField?.GetValue(id)?.ToString() ?? "";
            if (string.IsNullOrEmpty(name) || name == "Unnamed")
                name = id.gameObject.name;

            // 网格坐标（14.x 为 Vector3Int，15.0 改为可空 Vector3Int? 并新增 NotAlignedWithGrid）：
            // 属性优先，仅在属性缺失时回退 backing field；直接匹配 Vector3Int 避免旧 GetField("x") 读取失败。
            bool notAligned = false;
            try
            {
                if (NotAlignedWithGridProp?.GetValue(id) is bool na)
                    notAligned = na;
            }
            catch { }

            string zone = ZoneField?.GetValue(id)?.ToString() ?? "";
            bool hasGrid = ReadHasGrid(id, zone, notAligned, out int gx, out int gz);

#if SCPSL15
            string[]? sublevels = ReadMultiLevelSublevels(id);
            var exportObj = new Dictionary<string, object?>
            {
                ["name"] = name,
                ["zone"] = zone,
                ["shape"] = ShapeField?.GetValue(id)?.ToString() ?? "",
                ["gx"] = gx,
                ["gz"] = gz,
                ["has_grid"] = hasGrid,
                ["not_aligned_with_grid"] = notAligned,
                ["rot_y"] = Math.Round(id.transform.eulerAngles.y, 0),
                ["x"] = Math.Round(id.transform.position.x, 1),
                ["z"] = Math.Round(id.transform.position.z, 1),
                ["y"] = Math.Round(id.transform.position.y, 1),
            };
            if (sublevels != null && sublevels.Length > 0)
                exportObj["sublevels"] = sublevels;
            rooms.Add(exportObj);
#else
            // 14.x 保持与基线完全一致的 9 字段结构（不追加 15.0 新增字段；回放房间查找表缺省自动推导地表无网格）
            _ = hasGrid;
            rooms.Add(new Dictionary<string, object?>
            {
                ["name"] = name,
                ["zone"] = zone,
                ["shape"] = ShapeField?.GetValue(id)?.ToString() ?? "",
                ["gx"] = gx,
                ["gz"] = gz,
                ["rot_y"] = Math.Round(id.transform.eulerAngles.y, 0),
                ["x"] = Math.Round(id.transform.position.x, 1),
                ["z"] = Math.Round(id.transform.position.z, 1),
                ["y"] = Math.Round(id.transform.position.y, 1),
            });
#endif
        }
        return rooms;
    }

    private static bool ReadHasGrid(
        global::MapGeneration.RoomIdentifier id,
        string zone,
        bool notAligned,
        out int gx,
        out int gz)
    {
        gx = 0;
        gz = 0;
        bool hasMainCoords = false;
        try
        {
            object? mc = MainCoordsProp != null
                ? MainCoordsProp.GetValue(id)
                : MainCoordsBackingField?.GetValue(id);

            if (mc is Vector3Int vi)
            {
                gx = vi.x;
                gz = vi.z;
                hasMainCoords = true;
            }
            else if (mc != null)
            {
                Type mcType = mc.GetType();
                object? xVal = mcType.GetProperty("x")?.GetValue(mc) ?? mcType.GetField("x")?.GetValue(mc);
                object? zVal = mcType.GetProperty("z")?.GetValue(mc) ?? mcType.GetField("z")?.GetValue(mc);
                if (xVal != null && zVal != null)
                {
                    gx = Convert.ToInt32(xVal);
                    gz = Convert.ToInt32(zVal);
                    hasMainCoords = true;
                }
            }
        }
        catch { }

        return ScpSl15Compat.ComputeRoomHasGrid(zone, hasMainCoords, gx, gz, notAligned);
    }

#if SCPSL15
    private static string[]? ReadMultiLevelSublevels(global::MapGeneration.RoomIdentifier id)
    {
        try
        {
            if (id is global::MapGeneration.Rooms.MultiLevelRoomIdentifier mlr && mlr.Levels != null && mlr.Levels.Count > 0)
            {
                var names = new string[mlr.Levels.Count];
                for (int i = 0; i < mlr.Levels.Count; i++)
                    names[i] = mlr.Levels[i].Name.ToString();
                return names;
            }
        }
        catch { }
        return null;
    }
#endif
}
