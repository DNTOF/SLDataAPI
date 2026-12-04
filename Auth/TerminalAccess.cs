// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Services;

namespace SLDataAPI.Auth;

/// <summary>
/// 远程系统终端的权限门控（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 安全铁律：
///   1. 终端端点只允许创建时固定为 <c>admin</c> 模板的 API Key 访问；
///   2. <c>duty</c>（及任何非 <c>admin</c>）模板的 Key 一律 403 <c>forbidden</c>，
///      即使管理员手工在 <c>apikey.config</c> 中给该 Key 写了 <c>endpoints_override</c> 或 <c>all_control_true</c> 也绝不放行；
///   3. 在确认为 <c>admin</c> 模板后，仍尊重 <see cref="EndpointAcl"/> 的路径匹配（便于管理员对单把 admin Key 显式收窄并禁用终端）。
/// </summary>
public static class TerminalAccess
{
    public const string PrefixPath = "/control/terminal/";
    public const string ExecPath = "/control/terminal/exec";
    public const string WsPath = "/control/terminal/ws";

    public static string AdminOnlyMessage =>
        Localization.T(
            "API Key 未授权：远程终端仅允许 admin Key 访问",
            "API key is not authorized: remote terminal only allows admin keys");

    /// <summary>路径是否属于远程终端命名空间（/control/terminal 或 /control/terminal/*）。</summary>
    public static bool IsTerminalEndpoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string p = path!.Trim();
        return p.Equals("/control/terminal", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith(PrefixPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Key 模板是否为 admin（忽略首尾空白与大小写）。</summary>
    public static bool IsAdminTemplate(string? template) =>
        !string.IsNullOrWhiteSpace(template) &&
        string.Equals(template!.Trim(), "admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 校验主体是否允许访问指定终端端点：先硬检 <c>template == admin</c>，再检端点 ACL 写权限。
    /// 拒绝时返回统一 <c>forbidden</c> 错误码与本地化消息。
    /// </summary>
    public static bool IsAuthorized(
        string? template,
        IReadOnlyDictionary<string, EndpointGrant>? grants,
        string path,
        out string errorMessage,
        out string errorCode)
    {
        if (!IsAdminTemplate(template))
        {
            errorMessage = AdminOnlyMessage;
            errorCode = Localization.CodeForbidden;
            return false;
        }

        string normalizedPath = string.IsNullOrWhiteSpace(path) ? ExecPath : path.Trim();
        if (grants == null || !EndpointAcl.IsAllowed(grants, normalizedPath, wantWrite: true))
        {
            errorMessage = Localization.Forbidden;
            errorCode = Localization.CodeForbidden;
            return false;
        }

        errorMessage = "";
        errorCode = "";
        return true;
    }
}
