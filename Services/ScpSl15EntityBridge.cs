// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using MapGeneration;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;
using Room = LabApi.Features.Wrappers.Room;

namespace SLDataAPI.Services;

/// <summary>
/// SCP:SL 15.0 新实体（SCP-953 / DrivableChaosCar）运行时 Unity/LabAPI 桥接层。
///
/// 设计约束：
///   - 对非 SCP-953 / 非 DrivableChaosCar 玩家（含全部 14.x 场景）首行短路返回，零反射与零分配；
///   - 必须在 Unity 主线程调用（访问 Transform / RoomUtils）；
///   - 内部异常全部安全吞吐并降级，绝不干扰既有采集、控制或回放流程。
/// </summary>
public static class ScpSl15EntityBridge
{
    /// <summary>读取玩家当前的 SCP-953 完整状态快照；非 SCP-953 或 14.x 返回 <c>null</c>。</summary>
    public static Scp953StateSnapshot? TryGetScp953State(Player? player, string? roleCode = null)
    {
        if (player == null)
            return null;

        try
        {
            string code = roleCode ?? player.Role.ToString();
            if (!string.Equals(code, "Scp953", StringComparison.OrdinalIgnoreCase))
                return null;

            return Scp953StateProbe.TryRead(player.RoleBase);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>快速读取 SCP-953 当前伪装目标角色名（供回放采样）；未伪装或非 953 返回 <c>null</c>。</summary>
    public static string? TryGetScp953DisguiseRole(Player? player, string? roleCode = null)
    {
        if (player == null)
            return null;

        try
        {
            string code = roleCode ?? player.Role.ToString();
            if (!string.Equals(code, "Scp953", StringComparison.OrdinalIgnoreCase))
                return null;

            return Scp953StateProbe.TryReadDisguiseRole(player.RoleBase);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 读取 <c>DrivableChaosCar</c> 的完整状态快照与真实世界坐标/朝向/房间/区域。
    /// 解决 15.0 中 <c>ChaosCarRole</c> 未实现 <c>IFpcRole</c> 导致 <c>Player.Position</c> 恒为零向量的问题。
    /// 非载具角色或 14.x 立即返回 <c>false</c>。
    /// </summary>
    public static bool TryGetChaosCarState(
        Player? player,
        bool includeDriver,
        out ChaosCarStateSnapshot? snapshot,
        out Vector3 worldPosition,
        out float worldYaw,
        out Room? room,
        out FacilityZone zone,
        string? roleCode = null)
    {
        snapshot = null;
        worldPosition = Vector3.zero;
        worldYaw = 0f;
        room = null;
        zone = FacilityZone.None;

        if (player == null)
            return false;

        try
        {
            string code = roleCode ?? player.Role.ToString();
            if (!ScpSl15Compat.IsNonHumanVehicleRole(code))
                return false;

            ChaosCarDriverInfo? driver = includeDriver
                ? new ChaosCarDriverInfo
                {
                    player_id = player.PlayerId,
                    userid = player.UserId ?? "",
                    nickname = player.Nickname ?? "",
                }
                : null;

            snapshot = ChaosCarStateProbe.TryRead(player.RoleBase, driver, ResolveUnityWorldPose);
            if (snapshot == null)
                return false;

            worldPosition = new Vector3((float)snapshot.position.x, (float)snapshot.position.y, (float)snapshot.position.z);
            worldYaw = (float)snapshot.yaw;

            try
            {
                if (ScpSl15FacilityProbe.TryResolveRoomAtPosition(worldPosition, out Room? resolvedRoom) && resolvedRoom != null)
                {
                    room = resolvedRoom;
                    zone = resolvedRoom.Zone;
                }
            }
            catch { /* 房间查询失败时保持 room=null / zone=None */ }

            return true;
        }
        catch
        {
            snapshot = null;
            return false;
        }
    }

    /// <summary>
    /// 将 <c>ChaosCarSynchronizer</c> 的局部同步帧转换为世界坐标与朝向；
    /// 尚未收到客户端同步帧时回退到载具实例 Transform 或 <c>ChaosCarRole.transform</c>（初始生成点）。
    /// </summary>
    private static bool ResolveUnityWorldPose(
        object roleBase,
        object? vehicleInstance,
        ChaosCarRawFrame rawFrame,
        out double worldX,
        out double worldY,
        out double worldZ,
        out double worldYaw)
    {
        worldX = 0.0;
        worldY = 0.0;
        worldZ = 0.0;
        worldYaw = 0.0;

        Transform? instTransform = vehicleInstance is Component instComp && instComp != null ? instComp.transform : null;
        Transform? roleTransform = roleBase is Component roleComp && roleComp != null ? roleComp.transform : null;

        if (rawFrame.HasValidPose)
        {
            var localPos = new Vector3((float)rawFrame.LocalX, (float)rawFrame.LocalY, (float)rawFrame.LocalZ);
            var localRot = new Quaternion((float)rawFrame.RotX, (float)rawFrame.RotY, (float)rawFrame.RotZ, (float)rawFrame.RotW);

            Transform? parent = instTransform != null ? instTransform.parent : null;
            if (parent != null)
            {
                Vector3 wp = parent.TransformPoint(localPos);
                Quaternion wr = parent.rotation * localRot;
                worldX = wp.x;
                worldY = wp.y;
                worldZ = wp.z;
                worldYaw = wr.eulerAngles.y;
                return true;
            }

            worldX = localPos.x;
            worldY = localPos.y;
            worldZ = localPos.z;
            worldYaw = localRot.eulerAngles.y;
            return true;
        }

        Transform? fallback = instTransform != null ? instTransform : roleTransform;
        if (fallback != null)
        {
            Vector3 p = fallback.position;
            worldX = p.x;
            worldY = p.y;
            worldZ = p.z;
            worldYaw = fallback.eulerAngles.y;
            return true;
        }

        return false;
    }
}
