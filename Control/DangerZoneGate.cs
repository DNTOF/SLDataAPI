// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;

namespace SLDataAPI.Control;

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
}
