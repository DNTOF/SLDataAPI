// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

#if SCPSL15
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DisplayKit;
using DisplayKit.Elements;
using DisplayKit.Enums;
using MEC;
using Mirror;
using UnityEngine;
using UnityEngine.UIElements;
using Player = LabApi.Features.Wrappers.Player;

namespace SLDataAPI.Services;

/// <summary>
/// SCP:SL 15.0 <c>DisplayKit</c> 受控画布生命周期管理器（仅 15.0 构建编译）。
///
/// 安全与可靠性约束：
///   - 全部方法必须在 Unity 主线程调用（与 Mirror 网络消息发送及 MEC 协程保持一致）；
///   - 仅管理由 SLDataAPI 创建并按逻辑 <c>key</c> 索引的画布（上限 <see cref="DisplayKitPolicy.MaxManagedCanvases"/>），
///     绝不触碰其它插件在 <c>DisplayKitManager.ServerCanvases</c> 中注册的画布；
///   - 显式设置 <c>DisplayText.Text.Font</c> 以规避 15.0 beta 中 <c>TextData</c> 脏位判定反转导致的样式丢失问题；
///   - 先完整构建节点树与样式、设置 <c>DefaultVisibility</c>，最后调用 <c>Spawn</c>；并通过 <c>OnPlayerCanvasConstructed</c>
///     兜底同步构建期间发生的可见性切换，消除 RTT 窗口竞态；
///   - 单玩家画布在目标玩家离线时自动回收槽位，非持久化画布在 <c>WaitingForPlayers</c> 自动清空，
///     插件停用（<c>DisableCore</c>）时销毁全部托管画布并取消所有到期协程，防止内存与事件订阅泄漏。
/// </summary>
public static class DisplayKitService
{
    private sealed class ManagedCanvasEntry
    {
        public DisplayCanvasKey CompositeKey;
        public string Key = "";
        public long Generation;
        public DisplayCanvas Canvas = null!;
        public DisplayElement CardElement = null!;
        public DisplayText TextElement = null!;
        public bool IsGlobal;
        public int TargetConnectionId = -1;
        public string? TargetUserId;
        public string? TargetNickname;
        public int? TargetPlayerId;
        public bool IsVisible = true;
        public bool VisibilityToggled;
        public bool PersistAcrossRounds;
        public string AnchorName = "top_center";
        public int SortOrder;
        public int TextLength;
        public DateTime CreatedUtc;
        public DateTime? ExpiresUtc;
        public CoroutineHandle? ExpireHandle;
        public Action<NetworkConnectionToClient>? ConstructedHandler;
        public bool Destroyed;
    }

    private static readonly DisplayKitCanvasRegistry<ManagedCanvasEntry> Registry = new(DisplayKitPolicy.MaxManagedCanvases);
    private static long _generationSeq;

    /// <summary>当前 15.0 运行时是否具备下发 DisplayKit 画布的条件。</summary>
    public static bool IsAvailable =>
        DisplayKitManager.Singleton != null && NetworkServer.active;

    /// <summary>校验目标玩家是否支持接收单播 DisplayKit 画布（仅真实已连接玩家）。</summary>
    public static bool IsSupportedTargetPlayer(Player? player)
    {
        if (player == null)
            return false;
        try
        {
            return player.IsPlayer &&
                   !player.IsHost &&
                   !player.IsNpc &&
                   !player.IsDummy &&
                   player.ReferenceHub != null &&
                   player.ReferenceHub.connectionToClient != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>获取精简只读状态摘要（供 <c>/control/map/status</c> 使用，零分配枚举列表）。</summary>
    public static DisplayKitCompactStatus GetCompactStatus()
    {
        ReapDisconnectedTargets();
        int managed = Registry.TotalCount;

        int serverTotal = 0;
        try { serverTotal = DisplayKitManager.ServerCanvases?.Count ?? 0; }
        catch { serverTotal = 0; }

        return new DisplayKitCompactStatus
        {
            available = IsAvailable,
            managed_count = managed,
            max_managed = DisplayKitPolicy.MaxManagedCanvases,
            server_total_canvases = serverTotal,
        };
    }

    /// <summary>获取归属于指定创建者 <paramref name="ownerKey"/> 的只读托管画布列表（供 <c>POST /control/admin/display</c> 的 <c>list</c> 使用）。</summary>
    public static DisplayKitStatusSummary GetListStatus(string? ownerKey)
    {
        ReapDisconnectedTargets();
        List<ManagedCanvasEntry> snapshot = Registry.SnapshotForOwner(ownerKey);

        var infos = new List<DisplayKitEntryInfo>(snapshot.Count);
        foreach (var entry in snapshot)
            infos.Add(ToEntryInfo(entry));

        int serverTotal = 0;
        try { serverTotal = DisplayKitManager.ServerCanvases?.Count ?? 0; }
        catch { serverTotal = 0; }

        return new DisplayKitStatusSummary
        {
            available = IsAvailable,
            managed_count = Registry.TotalCount,
            max_managed = DisplayKitPolicy.MaxManagedCanvases,
            server_total_canvases = serverTotal,
            entries = infos,
        };
    }

    /// <summary>
    /// 在调用方 <paramref name="ownerKey"/> 的隔离命名空间下创建或替换指定 <paramref name="key"/> 的 DisplayKit 画布：
    ///   - 不同 Key 无法覆盖彼此的画布；
    ///   - 替换已有画布时严格先创建并下发新画布，成功后再销毁旧画布，避免空窗并在创建失败时保留旧画布；
    ///   - 新键超出全局上限 <see cref="DisplayKitPolicy.MaxManagedCanvases"/> 返回 <c>limitReached = true</c>；
    ///   - 单播目标玩家断连导致未能加入观察者时返回 <c>targetLost = true</c> 并立即销毁临时新画布（不破坏旧画布）。
    /// </summary>
    public static bool TryShow(
        string? ownerKey,
        string key,
        string text,
        Player? targetPlayer,
        DisplayNormalizedStyle style,
        float durationSeconds,
        bool visible,
        bool persistAcrossRounds,
        out DisplayKitEntryInfo? info,
        out bool replaced,
        out bool limitReached,
        out bool targetLost)
    {
        info = null;
        replaced = false;
        limitReached = false;
        targetLost = false;

        ReapDisconnectedTargets();

        bool isGlobal = targetPlayer == null;
        int connId = -1;
        if (!isGlobal)
        {
            connId = targetPlayer!.ReferenceHub?.connectionToClient != null
                ? targetPlayer.ReferenceHub.connectionToClient.connectionId
                : -1;
            if (connId < 0 || !NetworkServer.connections.ContainsKey(connId))
            {
                targetLost = true;
                return false;
            }
        }

        bool localTargetLost = false;
        bool ok = Registry.TryShowOrReplace(
            ownerKey,
            key,
            createAndSpawn: compositeKey =>
            {
                DateTime nowUtc = DateTime.UtcNow;
                long gen = Interlocked.Increment(ref _generationSeq);
                DisplayCanvas canvas = DisplayCanvas.Create();
                var entry = new ManagedCanvasEntry
                {
                    CompositeKey = compositeKey,
                    Key = key,
                    Generation = gen,
                    Canvas = canvas,
                    IsGlobal = isGlobal,
                    TargetConnectionId = connId,
                    TargetUserId = targetPlayer?.UserId,
                    TargetNickname = targetPlayer?.Nickname,
                    TargetPlayerId = targetPlayer?.PlayerId,
                    IsVisible = visible,
                    PersistAcrossRounds = persistAcrossRounds,
                    AnchorName = style.AnchorName,
                    SortOrder = style.SortOrder,
                    TextLength = text.Length,
                    CreatedUtc = nowUtc,
                    ExpiresUtc = durationSeconds > 0f ? nowUtc.AddSeconds(durationSeconds) : null,
                };

                // 紧随 DisplayCanvas.Create() 进入全流程异常守卫：任何建树/样式/下发异常均立即 SafeDestroy，
                // 杜绝已注册到 DisplayKitManager.ServerCanvases 与 StaticUnityMethods.OnLateUpdate 的孤儿画布泄漏，
                // 同时保持同键旧画布完好无损。
                try
                {
                    canvas.SortOrder = style.SortOrder;
                    canvas.DefaultVisibility = visible ? CanvasVisibility.Visible : CanvasVisibility.Hidden;

                    // 全屏容器布局（等效 DisplayCanvasExtensions.CreateFullscreen，直接写底层属性以避免 C# 扩展成员依赖）
                    canvas.Flex.Shrink = 0f;
                    canvas.Flex.Grow = 1f;
                    canvas.Flex.Direction = FlexDirection.Column;
                    canvas.Size.Width = Length.Percent(100f);
                    canvas.Size.Height = Length.Percent(100f);

                    DisplayAnchorLayout layout = DisplayKitPolicy.GetAnchorLayout(style.Anchor);
                    canvas.Align.JustifyContent = ToJustify(layout.VerticalJustify);
                    canvas.Align.AlignItems = ToAlign(layout.HorizontalAlign);

                    // 内层卡片容器（承载背景、边框、内边距、最大宽度、百分比偏移与整体透明度）
                    DisplayElement card = canvas.AddElement();
                    entry.CardElement = card;
                    card.Flex.Direction = FlexDirection.Column;
                    card.Size.MaxWidth = Length.Percent(style.MaxWidthPercent);
                    card.Display.Opacity = style.Opacity;

                    if (style.Padding > 0f)
                    {
                        Length pad = new Length(style.Padding, LengthUnit.Pixel);
                        card.Spacing.PaddingTop = pad;
                        card.Spacing.PaddingBottom = pad;
                        card.Spacing.PaddingLeft = pad;
                        card.Spacing.PaddingRight = pad;
                    }

                    // 外边距留出安全边距（防止贴边遮挡游戏原生 HUD）
                    Length margin = new Length(24f, LengthUnit.Pixel);
                    card.Spacing.MarginTop = margin;
                    card.Spacing.MarginBottom = margin;
                    card.Spacing.MarginLeft = margin;
                    card.Spacing.MarginRight = margin;

                    if (Math.Abs(style.OffsetX) > 0.001f || Math.Abs(style.OffsetY) > 0.001f)
                    {
                        card.Position.Position = Position.Relative;
                        if (Math.Abs(style.OffsetX) > 0.001f)
                            card.Position.Left = Length.Percent(style.OffsetX);
                        if (Math.Abs(style.OffsetY) > 0.001f)
                            card.Position.Top = Length.Percent(style.OffsetY);
                    }

                    if (style.HasBackground)
                        card.Background.Color = new Color(style.BgR, style.BgG, style.BgB, style.BgA);

                    if (style.BorderRadius > 0f)
                        card.Border.Radius = new Length(style.BorderRadius, LengthUnit.Pixel);

                    if (style.HasBorder && style.BorderWidth > 0f)
                    {
                        card.Border.Width = style.BorderWidth;
                        card.Border.Color = new Color(style.BorderR, style.BorderG, style.BorderB, style.BorderA);
                    }

                    // 文本节点：始终显式写入 Font（规避 15.0 beta TextData 的 StyleKeyword.Null 脏位反转缺陷）
                    DisplayText label = card.AddText(text);
                    entry.TextElement = label;
                    FontType fontType = Enum.TryParse(style.FontName, true, out FontType parsedFont)
                        ? parsedFont
                        : FontType.Default;
                    label.Text.Font = fontType;
                    label.Text.FontSize = new Length(style.FontSize, LengthUnit.Pixel);
                    label.Text.Color = new Color(style.TextR, style.TextG, style.TextB, style.TextA);
                    label.Text.Wrap = WhiteSpace.Normal;
                    label.Text.Align = ToTextAnchor(layout.TextHorizontalAlign);

                    if (Enum.TryParse(style.FontStyleName, true, out FontStyle parsedFontStyle))
                        label.Text.FontStyle = parsedFontStyle;

                    // 客户端构造握手回调：
                    // 1) 若握手期间发生过可见性切换，立刻补发当前可见状态；
                    // 2) 15.0 beta 客户端在 CreateInstance 中先 Initialize 后设 ParentInstance，导致初次 ConstructCanvasMessage 的
                    //    非零 SortOrder 未写入 UIDocument.sortingOrder；此处重设一次触发增量同步补齐层级。
                    entry.ConstructedHandler = conn =>
                    {
                        try
                        {
                            if (entry.Destroyed || conn == null)
                                return;
                            if (entry.VisibilityToggled)
                                entry.Canvas.SetVisibility(conn.connectionId, entry.IsVisible);
                            if (entry.SortOrder != 0)
                                entry.Canvas.SortOrder = entry.SortOrder;
                        }
                        catch { /* 回调异常隔离，不得干扰游戏主循环 */ }
                    };
                    canvas.OnPlayerCanvasConstructed += entry.ConstructedHandler;

                    if (isGlobal)
                    {
                        canvas.Spawn();
                    }
                    else
                    {
                        canvas.Spawn(connId);
                        if (!canvas.Observers.ContainsKey(connId))
                        {
                            SafeDestroy(entry);
                            localTargetLost = true;
                            return null;
                        }
                    }

                    if (durationSeconds > 0f)
                        ScheduleExpiration(entry, durationSeconds);

                    return entry;
                }
                catch
                {
                    SafeDestroy(entry);
                    throw;
                }
            },
            destroy: SafeDestroy,
            out ManagedCanvasEntry? activeEntry,
            out replaced,
            out limitReached);

        targetLost = localTargetLost;
        if (!ok || activeEntry == null)
            return false;

        info = ToEntryInfo(activeEntry);
        return true;
    }

    /// <summary>
    /// 增量更新归属于 <paramref name="ownerKey"/> 的已有画布（不重建整棵节点树，零闪烁；不可更新其它 Key 创建的画布）。
    /// </summary>
    public static bool TryUpdate(
        string? ownerKey,
        string key,
        string? newText,
        float? newFontSize,
        Color? newTextColor,
        bool updateBackground,
        Color? newBackgroundColor,
        float? newOpacity,
        int? newSortOrder,
        bool? newVisible,
        float? newDurationSeconds,
        out DisplayKitEntryInfo? info)
    {
        info = null;
        ReapDisconnectedTargets();

        if (!Registry.TryGet(ownerKey, key, out ManagedCanvasEntry? entry) || entry == null || entry.Destroyed)
            return false;

        if (newText != null)
        {
            entry.TextElement.Content = newText;
            entry.TextLength = newText.Length;
        }

        if (newFontSize.HasValue)
            entry.TextElement.Text.FontSize = new Length(newFontSize.Value, LengthUnit.Pixel);

        if (newTextColor.HasValue)
            entry.TextElement.Text.Color = newTextColor.Value;

        if (updateBackground)
        {
            entry.CardElement.Background.Color = newBackgroundColor.HasValue
                ? new StyleColor(newBackgroundColor.Value)
                : new StyleColor(new Color(0f, 0f, 0f, 0f));
        }

        if (newOpacity.HasValue)
            entry.CardElement.Display.Opacity = newOpacity.Value;

        if (newSortOrder.HasValue)
        {
            entry.SortOrder = newSortOrder.Value;
            entry.Canvas.SortOrder = newSortOrder.Value;
        }

        if (newVisible.HasValue)
            ApplyVisibility(entry, newVisible.Value);

        if (newDurationSeconds.HasValue)
        {
            CancelExpiration(entry);
            if (newDurationSeconds.Value > 0f)
            {
                entry.ExpiresUtc = DateTime.UtcNow.AddSeconds(newDurationSeconds.Value);
                ScheduleExpiration(entry, newDurationSeconds.Value);
            }
            else
            {
                entry.ExpiresUtc = null;
            }
        }

        info = ToEntryInfo(entry);
        return true;
    }

    /// <summary>切换归属于 <paramref name="ownerKey"/> 的指定托管画布的显示/隐藏状态。</summary>
    public static bool TrySetVisibility(string? ownerKey, string key, bool visible, out DisplayKitEntryInfo? info)
    {
        info = null;
        ReapDisconnectedTargets();

        if (!Registry.TryGet(ownerKey, key, out ManagedCanvasEntry? entry) || entry == null || entry.Destroyed)
            return false;

        ApplyVisibility(entry, visible);
        info = ToEntryInfo(entry);
        return true;
    }

    /// <summary>仅允许创建者 <paramref name="ownerKey"/> 移除并销毁其名下的指定托管画布。</summary>
    public static bool TryRemove(string? ownerKey, string key, out int removedCanvasId)
    {
        removedCanvasId = -1;
        if (!Registry.TryRemove(ownerKey, key, out ManagedCanvasEntry? entry) || entry == null)
            return false;

        removedCanvasId = entry.Canvas.Id ?? -1;
        SafeDestroy(entry);
        return true;
    }

    /// <summary>销毁归属于 <paramref name="ownerKey"/> 的全部托管画布（绝不影响其它 Key 或其它插件的画布）。</summary>
    public static int ClearOwner(string? ownerKey)
    {
        List<ManagedCanvasEntry> toDestroy = Registry.ClearOwner(ownerKey);
        foreach (var entry in toDestroy)
            SafeDestroy(entry);

        return toDestroy.Count;
    }

    /// <summary>销毁全部由 SLDataAPI 托管的画布（插件停用用，不影响其它插件创建的画布）。</summary>
    public static int ClearAll()
    {
        List<ManagedCanvasEntry> toDestroy = Registry.ClearAll();
        foreach (var entry in toDestroy)
            SafeDestroy(entry);

        return toDestroy.Count;
    }

    /// <summary>回合重置（<c>WaitingForPlayers</c>）时清理非跨回合持久化的托管画布。</summary>
    public static void ClearRoundScoped()
    {
        try
        {
            List<ManagedCanvasEntry> toDestroy = Registry.RemoveWhere(e => !e.PersistAcrossRounds);
            foreach (var entry in toDestroy)
                SafeDestroy(entry);
        }
        catch (Exception ex)
        {
            Log.Debug($"[DisplayKit] 回合切换清理托管画布异常（忽略）: {ex.Message}");
        }
    }

    /// <summary>玩家离线时主动回收指向该玩家的单播托管画布。</summary>
    public static void OnPlayerLeft(Player? player)
    {
        if (player == null)
            return;

        try
        {
            int? leftPid = null;
            int? leftConnId = null;
            try { leftPid = player.PlayerId; } catch { /* 忽略 */ }
            try { leftConnId = player.ReferenceHub?.connectionToClient?.connectionId; } catch { /* 忽略 */ }

            List<ManagedCanvasEntry> toDestroy = Registry.RemoveWhere(e =>
                !e.IsGlobal &&
                ((leftConnId.HasValue && e.TargetConnectionId == leftConnId.Value) ||
                 (leftPid.HasValue && e.TargetPlayerId.HasValue && e.TargetPlayerId.Value == leftPid.Value)));

            foreach (var entry in toDestroy)
                SafeDestroy(entry);
        }
        catch (Exception ex)
        {
            Log.Debug($"[DisplayKit] 玩家离线回收画布异常（忽略）: {ex.Message}");
        }
    }

    /// <summary>插件停用 / 热重载停机时销毁全部托管画布并取消所有计时协程。</summary>
    public static void Shutdown()
    {
        try
        {
            ClearAll();
        }
        catch (Exception ex)
        {
            Log.Debug($"[DisplayKit] 停用清理托管画布异常（忽略）: {ex.Message}");
        }
    }

    private static void ApplyVisibility(ManagedCanvasEntry entry, bool visible)
    {
        entry.IsVisible = visible;
        entry.VisibilityToggled = true;
        entry.Canvas.DefaultVisibility = visible ? CanvasVisibility.Visible : CanvasVisibility.Hidden;
        entry.Canvas.SetVisibility(visible);
    }

    private static void ScheduleExpiration(ManagedCanvasEntry entry, float durationSeconds)
    {
        DisplayCanvasKey compositeKey = entry.CompositeKey;
        long expectedGen = entry.Generation;
        entry.ExpireHandle = Timing.CallDelayed(durationSeconds, () =>
        {
            try
            {
                if (Registry.TryRemoveIf(compositeKey, cur => cur.Generation == expectedGen, out ManagedCanvasEntry? current) &&
                    current != null)
                {
                    SafeDestroy(current);
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"[DisplayKit] 画布到期自动销毁异常（忽略）: {ex.Message}");
            }
        });
    }

    private static void CancelExpiration(ManagedCanvasEntry entry)
    {
        if (entry.ExpireHandle.HasValue)
        {
            // 递增代数使任何同帧竞态残留的旧计时回调失效，防止误删已重设 TTL 的画布
            entry.Generation = Interlocked.Increment(ref _generationSeq);
            try { Timing.KillCoroutines(entry.ExpireHandle.Value); }
            catch { /* 忽略 */ }
            entry.ExpireHandle = null;
        }
    }

    private static void ReapDisconnectedTargets()
    {
        List<ManagedCanvasEntry> dead = Registry.RemoveWhere(entry =>
        {
            if (entry.IsGlobal)
                return false;

            bool stillObserved;
            try
            {
                stillObserved = entry.TargetConnectionId >= 0 &&
                                entry.Canvas.Observers.ContainsKey(entry.TargetConnectionId) &&
                                NetworkServer.connections.ContainsKey(entry.TargetConnectionId);
            }
            catch { stillObserved = false; }

            return !stillObserved;
        });

        for (int i = 0; i < dead.Count; i++)
            SafeDestroy(dead[i]);
    }

    private static void SafeDestroy(ManagedCanvasEntry entry)
    {
        if (entry.Destroyed)
            return;
        entry.Destroyed = true;

        CancelExpiration(entry);

        try
        {
            if (entry.ConstructedHandler != null)
            {
                entry.Canvas.OnPlayerCanvasConstructed -= entry.ConstructedHandler;
                entry.ConstructedHandler = null;
            }
        }
        catch { /* 忽略 */ }

        try
        {
            entry.Canvas.Destroy();
        }
        catch (Exception ex)
        {
            Log.Debug($"[DisplayKit] 销毁画布 key={entry.Key} 异常（忽略）: {ex.Message}");
        }
    }

    private static DisplayKitEntryInfo ToEntryInfo(ManagedCanvasEntry entry)
    {
        int observers = 0;
        int constructed = 0;
        try
        {
            observers = entry.Canvas.Observers.Count;
            foreach (var status in entry.Canvas.Observers.Values)
            {
                if (status == ObserverStatus.Constructed)
                    constructed++;
            }
        }
        catch { /* 忽略 */ }

        return new DisplayKitEntryInfo
        {
            key = entry.Key,
            canvas_id = entry.Canvas.Id ?? -1,
            scope = entry.IsGlobal ? "global" : "player",
            target_userid = entry.TargetUserId,
            target_nickname = entry.TargetNickname,
            target_player_id = entry.TargetPlayerId,
            visible = entry.IsVisible,
            persist_across_rounds = entry.PersistAcrossRounds,
            anchor = entry.AnchorName,
            sort_order = entry.SortOrder,
            text_length = entry.TextLength,
            observer_count = observers,
            constructed_count = constructed,
            created_at = entry.CreatedUtc.ToString("o"),
            expires_at = entry.ExpiresUtc?.ToString("o"),
        };
    }

    private static Justify ToJustify(DisplayAlignAxis axis) => axis switch
    {
        DisplayAlignAxis.Start => Justify.FlexStart,
        DisplayAlignAxis.Center => Justify.Center,
        DisplayAlignAxis.End => Justify.FlexEnd,
        _ => Justify.FlexStart,
    };

    private static Align ToAlign(DisplayAlignAxis axis) => axis switch
    {
        DisplayAlignAxis.Start => Align.FlexStart,
        DisplayAlignAxis.Center => Align.Center,
        DisplayAlignAxis.End => Align.FlexEnd,
        _ => Align.Center,
    };

    private static TextAnchor ToTextAnchor(DisplayAlignAxis axis) => axis switch
    {
        DisplayAlignAxis.Start => TextAnchor.MiddleLeft,
        DisplayAlignAxis.Center => TextAnchor.MiddleCenter,
        DisplayAlignAxis.End => TextAnchor.MiddleRight,
        _ => TextAnchor.MiddleCenter,
    };
}
#endif
