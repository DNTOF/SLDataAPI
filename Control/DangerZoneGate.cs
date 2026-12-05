// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;

namespace SLDataAPI.Control;

/// <summary>危险区端点所属功能分区（用于子开关判定）。</summary>
public enum DangerFeature
{
    None = 0,
    Files = 1,
    Terminal = 2,
    Audit = 3,
    Status = 4,
    Recordings = 5,
    Plugins = 6,
    Replays = 7,
}

/// <summary>危险区门控判定结果。</summary>
public sealed class DangerZoneDecision
{
    public bool Allowed { get; }
    public int Status { get; }
    public string Code { get; }
    public string Message { get; }

    public DangerZoneDecision(bool allowed, int status, string code, string message)
    {
        Allowed = allowed;
        Status = status;
        Code = code ?? "";
        Message = message ?? "";
    }

    public static DangerZoneDecision Allow() => new DangerZoneDecision(true, 200, "", "");
}

/// <summary>
/// 危险区（<c>/control/danger/*</c>）统一访问门控（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 判定顺序（严格按序，拒绝任何反向代理 TLS 头部替代原生 TLS）：
///   1. 未鉴权 → 401 <c>unauthorized</c>
///   2. <c>danger_zone_enabled == false</c> → 404 <c>danger_zone_disabled</c>
///   3. 非 SLDataAPI 原生 TLS（<c>isNativeTls == false</c>）→ 403 <c>danger_zone_tls_required</c>
///   4. 非 root API Key（<c>isRoot == false</c>）→ 403 <c>danger_zone_root_required</c>
///
/// 危险区端点不走普通 <c>EndpointAcl</c>，admin / duty 即使配置了 <c>endpoints_override</c> 也永不可达。
/// </summary>
public static class DangerZoneGate
{
    public const string PrefixPath = "/control/danger/";
    public const string RootPath = "/control/danger";

    /// <summary>路径是否属于危险区命名空间（/control/danger 或 /control/danger/*）。</summary>
    public static bool IsDangerZonePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string p = path!.Trim();
        return p.Equals(RootPath, StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith(PrefixPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 按固定顺序评估危险区访问权限。
    /// 调用方必须传入 SLDataAPI 原生连接层的 <paramref name="isNativeTls"/>，严禁读取任何反向代理头。
    /// </summary>
    public static DangerZoneDecision Evaluate(
        bool authenticated,
        bool dangerZoneEnabled,
        bool isNativeTls,
        bool isRoot)
    {
        if (!authenticated)
        {
            return new DangerZoneDecision(
                allowed: false,
                status: 401,
                code: Localization.CodeUnauthorized,
                message: Localization.T(
                    "API Key 无效或缺失",
                    "API key is invalid or missing"));
        }

        if (!dangerZoneEnabled)
        {
            return new DangerZoneDecision(
                allowed: false,
                status: 404,
                code: Localization.CodeDangerZoneDisabled,
                message: Localization.DangerZoneDisabled);
        }

        if (!isNativeTls)
        {
            return new DangerZoneDecision(
                allowed: false,
                status: 403,
                code: Localization.CodeDangerZoneTlsRequired,
                message: Localization.DangerZoneTlsRequired);
        }

        if (!isRoot)
        {
            return new DangerZoneDecision(
                allowed: false,
                status: 403,
                code: Localization.CodeDangerZoneRootRequired,
                message: Localization.DangerZoneRootRequired);
        }

        return DangerZoneDecision.Allow();
    }

    public const string StatusPath = "/control/danger/status";
    public const string WhoAmIPath = "/control/whoami";

    /// <summary>
    /// 仅需鉴权（任意有效 API Key）即可调用的探测端点：<c>/control/danger/status</c> 与 <c>/control/whoami</c>。
    /// 它们绕过 EndpointAcl 与危险区门控（只保留 401 校验），且不写入任何审计日志。
    /// </summary>
    public static bool IsAuthOnlyPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string p = path!.Trim();
        return p.Equals(StatusPath, StringComparison.OrdinalIgnoreCase) ||
               p.Equals(WhoAmIPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>路径是否需要走危险区门控（危险区命名空间且不是仅需鉴权的探测端点）。</summary>
    public static bool RequiresGate(string? path) => IsDangerZonePath(path) && !IsAuthOnlyPath(path);

    /// <summary>
    /// 把危险区路径归类到功能分区：files/* → Files，terminal/* → Terminal，recordings/* → Recordings，
    /// plugins/* → Plugins，replays/* → Replays，audit/* → Audit，status → Status。
    /// </summary>
    public static DangerFeature ClassifyPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return DangerFeature.None;
        string p = path!.Trim();
        if (p.Equals(StatusPath, StringComparison.OrdinalIgnoreCase))
            return DangerFeature.Status;
        if (p.StartsWith(PrefixPath + "files/", StringComparison.OrdinalIgnoreCase))
            return DangerFeature.Files;
        if (p.StartsWith(PrefixPath + "terminal/", StringComparison.OrdinalIgnoreCase))
            return DangerFeature.Terminal;
        if (p.StartsWith(PrefixPath + "recordings/", StringComparison.OrdinalIgnoreCase))
            return DangerFeature.Recordings;
        if (p.StartsWith(PrefixPath + "plugins/", StringComparison.OrdinalIgnoreCase))
            return DangerFeature.Plugins;
        if (p.StartsWith(PrefixPath + "replays/", StringComparison.OrdinalIgnoreCase))
            return DangerFeature.Replays;
        if (p.StartsWith(PrefixPath + "audit/", StringComparison.OrdinalIgnoreCase))
            return DangerFeature.Audit;
        return DangerFeature.None;
    }

    /// <summary>
    /// 带子开关的完整判定：401 → 404 danger_zone_disabled → 403 danger_zone_tls_required → 403 danger_zone_root_required
    /// → 404 danger_files_disabled / danger_terminal_disabled / danger_recordings_disabled / danger_plugins_disabled / danger_replays_disabled
    /// （子开关仅在总开关开启时有意义，审计端点只受总开关控制）。
    /// </summary>
    public static DangerZoneDecision EvaluateForPath(
        string? path,
        bool authenticated,
        bool dangerZoneEnabled,
        bool filesEnabled,
        bool terminalEnabled,
        bool recordingsEnabled,
        bool pluginsEnabled,
        bool replaysEnabled,
        bool isNativeTls,
        bool isRoot)
    {
        DangerZoneDecision basic = Evaluate(authenticated, dangerZoneEnabled, isNativeTls, isRoot);
        if (!basic.Allowed)
            return basic;

        switch (ClassifyPath(path))
        {
            case DangerFeature.Files when !filesEnabled:
                return new DangerZoneDecision(false, 404, Localization.CodeDangerFilesDisabled, Localization.DangerFilesDisabled);
            case DangerFeature.Terminal when !terminalEnabled:
                return new DangerZoneDecision(false, 404, Localization.CodeDangerTerminalDisabled, Localization.DangerTerminalDisabled);
            case DangerFeature.Recordings when !recordingsEnabled:
                return new DangerZoneDecision(false, 404, Localization.CodeDangerRecordingsDisabled, Localization.DangerRecordingsDisabled);
            case DangerFeature.Plugins when !pluginsEnabled:
                return new DangerZoneDecision(false, 404, Localization.CodeDangerPluginsDisabled, Localization.DangerPluginsDisabled);
            case DangerFeature.Replays when !replaysEnabled:
                return new DangerZoneDecision(false, 404, Localization.CodeDangerReplaysDisabled, Localization.DangerReplaysDisabled);
            default:
                return basic;
        }
    }
}
