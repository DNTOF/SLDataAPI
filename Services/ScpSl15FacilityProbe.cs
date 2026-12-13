// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LabApi.Features.Enums;
using UnityEngine;
using Door = LabApi.Features.Wrappers.Door;
using Elevator = LabApi.Features.Wrappers.Elevator;
using Generator = LabApi.Features.Wrappers.Generator;
using Hazard = LabApi.Features.Wrappers.Hazard;
using Room = LabApi.Features.Wrappers.Room;

namespace SLDataAPI.Services;

/// <summary>
/// SCP:SL 15.0 新增设施（<c>BarbedWireHazard</c> / <c>MetalGateHazard</c> / <c>MultipleDoorController</c> /
/// <c>EmergencyDoorRelease</c> / 新门包装类 / <c>EmergencyGenerator</c>）的运行时采集桥接。
///
/// 性能与线程安全策略：
///   - 必须在 Unity 主线程调用；
///   - 场景静态设施（铁丝网、金属门禁、联动门组、应急开门按钮）每回合首次采集后缓存，
///     在回合切换（<see cref="InvalidateRoundCache"/>）时清空，避免高频轮询 <c>/control/map/status</c> 重复扫描场景对象；
///   - 实时动态集合（<c>Door.List</c>、<c>Hazard.List</c>、<c>Generator.List</c>）直接 O(N) 读取且逐项异常隔离。
/// </summary>
public static class ScpSl15FacilityProbe
{
    private static readonly object StaticCacheLock = new();
    private static bool _staticSceneScanned;
    private static List<ScpSl15LinkedDoorGroup> _cachedLinkedGroups = new();
    private static List<ScpSl15HazardEntry> _cachedBarbedWires = new();
    private static List<ScpSl15HazardEntry> _cachedMetalGates = new();
    private static int _cachedEmergencyDoorReleases;

    // 进程级缓存 15.0 场景组件类型与反射字段，14.x 下首次查不到即缓存为 null
    private static readonly Lazy<Type?> BarbedWireType = new(() => ReflectionLookup.FindType("Hazards.BarbedWireHazard"));
    private static readonly Lazy<Type?> MetalGateType = new(() => ReflectionLookup.FindType("Hazards.MetalGateHazard"));
    private static readonly Lazy<Type?> MultipleDoorType = new(() => ReflectionLookup.FindType("Interactables.Interobjects.MultipleDoorController"));
    private static readonly Lazy<Type?> EmergencyDoorReleaseType = new(() => ReflectionLookup.FindType("Interactables.Interobjects.EmergencyDoorRelease"));
    private static readonly Lazy<FieldInfo?> MultipleDoorDoorsField = new(() =>
        MultipleDoorType.Value?.GetField("_doors", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance));

    // 进程级缓存 15.0 设施座机电话反射成员（LandlinePhone.AllInstances 为静态列表，无需场景扫描）
    private static readonly Lazy<Type?> LandlinePhoneType = new(() =>
        ReflectionLookup.FindType("PlayerRoles.Voice.LandlinePhones.LandlinePhone"));
    private static readonly Lazy<MemberInfo?> LandlineAllInstancesMember = new(() =>
        LandlinePhoneType.Value != null ? ReflectionLookup.FindMember(LandlinePhoneType.Value, "AllInstances") : null);
    private static readonly Lazy<MemberInfo?> LandlinePhoneNameMember = new(() =>
        LandlinePhoneType.Value != null ? ReflectionLookup.FindMember(LandlinePhoneType.Value, "PhoneName") : null);
    private static readonly Lazy<MemberInfo?> LandlineCurStateMember = new(() =>
        LandlinePhoneType.Value != null ? ReflectionLookup.FindMember(LandlinePhoneType.Value, "CurState") : null);
    private static readonly Lazy<MemberInfo?> LandlinePositionMember = new(() =>
        LandlinePhoneType.Value != null ? ReflectionLookup.FindMember(LandlinePhoneType.Value, "Position") : null);

    /// <summary>清空本回合静态场景设施缓存（回合开始 / 等待玩家 / 布局重置时调用）。</summary>
    public static void InvalidateRoundCache()
    {
        lock (StaticCacheLock)
        {
            _staticSceneScanned = false;
            _cachedLinkedGroups = new List<ScpSl15LinkedDoorGroup>();
            _cachedBarbedWires = new List<ScpSl15HazardEntry>();
            _cachedMetalGates = new List<ScpSl15HazardEntry>();
            _cachedEmergencyDoorReleases = 0;
        }
    }

    /// <summary>
    /// 按世界坐标解析所在房间：优先走游戏原生 <c>Room.TryGetRoomAtPosition</c>（14.x 及网格/射线命中路径零变化）；
    /// 在 15.0 下，若非网格地表房间（<c>NotAlignedWithGrid == true</c>，未写入 <c>RoomsByCoords</c>）因飞行高度或缝隙导致
    /// 15 m 垂直射线漏检，则按 <c>RoomIdentifier.WorldspaceBounds</c> 最小包含包围盒兜底（避免大范围 <c>SzExterior</c> 遮蔽室内建筑）。
    /// 必须在 Unity 主线程调用。
    /// </summary>
    public static bool TryResolveRoomAtPosition(Vector3 worldPos, out Room? room)
    {
        room = null;
        try
        {
            if (Room.TryGetRoomAtPosition(worldPos, out Room? direct) && direct != null)
            {
                room = direct;
                return true;
            }
        }
        catch { /* 忽略 */ }

#if SCPSL15
        try
        {
            var all = global::MapGeneration.RoomIdentifier.AllRoomIdentifiers;
            if (all == null || all.Count == 0)
                return false;

            var ids = new List<global::MapGeneration.RoomIdentifier>(all.Count);
            var boundsList = new List<RoomBoundsEntry>(all.Count);
            foreach (var id in all)
            {
                if (id == null)
                    continue;
                try
                {
                    Bounds b = id.WorldspaceBounds;
                    Vector3 min = b.min;
                    Vector3 max = b.max;
                    if (max.x - min.x <= 1e-4f || max.y - min.y <= 1e-4f || max.z - min.z <= 1e-4f)
                        continue;
                    ids.Add(id);
                    boundsList.Add(new RoomBoundsEntry(min.x, max.x, min.y, max.y, min.z, max.z));
                }
                catch { /* 单个房间包围盒读取失败跳过 */ }
            }

            int bestIdx = ScpSl15FacilityLogic.SelectTightestContainingRoomIndex(
                worldPos.x, worldPos.y, worldPos.z, boundsList);
            if (bestIdx >= 0)
            {
                room = Room.Get(ids[bestIdx]);
                return room != null;
            }
        }
        catch { /* 兜底定位失败保持 null */ }
#endif

        return false;
    }

    /// <summary>解析发电机所在房间（优先 <c>Generator.Room</c>，缺失时按世界坐标及 15.0 包围盒兜底，兼容地表应急发电机）。</summary>
    public static Room? ResolveGeneratorRoom(Generator? g)
    {
        if (g == null)
            return null;

        try
        {
            if (g.Room != null)
                return g.Room;
        }
        catch { /* 忽略 */ }

        try
        {
            if (TryResolveRoomAtPosition(g.Position, out Room? atPos) && atPos != null)
                return atPos;
        }
        catch { /* 忽略 */ }

        return null;
    }

    /// <summary>判断门是否应被批量门操作（<c>scope=all</c> / <c>scope=all_not_list</c>）跳过。</summary>
    public static bool ShouldSkipInBulkDoorScope(Door? door)
    {
        if (door == null)
            return true;

        try
        {
            string wrapperName = door.GetType().Name;
            bool ignoreRa = false;
            if (door.Base != null)
            {
                MemberInfo? m = ReflectionLookup.FindMember(door.Base.GetType(), "IgnoreRemoteAdmin");
                if (ReflectionLookup.TryGetValue(m, door.Base, out object? raw) && raw is bool b)
                    ignoreRa = b;
            }
            return ScpSl15FacilityLogic.ShouldSkipInBulkDoorScope(wrapperName, ignoreRa);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>判断电梯是否应被批量电梯操作（<c>scope=all</c>）跳过（例如 15.0 地表小波次重生演出电梯）。</summary>
    public static bool ShouldSkipInBulkElevatorScope(Elevator? elevator)
    {
        if (elevator == null)
            return true;

        try
        {
            string? chamberTypeName = elevator.Base?.GetType().Name;
            string groupName = elevator.Group.ToString();
            return ScpSl15FacilityLogic.ShouldSkipInBulkElevatorScope(chamberTypeName, groupName);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>收集 15.0 发电机完整明细（供 <c>/control/map/export</c> 与回放 <c>map.json</c> 使用）。</summary>
    public static List<object> CollectGeneratorsForExport()
    {
        var result = new List<object>();
        try
        {
            foreach (var g in Generator.List)
            {
                if (g == null) continue;
                try
                {
                    var room = ResolveGeneratorRoom(g);
                    var (typeName, isEmergency) = ScpSl15FacilityLogic.ClassifyGeneratorType(g.Base?.GetType().Name);
                    Vector3 pos = g.Position;
                    EmergencyGeneratorExtra? emergency = isEmergency
                        ? ScpSl15FacilityLogic.TryReadEmergencyGeneratorExtra(g.Base)
                        : null;

                    var entry = new Dictionary<string, object?>
                    {
                        ["type"] = typeName,
                        ["is_emergency"] = isEmergency,
                        ["room"] = room?.Name.ToString() ?? "",
                        ["zone"] = room?.Zone.ToString() ?? "",
                        ["x"] = Math.Round(pos.x, 1),
                        ["y"] = Math.Round(pos.y, 1),
                        ["z"] = Math.Round(pos.z, 1),
                        ["engaged"] = g.Engaged,
                        ["activating"] = g.Activating,
                        ["remaining_time"] = (int)g.RemainingTime,
                        ["is_open"] = g.IsOpen,
                        ["is_unlocked"] = g.IsUnlocked,
                    };
                    if (emergency != null)
                        entry["emergency"] = emergency;

                    result.Add(entry);
                }
                catch { /* 单台发电机异常跳过 */ }
            }
        }
        catch { /* 忽略 */ }

        return result;
    }

    /// <summary>收集 15.0 新增设施只读快照（主线程调用）。</summary>
    public static ScpSl15FacilitiesSnapshot CollectSnapshot()
    {
        EnsureStaticSceneScanned();

        List<ScpSl15LinkedDoorGroup> linkedGroups;
        List<ScpSl15HazardEntry> barbedWires;
        List<ScpSl15HazardEntry> metalGates;
        int emergencyReleases;

        lock (StaticCacheLock)
        {
            linkedGroups = _cachedLinkedGroups;
            barbedWires = _cachedBarbedWires;
            metalGates = _cachedMetalGates;
            emergencyReleases = _cachedEmergencyDoorReleases;
        }

        var doorSummary = CollectDoorSummary();
        int envHazards = 0;
        try { envHazards = Hazard.List.Count(h => h != null && !h.IsDestroyed); }
        catch { envHazards = 0; }
        var landlinePhones = CollectLandlinePhones();
        var adminToys = CollectAdminToysSummary();

        return new ScpSl15FacilitiesSnapshot
        {
            doors = doorSummary,
            linked_door_group_count = linkedGroups.Count,
            linked_door_groups = linkedGroups,
            barbed_wire_count = barbedWires.Count,
            barbed_wire_hazards = barbedWires,
            metal_gate_count = metalGates.Count,
            metal_gate_hazards = metalGates,
            emergency_door_release_count = emergencyReleases,
            environmental_hazard_count = envHazards,
            landline_phones = landlinePhones,
            admin_toys = adminToys,
        };
    }

    /// <summary>收集场景中活动 <c>AdminToys</c> 的只读分类汇总（跳过预制体与已销毁对象）。</summary>
    public static ScpSl15AdminToysSummary CollectAdminToysSummary()
    {
        var names = new List<string?>();
#if SCPSL15
        try
        {
            foreach (var toy in LabApi.Features.Wrappers.AdminToy.List)
            {
                if (toy == null || toy.IsDestroyed || toy.IsPrefab)
                    continue;
                names.Add(toy.GetType().Name);
            }
        }
        catch { /* 忽略 */ }
#endif
        return ScpSl15FacilityLogic.SummarizeAdminToys(names);
    }

    /// <summary>收集 15.0 场景座机电话实时状态快照（读取静态 <c>LandlinePhone.AllInstances</c>，零场景扫描）。</summary>
    public static ScpSl15LandlineSummary CollectLandlinePhones()
    {
        var entries = new List<ScpSl15LandlinePhoneEntry>();
        try
        {
            if (ReflectionLookup.TryGetValue(LandlineAllInstancesMember.Value, null, out object? rawList) &&
                rawList is IEnumerable phones)
            {
                MemberInfo? nameMember = LandlinePhoneNameMember.Value;
                MemberInfo? stateMember = LandlineCurStateMember.Value;
                MemberInfo? posMember = LandlinePositionMember.Value;

                foreach (object? phone in phones)
                {
                    if (phone == null)
                        continue;
                    if (phone is UnityEngine.Object uo && uo == null)
                        continue;

                    try
                    {
                        string phoneName = ReflectionLookup.TryGetValue(nameMember, phone, out object? rawName)
                            ? (rawName?.ToString() ?? "")
                            : "";
                        string state = ReflectionLookup.TryGetValue(stateMember, phone, out object? rawState)
                            ? (rawState?.ToString() ?? "")
                            : "";

                        Vector3 pos = Vector3.zero;
                        if (ReflectionLookup.TryGetValue(posMember, phone, out object? rawPos) && rawPos is Vector3 vp)
                            pos = vp;
                        else if (phone is Component comp && comp != null)
                            pos = comp.transform.position;

                        Room? room = null;
                        TryResolveRoomAtPosition(pos, out room);

                        entries.Add(new ScpSl15LandlinePhoneEntry
                        {
                            name = phoneName,
                            state = state,
                            room = room?.Name.ToString() ?? "",
                            zone = room?.Zone.ToString() ?? "",
                            x = Math.Round(pos.x, 1),
                            y = Math.Round(pos.y, 1),
                            z = Math.Round(pos.z, 1),
                        });
                    }
                    catch { /* 单台座机读取异常跳过 */ }
                }
            }
        }
        catch { /* 忽略 */ }

        return ScpSl15FacilityLogic.SummarizeLandlinePhones(entries, LandlineCallProbe.TryGetActiveUserCount());
    }

    private static ScpSl15DoorSummary CollectDoorSummary()
    {
        var byType = new Dictionary<string, int>(StringComparer.Ordinal);
        var unmappedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int total = 0;

        try
        {
            foreach (var d in Door.List)
            {
                if (d == null || d.IsDestroyed) continue;
                total++;

                string cat = ScpSl15FacilityLogic.ClassifyDoorCategory(d.GetType().Name);
                byType[cat] = byType.TryGetValue(cat, out int cur) ? cur + 1 : 1;

                if (d.DoorName == DoorName.None && !string.IsNullOrWhiteSpace(d.NameTag))
                    unmappedTags.Add(d.NameTag.Trim());
            }
        }
        catch { /* 忽略 */ }

        return new ScpSl15DoorSummary
        {
            total = total,
            by_type = byType,
            named_unmapped_tags = unmappedTags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    private static void EnsureStaticSceneScanned()
    {
        lock (StaticCacheLock)
        {
            if (_staticSceneScanned)
                return;
        }

        var linkedGroups = ScanMultipleDoorControllers();
        var barbedWires = ScanComponentHazards(BarbedWireType.Value);
        var metalGates = ScanComponentHazards(MetalGateType.Value);
        int emergencyReleases = CountSceneComponents(EmergencyDoorReleaseType.Value);

        lock (StaticCacheLock)
        {
            _cachedLinkedGroups = linkedGroups;
            _cachedBarbedWires = barbedWires;
            _cachedMetalGates = metalGates;
            _cachedEmergencyDoorReleases = emergencyReleases;
            _staticSceneScanned = true;
        }
    }

    private static List<ScpSl15LinkedDoorGroup> ScanMultipleDoorControllers()
    {
        var list = new List<ScpSl15LinkedDoorGroup>();
        Type? ctrlType = MultipleDoorType.Value;
        FieldInfo? doorsField = MultipleDoorDoorsField.Value;
        if (ctrlType == null || doorsField == null)
            return list;

        try
        {
#pragma warning disable CS0618
            UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(ctrlType);
#pragma warning restore CS0618
            foreach (UnityEngine.Object obj in found)
            {
                if (obj == null) continue;
                try
                {
                    if (doorsField.GetValue(obj) is not Array arr || arr.Length == 0)
                        continue;

                    var doorNames = new List<string>();
                    var roomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (object? item in arr)
                    {
                        if (item is not global::Interactables.Interobjects.DoorUtils.DoorVariant dv || dv == null)
                            continue;

                        Door? wrapped = Door.Get(dv);
                        string label = !string.IsNullOrWhiteSpace(wrapped?.NameTag)
                            ? wrapped!.NameTag.Trim()
                            : (wrapped != null && wrapped.DoorName != DoorName.None
                                ? wrapped.DoorName.ToString()
                                : dv.gameObject.name);
                        doorNames.Add(label);

                        if (wrapped != null)
                        {
                            foreach (var r in wrapped.Rooms)
                            {
                                if (r != null)
                                    roomNames.Add(r.Name.ToString());
                            }
                        }
                    }

                    if (doorNames.Count == 0)
                        continue;

                    list.Add(new ScpSl15LinkedDoorGroup
                    {
                        name = obj.name ?? "",
                        door_count = doorNames.Count,
                        doors = doorNames,
                        rooms = roomNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                    });
                }
                catch { /* 单个控制器异常跳过 */ }
            }
        }
        catch { /* 忽略 */ }

        return list;
    }

    private static List<ScpSl15HazardEntry> ScanComponentHazards(Type? compType)
    {
        var list = new List<ScpSl15HazardEntry>();
        if (compType == null)
            return list;

        try
        {
#pragma warning disable CS0618
            UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(compType);
#pragma warning restore CS0618
            foreach (UnityEngine.Object obj in found)
            {
                if (obj is not Component comp || comp == null)
                    continue;
                try
                {
                    Vector3 pos = comp.transform.position;
                    Room? room = null;
                    TryResolveRoomAtPosition(pos, out room);

                    list.Add(new ScpSl15HazardEntry
                    {
                        name = comp.gameObject != null ? comp.gameObject.name : "",
                        room = room?.Name.ToString() ?? "",
                        zone = room?.Zone.ToString() ?? "",
                        x = Math.Round(pos.x, 1),
                        y = Math.Round(pos.y, 1),
                        z = Math.Round(pos.z, 1),
                    });
                }
                catch { /* 单个危险区异常跳过 */ }
            }
        }
        catch { /* 忽略 */ }

        return list;
    }

    private static int CountSceneComponents(Type? compType)
    {
        if (compType == null)
            return 0;

        try
        {
#pragma warning disable CS0618
            return UnityEngine.Object.FindObjectsOfType(compType).Length;
#pragma warning restore CS0618
        }
        catch
        {
            return 0;
        }
    }
}
