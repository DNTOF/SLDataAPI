// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LabApi.Features.Enums;
using SLDataAPI.Control;
using SLDataAPI.Data;
using SLDataAPI.Map;
using SLDataAPI.Modules;
using SLDataAPI.Services;
using UnityEngine;
using Decontamination = LabApi.Features.Wrappers.Decontamination;
using Door = LabApi.Features.Wrappers.Door;
using Elevator = LabApi.Features.Wrappers.Elevator;
using ElevatorGroup = Interactables.Interobjects.ElevatorGroup;
using Generator = LabApi.Features.Wrappers.Generator;
using Player = LabApi.Features.Wrappers.Player;
using Room = LabApi.Features.Wrappers.Room;
using Round = LabApi.Features.Wrappers.Round;
using Warhead = LabApi.Features.Wrappers.Warhead;

namespace SLDataAPI.Module.Map;

internal static class MapControlHandlers
{
    public static (int, string) MapLayoutAction()
    {
        object? layout = MapLayoutService.GetLayout();
        if (layout == null)
            return (200, ControlController.FormatJson(true, "ok", new { ready = false, count = 0, rooms = new object[0] }));
        return (200, ControlController.FormatJson(true, "ok", layout));
    }

    public static (int, string) MapSeedAction()
    {
        return (200, ControlController.FormatJson(true, "ok", new
        {
            ready = MapLayoutService.GetLayout() != null,
            seed = MapLayoutService.ReadSeed()
        }));
    }

    // ------------------------------------------------------------------
    // /control/map/facility —— 门/电梯/灯光控制（2.6；原 /control/map）
    // layout/seed 已拆到独立路径；此处仅 doors/elevators/lights。
    // ------------------------------------------------------------------
    public static (int, string) MapFacilityAction(string body)
    {
        var req = ControlController.ParseJsonPublic<MapControlRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.action))
            return (400, ControlController.FormatJson(false, Localization.T("缺少 action 字段（doors / elevators / lights / intercom）",
                "Missing action field (doors / elevators / lights / intercom)"), code: Localization.CodeInvalidArgument));

        string action = req.action.Trim().ToLowerInvariant();
        if (action is "layout" or "seed")
            return (400, ControlController.FormatJson(false, Localization.T("layout/seed 请分别调用 /control/map/layout 与 /control/map/seed",
                "Call /control/map/layout and /control/map/seed separately for layout/seed"),
                code: Localization.CodeInvalidArgument));

        // lights 新参数预校验（color / flicker_seconds / duration），非法值直接 400，不进主线程
        float lr = 0f, lg = 0f, lb = 0f, la = 0f, flicker = 0f;
        float lightsOffDuration = 30f;
        bool colorReset = false;
        if (action == "lights")
        {
            string lscope = string.IsNullOrWhiteSpace(req.scope) ? "type" : req.scope.Trim().ToLowerInvariant();
            if (lscope != "type" && lscope != "all")
                return (400, ControlController.FormatJson(false, Localization.F("无效 scope: {0}（支持 type / all）",
                    "Invalid scope: {0} (supported: type / all)", req.scope), code: Localization.CodeInvalidArgument));
            if (req.color != null &&
                !FeatureInputRules.TryParseColor(req.color, out lr, out lg, out lb, out la, out colorReset))
                return (400, ControlController.FormatJson(false, Localization.F("无效颜色: {0}（#RGB / #RRGGBB / #RRGGBBAA / reset）",
                    "Invalid color: {0} (#RGB / #RRGGBB / #RRGGBBAA / reset)", req.color),
                    new { code = "invalid_color" }, code: "invalid_color"));
            if (req.flicker_seconds.HasValue && !FeatureInputRules.TryClampFlicker(req.flicker_seconds.Value, out flicker))
                return (400, ControlController.FormatJson(false, Localization.T("无效 flicker_seconds", "Invalid flicker_seconds"),
                    new { code = "invalid_flicker" }, code: "invalid_flicker"));
            if (req.lights_off == true)
            {
                if (float.IsNaN(req.duration) || float.IsInfinity(req.duration) || req.duration < 0f)
                    return (400, ControlController.FormatJson(false, Localization.T("无效 duration（需为非负有限秒数）", "Invalid duration (must be a non-negative finite number of seconds)"),
                        code: Localization.CodeInvalidArgument));
                lightsOffDuration = Math.Max(1f, Math.Min(FeatureInputRules.MaxFlickerSeconds, req.duration));
            }
        }
        else if (action == "doors")
        {
            string dscope = string.IsNullOrWhiteSpace(req.scope) ? "type" : req.scope.Trim().ToLowerInvariant();
            if (dscope != "type" && dscope != "all" && dscope != "all_not_list")
                return (400, ControlController.FormatJson(false, Localization.F("无效 scope: {0}（支持 type / all / all_not_list）",
                    "Invalid scope: {0} (supported: type / all / all_not_list)", req.scope), code: Localization.CodeInvalidArgument));
        }
        else if (action == "elevators")
        {
            string escopeCheck = string.IsNullOrWhiteSpace(req.scope) ? "type" : req.scope.Trim().ToLowerInvariant();
            if (escopeCheck != "type" && escopeCheck != "all")
                return (400, ControlController.FormatJson(false, Localization.F("无效 scope: {0}（支持 type / all）",
                    "Invalid scope: {0} (supported: type / all)", req.scope), code: Localization.CodeInvalidArgument));
        }
        string? intercomDisplayText = null;
        float? intercomCooldown = null;
        if (action == "intercom")
        {
            if (req.display_text != null)
            {
                if (!FacilityLogic.TrySanitizeIntercomDisplayText(req.display_text, out string cleanText))
                    return (400, ControlController.FormatJson(false, Localization.F(
                        "无效 display_text 或超出长度上限（{0} 字符）",
                        "Invalid display_text or exceeds max length ({0} chars)",
                        FacilityLogic.MaxIntercomDisplayTextLength),
                        new { code = "invalid_display_text", max_length = FacilityLogic.MaxIntercomDisplayTextLength },
                        code: "invalid_display_text"));
                intercomDisplayText = cleanText;
            }

            if (req.cooldown_seconds.HasValue)
            {
                if (!FacilityLogic.TryNormalizeIntercomCooldown(req.cooldown_seconds, out float cd))
                    return (400, ControlController.FormatJson(false, Localization.F(
                        "无效 cooldown_seconds（需为非负有限秒数，上限 {0}）",
                        "Invalid cooldown_seconds (must be a non-negative finite number, max {0})",
                        FacilityLogic.MaxIntercomCooldownSeconds),
                        code: Localization.CodeInvalidArgument));
                intercomCooldown = cd;
            }

            if (intercomDisplayText == null && !req.reset && !intercomCooldown.HasValue)
                return (400, ControlController.FormatJson(false, Localization.T(
                    "action=intercom 至少需要提供 display_text / reset / cooldown_seconds 之一",
                    "action=intercom requires at least one of display_text / reset / cooldown_seconds"),
                    code: Localization.CodeInvalidArgument));
        }

        var (mapStatus, mapJson) = MainThreadExecutor.RunOnMainThread(() =>
        {
            switch (action)
            {
                case "doors":
                {
                    // scope: type（默认，按 door_type 单门）| all | all_not_list
                    string scope = string.IsNullOrWhiteSpace(req.scope)
                        ? "type"
                        : req.scope.Trim().ToLowerInvariant();

                    List<Door> targets;
                    int skipped = 0;
                    if (scope == "all")
                    {
                        var allDoors = Door.List.Where(d => d != null && !d.IsDestroyed).ToList();
                        targets = new List<Door>(allDoors.Count);
                        foreach (var d in allDoors)
                        {
                            if (FacilityProbe.ShouldSkipInBulkDoorScope(d))
                            {
                                skipped++;
                                continue;
                            }
                            targets.Add(d);
                        }
                    }
                    else if (scope == "all_not_list")
                    {
                        // 除 DoorType 枚举能匹配到的门之外的所有门（机关门/随机门等未列出的门）
                        var unmapped = Door.List.Where(d => d != null && !d.IsDestroyed && d.DoorName == DoorName.None).ToList();
                        targets = new List<Door>(unmapped.Count);
                        foreach (var d in unmapped)
                        {
                            if (FacilityProbe.ShouldSkipInBulkDoorScope(d))
                            {
                                skipped++;
                                continue;
                            }
                            targets.Add(d);
                        }
                    }
                    else
                    {
                        Door? door = FindDoor(req.door_type);
                        if (door == null)
                            throw new InvalidOperationException(Localization.F("未找到门: {0}", "Door not found: {0}", req.door_type));
                        targets = new List<Door> { door };
                    }

                    if (targets.Count == 0)
                        throw new InvalidOperationException(
                            scope == "type"
                                ? Localization.F("未找到门: {0}", "Door not found: {0}", req.door_type)
                                : Localization.T("未找到任何符合条件的门", "No matching doors found"));

                    // 逐门操作并防御：单门失败（已销毁/网络同步异常）不中断整批
                    int locked = 0, unlocked = 0, opened = 0, closed = 0, failed = 0;
                    foreach (var d in targets)
                    {
                        try
                        {
                            if (req.lock_door == true) { d.Lock(Interactables.Interobjects.DoorUtils.DoorLockReason.AdminCommand, true); locked++; }
                            else if (req.lock_door == false) { d.Lock(Interactables.Interobjects.DoorUtils.DoorLockReason.AdminCommand, false); unlocked++; }
                            if (req.open_door.HasValue)
                            {
                                d.IsOpened = req.open_door.Value;
                                if (req.open_door.Value) opened++; else closed++;
                            }
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            Log.Warn($"[SLDataAPI][Control] 门操作失败 ({d.NameTag}): {ex.Message}");
                        }
                    }

                    return (200, ControlController.FormatJson(true,
                        Localization.F("已处理 {0} 扇门（锁定 {1}/解锁 {2}/开 {3}/关 {4}/失败 {5}）",
                            "Processed {0} door(s) (locked {1}/unlocked {2}/opened {3}/closed {4}/failed {5})",
                            targets.Count, locked, unlocked, opened, closed, failed),
                        new
                        {
                            scope,
                            door_type = req.door_type,
                            count = targets.Count,
                            locked,
                            unlocked,
                            opened,
                            closed,
                            failed,
                            skipped,
                        }));
                }

                case "elevators":
                {
                    // scope: type（默认，按 elevator_type 匹配组）| all
                    string escope = string.IsNullOrWhiteSpace(req.scope)
                        ? "type"
                        : req.scope.Trim().ToLowerInvariant();

                    List<Elevator> targets;
                    int skipped = 0;
                    if (escope == "all")
                    {
                        var allElevators = Elevator.List.Where(e => e != null && !e.IsDestroyed && !e.IsPrefab).ToList();
                        targets = new List<Elevator>(allElevators.Count);
                        foreach (var e in allElevators)
                        {
                            if (FacilityProbe.ShouldSkipInBulkElevatorScope(e))
                            {
                                skipped++;
                                continue;
                            }
                            targets.Add(e);
                        }
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(req.elevator_type))
                            throw new InvalidOperationException(Localization.T("缺少 elevator_type 字段", "Missing elevator_type field"));

                        string typeKey = req.elevator_type.Trim();
                        // 1) 当前 ElevatorGroup 枚举名直接匹配（如 Nuke01/LczA01/GateA01/LczC01/Scp914——单轿厢粒度）
                        bool asGroup = Enum.TryParse<ElevatorGroup>(typeKey, true, out var group);
                        // 2) 跨版本别名（Nuke/GateA/GateB/Scp049/LczA/LczB/LczC/Scp914/ServerRoom/SzMiniwave——整组操作）
                        bool asAlias = TryResolveElevatorAlias(typeKey, out var aliasGroups);

                        if (!asGroup && !asAlias)
                            throw new InvalidOperationException(Localization.F(
                                "未知电梯类型: {0}（支持当前 ElevatorGroup 名如 Nuke01/LczA01/GateA01，或别名 Nuke/GateA/GateB/Scp049/LczA/LczB/LczC/Scp914/ServerRoom）",
                                "Unknown elevator type: {0} (use a current ElevatorGroup name such as Nuke01/LczA01/GateA01, or an alias such as Nuke/GateA/GateB/Scp049/LczA/LczB/LczC/Scp914/ServerRoom)",
                                req.elevator_type));

                        targets = Elevator.List
                            .Where(e => e != null && !e.IsDestroyed && !e.IsPrefab &&
                                        ((asGroup && e.Group == group) ||
                                         (asAlias && aliasGroups.Contains(e.Group))))
                            .ToList();
                        if (targets.Count == 0)
                            throw new InvalidOperationException(Localization.F("未找到电梯: {0}", "Elevator not found: {0}", req.elevator_type));
                    }

                    if (targets.Count == 0)
                        throw new InvalidOperationException(Localization.T("未找到任何电梯", "No elevators found"));

                    string cmd = (req.command ?? "").Trim().ToLowerInvariant();
                    bool sendMode = cmd == "send";
                    int delta = cmd switch
                    {
                        "up" => 1,
                        "down" => -1,
                        "send" => 0,
                        _ => throw new InvalidOperationException(Localization.F("未知 command: {0}（支持 up / down / send）",
                            "Unknown command: {0} (supported: up / down / send)", req.command)),
                    };
                    if (sendMode && req.level < 0)
                        throw new InvalidOperationException(Localization.T("command=send 需要 level 字段（非负整数目标楼层）",
                        "command=send requires the level field (a non-negative target floor)"));

                    int moved = 0, invalid = 0;
                    foreach (var el in targets)
                    {
                        try
                        {
                            // 楼层数只取一次（el.Doors = 该组电梯的楼层门数，即可用层数）
                            int floorCount = el.Doors.Count();
                            if (floorCount <= 0)
                            {
                                invalid++;
                                Log.Warn($"[SLDataAPI][Control] 电梯 {el.Group} 无可用楼层门（共 0 层），已跳过");
                                continue;
                            }

                            if (sendMode)
                            {
                                // 直达目标楼层（对齐 RA elevator send）：校验楼层存在
                                if (req.level >= floorCount)
                                {
                                    invalid++;
                                    Log.Warn($"[SLDataAPI][Control] 电梯 {el.Group} 无楼层 {req.level}（共 {floorCount} 层），已跳过");
                                    continue;
                                }
                                el.SetDestination(req.level, force: false);
                            }
                            else
                            {
                                // ★ up/down 必须按楼层数钳制：越界目标会让电梯状态机
                                //   每帧执行 _floorDoors[越界] 抛异常，状态机损坏后表现为
                                //   "自动触发/复位"怪象（ServerRoom 电梯仅 2 层，up 一次即顶天，
                                //   是重灾区；层数多的电梯不易触发）
                                int targetLevel = Math.Max(0, Math.Min(el.CurrentDestinationLevel + delta, floorCount - 1));
                                el.SetDestination(targetLevel, force: false);
                            }
                            moved++;
                        }
                        catch (Exception ex)
                        {
                            Log.Warn($"[SLDataAPI][Control] 电梯操作失败 ({el.Group}): {ex.Message}");
                        }
                    }

                    return (200, ControlController.FormatJson(true,
                        Localization.F("已向 {0}/{1} 部电梯发送 {2} 指令",
                            "Sent {2} command to {0}/{1} elevator(s)",
                            moved, targets.Count,
                            sendMode
                                ? Localization.F("直达 {0} 层", "direct to floor {0}", req.level)
                                : cmd),
                        new
                        {
                            scope = escope,
                            elevator_type = req.elevator_type,
                            command = cmd,
                            level = sendMode ? req.level : (int?)null,
                            moved,
                            invalid,
                            total = targets.Count,
                            skipped,
                        }));
                }

                case "lights":
                {
                    // scope=all：全部房间（忽略 room_type）；否则按 room_type
                    bool allRooms = string.Equals(req.scope?.Trim(), "all", StringComparison.OrdinalIgnoreCase);
                    List<Room> rooms;
                    if (allRooms)
                    {
                        rooms = Room.List.Where(r => r != null).ToList();
                    }
                    else
                    {
                        if (!TryParseRoomName(req.room_type, out var roomName))
                            throw new InvalidOperationException(Localization.F("无效房间类型: {0}", "Invalid room type: {0}", req.room_type));
                        // ★ N-05：同名房间可能有多处（Room.Get 返回集合），统一全部处理（此前只处理第一间）
                        rooms = Room.Get(roomName).ToList();
                    }
                    if (rooms.Count == 0)
                        throw new InvalidOperationException(Localization.F("未找到房间: {0}", "Room not found: {0}", req.room_type));

                    bool hasColor = req.color != null;
                    bool hasFlicker = req.flicker_seconds.HasValue;
                    int controllers = 0;
                    foreach (var room in rooms)
                    {
                        foreach (var lc in room.AllLightControllers)
                        {
                            controllers++;
                            if (hasColor)
                                lc.OverrideLightsColor = colorReset ? Color.clear : new Color(lr, lg, lb, la);

                            if (req.lights_off == true)
                                lc.FlickerLights(lightsOffDuration);
                            else if (hasFlicker)
                                lc.FlickerLights(flicker);
                            else if (req.lights_off == false || !hasColor)
                                lc.LightsEnabled = true; // 旧行为：未给 color/flicker 时 = 立即恢复照明
                        }
                    }

                    return (200, ControlController.FormatJson(true, "ok", new
                    {
                        room_type = allRooms ? "all" : req.room_type,
                        rooms = rooms.Count,
                        light_controllers = controllers,
                        lights_off = req.lights_off == true,
                        color = hasColor ? (colorReset ? "reset" : req.color) : null,
                        flicker_seconds = req.lights_off != true && hasFlicker ? flicker : (float?)null,
                    }));
                }

                case "intercom":
                {
                    var icomRoom = LabApi.Features.Wrappers.IntercomRoom.Instance;
                    if (icomRoom == null || icomRoom.IntercomBase == null)
                        return (409, ControlController.FormatJson(false, Localization.T("当前地图未找到广播台房间（IntercomRoom）",
                            "Intercom room not found on the current map"),
                            new { code = "intercom_not_found" }, code: "intercom_not_found"));

                    if (intercomDisplayText != null)
                    {
                        if (icomRoom.DisplayBase == null)
                            return (409, ControlController.FormatJson(false, Localization.T("广播台显示屏（IntercomDisplay）尚未就绪",
                                "Intercom display is not ready"),
                                new { code = "intercom_display_unavailable" }, code: "intercom_display_unavailable"));
                        icomRoom.OverrideDisplayText = intercomDisplayText;
                    }

                    if (req.reset)
                    {
                        icomRoom.State = PlayerRoles.Voice.IntercomState.Ready;
                        icomRoom.StateCooldown = 0.0;
                    }
                    else if (intercomCooldown.HasValue)
                    {
                        if (intercomCooldown.Value <= 0f)
                        {
                            icomRoom.State = PlayerRoles.Voice.IntercomState.Ready;
                            icomRoom.StateCooldown = 0.0;
                        }
                        else
                        {
                            icomRoom.State = PlayerRoles.Voice.IntercomState.Cooldown;
                            icomRoom.StateCooldown = intercomCooldown.Value;
                        }
                    }

                    return (200, ControlController.FormatJson(true, Localization.T("已更新广播台状态", "Updated intercom state"), ReadIntercomStatus()));
                }

                default:
                    return (404, ControlController.FormatJson(false, Localization.F("未知 action: {0}（支持 doors/elevators/lights/intercom）",
                        "Unknown action: {0} (supported: doors/elevators/lights/intercom)", req.action),
                        code: Localization.CodeNotFound));
            }
        }, out var err);

        // ★ 必须检查 err：lambda 内任何异常都会使 RunOnMainThread 返回 (0, null)，
        //   漏检查会让非法结果泄漏出去（HTTP 端表现为 STATUS=000 断连、WS 端 JValue 异常）
        if (err != null)
            return (400, ControlController.FormatJson(false, err.Message));

        return (mapStatus, mapJson);
    }

    // ------------------------------------------------------------------
    // /control/map/export —— 导出地图生成数据（seed 重建方案的数据采集）
    // 输出：Atlas 图集（RGBA base64）+ GlyphShapePair 表 + 各区域候选房间权重。
    // 在服务器上跑一次，把响应保存为 JSON 交给开发者即可。
    // ------------------------------------------------------------------
    public static (int, string) MapExportAction()
    {
        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            try
            {
                return (200, ControlController.FormatJson(true, "ok", MapExportService.Export()));
            }
            catch (Exception ex)
            {
                return (500, ControlController.FormatJson(false, Localization.F("导出失败: {0}", "Export failed: {0}", ex.Message),
                    code: Localization.CodeOperationFailed));
            }
        }, out var err);

        if (err != null)
            return (500, ControlController.FormatJson(false, Localization.F("导出失败: {0}", "Export failed: {0}", err.Message),
                code: Localization.CodeOperationFailed));

        return (status, json);
    }

    // ------------------------------------------------------------------
    // /control/map/status —— 设施状态快照（只读）
    // ------------------------------------------------------------------
    public static (int, string) MapStatusAction()
    {
        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            var data = new Dictionary<string, object?>
            {
                ["round"] = SafeValue<object>(() => new
                {
                    started = Round.IsRoundStarted,
                    ended = Round.IsRoundEnded,
                    duration_seconds = (int)Round.Duration.TotalSeconds,
                    locked = Round.IsLocked,
                    lobby_locked = Round.IsLobbyLocked,
                    players = Player.ReadyList.Count(),
                    authenticated_players = Player.AuthenticatedList.Count(),
                    dummies = Player.DummyList.Count(),
                    total_deaths = Round.TotalDeaths,
                    killed_by_scps = Round.KilledBySCPs,
                    escaped_class_d = Round.EscapedClassD,
                    escaped_scientists = Round.EscapedScientists,
                    surviving_scps = Round.SurvivingSCPs,
                    changed_into_zombies = Round.ChangedIntoZombies,
                }),
                ["decontamination"] = SafeValue<object>(() => new
                {
                    status = Decontamination.Status.ToString(),
                    is_decontaminating = Decontamination.IsDecontaminating,
                    server_time = Math.Round(ReadDecontaminationTime(), 1),
                }),
                ["generators"] = SafeValue<object>(() =>
                {
                    var rawItems = new List<(bool IsEmergency, bool Engaged)>();
                    var list = new List<object>();
                    foreach (var g in Generator.List)
                    {
                        if (g == null) continue;
                        var room = FacilityProbe.ResolveGeneratorRoom(g);
                        var (typeName, isEmergency) = FacilityLogic.ClassifyGeneratorType(g.Base?.GetType().Name);
                        bool engaged = g.Engaged;
                        rawItems.Add((isEmergency, engaged));
                        Vector3 pos = g.Position;
                        EmergencyGeneratorExtra? emergency = isEmergency
                            ? FacilityLogic.TryReadEmergencyGeneratorExtra(g.Base)
                            : null;

                        var item = new Dictionary<string, object?>
                        {
                            ["room"] = room?.Name.ToString() ?? "",
                            ["zone"] = room?.Zone.ToString() ?? "",
                            ["type"] = typeName,
                            ["is_emergency"] = isEmergency,
                            ["position"] = new { x = Math.Round(pos.x, 1), y = Math.Round(pos.y, 1), z = Math.Round(pos.z, 1) },
                            ["engaged"] = engaged,
                            ["activating"] = g.Activating,
                            ["remaining_time"] = (int)g.RemainingTime,
                            ["is_open"] = g.IsOpen,
                            ["is_unlocked"] = g.IsUnlocked,
                        };
                        if (emergency != null)
                            item["emergency"] = emergency;
                        list.Add(item);
                    }
                    var summary = FacilityLogic.SummarizeGenerators(rawItems);
                    return new
                    {
                        total = summary.Total,
                        engaged = summary.Engaged,
                        scp079_total = summary.Scp079Total,
                        scp079_engaged = summary.Scp079Engaged,
                        emergency_total = summary.EmergencyTotal,
                        emergency_engaged = summary.EmergencyEngaged,
                        list,
                    };
                }),
                ["warhead"] = SafeValue<object>(() => new
                {
                    exists = Warhead.Exists,
                    lever = Warhead.LeverStatus,
                    locked = Warhead.IsLocked,
                    authorized = Warhead.IsAuthorized,
                    in_progress = Warhead.IsDetonationInProgress,
                    detonated = Warhead.IsDetonated,
                    time_until_detonation = Warhead.IsDetonationInProgress ? Math.Round(Warhead.DetonationTime, 1) : (double?)null,
                }),
                ["scp914"] = SafeValue<object>(ReadScp914Status),
                ["holiday"] = SafeValue(HolidayRuntime.Snapshot),
            };
            data["intercom"] = SafeValue<object>(ReadIntercomStatus);
            data["cassie"] = SafeValue<object>(ControlController.ReadCassieStatusPublic);
            data["display_kit"] = SafeValue<object>(() => SLDataApiModuleHost.DisplayKit?.GetCompactStatus() ?? new { loaded = false });
            data["facilities_15"] = SafeValue<object>(FacilityProbe.CollectSnapshot);
            return (200, ControlController.FormatJson(true, "ok", data));
        }, out var err);
        return err != null ? (400, ControlController.FormatJson(false, err.Message)) : (status, json);
    }

    // 进程级缓存跨版本设施反射成员，避免每次 /control/map/status 重复拼接键与查表
    private static readonly Lazy<MemberInfo?> DecontaminationTimeMember =
        new Lazy<MemberInfo?>(() =>
            ReflectionLookup.FindFirstMember(typeof(Decontamination), "ElapsedTime", "ServerTime"));

    private static readonly Lazy<(MemberInfo? Knob, MemberInfo? IsUpgrading)> Scp914Members =
        new Lazy<(MemberInfo?, MemberInfo?)>(() =>
        {
            Type? scp914Type = ReflectionLookup.FindFirstType(
                "LabApi.Features.Wrappers.Scp914Room",
                "LabApi.Features.Wrappers.Scp914");
            if (scp914Type == null)
                return (null, null);
            return (
                ReflectionLookup.FindMember(scp914Type, "KnobSetting"),
                ReflectionLookup.FindMember(scp914Type, "IsUpgrading"));
        });

    private static readonly Lazy<MemberInfo?> IntercomCurSpeakerMember =
        new Lazy<MemberInfo?>(() =>
            ReflectionLookup.FindMember(typeof(PlayerRoles.Voice.Intercom), "_curSpeaker"));

    /// <summary>
    /// 读取 SCP:SL 15.0 广播台（<c>LabApi.Features.Wrappers.IntercomRoom</c>）只读状态快照；
    /// 仅在 <c>Starting</c> / <c>InUse</c> 时附加当前发言者标识（不含 IP），规避冷却/就绪阶段 <c>_curSpeaker</c> 残留。
    /// </summary>
    private static IntercomStatusSnapshot ReadIntercomStatus()
    {
        var icomRoom = LabApi.Features.Wrappers.IntercomRoom.Instance;
        var icomBase = icomRoom?.IntercomBase;
        if (icomRoom == null || icomBase == null)
            return FacilityLogic.BuildIntercomStatus(false, null, 0.0, false, "");

        string state = icomRoom.State.ToString();
        double remaining = icomBase.RemainingTime;
        bool bypass = icomBase.BypassMode;
        string overrideText = "";
        try
        {
            if (icomRoom.DisplayBase != null)
                overrideText = icomRoom.OverrideDisplayText ?? "";
        }
        catch { /* 显示屏未就绪时忽略 */ }

        IntercomSpeakerInfo? speaker = null;
        if (FacilityLogic.IsIntercomSpeakingState(state) &&
            ReflectionLookup.TryGetValue(IntercomCurSpeakerMember.Value, icomBase, out object? rawHub) &&
            rawHub is ReferenceHub hub &&
            hub != null)
        {
            try
            {
                var sp = Player.Get(hub);
                if (sp != null)
                {
                    speaker = new IntercomSpeakerInfo
                    {
                        nickname = sp.Nickname ?? "",
                        userid = sp.UserId ?? "",
                        player_id = sp.PlayerId,
                    };
                }
            }
            catch { /* 发言者已离线或销毁时省略 */ }
        }

        return FacilityLogic.BuildIntercomStatus(true, state, remaining, bypass, overrideText, speaker);
    }

    /// <summary>
    /// 跨版本读取 LCZ 净化计时：15.0（LabAPI 1.2）改名为 <c>ElapsedTime (float)</c>，
    /// 14.x（LabAPI 1.1）为 <c>ServerTime (double)</c>；对外 JSON 保持 <c>server_time</c> 字段兼容。
    /// </summary>
    private static double ReadDecontaminationTime()
    {
        if (ReflectionLookup.TryGetValue(DecontaminationTimeMember.Value, null, out object? raw) &&
            GameEntityLogic.TryConvertFiniteDouble(raw, out double value))
            return value;
        return 0.0;
    }

    /// <summary>
    /// 跨版本读取 SCP-914 状态：15.0（LabAPI 1.2）包装类改名为 <c>Scp914Room</c>，
    /// 14.x（LabAPI 1.1）为 <c>Scp914</c>；均经静态 <c>KnobSetting</c> 与 <c>IsUpgrading</c> 读取。
    /// </summary>
    private static object? ReadScp914Status()
    {
        var (knobMember, upgradingMember) = Scp914Members.Value;
        if (knobMember == null || upgradingMember == null)
            return null;

        if (!ReflectionLookup.TryGetValue(knobMember, null, out object? knobRaw) ||
            !ReflectionLookup.TryGetValue(upgradingMember, null, out object? upgradingRaw))
            return null;

        return new
        {
            knob = knobRaw?.ToString() ?? "",
            is_upgrading = upgradingRaw is bool b && b,
        };
    }

    /// <summary>
    /// 电梯类型别名解析：经 <see cref="GameEntityLogic.ResolveElevatorGroupNames"/> 映射并动态解析为
    /// 当前运行版本实际存在的 <see cref="ElevatorGroup"/> 枚举值（14.x 与 15.0 共用，无编译期硬编码新增枚举成员）。
    /// </summary>
    private static bool TryResolveElevatorAlias(string typeKey, out HashSet<ElevatorGroup> resolved)
    {
        resolved = new HashSet<ElevatorGroup>();
        var candidateNames = GameEntityLogic.ResolveElevatorGroupNames(typeKey);
        for (int i = 0; i < candidateNames.Count; i++)
        {
            if (Enum.TryParse<ElevatorGroup>(candidateNames[i], true, out var parsed))
                resolved.Add(parsed);
        }
        return resolved.Count > 0;
    }

    /// <summary>
    /// 房间枚举名解析：自动双向兼容 14.x <c>Outside</c> 与 15.0 <c>SzExterior</c>。
    /// </summary>
    private static bool TryParseRoomName(string? input, out MapGeneration.RoomName roomName)
    {
        roomName = default;
        var candidates = GameEntityLogic.ResolveRoomNameCandidates(input);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (Enum.TryParse<MapGeneration.RoomName>(candidates[i], true, out roomName))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 解析门标识：优先 LabAPI 的 DoorName 枚举（旧 EXILED DoorType 名称大多一致），
    /// 再按 NameTag 精确 / 包含匹配；仍未命中时按游戏对象名与 15.0 新增房间名（如 SzGarage / Garage / LczCheckpointC）兜底。
    /// </summary>
    private static Door? FindDoor(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        string tag = input!.Trim();

        if (Enum.TryParse<DoorName>(tag, true, out var doorName) && doorName != DoorName.None)
        {
            var byEnum = Door.Get(doorName);
            if (byEnum != null) return byEnum;
        }

        Door? direct = Door.Get(tag)
               ?? Door.List.FirstOrDefault(d => string.Equals(d.NameTag, tag, StringComparison.OrdinalIgnoreCase))
               ?? Door.List.FirstOrDefault(d =>
                   !string.IsNullOrEmpty(d.NameTag) &&
                   d.NameTag!.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0);
        if (direct != null)
            return direct;

        var doors = Door.List.Where(d => d != null && !d.IsDestroyed).ToList();
        if (doors.Count == 0)
            return null;

        var candidates = new List<DoorCandidate>(doors.Count);
        for (int i = 0; i < doors.Count; i++)
        {
            var d = doors[i];
            string wrapperType = d.GetType().Name;
            string objName = "";
            try { objName = d.GameObject != null ? d.GameObject.name : ""; } catch { }
            string roomName = "";
            try
            {
                var firstRoom = d.Rooms.FirstOrDefault(r => r != null);
                if (firstRoom != null)
                    roomName = firstRoom.Name.ToString();
            }
            catch { }

            candidates.Add(new DoorCandidate(
                index: i,
                doorName: d.DoorName.ToString(),
                nameTag: d.NameTag,
                objectName: objName,
                wrapperType: wrapperType,
                roomName: roomName,
                isDummy: string.Equals(wrapperType, "DummyDoor", StringComparison.OrdinalIgnoreCase)));
        }

        var roomCandidates = GameEntityLogic.ResolveRoomNameCandidates(tag);
        int matchedIndex = FacilityLogic.SelectDoorCandidateIndex(tag, candidates, roomCandidates);
        return matchedIndex >= 0 && matchedIndex < doors.Count ? doors[matchedIndex] : null;
    }

    private static T? SafeValue<T>(Func<T?> f) where T : class
    {
        try { return f(); }
        catch { return null; }
    }
}

/// <summary>POST /control/map/facility —— 地图设施控制请求。</summary>
internal sealed class MapControlRequest
{
    public string action { get; set; } = "";
    public string door_type { get; set; } = "";
    public bool? lock_door { get; set; }
    public bool? open_door { get; set; }
    public string scope { get; set; } = "";
    public string elevator_type { get; set; } = "";
    public string command { get; set; } = "";
    public int level { get; set; } = -1;
    public string room_type { get; set; } = "";
    public bool? lights_off { get; set; }
    public float duration { get; set; } = 30f;
    public string? color { get; set; }
    public string? display_text { get; set; }
    public bool reset { get; set; }
    public float? cooldown_seconds { get; set; }
    public float? flicker_seconds { get; set; }
}
