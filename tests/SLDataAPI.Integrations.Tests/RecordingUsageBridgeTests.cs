// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using SLDataAPI.Integrations;
using Xunit;

namespace SLDataAPI.Integrations.Tests;

[Collection("PluginEndpointRegistry")]
public class RecordingUsageBridgeTests : IDisposable
{
    public RecordingUsageBridgeTests()
    {
        Cleanup();
    }

    public void Dispose()
    {
        Cleanup();
    }

    private static void Cleanup()
    {
        PluginEndpointRegistry.Unregister(RecordingUsageBridge.PluginId);
        PluginEndpointRegistry.Unregister("other.plugin");
        RecordingUsageBridge.ResetForTests();
    }

    private static void RegisterEchoExpress()
    {
        bool ok = PluginEndpointRegistry.TryRegister(
            RecordingUsageBridge.PluginId,
            "EchoExpress",
            "1.0.0",
            new[] { "voice.usage" },
            null,
            null,
            out string err);
        Assert.True(ok, err);
    }

    [Fact]
    public void NeverPublished_GetLatestIsNull_AndLogsStatusOmitsRecordings()
    {
        Assert.Null(RecordingUsageBridge.GetLatest());
        Assert.False(RecordingUsageBridge.TryGetExceeded(out JObject? exceeded));
        Assert.Null(exceeded);

        var logsData = new JObject { ["code"] = "logs_size_warning", ["warning"] = false };
        RecordingUsageBridge.AttachToLogsStatus(logsData);
        Assert.Null(logsData["recordings"]);
    }

    [Fact]
    public void Publish_RejectsUnregisteredOrWrongPluginId()
    {
        const string validJson = "{\"total_bytes\":1024,\"warn_total_bytes\":2048,\"file_count\":2,\"exceeded\":false}";

        // 未注册 echoexpress 时拒绝
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId, validJson, RecordingUsageBridge.TransitionNone));
        Assert.Null(RecordingUsageBridge.GetLatest());

        // 注册非 echoexpress 插件时仍拒绝
        Assert.True(PluginEndpointRegistry.TryRegister("other.plugin", "Other", "1.0", null, null, null, out _));
        Assert.False(RecordingUsageBridge.Publish("other.plugin", validJson, RecordingUsageBridge.TransitionExceeded));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId, validJson, RecordingUsageBridge.TransitionNone));
        Assert.Null(RecordingUsageBridge.GetLatest());
    }

    [Fact]
    public void Publish_NormalizesFixedFourFields_AndDropsExtraFields()
    {
        RegisterEchoExpress();
        var events = new List<JObject>();
        RecordingUsageBridge.Changed += payload => events.Add(payload);

        string jsonWithExtra = "{\"total_bytes\":5000,\"warn_total_bytes\":4096,\"file_count\":3,\"exceeded\":true,\"secret\":\"leak\",\"extra\":123}";
        Assert.True(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId, jsonWithExtra, RecordingUsageBridge.TransitionExceeded));

        Assert.Single(events);
        JObject latest = RecordingUsageBridge.GetLatest()!;
        Assert.NotNull(latest);
        Assert.Equal(4, latest.Count);
        Assert.Equal(5000L, latest["total_bytes"]!.Value<long>());
        Assert.Equal(4096L, latest["warn_total_bytes"]!.Value<long>());
        Assert.Equal(3, latest["file_count"]!.Value<int>());
        Assert.True(latest["exceeded"]!.Value<bool>());
        Assert.Null(latest["secret"]);
        Assert.Null(latest["extra"]);

        // 附加到 /control/logs/status
        var logsData = new JObject { ["code"] = "logs_size_warning", ["warning"] = false };
        RecordingUsageBridge.AttachToLogsStatus(logsData);
        var rec = Assert.IsType<JObject>(logsData["recordings"]);
        Assert.Equal(5000L, rec["total_bytes"]!.Value<long>());
        Assert.True(rec["exceeded"]!.Value<bool>());

        // 返回副本隔离（外部修改不影响缓存）
        rec["total_bytes"] = 0;
        Assert.Equal(5000L, RecordingUsageBridge.GetLatest()!["total_bytes"]!.Value<long>());
    }

    [Fact]
    public void Publish_TransitionLifecycle_FiresChangedOnlyOnExceededAndRecovered()
    {
        RegisterEchoExpress();
        var events = new List<JObject>();
        RecordingUsageBridge.Changed += payload => events.Add(payload);

        // 正常态（none）：更新缓存但不推送 WS 事件
        Assert.True(RecordingUsageBridge.Publish(
            RecordingUsageBridge.PluginId,
            "{\"total_bytes\":512,\"warn_total_bytes\":1024,\"file_count\":1,\"exceeded\":false}",
            RecordingUsageBridge.TransitionNone));
        Assert.Empty(events);
        Assert.NotNull(RecordingUsageBridge.GetLatest());
        Assert.False(RecordingUsageBridge.TryGetExceeded(out _));

        // 跃迁超限（exceeded）：更新缓存并触发 WS 事件 + TryGetExceeded 为 true
        Assert.True(RecordingUsageBridge.Publish(
            RecordingUsageBridge.PluginId,
            "{\"total_bytes\":2048,\"warn_total_bytes\":1024,\"file_count\":4,\"exceeded\":true}",
            RecordingUsageBridge.TransitionExceeded));
        Assert.Single(events);
        Assert.True(events[0]["exceeded"]!.Value<bool>());
        Assert.True(RecordingUsageBridge.TryGetExceeded(out JObject? exceededPayload));
        Assert.Equal(2048L, exceededPayload!["total_bytes"]!.Value<long>());

        // 持续超限（none）：刷新数值但不重复推送
        Assert.True(RecordingUsageBridge.Publish(
            RecordingUsageBridge.PluginId,
            "{\"total_bytes\":3072,\"warn_total_bytes\":1024,\"file_count\":5,\"exceeded\":true}",
            RecordingUsageBridge.TransitionNone));
        Assert.Single(events);
        Assert.Equal(3072L, RecordingUsageBridge.GetLatest()!["total_bytes"]!.Value<long>());

        // 恢复（recovered）：推送恢复事件且 TryGetExceeded 回到 false
        Assert.True(RecordingUsageBridge.Publish(
            RecordingUsageBridge.PluginId,
            "{\"total_bytes\":256,\"warn_total_bytes\":1024,\"file_count\":1,\"exceeded\":false}",
            RecordingUsageBridge.TransitionRecovered));
        Assert.Equal(2, events.Count);
        Assert.False(events[1]["exceeded"]!.Value<bool>());
        Assert.False(RecordingUsageBridge.TryGetExceeded(out _));
    }

    [Fact]
    public void Publish_RejectsMalformedOversizedNegativeAndUnknownTransition()
    {
        RegisterEchoExpress();

        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId, "", RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId, "not-json", RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId, "[]", RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId,
            "{\"total_bytes\":1,\"warn_total_bytes\":2,\"file_count\":1,\"exceeded\":false} trailing",
            RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId,
            "{\"total_bytes\":-1,\"warn_total_bytes\":2,\"file_count\":1,\"exceeded\":false}",
            RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId,
            "{\"total_bytes\":1,\"warn_total_bytes\":-2,\"file_count\":1,\"exceeded\":false}",
            RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId,
            "{\"total_bytes\":1,\"warn_total_bytes\":2,\"file_count\":-1,\"exceeded\":false}",
            RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId,
            "{\"total_bytes\":1,\"warn_total_bytes\":2,\"file_count\":1,\"exceeded\":\"true\"}",
            RecordingUsageBridge.TransitionNone));
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId,
            "{\"total_bytes\":1,\"warn_total_bytes\":2,\"file_count\":1,\"exceeded\":false}",
            "bogus_transition"));

        string oversized = "{\"total_bytes\":1,\"warn_total_bytes\":2,\"file_count\":1,\"exceeded\":false,\"pad\":\""
            + new string('a', RecordingUsageBridge.MaxPayloadChars) + "\"}";
        Assert.False(RecordingUsageBridge.Publish(RecordingUsageBridge.PluginId, oversized, RecordingUsageBridge.TransitionNone));
        Assert.Null(RecordingUsageBridge.GetLatest());
    }

    [Fact]
    public void UnregisterEchoExpress_ClearsCache_AndIsolatesSubscriberExceptions()
    {
        RegisterEchoExpress();
        bool secondReached = false;
        RecordingUsageBridge.Changed += _ => throw new InvalidOperationException("boom");
        RecordingUsageBridge.Changed += _ => secondReached = true;

        Assert.True(RecordingUsageBridge.Publish(
            RecordingUsageBridge.PluginId,
            "{\"total_bytes\":2048,\"warn_total_bytes\":1024,\"file_count\":2,\"exceeded\":true}",
            RecordingUsageBridge.TransitionExceeded));
        Assert.True(secondReached);
        Assert.NotNull(RecordingUsageBridge.GetLatest());

        // 注销（含大小写不敏感）必须清空缓存
        Assert.True(PluginEndpointRegistry.Unregister("EchoExpress"));
        Assert.Null(RecordingUsageBridge.GetLatest());
        Assert.False(RecordingUsageBridge.TryGetExceeded(out _));
    }
}
