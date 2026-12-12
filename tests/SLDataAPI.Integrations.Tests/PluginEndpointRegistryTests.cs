// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Integrations;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Integrations.Tests;

/// <summary>
/// 适配插件注册表（只读路由）：注册校验、发现列表、状态回调兜底、路由派发与错误映射。
/// 每个用例使用独立 id 并在结束时注销，避免进程级静态注册表互相污染。
/// </summary>
public sealed class PluginEndpointRegistryTests : IDisposable
{
    private readonly List<string> _ids = new();

    public PluginEndpointRegistryTests()
    {
        Localization.SetLanguage("zh-CN");
        PluginEndpointRegistry.ActionsEnabled = true;
        Log.Clear();
    }

    public void Dispose()
    {
        foreach (var id in _ids)
        {
            PluginEndpointRegistry.Unregister(id);
            PluginEndpointRegistry.RemoveInternal(id);
        }
        PluginEndpointRegistry.ActionsEnabled = false;
        Localization.SetLanguage("zh-CN");
    }

    private string NewId(string prefix = "com.example")
    {
        string id = prefix + "." + Guid.NewGuid().ToString("N").Substring(0, 12);
        _ids.Add(id);
        return id;
    }

    private static AdaptedRoute Route(string path, Func<AdaptedRouteRequest, string?> handler) =>
        new AdaptedRoute { Path = path, Handler = handler };

    private bool Register(string id, IEnumerable<AdaptedRoute>? routes = null, Func<string?>? status = null,
        IEnumerable<string>? caps = null) =>
        PluginEndpointRegistry.TryRegister(id, "Sample", "1.0.0", caps, status, routes, out _);

    [Fact]
    public void Register_ThenDiscover_ListsMetadataAndRoutes()
    {
        string id = NewId();
        Assert.True(PluginEndpointRegistry.TryRegister(id, "  Sample Plugin  ", " 2.1.0 ", new[] { "economy", " ", "shop " },
            null, new[] { Route("/balance/", _ => "{}") }, out string error));
        Assert.Equal("", error);

        Assert.True(PluginEndpointRegistry.TryGet(id, out var info));
        Assert.Equal("Sample Plugin", info!.name);
        Assert.Equal("2.1.0", info.version);
        Assert.Equal(new[] { "economy", "shop" }, info.capabilities);
        Assert.Equal(new[] { "balance" }, info.routes);

        Assert.Contains(PluginEndpointRegistry.Snapshot(), p => p.id == id);
        Assert.True(PluginEndpointRegistry.TryGet(id.ToUpperInvariant(), out _));
    }

    [Fact]
    public void DuplicateId_IsRejected_CaseInsensitively()
    {
        string id = NewId();
        Assert.True(Register(id));
        Assert.False(PluginEndpointRegistry.TryRegister(id.ToUpperInvariant(), "Other", "1", null, null, null, out string error));
        Assert.Contains("duplicate id", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".leading-dot")]
    [InlineData("has space")]
    [InlineData("slash/id")]
    [InlineData("../escape")]
    public void InvalidId_IsRejected(string id)
    {
        Assert.False(PluginEndpointRegistry.TryRegister(id, "n", "1", null, null, null, out string error));
        Assert.StartsWith("invalid id", error);
    }

    [Fact]
    public void IdLongerThan64_IsRejected()
    {
        string id = "a" + new string('b', 64);
        Assert.False(PluginEndpointRegistry.TryRegister(id, "n", "1", null, null, null, out _));
    }

    [Fact]
    public void InvalidNameVersionCapabilities_AreRejected()
    {
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "", "1", null, null, null, out var e1));
        Assert.Equal("invalid name", e1);
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), new string('n', 129), "1", null, null, null, out _));
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "n", new string('1', 33), null, null, null, out var e2));
        Assert.Equal("version too long", e2);
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "n", "1", new[] { new string('c', 65) }, null, null, out var e3));
        Assert.Equal("capability too long", e3);
        var many = Enumerable.Range(0, PluginEndpointRegistry.MaxCapabilityCount + 1).Select(i => "c" + i);
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "n", "1", many, null, null, out var e4));
        Assert.Equal("too many capabilities", e4);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("a..b")]
    [InlineData("_x")]
    [InlineData("dot.ted")]
    public void InvalidRoutePath_IsRejected(string path)
    {
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "n", "1", null, null,
            new[] { Route(path, _ => "{}") }, out string error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void RouteWithoutHandler_DuplicateRoutes_AndTooManyRoutes_AreRejected()
    {
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "n", "1", null, null,
            new[] { new AdaptedRoute { Path = "x" } }, out var e1));
        Assert.Equal("invalid route entry", e1);

        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "n", "1", null, null,
            new[] { Route("Same", _ => "{}"), Route("same", _ => "{}") }, out var e2));
        Assert.Contains("duplicate route", e2);

        var routes = Enumerable.Range(0, PluginEndpointRegistry.MaxRoutesPerPlugin + 1).Select(i => Route("r" + i, _ => "{}"));
        Assert.False(PluginEndpointRegistry.TryRegister(NewId(), "n", "1", null, null, routes, out var e3));
        Assert.Contains("too many routes", e3);

        var exact = Enumerable.Range(0, PluginEndpointRegistry.MaxRoutesPerPlugin).Select(i => Route("r" + i, _ => "{}"));
        Assert.True(PluginEndpointRegistry.TryRegister(NewId(), "n", "1", null, null, exact, out _));
    }

    [Fact]
    public void Unregister_RemovesPlugin_AndRouteBecomes404()
    {
        string id = NewId();
        Assert.True(Register(id, new[] { Route("x", _ => "{}") }));
        Assert.True(PluginEndpointRegistry.Unregister(id));
        Assert.False(PluginEndpointRegistry.Unregister(id));
        Assert.Equal(404, PluginEndpointRegistry.HandleRouteOnMainThread(id, "x").status);
    }

    [Fact]
    public void Route_Dispatch_PassesContext_AndMatchesCaseInsensitively()
    {
        string id = NewId();
        AdaptedRouteRequest? seen = null;
        Register(id, new[] { Route("Balance", r => { seen = r; return "{\"coins\":3}"; }) });

        var (status, json) = PluginEndpointRegistry.HandleRouteOnMainThread(id, "balance");

        Assert.Equal(200, status);
        Assert.Equal(3, JObject.Parse(json)["coins"]!.Value<int>());
        Assert.Equal(id, seen!.PluginId);
        Assert.Equal("Balance", seen.Path);
    }

    [Theory]
    [InlineData("../secret", 400)]
    [InlineData("a/b", 400)]
    [InlineData("a\\b", 400)]
    [InlineData("a b", 400)]
    [InlineData("missing", 404)]
    [InlineData("", 404)]
    public void Route_BadOrUnknownPath_IsRejected_WithoutCallingHandler(string path, int expected)
    {
        string id = NewId();
        bool called = false;
        Register(id, new[] { Route("ok", _ => { called = true; return "{}"; }) });

        var (status, json) = PluginEndpointRegistry.HandleRouteOnMainThread(id, path);

        Assert.Equal(expected, status);
        Assert.False(called);
        var err = JObject.Parse(json);
        Assert.False(err["success"]!.Value<bool>());
        Assert.False(string.IsNullOrEmpty(err["code"]!.Value<string>()));
    }

    [Fact]
    public void Route_UnknownPlugin_Is404()
    {
        var (status, json) = PluginEndpointRegistry.HandleRouteOnMainThread("com.example.none", "x");
        Assert.Equal(404, status);
        Assert.Contains("plugin not registered", json);
    }

    [Fact]
    public void Route_ResponseShapes_NullNonJsonTooLargeAndThrowing()
    {
        string id = NewId();
        Register(id, new[]
        {
            Route("empty", _ => null),
            Route("text", _ => "hello"),
            Route("big", _ => "\"" + new string('x', PluginEndpointRegistry.MaxRouteBodyBytes) + "\""),
            Route("boom", _ => throw new InvalidOperationException("kaboom")),
        });

        Assert.Equal((204, ""), PluginEndpointRegistry.HandleRouteOnMainThread(id, "empty"));

        var text = PluginEndpointRegistry.HandleRouteOnMainThread(id, "text");
        Assert.Equal(200, text.status);
        var wrapped = JObject.Parse(text.json);
        Assert.True(wrapped["ok"]!.Value<bool>());
        Assert.Equal("hello", wrapped["data"]!.Value<string>());

        Assert.Equal(413, PluginEndpointRegistry.HandleRouteOnMainThread(id, "big").status);

        var boom = PluginEndpointRegistry.HandleRouteOnMainThread(id, "boom");
        Assert.Equal(500, boom.status);
        Assert.DoesNotContain("kaboom", boom.json);
        Assert.True(Log.Contains("warn", "kaboom"));
    }

    [Fact]
    public void Status_IsOnlyCollectedOnRequest_AndIsCappedAndGuarded()
    {
        string ok = NewId(), big = NewId(), boom = NewId(), text = NewId();
        int calls = 0;
        Register(ok, status: () => { calls++; return "{\"online\":true}"; });
        Register(big, status: () => "\"" + new string('s', PluginEndpointRegistry.MaxStatusJsonBytes) + "\"");
        Register(boom, status: () => throw new Exception("status failure"));
        Register(text, status: () => "plain");

        var cheap = PluginEndpointRegistry.Snapshot();
        Assert.Equal(0, calls);
        Assert.All(cheap, p => Assert.Null(p.status));

        var live = PluginEndpointRegistry.CollectStatusesOnMainThread().ToDictionary(p => p.id);
        Assert.Equal(1, calls);
        Assert.True(live[ok].status!["online"]!.Value<bool>());
        Assert.Equal("status_too_large", live[big].status!["error"]!.Value<string>());
        Assert.Equal("status_failed", live[boom].status!["error"]!.Value<string>());
        Assert.Equal("plain", live[text].status!.Value<string>());
    }

    [Fact]
    public void Snapshot_IsSortedById()
    {
        string b = NewId("zz.sort"), a = NewId("aa.sort");
        Register(b);
        Register(a);
        var ids = PluginEndpointRegistry.Snapshot().Select(p => p.id).ToList();
        Assert.True(ids.IndexOf(a) < ids.IndexOf(b));
    }
}

/// <summary>
/// adapted_plugin_actions：写 / 动作路由的注册、开关对发现列表的影响、执行上下文与错误映射。
/// </summary>
public sealed class AdaptedActionsTests : IDisposable
{
    private readonly List<string> _ids = new();

    public AdaptedActionsTests()
    {
        Localization.SetLanguage("zh-CN");
        PluginEndpointRegistry.ActionsEnabled = true;
    }

    public void Dispose()
    {
        foreach (var id in _ids)
        {
            PluginEndpointRegistry.Unregister(id);
            PluginEndpointRegistry.RemoveInternal(id);
        }
        PluginEndpointRegistry.ActionsEnabled = false;
    }

    private string Registered()
    {
        string id = "com.example.act." + Guid.NewGuid().ToString("N").Substring(0, 12);
        _ids.Add(id);
        Assert.True(PluginEndpointRegistry.TryRegister(id, "Act", "1", null, null, null, out _));
        return id;
    }

    private static AdaptedAction Act(string path, Func<AdaptedActionRequest, string?> handler, string desc = "") =>
        new AdaptedAction { Path = path, Handler = handler, Description = desc };

    [Fact]
    public void ActionsSwitchOn_ExposesActionsInDiscovery()
    {
        // adapted_plugin_actions 的默认值在 Features 套件（Config26xDefaultsTests）里断言；这里只验证开关开启时的发现列表形态。
        string id = Registered();
        Assert.True(PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("give", _ => null) }, out _));
        Assert.True(PluginEndpointRegistry.TryGet(id, out var info));
        Assert.Equal(new[] { "give" }, info!.actions);
    }

    [Fact]
    public void ActionsSwitchOff_HidesActionsFromDiscovery_AndJsonOmitsField()
    {
        string id = Registered();
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("give", _ => null) }, out _);

        PluginEndpointRegistry.ActionsEnabled = false;
        Assert.True(PluginEndpointRegistry.TryGet(id, out var off));
        Assert.Null(off!.actions);
        Assert.False(JObject.Parse(JsonConvert.SerializeObject(off)).ContainsKey("actions"));

        PluginEndpointRegistry.ActionsEnabled = true;
        Assert.True(PluginEndpointRegistry.TryGet(id, out var on));
        Assert.Equal(new[] { "give" }, on!.actions);
        Assert.True(JObject.Parse(JsonConvert.SerializeObject(on)).ContainsKey("actions"));
    }

    [Fact]
    public void RegisterActions_RequiresPriorRegistration()
    {
        Assert.False(PluginEndpointRegistry.TryRegisterActions("com.example.unknown", new[] { Act("x", _ => null) }, out string error));
        Assert.Contains("not registered", error);
        Assert.False(PluginEndpointRegistry.TryRegisterActions("bad id", new[] { Act("x", _ => null) }, out error));
        Assert.Equal("invalid id", error);
    }

    [Fact]
    public void BuiltInWrapper_CannotReceiveActions()
    {
        string id = "builtin.wrapper." + Guid.NewGuid().ToString("N").Substring(0, 8);
        _ids.Add(id);
        PluginEndpointRegistry.UpsertInternal(id, "Builtin", "1", new[] { "detector" }, null);

        Assert.False(PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("x", _ => null) }, out string error));
        Assert.Contains("built-in", error);
        Assert.Equal(404, PluginEndpointRegistry.HandleActionOnMainThread(id, "x", "{}", "k", "http").status);
    }

    [Fact]
    public void InvalidActionEntries_AreRejected_AndKeepPreviousActions()
    {
        string id = Registered();
        Assert.True(PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("keep", _ => null) }, out _));

        Assert.False(PluginEndpointRegistry.TryRegisterActions(id, new[] { new AdaptedAction { Path = "x" } }, out var e1));
        Assert.Equal("invalid action entry", e1);
        Assert.False(PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("../x", _ => null) }, out var e2));
        Assert.Contains("invalid action path", e2);
        Assert.False(PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("A", _ => null), Act("a", _ => null) }, out var e3));
        Assert.Contains("duplicate action", e3);
        var many = Enumerable.Range(0, PluginEndpointRegistry.MaxActionsPerPlugin + 1).Select(i => Act("a" + i, _ => null));
        Assert.False(PluginEndpointRegistry.TryRegisterActions(id, many, out var e4));
        Assert.Contains("too many actions", e4);

        PluginEndpointRegistry.TryGet(id, out var info);
        Assert.Equal(new[] { "keep" }, info!.actions);
    }

    [Fact]
    public void ReRegisteringActions_ReplacesTheWholeSet()
    {
        string id = Registered();
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("old", _ => null) }, out _);
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("/new/", _ => null) }, out _);

        PluginEndpointRegistry.TryGet(id, out var info);
        Assert.Equal(new[] { "new" }, info!.actions);
        Assert.Equal(404, PluginEndpointRegistry.HandleActionOnMainThread(id, "old", "{}", "k", "http").status);
    }

    [Fact]
    public void Execute_PassesActorTransportAndBody_DefaultsEmptyBody()
    {
        string id = Registered();
        var seen = new List<AdaptedActionRequest>();
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("Give", r => { seen.Add(r); return "{\"ok\":true}"; }) }, out _);

        var (status, json) = PluginEndpointRegistry.HandleActionOnMainThread(id, "give", "{\"item\":\"coin\"}", "admin-key", "ws");
        Assert.Equal(200, status);
        Assert.True(JObject.Parse(json!)["ok"]!.Value<bool>());
        Assert.Equal("{\"item\":\"coin\"}", seen[0].BodyJson);
        Assert.Equal("admin-key", seen[0].Actor);
        Assert.Equal("ws", seen[0].Transport);
        Assert.Equal("Give", seen[0].Path);
        Assert.Equal(id, seen[0].PluginId);

        PluginEndpointRegistry.HandleActionOnMainThread(id, "give", "  ", null!, null!);
        Assert.Equal("{}", seen[1].BodyJson);
        Assert.Equal("", seen[1].Actor);
        Assert.Equal("", seen[1].Transport);
    }

    [Fact]
    public void Execute_ResponseShapes()
    {
        string id = Registered();
        PluginEndpointRegistry.TryRegisterActions(id, new[]
        {
            Act("none", _ => null),
            Act("text", _ => "done"),
            Act("big", _ => "\"" + new string('x', PluginEndpointRegistry.MaxRouteBodyBytes) + "\""),
        }, out _);

        Assert.Equal((200, (string?)null), PluginEndpointRegistry.HandleActionOnMainThread(id, "none", "{}", "k", "http"));
        var text = PluginEndpointRegistry.HandleActionOnMainThread(id, "text", "{}", "k", "http");
        Assert.Equal(200, text.status);
        Assert.Equal("\"done\"", text.json);
        Assert.Equal(413, PluginEndpointRegistry.HandleActionOnMainThread(id, "big", "{}", "k", "http").status);
    }

    [Fact]
    public void Execute_OversizedBody_Is413_WithoutCallingHandler()
    {
        string id = Registered();
        bool called = false;
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("x", _ => { called = true; return null; }) }, out _);

        string body = new string('b', PluginEndpointRegistry.MaxActionBodyBytes + 1);
        Assert.Equal(413, PluginEndpointRegistry.HandleActionOnMainThread(id, "x", body, "k", "http").status);
        Assert.False(called);
    }

    [Theory]
    [InlineData("../x", 400)]
    [InlineData("a/b", 400)]
    [InlineData("missing", 404)]
    [InlineData("", 404)]
    public void Execute_BadOrUnknownAction_IsRejected(string action, int expected)
    {
        string id = Registered();
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("x", _ => null) }, out _);
        Assert.Equal(expected, PluginEndpointRegistry.HandleActionOnMainThread(id, action, "{}", "k", "http").status);
    }

    [Fact]
    public void Execute_UnknownPlugin_Is404_AndBadPluginId_Is400()
    {
        Assert.Equal(404, PluginEndpointRegistry.HandleActionOnMainThread("com.example.nobody", "x", "{}", "k", "http").status);
        Assert.Equal(400, PluginEndpointRegistry.HandleActionOnMainThread("bad id", "x", "{}", "k", "http").status);
    }

    [Theory]
    [InlineData(403, 403)]
    [InlineData(409, 409)]
    [InlineData(400, 400)]
    [InlineData(500, 400)]
    [InlineData(302, 400)]
    public void Execute_AdaptedActionException_MapsTo4xxWithMessage(int thrown, int expected)
    {
        string id = Registered();
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("x", _ => throw new AdaptedActionException("拒绝：余额不足", thrown)) }, out _);

        var (status, json) = PluginEndpointRegistry.HandleActionOnMainThread(id, "x", "{}", "k", "http");
        Assert.Equal(expected, status);
        var err = JObject.Parse(json!);
        Assert.False(err["success"]!.Value<bool>());
        Assert.Equal("拒绝：余额不足", err["message"]!.Value<string>());
    }

    [Fact]
    public void Execute_UnexpectedException_Is500_AndDoesNotLeakDetails()
    {
        string id = Registered();
        PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("x", _ => throw new InvalidOperationException("db password=hunter2")) }, out _);

        var (status, json) = PluginEndpointRegistry.HandleActionOnMainThread(id, "x", "{}", "k", "http");
        Assert.Equal(500, status);
        Assert.DoesNotContain("hunter2", json);
        Assert.Contains("action handler error", json);
    }

    [Fact]
    public void ActionDescription_IsTrimmedAndCapped()
    {
        string id = Registered();
        Assert.True(PluginEndpointRegistry.TryRegisterActions(id, new[] { Act("x", _ => null, "  " + new string('d', 300)) }, out _));
        // 描述不进入发现列表；只验证超长描述不会导致注册失败
        PluginEndpointRegistry.TryGet(id, out var info);
        Assert.Equal(new[] { "x" }, info!.actions);
    }
}
