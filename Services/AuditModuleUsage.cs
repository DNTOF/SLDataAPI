// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>仓内模块短名（与 SLDataAPI.Module.*.dll 文件名对应）。</summary>
public static class OfficialModuleIds
{
    public const string DangerZone = "DangerZone";
    public const string Replay = "Replay";
    public const string Map = "Map";
    public const string DisplayKit = "DisplayKit";
    public const string Reports = "Reports";
    public const string SlPlayer = "SlPlayer";
    public const string WebDav = "WebDav";

    public static readonly string[] All =
    {
        DangerZone, Replay, Map, DisplayKit, Reports, SlPlayer, WebDav,
    };

    public static string DllFileName(string moduleId) => "SLDataAPI.Module." + moduleId + ".dll";

    public static string AssemblyName(string moduleId) => "SLDataAPI.Module." + moduleId;
}

/// <summary>从审计日志 / 功能标记解析出的模块使用证据。</summary>
public sealed class AuditModuleUsageSnapshot
{
    public HashSet<string> Modules { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Evidence { get; } = new();
    public int ParsedEntries { get; set; }
    public int SkippedMalformed { get; set; }
    public int FilesRead { get; set; }
    public bool Truncated { get; set; }
}

/// <summary>
/// 审计日志解析与路由/动作到仓内模块的映射（纯逻辑，无 Unity / LabAPI 依赖）。
/// 兼容 2.6.4 单体与 2.6.5 模块化核心写出的 control_log.json、danger-audit.log、terminal-audit.log。
/// </summary>
public static class AuditModuleUsage
{
    public const int MaxControlLogBytes = 8 * 1024 * 1024;
    public const int MaxJsonlBytes = 16 * 1024 * 1024;
    public const int MaxJsonlLines = 200_000;
    public const int MaxLineChars = 64 * 1024;
    public const int MaxEvidence = 64;

    private static readonly Regex EndpointScan = new(
        @"""(?:endpoint|path|route)""\s*:\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex EventScan = new(
        @"""event""\s*:\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>将 HTTP 路径、WS call 路径或终端事件映射到仓内模块；无法识别时返回 null。</summary>
    public static string? MapToModule(string? endpointOrEvent)
    {
        if (string.IsNullOrWhiteSpace(endpointOrEvent))
            return null;

        string raw = endpointOrEvent!.Trim();
        if (raw.StartsWith("terminal:", StringComparison.OrdinalIgnoreCase))
            return OfficialModuleIds.DangerZone;

        string path = NormalizePath(raw);
        if (path.Length == 0)
            return MapFeatureMarker(raw);

        if (path.StartsWith("/control/danger/replays", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/control/replays", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/replays/", StringComparison.OrdinalIgnoreCase))
            return OfficialModuleIds.Replay;

        if (path.Equals("/control/danger", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/danger/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/files/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/control/files", StringComparison.OrdinalIgnoreCase))
            return OfficialModuleIds.DangerZone;

        if (path.StartsWith("/control/map/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/control/map", StringComparison.OrdinalIgnoreCase))
            return OfficialModuleIds.Map;

        if (path.Equals("/control/admin/display", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/admin/display/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/control/display", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/display/", StringComparison.OrdinalIgnoreCase))
            return OfficialModuleIds.DisplayKit;

        if (path.Equals("/control/reports", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/reports/", StringComparison.OrdinalIgnoreCase))
            return OfficialModuleIds.Reports;

        if (path.Equals("/control/plugins/slplayer", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/plugins/slplayer/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/control/slplayer", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/control/slplayer/", StringComparison.OrdinalIgnoreCase))
            return OfficialModuleIds.SlPlayer;

        if (path.IndexOf("webdav", StringComparison.OrdinalIgnoreCase) >= 0)
            return OfficialModuleIds.WebDav;

        return MapFeatureMarker(raw);
    }

    /// <summary>识别 WS hello.features、配置键或日志中的功能标记。</summary>
    public static string? MapFeatureMarker(string? marker)
    {
        if (string.IsNullOrWhiteSpace(marker))
            return null;

        string m = marker!.Trim().Trim('"').ToLowerInvariant();
        switch (m)
        {
            case "danger_zone":
            case "danger":
            case "danger_zone_enabled":
            case "file_root_ws":
            case "terminal":
            case "round_replay":
            case "replay":
                return m is "round_replay" or "replay" ? OfficialModuleIds.Replay : OfficialModuleIds.DangerZone;
            case "map":
            case "map_layout":
                return OfficialModuleIds.Map;
            case "display_kit":
            case "displaykit":
            case "admin_display":
                return OfficialModuleIds.DisplayKit;
            case "reports":
            case "report":
            case "report_enabled":
                return OfficialModuleIds.Reports;
            case "slplayer":
            case "sl_player":
                return OfficialModuleIds.SlPlayer;
            case "webdav":
            case "webdav_upload":
            case "webdav_upload_enabled":
                return OfficialModuleIds.WebDav;
            default:
                if (m.StartsWith("danger_", StringComparison.Ordinal) || m.StartsWith("terminal_", StringComparison.Ordinal))
                    return OfficialModuleIds.DangerZone;
                if (m.StartsWith("replay_", StringComparison.Ordinal))
                    return OfficialModuleIds.Replay;
                if (m.StartsWith("webdav_", StringComparison.Ordinal))
                    return OfficialModuleIds.WebDav;
                if (m.StartsWith("report_", StringComparison.Ordinal))
                    return OfficialModuleIds.Reports;
                return null;
        }
    }

    public static void ObserveToken(AuditModuleUsageSnapshot snapshot, string? token, string source)
    {
        if (snapshot == null || string.IsNullOrWhiteSpace(token))
            return;
        string? module = MapToModule(token);
        if (module == null)
            return;
        if (snapshot.Modules.Add(module) || snapshot.Evidence.Count < MaxEvidence)
        {
            if (snapshot.Evidence.Count < MaxEvidence)
                snapshot.Evidence.Add(source + ":" + token!.Trim());
        }
    }

    /// <summary>解析 control_log.json（2.6.4 / 2.6.5 均为 entries 数组；也容忍根数组与 JSONL）。</summary>
    public static void ParseControlLogText(string? text, AuditModuleUsageSnapshot snapshot)
    {
        if (snapshot == null || string.IsNullOrWhiteSpace(text))
            return;

        string trimmed = text!.Trim();
        if (trimmed.Length == 0)
            return;

        try
        {
            if (trimmed[0] == '{')
            {
                var obj = JObject.Parse(trimmed);
                JToken? entries = obj["entries"] ?? obj["Entries"];
                if (entries is JArray arr)
                {
                    ParseControlEntries(arr, snapshot);
                    return;
                }
                ObserveControlObject(obj, snapshot);
                return;
            }

            if (trimmed[0] == '[')
            {
                ParseControlEntries(JArray.Parse(trimmed), snapshot);
                return;
            }
        }
        catch
        {
            snapshot.SkippedMalformed++;
        }

        ParseJsonlText(trimmed, snapshot, dangerOrControl: true);
        ScanLooseTokens(trimmed, snapshot, "control_log");
    }

    public static void ParseDangerAuditJsonl(string? jsonl, AuditModuleUsageSnapshot snapshot) =>
        ParseJsonlText(jsonl, snapshot, dangerOrControl: true);

    public static void ParseTerminalAuditJsonl(string? jsonl, AuditModuleUsageSnapshot snapshot)
    {
        if (snapshot == null || string.IsNullOrWhiteSpace(jsonl))
            return;

        using var reader = new StringReader(jsonl!);
        string? line;
        int lines = 0;
        while ((line = reader.ReadLine()) != null)
        {
            if (++lines > MaxJsonlLines)
            {
                snapshot.Truncated = true;
                break;
            }
            if (string.IsNullOrWhiteSpace(line))
                continue;
            if (line.Length > MaxLineChars)
            {
                snapshot.SkippedMalformed++;
                snapshot.Truncated = true;
                continue;
            }

            try
            {
                var obj = JObject.Parse(line);
                snapshot.ParsedEntries++;
                string ev = ReadString(obj, "event", "Event");
                if (!string.IsNullOrWhiteSpace(ev))
                    ObserveToken(snapshot, "terminal:" + ev, "terminal");
                else
                    snapshot.Modules.Add(OfficialModuleIds.DangerZone);
            }
            catch
            {
                snapshot.SkippedMalformed++;
            }
        }
    }

    public static void ParseControlLogFile(string? path, AuditModuleUsageSnapshot snapshot) =>
        ReadBoundedFile(path, MaxControlLogBytes, snapshot, text => ParseControlLogText(text, snapshot));

    public static void ParseDangerAuditFile(string? path, AuditModuleUsageSnapshot snapshot) =>
        ReadBoundedFile(path, MaxJsonlBytes, snapshot, text => ParseDangerAuditJsonl(text, snapshot));

    public static void ParseTerminalAuditFile(string? path, AuditModuleUsageSnapshot snapshot) =>
        ReadBoundedFile(path, MaxJsonlBytes, snapshot, text => ParseTerminalAuditJsonl(text, snapshot));

    /// <summary>扫描配置目录中的审计文件、轮转副本与功能残留，绝不抛出。</summary>
    public static AuditModuleUsageSnapshot ScanConfigDirectory(string? configDir, string? replayDir = null)
    {
        var snapshot = new AuditModuleUsageSnapshot();
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir))
            return snapshot;

        try
        {
            foreach (string file in SafeEnumerate(configDir!, "control_log*.json*"))
                ParseControlLogFile(file, snapshot);
            foreach (string file in SafeEnumerate(configDir!, "danger-audit*.log*"))
            {
                snapshot.Modules.Add(OfficialModuleIds.DangerZone);
                ParseDangerAuditFile(file, snapshot);
            }
            foreach (string file in SafeEnumerate(configDir!, "terminal-audit*.log*"))
            {
                snapshot.Modules.Add(OfficialModuleIds.DangerZone);
                ParseTerminalAuditFile(file, snapshot);
            }

            string reports = Path.Combine(configDir, "reports.json");
            if (File.Exists(reports) && new FileInfo(reports).Length > 2)
            {
                snapshot.Modules.Add(OfficialModuleIds.Reports);
                AddEvidence(snapshot, "file:reports.json");
            }

            ScanConfigYamlMarkers(Path.Combine(configDir, "config.yml"), snapshot);
        }
        catch
        {
            /* 扫描失败按已收集证据继续 */
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(replayDir) && Directory.Exists(replayDir) &&
                Directory.GetFiles(replayDir, "*.sldreplay.zip", SearchOption.TopDirectoryOnly).Length > 0)
            {
                snapshot.Modules.Add(OfficialModuleIds.Replay);
                AddEvidence(snapshot, "file:Replays/*.sldreplay.zip");
            }
        }
        catch
        {
            /* 回放目录不可读时忽略 */
        }

        return snapshot;
    }

    internal static string NormalizePath(string raw)
    {
        string s = raw.Trim();
        int q = s.IndexOf('?');
        if (q >= 0) s = s.Substring(0, q);
        int hash = s.IndexOf('#');
        if (hash >= 0) s = s.Substring(0, hash);
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            try { s = new Uri(s).AbsolutePath; }
            catch { /* 保持原样 */ }
        }
        if (!s.StartsWith("/", StringComparison.Ordinal) && s.StartsWith("control/", StringComparison.OrdinalIgnoreCase))
            s = "/" + s;
        return s;
    }

    private static void ParseControlEntries(JArray arr, AuditModuleUsageSnapshot snapshot)
    {
        foreach (JToken token in arr)
        {
            if (token is not JObject obj)
            {
                snapshot.SkippedMalformed++;
                continue;
            }
            ObserveControlObject(obj, snapshot);
        }
    }

    private static void ObserveControlObject(JObject obj, AuditModuleUsageSnapshot snapshot)
    {
        snapshot.ParsedEntries++;
        string endpoint = ReadString(obj, "endpoint", "Endpoint", "path", "Path", "route");
        if (!string.IsNullOrWhiteSpace(endpoint))
            ObserveToken(snapshot, endpoint, "control");

        string action = ReadString(obj, "action", "Action");
        if (!string.IsNullOrWhiteSpace(action))
            ObserveToken(snapshot, action, "control_action");

        string body = ReadString(obj, "body", "Body");
        ObserveBodyHints(endpoint, body, snapshot);
    }

    private static void ParseJsonlText(string? jsonl, AuditModuleUsageSnapshot snapshot, bool dangerOrControl)
    {
        if (snapshot == null || string.IsNullOrWhiteSpace(jsonl))
            return;

        using var reader = new StringReader(jsonl!);
        string? line;
        int lines = 0;
        while ((line = reader.ReadLine()) != null)
        {
            if (++lines > MaxJsonlLines)
            {
                snapshot.Truncated = true;
                break;
            }
            if (string.IsNullOrWhiteSpace(line))
                continue;
            if (line.Length > MaxLineChars)
            {
                snapshot.SkippedMalformed++;
                snapshot.Truncated = true;
                continue;
            }

            try
            {
                var obj = JObject.Parse(line);
                snapshot.ParsedEntries++;
                string endpoint = ReadString(obj, "endpoint", "Endpoint", "path", "Path");
                if (!string.IsNullOrWhiteSpace(endpoint))
                    ObserveToken(snapshot, endpoint, dangerOrControl ? "danger" : "jsonl");
                string ev = ReadString(obj, "event", "Event");
                if (!string.IsNullOrWhiteSpace(ev))
                    ObserveToken(snapshot, ev.StartsWith("ws_", StringComparison.OrdinalIgnoreCase) ||
                                           ev.Equals("exec", StringComparison.OrdinalIgnoreCase)
                        ? "terminal:" + ev
                        : ev, "event");
                ObserveBodyHints(endpoint, ReadString(obj, "body", "Body"), snapshot);
            }
            catch
            {
                snapshot.SkippedMalformed++;
            }
        }
    }

    private static void ObserveBodyHints(string endpoint, string body, AuditModuleUsageSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(body))
            return;
        if (!string.IsNullOrWhiteSpace(endpoint) &&
            endpoint.IndexOf("slplayer", StringComparison.OrdinalIgnoreCase) >= 0)
            ObserveToken(snapshot, endpoint, "control");
        if (body.IndexOf("webdav", StringComparison.OrdinalIgnoreCase) >= 0)
            ObserveToken(snapshot, "webdav", "body");
    }

    private static void ScanLooseTokens(string text, AuditModuleUsageSnapshot snapshot, string source)
    {
        foreach (Match m in EndpointScan.Matches(text))
            ObserveToken(snapshot, m.Groups[1].Value, source);
        foreach (Match m in EventScan.Matches(text))
            ObserveToken(snapshot, m.Groups[1].Value, source);
    }

    private static void ScanConfigYamlMarkers(string path, AuditModuleUsageSnapshot snapshot)
    {
        if (!File.Exists(path))
            return;
        string text;
        try
        {
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > 1024 * 1024)
                return;
            text = File.ReadAllText(path);
        }
        catch
        {
            return;
        }

        if (YamlTrue(text, "webdav_upload_enabled"))
        {
            snapshot.Modules.Add(OfficialModuleIds.WebDav);
            AddEvidence(snapshot, "config:webdav_upload_enabled");
        }
        if (YamlTrue(text, "report_enabled"))
        {
            snapshot.Modules.Add(OfficialModuleIds.Reports);
            AddEvidence(snapshot, "config:report_enabled");
        }
        if (YamlTrue(text, "danger_zone_enabled"))
        {
            snapshot.Modules.Add(OfficialModuleIds.DangerZone);
            AddEvidence(snapshot, "config:danger_zone_enabled");
        }
    }

    private static bool YamlTrue(string yaml, string key)
    {
        var m = Regex.Match(yaml, @"^[ \t]*" + Regex.Escape(key) + @"[ \t]*:[ \t]*([^\r\n#]+)",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success)
            return false;
        string v = m.Groups[1].Value.Trim().Trim('"', '\'');
        return v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" ||
               v.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static void ReadBoundedFile(string? path, int maxBytes, AuditModuleUsageSnapshot snapshot, Action<string> parse)
    {
        if (snapshot == null || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;
        try
        {
            var info = new FileInfo(path);
            if (info.Length <= 0)
                return;

            snapshot.FilesRead++;
            if (info.Length > maxBytes)
                snapshot.Truncated = true;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int toRead = (int)Math.Min(info.Length, maxBytes);
            var buf = new byte[toRead];
            int offset = 0;
            while (offset < toRead)
            {
                int n = fs.Read(buf, offset, toRead - offset);
                if (n <= 0) break;
                offset += n;
            }
            string text = Encoding.UTF8.GetString(buf, 0, offset);
            parse(text);
            if (info.Length > maxBytes)
                ScanLooseTokens(text, snapshot, Path.GetFileName(path));
        }
        catch
        {
            snapshot.SkippedMalformed++;
        }
    }

    private static IEnumerable<string> SafeEnumerate(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly); }
        catch { return Array.Empty<string>(); }
    }

    private static string ReadString(JObject obj, params string[] names)
    {
        foreach (string name in names)
        {
            JToken? t = obj[name];
            if (t == null || t.Type == JTokenType.Null)
                continue;
            string? s = t.Type == JTokenType.String ? t.Value<string>() : t.ToString();
            if (!string.IsNullOrWhiteSpace(s))
                return s!;
        }
        return "";
    }

    private static void AddEvidence(AuditModuleUsageSnapshot snapshot, string item)
    {
        if (snapshot.Evidence.Count < MaxEvidence)
            snapshot.Evidence.Add(item);
    }
}
