// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Linq;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Arguments.WarheadEvents;
#if SCPSL15
using LabApi.Events.Arguments.Scp079Events;
using LabApi.Events.Arguments.Scp096Events;
using LabApi.Events.Arguments.Scp106Events;
#endif
using Newtonsoft.Json.Linq;
using SLDataAPI.Control;
using Player = LabApi.Features.Wrappers.Player;

namespace SLDataAPI.Services;

/// <summary>
/// WS 事件流扩展：封禁 / 踢出 / 重生波次 / 去污 / 核弹 / 发电机 / SCP 收容播报 / 逃脱 / 角色变化 / 举报。
/// 只接低频事件（不接移动、开火、语音等高频事件）。每个处理器都吞掉异常：推送失败只丢事件，不影响游戏流程。
/// 事件数据不含 IP。
/// </summary>
public static class WsEventBridge
{
    private static bool _registered;
#if SCPSL15
    private static bool _cassieClearedRegistered;
#endif

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        LabApi.Events.Handlers.PlayerEvents.Banned += OnBanned;
        LabApi.Events.Handlers.PlayerEvents.Kicked += OnKicked;
        LabApi.Events.Handlers.PlayerEvents.Escaped += OnEscaped;
        LabApi.Events.Handlers.PlayerEvents.ChangedRole += OnChangedRole;
        LabApi.Events.Handlers.PlayerEvents.ReportedPlayer += OnReportedPlayer;
        LabApi.Events.Handlers.PlayerEvents.ReportedCheater += OnReportedCheater;
        LabApi.Events.Handlers.ServerEvents.WaveRespawned += OnWaveRespawned;
        LabApi.Events.Handlers.ServerEvents.LczDecontaminationStarted += OnDecontaminationStarted;
        LabApi.Events.Handlers.ServerEvents.GeneratorActivated += OnGeneratorActivated;
        LabApi.Events.Handlers.ServerEvents.CassieQueuedScpTermination += OnScpTermination;
        LabApi.Events.Handlers.WarheadEvents.Started += OnWarheadStarted;
        LabApi.Events.Handlers.WarheadEvents.Stopped += OnWarheadStopped;
        LabApi.Events.Handlers.WarheadEvents.Detonated += OnWarheadDetonated;
#if SCPSL15
        // 15.0 / LabAPI 1.2 beta 新增低频事件逐项隔离订阅：单个测试版事件签名变更不会阻断插件启用
        SafeSubscribe("PlayerEvents.Leaving", () => LabApi.Events.Handlers.PlayerEvents.Leaving += OnPlayerLeaving);
        SafeSubscribe("ServerEvents.CassieQueuedAnnouncement", () => LabApi.Events.Handlers.ServerEvents.CassieQueuedAnnouncement += OnCassieQueued);
        SafeSubscribe("ServerEvents.CassiePlayedAnnouncement", () => LabApi.Events.Handlers.ServerEvents.CassiePlayedAnnouncement += OnCassiePlayed);
        SafeSubscribe("ServerEvents.CassieFinishedAnnouncement", () => LabApi.Events.Handlers.ServerEvents.CassieFinishedAnnouncement += OnCassieFinished);
        SafeSubscribe("ServerEvents.CassieCancelledAnnouncement", () => LabApi.Events.Handlers.ServerEvents.CassieCancelledAnnouncement += OnCassieCancelled);
        if (LabApi.Events.Handlers.ServerEvents.CassieClearedQueue != null)
        {
            SafeSubscribe("ServerEvents.CassieClearedQueue", () =>
            {
                LabApi.Events.Handlers.ServerEvents.CassieClearedQueue += OnCassieQueueCleared;
                _cassieClearedRegistered = true;
            });
        }
        SafeSubscribe("Scp079Events.ScanStarted", () => LabApi.Events.Handlers.Scp079Events.ScanStarted += OnScp079ScanStarted);
        SafeSubscribe("Scp079Events.ScanSuccessful", () => LabApi.Events.Handlers.Scp079Events.ScanSuccessful += OnScp079ScanSuccessful);
        SafeSubscribe("Scp079Events.ScanFailed", () => LabApi.Events.Handlers.Scp079Events.ScanFailed += OnScp079ScanFailed);
        SafeSubscribe("Scp079Events.LostSignalChanged", () => LabApi.Events.Handlers.Scp079Events.LostSignalChanged += OnScp079LostSignalChanged);
        SafeSubscribe("Scp096Events.AttackedPlayer", () => LabApi.Events.Handlers.Scp096Events.AttackedPlayer += OnScp096AttackedPlayer);
        SafeSubscribe("Scp096Events.AttackedDoor", () => LabApi.Events.Handlers.Scp096Events.AttackedDoor += OnScp096AttackedDoor);
        SafeSubscribe("Scp096Events.AttackedWindow", () => LabApi.Events.Handlers.Scp096Events.AttackedWindow += OnScp096AttackedWindow);
        SafeSubscribe("Scp106Events.Attacked", () => LabApi.Events.Handlers.Scp106Events.Attacked += OnScp106Attacked);
        SafeSubscribe("ServerEvents.ThrownKeycardInteractedDoor", () => LabApi.Events.Handlers.ServerEvents.ThrownKeycardInteractedDoor += OnThrownKeycardInteractedDoor);
#endif
    }

    public static void Unregister()
    {
        if (!_registered) return;
        _registered = false;
        // LabAPI 1.2 LabEvent.Remove 内部按优先级直接索引字典，所有基础与 15.0 扩展事件均逐项异常隔离，
        // 防止半启动失败或未订阅事件退订抛 KeyNotFoundException 阻断其余事件与插件停用清理。
        SafeUnsubscribe(() => LabApi.Events.Handlers.PlayerEvents.Banned -= OnBanned);
        SafeUnsubscribe(() => LabApi.Events.Handlers.PlayerEvents.Kicked -= OnKicked);
        SafeUnsubscribe(() => LabApi.Events.Handlers.PlayerEvents.Escaped -= OnEscaped);
        SafeUnsubscribe(() => LabApi.Events.Handlers.PlayerEvents.ChangedRole -= OnChangedRole);
        SafeUnsubscribe(() => LabApi.Events.Handlers.PlayerEvents.ReportedPlayer -= OnReportedPlayer);
        SafeUnsubscribe(() => LabApi.Events.Handlers.PlayerEvents.ReportedCheater -= OnReportedCheater);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.WaveRespawned -= OnWaveRespawned);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.LczDecontaminationStarted -= OnDecontaminationStarted);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.GeneratorActivated -= OnGeneratorActivated);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.CassieQueuedScpTermination -= OnScpTermination);
        SafeUnsubscribe(() => LabApi.Events.Handlers.WarheadEvents.Started -= OnWarheadStarted);
        SafeUnsubscribe(() => LabApi.Events.Handlers.WarheadEvents.Stopped -= OnWarheadStopped);
        SafeUnsubscribe(() => LabApi.Events.Handlers.WarheadEvents.Detonated -= OnWarheadDetonated);
#if SCPSL15
        SafeUnsubscribe(() => LabApi.Events.Handlers.PlayerEvents.Leaving -= OnPlayerLeaving);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.CassieQueuedAnnouncement -= OnCassieQueued);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.CassiePlayedAnnouncement -= OnCassiePlayed);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.CassieFinishedAnnouncement -= OnCassieFinished);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.CassieCancelledAnnouncement -= OnCassieCancelled);
        if (_cassieClearedRegistered)
        {
            _cassieClearedRegistered = false;
            SafeUnsubscribe(() =>
            {
                if (LabApi.Events.Handlers.ServerEvents.CassieClearedQueue != null)
                    LabApi.Events.Handlers.ServerEvents.CassieClearedQueue -= OnCassieQueueCleared;
            });
        }
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp079Events.ScanStarted -= OnScp079ScanStarted);
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp079Events.ScanSuccessful -= OnScp079ScanSuccessful);
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp079Events.ScanFailed -= OnScp079ScanFailed);
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp079Events.LostSignalChanged -= OnScp079LostSignalChanged);
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp096Events.AttackedPlayer -= OnScp096AttackedPlayer);
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp096Events.AttackedDoor -= OnScp096AttackedDoor);
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp096Events.AttackedWindow -= OnScp096AttackedWindow);
        SafeUnsubscribe(() => LabApi.Events.Handlers.Scp106Events.Attacked -= OnScp106Attacked);
        SafeUnsubscribe(() => LabApi.Events.Handlers.ServerEvents.ThrownKeycardInteractedDoor -= OnThrownKeycardInteractedDoor);
#endif
    }

    private static void Emit(string type, Func<JObject> build)
    {
        try
        {
            WsControlService.BroadcastEvent(type, build());
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] {type} 事件推送异常（忽略）: {ex.Message}");
        }
    }

    /// <summary>玩家标识块：nickname / userid / player_id（不含 IP）。prefix 用于 issuer_ / target_ 等。</summary>
    private static void PutPlayer(JObject o, Player? p, string prefix = "")
    {
        if (p == null) return;
        o[prefix + "nickname"] = p.Nickname ?? "?";
        o[prefix + "userid"] = p.UserId ?? "";
        o[prefix + "player_id"] = p.PlayerId;
    }

    private static void OnBanned(PlayerBannedEventArgs ev) => Emit("player_banned", () =>
    {
        var o = new JObject();
        PutPlayer(o, ev.Player);
        // 离线封禁时 Player 为空：只在 PlayerId 是账号 ID（含 @）时回传，避免带出 IP
        if (ev.Player == null && !string.IsNullOrEmpty(ev.PlayerId) && ev.PlayerId.Contains("@"))
            o["userid"] = ev.PlayerId;
        PutPlayer(o, ev.Issuer, "issuer_");
        o["reason"] = ev.Reason ?? "";
        o["duration_seconds"] = ev.Duration;
        return o;
    });

    private static void OnKicked(PlayerKickedEventArgs ev) => Emit("player_kicked", () =>
    {
        var o = new JObject();
        PutPlayer(o, ev.Player);
        PutPlayer(o, ev.Issuer, "issuer_");
        o["reason"] = ev.Reason ?? "";
        return o;
    });

    private static void OnEscaped(PlayerEscapedEventArgs ev) => Emit("player_escaped", () =>
    {
        var o = new JObject();
        PutPlayer(o, ev.Player);
        o["old_role"] = ev.OldRole.ToString();
        o["new_role"] = ev.NewRole.ToString();
        o["scenario"] = ev.EscapeScenarioType.ToString();
        return o;
    });

    private static void OnChangedRole(PlayerChangedRoleEventArgs ev) => Emit("player_role_changed", () =>
    {
        var o = new JObject();
        PutPlayer(o, ev.Player);
        o["old_role"] = ev.OldRole.ToString();
        o["new_role"] = ev.NewRole?.RoleTypeId.ToString() ?? "";
        o["reason"] = ev.ChangeReason.ToString();
        return o;
    });

    private static void OnReportedPlayer(PlayerReportedPlayerEventArgs ev) => Emit("player_reported", () =>
        Report("player", ev.Player, ev.Target, ev.Reason));

    private static void OnReportedCheater(PlayerReportedCheaterEventArgs ev) => Emit("player_reported", () =>
        Report("cheater", ev.Player, ev.Target, ev.Reason));

    private static JObject Report(string kind, Player? reporter, Player? target, string? reason)
    {
        var o = new JObject { ["kind"] = kind, ["source"] = "game" };
        PutPlayer(o, reporter, "reporter_");
        PutPlayer(o, target, "target_");
        o["reason"] = reason ?? "";
        return o;
    }

    private static void OnWaveRespawned(WaveRespawnedEventArgs ev) => Emit("wave_respawned", () =>
    {
        var players = ev.Players?.Where(p => p != null).ToList() ?? new System.Collections.Generic.List<Player>();
        var arr = new JArray();
        foreach (var p in players)
        {
            var po = new JObject();
            PutPlayer(po, p);
            arr.Add(po);
        }
        return new JObject
        {
            ["faction"] = ev.Wave?.Faction.ToString() ?? "",
            ["team"] = FeatureInputRules.WaveTeam(ev.Wave?.Faction.ToString()),
            ["count"] = players.Count,
            ["players"] = arr,
        };
    });

    private static void OnDecontaminationStarted() => Emit("decontamination_started", () => new JObject());

    private static void OnGeneratorActivated(GeneratorActivatedEventArgs ev) => Emit("generator_activated", () =>
    {
#if SCPSL15
        var summary = default(GeneratorSummaryCounts);
        try
        {
            var items = LabApi.Features.Wrappers.Generator.List
                .Where(g => g != null)
                .Select(g => (ScpSl15FacilityLogic.ClassifyGeneratorType(g.Base?.GetType().Name).IsEmergency, g.Engaged))
                .ToList();
            summary = ScpSl15FacilityLogic.SummarizeGenerators(items);
        }
        catch { /* 统计失败不影响推送 */ }

        var room = ScpSl15FacilityProbe.ResolveGeneratorRoom(ev.Generator);
        var (typeName, isEmergency) = ScpSl15FacilityLogic.ClassifyGeneratorType(ev.Generator?.Base?.GetType().Name);
        return new JObject
        {
            ["room"] = room?.Name.ToString() ?? "",
            ["zone"] = room?.Zone.ToString() ?? "",
            ["type"] = typeName,
            ["is_emergency"] = isEmergency,
            ["engaged"] = summary.Engaged,
            ["total"] = summary.Total,
            ["scp079_engaged"] = summary.Scp079Engaged,
            ["scp079_total"] = summary.Scp079Total,
            ["emergency_engaged"] = summary.EmergencyEngaged,
            ["emergency_total"] = summary.EmergencyTotal,
        };
#else
        int engaged = 0, total = 0;
        try
        {
            var all = LabApi.Features.Wrappers.Generator.List.Where(g => g != null).ToList();
            total = all.Count;
            engaged = all.Count(g => g.Engaged);
        }
        catch { /* 统计失败不影响推送 */ }
        return new JObject
        {
            ["room"] = ev.Generator?.Room?.Name.ToString() ?? "",
            ["engaged"] = engaged,
            ["total"] = total,
        };
#endif
    });

    private static void OnScpTermination(CassieQueuedScpTerminationEventArgs ev) => Emit("scp_terminated", () =>
    {
        var o = new JObject();
        PutPlayer(o, ev.Player);
        o["role"] = ev.Player?.Role.ToString() ?? "";
        o["announcement"] = ev.Announcement ?? "";
        return o;
    });

    private static void OnWarheadStarted(WarheadStartedEventArgs ev) => Emit("warhead_started", () =>
    {
        var o = new JObject { ["automatic"] = ev.IsAutomatic };
        PutPlayer(o, ev.Player);
        return o;
    });

    private static void OnWarheadStopped(WarheadStoppedEventArgs ev) => Emit("warhead_stopped", () =>
    {
        var o = new JObject();
        PutPlayer(o, ev.Player);
        return o;
    });

    private static void OnWarheadDetonated(WarheadDetonatedEventArgs ev) => Emit("warhead_detonated", () =>
    {
        var o = new JObject();
        PutPlayer(o, ev.Player);
        return o;
    });

    /// <summary>插件自带 SSS 举报提交成功后由 ReportService 调用（不含举报人 IP）。</summary>
    public static void EmitPluginReport(string id, string reporterName, string reporterId, string targetName, string targetId, string reason) =>
        Emit("player_reported", () => new JObject
        {
            ["kind"] = "player",
            ["source"] = "plugin",
            ["id"] = id,
            ["reporter_nickname"] = reporterName,
            ["reporter_userid"] = reporterId,
            ["target_nickname"] = targetName,
            ["target_userid"] = targetId,
            ["reason"] = reason,
        });

    private static void SafeUnsubscribe(Action action)
    {
        try { action(); }
        catch { /* 停用阶段退订异常一律忽略 */ }
    }

#if SCPSL15
    // ────────────── SCP:SL 15.0 / LabAPI 1.2 扩展低频事件 ──────────────

    private static void SafeSubscribe(string eventName, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Log.Warn($"[SLDataAPI] 订阅 15.0 事件 {eventName} 失败（已忽略，不影响其余功能）: {ex.Message}");
        }
    }

    private static void OnPlayerLeaving(PlayerLeavingEventArgs ev)
    {
        if (ev == null) return;
        Emit("player_leaving", () =>
        {
            var o = new JObject();
            PutPlayer(o, ev.Player);
            return o;
        });
    }

    private static JObject BuildCassieFromAnnouncement(global::Cassie.CassieAnnouncement? ann) =>
        ann == null
            ? WsEvent15Payloads.BuildCassieAnnouncement("", 0f, false, 0f)
            : WsEvent15Payloads.BuildCassieAnnouncement(
                ann.Payload.Content,
                ann.Priority,
                ann.Payload.PlayBackground,
                ann.GlitchScale);

    private static void OnCassieQueued(CassieQueuedAnnouncementEventArgs ev)
    {
        if (ev == null) return;
        Emit("cassie_queued", () => BuildCassieFromAnnouncement(ev.Announcement));
    }

    private static void OnCassiePlayed(CassiePlayedAnnouncementEventArgs ev)
    {
        if (ev == null) return;
        Emit("cassie_played", () => BuildCassieFromAnnouncement(ev.Announcement));
    }

    private static void OnCassieFinished(CassieFinishedAnnouncementEventArgs ev)
    {
        if (ev == null) return;
        Emit("cassie_finished", () => BuildCassieFromAnnouncement(ev.Announcement));
    }

    private static void OnCassieCancelled(CassieCancelledAnnouncementEventArgs ev)
    {
        if (ev == null) return;
        Emit("cassie_cancelled", () => BuildCassieFromAnnouncement(ev.Announcement));
    }

    private static void OnCassieQueueCleared() =>
        Emit("cassie_queue_cleared", () => new JObject());

    private static void EmitScp079Scan(
        string eventType,
        Player? player,
        System.Collections.Generic.IEnumerable<string>? teams,
        System.Collections.Generic.IEnumerable<string>? zones,
        Player? target = null) =>
        Emit(eventType, () =>
        {
            var o = WsEvent15Payloads.BuildScp079Scan(teams, zones);
            PutPlayer(o, player);
            if (target != null)
                PutPlayer(o, target, "target_");
            return o;
        });

    private static string FormatDoorName(LabApi.Features.Wrappers.Door? door) =>
        !string.IsNullOrEmpty(door?.NameTag)
            ? door!.NameTag
            : door?.DoorName.ToString() ?? "";

    private static void OnScp079ScanStarted(Scp079ScanStartedEventArgs ev)
    {
        if (ev == null) return;
        EmitScp079Scan("scp079_scan_started", ev.Player,
            ev.Teams?.Select(t => t.ToString()), ev.Zones?.Select(z => z.ToString()));
    }

    private static void OnScp079ScanSuccessful(Scp079ScanSuccessfulEventArgs ev)
    {
        if (ev == null) return;
        EmitScp079Scan("scp079_scan_successful", ev.Player,
            ev.Teams?.Select(t => t.ToString()), ev.Zones?.Select(z => z.ToString()), ev.Target);
    }

    private static void OnScp079ScanFailed(Scp079ScanFailedEventArgs ev)
    {
        if (ev == null) return;
        EmitScp079Scan("scp079_scan_failed", ev.Player,
            ev.Teams?.Select(t => t.ToString()), ev.Zones?.Select(z => z.ToString()));
    }

    private static void OnScp079LostSignalChanged(Scp079LostSignalChangedEventArgs ev)
    {
        if (ev == null) return;
        Emit("scp079_lost_signal_changed", () =>
        {
            var o = WsEvent15Payloads.BuildScp079LostSignal(ev.Lost, ev.LockoutDuration);
            PutPlayer(o, ev.Player);
            return o;
        });
    }

    private static void OnScp096AttackedPlayer(Scp096AttackedPlayerEventArgs ev)
    {
        if (ev == null) return;
        Emit("scp096_attacked_player", () =>
        {
            var o = WsEvent15Payloads.BuildScp096Attack(ev.AttackType.ToString(), isTracked: ev.IsTracked);
            PutPlayer(o, ev.Player);
            PutPlayer(o, ev.Target, "target_");
            return o;
        });
    }

    private static void OnScp096AttackedDoor(Scp096AttackedDoorEventArgs ev)
    {
        if (ev == null) return;
        Emit("scp096_attacked_door", () =>
        {
            var o = WsEvent15Payloads.BuildScp096Attack(ev.AttackType.ToString(), doorName: FormatDoorName(ev.Door));
            PutPlayer(o, ev.Player);
            return o;
        });
    }

    // 注：LabAPI 1.2.0 beta 中 Scp096Events.AttackedWindow 的泛型参数为 Scp096AttackingWindowEventArgs
    private static void OnScp096AttackedWindow(Scp096AttackingWindowEventArgs ev)
    {
        if (ev == null) return;
        Emit("scp096_attacked_window", () =>
        {
            var o = WsEvent15Payloads.BuildScp096Attack(ev.AttackType.ToString());
            PutPlayer(o, ev.Player);
            return o;
        });
    }

    private static void OnScp106Attacked(Scp106AttackedEventArgs ev)
    {
        if (ev == null) return;
        Emit("scp106_attacked", () =>
        {
            var o = WsEvent15Payloads.BuildScp106Attack(ev.IsTraumatized, ev.IsCorroding);
            PutPlayer(o, ev.Player);
            PutPlayer(o, ev.Target, "target_");
            return o;
        });
    }

    private static void OnThrownKeycardInteractedDoor(ThrownKeycardInteractedDoorEventArgs ev)
    {
        if (ev == null) return;
        Emit("thrown_keycard_interacted_door", () =>
        {
            string doorName = FormatDoorName(ev.Door);
            string? roomName = null;
            try
            {
                var firstRoom = ev.Door?.Rooms?.FirstOrDefault(r => r != null);
                if (firstRoom != null)
                    roomName = firstRoom.Name.ToString();
            }
            catch { /* 忽略房间解析失败 */ }

            string keycardType = ev.Keycard?.Type.ToString() ?? "";
            var o = WsEvent15Payloads.BuildThrownKeycardDoor(doorName, keycardType, roomName);
            PutPlayer(o, ev.Keycard?.LastOwner);
            return o;
        });
    }
#endif
}
