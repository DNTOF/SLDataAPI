// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;

namespace SLDataAPI.Services;

/// <summary>
/// SCP:SL 14.x ↔ 15.0 实体命名、地图网格与运行时数值转换兼容辅助（纯逻辑，无 Unity / LabAPI 依赖，可供单测直接链接）。
///
/// 覆盖已确认的 15.0 变更点：
///   - <c>MapGeneration.RoomName</c>：<c>Outside (35)</c> 改名为 <c>SzExterior (35)</c>；
///   - <c>Interactables.Interobjects.ElevatorGroup</c>：新增 <c>Scp914</c> / <c>LczC01..02</c> / <c>SzMiniwaveSpawn01..05</c>；
///   - <c>PlayerRoles.RoleTypeId</c>：新增 <c>Scp953 (30)</c> 与 <c>DrivableChaosCar (31)</c>（后者属 <c>Team.OtherAlive</c> 会被 <c>IsHuman</c> 误判为人类）；
///   - <c>MapGeneration.RoomIdentifier</c>：<c>MainCoords</c> 改为可空并新增 <c>NotAlignedWithGrid</c>；
///   - <c>LabApi.Features.Wrappers.Decontamination</c>：<c>ServerTime (double)</c> 替换为 <c>ElapsedTime (float)</c>。
/// </summary>
public static class GameEntityLogic
{
    private static readonly Dictionary<string, string[]> ElevatorGroupAliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["nuke"] = new[] { "Nuke01", "Nuke02" },
            ["scp049"] = new[] { "Scp049" },
            ["gatea"] = new[] { "GateA01", "GateA02" },
            ["gateb"] = new[] { "GateB" },
            ["lifta"] = new[] { "LczA01", "LczA02" },
            ["liftb"] = new[] { "LczB01", "LczB02" },
            ["liftc"] = new[] { "LczC01", "LczC02" },
            ["lcza"] = new[] { "LczA01", "LczA02" },
            ["lczb"] = new[] { "LczB01", "LczB02" },
            ["lczc"] = new[] { "LczC01", "LczC02" },
            ["scp914"] = new[] { "Scp914" },
            ["914"] = new[] { "Scp914" },
            ["serverroom"] = new[] { "ServerRoom" },
            ["szminiwave"] = new[]
            {
                "SzMiniwaveSpawn01",
                "SzMiniwaveSpawn02",
                "SzMiniwaveSpawn03",
                "SzMiniwaveSpawn04",
                "SzMiniwaveSpawn05",
            },
            ["miniwave"] = new[]
            {
                "SzMiniwaveSpawn01",
                "SzMiniwaveSpawn02",
                "SzMiniwaveSpawn03",
                "SzMiniwaveSpawn04",
                "SzMiniwaveSpawn05",
            },
        };

    private static readonly Dictionary<string, string> EffectAliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // 既有 14.x 效果名别名（兼容旧 EXILED EffectType 与简写）
            ["burning"] = "Burned",
            ["burn"] = "Burned",
            ["poison"] = "Poisoned",
            ["bleed"] = "Bleeding",
            ["blind"] = "Blinded",
            ["cardiac"] = "CardiacArrest",
            ["concussion"] = "Concussed",
            ["corroding"] = "Corroding",
            ["deaf"] = "Deafened",
            ["flash"] = "Flashed",
            ["invisible"] = "Invisible",
            ["movementboost"] = "MovementBoost",
            ["207"] = "Scp207",
            ["268"] = "Scp268",
            ["amnesiaitems"] = "Amnesia",
            // SCP:SL 15.0 新增状态效果别名（BarbedWire / Grappled / Hexed / MouseLock）
            ["barbed_wire"] = "BarbedWire",
            ["wire"] = "BarbedWire",
            ["grapple"] = "Grappled",
            ["scp953grapple"] = "Grappled",
            ["hex"] = "Hexed",
            ["bewitched"] = "Hexed",
            ["mouse_lock"] = "MouseLock",
            ["lockmouse"] = "MouseLock",
        };

    private static readonly HashSet<string> New15StatusEffects =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "BarbedWire",
            "Grappled",
            "Hexed",
            "MouseLock",
        };

    private static readonly Dictionary<string, string[]> RoomNameFallbacks =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Outside"] = new[] { "SzExterior" },
            ["SzExterior"] = new[] { "Outside" },
            ["SurfaceExterior"] = new[] { "SzExterior", "Outside" },
            ["Surface"] = new[] { "SzExterior", "Outside" },
            ["SurfaceGateA"] = new[] { "SzGateA" },
            ["SurfaceGateB"] = new[] { "SzGateB" },
            ["SurfaceCassie"] = new[] { "SzCassie" },
            ["Cassie"] = new[] { "SzCassie" },
            ["SurfaceGarage"] = new[] { "SzGarage" },
            ["Garage"] = new[] { "SzGarage" },
            ["CheckpointC"] = new[] { "LczCheckpointC", "HczCheckpointC" },
            ["Greenhouse2"] = new[] { "LczGreenhouse2" },
            ["VT01"] = new[] { "LczGreenhouse2" },
        };

    private static readonly HashSet<string> New15SurfaceRooms =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "SzExterior",
            "SzGateA",
            "SzGateB",
            "SzCassie",
            "SzGarage",
        };

    /// <summary>
    /// 展开房间枚举名候选列表（原名优先），自动兼容 14.x <c>Outside</c> ↔ 15.0 <c>SzExterior</c>
    /// 以及 15.0 地表/新增房间常用别名（如 <c>SurfaceGateA</c>→<c>SzGateA</c>、<c>Garage</c>→<c>SzGarage</c>）。
    /// </summary>
    public static IReadOnlyList<string> ResolveRoomNameCandidates(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return Array.Empty<string>();

        string trimmed = input!.Trim();
        if (RoomNameFallbacks.TryGetValue(trimmed, out string[]? fallbacks))
        {
            var result = new string[1 + fallbacks.Length];
            result[0] = trimmed;
            Array.Copy(fallbacks, 0, result, 1, fallbacks.Length);
            return result;
        }

        return new[] { trimmed };
    }

    /// <summary>判断房间枚举名是否属于 SCP:SL 15.0 重构后的地表房间集合。</summary>
    public static bool Is15SurfaceRoomName(string? roomName)
    {
        if (string.IsNullOrWhiteSpace(roomName))
            return false;

        return New15SurfaceRooms.Contains(roomName!.Trim());
    }

    /// <summary>
    /// 将电梯简写 / 跨版本别名解析为候选 <c>ElevatorGroup</c> 枚举成员名列表（无编译期枚举绑定，14.x 与 15.0 共用）。
    /// 未命中别名表时返回空列表。
    /// </summary>
    public static IReadOnlyList<string> ResolveElevatorGroupNames(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            return Array.Empty<string>();

        string key = alias!.Trim();
        if (ElevatorGroupAliases.TryGetValue(key, out string[]? groups))
            return groups;

        return Array.Empty<string>();
    }

    /// <summary>
    /// 将状态效果别名解析为游戏底层 <c>CustomPlayerEffects</c> 规范类名（兼容 14.x 旧别名与 15.0 新增状态效果别名）。
    /// 未命中别名表时返回 <c>null</c>。
    /// </summary>
    public static string? ResolveEffectCanonicalName(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            return null;

        string key = alias!.Trim();
        return EffectAliases.TryGetValue(key, out string? canonical) ? canonical : null;
    }

    /// <summary>判断效果类名是否属于 SCP:SL 15.0 新增的 4 个状态效果之一。</summary>
    public static bool IsNew15StatusEffect(string? effectName)
    {
        if (string.IsNullOrWhiteSpace(effectName))
            return false;

        string trimmed = effectName!.Trim();
        if (New15StatusEffects.Contains(trimmed))
            return true;

        string? canonical = ResolveEffectCanonicalName(trimmed);
        return canonical != null && New15StatusEffects.Contains(canonical);
    }

    /// <summary>
    /// 判断角色名是否为非人类载具角色（如 15.0 新增的 <c>DrivableChaosCar</c>）。
    /// </summary>
    public static bool IsNonHumanVehicleRole(string? roleCode)
    {
        if (string.IsNullOrWhiteSpace(roleCode))
            return false;

        return string.Equals(roleCode!.Trim(), "DrivableChaosCar", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 判断角色名是否为 SCP 角色（如 <c>Scp173</c> / 15.0 新增 <c>Scp953</c>）。
    /// </summary>
    public static bool IsNonHumanScpRole(string? roleCode)
    {
        if (string.IsNullOrWhiteSpace(roleCode))
            return false;

        string trimmed = roleCode!.Trim();
        return trimmed.Length > 3 &&
               trimmed.StartsWith("Scp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 综合 14.x 与 15.0 语义判定房间是否拥有有效网格坐标（供 <c>MapLayoutService.ExportRooms</c> 写入 <c>has_grid</c>）：
    ///   - 15.0 标记 <c>NotAlignedWithGrid == true</c> 或可空 <c>MainCoords == null</c> → <c>false</c>；
    ///   - 14.x 地表区域 <c>Surface</c> 且坐标为默认 <c>(0, 0)</c> → <c>false</c>；
    ///   - 其余情况 → <c>true</c>。
    /// </summary>
    public static bool ComputeRoomHasGrid(
        string? zoneName,
        bool hasMainCoords,
        int gx,
        int gz,
        bool notAlignedWithGrid)
    {
        if (notAlignedWithGrid || !hasMainCoords)
            return false;

        if (string.Equals(zoneName?.Trim(), "Surface", StringComparison.OrdinalIgnoreCase) &&
            gx == 0 && gz == 0)
            return false;

        return true;
    }

    /// <summary>
    /// 计算语音包在服务端实际生效的广播频道：
    ///   - 15.0 中 <c>PlayerEvents.SendingVoiceMessage</c> 早于 <c>ValidateReceive</c> 触发，
    ///     当说话者（含人类、伪装 SCP-953、正在广播台播放拟声录音的 SCP-939 或开启全局广播的管理员）满足 <c>Intercom.CheckPerms</c> 时，
    ///     实际播报频道会被游戏提升为 <c>VoiceChatChannel.Intercom (6)</c>；
    ///   - 其余情况保持原始频道值不变。
    /// </summary>
    public static byte ResolveEffectiveVoiceChannel(byte rawChannel, bool intercomBroadcast) =>
        ResolveEffectiveVoiceChannel(rawChannel, intercomBroadcast, roundSummaryActive: false);

    /// <summary>
    /// 计算语音包在服务端实际生效的广播频道（完整版，对齐 <c>StandardVoiceModule.ValidateReceive</c> 优先级）：
    ///   - 回合结算阶段（<c>RoundSummary.SummaryActive</c>）优先于 <c>Intercom.CheckPerms</c>：
    ///     除 <c>Mimicry (7)</c> 保持原频道外，其余非 <c>None</c> 频道均切换为 <c>RoundSummary (5)</c>；
    ///   - 非结算阶段满足 <c>Intercom.CheckPerms</c> 时提升为 <c>Intercom (6)</c>；
    ///   - 其余情况保持原始频道值不变。
    /// </summary>
    public static byte ResolveEffectiveVoiceChannel(byte rawChannel, bool intercomBroadcast, bool roundSummaryActive)
    {
        const byte VoiceChatChannelNone = 0;
        const byte VoiceChatChannelRoundSummary = 5;
        const byte VoiceChatChannelIntercom = 6;
        const byte VoiceChatChannelMimicry = 7;

        if (rawChannel == VoiceChatChannelNone)
            return VoiceChatChannelNone;

        if (roundSummaryActive)
            return rawChannel == VoiceChatChannelMimicry ? VoiceChatChannelMimicry : VoiceChatChannelRoundSummary;

        if (intercomBroadcast)
            return VoiceChatChannelIntercom;

        return rawChannel;
    }

    /// <summary>
    /// 将 C# <c>[Flags]</c> 枚举字符串（如 15.0 <c>ItemFlags</c> 的 <c>"Lethal, Firearm, Metal"</c>）拆分为去空白的标志名数组；
    /// 空值、<c>"None"</c> 或 <c>"0"</c> 返回空数组。
    /// </summary>
    public static string[] SplitFlagsNames(string? flagsCsv)
    {
        if (string.IsNullOrWhiteSpace(flagsCsv))
            return Array.Empty<string>();

        string trimmed = flagsCsv!.Trim();
        if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
            return Array.Empty<string>();

        string[] parts = trimmed.Split(',');
        var list = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            string item = parts[i].Trim();
            if (item.Length == 0 ||
                string.Equals(item, "None", StringComparison.OrdinalIgnoreCase) ||
                item == "0")
                continue;
            list.Add(item);
        }
        return list.Count == 0 ? Array.Empty<string>() : list.ToArray();
    }

    /// <summary>
    /// 将反射读取到的数值（如 14.x <c>double</c> 或 15.0 <c>float</c>）安全转换为有限 <c>double</c>。
    /// </summary>
    public static bool TryConvertFiniteDouble(object? value, out double result)
    {
        result = 0.0;
        if (value == null)
            return false;

        double parsed;
        switch (value)
        {
            case double d:
                parsed = d;
                break;
            case float f:
                parsed = f;
                break;
            case decimal m:
                parsed = (double)m;
                break;
            case int i:
                parsed = i;
                break;
            case long l:
                parsed = l;
                break;
            case short s:
                parsed = s;
                break;
            case byte b:
                parsed = b;
                break;
            case uint ui:
                parsed = ui;
                break;
            case ulong ul:
                parsed = ul;
                break;
            case ushort us:
                parsed = us;
                break;
            case sbyte sb:
                parsed = sb;
                break;
            default:
                return false;
        }

        if (double.IsNaN(parsed) || double.IsInfinity(parsed))
            return false;

        result = parsed;
        return true;
    }
}
