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
using SLDataAPI.Modules;
using SLDataAPI.Services;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;

namespace SLDataAPI.Control;

/// <summary>
/// 新增控制端点：物品栏、糖果（节日门控）、玩家数据扩展字段与假人管理。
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
            return (400, Json(false, Localization.B(107), code: Localization.CodeInvalidArgument));
        if (!FeatureInputRules.IsInventoryAction(req.action, out string action))
            return (400, Json(false, Localization.BF(108, req.action), code: Localization.CodeInvalidArgument));

        ItemType itemType = ItemType.None;
        int amount = 1;
        if (action is "add" or "remove")
        {
            if (!TryParseItemType(req.item, out itemType))
                return ErrCode(400, Localization.BF(109, req.item), "invalid_item");
            if (IsAmmoType(itemType))
                return ErrCode(400, Localization.B(110),
                    "ammo_not_supported");
            int max = action == "add" ? FeatureInputRules.MaxItemAdd : FeatureInputRules.MaxItemRemove;
            if (!FeatureInputRules.TryValidateAmount(req.amount, max, out amount))
                return ErrCode(400, Localization.BF(111, max),
                    "amount_exceeds_limit", "max", max);
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            var p = FindPlayer(req.target) ?? throw new InvalidOperationException(
                Localization.BF(112, req.target));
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
                            ? Localization.B(113)
                            : Localization.B(114), new Dictionary<string, object?> { ["code"] = full ? "inventory_full" : "add_failed",
                ["inventory"] = DescribeInventory(p) }));
                    }
                    return (200, Json(true, Localization.BF(115, added.Count, amount, itemType), new Dictionary<string, object?> { ["requested"] = amount,
                ["added"] = added,
                ["inventory"] = DescribeInventory(p) }));
                }

                case "remove":
                {
                    int before = p.Items.Count(x => x != null && x.Type == itemType);
                    if (before > 0) p.RemoveItem(itemType, amount);
                    int after = p.Items.Count(x => x != null && x.Type == itemType);
                    return (200, Json(true, Localization.BF(116, before - after, itemType), new Dictionary<string, object?> { ["requested"] = amount,
                ["removed"] = before - after,
                ["inventory"] = DescribeInventory(p) }));
                }

                case "clear":
                {
                    int items = p.Items.Count();
                    int ammoKinds = p.Ammo.Count(kv => kv.Value > 0);
                    p.ClearInventory(clearAmmo: req.clear_ammo, clearItems: true);
                    return (200, Json(true, Localization.B(117), new Dictionary<string, object?> { ["cleared_items"] = items,
                ["cleared_ammo_types"] = req.clear_ammo ? ammoKinds : 0,
                ["inventory"] = DescribeInventory(p) }));
                }

                default:
                    return (400, Json(false, Localization.BF(118, action),
                        code: Localization.CodeInvalidArgument));
            }
        }, out var err);
        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    /// <summary>/control/player/data 用：不按 IP 匹配（PlayerId → UserId → 昵称精确 → LabAPI 模糊昵称）。</summary>
    private static Player? FindPlayerWithoutIp(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        string t = target!.Trim();
        return PlayerLookup.Find(t, Player.List,
                   p => p.PlayerId, p => p.UserId, _ => null, p => p.Nickname, allowIp: false)
               ?? Player.GetByNickname(t, requireFullMatch: true)
               ?? Player.GetByNickname(t);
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
        new Dictionary<string, object?> { ["type"] = item.Type.ToString(),
                ["serial"] = item.Serial,
                ["flags"] = GameEntityLogic.SplitFlagsNames(item.TierFlags.ToString()),
                ["rarity"] = item.Rarity.ToString() };

    private static object DescribeInventory(Player p)
    {
        var items = SafeList(() => p.Items.Where(x => x != null)
            .Select(DescribeItemEntry).ToList());
        var ammo = SafeValue(() => p.Ammo.Where(kv => kv.Value > 0)
            .ToDictionary(kv => kv.Key.ToString(), kv => (int)kv.Value));
        return new Dictionary<string, object?> { ["nickname"] = p.Nickname,
                ["player_id"] = p.PlayerId,
                ["count"] = items.Count,
                ["capacity"] = 8,
                ["items"] = items,
                ["ammo"] = ammo };
    }

    // ------------------------------------------------------------------
    // /control/player/candy —— 给 SCP-330 糖果（指定 / 随机），节日糖果运行时门控
    // ------------------------------------------------------------------
    private static (int, string) PlayerCandyAction(string body)
    {
        var req = Parse<CandyRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.B(107), code: Localization.CodeInvalidArgument));
        if (!FeatureInputRules.TryValidateAmount(req.amount, FeatureInputRules.MaxCandyGive, out int amount))
            return ErrCode(400, Localization.BF(111, FeatureInputRules.MaxCandyGive),
                "amount_exceeds_limit", "max", FeatureInputRules.MaxCandyGive);

        string candyName = (req.candy ?? "").Trim();
        bool random = candyName.Length == 0 || candyName.Equals("random", StringComparison.OrdinalIgnoreCase);
        CandyKindID kind = CandyKindID.None;
        if (!random && (!Enum.TryParse(candyName, true, out kind) || kind == CandyKindID.None ||
                        !Enum.IsDefined(typeof(CandyKindID), kind)))
        {
            return (400, Json(false, Localization.BF(119, req.candy), new Dictionary<string, object?> { ["code"] = "invalid_candy",
                ["valid"] = Enum.GetNames(typeof(CandyKindID)).Where(n => n != "None").ToArray() }));
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            var p = FindPlayer(req.target) ?? throw new InvalidOperationException(
                Localization.BF(112, req.target));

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

            var result = new Dictionary<string, object?> { ["requested"] = amount,
                ["given"] = given,
                ["bag"] = SafeList(() => Scp330Bag.TryGetBag(p.ReferenceHub, out var bag) && bag != null
                    ? bag.Candies.Select(c => (object)c.ToString()).ToList()
                    : new List<object>()),
                ["candy_pool"] = HolidayRuntime.CandyPool(),
                ["active_holiday"] = HolidayFeatures.ActiveHoliday() };
            if (given.Count == 0)
                return (409, Json(false, Localization.B(120), new Dictionary<string, object?> { ["code"] = "candy_bag_full",
                ["bag"] = result["bag"],
                ["candy_pool"] = result["candy_pool"],
                ["active_holiday"] = result["active_holiday"] }));
            return (200, Json(true, Localization.BF(121, given.Count, amount), result));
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

    /// <summary>读取 SCP:SL 15.0 CASSIE 播报队列只读快照（主线程调用）。</summary>
    public static CassieStatusSnapshot ReadCassieStatusPublic() => ReadCassieStatus();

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

        return FacilityLogic.BuildCassieStatus(speaking, curSummary, queuedList);
    }

    // ------------------------------------------------------------------
    // /control/admin/outline —— SCP:SL 15.0 玩家描边高亮控制（list | add | remove | clear）
    // ------------------------------------------------------------------
    private static (int, string) PlayerOutlineAction(string body)
    {
        var req = Parse<OutlineRequest>(body);
        if (req == null || string.IsNullOrWhiteSpace(req.target))
            return (400, Json(false, Localization.B(107), code: Localization.CodeInvalidArgument));
        if (!FacilityLogic.TryNormalizeOutlineAction(req.action, out string action))
            return (400, Json(false, Localization.BF(122, req.action), code: Localization.CodeInvalidArgument));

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
                return ErrCode(400, Localization.BF(123, req.color), "invalid_color");

            if (!FacilityLogic.TryNormalizeOutlineParams(
                    req.thickness, req.stencil_shrink, req.priority,
                    out thickness, out shrink, out priority))
                return (400, Json(false, Localization.B(124), code: Localization.CodeInvalidArgument));

            if (!FacilityLogic.TryNormalizeOutlineVisibility(req.visibility, out visibility))
                return ErrCode(400, Localization.BF(125, req.visibility), "invalid_visibility");

            if (visibility == "team")
            {
                if (string.IsNullOrWhiteSpace(req.visible_team) ||
                    !Enum.TryParse(req.visible_team!.Trim(), true, out visibleTeam) ||
                    !Enum.IsDefined(typeof(Team), visibleTeam))
                {
                    return ErrCode(400, Localization.BF(126, req.visible_team ?? ""), "invalid_team");
                }

                if (req.excluded_roles != null && req.excluded_roles.Count > 0)
                {
                    if (!TryParseOutlineRoleList(req.excluded_roles, "excluded_roles", out excludedRoles, out var exErr))
                        return exErr;
                }
            }
            else if (visibility == "roles")
            {
                if (req.visible_roles == null || req.visible_roles.Count == 0)
                    return ErrCode(400, Localization.B(127), "invalid_role");

                if (!TryParseOutlineRoleList(req.visible_roles, "visible_roles", out visibleRoles, out var vrErr))
                    return vrErr;
            }
            else if (visibility == "viewers")
            {
                if (req.viewers == null || req.viewers.Count == 0)
                    return ErrCode(400, Localization.B(128), "invalid_viewers");

                foreach (string rawViewer in req.viewers)
                {
                    if (!string.IsNullOrWhiteSpace(rawViewer))
                        viewerQueries.Add(rawViewer.Trim());
                }

                if (viewerQueries.Count == 0)
                    return ErrCode(400, Localization.B(128), "invalid_viewers");

                if (viewerQueries.Count > FacilityLogic.MaxOutlineViewers)
                    return ErrCode(400, Localization.BF(129, FacilityLogic.MaxOutlineViewers),
                        "too_many_viewers", "max", FacilityLogic.MaxOutlineViewers);
            }
        }
        else if (action == "remove")
        {
            if (!req.outline_id.HasValue || req.outline_id.Value < 0)
                return (400, Json(false, Localization.B(130), code: Localization.CodeInvalidArgument));
        }

        var (status, json) = MainThreadExecutor.RunOnMainThread(() =>
        {
            var p = Player.Get(req.target) ?? FindPlayerWithoutIp(req.target);
            if (p == null)
                return (404, Json(false, Localization.BF(131, req.target),
                    code: Localization.CodeNotFound));

            var fpcRole = p.ReferenceHub?.roleManager?.CurrentRole as PlayerRoles.FirstPersonControl.IFpcRole;
            var ctrl = fpcRole?.FpcModule?.CharacterModelInstance?.OutlineController;
            if (ctrl == null)
                return ErrCode(409, Localization.B(132),
                    "outline_unsupported_role", "role", p.Role.ToString());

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
                    return (200, Json(true, "ok", new Dictionary<string, object?> { ["nickname"] = p.Nickname ?? "",
                ["userid"] = p.UserId ?? "",
                ["player_id"] = p.PlayerId,
                ["count"] = items.Count,
                ["max"] = FacilityLogic.MaxOutlinesPerPlayer,
                ["outlines"] = items }));
                }

                case "add":
                {
                    var activePriorities = new List<int>();
                    foreach (var oe in ctrl.AllAvailableOutlines)
                    {
                        if (oe != null)
                            activePriorities.Add(oe.Priority);
                    }

                    if (activePriorities.Count >= FacilityLogic.MaxOutlinesPerPlayer)
                        return ErrCode(409, Localization.BF(133, FacilityLogic.MaxOutlinesPerPlayer),
                            "outline_limit_reached", "max", FacilityLogic.MaxOutlinesPerPlayer);

                    if (FacilityLogic.HasOutlinePriorityConflict(activePriorities, priority))
                        return ErrCode(409, Localization.BF(134, priority),
                            "outline_priority_conflict", "priority", priority);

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
                                return ErrCode(404, Localization.BF(135, vq), "viewer_not_found", "viewer", vq);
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
                        return (409, Json(false, Localization.B(136),
                            code: Localization.CodeConflict));

                    return (200, Json(true, Localization.B(137), DescribeOutlineEffect(effect)));
                }

                case "remove":
                {
                    int oid = req.outline_id!.Value;
                    if (!p.TryRemoveOutline(oid))
                        return ErrCode(404, Localization.BF(138, oid),
                            "outline_not_found", "outline_id", oid);

                    return Ok(new Dictionary<string, object?>
                    {
                        ["outline_id"] = oid,
                        ["removed"] = true,
                    }, Localization.B(139));
                }

                case "clear":
                {
                    p.RemoveAllOutlines();
                    return Ok(new Dictionary<string, object?>
                    {
                        ["cleared"] = true,
                    }, Localization.B(140));
                }

                default:
                    return (400, Json(false, Localization.B(141), code: Localization.CodeInvalidArgument));
            }
        }, out var err);

        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    private static bool TryParseOutlineRoleList(
        List<string> rawRoles,
        string fieldName,
        out RoleTypeId[] parsed,
        out (int, string) error)
    {
        parsed = Array.Empty<RoleTypeId>();
        error = default;

        if (rawRoles.Count > FacilityLogic.MaxOutlineRoleList)
        {
            error = ErrCode(400, Localization.BF(142, fieldName, FacilityLogic.MaxOutlineRoleList),
                "too_many_roles", "max", FacilityLogic.MaxOutlineRoleList);
            return false;
        }

        var result = new List<RoleTypeId>();
        var seen = new HashSet<RoleTypeId>();
        foreach (string rawRole in rawRoles)
        {
            if (string.IsNullOrWhiteSpace(rawRole) ||
                !Enum.TryParse(rawRole.Trim(), true, out RoleTypeId roleId) ||
                !Enum.IsDefined(typeof(RoleTypeId), roleId))
            {
                error = ErrCode(400, Localization.BF(143, fieldName, rawRole ?? ""), "invalid_role");
                return false;
            }
            if (seen.Add(roleId))
                result.Add(roleId);
        }

        parsed = result.ToArray();
        return true;
    }

    private static Dictionary<string, object?> DescribeOutlineEffect(Effects.Outlines.OutlineEffect oe)
    {
        var c = oe.OutlineColor;
        var dict = new Dictionary<string, object?>
        {
            ["outline_id"] = oe.OutlineId,
            ["priority"] = oe.Priority,
            ["color"] = FacilityLogic.FormatColorHex(c.r, c.g, c.b, c.a),
            ["thickness"] = Math.Round(oe.OutlineThickness, 2),
            ["stencil_shrink"] = Math.Round(oe.StencilShrink, 3),
            ["see_through_walls"] = oe.SeeThroughWalls,
            ["fill"] = oe.Fill,
            ["visibility"] = FacilityLogic.ClassifyOutlineVisibilityType(oe.GetType().Name),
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
        var mod = SLDataApiModuleHost.DisplayKit;
        if (mod == null)
            return SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.DisplayKit", "/control/admin/display");
        return mod.TryHandleControl("/control/admin/display", body, actor, null, false, out var res)
            ? res
            : SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.DisplayKit", "/control/admin/display");
    }

    // ------------------------------------------------------------------
    // /control/dummies —— spawn | list | remove（硬上限 MaxDummies；缺 DummyUtils → 501）
    // ------------------------------------------------------------------
    private static (int, string) DummiesAction(string body)
    {
        var req = Parse<DummiesRequest>(body);
        if (req == null || !FeatureInputRules.IsDummyAction(req.action, out string action))
            return ErrCode(400, Localization.B(144),
                "invalid_action", "valid", FeatureInputRules.DummyActions);

        // 旧游戏版本可能没有 DummyUtils：先按类型名探测，避免 JIT 到引用缺失类型的方法时抛 TypeLoadException
        if (ReflectionLookup.FindType("NetworkManagerUtils.Dummies.DummyUtils") == null)
        {
            return ErrCode(501, Localization.B(145),
                "feature_unavailable", "feature", "dummies", setTopLevelCode: false);
        }

        RoleTypeId? spawnRole = null;
        if (action == "spawn" && !string.IsNullOrWhiteSpace(req.role))
        {
            if (!Enum.TryParse(req.role.Trim(), true, out RoleTypeId roleId) ||
                !Enum.IsDefined(typeof(RoleTypeId), roleId))
            {
                return ErrCode(400, Localization.BF(146, req.role), "invalid_role");
            }
            spawnRole = roleId;
        }

        if (action == "remove" && string.IsNullOrWhiteSpace(req.target))
            return ErrCode(400, Localization.B(147), "missing_target");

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
                        return (409, Json(false, Localization.BF(148, FeatureInputRules.MaxDummies), new Dictionary<string, object?> { ["code"] = "dummy_limit",
                ["max"] = FeatureInputRules.MaxDummies,
                ["count"] = count,
                ["dummies"] = DescribeDummies() }));
                    }

                    ReferenceHub? hub;
                    try { hub = SpawnDummySafe(nickname); }
                    catch (Exception ex) when (ex is TypeLoadException or MissingMethodException)
                    {
                        return DummyApiUnavailable(ex);
                    }

                    if (hub == null)
                        return ErrCode(500, Localization.B(149), "spawn_failed");

                    var player = Player.Get(hub);
                    if (player == null)
                        return ErrCode(500, Localization.B(150), "spawn_failed");

                    if (spawnRole.HasValue)
                        player.SetRole(spawnRole.Value);

                    return (200, Json(true, Localization.BF(151, player.Nickname), new Dictionary<string, object?> { ["dummy"] = DescribeDummy(player),
                ["count"] = Player.DummyList.Count(),
                ["max"] = FeatureInputRules.MaxDummies }));
                }

                case "remove":
                {
                    if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        int before = Player.DummyList.Count();
                        try { DestroyAllDummiesSafe(); }
                        catch (Exception ex) when (ex is TypeLoadException or MissingMethodException)
                        {
                            return DummyApiUnavailable(ex);
                        }
                        return (200, Json(true, Localization.BF(152, before), new Dictionary<string, object?> { ["removed"] = before,
                ["count"] = Player.DummyList.Count(),
                ["max"] = FeatureInputRules.MaxDummies }));
                    }

                    var dummy = FindDummy(target);
                    if (dummy == null)
                        return ErrCode(404, Localization.BF(153, target), "dummy_not_found");

                    var snapshot = DescribeDummy(dummy);
                    string goneName = dummy.Nickname;
                    try
                    {
                        if (dummy.GameObject != null)
                            NetworkServer.Destroy(dummy.GameObject);
                    }
                    catch (Exception ex)
                    {
                        return ErrCode(500, Localization.BF(154, ex.Message), "destroy_failed");
                    }

                    return (200, Json(true, Localization.BF(155, goneName), new Dictionary<string, object?> { ["removed"] = snapshot,
                ["count"] = Player.DummyList.Count(),
                ["max"] = FeatureInputRules.MaxDummies }));
                }

                default:
                    return (400, Json(false, Localization.BF(118, action),
                        code: Localization.CodeInvalidArgument));
            }
        }, out var err);
        return err != null ? (400, Json(false, err.Message)) : (status, json);
    }

    private static (int, string) DummyApiUnavailable(Exception ex) =>
        ErrCode(501, Localization.BF(156, ex.Message),
            "feature_unavailable", "feature", "dummies", setTopLevelCode: false);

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

    private static object DescribeDummy(Player p) => new Dictionary<string, object?> { ["nickname"] = p.Nickname,
                ["player_id"] = p.PlayerId,
                ["userid"] = p.UserId,
                ["role"] = p.Role.ToString(),
                ["is_dummy"] = true };

    private static object DescribeDummies()
    {
        var items = Player.DummyList.Select(DescribeDummy).ToList();
        return new Dictionary<string, object?> { ["count"] = items.Count,
                ["max"] = FeatureInputRules.MaxDummies,
                ["dummies"] = items };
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
                return s == null ? null! : new Dictionary<string, object?> { ["nickname"] = s.Nickname, ["userid"] = s.UserId, ["player_id"] = s.PlayerId };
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
        extras["is_global_intercom_enabled"] = SafeValue<object>(() => p.IsGlobalIntercomEnabled);
        extras["noclip_active"] = SafeValue<object>(() => p.IsNoclipActive);
        string? lastRole = SafeValue(() => p.LastRole?.ToString());
        if (!string.IsNullOrEmpty(lastRole))
            extras["last_role"] = lastRole;
        if (!string.IsNullOrEmpty(roomSublevel))
            extras["room_sublevel"] = roomSublevel;

        bool? onLandline = LandlineCallProbe.TryIsOnLandline(p.ReferenceHub);
        if (onLandline.HasValue)
            extras["on_landline"] = onLandline.Value;

        var scp953 = DataCollector.TryGetScp953State(p);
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
