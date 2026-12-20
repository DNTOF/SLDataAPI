// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using Newtonsoft.Json.Linq;
using SLDataAPI.Control;
using SLDataAPI.Modules;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class DangerZoneModuleHostTests : IDisposable
{
    private static readonly string[] FileEndpoints =
    {
        "/control/files/list",
        "/control/files/read",
        "/control/files/write",
        "/control/files/stat",
        "/control/files/read_chunk",
        "/control/files/write_chunk",
    };

    private static readonly string[] DangerEndpoints =
    {
        "/control/danger/files/list",
        "/control/danger/terminal/exec",
        "/control/danger/audit/query",
        "/control/danger/plugins/inspect",
    };

    public DangerZoneModuleHostTests()
    {
        SLDataApiModuleHost.ShutdownAll();
        Log.Clear();
    }

    public void Dispose()
    {
        SLDataApiModuleHost.ShutdownAll();
        Log.Clear();
    }

    private sealed class FakeDangerZoneModule : SLDataApiModuleBase, IDangerZoneModule
    {
        public const string FakeId = "sldataapi.module.dangerzone";
        public override string Id => FakeId;
        public override string Name => "Fake DangerZone Module";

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
            if (Array.IndexOf(FileEndpoints, path) >= 0 || Array.IndexOf(DangerEndpoints, path) >= 0)
            {
                HandledCount++;
                result = (200, $"{{\"success\":true,\"message\":\"ok\",\"data\":{{\"path\":\"{path}\"}}}}");
                return true;
            }

            result = default;
            return false;
        }

        public bool TryHandleHttpUpgrade(
            TcpClient client,
            Stream stream,
            string method,
            string path,
            string query,
            Dictionary<string, string> headers,
            string remoteIp,
            Config config,
            bool isTls) => false;

        public DangerGateResult EvaluateGate(
            string path,
            Config? config,
            bool authenticated,
            bool isNativeTls,
            bool isRoot)
        {
            DangerZoneDecision decision = DangerZoneGate.EvaluateForPath(
                path,
                authenticated: authenticated,
                dangerZoneEnabled: config?.DangerZoneEnabled == true,
                filesEnabled: config?.DangerFilesEnabled == true,
                terminalEnabled: config?.DangerTerminalEnabled == true,
                recordingsEnabled: config?.DangerRecordingsEnabled == true,
                pluginsEnabled: config?.DangerPluginsEnabled == true,
                replaysEnabled: config?.DangerReplaysEnabled == true,
                isNativeTls: isNativeTls,
                isRoot: isRoot);
            return new DangerGateResult(decision.Allowed, decision.Status, decision.Code, decision.Message);
        }

        public bool IsLargeBodyDangerPath(string? path) => DangerLimits.IsLargeBodyDangerPath(path);
        public int ClampMaxBodyBytes(long configuredBytes) => DangerLimits.ClampBodyBytes(configuredBytes);
        public void DisconnectTerminalByIp(string? remoteIp, string reason) { }
        public void RecordAudit(string? actor, string? remoteIp, string path, string body, bool success, int status, string message) { }
        public void RecordGateDenial(DangerGateResult gate, string? actor, string? remoteIp, string path, string body) { }
        public void TryProbeAuditRecoveryIfActive() { }
        public DangerAuditHealthSnapshot GetAuditHealthSnapshot() => DangerAuditHealthSnapshot.Healthy;
        public string GetTerminalAuditLogPath(Config? config, string configDir) => "";
        public string GetDangerAuditLogPath(Config? config, string configDir) => "";
        public string GetDangerUploadIndexPath(string configDir) => "";
        public string GetPluginStagingDir(string configDir) => "";
        public DangerZoneBannerInfo GetBannerInfo(Config? config) => new DangerZoneBannerInfo
        {
            DangerMaxWholeFileBytes = DangerLimits.ClampWholeFileBytes(config?.DangerMaxWholeFileBytes ?? 0),
            DangerMaxChunkBytes = DangerLimits.ClampChunkBytes(config?.DangerMaxChunkBytes ?? 0),
            DangerMaxBodyBytes = DangerLimits.ClampBodyBytes(config?.DangerMaxBodyBytes ?? 0),
            DangerPluginMaxBytes = DangerLimits.ClampPluginMaxBytes(config?.DangerPluginMaxBytes ?? 0),
            DangerRecordingChunkBytes = DangerLimits.ClampRecordingChunkBytes(config?.DangerRecordingChunkBytes ?? 0),
        };

        public override void Shutdown() => ShutdownCount++;
    }

    private static (int status, string json) DispatchLikeControlController(string path)
    {
        var mod = SLDataApiModuleHost.DangerZone;
        if (mod == null)
            return SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.DangerZone", path);
        return mod.TryHandleControl(path, "{}", "root_key", "127.0.0.1", isTls: true, out var res)
            ? res
            : (404, "{\"success\":false,\"message\":\"not found\",\"code\":\"not_found\"}");
    }

    [Fact]
    public void PathClassifiers_MatchExpectedConventions()
    {
        Assert.True(SLDataApiModuleHost.IsFileManagementPath("/control/files/list"));
        Assert.True(SLDataApiModuleHost.IsFileManagementPath("/CONTROL/FILES/WRITE_CHUNK"));
        Assert.False(SLDataApiModuleHost.IsFileManagementPath("/control/danger/files/list"));
        Assert.False(SLDataApiModuleHost.IsFileManagementPath("/control/logs"));

        Assert.True(SLDataApiModuleHost.IsDangerZonePath("/control/danger"));
        Assert.True(SLDataApiModuleHost.IsDangerZonePath("/control/danger/status"));
        Assert.True(SLDataApiModuleHost.IsDangerZonePath("/control/danger/files/read"));
        Assert.False(SLDataApiModuleHost.IsDangerZonePath("/control/files/read"));

        Assert.True(SLDataApiModuleHost.IsAuthOnlyPath("/control/danger/status"));
        Assert.True(SLDataApiModuleHost.IsAuthOnlyPath("/control/whoami"));
        Assert.False(SLDataApiModuleHost.IsAuthOnlyPath("/control/danger/files/read"));

        Assert.False(SLDataApiModuleHost.RequiresDangerGate("/control/danger/status"));
        Assert.False(SLDataApiModuleHost.RequiresDangerGate("/control/whoami"));
        Assert.True(SLDataApiModuleHost.RequiresDangerGate("/control/danger/files/read"));
        Assert.False(SLDataApiModuleHost.RequiresDangerGate("/control/files/read"));
    }

    [Fact]
    public void UnloadedState_Returns503ModuleNotLoaded_ForAllFilesAndDangerEndpointsAndGate()
    {
        Assert.Null(SLDataApiModuleHost.DangerZone);

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.False(snapshot["danger_zone"]!.Value<bool>());

        DangerGateResult gate = SLDataApiModuleHost.EvaluateDangerGate(
            "/control/danger/files/list", new Config { DangerZoneEnabled = true, DangerFilesEnabled = true },
            authenticated: true, isNativeTls: true, isRoot: true);
        Assert.False(gate.Allowed);
        Assert.Equal(503, gate.Status);
        Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, gate.Code);

        foreach (string ep in FileEndpoints)
        {
            var (status, json) = DispatchLikeControlController(ep);
            Assert.Equal(503, status);
            var obj = JObject.Parse(json);
            Assert.False(obj["success"]!.Value<bool>());
            Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, obj["code"]!.ToString());
            Assert.Equal("SLDataAPI.Module.DangerZone", obj["data"]!["module"]!.ToString());
            Assert.Equal(ep, obj["data"]!["endpoint"]!.ToString());
        }

        foreach (string ep in DangerEndpoints)
        {
            var (status, json) = DispatchLikeControlController(ep);
            Assert.Equal(503, status);
            var obj = JObject.Parse(json);
            Assert.False(obj["success"]!.Value<bool>());
            Assert.Equal(SLDataApiModuleHost.CodeModuleNotLoaded, obj["code"]!.ToString());
            Assert.Equal("SLDataAPI.Module.DangerZone", obj["data"]!["module"]!.ToString());
            Assert.Equal(ep, obj["data"]!["endpoint"]!.ToString());
        }
    }

    [Fact]
    public void RegisterDuplicateUnregisterAndShutdownAll_ManageDangerZoneLifecycleAndRouting()
    {
        var mod = new FakeDangerZoneModule();
        Assert.True(SLDataApiModuleHost.Register(mod));
        Assert.Same(mod, SLDataApiModuleHost.DangerZone);
        Assert.Contains(FakeDangerZoneModule.FakeId, SLDataApiModuleHost.GetLoadedModuleIds());

        var snapshot = JObject.FromObject(SLDataApiModuleHost.GetStatusSnapshot());
        Assert.True(snapshot["danger_zone"]!.Value<bool>());

        // Duplicate registration is rejected
        Assert.False(SLDataApiModuleHost.Register(new FakeDangerZoneModule()));
        Assert.Same(mod, SLDataApiModuleHost.DangerZone);

        // Gate delegates to DangerZoneGate.EvaluateForPath
        var cfg = new Config { DangerZoneEnabled = true, DangerFilesEnabled = true, DangerTerminalEnabled = false };
        Assert.True(SLDataApiModuleHost.EvaluateDangerGate("/control/danger/files/list", cfg, true, true, true).Allowed);
        var deniedTls = SLDataApiModuleHost.EvaluateDangerGate("/control/danger/files/list", cfg, true, false, true);
        Assert.False(deniedTls.Allowed);
        Assert.Equal(403, deniedTls.Status);
        Assert.Equal(Localization.CodeDangerZoneTlsRequired, deniedTls.Code);
        var deniedSub = SLDataApiModuleHost.EvaluateDangerGate("/control/danger/terminal/exec", cfg, true, true, true);
        Assert.False(deniedSub.Allowed);
        Assert.Equal(404, deniedSub.Status);
        Assert.Equal(Localization.CodeDangerTerminalDisabled, deniedSub.Code);

        // Dispatch routes file and danger endpoints
        foreach (string ep in FileEndpoints)
        {
            var (st, json) = DispatchLikeControlController(ep);
            Assert.Equal(200, st);
            Assert.Equal(ep, JObject.Parse(json)["data"]!["path"]!.ToString());
        }
        foreach (string ep in DangerEndpoints)
        {
            var (st, json) = DispatchLikeControlController(ep);
            Assert.Equal(200, st);
            Assert.Equal(ep, JObject.Parse(json)["data"]!["path"]!.ToString());
        }
        Assert.Equal(FileEndpoints.Length + DangerEndpoints.Length, mod.HandledCount);

        // Unknown /control/files/* path -> 404
        var (unknownStatus, _) = DispatchLikeControlController("/control/files/unknown");
        Assert.Equal(404, unknownStatus);

        // Unregister invokes Shutdown and restores 503
        Assert.True(SLDataApiModuleHost.Unregister(FakeDangerZoneModule.FakeId));
        Assert.Equal(1, mod.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.DangerZone);
        Assert.Equal(503, DispatchLikeControlController("/control/files/list").status);

        // ShutdownAll invokes Shutdown and clears reference
        var mod2 = new FakeDangerZoneModule();
        Assert.True(SLDataApiModuleHost.Register(mod2));
        SLDataApiModuleHost.ShutdownAll();
        Assert.Equal(1, mod2.ShutdownCount);
        Assert.Null(SLDataApiModuleHost.DangerZone);
    }
}
