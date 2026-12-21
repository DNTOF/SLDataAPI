// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>合并后的危险区审计记录条目（来自 control_log.json、terminal-audit.log 或 danger-audit.log）。</summary>
public sealed class DangerAuditItem
{
    public string Source { get; set; } = "";       // "control" | "terminal" | "danger"
    public DateTime TimestampUtc { get; set; }
    public string TimeUtc { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";

    // control / danger 共用详情
    public string? Body { get; set; }

    // danger 专属详情
    public int? Status { get; set; }

    // terminal 专属详情
    public string? TerminalEvent { get; set; }
    public string? SessionId { get; set; }
    public string? Command { get; set; }
    public int? ExitCode { get; set; }
    public long? DurationMs { get; set; }
    public bool? TimedOut { get; set; }
    public bool? Truncated { get; set; }
    public string? Reason { get; set; }

    // 稳定排序用（不序列化）
    internal int OriginalIndex { get; set; }
    internal int SourceRank =>
        string.Equals(Source, DangerAuditQuery.SourceDanger, StringComparison.Ordinal) ? 2 :
        string.Equals(Source, DangerAuditQuery.SourceTerminal, StringComparison.Ordinal) ? 1 : 0;

    public JObject ToJObject()
    {
        var o = new JObject
        {
            ["source"] = Source,
            ["time_utc"] = TimeUtc,
            ["key_id"] = KeyId,
            ["ip"] = Ip,
            ["endpoint"] = Endpoint,
            ["success"] = Success,
            ["message"] = Message,
        };

        if (string.Equals(Source, DangerAuditQuery.SourceControl, StringComparison.Ordinal))
        {
            o["body"] = Body ?? "";
        }
        else if (string.Equals(Source, DangerAuditQuery.SourceDanger, StringComparison.Ordinal))
        {
            o["body"] = Body ?? "";
            o["status"] = Status ?? 0;
        }
        else if (string.Equals(Source, DangerAuditQuery.SourceTerminal, StringComparison.Ordinal))
        {
            o["event"] = TerminalEvent ?? "";
            o["session_id"] = SessionId == null ? JValue.CreateNull() : new JValue(SessionId);
            o["command"] = Command == null ? JValue.CreateNull() : new JValue(Command);
            o["exit_code"] = ExitCode.HasValue ? new JValue(ExitCode.Value) : JValue.CreateNull();
            o["duration_ms"] = DurationMs.HasValue ? new JValue(DurationMs.Value) : JValue.CreateNull();
            o["timed_out"] = TimedOut ?? false;
            o["truncated"] = Truncated ?? false;
            if (!string.IsNullOrEmpty(Reason))
                o["reason"] = Reason;
        }

        return o;
    }
}

/// <summary>/control/danger/audit/query 过滤与分页参数。</summary>
public sealed class DangerAuditQueryFilter
{
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public string? KeyId { get; set; }
    public string? Endpoint { get; set; }
    public string? Ip { get; set; }
    public string Source { get; set; } = DangerAuditQuery.SourceAll;
    public string? Cursor { get; set; }
    public int Limit { get; set; } = DangerAuditQuery.DefaultLimit;
}

/// <summary>/control/danger/audit/query 分页结果。</summary>
public sealed class DangerAuditPageResult
{
    public IReadOnlyList<DangerAuditItem> Items { get; }
    public string? NextCursor { get; }

    public DangerAuditPageResult(IReadOnlyList<DangerAuditItem> items, string? nextCursor)
    {
        Items = items;
        NextCursor = nextCursor;
    }

    public JObject ToDataJObject()
    {
        var arr = new JArray();
        foreach (var item in Items)
            arr.Add(item.ToJObject());

        return new JObject
        {
            ["items"] = arr,
            ["next_cursor"] = NextCursor == null ? JValue.CreateNull() : new JValue(NextCursor),
        };
    }
}

/// <summary>/control/danger/audit/export 结果。</summary>
public sealed class DangerAuditExportResult
{
    public IReadOnlyList<DangerAuditItem> Items { get; }
    public int Count => Items.Count;
    public string ExportedUtc { get; }

    public DangerAuditExportResult(IReadOnlyList<DangerAuditItem> items, DateTime exportedUtc)
    {
        Items = items;
        ExportedUtc = exportedUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
    }

    public JObject ToDataJObject()
    {
        var arr = new JArray();
        foreach (var item in Items)
            arr.Add(item.ToJObject());

        return new JObject
        {
            ["items"] = arr,
            ["count"] = Count,
            ["exported_utc"] = ExportedUtc,
        };
    }
}

/// <summary>
/// 危险区根审计合并、过滤、游标分页与导出（纯逻辑，仅依赖 BCL + Newtonsoft，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 合并来源：
///   - 控制审计（<c>control_log.json</c>），<c>source: "control"</c>
///   - 终端审计（<c>terminal-audit.log</c> JSONL），<c>source: "terminal"</c>，<c>endpoint: "terminal:&lt;event&gt;"</c>
///   - 危险区审计（<c>danger-audit.log</c> JSONL），<c>source: "danger"</c>
/// </summary>
public static class DangerAuditQuery
{
    public const string SourceAll = "all";
    public const string SourceControl = "control";
    public const string SourceTerminal = "terminal";
    public const string SourceDanger = "danger";

    private const int MaxSourceRank = 2;

    public const int DefaultLimit = 100;
    public const int MaxLimit = 1000;

    /// <summary>解析 /control/danger/audit/query 的 JSON 请求体。</summary>
    public static bool TryParseQueryFilter(string? body, out DangerAuditQueryFilter filter, out string error)
    {
        filter = new DangerAuditQueryFilter();
        error = "";

        if (string.IsNullOrWhiteSpace(body))
            return true;

        JObject obj;
        try
        {
            obj = ParseJObjectRaw(body!);
        }
        catch
        {
            error = Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object");
            return false;
        }

        if (obj["from"] != null && obj["from"]!.Type != JTokenType.Null)
        {
            if (!TryParseTimestamp(obj["from"], out DateTime? fromUtc))
            {
                error = Localization.T("from 时间格式非法（支持 ISO-8601 UTC 字符串或 unix 毫秒数）",
                    "Invalid from timestamp (use an ISO-8601 UTC string or unix milliseconds)");
                return false;
            }
            filter.FromUtc = fromUtc;
        }

        if (obj["to"] != null && obj["to"]!.Type != JTokenType.Null)
        {
            if (!TryParseTimestamp(obj["to"], out DateTime? toUtc))
            {
                error = Localization.T("to 时间格式非法（支持 ISO-8601 UTC 字符串或 unix 毫秒数）",
                    "Invalid to timestamp (use an ISO-8601 UTC string or unix milliseconds)");
                return false;
            }
            filter.ToUtc = toUtc;
        }

        if (!TryReadOptionalStringFilter(obj, "key_id", out string? keyId) ||
            !TryReadOptionalStringFilter(obj, "endpoint", out string? endpoint) ||
            !TryReadOptionalStringFilter(obj, "ip", out string? ip) ||
            !TryReadOptionalStringFilter(obj, "source", out string? sourceTok) ||
            !TryReadOptionalStringFilter(obj, "cursor", out string? cursor))
        {
            error = Localization.T("过滤参数类型非法（必须为字符串）", "Invalid filter parameter type (must be a string)");
            return false;
        }

        filter.KeyId = NormalizeOptional(keyId);
        filter.Endpoint = NormalizeOptional(endpoint);
        filter.Ip = NormalizeOptional(ip);

        string sourceRaw = (sourceTok ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(sourceRaw))
            sourceRaw = SourceAll;
        if (sourceRaw != SourceAll && sourceRaw != SourceControl && sourceRaw != SourceTerminal && sourceRaw != SourceDanger)
        {
            error = Localization.T("source 参数非法（仅支持 all / control / terminal / danger）",
                "Invalid source parameter (supported: all / control / terminal / danger)");
            return false;
        }
        filter.Source = sourceRaw;

        filter.Cursor = NormalizeOptional(cursor);

        if (obj["limit"] != null && obj["limit"]!.Type != JTokenType.Null)
        {
            if (obj["limit"]!.Type != JTokenType.Integer)
            {
                error = Localization.T("limit 必须是正整数", "limit must be a positive integer");
                return false;
            }
            int parsedLimit;
            try
            {
                parsedLimit = obj["limit"]!.Value<int>();
            }
            catch
            {
                error = Localization.T("limit 必须是正整数", "limit must be a positive integer");
                return false;
            }

            if (parsedLimit <= 0)
            {
                error = Localization.T("limit 必须大于 0", "limit must be greater than 0");
                return false;
            }
            filter.Limit = Math.Min(parsedLimit, MaxLimit);
        }

        return true;
    }

    /// <summary>解析 ISO-8601 UTC 字符串或 unix 毫秒数。</summary>
    public static bool TryParseTimestamp(JToken? token, out DateTime? utc)
    {
        utc = null;
        if (token == null || token.Type == JTokenType.Null)
            return true;

        if (token.Type == JTokenType.Date)
        {
            object? raw = ((JValue)token).Value;
            if (raw is DateTimeOffset dtoVal)
            {
                utc = dtoVal.UtcDateTime;
                return true;
            }
            if (raw is DateTime dtVal)
            {
                utc = dtVal.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(dtVal, DateTimeKind.Utc)
                    : dtVal.ToUniversalTime();
                return true;
            }
        }

        if (token.Type == JTokenType.Integer)
        {
            return TryFromUnixMs(token.Value<long>(), out utc);
        }

        if (token.Type == JTokenType.String)
        {
            string s = (token.Value<string>() ?? "").Trim();
            if (s.Length == 0)
                return true;

            if (long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long unixMs))
                return TryFromUnixMs(unixMs, out utc);

            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
            {
                utc = dto.UtcDateTime;
                return true;
            }
        }

        return false;
    }

    private static bool TryFromUnixMs(long ms, out DateTime? utc)
    {
        try
        {
            utc = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            utc = null;
            return false;
        }
    }

    /// <summary>从磁盘文件加载并合并控制审计、终端审计与危险区审计条目（不存在的文件视为空）。</summary>
    public static List<DangerAuditItem> LoadFromFiles(
        string? controlLogPath,
        string? terminalAuditPath,
        string? dangerAuditPath = null)
    {
        var items = new List<DangerAuditItem>();

        string? controlJson = ReadTextSharedIfExists(controlLogPath);
        if (!string.IsNullOrEmpty(controlJson))
            items.AddRange(ParseControlLogJson(controlJson));

        string? terminalJsonl = ReadTextSharedIfExists(terminalAuditPath);
        if (!string.IsNullOrEmpty(terminalJsonl))
            items.AddRange(ParseTerminalAuditJsonl(terminalJsonl));

        string? dangerJsonl = ReadTextSharedIfExists(dangerAuditPath);
        if (!string.IsNullOrEmpty(dangerJsonl))
            items.AddRange(ParseDangerAuditJsonl(dangerJsonl));

        return items;
    }

    /// <summary>解析 control_log.json 文本为统一条目列表。</summary>
    public static List<DangerAuditItem> ParseControlLogJson(string? json)
    {
        var list = new List<DangerAuditItem>();
        if (string.IsNullOrWhiteSpace(json))
            return list;

        try
        {
            var root = ParseJObjectRaw(json!);
            if (root["entries"] is not JArray arr)
                return list;

            int idx = 0;
            foreach (var tok in arr)
            {
                if (tok is not JObject e) continue;
                try
                {
                    string rawTime = e["time"]?.ToString() ?? "";
                    DateTime ts = ParseStoredUtcOrMin(rawTime);
                    bool success = e["success"]?.Type == JTokenType.Boolean && e["success"]!.Value<bool>();
                    list.Add(new DangerAuditItem
                    {
                        Source = SourceControl,
                        TimestampUtc = ts,
                        TimeUtc = ts.ToString("o", CultureInfo.InvariantCulture),
                        KeyId = e["actor"]?.ToString() ?? "",
                        Ip = e["ip"]?.ToString() ?? "",
                        Endpoint = e["endpoint"]?.ToString() ?? "",
                        Success = success,
                        Message = e["message"]?.ToString() ?? "",
                        Body = e["body"]?.ToString() ?? "",
                        OriginalIndex = idx++,
                    });
                }
                catch
                {
                    // 单条畸形条目跳过，不影响其余记录
                }
            }
        }
        catch
        {
            // 文件损坏时按空处理，不抛异常
        }

        return list;
    }

    /// <summary>解析 terminal-audit.log（JSON Lines）文本为统一条目列表。</summary>
    public static List<DangerAuditItem> ParseTerminalAuditJsonl(string? jsonl)
    {
        var list = new List<DangerAuditItem>();
        if (string.IsNullOrWhiteSpace(jsonl))
            return list;

        int idx = 0;
        using var reader = new StringReader(jsonl!);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            try
            {
                var e = ParseJObjectRaw(line);
                string rawUtc = e["utc"]?.ToString() ?? "";
                DateTime ts = ParseStoredUtcOrMin(rawUtc);
                string ev = e["event"]?.ToString() ?? "";
                string? reason = e["reason"]?.Type == JTokenType.String ? e["reason"]!.Value<string>() : null;
                int? exitCode = e["exit_code"]?.Type == JTokenType.Integer ? e["exit_code"]!.Value<int>() : (int?)null;
                long? durationMs = e["duration_ms"]?.Type == JTokenType.Integer ? e["duration_ms"]!.Value<long>() : (long?)null;
                bool timedOut = e["timed_out"]?.Value<bool>() ?? false;
                bool truncated = e["truncated"]?.Value<bool>() ?? false;

                bool success = InferTerminalSuccess(ev, exitCode, timedOut, reason);
                list.Add(new DangerAuditItem
                {
                    Source = SourceTerminal,
                    TimestampUtc = ts,
                    TimeUtc = ts.ToString("o", CultureInfo.InvariantCulture),
                    KeyId = e["key_id"]?.ToString() ?? "",
                    Ip = e["remote_address"]?.ToString() ?? "",
                    Endpoint = "terminal:" + ev,
                    Success = success,
                    Message = reason ?? "",
                    TerminalEvent = ev,
                    SessionId = e["session_id"]?.Type == JTokenType.String ? e["session_id"]!.Value<string>() : null,
                    Command = e["command"]?.Type == JTokenType.String ? e["command"]!.Value<string>() : null,
                    ExitCode = exitCode,
                    DurationMs = durationMs,
                    TimedOut = timedOut,
                    Truncated = truncated,
                    Reason = reason,
                    OriginalIndex = idx++,
                });
            }
            catch
            {
                // 单行畸形 JSON 跳过，不影响其余行
            }
        }

        return list;
    }

    /// <summary>解析 danger-audit.log（JSON Lines）文本为统一条目列表。</summary>
    public static List<DangerAuditItem> ParseDangerAuditJsonl(string? jsonl)
    {
        var list = new List<DangerAuditItem>();
        if (string.IsNullOrWhiteSpace(jsonl))
            return list;

        int idx = 0;
        using var reader = new StringReader(jsonl!);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            try
            {
                var e = ParseJObjectRaw(line);
                string rawUtc = e["utc"]?.ToString() ?? "";
                DateTime ts = ParseStoredUtcOrMin(rawUtc);
                int status = e["status"]?.Type == JTokenType.Integer ? e["status"]!.Value<int>() : 0;

                list.Add(new DangerAuditItem
                {
                    Source = SourceDanger,
                    TimestampUtc = ts,
                    TimeUtc = ts.ToString("o", CultureInfo.InvariantCulture),
                    KeyId = e["key_id"]?.ToString() ?? "",
                    Ip = e["ip"]?.ToString() ?? "",
                    Endpoint = e["endpoint"]?.ToString() ?? "",
                    Body = e["body"]?.ToString() ?? "",
                    Success = e["success"]?.Value<bool>() ?? false,
                    Status = status,
                    Message = e["message"]?.ToString() ?? "",
                    OriginalIndex = idx++,
                });
            }
            catch
            {
                // 单行畸形 JSON 跳过，不影响其余行
            }
        }

        return list;
    }

    /// <summary>执行过滤、倒序排序与稳定游标分页。</summary>
    public static bool TryExecuteQuery(
        IEnumerable<DangerAuditItem>? allItems,
        DangerAuditQueryFilter filter,
        out DangerAuditPageResult? result,
        out string error)
    {
        result = null;
        error = "";
        filter ??= new DangerAuditQueryFilter();

        CursorToken? cursor = null;
        if (!string.IsNullOrEmpty(filter.Cursor))
        {
            if (!TryDecodeCursor(filter.Cursor!, out cursor))
            {
                error = Localization.T("cursor 无效或已损坏", "Invalid or malformed cursor");
                return false;
            }
        }

        int limit = filter.Limit <= 0 ? DefaultLimit : Math.Min(filter.Limit, MaxLimit);

        // 1. 过滤 + 稳定倒序排列（最新在前）
        var filtered = (allItems ?? Array.Empty<DangerAuditItem>())
            .Where(item => MatchesFilter(item, filter))
            .OrderByDescending(item => item.TimestampUtc.Ticks)
            .ThenByDescending(item => item.SourceRank)
            .ThenByDescending(item => item.OriginalIndex)
            .ToList();

        // 2. 应用游标：跳过 >= 游标边界的条目（新插入的更新时间戳自动跳过，不会导致翻页重复）
        IEnumerable<DangerAuditItem> afterCursor = filtered;
        if (cursor != null)
        {
            afterCursor = SkipBeforeCursor(filtered, cursor);
        }

        var page = new List<DangerAuditItem>(limit);
        bool hasMore = false;
        foreach (var item in afterCursor)
        {
            if (page.Count < limit)
            {
                page.Add(item);
            }
            else
            {
                hasMore = true;
                break;
            }
        }

        string? nextCursor = null;
        if (hasMore && page.Count > 0)
        {
            DangerAuditItem last = page[page.Count - 1];
            long lastTicks = last.TimestampUtc.Ticks;
            int lastRank = last.SourceRank;
            int sameInPage = 0;
            foreach (var p in page)
            {
                if (p.TimestampUtc.Ticks == lastTicks && p.SourceRank == lastRank)
                    sameInPage++;
            }

            int totalSkippedAtBoundary =
                cursor != null && cursor.Ticks == lastTicks && cursor.SourceRank == lastRank
                    ? cursor.SkipCount + sameInPage
                    : sameInPage;

            nextCursor = EncodeCursor(lastTicks, lastRank, totalSkippedAtBoundary);
        }

        result = new DangerAuditPageResult(page, nextCursor);
        return true;
    }

    /// <summary>导出全部审计记录（合并控制与终端，最旧在前）。</summary>
    public static DangerAuditExportResult ExecuteExport(
        IEnumerable<DangerAuditItem>? allItems,
        DateTime? nowUtc = null)
    {
        var sorted = (allItems ?? Array.Empty<DangerAuditItem>())
            .OrderBy(item => item.TimestampUtc.Ticks)
            .ThenBy(item => item.SourceRank)
            .ThenBy(item => item.OriginalIndex)
            .ToList();

        return new DangerAuditExportResult(sorted, (nowUtc ?? DateTime.UtcNow).ToUniversalTime());
    }

    /// <summary>端点匹配：以 <c>*</c> 结尾时按前缀匹配，否则精确匹配（大小写不敏感）。</summary>
    public static bool EndpointMatches(string? actualEndpoint, string? pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            return true;

        string actual = actualEndpoint ?? "";
        string pat = pattern!;
        if (pat.EndsWith("*", StringComparison.Ordinal))
        {
            string prefix = pat.Substring(0, pat.Length - 1);
            return actual.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(actual, pat, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesFilter(DangerAuditItem item, DangerAuditQueryFilter filter)
    {
        if (item == null) return false;

        if (!string.Equals(filter.Source, SourceAll, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(item.Source, filter.Source, StringComparison.OrdinalIgnoreCase))
            return false;

        if (filter.FromUtc.HasValue && item.TimestampUtc < filter.FromUtc.Value)
            return false;

        if (filter.ToUtc.HasValue && item.TimestampUtc > filter.ToUtc.Value)
            return false;

        if (!string.IsNullOrEmpty(filter.KeyId) &&
            !string.Equals(item.KeyId, filter.KeyId, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrEmpty(filter.Ip) &&
            !string.Equals(item.Ip, filter.Ip, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!EndpointMatches(item.Endpoint, filter.Endpoint))
            return false;

        return true;
    }

    private static IEnumerable<DangerAuditItem> SkipBeforeCursor(List<DangerAuditItem> sortedDesc, CursorToken cursor)
    {
        int remainingSkipAtBoundary = cursor.SkipCount;
        foreach (var item in sortedDesc)
        {
            long ticks = item.TimestampUtc.Ticks;
            if (ticks > cursor.Ticks)
                continue;

            if (ticks == cursor.Ticks)
            {
                if (item.SourceRank > cursor.SourceRank)
                    continue;
                if (item.SourceRank == cursor.SourceRank && remainingSkipAtBoundary > 0)
                {
                    remainingSkipAtBoundary--;
                    continue;
                }
            }

            yield return item;
        }
    }

    private sealed class CursorToken
    {
        public long Ticks { get; }
        public int SourceRank { get; }
        public int SkipCount { get; }

        public CursorToken(long ticks, int sourceRank, int skipCount)
        {
            Ticks = ticks;
            SourceRank = sourceRank;
            SkipCount = skipCount;
        }
    }

    private static string EncodeCursor(long ticks, int sourceRank, int skipCount)
    {
        string raw = $"v1|{ticks.ToString(CultureInfo.InvariantCulture)}|{sourceRank.ToString(CultureInfo.InvariantCulture)}|{skipCount.ToString(CultureInfo.InvariantCulture)}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    private static bool TryDecodeCursor(string encoded, out CursorToken? token)
    {
        token = null;
        try
        {
            byte[] bytes = Convert.FromBase64String(encoded);
            string raw = Encoding.UTF8.GetString(bytes);
            string[] parts = raw.Split('|');
            if (parts.Length != 4 || parts[0] != "v1")
                return false;

            if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sourceRank) ||
                !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int skipCount))
                return false;

            if (ticks < 0 || sourceRank < 0 || sourceRank > MaxSourceRank || skipCount <= 0)
                return false;

            token = new CursorToken(ticks, sourceRank, skipCount);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool InferTerminalSuccess(string ev, int? exitCode, bool timedOut, string? reason)
    {
        if (string.Equals(ev, "exec", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrEmpty(reason) && !timedOut && exitCode.HasValue && exitCode.Value == 0;

        if (string.Equals(ev, "ws_close", StringComparison.OrdinalIgnoreCase))
            return !timedOut && !string.Equals(reason, TerminalPolicy.ReasonOutputLimit, StringComparison.OrdinalIgnoreCase);

        return string.IsNullOrEmpty(reason);
    }

    private static DateTime ParseStoredUtcOrMin(string raw)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
        {
            return dto.UtcDateTime;
        }
        return DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
    }

    private static JObject ParseJObjectRaw(string json)
    {
        using var sr = new StringReader(json);
        using var reader = new Newtonsoft.Json.JsonTextReader(sr)
        {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
        };
        return JObject.Load(reader);
    }

    private static bool TryReadOptionalStringFilter(JObject obj, string key, out string? value)
    {
        value = null;
        JToken? tok = obj[key];
        if (tok == null || tok.Type == JTokenType.Null)
            return true;
        if (tok.Type != JTokenType.String)
            return false;
        value = tok.Value<string>();
        return true;
    }

    private static string? NormalizeOptional(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return value!.Trim();
    }

    private static string? ReadTextSharedIfExists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            if (!File.Exists(path))
                return null;
            using var fs = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            return sr.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }
}
