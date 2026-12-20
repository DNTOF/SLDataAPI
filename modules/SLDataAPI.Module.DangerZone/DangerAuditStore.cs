// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Control;

namespace SLDataAPI.Services;

/// <summary>危险区单条调用审计记录（JSON Lines 单行结构）。</summary>
public sealed class DangerAuditEntry
{
    public DateTime? Utc { get; set; }
    public string KeyId { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string Body { get; set; } = "";
    public bool Success { get; set; }
    public int Status { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>
/// 危险区专用追加式 JSONL 审计存储与脱敏策略（纯逻辑，仅依赖 BCL + Newtonsoft，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 契约：
///   - 默认路径 <c>&lt;configDir&gt;/danger-audit.log</c>（<c>danger_audit_log</c> 可覆盖，相对路径相对配置目录解析）；
///   - 保留条数默认 100000（≤0 回退默认，上限钳制 10000000）；
///   - 每行一个 JSON 对象：<c>utc</c>（ISO-8601 "o"）、<c>key_id</c>、<c>ip</c>、<c>endpoint</c>、<c>body</c>、<c>success</c>、<c>status</c>、<c>message</c>；
///   - 锁内追加写入，内存中维护行数（Init 时扫描初始化）；计数严格超过上限 10% 时原子重写（tmp + replace）保留最新的上限条记录；
///   - 写入失败只返回错误（由调用方记 Error 日志），绝不抛出影响业务请求。
/// </summary>
public sealed class DangerAuditStore
{
    public const string DefaultFileName = "danger-audit.log";
    public const int DefaultMaxRecords = 100_000;
    public const int MaxRecordsLimit = 10_000_000;
    public const int MaxAuditFieldChars = 4096;

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _lock = new object();
    private readonly string _filePath;
    private readonly int _maxRecords;
    private int _lineCount;
    private bool _initialized;

    public string FilePath => _filePath;
    public int MaxRecords => _maxRecords;

    public int LineCount
    {
        get
        {
            lock (_lock)
                return _lineCount;
        }
    }

    public DangerAuditStore(string filePath, int maxRecords = DefaultMaxRecords)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? "" : Path.GetFullPath(filePath.Trim());
        _maxRecords = ClampMaxRecords(maxRecords);
    }

    /// <summary>钳制保留条数上限：≤0 取默认 100000，上限 10000000。</summary>
    public static int ClampMaxRecords(int value)
    {
        if (value <= 0) return DefaultMaxRecords;
        return value > MaxRecordsLimit ? MaxRecordsLimit : value;
    }

    /// <summary>
    /// 解析危险区审计日志绝对路径（与 <see cref="TerminalPolicy.ResolveAuditLogPath"/> 一致）：
    /// 空值默认 <c>&lt;configDir&gt;/danger-audit.log</c>；相对路径按 <c>configDir</c> 解析。
    /// </summary>
    public static string ResolveLogPath(string? configuredPath, string? configDir)
    {
        string baseDir = string.IsNullOrWhiteSpace(configDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory",
                "SLDataAPI")
            : configDir!.Trim();

        if (string.IsNullOrWhiteSpace(configuredPath))
            return Path.GetFullPath(Path.Combine(baseDir, DefaultFileName));

        string trimmed = configuredPath!.Trim();
        if (Path.IsPathRooted(trimmed))
            return Path.GetFullPath(trimmed);

        return Path.GetFullPath(Path.Combine(baseDir, trimmed));
    }

    /// <summary>行数是否超过上限 10% 以上（精确整数运算，避免浮点误差：<c>count * 10 &gt; cap * 11</c>）。</summary>
    public static bool ExceedsTrimThreshold(int lineCount, int maxRecords) =>
        maxRecords > 0 && (long)lineCount * 10L > (long)maxRecords * 11L;

    /// <summary>
    /// 判断危险区门控拒绝是否应写入危险区审计日志：
    /// 仅记录已鉴权的 403 拒绝（<c>danger_zone_tls_required</c> / <c>danger_zone_root_required</c>）；
    /// 不记录未鉴权 401，也不记录 404 <c>danger_zone_disabled</c>。
    /// </summary>
    public static bool ShouldAuditGateDenial(DangerZoneDecision? gate)
    {
        if (gate == null || gate.Allowed)
            return false;

        return gate.Status == 403 &&
               (string.Equals(gate.Code, Localization.CodeDangerZoneTlsRequired, StringComparison.Ordinal) ||
                string.Equals(gate.Code, Localization.CodeDangerZoneRootRequired, StringComparison.Ordinal));
    }

    /// <summary>
    /// 危险区审计落盘前脱敏与大字段折叠：
    ///   - <c>/control/danger/terminal/exec</c>：<c>command</c> 经 <see cref="TerminalRedactor.Redact"/> 脱敏；
    ///   - <c>/control/danger/files/write</c> 与 <c>write_chunk</c>：<c>data_base64</c> 替换为 <c>&lt;base64 N chars&gt;</c>；
    ///   - 其余任意字段若为 <c>data_base64</c> 或超长字符串（&gt; 4096 字符），同样折叠为长度标记；
    ///   - 始终对密钥（<c>sld_live_*</c>/<c>sld_duty_*</c>/<c>sld_root_*</c>、Bearer、JSON 密钥字段）打码。
    /// </summary>
    public static string PrepareAuditBody(string? endpoint, string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return body ?? "";

        string ep = (endpoint ?? "").Trim();
        string raw = body!;

        if (string.Equals(ep, TerminalAccess.ExecPath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var o = JObject.Parse(raw);
                if (o["command"] is JValue cmdVal && cmdVal.Type == JTokenType.String)
                    o["command"] = TerminalRedactor.Redact((string?)cmdVal);
                CollapseBigFields(o, skipPropertyName: "command");
                return ControlAuditView.RedactSecrets(TerminalRedactor.Redact(o.ToString(Formatting.None)));
            }
            catch
            {
                string redacted = ControlAuditView.RedactSecrets(TerminalRedactor.Redact(raw));
                return redacted.Length > MaxAuditFieldChars
                    ? $"<unparsable body {raw.Length} chars>"
                    : redacted;
            }
        }

        bool isDangerFileWrite =
            string.Equals(ep, "/control/danger/files/write", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ep, "/control/danger/files/write_chunk", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ep, "/control/danger/plugins/upload_chunk", StringComparison.OrdinalIgnoreCase);

        try
        {
            var token = JToken.Parse(raw);
            CollapseBigFields(token, skipPropertyName: null);
            return ControlAuditView.RedactSecrets(token.ToString(Formatting.None));
        }
        catch
        {
            if (isDangerFileWrite)
                return "<unparsable body>";
            if (raw.Length > MaxAuditFieldChars)
                return $"<body {raw.Length} chars>";
            return ControlAuditView.RedactSecrets(raw);
        }
    }

    private static void CollapseBigFields(JToken token, string? skipPropertyName)
    {
        if (token is JObject obj)
        {
            foreach (JProperty prop in obj.Properties())
            {
                if (skipPropertyName != null &&
                    string.Equals(prop.Name, skipPropertyName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (prop.Value is JValue val && val.Type == JTokenType.String)
                {
                    string s = (string?)val ?? "";
                    if (string.Equals(prop.Name, "data_base64", StringComparison.OrdinalIgnoreCase))
                    {
                        prop.Value = $"<base64 {s.Length} chars>";
                    }
                    else if (s.Length > MaxAuditFieldChars)
                    {
                        bool looksBase64 = prop.Name.EndsWith("_base64", StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(prop.Name, "data", StringComparison.OrdinalIgnoreCase);
                        prop.Value = looksBase64
                            ? $"<base64 {s.Length} chars>"
                            : $"<text {s.Length} chars>";
                    }
                }
                else
                {
                    CollapseBigFields(prop.Value, skipPropertyName);
                }
            }
        }
        else if (token is JArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JValue val && val.Type == JTokenType.String)
                {
                    string s = (string?)val ?? "";
                    if (s.Length > MaxAuditFieldChars)
                        arr[i] = $"<text {s.Length} chars>";
                }
                else
                {
                    CollapseBigFields(arr[i], skipPropertyName);
                }
            }
        }
    }

    /// <summary>把单条危险区审计记录序列化为单行 JSON（不含末尾换行）。</summary>
    public static string FormatJsonLine(DangerAuditEntry entry)
    {
        if (entry == null) throw new ArgumentNullException(nameof(entry));

        DateTime utc = (entry.Utc ?? DateTime.UtcNow).ToUniversalTime();
        var obj = new JObject
        {
            ["utc"] = utc.ToString("o", CultureInfo.InvariantCulture),
            ["key_id"] = TerminalRedactor.SanitizeKeyId(entry.KeyId),
            ["ip"] = entry.Ip ?? "",
            ["endpoint"] = entry.Endpoint ?? "",
            ["body"] = PrepareAuditBody(entry.Endpoint, entry.Body),
            ["success"] = entry.Success,
            ["status"] = entry.Status,
            ["message"] = ControlAuditView.RedactSecrets(entry.Message ?? ""),
        };
        return obj.ToString(Formatting.None);
    }

    /// <summary>扫描既有审计文件并初始化内存行数计数（不存在则为 0，不主动创建空文件）。</summary>
    public int Init()
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(_filePath))
            {
                PathPermissionHardener.HardenDedicatedParentDirectoryOf(_filePath);
                PathPermissionHardener.TryHardenSensitiveFile(_filePath);
            }
            _lineCount = CountExistingLinesUnlocked();
            _initialized = true;
            return _lineCount;
        }
    }

    /// <summary>
    /// 锁内追加写入一条危险区审计记录；当行数超过上限 10% 以上时原子重写并保留最新 <see cref="MaxRecords"/> 条。
    /// 任何 IO 错误均安全捕获并返回 false，不抛异常。
    /// </summary>
    public bool TryAppend(DangerAuditEntry entry, out string? error)
    {
        error = null;
        if (entry == null)
        {
            error = "audit entry is null";
            return false;
        }
        if (string.IsNullOrWhiteSpace(_filePath))
        {
            error = "danger audit log path is empty";
            return false;
        }

        string line = FormatJsonLine(entry) + "\n";
        byte[] bytes = Utf8NoBom.GetBytes(line);

        lock (_lock)
        {
            try
            {
                if (!_initialized)
                {
                    _lineCount = CountExistingLinesUnlocked();
                    _initialized = true;
                }

                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    if (!Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    PathPermissionHardener.TryHardenDirectory(dir);
                }

                if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(_filePath))
                {
                    error = "refusing to append to symbolic link audit file";
                    return false;
                }

                if (!File.Exists(_filePath))
                {
                    try { PathPermissionHardener.CreateHardenedEmptySensitiveFile(_filePath); }
                    catch { /* 权限收紧尽力而为，不阻断审计落盘 */ }
                }

                using (var fs = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush();
                }
                PathPermissionHardener.TryHardenSensitiveFile(_filePath);

                _lineCount++;

                if (ExceedsTrimThreshold(_lineCount, _maxRecords))
                {
                    TrimToCapUnlocked();
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// 轻量可写性探测（供日志状态后台任务在写失败告警激活期间检测恢复）：
    /// 在 store 锁内以追加模式打开文件并写入 0 字节后刷盘，不追加任何审计记录、不改变行数。
    /// </summary>
    public bool TryProbeWritable(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(_filePath))
        {
            error = "danger audit log path is empty";
            return false;
        }

        lock (_lock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    if (!Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    PathPermissionHardener.TryHardenDirectory(dir);
                }

                if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(_filePath))
                {
                    error = "refusing to probe symbolic link audit file";
                    return false;
                }

                using (var fs = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Write(Array.Empty<byte>(), 0, 0);
                    fs.Flush();
                }
                PathPermissionHardener.TryHardenSensitiveFile(_filePath);

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    private int CountExistingLinesUnlocked()
    {
        if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath))
            return 0;

        int count = 0;
        try
        {
            using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    count++;
            }
        }
        catch
        {
            // 扫描失败时从 0 计起，不影响后续写入
            return 0;
        }
        return count;
    }

    private void TrimToCapUnlocked()
    {
        int cap = _maxRecords;
        if (cap <= 0 || !File.Exists(_filePath))
            return;

        // 环形缓冲只保留最新的 cap 条非空记录，避免整文件一次性拆数组
        var ring = new string[cap];
        int head = 0;
        int kept = 0;

        using (var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sr = new StreamReader(fs, Encoding.UTF8))
        {
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                ring[head] = line;
                head = (head + 1) % cap;
                if (kept < cap)
                    kept++;
            }
        }

        string tmpPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(_filePath))
                throw new IOException("refusing to trim symbolic link audit file");
            using (var tmpFs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var sw = new StreamWriter(tmpFs, Utf8NoBom))
            {
                sw.NewLine = "\n";
                int start = kept < cap ? 0 : head;
                for (int i = 0; i < kept; i++)
                {
                    int idx = (start + i) % cap;
                    sw.WriteLine(ring[idx]);
                }
                sw.Flush();
                tmpFs.Flush();
            }
            PathPermissionHardener.TryHardenSensitiveFile(tmpPath);

            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(_filePath))
                throw new IOException("refusing to replace symbolic link audit file");
            if (File.Exists(_filePath))
                File.Replace(tmpPath, _filePath, destinationBackupFileName: null);
            else
                File.Move(tmpPath, _filePath);
            PathPermissionHardener.TryHardenSensitiveFile(_filePath);

            _lineCount = kept;
        }
        catch
        {
            try { if (!PathPermissionHardener.IsSymbolicLinkOrReparsePoint(tmpPath) && File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore */ }
            throw;
        }
    }
}
