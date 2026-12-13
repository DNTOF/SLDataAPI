// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json;

namespace SLDataAPI.Services;

/// <summary>房间世界坐标 3D 包围盒条目（纯逻辑输入，用于 15.0 非网格地表房间兜底定位）。</summary>
public readonly struct RoomBoundsEntry
{
    public double MinX { get; }
    public double MaxX { get; }
    public double MinY { get; }
    public double MaxY { get; }
    public double MinZ { get; }
    public double MaxZ { get; }

    public RoomBoundsEntry(double minX, double maxX, double minY, double maxY, double minZ, double maxZ)
    {
        MinX = minX;
        MaxX = maxX;
        MinY = minY;
        MaxY = maxY;
        MinZ = minZ;
        MaxZ = maxZ;
    }
}

/// <summary>房间 2D 布局矩形（世界坐标 XZ 平面）。</summary>
public readonly struct RoomLayoutRect
{
    public double Left { get; }
    public double Top { get; }
    public double Width { get; }
    public double Depth { get; }

    public double Right => Left + Width;
    public double Bottom => Top + Depth;

    public RoomLayoutRect(double left, double top, double width, double depth)
    {
        Left = left;
        Top = top;
        Width = width;
        Depth = depth;
    }
}

/// <summary>SCP:SL 15.0 应急发电机（<c>EmergencyGenerator</c>）扩展状态。</summary>
public sealed class EmergencyGeneratorExtra
{
    public bool warhead_countdown { get; set; }
    public bool forced_countdown { get; set; }
    public bool was_activated { get; set; }
    public double post_warhead_time { get; set; }
    public double post_warhead_activation_seconds { get; set; }
}

/// <summary>发电机分类汇总计数（区分常规 SCP-079 发电机与 15.0 地表应急发电机）。</summary>
public readonly struct GeneratorSummaryCounts
{
    public int Total { get; }
    public int Engaged { get; }
    public int Scp079Total { get; }
    public int Scp079Engaged { get; }
    public int EmergencyTotal { get; }
    public int EmergencyEngaged { get; }

    public GeneratorSummaryCounts(
        int total,
        int engaged,
        int scp079Total,
        int scp079Engaged,
        int emergencyTotal,
        int emergencyEngaged)
    {
        Total = total;
        Engaged = engaged;
        Scp079Total = scp079Total;
        Scp079Engaged = scp079Engaged;
        EmergencyTotal = emergencyTotal;
        EmergencyEngaged = emergencyEngaged;
    }
}

/// <summary>门候选条目（纯逻辑匹配输入，无 Unity / LabAPI 依赖）。</summary>
public readonly struct DoorCandidate
{
    public int Index { get; }
    public string DoorName { get; }
    public string NameTag { get; }
    public string ObjectName { get; }
    public string WrapperType { get; }
    public string RoomName { get; }
    public bool IsDummy { get; }

    public DoorCandidate(
        int index,
        string? doorName,
        string? nameTag,
        string? objectName,
        string? wrapperType,
        string? roomName,
        bool isDummy)
    {
        Index = index;
        DoorName = doorName ?? "";
        NameTag = nameTag ?? "";
        ObjectName = objectName ?? "";
        WrapperType = wrapperType ?? "";
        RoomName = roomName ?? "";
        IsDummy = isDummy;
    }
}

/// <summary>15.0 设施门分类统计与未映射 NameTag 汇总。</summary>
public sealed class ScpSl15DoorSummary
{
    public int total { get; set; }
    public Dictionary<string, int> by_type { get; set; } = new();
    public List<string> named_unmapped_tags { get; set; } = new();
}

/// <summary>15.0 <c>MultipleDoorController</c> 联动门组摘要（如车库联动双门等）。</summary>
public sealed class ScpSl15LinkedDoorGroup
{
    public string name { get; set; } = "";
    public int door_count { get; set; }
    public List<string> doors { get; set; } = new();
    public List<string> rooms { get; set; } = new();
}

/// <summary>15.0 场景危险设施位置条目（<c>BarbedWireHazard</c> / <c>MetalGateHazard</c>）。</summary>
public sealed class ScpSl15HazardEntry
{
    public string name { get; set; } = "";
    public string room { get; set; } = "";
    public string zone { get; set; } = "";
    public double x { get; set; }
    public double y { get; set; }
    public double z { get; set; }
}

/// <summary>广播台当前发言者标识（仅含昵称/UserId/PlayerId，绝不含 IP）。</summary>
public sealed class IntercomSpeakerInfo
{
    public string nickname { get; set; } = "";
    public string userid { get; set; } = "";
    public int player_id { get; set; }
}

/// <summary>SCP:SL 15.0 广播台（<c>IntercomRoom</c>）只读状态快照（用于 <c>/control/map/status</c> 的 <c>intercom</c> 段）。</summary>
public sealed class IntercomStatusSnapshot
{
    public bool exists { get; set; }
    public string state { get; set; } = "NotFound";
    public bool in_use { get; set; }
    public double remaining_time { get; set; }
    public bool bypass_mode { get; set; }
    public string override_display_text { get; set; } = "";
    public IntercomSpeakerInfo? speaker { get; set; }
}

/// <summary>SCP:SL 15.0 设施座机电话位置与实时状态条目（<c>LandlinePhone</c>）。</summary>
public sealed class ScpSl15LandlinePhoneEntry
{
    public string name { get; set; } = "";
    public string state { get; set; } = "";
    public string room { get; set; } = "";
    public string zone { get; set; } = "";
    public double x { get; set; }
    public double y { get; set; }
    public double z { get; set; }
}

/// <summary>SCP:SL 15.0 设施座机电话汇总快照。</summary>
public sealed class ScpSl15LandlineSummary
{
    public int total { get; set; }
    public int in_call { get; set; }
    public int ringing { get; set; }
    public int active_users { get; set; }
    public List<ScpSl15LandlinePhoneEntry> list { get; set; } = new();
}

/// <summary>SCP:SL 15.0 CASSIE 播报字幕模式选择结果（纯逻辑）。</summary>
public enum CassieSubtitleSelection
{
    None,
    Automatic,
    Custom,
}

/// <summary>SCP:SL 15.0 单条 CASSIE 播报只读摘要。</summary>
public sealed class CassieAnnouncementSummary
{
    public string content { get; set; } = "";
    public double priority { get; set; }
    public bool play_background { get; set; }
    public double glitch_scale { get; set; }
}

/// <summary>SCP:SL 15.0 CASSIE 队列只读状态快照（用于 <c>/control/map/status</c> 的 <c>cassie</c> 段与 <c>/control/cassie</c> status）。</summary>
public sealed class CassieStatusSnapshot
{
    public bool is_speaking { get; set; }
    public int queue_count { get; set; }
    public CassieAnnouncementSummary? current { get; set; }
    public List<CassieAnnouncementSummary> queued { get; set; } = new();
}

/// <summary>SCP:SL 15.0 场景 <c>AdminToys</c> 只读分类计数汇总（用于 <c>facilities_15.admin_toys</c>）。</summary>
public sealed class ScpSl15AdminToysSummary
{
    public int total { get; set; }
    public Dictionary<string, int> by_type { get; set; } = new();
}

/// <summary>SCP:SL 15.0 新增设施只读快照（用于 <c>/control/map/status</c> 与 <c>/control/map/export</c> 的 <c>facilities_15</c>）。</summary>
public sealed class ScpSl15FacilitiesSnapshot
{
    public ScpSl15DoorSummary doors { get; set; } = new();
    public int linked_door_group_count { get; set; }
    public List<ScpSl15LinkedDoorGroup> linked_door_groups { get; set; } = new();
    public int barbed_wire_count { get; set; }
    public List<ScpSl15HazardEntry> barbed_wire_hazards { get; set; } = new();
    public int metal_gate_count { get; set; }
    public List<ScpSl15HazardEntry> metal_gate_hazards { get; set; } = new();
    public int emergency_door_release_count { get; set; }
    public int environmental_hazard_count { get; set; }
    public ScpSl15LandlineSummary landline_phones { get; set; } = new();
    public ScpSl15AdminToysSummary admin_toys { get; set; } = new();
}

/// <summary>
/// SCP:SL 15.0 地表房间、应急发电机与新设施（铁丝网/金属门禁/联动门/新门包装类）纯逻辑辅助。
/// 无 Unity / LabAPI 依赖，可供单元测试直接链接。
/// </summary>
public static class ScpSl15FacilityLogic
{
    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed class EmergencyGenAccessors
    {
        public readonly FieldInfo? WarheadCountdown;
        public readonly FieldInfo? ForcedCountdown;
        public readonly FieldInfo? WasActivated;
        public readonly FieldInfo? PostWarheadTime;
        public readonly FieldInfo? PostWarheadActivationSeconds;

        public EmergencyGenAccessors(Type t)
        {
            WarheadCountdown = FindField(t, "_warheadCountdown");
            ForcedCountdown = FindField(t, "_forcedCountdown");
            WasActivated = FindField(t, "_wasActivated");
            PostWarheadTime = FindField(t, "_postWarheadTime");
            PostWarheadActivationSeconds = FindField(t, "_postWarheadActivationTimeSeconds");
        }
    }

    private static readonly ConcurrentDictionary<Type, EmergencyGenAccessors> EmergencyGenCache = new();

    /// <summary>
    /// 计算房间在 2D 地图布局中的世界坐标矩形：
    ///   - 网格对齐房间（含全部 14.x 房间与 15.0 LCZ/HCZ/EZ 房间）：保持既有按 <paramref name="gridScale"/> 对齐网格线的算法，保证 14.x 零漂移；
    ///   - 15.0 标记 <c>NotAlignedWithGrid == true</c> 的非网格房间（如地表 <c>SzGateA</c>/<c>SzGateB</c>/<c>SzCassie</c>/<c>SzGarage</c>/<c>SzExterior</c>）：
    ///     直接使用真实 <c>WorldspaceBounds</c> 边界矩形，避免被 15 m 网格吸附导致位置偏移或重叠。
    /// </summary>
    public static RoomLayoutRect ComputeRoomLayoutRect(
        double cx,
        double cz,
        double sizeX,
        double sizeZ,
        bool hasBounds,
        double gridScale,
        bool notAlignedWithGrid)
    {
        double safeCx = SanitizeFinite(cx, 0.0);
        double safeCz = SanitizeFinite(cz, 0.0);
        double safeScale = SanitizeFinite(gridScale, 1.0);
        if (safeScale < 0.01) safeScale = 1.0;

        if (notAlignedWithGrid)
        {
            double w = hasBounds && IsFinitePositive(sizeX) ? sizeX : 4.0;
            double d = hasBounds && IsFinitePositive(sizeZ) ? sizeZ : 4.0;
            return new RoomLayoutRect(safeCx - w / 2.0, safeCz - d / 2.0, w, d);
        }

        int gw = hasBounds && IsFinitePositive(sizeX) ? Math.Max(1, (int)Math.Round(sizeX / safeScale)) : 1;
        int gd = hasBounds && IsFinitePositive(sizeZ) ? Math.Max(1, (int)Math.Round(sizeZ / safeScale)) : 1;

        double width = gw * safeScale;
        double depth = gd * safeScale;
        double left = Math.Round((safeCx - width / 2.0) / safeScale) * safeScale;
        double top = Math.Round((safeCz - depth / 2.0) / safeScale) * safeScale;

        return new RoomLayoutRect(left, top, width, depth);
    }

    /// <summary>
    /// 在一组房间 3D 包围盒中选出包含世界坐标 <c>(px, py, pz)</c> 且体积最小的房间下标；无命中返回 <c>-1</c>。
    /// 用于 15.0 地表非网格房间（<c>NotAlignedWithGrid == true</c>）射线漏检时的兜底定位：
    /// 优先最小体积确保室内房间（如 <c>SzGarage</c>/<c>SzGateA</c>/<c>SzGateB</c>/<c>SzCassie</c>）
    /// 不会被大范围 <c>SzExterior</c> 包围盒遮蔽，并自动忽略退化零体积或非有限包围盒。
    /// </summary>
    public static int SelectTightestContainingRoomIndex(
        double px,
        double py,
        double pz,
        IReadOnlyList<RoomBoundsEntry>? candidates)
    {
        if (candidates == null || candidates.Count == 0 ||
            !IsFinite(px) || !IsFinite(py) || !IsFinite(pz))
            return -1;

        int bestIdx = -1;
        double bestVol = double.PositiveInfinity;

        for (int i = 0; i < candidates.Count; i++)
        {
            RoomBoundsEntry b = candidates[i];
            if (!IsFinite(b.MinX) || !IsFinite(b.MaxX) ||
                !IsFinite(b.MinY) || !IsFinite(b.MaxY) ||
                !IsFinite(b.MinZ) || !IsFinite(b.MaxZ))
                continue;

            double dx = b.MaxX - b.MinX;
            double dy = b.MaxY - b.MinY;
            double dz = b.MaxZ - b.MinZ;
            if (dx <= 1e-4 || dy <= 1e-4 || dz <= 1e-4)
                continue;

            if (px < b.MinX || px > b.MaxX ||
                py < b.MinY || py > b.MaxY ||
                pz < b.MinZ || pz > b.MaxZ)
                continue;

            double vol = dx * dy * dz;
            if (!IsFinite(vol) || vol <= 0.0)
                continue;

            if (vol < bestVol)
            {
                bestVol = vol;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    /// <summary>按发电机底层类型名识别是否为 15.0 地表应急发电机。</summary>
    public static (string TypeName, bool IsEmergency) ClassifyGeneratorType(string? rawTypeName)
    {
        string name = string.IsNullOrWhiteSpace(rawTypeName) ? "Generator" : rawTypeName!.Trim();
        bool isEmergency = string.Equals(name, "EmergencyGenerator", StringComparison.OrdinalIgnoreCase);
        return (name, isEmergency);
    }

    /// <summary>按发电机类型统计总数与已激活数（保持总计向后兼容的同时区分 SCP-079 与应急发电机）。</summary>
    public static GeneratorSummaryCounts SummarizeGenerators(IEnumerable<(bool IsEmergency, bool Engaged)>? items)
    {
        int total = 0, engaged = 0;
        int scp079Total = 0, scp079Engaged = 0;
        int emergencyTotal = 0, emergencyEngaged = 0;

        if (items != null)
        {
            foreach (var item in items)
            {
                total++;
                if (item.Engaged) engaged++;
                if (item.IsEmergency)
                {
                    emergencyTotal++;
                    if (item.Engaged) emergencyEngaged++;
                }
                else
                {
                    scp079Total++;
                    if (item.Engaged) scp079Engaged++;
                }
            }
        }

        return new GeneratorSummaryCounts(total, engaged, scp079Total, scp079Engaged, emergencyTotal, emergencyEngaged);
    }

    /// <summary>
    /// 通过进程级缓存反射读取 <c>EmergencyGenerator</c> 的核爆后倒计时与强制启动状态；
    /// 非应急发电机或 14.x 返回 <c>null</c>。
    /// </summary>
    public static EmergencyGeneratorExtra? TryReadEmergencyGeneratorExtra(object? generatorBase)
    {
        if (generatorBase == null)
            return null;

        Type t = generatorBase.GetType();
        if (!string.Equals(t.Name, "EmergencyGenerator", StringComparison.Ordinal))
            return null;

        try
        {
            EmergencyGenAccessors acc = EmergencyGenCache.GetOrAdd(t, type => new EmergencyGenAccessors(type));
            return new EmergencyGeneratorExtra
            {
                warhead_countdown = ReadBool(acc.WarheadCountdown, generatorBase),
                forced_countdown = ReadBool(acc.ForcedCountdown, generatorBase),
                was_activated = ReadBool(acc.WasActivated, generatorBase),
                post_warhead_time = RoundNonNegative(ReadDouble(acc.PostWarheadTime, generatorBase, 0.0), 1),
                post_warhead_activation_seconds = RoundNonNegative(ReadDouble(acc.PostWarheadActivationSeconds, generatorBase, 0.0), 1),
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>将 LabAPI <c>Door</c> 包装类名归类为稳定短标识（供 15.0 设施统计使用）。</summary>
    public static string ClassifyDoorCategory(string? wrapperTypeName)
    {
        if (string.IsNullOrWhiteSpace(wrapperTypeName))
            return "other";

        return wrapperTypeName!.Trim() switch
        {
            "BreakableDoor" => "breakable",
            "BulkheadDoor" => "bulkhead",
            "Gate" => "gate",
            "Timed173Gate" => "gate",
            "CheckpointDoor" => "checkpoint",
            "CargoElevatorDoor" => "cargo_elevator",
            "ElevatorDoor" => "elevator",
            "NonInteractableDoor" => "non_interactable",
            "DummyDoor" => "dummy",
            _ => "other",
        };
    }

    /// <summary>
    /// 判断在批量门操作（<c>scope=all</c> / <c>scope=all_not_list</c>）中是否应跳过该门：
    /// 15.0 新增的 <c>DummyDoor</c> 为占位假门（无实际碰撞/交互），以及显式标记 <c>IgnoreRemoteAdmin</c> 的不可交互门不应被批量篡改。
    /// </summary>
    public static bool ShouldSkipInBulkDoorScope(string? wrapperTypeName, bool ignoreRemoteAdmin)
    {
        if (string.Equals(wrapperTypeName, "DummyDoor", StringComparison.OrdinalIgnoreCase))
            return true;
        if (ignoreRemoteAdmin &&
            string.Equals(wrapperTypeName, "NonInteractableDoor", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    /// <summary>
    /// 判断在批量电梯操作（<c>scope=all</c>）中是否应跳过该电梯：
    /// 15.0 新增的地表小波次重生演出电梯（<c>MiniwaveElevatorChamber</c> / <c>SzMiniwaveSpawn01..05</c>）由波次生成序列驱动，
    /// 其 <c>IsReadyForUserInput</c> 恒为 <c>false</c>，不应在 <c>scope=all</c> 时被一并触发移动（按组名显式指定时仍允许操作）。
    /// </summary>
    public static bool ShouldSkipInBulkElevatorScope(string? chamberTypeName, string? groupName)
    {
        if (!string.IsNullOrWhiteSpace(chamberTypeName) &&
            string.Equals(chamberTypeName!.Trim(), "MiniwaveElevatorChamber", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(groupName) &&
            groupName!.Trim().StartsWith("SzMiniwaveSpawn", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public const int MaxIntercomDisplayTextLength = 512;
    public const float MaxIntercomCooldownSeconds = 600f;

    /// <summary>
    /// 清洗并校验 15.0 广播台屏幕覆盖文案（<c>IntercomRoom.OverrideDisplayText</c>）：
    /// 统一换行符、过滤 NUL 与非换行/制表控制字符，允许空串以清除覆盖恢复原生状态文案，上限 512 字符。
    /// </summary>
    public static bool TrySanitizeIntercomDisplayText(string? rawText, out string sanitized)
    {
        sanitized = "";
        if (rawText == null)
            return false;

        string normalized = rawText.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new System.Text.StringBuilder(Math.Min(normalized.Length, MaxIntercomDisplayTextLength));
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c == '\0')
                continue;
            if (char.IsControl(c) && c != '\n' && c != '\t')
                continue;
            sb.Append(c);
            if (sb.Length > MaxIntercomDisplayTextLength)
                return false;
        }

        sanitized = sb.ToString();
        return true;
    }

    /// <summary>校验并钳制 15.0 广播台冷却秒数（非负有限浮点，上限 600 秒；0 表示立即就绪）。</summary>
    public static bool TryNormalizeIntercomCooldown(float? rawSeconds, out float seconds)
    {
        seconds = 0f;
        if (!rawSeconds.HasValue)
            return false;

        float v = rawSeconds.Value;
        if (float.IsNaN(v) || float.IsInfinity(v) || v < 0f)
            return false;

        seconds = Math.Min(MaxIntercomCooldownSeconds, v);
        return true;
    }

    /// <summary>判断广播台状态是否处于正在起呼或播报中（仅此时 <c>Intercom._curSpeaker</c> 有效，避免残留上一位发言者）。</summary>
    public static bool IsIntercomSpeakingState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
            return false;

        string s = state!.Trim();
        return string.Equals(s, "Starting", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(s, "InUse", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>构造规整的广播台只读状态快照（纯逻辑，清洗非有限剩余秒数并屏蔽非播报期的残留 speaker）。</summary>
    public static IntercomStatusSnapshot BuildIntercomStatus(
        bool exists,
        string? state,
        double remainingTime,
        bool bypassMode,
        string? overrideDisplayText,
        IntercomSpeakerInfo? activeSpeaker = null)
    {
        string cleanState = exists && !string.IsNullOrWhiteSpace(state)
            ? state!.Trim()
            : "NotFound";
        bool speaking = exists && IsIntercomSpeakingState(cleanState);

        return new IntercomStatusSnapshot
        {
            exists = exists,
            state = cleanState,
            in_use = exists && string.Equals(cleanState, "InUse", StringComparison.OrdinalIgnoreCase),
            remaining_time = exists ? RoundNonNegative(remainingTime, 1) : 0.0,
            bypass_mode = exists && bypassMode,
            override_display_text = exists ? (overrideDisplayText ?? "") : "",
            speaker = speaking ? activeSpeaker : null,
        };
    }

    /// <summary>汇总 15.0 设施座机电话状态（统计总数、通话中、振铃/拨出中与当前通话玩家数）。</summary>
    public static ScpSl15LandlineSummary SummarizeLandlinePhones(
        IEnumerable<ScpSl15LandlinePhoneEntry>? entries,
        int? activeUsers)
    {
        var list = new List<ScpSl15LandlinePhoneEntry>();
        int inCall = 0;
        int ringing = 0;

        if (entries != null)
        {
            foreach (var entry in entries)
            {
                if (entry == null)
                    continue;
                list.Add(entry);
                if (string.Equals(entry.state, "InCall", StringComparison.OrdinalIgnoreCase))
                    inCall++;
                else if (string.Equals(entry.state, "Ringing", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(entry.state, "DialingOut", StringComparison.OrdinalIgnoreCase))
                    ringing++;
            }
        }

        return new ScpSl15LandlineSummary
        {
            total = list.Count,
            in_call = inCall,
            ringing = ringing,
            active_users = activeUsers.HasValue && activeUsers.Value > 0 ? activeUsers.Value : 0,
            list = list,
        };
    }

    public const int DefaultMaxCassieQueuedPreview = 20;

    /// <summary>校验并规整 <c>/control/cassie</c> 的可选 <c>action</c>（省略或空默认 <c>"send"</c>；支持 <c>send</c>/<c>clear</c>/<c>status</c>）。</summary>
    public static bool TryNormalizeCassieAction(string? rawAction, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(rawAction))
        {
            normalized = "send";
            return true;
        }

        string a = rawAction!.Trim().ToLowerInvariant();
        if (a is "send" or "clear" or "status")
        {
            normalized = a;
            return true;
        }

        normalized = "";
        return false;
    }

    /// <summary>
    /// 校验并钳制 15.0 CASSIE 可选参数 <c>priority</c>（默认 0，钳制 -1000..1000）与
    /// <c>glitch_scale</c>（默认 1，钳制 0..10）；传入 NaN / Infinity 返回 <c>false</c>。
    /// </summary>
    public static bool TryNormalizeCassieParams(
        float? priority,
        float? glitchScale,
        out float normalizedPriority,
        out float normalizedGlitchScale)
    {
        normalizedPriority = 0f;
        normalizedGlitchScale = 1f;

        if (priority.HasValue)
        {
            float p = priority.Value;
            if (float.IsNaN(p) || float.IsInfinity(p))
                return false;
            normalizedPriority = Math.Max(-1000f, Math.Min(1000f, p));
        }

        if (glitchScale.HasValue)
        {
            float g = glitchScale.Value;
            if (float.IsNaN(g) || float.IsInfinity(g))
                return false;
            normalizedGlitchScale = Math.Max(0f, Math.Min(10f, g));
        }

        return true;
    }

    /// <summary>
    /// 根据 <c>translation</c> 与 <c>isSubtitles</c> 选择 15.0 <c>CassieTtsPayload</c> 字幕模式：
    /// 有自定义译文走 <c>Custom</c>；否则 <c>isSubtitles == true</c> 走 <c>Automatic</c>；其余走 <c>None</c>。
    /// </summary>
    public static CassieSubtitleSelection SelectCassieSubtitleMode(string? translation, bool isSubtitles)
    {
        if (!string.IsNullOrWhiteSpace(translation))
            return CassieSubtitleSelection.Custom;
        return isSubtitles ? CassieSubtitleSelection.Automatic : CassieSubtitleSelection.None;
    }

    /// <summary>构造规整的 15.0 CASSIE 播报队列只读快照（清洗非有限浮点并截断队列预览长度）。</summary>
    public static CassieStatusSnapshot BuildCassieStatus(
        bool isSpeaking,
        CassieAnnouncementSummary? current,
        IEnumerable<CassieAnnouncementSummary>? queued,
        int maxQueuedPreview = DefaultMaxCassieQueuedPreview)
    {
        int cap = maxQueuedPreview < 0 ? 0 : maxQueuedPreview;
        var preview = new List<CassieAnnouncementSummary>();
        int totalQueued = 0;

        if (queued != null)
        {
            foreach (var item in queued)
            {
                if (item == null)
                    continue;
                totalQueued++;
                if (preview.Count < cap)
                    preview.Add(SanitizeCassieSummary(item));
            }
        }

        return new CassieStatusSnapshot
        {
            is_speaking = isSpeaking,
            queue_count = totalQueued,
            current = current != null ? SanitizeCassieSummary(current) : null,
            queued = preview,
        };
    }

    private static CassieAnnouncementSummary SanitizeCassieSummary(CassieAnnouncementSummary src)
    {
        double pri = double.IsNaN(src.priority) || double.IsInfinity(src.priority)
            ? 0.0
            : Math.Round(src.priority, 3, MidpointRounding.AwayFromZero);
        if (pri == 0.0) pri = 0.0;

        return new CassieAnnouncementSummary
        {
            content = src.content ?? "",
            priority = pri,
            play_background = src.play_background,
            glitch_scale = RoundNonNegative(src.glitch_scale, 3),
        };
    }

    public const int MaxOutlinesPerPlayer = 16;
    public const int MaxOutlineViewers = 64;
    public const int MaxOutlineRoleList = 64;

    /// <summary>校验并规整 15.0 <c>/control/admin/outline</c> 的 <c>action</c>（支持 <c>list</c>/<c>add</c>/<c>remove</c>/<c>clear</c>）。</summary>
    public static bool TryNormalizeOutlineAction(string? rawAction, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(rawAction))
        {
            normalized = "";
            return false;
        }

        string a = rawAction!.Trim().ToLowerInvariant();
        if (a is "list" or "add" or "remove" or "clear")
        {
            normalized = a;
            return true;
        }

        normalized = "";
        return false;
    }

    /// <summary>
    /// 校验并规整 15.0 <c>/control/admin/outline</c> 的可选观众可见范围 <c>visibility</c>：
    /// 省略默认 <c>all</c>；支持 <c>all</c> / <c>team</c> / <c>roles</c> / <c>viewers</c>（兼容 <c>everyone</c>/<c>role</c>/<c>players</c>/<c>selection</c> 别名）。
    /// </summary>
    public static bool TryNormalizeOutlineVisibility(string? rawVisibility, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(rawVisibility))
        {
            normalized = "all";
            return true;
        }

        switch (rawVisibility!.Trim().ToLowerInvariant())
        {
            case "all":
            case "everyone":
                normalized = "all";
                return true;
            case "team":
                normalized = "team";
                return true;
            case "roles":
            case "role":
                normalized = "roles";
                return true;
            case "viewers":
            case "players":
            case "selection":
                normalized = "viewers";
                return true;
            default:
                normalized = "";
                return false;
        }
    }

    /// <summary>按 15.0 <c>Effects.Outlines</c> 底层类名反推对外可见范围短名。</summary>
    public static string ClassifyOutlineVisibilityType(string? effectTypeName)
    {
        if (string.IsNullOrWhiteSpace(effectTypeName))
            return "all";

        return effectTypeName!.Trim() switch
        {
            "TeamBasedOutlineEffect" => "team",
            "RoleBasedOutlineEffect" => "roles",
            "SelectionBasedOutlineEffect" => "viewers",
            _ => "all",
        };
    }

    /// <summary>将 LabAPI <c>AdminToy</c> 包装类名归类为稳定短标识（供 15.0 设施只读统计使用）。</summary>
    public static string ClassifyAdminToyCategory(string? wrapperTypeName)
    {
        if (string.IsNullOrWhiteSpace(wrapperTypeName))
            return "other";

        return wrapperTypeName!.Trim() switch
        {
            "TextToy" => "text",
            "PrimitiveObjectToy" => "primitive",
            "LightSourceToy" => "light",
            "InteractableToy" => "interactable",
            "InvisibleInteractableToy" => "interactable",
            "SpeakerToy" => "speaker",
            "WaypointToy" => "waypoint",
            "CameraToy" => "camera",
            "Scp079CameraToy" => "camera",
            "ShootingTargetToy" => "shooting_target",
            "ShootingTarget" => "shooting_target",
            "CapybaraToy" => "capybara",
            _ => "other",
        };
    }

    /// <summary>汇总场景中活动 <c>AdminToys</c> 的总数与分类计数。</summary>
    public static ScpSl15AdminToysSummary SummarizeAdminToys(IEnumerable<string?>? wrapperTypeNames)
    {
        var byType = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = 0;

        if (wrapperTypeNames != null)
        {
            foreach (string? name in wrapperTypeNames)
            {
                total++;
                string cat = ClassifyAdminToyCategory(name);
                byType[cat] = byType.TryGetValue(cat, out int cur) ? cur + 1 : 1;
            }
        }

        return new ScpSl15AdminToysSummary
        {
            total = total,
            by_type = byType,
        };
    }

    /// <summary>
    /// 校验并钳制 15.0 玩家描边参数：
    ///   - <c>thickness</c>（默认 2.0，钳制 0.1..10.0）；
    ///   - <c>stencilShrink</c>（默认 0.0，钳制 0.0..1.0）；
    ///   - <c>priority</c>（默认 0，钳制 -100..100）。
    /// 非有限浮点返回 <c>false</c>。
    /// </summary>
    public static bool TryNormalizeOutlineParams(
        float? thickness,
        float? stencilShrink,
        int? priority,
        out float normalizedThickness,
        out float normalizedShrink,
        out int normalizedPriority)
    {
        normalizedThickness = 2.0f;
        normalizedShrink = 0.0f;
        normalizedPriority = 0;

        if (thickness.HasValue)
        {
            float t = thickness.Value;
            if (float.IsNaN(t) || float.IsInfinity(t))
                return false;
            normalizedThickness = Math.Max(0.1f, Math.Min(10.0f, t));
        }

        if (stencilShrink.HasValue)
        {
            float s = stencilShrink.Value;
            if (float.IsNaN(s) || float.IsInfinity(s))
                return false;
            normalizedShrink = Math.Max(0.0f, Math.Min(1.0f, s));
        }

        if (priority.HasValue)
        {
            normalizedPriority = Math.Max(-100, Math.Min(100, priority.Value));
        }

        return true;
    }

    /// <summary>
    /// 检查同优先级描边冲突：15.0 游戏底层 <c>OutlineEffectController._activeOutlines</c> 为按 <c>Priority</c>
    /// 排序的 <c>SortedSet&lt;OutlineEffect&gt;</c>（<c>CompareTo</c> 仅比较 <c>Priority</c>），
    /// 重复优先级会导致集合去重与列表失配；在新增前校验可彻底规避。
    /// </summary>
    public static bool HasOutlinePriorityConflict(IEnumerable<int>? activePriorities, int candidatePriority)
    {
        if (activePriorities == null)
            return false;

        foreach (int p in activePriorities)
        {
            if (p == candidatePriority)
                return true;
        }
        return false;
    }

    /// <summary>将归一化 RGBA（0..1）格式化为大写十六进制色值（不透明输出 <c>#RRGGBB</c>，半透明输出 <c>#RRGGBBAA</c>）。</summary>
    public static string FormatColorHex(float r, float g, float b, float a)
    {
        byte rb = ClampColorByte(r);
        byte gb = ClampColorByte(g);
        byte bb = ClampColorByte(b);
        byte ab = ClampColorByte(a);
        return ab == 255
            ? $"#{rb:X2}{gb:X2}{bb:X2}"
            : $"#{rb:X2}{gb:X2}{bb:X2}{ab:X2}";
    }

    private static byte ClampColorByte(float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v) || v <= 0f)
            return 0;
        if (v >= 1f)
            return 255;
        return (byte)Math.Round(v * 255f, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 按优先级从候选门列表匹配目标门（返回 <see cref="DoorCandidate.Index"/>，未命中返回 -1）：
    ///   1. <c>DoorName</c> 精确匹配（非 None）；
    ///   2. <c>NameTag</c> 精确匹配；
    ///   3. <c>NameTag</c> 子串包含匹配；
    ///   4. <c>ObjectName</c> 精确匹配（优先非 DummyDoor）；
    ///   5. <c>ObjectName</c> 子串包含匹配（优先非 DummyDoor）；
    ///   6. 按房间名候选（如 15.0 的 <c>SzGarage</c> / <c>Garage</c> / <c>SzCassie</c> / <c>LczCheckpointC</c>）匹配对应房间的门（优先 Gate/BulkheadDoor 与有 NameTag 的门，排除 DummyDoor）。
    /// </summary>
    public static int SelectDoorCandidateIndex(
        string? query,
        IReadOnlyList<DoorCandidate>? candidates,
        IReadOnlyList<string>? roomNameCandidates = null)
    {
        if (string.IsNullOrWhiteSpace(query) || candidates == null || candidates.Count == 0)
            return -1;

        string tag = query!.Trim();

        // 1. DoorName 精确匹配（非 None）
        if (!string.Equals(tag, "None", StringComparison.OrdinalIgnoreCase))
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if (!string.Equals(candidates[i].DoorName, "None", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidates[i].DoorName, tag, StringComparison.OrdinalIgnoreCase))
                    return candidates[i].Index;
            }
        }

        // 2. NameTag 精确匹配
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].NameTag.Length > 0 &&
                string.Equals(candidates[i].NameTag, tag, StringComparison.OrdinalIgnoreCase))
                return candidates[i].Index;
        }

        // 3. NameTag 子串匹配
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].NameTag.Length > 0 &&
                candidates[i].NameTag.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0)
                return candidates[i].Index;
        }

        // 4. ObjectName 精确匹配（优先非 Dummy）
        int dummyExact = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].ObjectName.Length > 0 &&
                string.Equals(candidates[i].ObjectName, tag, StringComparison.OrdinalIgnoreCase))
            {
                if (!candidates[i].IsDummy)
                    return candidates[i].Index;
                if (dummyExact < 0)
                    dummyExact = candidates[i].Index;
            }
        }
        if (dummyExact >= 0)
            return dummyExact;

        // 5. ObjectName 子串匹配（优先非 Dummy）
        int dummySub = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].ObjectName.Length > 0 &&
                candidates[i].ObjectName.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (!candidates[i].IsDummy)
                    return candidates[i].Index;
                if (dummySub < 0)
                    dummySub = candidates[i].Index;
            }
        }
        if (dummySub >= 0)
            return dummySub;

        // 6. 房间名回退匹配（用于 15.0 无枚举门名的地表车库门 / 检查点 C 等，跳过 DummyDoor）
        if (roomNameCandidates != null && roomNameCandidates.Count > 0)
        {
            int bestIndex = -1;
            int bestScore = -1;
            for (int i = 0; i < candidates.Count; i++)
            {
                DoorCandidate c = candidates[i];
                if (c.IsDummy || c.RoomName.Length == 0)
                    continue;

                bool roomMatched = false;
                for (int r = 0; r < roomNameCandidates.Count; r++)
                {
                    if (string.Equals(c.RoomName, roomNameCandidates[r], StringComparison.OrdinalIgnoreCase))
                    {
                        roomMatched = true;
                        break;
                    }
                }
                if (!roomMatched)
                    continue;

                int score = ScoreRoomMatchedDoor(c);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = c.Index;
                }
            }
            if (bestIndex >= 0)
                return bestIndex;
        }

        return -1;
    }

    private static int ScoreRoomMatchedDoor(DoorCandidate c)
    {
        int score = 0;
        string cat = ClassifyDoorCategory(c.WrapperType);
        if (cat == "bulkhead" || cat == "gate") score += 4;
        else if (cat == "checkpoint") score += 3;
        else if (cat == "breakable") score += 2;
        else if (cat == "other") score += 1;

        if (c.NameTag.Length > 0) score += 2;
        return score;
    }

    private static FieldInfo? FindField(Type type, string name)
    {
        Type? cur = type;
        while (cur != null && cur != typeof(object))
        {
            FieldInfo? f = cur.GetField(name, AnyInstance | BindingFlags.DeclaredOnly);
            if (f != null) return f;
            cur = cur.BaseType;
        }
        return null;
    }

    private static bool ReadBool(FieldInfo? f, object target)
    {
        try { return f?.GetValue(target) is bool b && b; }
        catch { return false; }
    }

    private static double ReadDouble(FieldInfo? f, object target, double fallback)
    {
        try
        {
            object? raw = f?.GetValue(target);
            return ScpSl15Compat.TryConvertFiniteDouble(raw, out double v) ? v : fallback;
        }
        catch { return fallback; }
    }

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

    private static bool IsFinitePositive(double v) => IsFinite(v) && v > 0.01;

    private static double SanitizeFinite(double v, double fallback) =>
        double.IsNaN(v) || double.IsInfinity(v) ? fallback : v;

    private static double RoundNonNegative(double val, int digits)
    {
        if (double.IsNaN(val) || double.IsInfinity(val) || val < 0.0)
            return 0.0;
        double r = Math.Round(val, digits, MidpointRounding.AwayFromZero);
        return r == 0.0 ? 0.0 : r;
    }
}
