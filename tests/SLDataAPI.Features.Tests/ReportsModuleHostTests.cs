// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LabApi.Features.Wrappers;
using Newtonsoft.Json.Linq;
using SLDataAPI.Module.Reports;
using SLDataAPI.Modules;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ReportsModuleHostTests : IDisposable
{
    private const string ReportsPath = "/control/reports";

    public ReportsModuleHostTests()
    {
        SLDataApiModuleHost.ShutdownAll();
        Log.Clear();
    }

    public void Dispose()
    {
        SLDataApiModuleHost.ShutdownAll();
        Log.Clear();
    }

    private sealed class FakeReportsModule : SLDataApiModuleBase, IReportsModule
    {
        public const string FakeId = "sldataapi.module.reports";
        public override string Id => FakeId;
        public override string Name => "Fake Reports Module";

        public int ShutdownCount { get; private set; }
        public int HandledCount { get; private set; }
        public int JoinedCount { get; private set; }
        public int LeftCount { get; private set; }
        public bool ThrowOnPlayerLeft { get; set; }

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
            if (path == ReportsPath)
            {
                HandledCount++;
                result = (200, $"{{\"success\":true,\"message\":\"ok\",\"data\":{{\"path\":\"{path}\"}}}}");
                return true;
            }

            result = default;
            return false;
        }

        public void OnPlayerJoined(Player player)
        {
            _ = player;
            JoinedCount++;
        }

        public void OnPlayerLeft(Player player)
        {
            _ = player;
            LeftCount++;
            if (ThrowOnPlayerLeft)
                throw new InvalidOperationException("reports left boom");
        }

        public override void Shutdown() => ShutdownCount++;
    }

    private sealed class FakeDisplayKitModule : SLDataApiModuleBase, IDisplayKitModule
    {
        public const string FakeId = "sldataapi.module.displaykit";
        public override string Id => FakeId;
        public override string Name => "Fake DisplayKit Module";

        public int LeftCount { get; private set; }
        public bool ThrowOnPlayerLeft { get; set; }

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

        public object? GetCompactStatus() => null;
        public void OnWaitingForPlayers() { }

        public void OnPlayerLeft(Player player)
        {
            _ = player;
            LeftCount++;
            if (ThrowOnPlayerLeft)
                throw new InvalidOperationException("displaykit left boom");
        }
    }

    private static (int status, string json) DispatchLikeControlController(string path)
    {
        var mod = SLDataApiModuleHost.Reports;
        if (mod == null)
            return SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.Reports", path);
        return mod.TryHandleControl(path, "{}", "tester", "127.0.0.1", isTls: true, out var res)
            ? res
            : (404, "{\"success\":false,\"message\":\"not found\",\"code\":\"not_found\"}");
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sldataapi_reports_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void UnloadedState_ExposesNullReportsAndReturns503()
    {
        Assert.Null(SLDataApiModuleHost.Reports);

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.False(snapshot["reports"]!.Value<bool>());

        var (status, json) = DispatchLikeControlController(ReportsPath);
        Assert.Equal(503, status);

        var obj = JObject.Parse(json);
        Assert.False(obj["success"]!.Value<bool>());
        Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, obj["code"]!.ToString());
        Assert.Equal("SLDataAPI.Module.Reports", obj["data"]!["module"]!.ToString());
        Assert.Equal(ReportsPath, obj["data"]!["endpoint"]!.ToString());
    }

    [Fact]
    public void RegisterDuplicateUnregisterAndShutdownAll_ManageReportsLifecycle()
    {
        var mod = new FakeReportsModule();
        Assert.True(SLDataApiModuleHost.Register(mod));
        Assert.Same(mod, SLDataApiModuleHost.Reports);
        Assert.Contains(FakeReportsModule.FakeId, SLDataApiModuleHost.GetLoadedModuleIds());

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.True(snapshot["reports"]!.Value<bool>());

        // Duplicate registration is rejected
        var dup = new FakeReportsModule();
        Assert.False(SLDataApiModuleHost.Register(dup));
        Assert.Same(mod, SLDataApiModuleHost.Reports);

        // Unregister invokes Shutdown and clears Reports
        Assert.True(SLDataApiModuleHost.Unregister(FakeReportsModule.FakeId));
        Assert.Equal(1, mod.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.Reports);
        Assert.False(SLDataApiModuleHost.Unregister(FakeReportsModule.FakeId));

        // ShutdownAll invokes Shutdown and resets Reports
        var mod2 = new FakeReportsModule();
        Assert.True(SLDataApiModuleHost.Register(mod2));
        Assert.Same(mod2, SLDataApiModuleHost.Reports);
        SLDataApiModuleHost.ShutdownAll();
        Assert.Equal(1, mod2.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.Reports);
    }

    [Fact]
    public void RouteDispatch_HandlesReportsPath_UnknownReturns404_UnloadedReturns503()
    {
        var mod = new FakeReportsModule();
        Assert.True(SLDataApiModuleHost.Register(mod));

        var (status, json) = DispatchLikeControlController(ReportsPath);
        Assert.Equal(200, status);
        var obj = JObject.Parse(json);
        Assert.True(obj["success"]!.Value<bool>());
        Assert.Equal(ReportsPath, obj["data"]!["path"]!.ToString());
        Assert.Equal(1, mod.HandledCount);

        // Unknown path returns false from TryHandleControl -> 404
        var (unknownStatus, _) = DispatchLikeControlController("/control/reports/unknown");
        Assert.Equal(404, unknownStatus);

        // After unregistering -> 503 module_not_loaded
        Assert.True(SLDataApiModuleHost.Unregister(FakeReportsModule.FakeId));
        var (unloadedStatus, unloadedJson) = DispatchLikeControlController(ReportsPath);
        Assert.Equal(503, unloadedStatus);
        Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, JObject.Parse(unloadedJson)["code"]!.ToString());
    }

    [Fact]
    public void PlayerLifecycleHooks_NotifyReportsAndIsolateExceptions()
    {
        var reports = new FakeReportsModule();
        var displayKit = new FakeDisplayKitModule();

        Assert.True(SLDataApiModuleHost.Register(reports));
        Assert.True(SLDataApiModuleHost.Register(displayKit));

        var player = new Player();
        SLDataApiModuleHost.OnPlayerJoined(player);
        Assert.Equal(1, reports.JoinedCount);

        SLDataApiModuleHost.OnPlayerLeft(player);
        Assert.Equal(1, reports.LeftCount);
        Assert.Equal(1, displayKit.LeftCount);

        // If DisplayKit.OnPlayerLeft throws, Reports.OnPlayerLeft still runs
        displayKit.ThrowOnPlayerLeft = true;
        SLDataApiModuleHost.OnPlayerLeft(player);
        Assert.Equal(2, displayKit.LeftCount);
        Assert.Equal(2, reports.LeftCount);

        // If Reports.OnPlayerLeft throws, DisplayKit.OnPlayerLeft still runs
        displayKit.ThrowOnPlayerLeft = false;
        reports.ThrowOnPlayerLeft = true;
        SLDataApiModuleHost.OnPlayerLeft(player);
        Assert.Equal(3, reports.LeftCount);
        Assert.Equal(3, displayKit.LeftCount);
    }

    [Fact]
    public void ReportStorage_AppendListAndMarkHandled_PersistsAtomically()
    {
        string dir = CreateTempDir();
        try
        {
            string filePath = Path.Combine(dir, "reports.json");
            var storage = new ReportStorage(filePath, maxRecords: 10, rateLimit: 5, rateWindowMinutes: 30);

            Assert.Empty(storage.ListPending());

            storage.AppendRecord(new ReportRecord
            {
                id = "r1",
                reporter_steam64 = "76561198000000001",
                reporter_name = "Alice",
                reporter_ip = "192.0.2.1",
                target_steam64 = "76561198000000002",
                target_name = "Bob",
                reason = "TK",
                reported_at = "2026-12-20T00:00:00.0000000Z",
                status = "pending",
            });

            storage.AppendRecord(new ReportRecord
            {
                id = "r2",
                reporter_steam64 = "76561198000000003",
                reporter_name = "Carol",
                target_steam64 = "76561198000000004",
                target_name = "Dave",
                reason = "Griefing",
                reported_at = "2026-12-20T00:01:00.0000000Z",
                status = "pending",
            });

            Assert.False(File.Exists(filePath + ".tmp"));

            var pending = storage.ListPending();
            Assert.Equal(2, pending.Count);
            Assert.Equal(new[] { "r1", "r2" }, pending.Select(r => r.id).ToArray());

            Assert.True(storage.MarkHandled("r1"));
            Assert.False(storage.MarkHandled("r1"));
            Assert.False(storage.MarkHandled("missing"));
            Assert.False(File.Exists(filePath + ".tmp"));

            var reloaded = new ReportStorage(filePath, maxRecords: 10, rateLimit: 5, rateWindowMinutes: 30);
            var remaining = reloaded.ListPending();
            Assert.Single(remaining);
            Assert.Equal("r2", remaining[0].id);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ReportStorage_OverflowPruning_DeletesOldestHandledAndPreservesPending()
    {
        string dir = CreateTempDir();
        try
        {
            string filePath = Path.Combine(dir, "reports.json");
            var storage = new ReportStorage(filePath, maxRecords: 2, rateLimit: 5, rateWindowMinutes: 30);

            storage.AppendRecord(new ReportRecord { id = "h1", reported_at = "2026-12-20T00:01:00Z", status = "handled" });
            storage.AppendRecord(new ReportRecord { id = "h2", reported_at = "2026-12-20T00:02:00Z", status = "handled" });
            storage.AppendRecord(new ReportRecord { id = "p1", reported_at = "2026-12-20T00:03:00Z", status = "pending" });

            // h1 (oldest handled) should be pruned, leaving h2 and p1
            var allAfterPrune = JObject.Parse(File.ReadAllText(filePath))["reports"]!
                .Select(t => t["id"]!.ToString()).ToArray();
            Assert.Equal(new[] { "h2", "p1" }, allAfterPrune);

            // Handle h2 -> pending only after adding two pending records
            storage.AppendRecord(new ReportRecord { id = "p2", reported_at = "2026-12-20T00:04:00Z", status = "pending" });
            var afterSecondPrune = JObject.Parse(File.ReadAllText(filePath))["reports"]!
                .Select(t => t["id"]!.ToString()).ToArray();
            Assert.Equal(new[] { "p1", "p2" }, afterSecondPrune);

            // Adding more pending records must NOT delete any pending record and should warn only once
            Log.Clear();
            storage.AppendRecord(new ReportRecord { id = "p3", reported_at = "2026-12-20T00:05:00Z", status = "pending" });
            storage.AppendRecord(new ReportRecord { id = "p4", reported_at = "2026-12-20T00:06:00Z", status = "pending" });

            var pendingIds = storage.ListPending().Select(r => r.id).ToArray();
            Assert.Equal(new[] { "p1", "p2", "p3", "p4" }, pendingIds);
            Assert.Equal(1, Log.Entries.Count(e => e.Level == "warn"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ReportStorage_CorruptJson_ReturnsEmptyWithoutDeletingFile()
    {
        string dir = CreateTempDir();
        try
        {
            string filePath = Path.Combine(dir, "reports.json");
            const string corrupt = "{ not valid json";
            File.WriteAllText(filePath, corrupt);

            var storage = new ReportStorage(filePath, maxRecords: 10, rateLimit: 5, rateWindowMinutes: 30);
            Assert.Empty(storage.ListPending());
            Assert.True(File.Exists(filePath));
            Assert.Equal(corrupt, File.ReadAllText(filePath));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ReportStorage_RateLimiter_EnforcesSlidingWindow()
    {
        var storage = new ReportStorage("", maxRecords: 10, rateLimit: 2, rateWindowMinutes: 30);
        var t0 = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(storage.TryConsumeRateSlot("userA", t0));
        Assert.True(storage.TryConsumeRateSlot("userA", t0.AddMinutes(10)));
        Assert.False(storage.TryConsumeRateSlot("userA", t0.AddMinutes(20)));

        // Independent key is unaffected
        Assert.True(storage.TryConsumeRateSlot("userB", t0.AddMinutes(20)));

        // First slot expires strictly after 30 minutes
        Assert.False(storage.TryConsumeRateSlot("userA", t0.AddMinutes(30)));
        Assert.True(storage.TryConsumeRateSlot("userA", t0.AddMinutes(30).AddSeconds(1)));
    }

    [Fact]
    public void ReportStorage_ExtractSteam64AndTailId()
    {
        Assert.Equal("76561198000001234", ReportStorage.ExtractSteam64("76561198000001234@steam"));
        Assert.Equal("1234", ReportStorage.FormatTailId("76561198000001234@steam"));

        Assert.Equal("admin@northwood", ReportStorage.ExtractSteam64("admin@northwood"));
        Assert.Equal("wood", ReportStorage.FormatTailId("admin@northwood"));

        Assert.Equal("", ReportStorage.ExtractSteam64(null));
        Assert.Equal("ab", ReportStorage.FormatTailId("ab"));
    }
}
