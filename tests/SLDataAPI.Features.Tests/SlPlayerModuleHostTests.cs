// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using Newtonsoft.Json.Linq;
using SLDataAPI.Modules;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class SlPlayerModuleHostTests : IDisposable
{
    private const string SlPlayerPath = "/control/plugins/slplayer";

    public SlPlayerModuleHostTests()
    {
        SLDataApiModuleHost.ShutdownAll();
    }

    public void Dispose()
    {
        SLDataApiModuleHost.ShutdownAll();
    }

    private sealed class FakeSlPlayerModule : SLDataApiModuleBase, ISlPlayerModule
    {
        public const string FakeId = "sldataapi.module.slplayer";
        public override string Id => FakeId;
        public override string Name => "Fake SlPlayer Module";

        public int ShutdownCount { get; private set; }
        public int HandledCount { get; private set; }

        public bool TryHandleControl(
            string path,
            string body,
            string? actor,
            string? remoteAddress,
            bool isTls,
            out (int status, string json) result)
        {
            _ = body;
            _ = actor;
            _ = remoteAddress;
            _ = isTls;
            if (path == SlPlayerPath)
            {
                HandledCount++;
                result = (200, $"{{\"success\":true,\"message\":\"ok\",\"data\":{{\"path\":\"{path}\"}}}}");
                return true;
            }

            result = default;
            return false;
        }

        public override void Shutdown() => ShutdownCount++;
    }

    private static (int status, string json) DispatchLikeControlController(string path)
    {
        var mod = SLDataApiModuleHost.SlPlayer;
        if (mod == null)
            return SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.SlPlayer", path);
        return mod.TryHandleControl(path, "{}", "tester", "127.0.0.1", isTls: true, out var res)
            ? res
            : (404, "{\"success\":false,\"message\":\"not found\",\"code\":\"not_found\"}");
    }

    [Fact]
    public void UnloadedState_ExposesNullSlPlayerAndReturns503()
    {
        Assert.Null(SLDataApiModuleHost.SlPlayer);

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.False(snapshot["slplayer"]!.Value<bool>());

        var (status, json) = DispatchLikeControlController(SlPlayerPath);
        Assert.Equal(503, status);

        var obj = JObject.Parse(json);
        Assert.False(obj["success"]!.Value<bool>());
        Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, obj["code"]!.ToString());
        Assert.Equal("SLDataAPI.Module.SlPlayer", obj["data"]!["module"]!.ToString());
        Assert.Equal(SlPlayerPath, obj["data"]!["endpoint"]!.ToString());
    }

    [Fact]
    public void RegisterDuplicateUnregisterAndShutdownAll_ManageSlPlayerLifecycle()
    {
        var mod = new FakeSlPlayerModule();
        Assert.True(SLDataApiModuleHost.Register(mod));
        Assert.Same(mod, SLDataApiModuleHost.SlPlayer);
        Assert.Contains(FakeSlPlayerModule.FakeId, SLDataApiModuleHost.GetLoadedModuleIds());

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.True(snapshot["slplayer"]!.Value<bool>());

        // Duplicate registration is rejected
        var dup = new FakeSlPlayerModule();
        Assert.False(SLDataApiModuleHost.Register(dup));
        Assert.Same(mod, SLDataApiModuleHost.SlPlayer);

        // Unregister invokes Shutdown and clears SlPlayer
        Assert.True(SLDataApiModuleHost.Unregister(FakeSlPlayerModule.FakeId));
        Assert.Equal(1, mod.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.SlPlayer);
        Assert.False(SLDataApiModuleHost.Unregister(FakeSlPlayerModule.FakeId));

        // ShutdownAll invokes Shutdown and resets SlPlayer
        var mod2 = new FakeSlPlayerModule();
        Assert.True(SLDataApiModuleHost.Register(mod2));
        Assert.Same(mod2, SLDataApiModuleHost.SlPlayer);
        SLDataApiModuleHost.ShutdownAll();
        Assert.Equal(1, mod2.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.SlPlayer);
    }

    [Fact]
    public void RouteDispatch_HandlesSlPlayerPath_UnknownReturns404_UnloadedReturns503()
    {
        var mod = new FakeSlPlayerModule();
        Assert.True(SLDataApiModuleHost.Register(mod));

        var (status, json) = DispatchLikeControlController(SlPlayerPath);
        Assert.Equal(200, status);
        var obj = JObject.Parse(json);
        Assert.True(obj["success"]!.Value<bool>());
        Assert.Equal(SlPlayerPath, obj["data"]!["path"]!.ToString());
        Assert.Equal(1, mod.HandledCount);

        // Unknown path returns false from TryHandleControl -> 404
        var (unknownStatus, _) = DispatchLikeControlController("/control/plugins/unknown");
        Assert.Equal(404, unknownStatus);

        // After unregistering -> 503 module_not_loaded
        Assert.True(SLDataApiModuleHost.Unregister(FakeSlPlayerModule.FakeId));
        var (unloadedStatus, unloadedJson) = DispatchLikeControlController(SlPlayerPath);
        Assert.Equal(503, unloadedStatus);
        Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, JObject.Parse(unloadedJson)["code"]!.ToString());
    }
}
