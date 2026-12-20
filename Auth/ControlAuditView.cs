// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Text.RegularExpressions;

namespace SLDataAPI.Auth;

/// <summary>
/// 控制审计列表的查看策略：
///   - <c>duty</c> / <c>admin</c> 仅能看到自己的条目（<c>actor == own key id</c>，<c>scope: "self"</c>），且响应中省略 <c>ip</c> 字段；
///   - <c>root</c> 可查看全部条目（<c>scope: "all"</c>）并包含 <c>ip</c> 字段；
///   - 落盘与回显时顺带打码已知密钥形态（含 <c>sld_root_</c>）。
/// 纯字符串逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接。
/// </summary>
public static class ControlAuditView
{
    public const string RedactedBody = "[redacted]";
    public const string ScopeAll = "all";
    public const string ScopeSelf = "self";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex ApiKeyBlob = new Regex(
        @"sld_(?:live|duty|root)_[A-Za-z0-9_-]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex BearerBlob = new Regex(
        @"(?i)Bearer\s+\S+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex BasicAuthBlob = new Regex(
        @"(?i)(?:Authorization\s*[:=]\s*)?Basic\s+[A-Za-z0-9+/=_-]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex HeaderSecretBlob = new Regex(
        @"(?i)\b(X-(?:SLDataAPI|DNTOF-Voice)-(?:Key|Token)\s*[:=]\s*)(?!sld_\*\*\*|(?:\*\*\*))[^\s""'\\;,}]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex SecretJsonField = new Regex(
        @"(?i)(""(?:password|passwd|passphrase|tls_password|token|verify_token|api_key|control_token|webdav_password|authorization|x-sldataapi-key|x-dntof-voice-key|access_token|refresh_token|auth_token|client_secret|secret|private_key)""\s*:\s*)""(?:\\.|[^""\\])*""",
        RegexOptions.Compiled,
        RegexTimeout);

    /// <summary>是否具备全量审计查看权限（仅 root；admin 与 duty 均为 self 视图）。</summary>
    public static bool IsPrivilegedViewer(string? template) =>
        RootKeyPolicy.IsRootTemplate(template);

    /// <summary>返回 /control/audit/list 的 scope 标识：root 为 "all"，admin / duty 为 "self"。</summary>
    public static string ScopeForViewer(string? viewerTemplate) =>
        IsPrivilegedViewer(viewerTemplate) ? ScopeAll : ScopeSelf;

    /// <summary>条目是否属于常规控制审计（排除危险区路径与终端审计条目，确保 /control/audit/list 永不混入危险区或终端记录）。</summary>
    public static bool IsControlAuditEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return true;

        string ep = endpoint!.Trim();
        if (ep.Equals("/control/danger", StringComparison.OrdinalIgnoreCase) ||
            ep.StartsWith("/control/danger/", StringComparison.OrdinalIgnoreCase))
            return false;
        if (ep.StartsWith("terminal:", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    /// <summary>查看者是否可看到该条审计记录本身（root 看全量，admin / duty 仅看自己）。</summary>
    public static bool CanSeeEntry(string? entryActor, string? viewerId, string? viewerTemplate)
    {
        if (IsPrivilegedViewer(viewerTemplate))
            return true;
        if (string.IsNullOrWhiteSpace(viewerId) || string.IsNullOrWhiteSpace(entryActor))
            return false;
        return string.Equals(entryActor!.Trim(), viewerId!.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>响应条目中是否应包含 ip 字段（仅 root 包含，admin / duty 一律省略）。</summary>
    public static bool CanSeeIp(string? viewerTemplate) =>
        IsPrivilegedViewer(viewerTemplate);

    /// <summary>root 看全量请求体；其他人仅能看自己条目的请求体。</summary>
    public static bool CanSeeBody(string? entryActor, string? viewerId, string? viewerTemplate) =>
        CanSeeEntry(entryActor, viewerId, viewerTemplate);

    public static string BodyForViewer(string? body, string? entryActor, string? viewerId, string? viewerTemplate)
    {
        string redacted = RedactSecrets(body);
        return CanSeeBody(entryActor, viewerId, viewerTemplate) ? redacted : RedactedBody;
    }

    /// <summary>落盘/回显前打码常见密钥形态；脱敏异常（如正则超时）时按 fail-closed 返回 <see cref="RedactedBody"/>。</summary>
    public static string RedactSecrets(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? "";
        try
        {
            string s = ApiKeyBlob.Replace(text!, "sld_***");
            s = BearerBlob.Replace(s, "Bearer ***");
            s = BasicAuthBlob.Replace(s, "Basic ***");
            s = HeaderSecretBlob.Replace(s, "$1***");
            s = SecretJsonField.Replace(s, "$1\"***\"");
            return s;
        }
        catch
        {
            return RedactedBody;
        }
    }
}
