// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using InventorySystem;
using InventorySystem.Items;
using InventorySystem.Items.Usables.Scp330;
using Mirror;
using NetworkManagerUtils.Dummies;
using PlayerRoles;
using SLDataAPI.Data;
using SLDataAPI.Services;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;
using Round = LabApi.Features.Wrappers.Round;
using Warhead = LabApi.Features.Wrappers.Warhead;
using Generator = LabApi.Features.Wrappers.Generator;
using Decontamination = LabApi.Features.Wrappers.Decontamination;

namespace SLDataAPI.Control;

/// <summary>
/// 新增控制端点：物品栏、糖果（节日门控）、设施状态快照、玩家数据扩展字段。
/// 节日相关逻辑统一走 HolidayRuntime + HolidayGate：不可用时返回结构化 409 / 501，不抛 500。
/// </summary>
public static partial class ControlController
{
    // ------------------------------------------------------------------
    // /control/player/inventory —— list（只读）| add | remove | clear
    // ------------------------------------------------------------------
    private static (int, string) PlayerInventoryAction(string body)
    {
        var req = Parse<InventoryRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.T("缺少 target 字段", "Missing target field"), code: Localization.CodeInvalidArgument));
        if (!FeatureInputRules.IsInventoryAction(req.action, out string action))
            return (400, Json(false, Localization.F("未知 action: {0}（支持 list/add/remove/clear）",
                "Unknown action: {0} (supported: list/add/remove/clear)", req.action), code: Localization.CodeInvalidArgument));

        ItemType itemType = ItemType.None;
        int amount = 1;
        if (action is "add" or "remove")
        {
            if (!TryParseItemType(req.item, out itemType))
                return (400, Json(false, Localization.F("无效物品名: {0}", "Invalid item name: {0}", req.item),
                    new { code = "invalid_item" }, code: "invalid_item"));
            if (IsAmmoType(itemType))
                return (400, Json(false, Localization.T("弹药不是物品栏物品，暂不支持通过本端点增减",
                        "Ammunition is not an inventory item and cannot be added or removed through this endpoint"),
                    new { code = "ammo_not_supported" }, code: "ammo_not_supported"));
            int max = action == "add" ? FeatureInputRules.MaxItemAdd : FeatureInputRules.MaxItemRemove;
            if (!FeatureInputRules.TryValidateAmount(req.amount, max, out amount))
                return (400, Json(false, Localization.F("amount 超出上限 {0}", "amount exceeds the limit of {0}", max),
                    new { code = "amount_exceeds_limit", max }, code: "amount_exceeds_limit"));
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            var p = FindPlayer(req.target) ?? throw new InvalidOperationException(
                Localization.F("找不到玩家: {0}", "Player not found: {0}", req.target));
            switch (action)
            {
                case "list":
                    return (200, Json(true, "ok", DescribeInventory(p)));

                case "add":
                {
                    var gate = HolidayRuntime.CheckItem(itemType);
                    if (!gate.Available)
                        return (gate.Status, Json(false, gate.Message, gate.ToData()));

                    var added = new List<object>();
                    for (int i = 0; i < amount; i++)
                    {
                        if (p.IsInventoryFull) break;
                        var it = p.AddItem(itemType, ItemAddReason.AdminCommand);
                        if (it == null) break;
                        added.Add(DescribeItemEntry(it));
                    }
                    if (added.Count == 0)
                    {
                        bool full = p.IsInventoryFull;
                        return (409, Json(false, full
                            ? Localization.T("物品栏已满", "Inventory is full")
                            : Localization.T("物品发放失败（游戏拒绝添加）", "Item grant failed (the game rejected the add)"), new
                        {
                            code = full ? "inventory_full" : "add_failed",
                            inventory = DescribeInventory(p),
                        }));
                    }
                    return (200, Json(true, Localization.F("已发放 {0}/{1} 个 {2}",
                        "Granted {0}/{1} × {2}", added.Count, amount, itemType), new
                    {
                        requested = amount,
                        added,
                        inventory = DescribeInventory(p),
                    }));
                }

                case "remove":
                {
                    int before = p.Items.Count(x => x != null && x.Type == itemType);
                    if (before > 0) p.RemoveItem(itemType, amount);
                    int after = p.Items.Count(x => x != null && x.Type == itemType);
                    return (200, Json(true, Localization.F("已移除 {0} 个 {1}",
                        "Removed {0} × {1}", before - after, itemType), new
                    {
                        requested = amount,
                        removed = before - after,
                        inventory = DescribeInventory(p),
                    }));
                }

                case "clear":
                {
                    int items = p.Items.Count();
                    int ammoKinds = p.Ammo.Count(kv => kv.Value > 0);
                    p.ClearInventory(clearAmmo: req.clear_ammo, clearItems: true);
                    return (200, Json(true, Localization.T("物品栏已清空", "Inventory cleared"), new
                    {
                        cleared_items = items,
                        cleared_ammo_types = req.clear_ammo ? ammoKinds : 0,
                        inventory = DescribeInventory(p),
                    }));
                }

                default:
                    return (400, Json(false, Localization.F("未知 action: {0}", "Unknown action: {0}", action),
                        code: Localization.CodeInvalidArgument));
            }
        }, out var err);
        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    /// <summary>/control/player/data 用：不按 IP 匹配（PlayerId → UserId → 昵称精确 → LabAPI 模糊昵称）。</summary>
    private static Player? FindPlayerWithoutIp(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        return PlayerLookup.Find(target, Player.List,
                   p => p.PlayerId, p => p.UserId, _ => null, p => p.Nickname, allowIp: false)
               ?? Player.GetByNickname(target, requireFullMatch: true)
               ?? Player.GetByNickname(target);
    }

    private static bool TryParseItemType(string? name, out ItemType type)
    {
        type = ItemType.None;
        if (string.IsNullOrWhiteSpace(name)) return false;
        return Enum.TryParse(name!.Trim(), true, out type) &&
               type != ItemType.None &&
               Enum.IsDefined(typeof(ItemType), type);
    }

    private static bool IsAmmoType(ItemType t) => t.ToString().StartsWith("Ammo", StringComparison.Ordinal);

    private static object DescribeItemEntry(LabApi.Features.Wrappers.Item item) =>
#if SCPSL15
        new
        {
            type = item.Type.ToString(),
            serial = item.Serial,
            flags = ScpSl15Compat.SplitFlagsNames(item.TierFlags.ToString()),
            rarity = item.Rarity.ToString(),
        };
#else
        new
        {
            type = item.Type.ToString(),
            serial = item.Serial,
        };
#endif

    private static object DescribeInventory(Player p)
    {
        var items = SafeList(() => p.Items.Where(x => x != null)
            .Select(DescribeItemEntry).ToList());
        var ammo = SafeValue(() => p.Ammo.Where(kv => kv.Value > 0)
            .ToDictionary(kv => kv.Key.ToString(), kv => (int)kv.Value));
        return new
        {
            nickname = p.Nickname,
            player_id = p.PlayerId,
            count = items.Count,
            capacity = 8,
            items,
            ammo,
        };
    }

    // ------------------------------------------------------------------
    // /control/player/candy —— 给 SCP-330 糖果（指定 / 随机），节日糖果运行时门控
    // ------------------------------------------------------------------
    private static (int, string) PlayerCandyAction(string body)
    {
        var req = Parse<CandyRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.T("缺少 target 字段", "Missing target field"), code: Localization.CodeInvalidArgument));
        if (!FeatureInputRules.TryValidateAmount(req.amount, FeatureInputRules.MaxCandyGive, out int amount))
            return (400, Json(false, Localization.F("amount 超出上限 {0}",
                    "amount exceeds the limit of {0}", FeatureInputRules.MaxCandyGive),
                new { code = "amount_exceeds_limit", max = FeatureInputRules.MaxCandyGive },
                code: "amount_exceeds_limit"));

        string candyName = (req.candy ?? "").Trim();
        bool random = candyName.Length == 0 || candyName.Equals("random", StringComparison.OrdinalIgnoreCase);
        CandyKindID kind = CandyKindID.None;
        if (!random && (!Enum.TryParse(candyName, true, out kind) || kind == CandyKindID.None ||
                        !Enum.IsDefined(typeof(CandyKindID), kind)))
        {
            return (400, Json(false, Localization.F("无效糖果名: {0}", "Invalid candy name: {0}", req.candy), new
            {
                code = "invalid_candy",
                valid = Enum.GetNames(typeof(CandyKindID)).Where(n => n != "None").ToArray(),
            }));
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            var p = FindPlayer(req.target) ?? throw new InvalidOperationException(
                Localization.F("找不到玩家: {0}", "Player not found: {0}", req.target));

            if (!random)
            {
                var gate = HolidayRuntime.CheckCandy(kind);
                if (!gate.Available)
                {
                    var data = gate.ToData();
                    data["available_candies"] = HolidayRuntime.CandyPoolKinds().ToArray();
                    return (gate.Status, Json(false, gate.Message, data));
                }
            }

            var given = new List<string>();
            for (int i = 0; i < amount; i++)
            {
                CandyKindID k = random ? Scp330Candies.GetRandom() : kind;
                int before = CandyCount(p);
                p.ReferenceHub.GrantCandy(k, ItemAddReason.AdminCommand);
                if (CandyCount(p) <= before) break; // 背包满 / 糖果袋满
                given.Add(k.ToString());
            }

            var result = new
            {
                requested = amount,
                given,
                bag = SafeList(() => Scp330Bag.TryGetBag(p.ReferenceHub, out var bag) && bag != null
                    ? bag.Candies.Select(c => (object)c.ToString()).ToList()
                    : new List<object>()),
                candy_pool = HolidayRuntime.CandyPool(),
                active_holiday = HolidayFeatures.ActiveHoliday(),
            };
            if (given.Count == 0)
                return (409, Json(false, Localization.T("糖果发放失败（物品栏或糖果袋已满）",
                        "Candy grant failed (inventory or candy bag is full)"), new
                {
                    code = "candy_bag_full",
                    result.bag,
                    result.candy_pool,
                    result.active_holiday,
                }));
            return (200, Json(true, Localization.F("已发放 {0}/{1} 颗糖果",
                        "Granted {0}/{1} candy item(s)", given.Count, amount), result));
        }, out var err);
        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    private static int CandyCount(Player p)
    {
        try
        {
            return Scp330Bag.TryGetBag(p.ReferenceHub, out var bag) && bag != null ? bag.Candies.Count : 0;
        }
        catch { return 0; }
    }

    // ------------------------------------------------------------------
    // /control/map/status —— 设施状态快照（只读）
    // ------------------------------------------------------------------
    private static (int, string) MapStatusAction()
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
#if SCPSL15
                    authenticated_players = Player.AuthenticatedList.Count(),
                    dummies = Player.DummyList.Count(),
#endif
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
#if SCPSL15
                    var rawItems = new List<(bool IsEmergency, bool Engaged)>();
                    var list = new List<object>();
                    foreach (var g in Generator.List)
                    {
                        if (g == null) continue;
                        var room = ScpSl15FacilityProbe.ResolveGeneratorRoom(g);
                        var (typeName, isEmergency) = ScpSl15FacilityLogic.ClassifyGeneratorType(g.Base?.GetType().Name);
                        bool engaged = g.Engaged;
                        rawItems.Add((isEmergency, engaged));
                        Vector3 pos = g.Position;
                        EmergencyGeneratorExtra? emergency = isEmergency
                            ? ScpSl15FacilityLogic.TryReadEmergencyGeneratorExtra(g.Base)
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
                    var summary = ScpSl15FacilityLogic.SummarizeGenerators(rawItems);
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
#else
                    var list = Generator.List.Where(g => g != null).Select(g => new
                    {
                        room = g.Room?.Name.ToString() ?? "",
                        engaged = g.Engaged,
                        activating = g.Activating,
                        remaining_time = (int)g.RemainingTime,
                        is_open = g.IsOpen,
                        is_unlocked = g.IsUnlocked,
                    }).ToList();
                    return new { total = list.Count, engaged = list.Count(x => x.engaged), list };
#endif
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
#if SCPSL15
            data["intercom"] = SafeValue<object>(ReadIntercomStatus);
            data["cassie"] = SafeValue<object>(ReadCassieStatus);
            data["display_kit"] = SafeValue<object>(DisplayKitService.GetCompactStatus);
            data["facilities_15"] = SafeValue<object>(ScpSl15FacilityProbe.CollectSnapshot);
#endif
            return (200, Json(true, "ok", data));
        }, out var err);
        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    // 进程级缓存跨版本设施反射成员，避免每次 /control/map/status 重复拼接键与查表
    private static readonly Lazy<System.Reflection.MemberInfo?> DecontaminationTimeMember =
        new Lazy<System.Reflection.MemberInfo?>(() =>
            ReflectionLookup.FindFirstMember(typeof(Decontamination), "ElapsedTime", "ServerTime"));

    private static readonly Lazy<(System.Reflection.MemberInfo? Knob, System.Reflection.MemberInfo? IsUpgrading)> Scp914Members =
        new Lazy<(System.Reflection.MemberInfo?, System.Reflection.MemberInfo?)>(() =>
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

#if SCPSL15
    private static readonly Lazy<System.Reflection.MemberInfo?> IntercomCurSpeakerMember =
        new Lazy<System.Reflection.MemberInfo?>(() =>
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
            return ScpSl15FacilityLogic.BuildIntercomStatus(false, null, 0.0, false, "");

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
        if (ScpSl15FacilityLogic.IsIntercomSpeakingState(state) &&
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

        return ScpSl15FacilityLogic.BuildIntercomStatus(true, state, remaining, bypass, overrideText, speaker);
    }

    /// <summary>读取 SCP:SL 15.0 CASSIE 播报队列只读快照（主线程调用）。</summary>
    private static CassieStatusSnapshot ReadCassieStatus()
    {
        bool speaking = LabApi.Features.Wrappers.Announcer.IsSpeaking;
        var curAnn = global::Cassie.CassieAnnouncementDispatcher.CurrentAnnouncement;
        CassieAnnouncementSummary? curSummary = curAnn == null ? null : ToCassieSummary(curAnn);

        var queuedList = new List<CassieAnnouncementSummary>();
        var preview = global::Cassie.CassieAnnouncementDispatcher.AllAnnouncementsPreview;
        if (preview != null)
        {
            foreach (var ann in preview)
            {
                if (ann != null)
                    queuedList.Add(ToCassieSummary(ann));
            }
        }

        return ScpSl15FacilityLogic.BuildCassieStatus(speaking, curSummary, queuedList);
    }

    // ------------------------------------------------------------------
    // /control/admin/outline —— SCP:SL 15.0 玩家描边高亮控制（list | add | remove | clear）
    // ------------------------------------------------------------------
    private static (int, string) PlayerOutlineAction(string body)
    {
        var req = Parse<OutlineRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.T("缺少 target 字段", "Missing target field"), code: Localization.CodeInvalidArgument));
        if (!ScpSl15FacilityLogic.TryNormalizeOutlineAction(req.action, out string action))
            return (400, Json(false, Localization.F("未知 action: {0}（支持 list / add / remove / clear）",
                "Unknown action: {0} (supported: list / add / remove / clear)", req.action), code: Localization.CodeInvalidArgument));

        float r = 1f, g = 1f, b = 0f, a = 1f;
        float thickness = 2.0f, shrink = 0.0f;
        int priority = 0;
        string visibility = "all";
        Team visibleTeam = Team.Dead;
        RoleTypeId[] excludedRoles = Array.Empty<RoleTypeId>();
        RoleTypeId[] visibleRoles = Array.Empty<RoleTypeId>();
        List<string> viewerQueries = new List<string>();

        if (action == "add")
        {
            string colorStr = string.IsNullOrWhiteSpace(req.color) ? "#FFFF00" : req.color!.Trim();
            if (!FeatureInputRules.TryParseColor(colorStr, out r, out g, out b, out a, out bool isReset) || isReset)
                return (400, Json(false, Localization.F("无效颜色: {0}（支持 #RGB / #RRGGBB / #RRGGBBAA）",
                    "Invalid color: {0} (supported: #RGB / #RRGGBB / #RRGGBBAA)", req.color),
                    new { code = "invalid_color" }, code: "invalid_color"));

            if (!ScpSl15FacilityLogic.TryNormalizeOutlineParams(
                    req.thickness, req.stencil_shrink, req.priority,
                    out thickness, out shrink, out priority))
                return (400, Json(false, Localization.T("无效的描边参数（thickness / stencil_shrink / priority）",
                    "Invalid outline parameters (thickness / stencil_shrink / priority)"), code: Localization.CodeInvalidArgument));

            if (!ScpSl15FacilityLogic.TryNormalizeOutlineVisibility(req.visibility, out visibility))
                return (400, Json(false, Localization.F("无效 visibility: {0}（支持 all / team / roles / viewers）",
                    "Invalid visibility: {0} (supported: all / team / roles / viewers)", req.visibility),
                    new { code = "invalid_visibility" }, code: "invalid_visibility"));

            if (visibility == "team")
            {
                if (string.IsNullOrWhiteSpace(req.visible_team) ||
                    !Enum.TryParse(req.visible_team!.Trim(), true, out visibleTeam) ||
                    !Enum.IsDefined(typeof(Team), visibleTeam))
                {
                    return (400, Json(false, Localization.F("visibility=team 需要有效的 visible_team: {0}",
                        "visibility=team requires a valid visible_team: {0}", req.visible_team ?? ""),
                        new { code = "invalid_team" }, code: "invalid_team"));
                }

                if (req.excluded_roles != null && req.excluded_roles.Count > 0)
                {
                    if (req.excluded_roles.Count > ScpSl15FacilityLogic.MaxOutlineRoleList)
                        return (400, Json(false, Localization.F("excluded_roles 数量超出上限（{0}）",
                            "excluded_roles exceeds the limit ({0})", ScpSl15FacilityLogic.MaxOutlineRoleList),
                            new { code = "too_many_roles", max = ScpSl15FacilityLogic.MaxOutlineRoleList },
                            code: "too_many_roles"));

                    var parsedExcluded = new List<RoleTypeId>();
                    var seenExcluded = new HashSet<RoleTypeId>();
                    foreach (string rawRole in req.excluded_roles)
                    {
                        if (string.IsNullOrWhiteSpace(rawRole) ||
                            !Enum.TryParse(rawRole.Trim(), true, out RoleTypeId roleId) ||
                            !Enum.IsDefined(typeof(RoleTypeId), roleId))
                        {
                            return (400, Json(false, Localization.F("无效 excluded_roles 角色名: {0}",
                                "Invalid role name in excluded_roles: {0}", rawRole ?? ""),
                                new { code = "invalid_role" }, code: "invalid_role"));
                        }
                        if (seenExcluded.Add(roleId))
                            parsedExcluded.Add(roleId);
                    }
                    excludedRoles = parsedExcluded.ToArray();
                }
            }
            else if (visibility == "roles")
            {
                if (req.visible_roles == null || req.visible_roles.Count == 0)
                    return (400, Json(false, Localization.T("visibility=roles 需要非空 visible_roles 列表",
                        "visibility=roles requires a non-empty visible_roles list"),
                        new { code = "invalid_role" }, code: "invalid_role"));

                if (req.visible_roles.Count > ScpSl15FacilityLogic.MaxOutlineRoleList)
                    return (400, Json(false, Localization.F("visible_roles 数量超出上限（{0}）",
                        "visible_roles exceeds the limit ({0})", ScpSl15FacilityLogic.MaxOutlineRoleList),
                        new { code = "too_many_roles", max = ScpSl15FacilityLogic.MaxOutlineRoleList },
                        code: "too_many_roles"));

                var parsedRoles = new List<RoleTypeId>();
                var seenRoles = new HashSet<RoleTypeId>();
                foreach (string rawRole in req.visible_roles)
                {
                    if (string.IsNullOrWhiteSpace(rawRole) ||
                        !Enum.TryParse(rawRole.Trim(), true, out RoleTypeId roleId) ||
                        !Enum.IsDefined(typeof(RoleTypeId), roleId))
                    {
                        return (400, Json(false, Localization.F("无效 visible_roles 角色名: {0}",
                            "Invalid role name in visible_roles: {0}", rawRole ?? ""),
                            new { code = "invalid_role" }, code: "invalid_role"));
                    }
                    if (seenRoles.Add(roleId))
                        parsedRoles.Add(roleId);
                }
                visibleRoles = parsedRoles.ToArray();
            }
            else if (visibility == "viewers")
            {
                if (req.viewers == null || req.viewers.Count == 0)
                    return (400, Json(false, Localization.T("visibility=viewers 需要非空 viewers 玩家列表",
                        "visibility=viewers requires a non-empty viewers list"),
                        new { code = "invalid_viewers" }, code: "invalid_viewers"));

                foreach (string rawViewer in req.viewers)
                {
                    if (!string.IsNullOrWhiteSpace(rawViewer))
                        viewerQueries.Add(rawViewer.Trim());
                }

                if (viewerQueries.Count == 0)
                    return (400, Json(false, Localization.T("visibility=viewers 需要非空 viewers 玩家列表",
                        "visibility=viewers requires a non-empty viewers list"),
                        new { code = "invalid_viewers" }, code: "invalid_viewers"));

                if (viewerQueries.Count > ScpSl15FacilityLogic.MaxOutlineViewers)
                    return (400, Json(false, Localization.F("viewers 数量超出上限（{0}）",
                        "viewers exceeds the limit ({0})", ScpSl15FacilityLogic.MaxOutlineViewers),
                        new { code = "too_many_viewers", max = ScpSl15FacilityLogic.MaxOutlineViewers },
                        code: "too_many_viewers"));
            }
        }
        else if (action == "remove")
        {
            if (!req.outline_id.HasValue || req.outline_id.Value < 0)
                return (400, Json(false, Localization.T("action=remove 需要非负整数 outline_id",
                    "action=remove requires a non-negative integer outline_id"), code: Localization.CodeInvalidArgument));
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            var p = Player.Get(req.target) ?? FindPlayerWithoutIp(req.target);
            if (p == null)
                return (404, Json(false, Localization.F("未找到玩家: {0}", "Player not found: {0}", req.target),
                    code: Localization.CodeNotFound));

            var fpcRole = p.ReferenceHub?.roleManager?.CurrentRole as PlayerRoles.FirstPersonControl.IFpcRole;
            var ctrl = fpcRole?.FpcModule?.CharacterModelInstance?.OutlineController;
            if (ctrl == null)
                return (409, Json(false, Localization.T("目标玩家当前角色不支持描边（需存活的第一人称角色）",
                    "Target player's current role does not support outlines (requires an active first-person role)"),
                    new { code = "outline_unsupported_role", role = p.Role.ToString() },
                    code: "outline_unsupported_role"));

            switch (action)
            {
                case "list":
                {
                    var items = new List<object>();
                    foreach (var oe in ctrl.AllAvailableOutlines)
                    {
                        if (oe == null) continue;
                        items.Add(DescribeOutlineEffect(oe));
                    }
                    return (200, Json(true, "ok", new
                    {
                        nickname = p.Nickname ?? "",
                        userid = p.UserId ?? "",
                        player_id = p.PlayerId,
                        count = items.Count,
                        max = ScpSl15FacilityLogic.MaxOutlinesPerPlayer,
                        outlines = items,
                    }));
                }

                case "add":
                {
                    var activePriorities = new List<int>();
                    foreach (var oe in ctrl.AllAvailableOutlines)
                    {
                        if (oe != null)
                            activePriorities.Add(oe.Priority);
                    }

                    if (activePriorities.Count >= ScpSl15FacilityLogic.MaxOutlinesPerPlayer)
                        return (409, Json(false, Localization.F("目标玩家描边数已达上限（{0}）",
                            "Target player has reached the outline limit ({0})", ScpSl15FacilityLogic.MaxOutlinesPerPlayer),
                            new { code = "outline_limit_reached", max = ScpSl15FacilityLogic.MaxOutlinesPerPlayer },
                            code: "outline_limit_reached"));

                    if (ScpSl15FacilityLogic.HasOutlinePriorityConflict(activePriorities, priority))
                        return (409, Json(false, Localization.F("目标玩家已存在优先级为 {0} 的描边，请更换 priority 或先移除/清空",
                            "Target player already has an active outline with priority {0}; choose a different priority or remove/clear first", priority),
                            new { code = "outline_priority_conflict", priority },
                            code: "outline_priority_conflict"));

                    Effects.Outlines.OutlineEffect effect;
                    var outlineColor = new Color(r, g, b, a);
                    if (visibility == "team")
                    {
                        effect = new Effects.Outlines.TeamBasedOutlineEffect(
                            priority,
                            outlineColor,
                            thickness,
                            shrink,
                            req.see_through_walls,
                            req.fill,
                            null,
                            visibleTeam,
                            excludedRoles);
                    }
                    else if (visibility == "roles")
                    {
                        effect = new Effects.Outlines.RoleBasedOutlineEffect(
                            priority,
                            outlineColor,
                            thickness,
                            shrink,
                            req.see_through_walls,
                            req.fill,
                            null,
                            visibleRoles);
                    }
                    else if (visibility == "viewers")
                    {
                        var hubs = new List<ReferenceHub>();
                        var seen = new HashSet<ReferenceHub>();
                        foreach (string vq in viewerQueries)
                        {
                            var vp = Player.Get(vq) ?? FindPlayerWithoutIp(vq);
                            if (vp == null || vp.ReferenceHub == null)
                                return (404, Json(false, Localization.F("未找到 viewers 中的玩家: {0}",
                                    "Viewer player not found: {0}", vq),
                                    new { code = "viewer_not_found", viewer = vq }, code: "viewer_not_found"));
                            if (seen.Add(vp.ReferenceHub))
                                hubs.Add(vp.ReferenceHub);
                        }

                        effect = new Effects.Outlines.SelectionBasedOutlineEffect(
                            priority,
                            outlineColor,
                            thickness,
                            shrink,
                            req.see_through_walls,
                            req.fill,
                            null,
                            hubs);
                    }
                    else
                    {
                        effect = new Effects.Outlines.OutlineEffect(
                            priority,
                            outlineColor,
                            thickness,
                            shrink,
                            req.see_through_walls,
                            req.fill,
                            null);
                    }

                    if (!p.TryAddOutline(effect))
                        return (409, Json(false, Localization.T("添加描边失败（角色状态不可用）",
                            "Failed to add outline (character state unavailable)"),
                            code: Localization.CodeConflict));

                    return (200, Json(true, Localization.T("已添加玩家描边", "Player outline added"), DescribeOutlineEffect(effect)));
                }

                case "remove":
                {
                    int oid = req.outline_id!.Value;
                    if (!p.TryRemoveOutline(oid))
                        return (404, Json(false, Localization.F("未找到描边 ID: {0}", "Outline ID not found: {0}", oid),
                            new { code = "outline_not_found", outline_id = oid },
                            code: "outline_not_found"));

                    return (200, Json(true, Localization.T("已移除玩家描边", "Player outline removed"), new
                    {
                        outline_id = oid,
                        removed = true,
                    }));
                }

                case "clear":
                {
                    p.RemoveAllOutlines();
                    return (200, Json(true, Localization.T("已清空玩家全部描边", "Cleared all outlines on player"), new
                    {
                        cleared = true,
                    }));
                }

                default:
                    return (400, Json(false, Localization.T("未知 action", "Unknown action"), code: Localization.CodeInvalidArgument));
            }
        }, out var err);

        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    private static Dictionary<string, object?> DescribeOutlineEffect(Effects.Outlines.OutlineEffect oe)
    {
        var c = oe.OutlineColor;
        var dict = new Dictionary<string, object?>
        {
            ["outline_id"] = oe.OutlineId,
            ["priority"] = oe.Priority,
            ["color"] = ScpSl15FacilityLogic.FormatColorHex(c.r, c.g, c.b, c.a),
            ["thickness"] = Math.Round(oe.OutlineThickness, 2),
            ["stencil_shrink"] = Math.Round(oe.StencilShrink, 3),
            ["see_through_walls"] = oe.SeeThroughWalls,
            ["fill"] = oe.Fill,
            ["visibility"] = ScpSl15FacilityLogic.ClassifyOutlineVisibilityType(oe.GetType().Name),
        };

        if (oe is Effects.Outlines.TeamBasedOutlineEffect teamEff)
        {
            dict["visible_team"] = teamEff.TargetTeam.ToString();
            if (teamEff.ExcludedTeamRoles != null && teamEff.ExcludedTeamRoles.Length > 0)
                dict["excluded_roles"] = teamEff.ExcludedTeamRoles.Select(role => role.ToString()).ToArray();
        }
        else if (oe is Effects.Outlines.RoleBasedOutlineEffect roleEff)
        {
            dict["visible_roles"] = roleEff.Role != null
                ? roleEff.Role.Select(role => role.ToString()).ToArray()
                : Array.Empty<string>();
        }
        else if (oe is Effects.Outlines.SelectionBasedOutlineEffect selEff)
        {
            int count = selEff.Hubs != null ? selEff.Hubs.Count(h => h != null) : 0;
            dict["viewer_count"] = count;
        }

        return dict;
    }

    private static CassieAnnouncementSummary ToCassieSummary(global::Cassie.CassieAnnouncement ann) =>
        new CassieAnnouncementSummary
        {
            content = ann.Payload.Content ?? "",
            priority = ann.Priority,
            play_background = ann.Payload.PlayBackground,
            glitch_scale = ann.GlitchScale,
        };

    // ------------------------------------------------------------------
    // /control/admin/display —— SCP:SL 15.0 DisplayKit 受控屏幕 UI 画布管理
    // ------------------------------------------------------------------
    private static (int, string) DisplayAction(string body, string? actor)
    {
        var req = Parse<DisplayRequest>(body);
        if (req == null || !DisplayKitPolicy.TryNormalizeAction(req.action, out string action))
            return (400, Json(false, Localization.F(
                "未知 action: {0}（支持 list / show / update / visibility / remove / clear）",
                "Unknown action: {0} (supported: list / show / update / visibility / remove / clear)",
                req?.action ?? ""), code: Localization.CodeInvalidArgument));

        string key = "";
        if (action is "show" or "update" or "visibility" or "remove")
        {
            if (!DisplayKitPolicy.TryValidateKey(req.key, out key))
                return (400, Json(false, Localization.T(
                    "无效或缺少 key（1..64 位，仅允许字母、数字、点、下划线、连字符与冒号）",
                    "Missing or invalid key (1..64 chars; allowed: letters, digits, '.', '_', '-', ':')"),
                    new { code = "invalid_display_key" }, code: "invalid_display_key"));
        }

        string? sanitizedText = null;
        DisplayNormalizedStyle? style = null;
        float duration = 0f;
        bool hasDuration = false;
        float? updateFontSize = null;
        Color? updateTextColor = null;
        bool updateBackground = false;
        Color? updateBackgroundColor = null;
        float? updateOpacity = null;
        int? updateSortOrder = null;
        bool? updateVisible = null;

        if (action == "show")
        {
            if (!DisplayKitPolicy.TrySanitizeText(req.text, allowEmpty: false, out string cleanText))
                return (400, Json(false, Localization.F(
                    "缺少有效 text 或超出长度上限（{0} 字符）",
                    "Missing valid text or exceeds max length ({0} chars)",
                    DisplayKitPolicy.MaxTextLength),
                    new { code = "invalid_display_text", max_length = DisplayKitPolicy.MaxTextLength },
                    code: "invalid_display_text"));
            sanitizedText = cleanText;

            if (!DisplayKitPolicy.TryNormalizeDuration(req.duration, out duration))
                return (400, Json(false, Localization.F(
                    "无效 duration（需为非负有限秒数，上限 {0}）",
                    "Invalid duration (must be a non-negative finite number of seconds, max {0})",
                    DisplayKitPolicy.MaxDurationSeconds), code: Localization.CodeInvalidArgument));

            if (!DisplayKitPolicy.TryNormalizeStyle(
                    req.anchor,
                    req.font,
                    req.font_style,
                    req.font_size,
                    req.color,
                    req.background_color,
                    req.border_color,
                    req.border_width,
                    req.border_radius,
                    req.padding,
                    req.max_width_percent,
                    req.opacity,
                    req.offset_x,
                    req.offset_y,
                    req.sort_order,
                    out DisplayNormalizedStyle normalizedStyle,
                    out string errField))
            {
                return (400, Json(false, Localization.F(
                    "无效的 DisplayKit 样式参数: {0}",
                    "Invalid DisplayKit style parameter: {0}", errField),
                    new { code = "invalid_display_style", field = errField },
                    code: "invalid_display_style"));
            }
            style = normalizedStyle;
        }
        else if (action == "update")
        {
            bool anyChange = false;
            if (req.text != null)
            {
                if (!DisplayKitPolicy.TrySanitizeText(req.text, allowEmpty: false, out string cleanText))
                    return (400, Json(false, Localization.F(
                        "无效 text 或超出长度上限（{0} 字符）",
                        "Invalid text or exceeds max length ({0} chars)",
                        DisplayKitPolicy.MaxTextLength),
                        new { code = "invalid_display_text", max_length = DisplayKitPolicy.MaxTextLength },
                        code: "invalid_display_text"));
                sanitizedText = cleanText;
                anyChange = true;
            }

            if (!string.IsNullOrWhiteSpace(req.color))
            {
                if (!DisplayKitPolicy.TryParseDisplayColor(req.color, allowTransparent: false, out _, out float tr, out float tg, out float tb, out float ta))
                    return (400, Json(false, Localization.F("无效颜色: {0}", "Invalid color: {0}", req.color),
                        new { code = "invalid_color" }, code: "invalid_color"));
                updateTextColor = new Color(tr, tg, tb, ta);
                anyChange = true;
            }

            if (!string.IsNullOrWhiteSpace(req.background_color))
            {
                if (!DisplayKitPolicy.TryParseDisplayColor(req.background_color, allowTransparent: true, out bool transparent, out float br, out float bg, out float bb, out float ba))
                    return (400, Json(false, Localization.F("无效背景色: {0}", "Invalid background color: {0}", req.background_color),
                        new { code = "invalid_color" }, code: "invalid_color"));
                updateBackground = true;
                updateBackgroundColor = transparent ? (Color?)null : new Color(br, bg, bb, ba);
                anyChange = true;
            }

            if (req.opacity.HasValue)
            {
                float op = req.opacity.Value;
                if (float.IsNaN(op) || float.IsInfinity(op))
                    return (400, Json(false, Localization.T("无效 opacity", "Invalid opacity"),
                        new { code = "invalid_display_style", field = "opacity" }, code: "invalid_display_style"));
                updateOpacity = Math.Max(DisplayKitPolicy.MinOpacity, Math.Min(DisplayKitPolicy.MaxOpacity, op));
                anyChange = true;
            }

            if (req.font_size.HasValue)
            {
                if (!DisplayKitPolicy.TryClampFontSize(req.font_size.Value, out float fs))
                    return (400, Json(false, Localization.T("无效 font_size", "Invalid font_size"),
                        new { code = "invalid_display_style", field = "font_size" }, code: "invalid_display_style"));
                updateFontSize = fs;
                anyChange = true;
            }

            if (req.sort_order.HasValue)
            {
                updateSortOrder = DisplayKitPolicy.ClampSortOrder(req.sort_order.Value);
                anyChange = true;
            }

            if (req.visible.HasValue)
            {
                updateVisible = req.visible.Value;
                anyChange = true;
            }

            if (req.duration.HasValue)
            {
                if (!DisplayKitPolicy.TryNormalizeDuration(req.duration, out duration))
                    return (400, Json(false, Localization.F(
                        "无效 duration（需为非负有限秒数，上限 {0}）",
                        "Invalid duration (must be a non-negative finite number of seconds, max {0})",
                        DisplayKitPolicy.MaxDurationSeconds), code: Localization.CodeInvalidArgument));
                hasDuration = true;
                anyChange = true;
            }

            if (!anyChange)
                return (400, Json(false, Localization.T(
                    "action=update 至少需要提供 text / font_size / color / background_color / opacity / sort_order / visible / duration 之一",
                    "action=update requires at least one of text / font_size / color / background_color / opacity / sort_order / visible / duration"),
                    code: Localization.CodeInvalidArgument));
        }
        else if (action == "visibility")
        {
            if (!req.visible.HasValue)
                return (400, Json(false, Localization.T(
                    "action=visibility 需要布尔字段 visible",
                    "action=visibility requires boolean field visible"),
                    code: Localization.CodeInvalidArgument));
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            if (action == "list")
                return (200, Json(true, "ok", DisplayKitService.GetListStatus(actor)));

            if (action == "clear")
            {
                int cleared = DisplayKitService.ClearOwner(actor);
                return (200, Json(true, Localization.F(
                    "已清除 {0} 个托管 DisplayKit 画布",
                    "Cleared {0} managed DisplayKit canvas(es)", cleared),
                    new
                    {
                        cleared,
                        status = DisplayKitService.GetCompactStatus(),
                    }));
            }

            if (action == "remove")
            {
                if (!DisplayKitService.TryRemove(actor, key, out int removedId))
                    return (404, Json(false, Localization.F("未找到托管画布: {0}", "Managed canvas not found: {0}", key),
                        new { code = "display_not_found", key }, code: "display_not_found"));

                return (200, Json(true, Localization.F("已移除托管画布: {0}", "Removed managed canvas: {0}", key),
                    new
                    {
                        key,
                        canvas_id = removedId,
                        removed = true,
                    }));
            }

            if (action == "visibility")
            {
                if (!DisplayKitService.TrySetVisibility(actor, key, req.visible!.Value, out DisplayKitEntryInfo? visInfo))
                    return (404, Json(false, Localization.F("未找到托管画布: {0}", "Managed canvas not found: {0}", key),
                        new { code = "display_not_found", key }, code: "display_not_found"));

                return (200, Json(true, req.visible.Value
                    ? Localization.F("已显示画布: {0}", "Shown canvas: {0}", key)
                    : Localization.F("已隐藏画布: {0}", "Hidden canvas: {0}", key),
                    visInfo!));
            }

            if (action == "update")
            {
                if (!DisplayKitService.TryUpdate(
                        actor,
                        key,
                        sanitizedText,
                        updateFontSize,
                        updateTextColor,
                        updateBackground,
                        updateBackgroundColor,
                        updateOpacity,
                        updateSortOrder,
                        updateVisible,
                        hasDuration ? duration : (float?)null,
                        out DisplayKitEntryInfo? updInfo))
                {
                    return (404, Json(false, Localization.F("未找到托管画布: {0}", "Managed canvas not found: {0}", key),
                        new { code = "display_not_found", key }, code: "display_not_found"));
                }

                return (200, Json(true, Localization.F("已更新托管画布: {0}", "Updated managed canvas: {0}", key), updInfo!));
            }

            // action == "show"
            if (!DisplayKitService.IsAvailable)
                return (503, Json(false, Localization.T(
                    "DisplayKit 运行时尚未就绪（DisplayKitManager 不可用或服务器未处于活动状态）",
                    "DisplayKit runtime is not ready (DisplayKitManager unavailable or server inactive)"),
                    new { code = "display_kit_unavailable" }, code: "display_kit_unavailable"));

            Player? targetPlayer = null;
            if (!DisplayKitPolicy.IsGlobalTarget(req.target))
            {
                targetPlayer = Player.Get(req.target!) ?? FindPlayerWithoutIp(req.target!);
                if (targetPlayer == null)
                    return (404, Json(false, Localization.F("未找到玩家: {0}", "Player not found: {0}", req.target),
                        code: Localization.CodeNotFound));

                if (!DisplayKitService.IsSupportedTargetPlayer(targetPlayer))
                    return (409, Json(false, Localization.T(
                        "目标玩家不支持单播 DisplayKit 画布（仅支持真实已连接客户端，不支持 Host / NPC / 假人）",
                        "Target player does not support unicast DisplayKit canvases (requires a connected human client; Host / NPC / Dummy unsupported)"),
                        new { code = "display_unsupported_target" }, code: "display_unsupported_target"));
            }

            bool initialVisible = req.visible ?? true;
            if (!DisplayKitService.TryShow(
                    actor,
                    key,
                    sanitizedText!,
                    targetPlayer,
                    style!,
                    duration,
                    initialVisible,
                    req.persist_across_rounds,
                    out DisplayKitEntryInfo? shownInfo,
                    out bool replaced,
                    out bool limitReached,
                    out bool targetLost))
            {
                if (targetLost)
                    return (409, Json(false, Localization.T(
                        "目标玩家已断开连接或不可作为 DisplayKit 观察者",
                        "Target player disconnected or cannot observe DisplayKit canvases"),
                        new { code = "display_unsupported_target" }, code: "display_unsupported_target"));

                if (limitReached)
                    return (409, Json(false, Localization.F(
                        "托管 DisplayKit 画布数已达上限（{0}）",
                        "Managed DisplayKit canvas limit reached ({0})", DisplayKitPolicy.MaxManagedCanvases),
                        new { code = "display_limit_reached", max = DisplayKitPolicy.MaxManagedCanvases },
                        code: "display_limit_reached"));

                return (500, Json(false, Localization.T("创建 DisplayKit 画布失败", "Failed to create DisplayKit canvas"),
                    code: Localization.CodeInternalError));
            }

            return (200, Json(true, replaced
                ? Localization.F("已替换托管画布: {0}", "Replaced managed canvas: {0}", key)
                : Localization.F("已创建托管画布: {0}", "Created managed canvas: {0}", key),
                new
                {
                    replaced,
                    entry = shownInfo,
                }));
        }, out var err);

        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }
#endif

    /// <summary>
    /// 跨版本读取 LCZ 净化计时：15.0（LabAPI 1.2）改名为 <c>ElapsedTime (float)</c>，
    /// 14.x（LabAPI 1.1）为 <c>ServerTime (double)</c>；对外 JSON 保持 <c>server_time</c> 字段兼容。
    /// </summary>
    private static double ReadDecontaminationTime()
    {
        if (ReflectionLookup.TryGetValue(DecontaminationTimeMember.Value, null, out object? raw) &&
            ScpSl15Compat.TryConvertFiniteDouble(raw, out double value))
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


    // ------------------------------------------------------------------
    // /control/dummies —— spawn | list | remove（硬上限 MaxDummies；缺 DummyUtils → 501）
    // ------------------------------------------------------------------
    private static (int, string) DummiesAction(string body)
    {
        var req = Parse<DummiesRequest>(body);
        if (req == null || !FeatureInputRules.IsDummyAction(req.action, out string action))
            return (400, Json(false, Localization.T("缺少或未知 action（支持 spawn/list/remove）",
                    "Missing or unknown action (supported: spawn/list/remove)"),
                new { code = "invalid_action", valid = FeatureInputRules.DummyActions },
                code: "invalid_action"));

        // 旧游戏版本可能没有 DummyUtils：先按类型名探测，避免 JIT 到引用缺失类型的方法时抛 TypeLoadException
        if (ReflectionLookup.FindType("NetworkManagerUtils.Dummies.DummyUtils") == null)
        {
            return (501, Json(false, Localization.T("当前游戏版本不提供假人 API（DummyUtils 不存在）",
                    "This game version does not provide the dummy API (DummyUtils is missing)"), new
            {
                code = "feature_unavailable",
                feature = "dummies",
            }));
        }

        RoleTypeId? spawnRole = null;
        if (action == "spawn" && !string.IsNullOrWhiteSpace(req.role))
        {
            if (!Enum.TryParse(req.role.Trim(), true, out RoleTypeId roleId) ||
                !Enum.IsDefined(typeof(RoleTypeId), roleId))
            {
                return (400, Json(false, Localization.F("无效角色名: {0}", "Invalid role name: {0}", req.role),
                    new { code = "invalid_role" }, code: "invalid_role"));
            }
            spawnRole = roleId;
        }

        if (action == "remove" && string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.T("remove 需要 target（假人 PlayerId / 昵称，或 all）",
                    "remove requires target (dummy PlayerId / nickname, or all)"),
                    new { code = "missing_target" }, code: "missing_target"));

        string nickname = FeatureInputRules.NormalizeDummyNickname(req.nickname);
        string target = (req.target ?? "").Trim();

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            switch (action)
            {
                case "list":
                    return (200, Json(true, "ok", DescribeDummies()));

                case "spawn":
                {
                    int count = Player.DummyList.Count();
                    if (count >= FeatureInputRules.MaxDummies)
                    {
                        return (409, Json(false, Localization.F("假人数量已达上限 {0}",
                            "Dummy limit reached ({0})", FeatureInputRules.MaxDummies), new
                        {
                            code = "dummy_limit",
                            max = FeatureInputRules.MaxDummies,
                            count,
                            dummies = DescribeDummies(),
                        }));
                    }

                    ReferenceHub? hub;
                    try { hub = SpawnDummySafe(nickname); }
                    catch (TypeLoadException ex)
                    {
                        return (501, Json(false, Localization.F("当前游戏版本不提供假人 API: {0}",
                            "This game version does not provide the dummy API: {0}", ex.Message), new
                        {
                            code = "feature_unavailable",
                            feature = "dummies",
                        }));
                    }
                    catch (MissingMethodException ex)
                    {
                        return (501, Json(false, Localization.F("当前游戏版本不提供假人 API: {0}",
                            "This game version does not provide the dummy API: {0}", ex.Message), new
                        {
                            code = "feature_unavailable",
                            feature = "dummies",
                        }));
                    }

                    if (hub == null)
                        return (500, Json(false, Localization.T("假人生成失败（SpawnDummy 返回 null）",
                        "Dummy spawn failed (SpawnDummy returned null)"), new { code = "spawn_failed" },
                        code: "spawn_failed"));

                    var player = Player.Get(hub);
                    if (player == null)
                        return (500, Json(false, Localization.T("假人已生成但无法包装为 Player",
                        "Dummy was spawned but could not be wrapped as a Player"),
                        new { code = "spawn_failed" }, code: "spawn_failed"));

                    if (spawnRole.HasValue)
                        player.SetRole(spawnRole.Value);

                    return (200, Json(true, Localization.F("已生成假人 {0}", "Spawned dummy {0}", player.Nickname), new
                    {
                        dummy = DescribeDummy(player),
                        count = Player.DummyList.Count(),
                        max = FeatureInputRules.MaxDummies,
                    }));
                }

                case "remove":
                {
                    if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        int before = Player.DummyList.Count();
                        try { DestroyAllDummiesSafe(); }
                        catch (TypeLoadException ex)
                        {
                            return (501, Json(false, Localization.F("当前游戏版本不提供假人 API: {0}",
                            "This game version does not provide the dummy API: {0}", ex.Message), new
                            {
                                code = "feature_unavailable",
                                feature = "dummies",
                            }));
                        }
                        catch (MissingMethodException ex)
                        {
                            return (501, Json(false, Localization.F("当前游戏版本不提供假人 API: {0}",
                            "This game version does not provide the dummy API: {0}", ex.Message), new
                            {
                                code = "feature_unavailable",
                                feature = "dummies",
                            }));
                        }
                        return (200, Json(true, Localization.F("已清除全部假人（{0}）",
                            "Removed all dummies ({0})", before), new
                        {
                            removed = before,
                            count = Player.DummyList.Count(),
                            max = FeatureInputRules.MaxDummies,
                        }));
                    }

                    var dummy = FindDummy(target);
                    if (dummy == null)
                        return (404, Json(false, Localization.F("找不到假人: {0}", "Dummy not found: {0}", target),
                        new { code = "dummy_not_found" }, code: "dummy_not_found"));

                    var snapshot = DescribeDummy(dummy);
                    string goneName = dummy.Nickname;
                    try
                    {
                        if (dummy.GameObject != null)
                            NetworkServer.Destroy(dummy.GameObject);
                    }
                    catch (Exception ex)
                    {
                        return (500, Json(false, Localization.F("销毁假人失败: {0}", "Failed to destroy dummy: {0}", ex.Message),
                        new { code = "destroy_failed" }, code: "destroy_failed"));
                    }

                    return (200, Json(true, Localization.F("已移除假人 {0}", "Removed dummy {0}", goneName), new
                    {
                        removed = snapshot,
                        count = Player.DummyList.Count(),
                        max = FeatureInputRules.MaxDummies,
                    }));
                }

                default:
                    return (400, Json(false, Localization.F("未知 action: {0}", "Unknown action: {0}", action),
                        code: Localization.CodeInvalidArgument));
            }
        }, out var err);
        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    /// <summary>隔离对 DummyUtils 的引用：禁止内联，仅在确认类型存在后调用，避免整段方法 JIT 时 TypeLoadException。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static ReferenceHub? SpawnDummySafe(string nickname) => DummyUtils.SpawnDummy(nickname);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void DestroyAllDummiesSafe() => DummyUtils.DestroyAllDummies();

    private static Player? FindDummy(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var list = Player.DummyList.ToList();
        return PlayerLookup.Find(target, list,
                   p => p.PlayerId, p => p.UserId, _ => null, p => p.Nickname, allowIp: false)
               ?? list.FirstOrDefault(p => string.Equals(p.Nickname, target, StringComparison.OrdinalIgnoreCase));
    }

    private static object DescribeDummy(Player p) => new
    {
        nickname = p.Nickname,
        player_id = p.PlayerId,
        userid = p.UserId,
        role = p.Role.ToString(),
        is_dummy = true,
    };

    private static object DescribeDummies()
    {
        var items = Player.DummyList.Select(DescribeDummy).ToList();
        return new
        {
            count = items.Count,
            max = FeatureInputRules.MaxDummies,
            dummies = items,
        };
    }

    // ------------------------------------------------------------------
    // /control/player/data 扩展字段（不含 IP）
    // ------------------------------------------------------------------
    private static Dictionary<string, object?> PlayerDataExtras(
        Player p,
        ChaosCarStateSnapshot? chaosCar = null,
        string? zoneOverride = null,
        string? roomSublevel = null)
    {
        var extras = new Dictionary<string, object?>
        {
            ["max_health"] = SafeValue<object>(() => p.MaxHealth),
            ["artificial_health"] = SafeValue<object>(() => p.ArtificialHealth),
            ["max_artificial_health"] = SafeValue<object>(() => p.MaxArtificialHealth),
            ["hume_shield"] = SafeValue<object>(() => p.HumeShield),
            ["max_hume_shield"] = SafeValue<object>(() => p.MaxHumeShield),
            ["stamina"] = SafeValue<object>(() => p.StaminaRemaining),
            ["items"] = SafeList(() => p.Items.Where(x => x != null)
                .Select(DescribeItemEntry).ToList()),
            ["ammo"] = SafeValue<object>(() => p.Ammo.Where(kv => kv.Value > 0)
                .ToDictionary(kv => kv.Key.ToString(), kv => (int)kv.Value)),
            ["group"] = SafeValue<object>(() => p.GroupName),
            ["godmode"] = SafeValue<object>(() => p.IsGodModeEnabled),
            ["noclip"] = SafeValue<object>(() => p.IsNoclipEnabled),
            ["bypass"] = SafeValue<object>(() => p.IsBypassEnabled),
            ["overwatch"] = SafeValue<object>(() => p.IsOverwatchEnabled),
            ["spectating"] = SafeValue<object>(() =>
            {
                var s = p.CurrentlySpectating;
                return s == null ? null! : new { nickname = s.Nickname, userid = s.UserId, player_id = s.PlayerId };
            }),
            ["zone"] = !string.IsNullOrEmpty(zoneOverride)
                ? zoneOverride
                : SafeValue<object>(() => p.Zone.ToString()),
            ["is_speaking"] = SafeValue<object>(() => p.IsSpeaking),
            ["is_muted"] = SafeValue<object>(() => p.IsMuted),
            ["is_intercom_muted"] = SafeValue<object>(() => p.IsIntercomMuted),
            ["voice_channel"] = SafeValue<object>(() => p.VoiceChannel.ToString()),
            ["is_dummy"] = SafeValue<object>(() => p.IsDummy),
        };
#if SCPSL15
        extras["is_global_intercom_enabled"] = SafeValue<object>(() => p.IsGlobalIntercomEnabled);
        extras["noclip_active"] = SafeValue<object>(() => p.IsNoclipActive);
        string? lastRole = SafeValue(() => p.LastRole?.ToString());
        if (!string.IsNullOrEmpty(lastRole))
            extras["last_role"] = lastRole;
        if (!string.IsNullOrEmpty(roomSublevel))
            extras["room_sublevel"] = roomSublevel;
#else
        _ = roomSublevel;
#endif

        bool? onLandline = LandlineCallProbe.TryIsOnLandline(p.ReferenceHub);
        if (onLandline.HasValue)
            extras["on_landline"] = onLandline.Value;

        var scp953 = ScpSl15EntityBridge.TryGetScp953State(p);
        if (scp953 != null)
            extras["scp953"] = scp953;

        if (chaosCar != null)
            extras["chaos_car"] = chaosCar;

        return extras;
    }

    // ------------------------------------------------------------------
    // 节日效果门控：/control/player/effects 开启 IHolidayEffect（如 MarshmallowEffect）前检查
    // ------------------------------------------------------------------
    private static void EnsureEffectAvailable(CustomPlayerEffects.StatusEffectBase effect, byte intensity)
    {
        if (intensity == 0) return; // 关闭效果永远允许
        var gate = HolidayRuntime.CheckEffect(effect);
        if (!gate.Available)
            throw new HolidayGateException(gate);
    }

    private static T? SafeValue<T>(Func<T?> f) where T : class
    {
        try { return f(); }
        catch { return null; }
    }

    private static List<object> SafeList(Func<List<object>> f)
    {
        try { return f() ?? new List<object>(); }
        catch { return new List<object>(); }
    }
}
