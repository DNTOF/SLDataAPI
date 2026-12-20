// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using SLDataAPI.Services;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SLDataAPI.Auth;

/// <summary>apikey.config 中单把 Key 的落盘记录（永不存明文）。</summary>
public sealed class ApiKeyRecord
{
    public string Id { get; set; } = "";
    public string Template { get; set; } = "duty";
    public string Fingerprint { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string? ExpiresAt { get; set; }
    public string Note { get; set; } = "";
    public Dictionary<string, object>? EndpointsOverride { get; set; }
}

/// <summary>
/// API Key 存储与校验（v2.6.0 推出，代号 PEAK）：读写 apikey.config（仅指纹）。
/// 创建时明文仅通过 out 参数回传一次；命令层写入一次性文件，response 不含明文。
/// </summary>
public static class ApiKeyService
{
    private const int ExpirySweepIntervalMs = 5_000;

    private static readonly object Gate = new();
    private static readonly ApiKeyStateStore Store = new();
    private static string _path = "";
    private static List<ApiKeyRecord> _keys = new();
    private static Dictionary<string, object> _templates = new();
    private static Dictionary<string, bool> _catalog = EndpointAcl.DefaultCatalog.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    private static Timer? _expiryTimer;

    /// <summary>单调递增的密钥表版本号（吊销、过期、更新、创建、重载均递增）。</summary>
    public static long Generation => Store.Generation;

    /// <summary>API Key 集合发生变更（吊销、过期、更新、创建、重载）时触发（锁外派发，逐订阅者异常隔离）。</summary>
    public static event Action<ApiKeyChangeEventArgs>? KeysChanged
    {
        add => Store.KeysChanged += value;
        remove => Store.KeysChanged -= value;
    }

    public static string ConfigPath => _path;
    /// <summary>apikey.config 所在目录；一次性明文 txt 也写在这里。</summary>
    public static string ConfigDirectory =>
        string.IsNullOrEmpty(_path) ? "" : (Path.GetDirectoryName(_path) ?? "");
    public static int KeyCount { get { lock (Gate) return _keys.Count; } }
    /// <summary>是否已存在 root Key 记录（供危险区状态探测使用）。</summary>
    public static bool RootKeyExists { get { lock (Gate) return _keys.Any(k => RootKeyPolicy.IsRootRecord(k.Id, k.Template)); } }

    /// <summary>由 Plugin.Enable 调用：配置目录下加载/创建 apikey.config 并启动过期定时巡检。</summary>
    public static void Init(string configDir)
    {
        if (string.IsNullOrWhiteSpace(configDir))
            configDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory", "SLDataAPI");

        try { Directory.CreateDirectory(configDir); } catch { /* 写入失败会在日志可见 */ }
        PathPermissionHardener.TryHardenDirectory(configDir);

        ApiKeyChangeEventArgs ev;
        lock (Gate)
        {
            _path = Path.Combine(configDir, "apikey.config");
            if (!File.Exists(_path))
            {
                WriteDefaultUnlocked();
                Log.Info($"[SLDataAPI] 已创建默认 apikey.config：{_path}");
            }
            else
            {
                PathPermissionHardener.TryHardenSensitiveFile(_path);
            }
            ev = ReloadUnlocked(ApiKeyChangeReason.Initialized);
            EnsureExpiryTimerUnlocked();
        }
        Store.NotifyChanged(ev);
    }

    /// <summary>插件停用时停止过期巡检计时器。</summary>
    public static void Shutdown()
    {
        Timer? timer;
        lock (Gate)
        {
            timer = _expiryTimer;
            _expiryTimer = null;
        }
        try { timer?.Dispose(); } catch { /* 忽略 */ }
    }

    public static void Reload()
    {
        PathPermissionHardener.TryHardenDirectory(ConfigDirectory);
        ApiKeyChangeEventArgs ev;
        lock (Gate)
        {
            PathPermissionHardener.TryHardenSensitiveFile(_path);
            ev = ReloadUnlocked(ApiKeyChangeReason.Reloaded);
        }
        Store.NotifyChanged(ev);
    }

    /// <summary>按精确指纹实时获取当前未过期且活跃的 Key 主体（供 WS 会话实时复验使用）。</summary>
    public static bool TryGetActivePrincipal(string? fingerprint, out ApiKeyPrincipal? principal) =>
        Store.TryGetActivePrincipal(fingerprint, out principal);

    /// <summary>主动扫描过期 Key；若有 Key 到期，递增 Generation 并触发 <see cref="KeysChanged"/>。</summary>
    public static int SweepExpiredKeys() => Store.SweepExpired();

    private static void EnsureExpiryTimerUnlocked()
    {
        if (_expiryTimer != null)
            return;
        _expiryTimer = new Timer(_ =>
        {
            try { Store.SweepExpired(); }
            catch { /* 后台巡检异常忽略 */ }
        }, null, ExpirySweepIntervalMs, ExpirySweepIntervalMs);
    }

    /// <summary>
    /// 从请求头提取 API Key 明文。
    /// 支持 Authorization: Bearer 与 X-SLDataAPI-Key；不再接受 X-Control-Token / ?token= / ?key=。
    /// </summary>
    public static string? ExtractKeyFromHeaders(IDictionary<string, string> headers)
    {
        if (headers == null) return null;

        if (TryGetHeaderValue(headers, "Authorization", out string auth))
        {
            const string bearer = "Bearer ";
            if (auth.StartsWith(bearer, StringComparison.OrdinalIgnoreCase))
            {
                string bearerToken = auth.Substring(bearer.Length).Trim();
                if (bearerToken.Length > 0)
                    return bearerToken;
            }
        }

        if (TryGetHeaderValue(headers, "X-SLDataAPI-Key", out string keyHeader))
        {
            string trimmed = keyHeader.Trim();
            if (trimmed.Length > 0)
                return trimmed;
        }

        return null;
    }

    private static bool TryGetHeaderValue(IDictionary<string, string> headers, string name, out string value)
    {
        if (headers.TryGetValue(name, out value!) && !string.IsNullOrWhiteSpace(value))
            return true;

        foreach (var kv in headers)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(kv.Value))
            {
                value = kv.Value;
                return true;
            }
        }

        value = "";
        return false;
    }

    /// <summary>从原始 HTTP 头文本提取（语音端口用）。</summary>
    public static string? ExtractKeyFromRawHeader(string headerBlock)
    {
        if (string.IsNullOrEmpty(headerBlock)) return null;
        string? bearer = null;
        string? alias = null;
        foreach (var raw in headerBlock.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            int idx = line.IndexOf(':');
            if (idx <= 0) continue;
            string name = line.Substring(0, idx).Trim();
            string value = line.Substring(idx + 1).Trim();
            if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    string token = value.Substring(7).Trim();
                    if (token.Length > 0)
                        bearer = token;
                }
            }
            else if (name.Equals("X-SLDataAPI-Key", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length > 0)
                    alias = value;
            }
        }
        return !string.IsNullOrEmpty(bearer) ? bearer : alias;
    }

    /// <summary>校验明文 Key → 主体。失败 401；权限另检 403。</summary>
    public static bool TryAuthenticate(string ip, string? plaintextKey, out ApiKeyPrincipal? principal, out string error) =>
        TryAuthenticate(ip, plaintextKey, out principal, out error, out _);

    /// <summary>校验明文 Key → 主体，同时返回稳定错误码（不随 language 变化）。</summary>
    public static bool TryAuthenticate(string ip, string? plaintextKey, out ApiKeyPrincipal? principal,
        out string error, out string errorCode)
    {
        principal = null;
        error = "";
        errorCode = "";

        if (Control.ControlAuth.IsControlLocked(ip, out var remaining))
        {
            IpBanService.RecordAuthRejection(ip);
            error = Localization.BF(9,
                Math.Ceiling(remaining.TotalSeconds));
            errorCode = Localization.CodeAuthLocked;
            return false;
        }

        if (string.IsNullOrWhiteSpace(plaintextKey))
        {
            Control.ControlAuth.RegisterControlFailure(ip);
            IpBanService.RecordAuthRejection(ip);
            error = Localization.B(10);
            errorCode = Localization.CodeUnauthorized;
            return false;
        }

        string fp = EndpointAcl.Fingerprint(plaintextKey ?? "");
        if (!Store.TryAuthenticateByFingerprint(fp, out ApiKeyPrincipal? hit, out bool expiredNow) || hit == null)
        {
            Control.ControlAuth.RegisterControlFailure(ip);
            IpBanService.RecordAuthRejection(ip);
            error = expiredNow
                ? Localization.B(11)
                : Localization.B(12);
            errorCode = Localization.CodeUnauthorized;
            return false;
        }

        Control.ControlAuth.ResetControlFailures(ip);
        principal = hit;
        return true;
    }

    /// <summary>创建 Key。明文仅通过 out plaintext 返回一次。远程执行上下文一律拒绝（CLI 另要求本地控制台 sender）。</summary>
    public static bool TryCreate(string id, string template, string? note, out string plaintext, out string error) =>
        TryCreate(id, template, note, out plaintext, out error, out _);

    /// <summary>创建普通 Key（duty / admin），同时输出稳定错误码；root 只能通过 <see cref="TryCreateRoot"/> 创建。</summary>
    public static bool TryCreate(
        string id, string template, string? note,
        out string plaintext, out string error, out string errorCode)
    {
        plaintext = "";
        error = "";
        errorCode = "";
        if (RemoteCommandGuard.RejectIfRemote(out error))
        {
            errorCode = RemoteCommandGuard.RemoteDenyCode;
            return false;
        }
        id = (id ?? "").Trim();
        template = (template ?? "").Trim().ToLowerInvariant();

        if (!RootKeyPolicy.ValidateNormalCreate(id, template, out errorCode, out error))
            return false;

        if (string.IsNullOrEmpty(id) || id.Length > 64 ||
            id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            id.IndexOf(' ') >= 0)
        {
            errorCode = Localization.CodeInvalidArgument;
            error = "id 非法（非空、无空格、无路径非法字符、≤64）";
            return false;
        }

        if (template is not ("duty" or "admin"))
        {
            errorCode = Localization.CodeInvalidArgument;
            error = "template 仅支持 duty 或 admin（root 请使用 sldataapi apikey create-root）";
            return false;
        }

        ApiKeyChangeEventArgs ev;
        lock (Gate)
        {
            if (_keys.Any(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase)))
            {
                errorCode = Localization.CodeConflict;
                error = $"id 已存在: {id}";
                return false;
            }

            string prefix = template == "duty" ? "sld_duty_" : "sld_live_";
            plaintext = prefix + GenerateSecret(24);
            var rec = new ApiKeyRecord
            {
                Id = id,
                Template = template,
                Fingerprint = EndpointAcl.Fingerprint(plaintext),
                CreatedAt = DateTime.UtcNow.ToString("o"),
                Note = note ?? "",
            };
            _keys.Add(rec);
            SaveUnlocked();
            ev = RebuildIndexUnlocked(ApiKeyChangeReason.Created, id);
        }

        Store.NotifyChanged(ev);
        return true;
    }

    /// <summary>
    /// 创建唯一 root Key（id 固定为 root，template 固定为 root，前缀 sld_root_）。
    /// 每台服务器仅允许一把；二次创建返回 code=root_key_exists。远程执行上下文一律拒绝。
    /// </summary>
    public static bool TryCreateRoot(
        string? note, out string plaintext, out string error, out string errorCode)
    {
        plaintext = "";
        error = "";
        errorCode = "";
        if (RemoteCommandGuard.RejectIfRemote(out error))
        {
            errorCode = RemoteCommandGuard.RemoteDenyCode;
            return false;
        }

        ApiKeyChangeEventArgs ev;
        lock (Gate)
        {
            if (!RootKeyPolicy.ValidateCreateRoot(BuildRootSnapshotsUnlocked(), out errorCode, out error))
                return false;

            plaintext = RootKeyPolicy.RootKeyPrefix + GenerateSecret(24);
            var rec = new ApiKeyRecord
            {
                Id = RootKeyPolicy.RootKeyId,
                Template = RootKeyPolicy.RootRole,
                Fingerprint = EndpointAcl.Fingerprint(plaintext),
                CreatedAt = DateTime.UtcNow.ToString("o"),
                Note = note ?? "",
            };
            _keys.Add(rec);
            SaveUnlocked();
            ev = RebuildIndexUnlocked(ApiKeyChangeReason.Created, RootKeyPolicy.RootKeyId);
        }

        Store.NotifyChanged(ev);
        return true;
    }

    public static bool TryRevoke(string id, out string error) =>
        TryRevoke(id, out error, out _);

    public static bool TryRevoke(string id, out string error, out string errorCode)
    {
        error = "";
        errorCode = "";
        if (RemoteCommandGuard.RejectIfRemote(out error))
        {
            errorCode = RemoteCommandGuard.RemoteDenyCode;
            return false;
        }
        id = (id ?? "").Trim();
        ApiKeyChangeEventArgs ev;
        lock (Gate)
        {
            var existing = _keys.FirstOrDefault(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));
            if (!RootKeyPolicy.ValidateRevoke(id, existing?.Template, out errorCode, out error))
                return false;

            int n = _keys.RemoveAll(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));
            if (n == 0)
            {
                errorCode = Localization.CodeNotFound;
                error = $"未找到 id: {id}";
                return false;
            }
            SaveUnlocked();
            ev = RebuildIndexUnlocked(ApiKeyChangeReason.Revoked, id);
        }
        Store.NotifyChanged(ev);
        return true;
    }

    /// <summary>
    /// 更新既有非 root Key 的模板、覆盖权限、过期时间或备注（仅本地上下文可用），递增 Generation 并触发 <see cref="KeysChanged"/>。
    /// </summary>
    public static bool TryUpdate(
        string id,
        string? newTemplate,
        Dictionary<string, object>? newOverrides,
        string? newExpiresAt,
        string? newNote,
        out string error,
        out string errorCode,
        bool replaceOverrides = false,
        bool updateExpiresAt = false)
    {
        error = "";
        errorCode = "";
        if (RemoteCommandGuard.RejectIfRemote(out error))
        {
            errorCode = RemoteCommandGuard.RemoteDenyCode;
            return false;
        }

        id = (id ?? "").Trim();
        if (newTemplate != null)
        {
            string normalizedTmpl = newTemplate.Trim().ToLowerInvariant();
            if (RootKeyPolicy.IsRootTemplate(normalizedTmpl) || normalizedTmpl is not ("duty" or "admin"))
            {
                errorCode = Localization.CodeInvalidArgument;
                error = "template 仅支持 duty 或 admin";
                return false;
            }
            newTemplate = normalizedTmpl;
        }

        if (updateExpiresAt && !ApiKeySessionPolicy.TryParseExpiresAtUtc(newExpiresAt, out _))
        {
            errorCode = Localization.CodeInvalidArgument;
            error = "expires_at 必须是合法的 ISO-8601 UTC 时间戳或空值";
            return false;
        }

        ApiKeyChangeEventArgs ev;
        lock (Gate)
        {
            var existing = _keys.FirstOrDefault(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                errorCode = Localization.CodeNotFound;
                error = $"未找到 id: {id}";
                return false;
            }
            if (!RootKeyPolicy.ValidateRevoke(id, existing.Template, out errorCode, out error))
                return false;

            if (newTemplate != null)
                existing.Template = newTemplate;
            if (replaceOverrides)
                existing.EndpointsOverride = newOverrides != null ? new Dictionary<string, object>(newOverrides, StringComparer.Ordinal) : null;
            if (updateExpiresAt)
                existing.ExpiresAt = string.IsNullOrWhiteSpace(newExpiresAt) ? null : newExpiresAt!.Trim();
            if (newNote != null)
                existing.Note = newNote;

            SaveUnlocked();
            ev = RebuildIndexUnlocked(ApiKeyChangeReason.Updated, existing.Id);
        }

        Store.NotifyChanged(ev);
        return true;
    }

    public static IReadOnlyList<(string Id, string Template, string CreatedAt, string Note, string Fingerprint)> List()
    {
        TryList(out var list, out _);
        return list;
    }

    /// <summary>列出 Key（无明文）。远程执行上下文一律拒绝（CLI 另要求本地控制台 sender）。</summary>
    public static bool TryList(
        out IReadOnlyList<(string Id, string Template, string CreatedAt, string Note, string Fingerprint)> list,
        out string error)
    {
        list = Array.Empty<(string, string, string, string, string)>();
        if (RemoteCommandGuard.RejectIfRemote(out error))
            return false;
        lock (Gate)
        {
            list = _keys.Select(k => (k.Id, k.Template, k.CreatedAt, k.Note, k.Fingerprint)).ToList();
        }
        return true;
    }

    /// <summary>按 Key id 查模板名（audit 过滤用）。</summary>
    public static bool TryGetTemplate(string? id, out string template)
    {
        template = "";
        if (string.IsNullOrWhiteSpace(id))
            return false;
        lock (Gate)
        {
            foreach (var k in _keys)
            {
                if (string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    template = k.Template ?? "";
                    return true;
                }
            }
        }
        return false;
    }
    private static string GenerateSecret(int bytes)
    {
        byte[] buf = new byte[bytes];
        using (var rng = RandomNumberGenerator.Create())
            rng.GetBytes(buf);
        return Convert.ToBase64String(buf).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static void WriteDefaultUnlocked()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# apikey.config — API Key 与端点权限（SLDataAPI v2.6.0，代号 PEAK）");
        sb.AppendLine("# 密钥明文不会写回此文件；此处只存不可逆指纹 + 权限");
        sb.AppendLine("# 管理命令：sldataapi apikey create|create-root|revoke|list");
        sb.AppendLine();
        sb.AppendLine($"endpoint_catalog_version: {EndpointAcl.CurrentCatalogVersion}");
        sb.AppendLine("endpoint_catalog:");
        foreach (var kv in EndpointAcl.DefaultCatalog)
            sb.AppendLine($"  \"{kv.Key}\": {(kv.Value ? "true" : "false")}");
        sb.AppendLine();
        sb.AppendLine("templates:");
        sb.AppendLine("  duty:");
        sb.AppendLine("    description: \"值班：只读信息（含地图定位只读），不可执行管理命令\"");
        sb.AppendLine("    endpoints:");
        foreach (var kv in EndpointAcl.DutyDefaults)
        {
            if (kv.Value.Allow.HasValue)
                sb.AppendLine($"      \"{kv.Key}\": {(kv.Value.Allow.Value ? "true" : "false")}");
            else
                sb.AppendLine($"      \"{kv.Key}\": {{ read: {(kv.Value.Read == true ? "true" : "false")}, write: {(kv.Value.Write == true ? "true" : "false")} }}");
        }
        sb.AppendLine("  admin:");
        sb.AppendLine("    description: \"管理：控制面全开（不含 /get_sl_data，数据口仍用 verify_token）\"");
        sb.AppendLine("    endpoints: all_control_true");
        sb.AppendLine();
        sb.AppendLine("keys: []");
        File.WriteAllText(_path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        PathPermissionHardener.TryHardenSensitiveFile(_path);
    }

    private static ApiKeyChangeEventArgs ReloadUnlocked(ApiKeyChangeReason reason)
    {
        _keys = new List<ApiKeyRecord>();
        _templates = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        _catalog = EndpointAcl.DefaultCatalog.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        if (string.IsNullOrEmpty(_path) || !File.Exists(_path))
        {
            return RebuildIndexUnlocked(reason);
        }

        try
        {
            string text = File.ReadAllText(_path);
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(UnderscoredNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();
            var root = deserializer.Deserialize<Dictionary<object, object>>(text)
                       ?? new Dictionary<object, object>();

            if (TryGetMap(root, "endpoint_catalog", out var catMap))
            {
                foreach (var kv in catMap)
                {
                    string k = kv.Key?.ToString() ?? "";
                    if (string.IsNullOrEmpty(k)) continue;
                    if (kv.Value is bool b) _catalog[k] = b;
                    else if (bool.TryParse(kv.Value?.ToString(), out bool bb)) _catalog[k] = bb;
                }

                // 旧文件（无 endpoint_catalog_version）：把已知 501 占位默认值迁移为当前默认值（仅内存；下次保存时随新版本号落盘）
                int catalogVersion = 1;
                if (root.TryGetValue("endpoint_catalog_version", out var cv) && cv != null &&
                    int.TryParse(cv.ToString(), out int parsed))
                    catalogVersion = parsed;
                var migrated = EndpointAcl.MigrateLegacyCatalog(_catalog, catalogVersion);
                if (migrated.Count > 0)
                    LogNoiseService.Verbose($"[SLDataAPI] apikey.config 旧占位默认值已迁移：{string.Join(", ", migrated)} → true（文件未改写；如需禁用请写 endpoint_catalog_version: {EndpointAcl.CurrentCatalogVersion} 后再设 false，或用 endpoints_override）");
            }

            if (TryGetMap(root, "templates", out var tmplMap))
            {
                foreach (var kv in tmplMap)
                {
                    string name = kv.Key?.ToString() ?? "";
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!RootKeyPolicy.CanRedefineTemplate(name))
                    {
                        Log.Warn("[SLDataAPI] apikey.config 的 templates 中不允许重定义内置模板 root，已忽略。");
                        continue;
                    }
                    _templates[name] = kv.Value!;
                }
            }

            if (TryGetList(root, "keys", out var keyList))
            {
                foreach (var item in keyList)
                {
                    if (item is not System.Collections.IDictionary d) continue;
                    string expiresAtRaw = GetStr(d, "expires_at");
                    var rec = new ApiKeyRecord
                    {
                        Id = GetStr(d, "id"),
                        Template = GetStr(d, "template"),
                        Fingerprint = GetStr(d, "fingerprint"),
                        CreatedAt = GetStr(d, "created_at"),
                        ExpiresAt = string.IsNullOrWhiteSpace(expiresAtRaw) ? null : expiresAtRaw.Trim(),
                        Note = GetStr(d, "note"),
                    };
                    if (TryGetMapFromDict(d, "endpoints_override", out var ov))
                        rec.EndpointsOverride = ov;
                    if (!string.IsNullOrEmpty(rec.Id) && !string.IsNullOrEmpty(rec.Fingerprint))
                        _keys.Add(rec);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 解析 apikey.config 失败: {ex.Message}");
        }

        ApiKeyChangeEventArgs ev = RebuildIndexUnlocked(reason);
        if (LogNoiseService.DeveloperMode)
            Log.Info($"[SLDataAPI] apikey.config 已加载：{_keys.Count} 把 Key，路径 {_path}");
        return ev;
    }

    private static List<RootKeyRecordInfo> BuildRootSnapshotsUnlocked() =>
        _keys.Select(k => new RootKeyRecordInfo(k.Id, k.Template, k.Fingerprint)).ToList();

    private static ApiKeyChangeEventArgs RebuildIndexUnlocked(ApiKeyChangeReason reason, string? affectedKeyId = null)
    {
        var rebuilt = new Dictionary<string, ApiKeyPrincipal>(StringComparer.OrdinalIgnoreCase);
        var evaluation = RootKeyPolicy.EvaluateLoadedRecords(BuildRootSnapshotsUnlocked());
        if (evaluation.RootIntegrityFailed && !string.IsNullOrEmpty(evaluation.ErrorMessage))
            Log.Error("[SLDataAPI] " + evaluation.ErrorMessage);

        for (int i = 0; i < _keys.Count; i++)
        {
            if (!evaluation.IsAuthenticableIndex(i))
                continue;

            var rec = _keys[i];
            if (!ApiKeySessionPolicy.TryParseExpiresAtUtc(rec.ExpiresAt, out DateTime? expiresAtUtc))
            {
                Log.Warn($"[SLDataAPI] apikey.config 中 Key \"{rec.Id}\" 的 expires_at 格式无效（\"{rec.ExpiresAt}\"），已按失效处理（fail-closed）。");
                continue;
            }

            bool isRoot = RootKeyPolicy.IsRootTemplate(rec.Template);
            var tmplEndpoints = isRoot ? null : ResolveTemplateEndpoints(rec.Template);
            var overrides = isRoot ? null : rec.EndpointsOverride;
            var grants = EndpointAcl.MergeEffective(
                rec.Template, tmplEndpoints, overrides, _catalog);
            rebuilt[rec.Fingerprint] = new ApiKeyPrincipal
            {
                Id = rec.Id,
                Template = rec.Template,
                Fingerprint = rec.Fingerprint,
                ExpiresAtUtc = expiresAtUtc,
                Grants = grants,
            };
        }

        return Store.CommitIndex(rebuilt, reason, affectedKeyId);
    }

    private static Dictionary<string, object>? ResolveTemplateEndpoints(string templateName)
    {
        if (!_templates.TryGetValue(templateName, out var raw) &&
            !_templates.TryGetValue(templateName?.ToLowerInvariant() ?? "", out raw))
            return null;

        if (raw is string s &&
            string.Equals(s, EndpointAcl.AllControlTrue, StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, object> { [""] = EndpointAcl.AllControlTrue };
        }

        if (raw is System.Collections.IDictionary d)
        {
            if (TryGetMapFromDict(d, "endpoints", out var ep))
                return ep;

            object? epVal = null;
            foreach (System.Collections.DictionaryEntry e in d)
            {
                if (string.Equals(e.Key?.ToString(), "endpoints", StringComparison.OrdinalIgnoreCase))
                    epVal = e.Value;
            }
            if (epVal is string es &&
                string.Equals(es, EndpointAcl.AllControlTrue, StringComparison.OrdinalIgnoreCase))
                return new Dictionary<string, object> { [""] = EndpointAcl.AllControlTrue };
        }

        return null;
    }

    private static void SaveUnlocked()
    {
        if (string.IsNullOrEmpty(_path)) return;

        var root = new Dictionary<object, object>
        {
            ["endpoint_catalog_version"] = EndpointAcl.CurrentCatalogVersion,
            ["endpoint_catalog"] = _catalog.ToDictionary(kv => (object)kv.Key, kv => (object)kv.Value),
            ["templates"] = BuildTemplatesForSave(),
            ["keys"] = _keys.Select(k =>
            {
                var d = new Dictionary<object, object>
                {
                    ["id"] = k.Id,
                    ["template"] = k.Template,
                    ["fingerprint"] = k.Fingerprint,
                    ["created_at"] = k.CreatedAt,
                    ["note"] = k.Note ?? "",
                };
                if (!string.IsNullOrWhiteSpace(k.ExpiresAt))
                    d["expires_at"] = k.ExpiresAt!.Trim();
                if (!RootKeyPolicy.IsRootTemplate(k.Template) &&
                    k.EndpointsOverride != null && k.EndpointsOverride.Count > 0)
                    d["endpoints_override"] = k.EndpointsOverride.ToDictionary(
                        kv => (object)kv.Key, kv => kv.Value);
                return (object)d;
            }).ToList(),
        };

        var serializer = new SerializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
            .Build();
        string yaml = "# apikey.config — 由 SLDataAPI 管理；明文 Key 不会出现在此文件\n" +
                      serializer.Serialize(root);
        PathPermissionHardener.WriteSensitiveFileAtomically(_path, new UTF8Encoding(false).GetBytes(yaml));
    }

    private static Dictionary<object, object> BuildTemplatesForSave()
    {
        if (_templates.Count == 0)
        {
            return new Dictionary<object, object>
            {
                ["duty"] = new Dictionary<object, object>
                {
                    ["description"] = "值班：只读信息（含地图定位只读），不可执行管理命令",
                    ["endpoints"] = DutyDefaultsObject(),
                },
                ["admin"] = new Dictionary<object, object>
                {
                    ["description"] = "管理：控制面全开（不含 /get_sl_data，数据口仍用 verify_token）",
                    ["endpoints"] = EndpointAcl.AllControlTrue,
                },
            };
        }

        var outMap = new Dictionary<object, object>();
        foreach (var kv in _templates)
        {
            if (!RootKeyPolicy.CanRedefineTemplate(kv.Key))
                continue;
            outMap[kv.Key] = kv.Value;
        }
        return outMap;
    }

    private static Dictionary<object, object> DutyDefaultsObject()
    {
        var d = new Dictionary<object, object>();
        foreach (var kv in EndpointAcl.DutyDefaults)
        {
            if (kv.Value.Allow.HasValue)
                d[kv.Key] = kv.Value.Allow.Value;
            else
                d[kv.Key] = new Dictionary<object, object>
                {
                    ["read"] = kv.Value.Read == true,
                    ["write"] = kv.Value.Write == true,
                };
        }
        return d;
    }

    private static bool TryGetMap(Dictionary<object, object> root, string key, out Dictionary<object, object?> map)
    {
        map = new Dictionary<object, object?>();
        foreach (var kv in root)
        {
            if (!string.Equals(kv.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase))
                continue;
            if (kv.Value is System.Collections.IDictionary id)
            {
                foreach (System.Collections.DictionaryEntry e in id)
                    map[e.Key!] = e.Value;
                return true;
            }
        }
        return false;
    }

    private static bool TryGetMapFromDict(System.Collections.IDictionary d, string key, out Dictionary<string, object> map)
    {
        map = new Dictionary<string, object>(StringComparer.Ordinal);
        object? raw = null;
        foreach (System.Collections.DictionaryEntry e in d)
        {
            if (string.Equals(e.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase))
                raw = e.Value;
        }
        if (raw is not System.Collections.IDictionary id) return false;
        foreach (System.Collections.DictionaryEntry e in id)
        {
            string k = e.Key?.ToString() ?? "";
            if (!string.IsNullOrEmpty(k) && e.Value != null)
                map[k] = e.Value;
        }
        return true;
    }

    private static bool TryGetList(Dictionary<object, object> root, string key, out List<object> list)
    {
        list = new List<object>();
        foreach (var kv in root)
        {
            if (!string.Equals(kv.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase))
                continue;
            if (kv.Value is System.Collections.IList il)
            {
                foreach (var item in il) list.Add(item!);
                return true;
            }
        }
        return false;
    }

    private static string GetStr(System.Collections.IDictionary d, string key)
    {
        foreach (System.Collections.DictionaryEntry e in d)
        {
            if (string.Equals(e.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase))
                return e.Value?.ToString() ?? "";
        }
        return "";
    }
}