// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using SLDataAPI.Modules;
using SLDataAPI.Replay;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class MapModuleHostTests : IDisposable
{
    private static readonly string[] AllMapPaths =
    {
        "/control/map/layout",
        "/control/map/export",
        "/control/map/seed",
        "/control/map/status",
        "/control/map/facility",
    };

    public MapModuleHostTests()
    {
        SLDataApiModuleHost.ShutdownAll();
    }

    public void Dispose()
    {
        SLDataApiModuleHost.ShutdownAll();
    }

    private sealed class FakeMapModule : SLDataApiModuleBase, IMapModule
    {
        public const string FakeId = "sldataapi.module.map";
        public override string Id => FakeId;
        public override string Name => "Fake Map Module";

        public int WaitingCount { get; private set; }
        public int RoundStartedCount { get; private set; }
        public int ClearCount { get; private set; }
        public int ShutdownCount { get; private set; }
        public bool ThrowOnRoundStarted { get; set; }
        public Action? OnRoundStartedCallback { get; set; }
        public object? LayoutValue { get; set; }
        public int SeedValue { get; set; } = 12345;
        public List<Dictionary<string, object?>> RoomsValue { get; set; } = new();
        public List<string> HandledPaths { get; } = new();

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
            if (Array.IndexOf(AllMapPaths, path) >= 0)
            {
                HandledPaths.Add(path);
                result = (200, $"{{\"success\":true,\"message\":\"ok\",\"data\":{{\"path\":\"{path}\"}}}}");
                return true;
            }

            result = default;
            return false;
        }

        public object? GetLayout() => LayoutValue;
        public int ReadSeed() => SeedValue;
        public List<Dictionary<string, object?>> ExportRooms() => RoomsValue;

        public void OnWaitingForPlayers() => WaitingCount++;

        public void OnRoundStarted()
        {
            RoundStartedCount++;
            OnRoundStartedCallback?.Invoke();
            if (ThrowOnRoundStarted)
                throw new InvalidOperationException("boom");
        }

        public void Clear() => ClearCount++;

        public override void Shutdown() => ShutdownCount++;
    }

    private sealed class FakeReplayModule : SLDataApiModuleBase, IReplayModule
    {
        public const string FakeId = "sldataapi.module.replay";
        public override string Id => FakeId;
        public override string Name => "Fake Replay Module";
        public string EffectiveDir => "";
        public int RoundStartedCount { get; private set; }
        public Action? OnRoundStartedCallback { get; set; }

        public int ClampMaxRounds(int maxRounds) => maxRounds;
        public long ClampMaxFrameBytes(long maxFrameBytes) => maxFrameBytes;

        public bool TryHandleControl(
            string path,
            string body,
            string? actor,
            string? remoteAddress,
            bool isTls,
            out (int status, string json) result)
        {
            _ = path;
            _ = body;
            _ = actor;
            _ = remoteAddress;
            _ = isTls;
            result = default;
            return false;
        }

        public bool TryHandleHttpStream(
            Stream stream,
            string method,
            string path,
            string query,
            Dictionary<string, string> headers,
            string remoteIp,
            Config config,
            bool isTls)
        {
            _ = stream;
            _ = method;
            _ = path;
            _ = query;
            _ = headers;
            _ = remoteIp;
            _ = config;
            _ = isTls;
            return false;
        }

        public void OnWaitingForPlayers() { }

        public void OnRoundStarted()
        {
            RoundStartedCount++;
            OnRoundStartedCallback?.Invoke();
        }

        public void OnRoundEnded() { }
    }

    private static (int status, string json) DispatchLikeControlController(string path)
    {
        var mod = SLDataApiModuleHost.Map;
        if (mod == null)
            return SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.Map", path);
        return mod.TryHandleControl(path, "{}", "tester", "127.0.0.1", isTls: true, out var res)
            ? res
            : (404, "{\"success\":false,\"message\":\"not found\",\"code\":\"not_found\"}");
    }

    [Fact]
    public void UnloadedState_ExposesNullMapAndReturns503ForAllMapPaths()
    {
        Assert.Null(SLDataApiModuleHost.Map);

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.False(snapshot["map"]!.Value<bool>());

        foreach (string path in AllMapPaths)
        {
            var (status, json) = DispatchLikeControlController(path);
            Assert.Equal(503, status);

            var obj = JObject.Parse(json);
            Assert.False(obj["success"]!.Value<bool>());
            Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, obj["code"]!.ToString());
            Assert.Equal("SLDataAPI.Module.Map", obj["data"]!["module"]!.ToString());
            Assert.Equal(path, obj["data"]!["endpoint"]!.ToString());
        }
    }

    [Fact]
    public void RegisterDuplicateUnregisterAndShutdownAll_ManageMapLifecycle()
    {
        var map = new FakeMapModule();
        Assert.True(SLDataApiModuleHost.Register(map));
        Assert.Same(map, SLDataApiModuleHost.Map);
        Assert.Contains(FakeMapModule.FakeId, SLDataApiModuleHost.GetLoadedModuleIds());

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.True(snapshot["map"]!.Value<bool>());

        // Duplicate registration is rejected
        var dup = new FakeMapModule();
        Assert.False(SLDataApiModuleHost.Register(dup));
        Assert.Same(map, SLDataApiModuleHost.Map);

        // Unregister invokes Shutdown and clears Map
        Assert.True(SLDataApiModuleHost.Unregister(FakeMapModule.FakeId));
        Assert.Equal(1, map.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.Map);
        Assert.False(SLDataApiModuleHost.Unregister(FakeMapModule.FakeId));

        // ShutdownAll invokes Shutdown and resets Map
        var map2 = new FakeMapModule();
        Assert.True(SLDataApiModuleHost.Register(map2));
        Assert.Same(map2, SLDataApiModuleHost.Map);
        SLDataApiModuleHost.ShutdownAll();
        Assert.Equal(1, map2.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.Map);
    }

    [Fact]
    public void RouteDispatch_HandlesAllMapPaths_UnknownReturns404_UnloadedReturns503()
    {
        var map = new FakeMapModule();
        Assert.True(SLDataApiModuleHost.Register(map));

        foreach (string path in AllMapPaths)
        {
            var (status, json) = DispatchLikeControlController(path);
            Assert.Equal(200, status);
            var obj = JObject.Parse(json);
            Assert.True(obj["success"]!.Value<bool>());
            Assert.Equal(path, obj["data"]!["path"]!.ToString());
        }

        Assert.Equal(AllMapPaths, map.HandledPaths);

        // Unknown path returns false from TryHandleControl -> 404
        var (unknownStatus, _) = DispatchLikeControlController("/control/map/unknown");
        Assert.Equal(404, unknownStatus);

        // After unregistering -> 503 module_not_loaded
        Assert.True(SLDataApiModuleHost.Unregister(FakeMapModule.FakeId));
        var (unloadedStatus, unloadedJson) = DispatchLikeControlController("/control/map/layout");
        Assert.Equal(503, unloadedStatus);
        Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, JObject.Parse(unloadedJson)["code"]!.ToString());
    }

    [Fact]
    public void LifecycleHooks_InvokeMapBeforeReplayOnRoundStarted_AndIsolateExceptions()
    {
        var callOrder = new List<string>();
        var map = new FakeMapModule
        {
            OnRoundStartedCallback = () => callOrder.Add("map"),
        };
        var replay = new FakeReplayModule
        {
            OnRoundStartedCallback = () => callOrder.Add("replay"),
        };

        Assert.True(SLDataApiModuleHost.Register(map));
        Assert.True(SLDataApiModuleHost.Register(replay));

        SLDataApiModuleHost.OnWaitingForPlayers();
        Assert.Equal(1, map.WaitingCount);

        SLDataApiModuleHost.OnRoundStarted();
        Assert.Equal(1, map.RoundStartedCount);
        Assert.Equal(1, replay.RoundStartedCount);
        Assert.Equal(new[] { "map", "replay" }, callOrder);

        // If Map.OnRoundStarted throws, Replay.OnRoundStarted must still run
        callOrder.Clear();
        map.ThrowOnRoundStarted = true;
        SLDataApiModuleHost.OnRoundStarted();
        Assert.Equal(2, map.RoundStartedCount);
        Assert.Equal(2, replay.RoundStartedCount);
        Assert.Equal(new[] { "map", "replay" }, callOrder);
    }

    [Fact]
    public void MapDataContract_WorksWithReplayLookup_AndDegradesSafelyWhenUnloaded()
    {
        // Loaded path: ExportRooms returns List<Dictionary<string, object?>>
        var map = new FakeMapModule
        {
            SeedValue = 777,
            RoomsValue = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["name"] = "LczClassDSpawn",
                    ["zone"] = "LightContainment",
                    ["gx"] = 3,
                    ["gz"] = -2,
                    ["x"] = 45.0,
                    ["z"] = -30.0,
                    ["has_grid"] = true,
                },
            },
        };
        Assert.True(SLDataApiModuleHost.Register(map));

        ReplayRoomLookup loadedLookup = ReplayRoomLookup.FromExportedRooms(SLDataApiModuleHost.Map?.ExportRooms());
        Assert.Equal(1, loadedLookup.GridRoomCount);
        Assert.Equal((3, -2), loadedLookup.Resolve("LightContainment", "LczClassDSpawn", 45.0, -30.0));
        Assert.Equal(777, SLDataApiModuleHost.Map?.ReadSeed() ?? 0);

        // Unloaded path: safe degradation to null layout, empty rooms, seed=0
        Assert.True(SLDataApiModuleHost.Unregister(FakeMapModule.FakeId));
        IMapModule? missing = SLDataApiModuleHost.Map;
        object? layout = missing?.GetLayout();
        List<Dictionary<string, object?>>? rooms = missing?.ExportRooms();
        int seed = missing?.ReadSeed() ?? 0;

        Assert.Null(layout);
        Assert.Null(rooms);
        Assert.Equal(0, seed);

        ReplayRoomLookup emptyLookup = ReplayRoomLookup.FromExportedRooms(rooms);
        Assert.Equal(0, emptyLookup.GridRoomCount);

        var builder = new ReplayFrameBuilder(emptyLookup);
        JObject mapJson = builder.BuildMapJson(
            roundNumber: 1,
            roundStart: DateTime.UnixEpoch,
            durationMs: 0,
            seed: seed,
            writtenFrameCount: 0,
            droppedTicks: 0,
            truncated: false,
            layout: layout != null ? JToken.FromObject(layout) : null,
            rooms: rooms != null ? JToken.FromObject(rooms) : null);

        Assert.Equal(0, mapJson["seed"]!.Value<int>());
        Assert.Equal(JTokenType.Null, mapJson["layout"]!.Type);
        Assert.Empty((JArray)mapJson["rooms"]!);
    }
}
