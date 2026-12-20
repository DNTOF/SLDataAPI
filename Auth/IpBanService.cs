// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Control;

namespace SLDataAPI.Auth;

/// <summary>
/// IP 暴力破解自动封禁运行时服务：包装纯逻辑 <see cref="IpBanPolicy"/>，
/// 读取实时配置 <c>auth_ban_threshold</c>，触发新封禁时输出单条 WARN 日志并向已连接的 <c>root</c> <c>/ws/control</c> 会话推送
/// <c>security.ip_banned</c> 事件。
/// </summary>
public static class IpBanService
{
    private static readonly object Gate = new object();
    private static volatile IpBanPolicy _policy = new IpBanPolicy(isTrustedProxy: TrustedProxyPolicy.IsRuntimeTrustedProxy);

    /// <summary>当前 <c>ip-bans.json</c> 落盘路径（供 AuditFileGuard 使用）。</summary>
    public static string FilePath => _policy.FilePath;

    /// <summary>当前被封禁的 IP 数量。</summary>
    public static int BannedCount => _policy.BannedCount;

    /// <summary>由 Plugin.EnableCore 在启动 HTTP / 语音监听前调用。</summary>
    public static void Init(string configDir)
    {
        string path = IpBanPolicy.ResolveBanFilePath(configDir);
        var policy = new IpBanPolicy(
            persistenceFilePath: path,
            logWarn: msg => Log.Warn(msg),
            isTrustedProxy: TrustedProxyPolicy.IsRuntimeTrustedProxy);

        lock (Gate)
            _policy = policy;
    }

    /// <summary>判断来源 IP 是否已被封禁（环回地址恒为 false）。</summary>
    public static bool IsBanned(string? remoteIp) => _policy.IsBanned(remoteIp);

    /// <summary>记录一次鉴权拒绝（普通失败或锁定拒绝）；若达到 5 分钟阈值则立即封禁、落盘、打一条 WARN 并仅向 root WS 推送。</summary>
    public static void RecordAuthRejection(string? remoteIp)
    {
        int threshold = Plugin.Instance?.Config.AuthBanThreshold ?? IpBanPolicy.DefaultThreshold;
        IpBanRecord? record = _policy.RecordAuthRejection(remoteIp, threshold, out bool newlyBanned);
        if (!newlyBanned || record == null)
            return;

        Log.Warn(
            $"IP {record.Ip} 在 {IpBanPolicy.WindowSeconds} 秒内连续鉴权失败 {record.HitCount} 次（阈值 {record.Threshold}），" +
            $"已自动永久封禁。如需解封请在本地控制台执行：sldataapi ipban unban {record.Ip}");

        try
        {
            WsControlService.DisconnectByIp(record.Ip, ApiKeySessionPolicy.InvalidatedWsCloseCode, Services.Localization.IpBanned);
        }
        catch (Exception ex)
        {
            Log.Debug($"断开被封禁 IP 活跃 WS 会话异常（忽略）: {ex.Message}");
        }

        try
        {
            SLDataAPI.Modules.SLDataApiModuleHost.DangerZone?.DisconnectTerminalByIp(record.Ip, Services.Localization.IpBanned);
        }
        catch (Exception ex)
        {
            Log.Debug($"断开被封禁 IP 活跃终端 WS 会话异常（忽略）: {ex.Message}");
        }

        try
        {
            WsControlService.BroadcastIpBanned(IpBanPolicy.BuildWsEventPayload(record));
        }
        catch (Exception ex)
        {
            Log.Debug($"推送 {IpBanPolicy.WsEventIpBanned} 事件异常（忽略）: {ex.Message}");
        }
    }

    /// <summary>返回当前封禁列表快照（按封禁时间倒序）。</summary>
    public static IReadOnlyList<IpBanRecord> ListBans() => _policy.ListBans();

    /// <summary>解封单个 IP，清空其失败计数与 ControlAuth 临时锁定状态。</summary>
    public static bool Unban(string? rawIp, out string? normalizedIp)
    {
        bool removed = _policy.Unban(rawIp, out normalizedIp);
        ControlAuth.ClearAllFailuresForIp(rawIp);
        if (!string.IsNullOrEmpty(normalizedIp))
            ControlAuth.ClearAllFailuresForIp(normalizedIp);
        return removed;
    }

    /// <summary>清空全部封禁 IP 及所有失败/锁定状态。</summary>
    public static int ClearAll()
    {
        int removed = _policy.ClearAll();
        ControlAuth.ClearAllFailures();
        return removed;
    }
}
