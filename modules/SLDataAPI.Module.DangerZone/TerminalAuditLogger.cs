// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SLDataAPI.Services;

/// <summary>远程终端单条审计记录（JSON Lines 单行结构）。</summary>
public sealed class TerminalAuditEntry
{
    public DateTime? Utc { get; set; }
    public string Event { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string RemoteAddress { get; set; } = "";
    public string? SessionId { get; set; }
    public string? Command { get; set; }
    public int? ExitCode { get; set; }
    public long? DurationMs { get; set; }
    public bool TimedOut { get; set; }
    public bool Truncated { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// 远程终端追加式审计日志（JSON Lines，默认 <c>&lt;configDir&gt;/terminal-audit.log</c>）。
/// 纯 IO + 纯字符串逻辑，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接。
///
/// 保证：
///   - 只以追加方式写入（append-only），每条记录占一行 UTF-8 JSON；
///   - <c>key_id</c> 经 <see cref="TerminalRedactor.SanitizeKeyId"/> 净化，绝不写入 API Key 明文；
///   - <c>command</c> 在序列化前强制经过 <see cref="TerminalRedactor.Redact"/> 脱敏。
/// </summary>
public static class TerminalAuditLogger
{
    public const string EventExec = "exec";
    public const string EventWsOpen = "ws_open";
    public const string EventWsInput = "ws_input";
    public const string EventWsClose = "ws_close";

    private static readonly object WriteLock = new object();
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static volatile string _activeFilePath = "";

    public static string ActiveFilePath => _activeFilePath;

    public static void Configure(string? filePath)
    {
        _activeFilePath = filePath ?? "";
        if (!string.IsNullOrWhiteSpace(_activeFilePath))
        {
            try
            {
                string? dir = Path.GetDirectoryName(_activeFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                    PathPermissionHardener.TryHardenDirectory(dir);
                }
            }
            catch
            {
                // 目录不可创建时在实际写入处安全捕获
            }
            PathPermissionHardener.TryHardenSensitiveFile(_activeFilePath);
        }
    }

    /// <summary>把审计条目序列化为单行 JSON（不含末尾换行），序列化前强制脱敏。</summary>
    public static string FormatJsonLine(TerminalAuditEntry entry)
    {
        if (entry == null) throw new ArgumentNullException(nameof(entry));

        DateTime utc = (entry.Utc ?? DateTime.UtcNow).ToUniversalTime();
        string safeKeyId = TerminalRedactor.SanitizeKeyId(entry.KeyId);
        string? redactedCommand = entry.Command == null ? null : TerminalRedactor.Redact(entry.Command);

        var sb = new StringBuilder(256);
        sb.Append('{');
        AppendStringProp(sb, "utc", utc.ToString("o", CultureInfo.InvariantCulture), first: true);
        AppendStringProp(sb, "event", entry.Event ?? "");
        AppendStringProp(sb, "key_id", safeKeyId);
        AppendStringProp(sb, "remote_address", entry.RemoteAddress ?? "");
        AppendNullableStringProp(sb, "session_id", entry.SessionId);
        AppendNullableStringProp(sb, "command", redactedCommand);
        AppendNullableIntProp(sb, "exit_code", entry.ExitCode);
        AppendNullableLongProp(sb, "duration_ms", entry.DurationMs);
        AppendBoolProp(sb, "timed_out", entry.TimedOut);
        AppendBoolProp(sb, "truncated", entry.Truncated);
        if (!string.IsNullOrEmpty(entry.Reason))
            AppendStringProp(sb, "reason", entry.Reason!);
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>写入当前全局激活的审计日志文件（若已配置）。</summary>
    public static bool TryWrite(TerminalAuditEntry entry, out string? error) =>
        TryAppendToFile(_activeFilePath, entry, out error);

    /// <summary>向指定文件追加一行审计 JSON（自动建父目录，线程安全，不抛未捕获异常）。</summary>
    public static bool TryAppendToFile(string? filePath, TerminalAuditEntry entry, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            error = "audit log path is empty";
            return false;
        }

        string line = FormatJsonLine(entry) + "\n";
        byte[] bytes = Utf8NoBom.GetBytes(line);

        lock (WriteLock)
        {
            try
            {
                string fullPath = Path.GetFullPath(filePath!);
                string? dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    if (!Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    PathPermissionHardener.TryHardenDirectory(dir);
                }

                if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(fullPath))
                {
                    error = "refusing to append to symbolic link audit file";
                    return false;
                }

                if (!File.Exists(fullPath))
                {
                    try { PathPermissionHardener.CreateHardenedEmptySensitiveFile(fullPath); }
                    catch { /* 权限收紧尽力而为，不阻断审计落盘 */ }
                }

                using (var fs = new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush();
                }
                PathPermissionHardener.TryHardenSensitiveFile(fullPath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    private static void AppendStringProp(StringBuilder sb, string name, string value, bool first = false)
    {
        if (!first) sb.Append(',');
        sb.Append('"').Append(JsonEscape(name)).Append("\":\"").Append(JsonEscape(value)).Append('"');
    }

    private static void AppendNullableStringProp(StringBuilder sb, string name, string? value)
    {
        sb.Append(',').Append('"').Append(JsonEscape(name)).Append("\":");
        if (value == null)
            sb.Append("null");
        else
            sb.Append('"').Append(JsonEscape(value)).Append('"');
    }

    private static void AppendNullableIntProp(StringBuilder sb, string name, int? value)
    {
        sb.Append(',').Append('"').Append(JsonEscape(name)).Append("\":");
        sb.Append(value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "null");
    }

    private static void AppendNullableLongProp(StringBuilder sb, string name, long? value)
    {
        sb.Append(',').Append('"').Append(JsonEscape(name)).Append("\":");
        sb.Append(value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "null");
    }

    private static void AppendBoolProp(StringBuilder sb, string name, bool value)
    {
        sb.Append(',').Append('"').Append(JsonEscape(name)).Append("\":").Append(value ? "true" : "false");
    }

    private static string JsonEscape(string s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }
}
