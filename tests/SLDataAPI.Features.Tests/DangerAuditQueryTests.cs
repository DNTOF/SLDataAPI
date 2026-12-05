// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class DangerAuditQueryTests
{
    private static List<DangerAuditItem> BuildSampleItems()
    {
        string controlJson = @"{
          ""entries"": [
            {""time"":""2026-12-05T01:00:00.0000000Z"",""actor"":""admin1"",""ip"":""10.0.0.1"",""endpoint"":""/control/moderation/kick"",""body"":""{\""target\"":\""1\""}"",""success"":true,""message"":""ok""},
            {""time"":""2026-12-05T01:02:00.0000000Z"",""actor"":""root"",""ip"":""10.0.0.9"",""endpoint"":""/control/danger/files/write"",""body"":""{\""path\"":\""/tmp/a\""}"",""success"":true,""message"":""ok""},
            {""time"":""2026-12-05T01:04:00.0000000Z"",""actor"":""admin2"",""ip"":""10.0.0.2"",""endpoint"":""/control/moderation/ban"",""body"":""{\""target\"":\""2\""}"",""success"":false,""message"":""not found""}
          ]
        }";

        string terminalJsonl =
            "{\"utc\":\"2026-12-05T01:01:00.0000000Z\",\"event\":\"exec\",\"key_id\":\"root\",\"remote_address\":\"10.0.0.9\",\"session_id\":null,\"command\":\"whoami\",\"exit_code\":0,\"duration_ms\":12,\"timed_out\":false,\"truncated\":false}\n" +
            "{\"utc\":\"2026-12-05T01:03:00.0000000Z\",\"event\":\"ws_open\",\"key_id\":\"root\",\"remote_address\":\"10.0.0.9\",\"session_id\":\"s1\",\"command\":null,\"exit_code\":null,\"duration_ms\":null,\"timed_out\":false,\"truncated\":false}\n" +
            "{\"utc\":\"2026-12-05T01:05:00.0000000Z\",\"event\":\"ws_close\",\"key_id\":\"root\",\"remote_address\":\"10.0.0.9\",\"session_id\":\"s1\",\"command\":null,\"exit_code\":0,\"duration_ms\":120000,\"timed_out\":true,\"truncated\":false,\"reason\":\"idle_timeout\"}\n";

        var merged = new List<DangerAuditItem>();
        merged.AddRange(DangerAuditQuery.ParseControlLogJson(controlJson));
        merged.AddRange(DangerAuditQuery.ParseTerminalAuditJsonl(terminalJsonl));
        return merged;
    }

    [Fact]
    public void Query_MergesControlAndTerminal_SortedNewestFirst()
    {
        var items = BuildSampleItems();
        Assert.True(DangerAuditQuery.TryExecuteQuery(items, new DangerAuditQueryFilter(), out var page, out string err), err);
        Assert.NotNull(page);
        Assert.Equal(6, page!.Items.Count);
        Assert.Null(page.NextCursor);

        // 01:05 -> 01:04 -> 01:03 -> 01:02 -> 01:01 -> 01:00
        Assert.Equal("terminal:ws_close", page.Items[0].Endpoint);
        Assert.Equal("terminal", page.Items[0].Source);
        Assert.False(page.Items[0].Success); // idle_timeout
        Assert.Equal("10.0.0.9", page.Items[0].Ip);

        Assert.Equal("/control/moderation/ban", page.Items[1].Endpoint);
        Assert.Equal("control", page.Items[1].Source);
        Assert.Equal("admin2", page.Items[1].KeyId);

        Assert.Equal("terminal:ws_open", page.Items[2].Endpoint);
        Assert.Equal("/control/danger/files/write", page.Items[3].Endpoint);
        Assert.Equal("terminal:exec", page.Items[4].Endpoint);
        Assert.True(page.Items[4].Success);
        Assert.Equal("/control/moderation/kick", page.Items[5].Endpoint);
    }

    [Fact]
    public void Query_FiltersBySourceKeyIpEndpointExactAndPrefixAndTimeRange()
    {
        var items = BuildSampleItems();

        // source=terminal
        Assert.True(DangerAuditQuery.TryParseQueryFilter("{\"source\":\"terminal\"}", out var fTerm, out _));
        Assert.True(DangerAuditQuery.TryExecuteQuery(items, fTerm, out var pTerm, out _));
        Assert.Equal(3, pTerm!.Items.Count);
        Assert.All(pTerm.Items, i => Assert.Equal("terminal", i.Source));

        // endpoint 前缀匹配 *
        Assert.True(DangerAuditQuery.TryParseQueryFilter("{\"endpoint\":\"/control/moderation/*\"}", out var fPrefix, out _));
        Assert.True(DangerAuditQuery.TryExecuteQuery(items, fPrefix, out var pPrefix, out _));
        Assert.Equal(2, pPrefix!.Items.Count);

        // endpoint 精确匹配
        Assert.True(DangerAuditQuery.TryParseQueryFilter("{\"endpoint\":\"terminal:exec\"}", out var fExact, out _));
        Assert.True(DangerAuditQuery.TryExecuteQuery(items, fExact, out var pExact, out _));
        Assert.Single(pExact!.Items);
        Assert.Equal("whoami", pExact.Items[0].Command);

        // key_id + ip
        Assert.True(DangerAuditQuery.TryParseQueryFilter("{\"key_id\":\"root\",\"ip\":\"10.0.0.9\"}", out var fRoot, out _));
        Assert.True(DangerAuditQuery.TryExecuteQuery(items, fRoot, out var pRoot, out _));
        Assert.Equal(4, pRoot!.Items.Count);

        // from (ISO-8601) + to (unix ms)
        long toMs = new DateTimeOffset(2026, 12, 5, 1, 3, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        string timeBody = $"{{\"from\":\"2026-12-05T01:01:00Z\",\"to\":{toMs}}}";
        Assert.True(DangerAuditQuery.TryParseQueryFilter(timeBody, out var fTime, out string tErr), tErr);
        Assert.True(DangerAuditQuery.TryExecuteQuery(items, fTime, out var pTime, out _));
        Assert.Equal(3, pTime!.Items.Count); // 01:03, 01:02, 01:01
    }

    [Fact]
    public void Query_StableCursorPaging_HandlesNewEntriesBetweenPagesAndEqualTimestamps()
    {
        var t0 = new DateTime(2026, 12, 5, 2, 0, 0, DateTimeKind.Utc);
        var items = new List<DangerAuditItem>
        {
            MakeControl(t0.AddSeconds(1), "k1", "/control/a", 0),
            MakeControl(t0.AddSeconds(2), "k2", "/control/b", 1),
            // 三个完全相同时间戳的记录，验证游标在同时间戳下仍稳定翻页
            MakeControl(t0.AddSeconds(3), "k3a", "/control/c1", 2),
            MakeControl(t0.AddSeconds(3), "k3b", "/control/c2", 3),
            MakeControl(t0.AddSeconds(3), "k3c", "/control/c3", 4),
            MakeControl(t0.AddSeconds(4), "k4", "/control/d", 5),
        };

        var collected = new List<string>();
        string? cursor = null;

        // 第 1 页（limit=2）
        Assert.True(DangerAuditQuery.TryExecuteQuery(items, new DangerAuditQueryFilter { Limit = 2, Cursor = cursor }, out var p1, out _));
        Assert.Equal(2, p1!.Items.Count);
        Assert.NotNull(p1.NextCursor);
        collected.AddRange(p1.Items.Select(x => x.Endpoint));
        cursor = p1.NextCursor;

        // 模拟第 1 页与第 2 页之间新增了两条更新的审计日志（例如查询自身被记入审计）
        items.Add(MakeControl(t0.AddSeconds(10), "root", "/control/danger/audit/query", 6));
        items.Add(MakeControl(t0.AddSeconds(11), "root", "/control/danger/audit/query", 7));

        // 继续翻页：不得重复也不得漏项
        int safety = 0;
        while (cursor != null && safety++ < 10)
        {
            Assert.True(DangerAuditQuery.TryExecuteQuery(items, new DangerAuditQueryFilter { Limit = 2, Cursor = cursor }, out var next, out _));
            collected.AddRange(next!.Items.Select(x => x.Endpoint));
            cursor = next.NextCursor;
        }

        Assert.Null(cursor);
        Assert.Equal(new[] { "/control/d", "/control/c3", "/control/c2", "/control/c1", "/control/b", "/control/a" }, collected);
    }

    [Fact]
    public void Query_RejectsInvalidSourceLimitAndCursor()
    {
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"source\":\"invalid\"}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"limit\":0}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"from\":\"not-a-date\"}", out _, out _));

        // 超过 1000 时钳制到 1000
        Assert.True(DangerAuditQuery.TryParseQueryFilter("{\"limit\":5000}", out var clamped, out _));
        Assert.Equal(1000, clamped.Limit);

        // 非法游标拒绝
        Assert.False(DangerAuditQuery.TryExecuteQuery(BuildSampleItems(), new DangerAuditQueryFilter { Cursor = "!!!bad-cursor!!!" }, out _, out _));
    }

    [Fact]
    public void Export_ReturnsAllItemsOldestFirstWithCountAndTimestamp()
    {
        var items = BuildSampleItems();
        var now = new DateTime(2026, 12, 5, 3, 0, 0, DateTimeKind.Utc);
        var exp = DangerAuditQuery.ExecuteExport(items, now);

        Assert.Equal(6, exp.Count);
        Assert.Equal("/control/moderation/kick", exp.Items[0].Endpoint);
        Assert.Equal("terminal:exec", exp.Items[1].Endpoint);
        Assert.Equal("terminal:ws_close", exp.Items[5].Endpoint);

        JObject data = exp.ToDataJObject();
        Assert.Equal(6, (int)data["count"]!);
        Assert.Equal(now.ToString("o"), (string?)data["exported_utc"]);
        Assert.Equal(6, ((JArray)data["items"]!).Count);
    }

    [Fact]
    public void LoadFromFiles_ReadsControlJsonAndTerminalJsonlFromDisk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sld_audit_load_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string ctrlPath = Path.Combine(dir, "control_log.json");
            string termPath = Path.Combine(dir, "terminal-audit.log");
            File.WriteAllText(ctrlPath, "{\"entries\":[{\"time\":\"2026-12-05T04:00:00Z\",\"actor\":\"root\",\"ip\":\"127.0.0.1\",\"endpoint\":\"/control/danger/files/mkdir\",\"body\":\"{\\\"path\\\":\\\"/tmp/x\\\"}\",\"success\":true,\"message\":\"ok\"}]}");
            File.WriteAllText(termPath, "{\"utc\":\"2026-12-05T04:01:00Z\",\"event\":\"exec\",\"key_id\":\"root\",\"remote_address\":\"127.0.0.1\",\"session_id\":null,\"command\":\"id\",\"exit_code\":0,\"duration_ms\":5,\"timed_out\":false,\"truncated\":false}\n");

            var items = DangerAuditQuery.LoadFromFiles(ctrlPath, termPath);
            Assert.Equal(2, items.Count);

            Assert.True(DangerAuditQuery.TryExecuteQuery(items, new DangerAuditQueryFilter(), out var page, out _));
            Assert.Equal("terminal:exec", page!.Items[0].Endpoint);
            Assert.Equal("/control/danger/files/mkdir", page.Items[1].Endpoint);
            Assert.Equal("127.0.0.1", page.Items[1].Ip);

            // 也验证已由默认 JObject.Parse 转为 JTokenType.Date 的 token 能被正确解析
            var parsed = JObject.Parse("{\"from\":\"2026-12-05T04:00:30Z\"}");
            Assert.True(DangerAuditQuery.TryParseTimestamp(parsed["from"], out DateTime? dt));
            Assert.Equal(new DateTime(2026, 12, 5, 4, 0, 30, DateTimeKind.Utc), dt);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static DangerAuditItem MakeControl(DateTime utc, string keyId, string endpoint, int idx) =>
        new DangerAuditItem
        {
            Source = DangerAuditQuery.SourceControl,
            TimestampUtc = utc,
            TimeUtc = utc.ToString("o"),
            KeyId = keyId,
            Ip = "127.0.0.1",
            Endpoint = endpoint,
            Success = true,
            Message = "ok",
            Body = "{}",
            OriginalIndex = idx,
        };
}
