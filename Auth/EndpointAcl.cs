// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SLDataAPI.Auth;

/// <summary>
/// 端点授权值：bool 全开/全关，或 read/write 分离。
/// 纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接。
/// </summary>
public sealed class EndpointGrant
{
    public bool? Allow { get; }
    public bool? Read { get; }
    public bool? Write { get; }

    private EndpointGrant(bool? allow, bool? read, bool? write)
    {
        Allow = allow;
        Read = read;
        Write = write;
    }

    public static EndpointGrant FromBool(bool allow) => new EndpointGrant(allow, null, null);

    public static EndpointGrant FromReadWrite(bool read, bool write) =>
        new EndpointGrant(null, read, write);

    /// <summary>解析 YAML/字典中的端点值：bool、或含 read/write 的对象。</summary>
    public static bool TryParse(object? raw, out EndpointGrant grant)
    {
        grant = FromBool(false);
        if (raw == null) return false;

        if (raw is bool b)
        {
            grant = FromBool(b);
            return true;
        }

        if (raw is string s)
        {
            if (bool.TryParse(s, out bool sb))
            {
                grant = FromBool(sb);
                return true;
            }
            return false;
        }

        if (raw is IDictionary<string, object> dict)
        {
            bool? read = null, write = null;
            if (dict.TryGetValue("read", out var r)) read = CoerceBool(r);
            if (dict.TryGetValue("write", out var w)) write = CoerceBool(w);
            if (read == null && dict.TryGetValue("Read", out r)) read = CoerceBool(r);
            if (write == null && dict.TryGetValue("Write", out w)) write = CoerceBool(w);
            if (read == null && write == null) return false;
            grant = FromReadWrite(read ?? false, write ?? false);
            return true;
        }

        if (raw is System.Collections.IDictionary idict)
        {
            bool? read = null, write = null;
            foreach (System.Collections.DictionaryEntry e in idict)
            {
                string? k = e.Key?.ToString();
                if (k == null) continue;
                if (string.Equals(k, "read", StringComparison.OrdinalIgnoreCase))
                    read = CoerceBool(e.Value);
                else if (string.Equals(k, "write", StringComparison.OrdinalIgnoreCase))
                    write = CoerceBool(e.Value);
            }
            if (read == null && write == null) return false;
            grant = FromReadWrite(read ?? false, write ?? false);
            return true;
        }

        return false;
    }

    private static bool? CoerceBool(object? v)
    {
        if (v is bool b) return b;
        if (v is string s && bool.TryParse(s, out bool sb)) return sb;
        return null;
    }

    /// <summary>wantWrite=true 时要求写权限；false 时要求读权限（bool true 视为读写皆可）。</summary>
    public bool Permits(bool wantWrite)
    {
        if (Allow.HasValue) return Allow.Value;
        if (wantWrite) return Write == true;
        return Read == true;
    }
}

/// <summary>API Key 指纹与端点 ACL（最长前缀 + 模板合并）。无外部依赖。</summary>
public static class EndpointAcl
{
    public const string AllControlTrue = "all_control_true";

    /// <summary>内部 root 全通哨兵键（永不接受来自 YAML 模板或 endpoints_override 的注入）。</summary>
    private const string RootWildcardGrantKey = "\0root";

    /// <summary>
    /// apikey.config 端点目录格式版本。缺省（旧文件）= 1；新生成 / 保存的文件写 endpoint_catalog_version: 2。
    /// 版本 &lt; 2 的文件会把已知的旧占位默认值迁移为当前默认值（见 LegacyPlaceholderDefaults）。
    /// </summary>
    public const int CurrentCatalogVersion = 2;

    /// <summary>
    /// 旧版本因“端点未实现（501 占位）”而写进 endpoint_catalog 的默认值。端点实现后，旧文件中的该值不代表管理员意图，
    /// 加载时迁移为当前 DefaultCatalog 值。只列确知的占位项。
    /// </summary>
    public static IReadOnlyDictionary<string, bool> LegacyPlaceholderDefaults { get; } =
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["/control/player/inventory"] = false,
        };

    /// <summary>
    /// 迁移旧占位默认值（只改 endpoint_catalog 中与占位值完全相同的项；其他条目、模板、per-key override 一律不动）。
    /// catalogVersion &gt;= CurrentCatalogVersion 时不迁移（管理员在新格式文件里显式写 false 会被尊重）。
    /// 返回被迁移的键。
    /// </summary>
    public static List<string> MigrateLegacyCatalog(IDictionary<string, bool> catalog, int catalogVersion)
    {
        var migrated = new List<string>();
        if (catalog == null || catalogVersion >= CurrentCatalogVersion)
            return migrated;
        foreach (var kv in LegacyPlaceholderDefaults)
        {
            if (!catalog.TryGetValue(kv.Key, out bool current) || current != kv.Value) continue;
            if (!DefaultCatalog.TryGetValue(kv.Key, out bool now) || now == current) continue;
            catalog[kv.Key] = now;
            migrated.Add(kv.Key);
        }
        return migrated;
    }

    /// <summary>内置端点目录（与契约 §3.1 / §4.2 对齐）。</summary>
    public static IReadOnlyDictionary<string, bool> DefaultCatalog { get; } =
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["/control/player/data"] = true,
            ["/control/player/role"] = true,
            ["/control/player/effects"] = true,
            ["/control/player/inventory"] = true,
            ["/control/player/candy"] = true,
            ["/control/moderation/"] = true,
            ["/control/admin/"] = true,
            ["/control/broadcast"] = true,
            ["/control/staffchat"] = true,
            ["/control/round/"] = true,
            ["/control/round"] = true,
            ["/control/dummies/"] = true,
            ["/control/map/"] = true,
            ["/control/cassie"] = true,
            ["/control/console/"] = false,
            ["/control/plugins"] = false,
            ["/control/plugins/"] = false,
            ["/control/files/"] = false,
            // 适配插件写操作：默认拒绝，admin / all_control_true 也不自动授予，须 endpoints_override 显式放开
            ["/control/adapted/"] = false,
            ["/control/logs"] = true,
            ["/control/logs/status"] = true,
            ["/control/reports"] = true,
            ["/control/audit/list"] = true,
            ["voice:/ws"] = true,
            ["voice:/status"] = true,
            ["ws:subscribe_events"] = true,
        };

    /// <summary>值班模板默认端点表。</summary>
    public static IReadOnlyDictionary<string, EndpointGrant> DutyDefaults { get; } =
        new Dictionary<string, EndpointGrant>(StringComparer.Ordinal)
        {
            ["/control/player/data"] = EndpointGrant.FromReadWrite(true, false),
            ["/control/map/"] = EndpointGrant.FromReadWrite(true, false),
            ["/control/round/"] = EndpointGrant.FromReadWrite(true, false),
            ["/control/round"] = EndpointGrant.FromReadWrite(true, false),
            ["/control/logs"] = EndpointGrant.FromBool(true),
            ["/control/logs/status"] = EndpointGrant.FromReadWrite(true, false),
            // 值班不得默认可读全量审计（含其他 Key 的踢人/封禁/控制台/文件请求体）
            ["/control/audit/list"] = EndpointGrant.FromBool(false),
            ["ws:subscribe_events"] = EndpointGrant.FromBool(true),
            ["voice:/ws"] = EndpointGrant.FromBool(false),
            ["voice:/status"] = EndpointGrant.FromBool(false),
            ["/control/moderation/"] = EndpointGrant.FromBool(false),
            ["/control/admin/"] = EndpointGrant.FromBool(false),
            ["/control/cassie"] = EndpointGrant.FromBool(false),
            ["/control/console/"] = EndpointGrant.FromBool(false),
            ["/control/plugins"] = EndpointGrant.FromBool(false),
            ["/control/plugins/"] = EndpointGrant.FromBool(false),
            ["/control/files/"] = EndpointGrant.FromBool(false),
            ["/control/adapted/"] = EndpointGrant.FromBool(false),
            ["/control/reports"] = EndpointGrant.FromBool(false),
            ["/control/broadcast"] = EndpointGrant.FromBool(false),
            ["/control/staffchat"] = EndpointGrant.FromBool(false),
            ["/control/player/role"] = EndpointGrant.FromBool(false),
            ["/control/player/effects"] = EndpointGrant.FromBool(false),
            ["/control/player/inventory"] = EndpointGrant.FromBool(false),
            ["/control/player/candy"] = EndpointGrant.FromBool(false),
            ["/control/dummies/"] = EndpointGrant.FromBool(false),
        };

    /// <summary>SHA-256 指纹，格式 sha256:hexlowercase。</summary>
    public static string Fingerprint(string plaintext)
    {
        plaintext ??= string.Empty;
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(plaintext));
        var sb = new StringBuilder(hash.Length * 2 + 7);
        sb.Append("sha256:");
        foreach (byte b in hash)
            sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    /// <summary>
    /// 合并模板端点与 keys[].endpoints_override（覆盖优先）。
    /// templateName: duty | admin；admin（含 all_control_true）按 catalog 展开——
    /// 目录里标 true 的端点授予，标 false 的不自动授予（再被 override 裁剪或显式放开）。
    /// </summary>
    public static Dictionary<string, EndpointGrant> MergeEffective(
        string templateName,
        IDictionary<string, object>? templateEndpoints,
        IDictionary<string, object>? endpointsOverride,
        IDictionary<string, bool>? catalog = null)
    {
        var result = new Dictionary<string, EndpointGrant>(StringComparer.Ordinal);
        string tmpl = (templateName ?? "").Trim().ToLowerInvariant();
        var cat = catalog != null
            ? new Dictionary<string, bool>(catalog.ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.Ordinal)
            : DefaultCatalog.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        if (RootKeyPolicy.IsRootTemplate(tmpl))
        {
            // root 权限固定全开，完全忽略模板重定义、catalog 与 endpoints_override
            result[RootWildcardGrantKey] = EndpointGrant.FromBool(true);
            return result;
        }

        if (tmpl == "admin")
        {
            if (IsAllControlTrueOnly(templateEndpoints))
            {
                ApplyCatalog(result, cat);
            }
            else if (templateEndpoints != null && templateEndpoints.Count > 0)
            {
                foreach (var kv in templateEndpoints)
                {
                    if (kv.Key == RootWildcardGrantKey) continue;
                    if (kv.Value is string sv &&
                        string.Equals(sv, AllControlTrue, StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyCatalog(result, cat);
                    }
                    else if (EndpointGrant.TryParse(kv.Value, out var g))
                    {
                        result[kv.Key] = g;
                    }
                }
            }
            else
            {
                ApplyCatalog(result, cat);
            }
        }
        else
        {
            foreach (var kv in DutyDefaults)
                result[kv.Key] = kv.Value;

            if (templateEndpoints != null)
            {
                foreach (var kv in templateEndpoints)
                {
                    if (kv.Key == RootWildcardGrantKey) continue;
                    if (kv.Value is string sv &&
                        string.Equals(sv, AllControlTrue, StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyCatalog(result, cat);
                        continue;
                    }
                    if (EndpointGrant.TryParse(kv.Value, out var g))
                        result[kv.Key] = g;
                }
            }
        }

        if (endpointsOverride != null)
        {
            foreach (var kv in endpointsOverride)
            {
                if (kv.Key == RootWildcardGrantKey) continue;
                if (EndpointGrant.TryParse(kv.Value, out var g))
                    result[kv.Key] = g;
            }
        }

        return result;
    }

    /// <summary>
    /// 按端点目录展开模板：尊重目录里的 bool 值。
    /// 标 false 的条目（如 /control/console/、/control/plugins、/control/files/）不随
    /// admin / all_control_true 自动授予——"控制面全开"不等于"把远程控制台和文件读写也一并交出去"；
    /// 确有需要时仍可用 keys[].endpoints_override 对单把 Key 显式放开。
    /// </summary>
    private static void ApplyCatalog(Dictionary<string, EndpointGrant> result, IDictionary<string, bool> catalog)
    {
        foreach (var kv in catalog)
            result[kv.Key] = EndpointGrant.FromBool(kv.Value);
    }

    private static bool IsAllControlTrueOnly(IDictionary<string, object>? endpoints)
    {
        if (endpoints == null || endpoints.Count == 0) return true;
        if (endpoints.Count == 1)
        {
            var only = endpoints.First().Value;
            if (only is string sv &&
                string.Equals(sv, AllControlTrue, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 校验 ACL 路径是否规范：拒绝空值、空白/控制字符、反斜杠、百分号编码、查询/片段符、空段（<c>//</c>）以及 <c>.</c>/<c>..</c> 路径穿越段。
    /// 允许末尾单斜杠（用于前缀规则探针如 <c>/control/map/</c>）及非路径资源标识（如 <c>voice:/ws</c>、<c>ws:subscribe_events</c>）。
    /// </summary>
    public static bool IsCanonicalAclPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        string p = path!;
        for (int i = 0; i < p.Length; i++)
        {
            char c = p[i];
            if (c <= 0x20 || c == 0x7F || c == '\\' || c == '%' || c == '?' || c == '#')
                return false;
        }

        if (p.IndexOf("//", StringComparison.Ordinal) >= 0)
            return false;

        if (p[0] == '/')
        {
            string body = p.Length > 1 && p[p.Length - 1] == '/' ? p.Substring(1, p.Length - 2) : p.Substring(1);
            if (body.Length == 0)
                return false;
            string[] segs = body.Split('/');
            for (int i = 0; i < segs.Length; i++)
            {
                string seg = segs[i];
                if (seg.Length == 0 || seg == "." || seg == "..")
                    return false;
            }
            return true;
        }

        // 非 '/' 开头仅允许形如 "voice:/ws" / "ws:subscribe_events" 的命名空间伪资源，拒绝普通相对路径
        int colon = p.IndexOf(':');
        if (colon <= 0 || colon == p.Length - 1)
            return false;
        for (int i = 0; i < colon; i++)
        {
            char c = p[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') || c == '_' || c == '-';
            if (!ok)
                return false;
        }
        string tail = p.Substring(colon + 1);
        string[] tailSegs = tail.TrimStart('/').Split('/');
        for (int i = 0; i < tailSegs.Length; i++)
        {
            if (tailSegs[i] == "." || tailSegs[i] == "..")
                return false;
        }
        return true;
    }

    /// <summary>
    /// 最长前缀匹配（忽略大小写，拒绝非规范/穿越/编码路径）。键以 / 结尾：前缀匹配；否则精确匹配。
    /// 同长度规则冲突时按 fail-closed 拒绝优先；未命中 → 拒绝。
    /// </summary>
    public static bool IsAllowed(IReadOnlyDictionary<string, EndpointGrant> grants, string path, bool wantWrite)
    {
        if (grants == null || !IsCanonicalAclPath(path))
            return false;

        if (grants.TryGetValue(RootWildcardGrantKey, out var rootGrant))
            return rootGrant.Permits(wantWrite);

        int bestLen = -1;
        bool bestMatched = false;
        bool bestPermitted = false;

        foreach (var kv in grants)
        {
            string key = kv.Key;
            if (string.IsNullOrEmpty(key) || key == RootWildcardGrantKey) continue;
            if (!PathMatches(key, path)) continue;
            bool permitted = kv.Value != null && kv.Value.Permits(wantWrite);
            if (key.Length > bestLen)
            {
                bestLen = key.Length;
                bestMatched = true;
                bestPermitted = permitted;
            }
            else if (key.Length == bestLen && !permitted)
            {
                // 同长度规则冲突（如大小写不同重复键）：fail-closed 拒绝优先
                bestPermitted = false;
            }
        }

        return bestMatched && bestPermitted;
    }

    public static bool PathMatches(string key, string path)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(path))
            return false;

        // 以 / 结尾 = 前缀规则；否则仅精确匹配（显式 path）；统一忽略大小写防止通过大写绕过 deny 覆盖
        if (key.EndsWith("/", StringComparison.Ordinal))
            return path.StartsWith(key, StringComparison.OrdinalIgnoreCase) ||
                   (path + "/").Equals(key, StringComparison.OrdinalIgnoreCase);

        return path.Equals(key, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 根据控制路径与请求体判断本次是否为写操作（与审计只读判定互补）。
    /// 判定失败按写处理（保守）。14.x 与 15.0 按编译目标自动区分仅 15.0 开放的只读子动作。
    /// </summary>
    public static bool IsWriteOperation(string path, string? body)
    {
        return IsWriteOperation(path, body, scpsl15: true);
    }

    /// <summary>
    /// 纯逻辑写操作判定（显式传入 <paramref name="scpsl15"/> 以便双版本矩阵单元测试）。
    /// 在 14.x（<paramref name="scpsl15"/> 为 false）下，<c>/control/cassie</c> 不支持 <c>action=status</c>、
    /// <c>/control/admin/outline</c> 与 <c>/control/admin/display</c> 未注册，一律保守视为写操作，防止越权绕过。
    /// 若请求体非空但无法通过严格 JSON 顶层对象扫描，所有端点一律默认按写处理（fail-closed）。
    /// </summary>
    public static bool IsWriteOperation(string path, string? body, bool scpsl15)
    {
        try
        {
            if (!IsCanonicalAclPath(path))
                return true;

            body ??= "";
            Dictionary<string, JsonTopLevelValue>? props = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                if (!TryScanTopLevelObject(body, out props))
                    return true;
            }

            string normalizedPath = path.ToLowerInvariant();
            switch (normalizedPath)
            {
                case "/control/map/layout":
                case "/control/map/export":
                case "/control/moderation/ban_list":
                case "/control/logs":
                case "/control/logs/status":
                case "/control/files/list":
                case "/control/files/read":
                case "/control/files/stat":       // file_root_ws
                case "/control/files/read_chunk": // file_root_ws
                case "/control/audit/list":
                case "voice:/status":
                case "voice:/ws":
                case "ws:subscribe_events":
                    return false;

                case "/control/map/seed":
                case "/control/map/status":
                    return false;

                case "/control/player/inventory":
                {
                    TryExtractActionString(props, out string? act, out bool nonStringAction);
                    if (nonStringAction) return true;
                    return !(string.IsNullOrWhiteSpace(act) ||
                             string.Equals(act!.Trim(), "list", StringComparison.OrdinalIgnoreCase));
                }

                case "/control/dummies":
                    return !BodyActionEquals(props, "list");

                case "/control/map/facility":
                    return true;

                case "/control/reports":
                    return !BodyActionEquals(props, "list");

                case "/control/admin/state":
                    return BodyHasAny(props, "godmode", "bypass", "health", "intercom");

                case "/control/admin/outline":
                    return !scpsl15 || !BodyActionEquals(props, "list");

                case "/control/admin/display":
                    return !scpsl15 || !BodyActionEquals(props, "list");

                case "/control/cassie":
                    return !scpsl15 || !BodyActionEquals(props, "status");

                case "/control/player/data":
                {
                    TryExtractActionString(props, out string? act, out bool nonStringAction);
                    if (nonStringAction) return true;
                    string? trimmed = act?.Trim();
                    return string.Equals(trimmed, "write", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(trimmed, "set", StringComparison.OrdinalIgnoreCase) ||
                           BodyHasAny(props, "set_role", "patch");
                }

                case "/control/round/wave":
                    return !BodyActionEquals(props, "status");

                case "/control/plugins":
                {
                    TryExtractActionString(props, out string? act, out bool nonStringAction);
                    if (nonStringAction) return true;
                    return !(string.IsNullOrWhiteSpace(act) ||
                             string.Equals(act!.Trim(), "list", StringComparison.OrdinalIgnoreCase));
                }

                case "/control/plugins/slplayer":
                {
                    TryExtractActionString(props, out string? rawAct, out bool nonStringAction);
                    if (nonStringAction) return true;
                    string? act = rawAct?.Trim();
                    if (string.IsNullOrWhiteSpace(act)) return false;
                    return !string.Equals(act, "status", StringComparison.OrdinalIgnoreCase) &&
                           !string.Equals(act, "list", StringComparison.OrdinalIgnoreCase);
                }

                default:
                    return true;
            }
        }
        catch
        {
            return true;
        }
    }

    private static bool BodyActionEquals(Dictionary<string, JsonTopLevelValue>? props, string action)
    {
        if (!TryExtractActionString(props, out string? a, out bool nonStringAction) || nonStringAction || a == null)
            return false;
        return string.Equals(a.Trim(), action, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 仅检查已解析的顶层 JSON 属性：若给定任意键出现且值非 <c>null</c> 返回 <c>true</c>。
    /// </summary>
    private static bool BodyHasAny(Dictionary<string, JsonTopLevelValue>? props, params string[] fields)
    {
        if (props == null) return false;

        foreach (var f in fields)
        {
            if (props.TryGetValue(f, out var val) && !val.IsNull)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 提取顶层 <c>action</c> 字符串。
    /// 若 <c>action</c> 存在且为非 <c>null</c> 的非字符串值（数字/布尔/对象/数组），将 <paramref name="nonStringAction"/> 置为 true，
    /// 调用方据此 fail-closed 按写处理，防止非常规类型绕过缺省只读端点。
    /// </summary>
    private static bool TryExtractActionString(
        Dictionary<string, JsonTopLevelValue>? props,
        out string? action,
        out bool nonStringAction)
    {
        action = null;
        nonStringAction = false;
        if (props == null) return false;
        if (!props.TryGetValue("action", out var val) || val.IsNull)
            return false;

        if (val.StringValue == null)
        {
            nonStringAction = true;
            return false;
        }

        action = val.StringValue;
        return true;
    }

    private readonly struct JsonTopLevelValue
    {
        public readonly bool IsNull;
        public readonly string? StringValue;

        public JsonTopLevelValue(bool isNull, string? stringValue)
        {
            IsNull = isNull;
            StringValue = stringValue;
        }
    }

    private const int MaxJsonScanDepth = 64;

    /// <summary>
    /// 零外部依赖的严格 RFC 8259 JSON 顶层对象键值扫描器（仅提取顶层属性，递归严格校验嵌套对象/数组与转义字符串）；
    /// 任何非标准语法（单引号、无引号键、注释、尾随逗号、尾随 NUL/杂字符、非对象根）均返回 false；
    /// 同名键若重复出现以最后一次为准（与 Newtonsoft.Json 解析器行为一致）。
    /// </summary>
    private static bool TryScanTopLevelObject(string json, out Dictionary<string, JsonTopLevelValue> props)
    {
        props = new Dictionary<string, JsonTopLevelValue>(StringComparer.OrdinalIgnoreCase);
        var exactKeyByFold = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        int len = json.Length;
        SkipWs(json, ref i);
        if (i >= len || json[i] != '{')
            return false;
        i++; // skip '{'

        SkipWs(json, ref i);
        if (i >= len) return false;
        if (json[i] == '}')
        {
            i++;
            SkipWs(json, ref i);
            return i == len;
        }

        while (true)
        {
            SkipWs(json, ref i);
            if (i >= len) return false;

            if (!TryReadJsonString(json, ref i, out string key))
                return false;

            // 拒绝仅大小写不同的顶层重复键（如 "action" 与 "ACTION"），消除大小写敏感与不敏感解析器差异
            if (exactKeyByFold.TryGetValue(key, out string? prevExact))
            {
                if (!string.Equals(prevExact, key, StringComparison.Ordinal))
                    return false;
            }
            else
            {
                exactKeyByFold[key] = key;
            }

            SkipWs(json, ref i);
            if (i >= len || json[i] != ':')
                return false;
            i++; // skip ':'

            SkipWs(json, ref i);
            if (i >= len) return false;

            char c = json[i];
            if (c == '"')
            {
                if (!TryReadJsonString(json, ref i, out string strVal))
                    return false;
                props[key] = new JsonTopLevelValue(isNull: false, strVal);
            }
            else if (c == '{' || c == '[')
            {
                if (!SkipJsonValue(json, ref i, depth: 1))
                    return false;
                props[key] = new JsonTopLevelValue(isNull: false, null);
            }
            else
            {
                if (!TrySkipJsonPrimitive(json, ref i, out bool isNull))
                    return false;
                // 非字符串原语（true/false/数字/null）绝不写入 StringValue，防止未加引号标识符被误当动作字符串
                props[key] = new JsonTopLevelValue(isNull, null);
            }

            SkipWs(json, ref i);
            if (i >= len) return false;
            if (json[i] == ',')
            {
                i++;
                // 严格禁止尾随逗号（逗号后必须紧跟下一个键）
                continue;
            }
            if (json[i] == '}')
            {
                i++;
                SkipWs(json, ref i);
                return i == len;
            }
            return false;
        }
    }

    private static bool TrySkipJsonPrimitive(string json, ref int i, out bool isNull)
    {
        isNull = false;
        int len = json.Length;
        int start = i;
        while (i < len && json[i] is not (',' or '}' or ']' or ' ' or '\r' or '\n' or '\t'))
            i++;
        if (i == start) return false;
        string raw = json.Substring(start, i - start);
        return IsValidJsonPrimitive(raw, out isNull);
    }

    private static bool IsValidJsonPrimitive(string token, out bool isNull)
    {
        isNull = false;
        if (string.Equals(token, "null", StringComparison.Ordinal))
        {
            isNull = true;
            return true;
        }
        if (string.Equals(token, "true", StringComparison.Ordinal) ||
            string.Equals(token, "false", StringComparison.Ordinal))
            return true;

        return IsStrictRfc8259Number(token);
    }

    private static bool IsStrictRfc8259Number(string token)
    {
        if (string.IsNullOrEmpty(token))
            return false;

        int i = 0;
        int len = token.Length;
        if (token[i] == '-')
        {
            i++;
            if (i >= len) return false;
        }

        if (token[i] == '0')
        {
            i++;
        }
        else if (token[i] >= '1' && token[i] <= '9')
        {
            i++;
            while (i < len && token[i] >= '0' && token[i] <= '9')
                i++;
        }
        else
        {
            return false;
        }

        if (i < len && token[i] == '.')
        {
            i++;
            if (i >= len || token[i] < '0' || token[i] > '9')
                return false;
            while (i < len && token[i] >= '0' && token[i] <= '9')
                i++;
        }

        if (i < len && (token[i] == 'e' || token[i] == 'E'))
        {
            i++;
            if (i < len && (token[i] == '+' || token[i] == '-'))
                i++;
            if (i >= len || token[i] < '0' || token[i] > '9')
                return false;
            while (i < len && token[i] >= '0' && token[i] <= '9')
                i++;
        }

        return i == len;
    }

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                i++;
            else
                break;
        }
    }

    private static bool TryReadJsonString(string s, ref int i, out string value)
    {
        value = "";
        if (i >= s.Length || s[i] != '"')
            return false;
        i++; // skip opening quote
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '"')
            {
                value = sb.ToString();
                return true;
            }
            if (c < 0x20)
                return false;
            if (c == '\\')
            {
                if (i >= s.Length) return false;
                char esc = s[i++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) return false;
                        if (int.TryParse(s.Substring(i, 4), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out int codeUnit))
                            sb.Append((char)codeUnit);
                        else
                            return false;
                        i += 4;
                        break;
                    default:
                        return false;
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        return false;
    }

    private static bool SkipJsonValue(string s, ref int i, int depth)
    {
        if (depth > MaxJsonScanDepth)
            return false;

        SkipWs(s, ref i);
        if (i >= s.Length) return false;

        char c = s[i];
        if (c == '"')
            return TryReadJsonString(s, ref i, out _);

        if (c == '{')
        {
            i++;
            SkipWs(s, ref i);
            if (i >= s.Length) return false;
            if (s[i] == '}')
            {
                i++;
                return true;
            }
            while (true)
            {
                SkipWs(s, ref i);
                if (!TryReadJsonString(s, ref i, out _)) return false;
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') return false;
                i++;
                if (!SkipJsonValue(s, ref i, depth + 1)) return false;
                SkipWs(s, ref i);
                if (i >= s.Length) return false;
                if (s[i] == ',')
                {
                    i++;
                    continue;
                }
                if (s[i] == '}')
                {
                    i++;
                    return true;
                }
                return false;
            }
        }

        if (c == '[')
        {
            i++;
            SkipWs(s, ref i);
            if (i >= s.Length) return false;
            if (s[i] == ']')
            {
                i++;
                return true;
            }
            while (true)
            {
                if (!SkipJsonValue(s, ref i, depth + 1)) return false;
                SkipWs(s, ref i);
                if (i >= s.Length) return false;
                if (s[i] == ',')
                {
                    i++;
                    continue;
                }
                if (s[i] == ']')
                {
                    i++;
                    return true;
                }
                return false;
            }
        }

        return TrySkipJsonPrimitive(s, ref i, out _);
    }
}
