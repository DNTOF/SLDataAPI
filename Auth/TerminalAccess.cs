// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Control;

namespace SLDataAPI.Auth;

/// <summary>
/// 危险区远程系统终端路径与权限辅助（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 远程终端已迁入危险区（<c>/control/danger/terminal/exec</c> 与 <c>/control/danger/terminal/ws</c>），
/// 旧 <c>/control/terminal/*</c> 路径已移除；权限门控统一由 <see cref="DangerZoneGate"/> 强制为
/// <c>danger_zone_enabled=true</c> + SLDataAPI 原生 TLS + <c>root</c> API Key。
/// </summary>
public static class TerminalAccess
{
    public const string PrefixPath = "/control/danger/terminal/";
    public const string ExecPath = "/control/danger/terminal/exec";
    public const string WsPath = "/control/danger/terminal/ws";

    /// <summary>路径是否属于危险区远程终端命名空间（/control/danger/terminal 或 /control/danger/terminal/*）。</summary>
    public static bool IsTerminalEndpoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string p = path!.Trim();
        return p.Equals("/control/danger/terminal", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith(PrefixPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Key 模板是否为 root（忽略首尾空白与大小写）。</summary>
    public static bool IsRootTemplate(string? template) =>
        RootKeyPolicy.IsRootTemplate(template);

    /// <summary>按危险区统一门控校验已鉴权主体是否允许访问远程终端。</summary>
    public static DangerZoneDecision EvaluateAccess(
        bool authenticated,
        bool dangerZoneEnabled,
        bool isNativeTls,
        string? template) =>
        DangerZoneGate.Evaluate(authenticated, dangerZoneEnabled, isNativeTls, IsRootTemplate(template));
}
