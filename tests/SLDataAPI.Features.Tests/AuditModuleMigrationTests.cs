// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class AuditModuleMigrationTests : IDisposable
{
    private readonly string _root;

    public AuditModuleMigrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sld_mod_mig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* ignore */ }
    }

    [Theory]
    [InlineData("/control/danger/files/write", OfficialModuleIds.DangerZone)]
    [InlineData("/control/danger/terminal/exec", OfficialModuleIds.DangerZone)]
    [InlineData("/control/files/write", OfficialModuleIds.DangerZone)]
    [InlineData("terminal:exec", OfficialModuleIds.DangerZone)]
    [InlineData("terminal:ws_open", OfficialModuleIds.DangerZone)]
    [InlineData("/control/danger/replays/list", OfficialModuleIds.Replay)]
    [InlineData("/control/danger/replays/stream?id=1", OfficialModuleIds.Replay)]
    [InlineData("/control/map/facility", OfficialModuleIds.Map)]
    [InlineData("/control/map/layout", OfficialModuleIds.Map)]
    [InlineData("/control/admin/display", OfficialModuleIds.DisplayKit)]
    [InlineData("/control/reports", OfficialModuleIds.Reports)]
    [InlineData("/control/plugins/slplayer", OfficialModuleIds.SlPlayer)]
    [InlineData("webdav_upload_enabled", OfficialModuleIds.WebDav)]
    [InlineData("/control/moderation/kick", null)]
    public void MapToModule_CoversAllSevenModules(string token, string? expected)
    {
        Assert.Equal(expected, AuditModuleUsage.MapToModule(token));
    }

    [Fact]
    public void ParseControlLog_264And265Formats_ExtractsModuleEndpoints()
    {
        var snap = new AuditModuleUsageSnapshot();
        AuditModuleUsage.ParseControlLogText(
            "{\"entries\":[" +
            "{\"time\":\"2026-12-12T00:00:00Z\",\"endpoint\":\"/control/map/facility\",\"body\":\"{}\",\"success\":true,\"message\":\"ok\"}," +
            "{\"time\":\"2026-12-21T00:00:00Z\",\"actor\":\"admin1\",\"ip\":\"127.0.0.1\",\"endpoint\":\"/control/plugins/slplayer\",\"body\":\"{\\\"action\\\":\\\"play\\\"}\",\"success\":true,\"message\":\"ok\"}," +
            "{\"time\":\"2026-12-21T00:00:01Z\",\"actor\":\"admin1\",\"ip\":\"127.0.0.1\",\"endpoint\":\"/control/admin/display\",\"body\":\"{\\\"action\\\":\\\"show\\\"}\",\"success\":true,\"message\":\"ok\"}," +
            "{\"time\":\"2026-12-21T00:00:02Z\",\"actor\":\"admin1\",\"ip\":\"127.0.0.1\",\"endpoint\":\"/control/reports\",\"body\":\"{\\\"action\\\":\\\"handle\\\"}\",\"success\":true,\"message\":\"ok\"}," +
            "{\"time\":\"2026-12-21T00:00:03Z\",\"actor\":\"admin1\",\"ip\":\"127.0.0.1\",\"endpoint\":\"/control/files/write\",\"body\":\"{}\",\"success\":true,\"message\":\"ok\"}" +
            "]}",
            snap);

        Assert.Contains(OfficialModuleIds.Map, snap.Modules);
        Assert.Contains(OfficialModuleIds.SlPlayer, snap.Modules);
        Assert.Contains(OfficialModuleIds.DisplayKit, snap.Modules);
        Assert.Contains(OfficialModuleIds.Reports, snap.Modules);
        Assert.Contains(OfficialModuleIds.DangerZone, snap.Modules);
        Assert.Equal(5, snap.ParsedEntries);
    }

    [Fact]
    public void ParseDangerAndTerminal_265Jsonl_MapsReplayAndDangerZone()
    {
        var snap = new AuditModuleUsageSnapshot();
        AuditModuleUsage.ParseDangerAuditJsonl(
            "{\"utc\":\"2026-12-21T01:00:00Z\",\"key_id\":\"root\",\"ip\":\"127.0.0.1\",\"endpoint\":\"/control/danger/replays/list\",\"body\":\"{}\",\"success\":true,\"status\":200,\"message\":\"ok\"}\n" +
            "{\"utc\":\"2026-12-12T01:00:00Z\",\"endpoint\":\"/control/danger/files/list\",\"success\":true,\"status\":200}\n",
            snap);
        AuditModuleUsage.ParseTerminalAuditJsonl(
            "{\"utc\":\"2026-12-21T01:01:00Z\",\"event\":\"exec\",\"key_id\":\"root\",\"remote_address\":\"127.0.0.1\",\"command\":\"id\"}\n",
            snap);

        Assert.Contains(OfficialModuleIds.Replay, snap.Modules);
        Assert.Contains(OfficialModuleIds.DangerZone, snap.Modules);
    }

    [Fact]
    public void Parse_EmptyMissingAndCorruptedLines_NeverThrows()
    {
        var snap = new AuditModuleUsageSnapshot();
        AuditModuleUsage.ParseControlLogText(null, snap);
        AuditModuleUsage.ParseControlLogText("", snap);
        AuditModuleUsage.ParseControlLogText("{not-json", snap);
        AuditModuleUsage.ParseControlLogText("{\"entries\":[{\"endpoint\":\"/control/map/seed\"}, \"bad\", 1]}", snap);
        AuditModuleUsage.ParseDangerAuditJsonl("not-json\n{\"endpoint\":\"/control/danger/audit/query\"}\n{broken", snap);
        AuditModuleUsage.ParseTerminalAuditJsonl("\n{bad\n{\"event\":\"ws_close\"}\n", snap);
        AuditModuleUsage.ParseControlLogFile(Path.Combine(_root, "missing.json"), snap);
        AuditModuleUsage.ParseDangerAuditFile(Path.Combine(_root, "missing.log"), snap);

        Assert.Contains(OfficialModuleIds.Map, snap.Modules);
        Assert.Contains(OfficialModuleIds.DangerZone, snap.Modules);
        Assert.True(snap.SkippedMalformed >= 1);
    }

    [Fact]
    public void Parse_LargeLog_IsBoundedAndDoesNotThrow()
    {
        string path = Path.Combine(_root, "control_log.json");
        var sb = new StringBuilder();
        sb.Append("{\"entries\":[");
        for (int i = 0; i < 3000; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"time\":\"2026-12-21T00:00:00Z\",\"endpoint\":\"/control/map/facility\",\"body\":\"");
            sb.Append(new string('x', 200));
            sb.Append("\",\"success\":true,\"message\":\"ok\"}");
        }
        sb.Append("]}");
        File.WriteAllText(path, sb.ToString());

        var snap = new AuditModuleUsageSnapshot();
        AuditModuleUsage.ParseControlLogFile(path, snap);
        Assert.Contains(OfficialModuleIds.Map, snap.Modules);
        Assert.True(snap.FilesRead >= 1);
    }

    [Fact]
    public void ScanConfigDirectory_DetectsWebDavFromConfigAndReplayLeftovers()
    {
        string cfg = Path.Combine(_root, "cfg");
        string replays = Path.Combine(_root, "Replays");
        Directory.CreateDirectory(cfg);
        Directory.CreateDirectory(replays);
        File.WriteAllText(Path.Combine(cfg, "config.yml"), "webdav_upload_enabled: true\nreport_enabled: false\n");
        File.WriteAllText(Path.Combine(replays, "replay_round_1_20261221.sldreplay.zip"), "zip");

        var snap = AuditModuleUsage.ScanConfigDirectory(cfg, replays);
        Assert.Contains(OfficialModuleIds.WebDav, snap.Modules);
        Assert.Contains(OfficialModuleIds.Replay, snap.Modules);
    }

    [Fact]
    public void Migration_RespectsConfigToggle_AndDoesNotRunWhenDisabled()
    {
        string cfg = Path.Combine(_root, "cfg-off");
        Directory.CreateDirectory(cfg);
        File.WriteAllText(Path.Combine(cfg, "control_log.json"),
            "{\"entries\":[{\"endpoint\":\"/control/map/facility\",\"success\":true}]}");

        var result = ModuleAuditMigration.RunOnStartup(
            enabled: false,
            configDir: cfg,
            pluginDirectory: Path.Combine(_root, "plugins-off"),
            currentVersion: "2.6.5",
            installer: (_, _) => throw new InvalidOperationException("should not download"));

        Assert.Equal(ModuleAuditMigrationOutcome.SkippedDisabled, result.Outcome);
        Assert.False(File.Exists(Path.Combine(cfg, "modules", OfficialModuleIds.DllFileName(OfficialModuleIds.Map))));
    }

    [Fact]
    public void Migration_RunsOnUpgrade_InstallsMissing_SkipsPresent_AndIsIdempotent()
    {
        string cfg = Path.Combine(_root, "cfg-up");
        string plugins = Path.Combine(_root, "plugins-up");
        Directory.CreateDirectory(cfg);
        Directory.CreateDirectory(plugins);
        Directory.CreateDirectory(Path.Combine(plugins, "modules"));
        File.WriteAllText(Path.Combine(cfg, "core_last_version.json"), "{\"version\":\"2.6.4\"}");
        File.WriteAllText(Path.Combine(cfg, "control_log.json"),
            "{\"entries\":[" +
            "{\"endpoint\":\"/control/map/facility\",\"success\":true}," +
            "{\"endpoint\":\"/control/reports\",\"body\":\"{\\\"action\\\":\\\"handle\\\"}\",\"success\":true}" +
            "]}");
        File.WriteAllBytes(Path.Combine(plugins, "modules", OfficialModuleIds.DllFileName(OfficialModuleIds.Reports)), new byte[] { 1, 2, 3 });

        int calls = 0;
        IReadOnlyList<ModuleDllInstallResult> Install(IReadOnlyCollection<string> missing, string dir)
        {
            calls++;
            Assert.DoesNotContain(OfficialModuleIds.Reports, missing);
            Assert.Contains(OfficialModuleIds.Map, missing);
            Directory.CreateDirectory(dir);
            var list = new List<ModuleDllInstallResult>();
            foreach (string id in missing)
            {
                string name = OfficialModuleIds.DllFileName(id);
                File.WriteAllBytes(Path.Combine(dir, name), Encoding.UTF8.GetBytes("dll-" + id));
                list.Add(new ModuleDllInstallResult(id, name, ModuleDllInstallStatus.Installed, Path.Combine(dir, name), "aa", "aa", "ok"));
            }
            return list;
        }

        var first = ModuleAuditMigration.RunOnStartup(true, cfg, plugins, "2.6.5", installer: Install);
        Assert.Equal(ModuleAuditMigrationOutcome.CompletedInstalled, first.Outcome);
        Assert.Contains(OfficialModuleIds.Map, first.Installed);
        Assert.Contains(OfficialModuleIds.Reports, first.AlreadyPresent);
        Assert.Equal(1, calls);
        Assert.True(File.Exists(Path.Combine(plugins, "modules", OfficialModuleIds.DllFileName(OfficialModuleIds.Map))));

        var second = ModuleAuditMigration.RunOnStartup(true, cfg, plugins, "2.6.5", installer: Install);
        Assert.Equal(ModuleAuditMigrationOutcome.SkippedAlreadyCompleted, second.Outcome);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Migration_FirstModularRunWithAuditLogs_TriggersWhenModulesMissing()
    {
        string cfg = Path.Combine(_root, "cfg-first");
        string plugins = Path.Combine(_root, "plugins-first");
        Directory.CreateDirectory(cfg);
        Directory.CreateDirectory(plugins);
        File.WriteAllText(Path.Combine(cfg, "danger-audit.log"),
            "{\"endpoint\":\"/control/danger/files/read\",\"success\":true,\"status\":200}\n");

        var result = ModuleAuditMigration.RunOnStartup(
            true, cfg, plugins, "2.6.5",
            installer: (missing, dir) =>
            {
                Assert.Contains(OfficialModuleIds.DangerZone, missing);
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, OfficialModuleIds.DllFileName(OfficialModuleIds.DangerZone)), new byte[] { 9 });
                return new[]
                {
                    new ModuleDllInstallResult(OfficialModuleIds.DangerZone, OfficialModuleIds.DllFileName(OfficialModuleIds.DangerZone),
                        ModuleDllInstallStatus.Installed, Path.Combine(dir, OfficialModuleIds.DllFileName(OfficialModuleIds.DangerZone)), "", "", "ok"),
                };
            });

        Assert.Equal(ModuleAuditMigrationOutcome.CompletedInstalled, result.Outcome);
        Assert.Contains(OfficialModuleIds.DangerZone, result.DetectedModules);
    }

    [Fact]
    public void VerifyAndInstallBytes_ChecksumMismatch_FailClosed_LeavesNoDll()
    {
        string dir = Path.Combine(_root, "mods-bad");
        Directory.CreateDirectory(dir);
        byte[] payload = Encoding.UTF8.GetBytes("not-a-real-dll");
        string expected = UpdateCheckLogic.ComputeSha256Hex(Encoding.UTF8.GetBytes("other"));

        var result = ModuleDllFetcher.VerifyAndInstallBytes(
            OfficialModuleIds.Map,
            OfficialModuleIds.DllFileName(OfficialModuleIds.Map),
            dir,
            payload,
            expected,
            assemblyValidator: (_, _) => true);

        Assert.Equal(ModuleDllInstallStatus.ChecksumMismatch, result.Status);
        Assert.False(File.Exists(Path.Combine(dir, OfficialModuleIds.DllFileName(OfficialModuleIds.Map))));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(dir, "*.dll"));
    }

    [Fact]
    public void VerifyAndInstallBytes_DoesNotOverwriteExistingDll()
    {
        string dir = Path.Combine(_root, "mods-keep");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, OfficialModuleIds.DllFileName(OfficialModuleIds.Map));
        File.WriteAllText(target, "existing-newer");
        byte[] payload = Encoding.UTF8.GetBytes("incoming");
        string hash = UpdateCheckLogic.ComputeSha256Hex(payload);

        var result = ModuleDllFetcher.VerifyAndInstallBytes(
            OfficialModuleIds.Map, OfficialModuleIds.DllFileName(OfficialModuleIds.Map),
            dir, payload, hash, assemblyValidator: (_, _) => true);

        Assert.Equal(ModuleDllInstallStatus.SkippedAlreadyPresent, result.Status);
        Assert.Equal("existing-newer", File.ReadAllText(target));
    }

    [Fact]
    public void VerifyAndInstallBytes_InvalidAssembly_FailClosed()
    {
        string dir = Path.Combine(_root, "mods-asm");
        Directory.CreateDirectory(dir);
        byte[] payload = Encoding.UTF8.GetBytes("MZ-fake");
        string hash = UpdateCheckLogic.ComputeSha256Hex(payload);

        var result = ModuleDllFetcher.VerifyAndInstallBytes(
            OfficialModuleIds.Replay, OfficialModuleIds.DllFileName(OfficialModuleIds.Replay),
            dir, payload, hash);

        Assert.Equal(ModuleDllInstallStatus.Failed, result.Status);
        Assert.False(File.Exists(Path.Combine(dir, OfficialModuleIds.DllFileName(OfficialModuleIds.Replay))));
    }

    [Fact]
    public async Task InstallMissingAsync_Sha256MismatchFromRelease_FailClosed()
    {
        string dir = Path.Combine(_root, "mods-http");
        Directory.CreateDirectory(dir);
        byte[] payload = Encoding.UTF8.GetBytes("module-bytes");
        string wrong = UpdateCheckLogic.ComputeSha256Hex(Encoding.UTF8.GetBytes("tampered"));
        string file = OfficialModuleIds.DllFileName(OfficialModuleIds.SlPlayer);
        string assetUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/" + file;
        string api = "https://api.github.com/repos/DNTOF/SLDataAPI/releases?per_page=20";

        var handler = new StubHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == api)
            {
                string json = "[{\"tag_name\":\"v2.6.5-preview2_MEGAPATCH\",\"draft\":false,\"prerelease\":true,\"assets\":[" +
                              "{\"name\":\"" + file + "\",\"browser_download_url\":\"" + assetUrl + "\",\"digest\":\"sha256:" + wrong + "\"}" +
                              "]}]";
                return Json(json);
            }
            if (url == assetUrl)
                return Bytes(payload);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var results = await ModuleDllFetcher.InstallMissingAsync(
            new[] { OfficialModuleIds.SlPlayer },
            dir,
            "2.6.5",
            informationalVersion: "2.6.5-preview",
            releasesApiUrl: api,
            httpMessageHandler: handler,
            assemblyValidator: (_, _) => true);

        Assert.Single(results);
        Assert.Equal(ModuleDllInstallStatus.ChecksumMismatch, results[0].Status);
        Assert.False(File.Exists(Path.Combine(dir, file)));
    }

    [Fact]
    public async Task InstallMissingAsync_ValidDigest_WritesAtomically()
    {
        string dir = Path.Combine(_root, "mods-ok");
        Directory.CreateDirectory(dir);
        byte[] payload = Encoding.UTF8.GetBytes("good-module");
        string hash = UpdateCheckLogic.ComputeSha256Hex(payload);
        string file = OfficialModuleIds.DllFileName(OfficialModuleIds.DisplayKit);
        string assetUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/" + file;
        string api = "https://api.github.com/repos/DNTOF/SLDataAPI/releases?per_page=20";

        var handler = new StubHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith(api, StringComparison.Ordinal))
            {
                string json = "[{\"tag_name\":\"v2.6.5_MEGAPATCH\",\"draft\":false,\"assets\":[" +
                              "{\"name\":\"" + file + "\",\"browser_download_url\":\"" + assetUrl + "\",\"digest\":\"sha256:" + hash + "\"}" +
                              "]}]";
                return Json(json);
            }
            if (url == assetUrl)
                return Bytes(payload);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var results = await ModuleDllFetcher.InstallMissingAsync(
            new[] { OfficialModuleIds.DisplayKit },
            dir, "2.6.5", releasesApiUrl: api, httpMessageHandler: handler,
            assemblyValidator: (_, _) => true);

        Assert.Equal(ModuleDllInstallStatus.Installed, results[0].Status);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dir, file)));
    }

    [Fact]
    public async Task InstallMissingAsync_UsesSha256SumsWhenDigestMissing()
    {
        string dir = Path.Combine(_root, "mods-sums");
        Directory.CreateDirectory(dir);
        byte[] payload = Encoding.UTF8.GetBytes("sums-module");
        string hash = UpdateCheckLogic.ComputeSha256Hex(payload);
        string file = OfficialModuleIds.DllFileName(OfficialModuleIds.Reports);
        string assetUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/" + file;
        string sumsUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/SHA256SUMS.txt";
        string api = "https://api.github.com/repos/DNTOF/SLDataAPI/releases?per_page=20";

        var handler = new StubHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith(api, StringComparison.Ordinal))
            {
                string json = "[{\"tag_name\":\"v2.6.5_MEGAPATCH\",\"draft\":false,\"assets\":[" +
                              "{\"name\":\"" + file + "\",\"browser_download_url\":\"" + assetUrl + "\"}," +
                              "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"" + sumsUrl + "\"}" +
                              "]}]";
                return Json(json);
            }
            if (url == sumsUrl)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(hash + "  " + file + "\n", Encoding.UTF8, "text/plain"),
                };
            if (url == assetUrl)
                return Bytes(payload);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var results = await ModuleDllFetcher.InstallMissingAsync(
            new[] { OfficialModuleIds.Reports },
            dir, "2.6.5", releasesApiUrl: api, httpMessageHandler: handler,
            assemblyValidator: (_, _) => true);

        Assert.Equal(ModuleDllInstallStatus.Installed, results[0].Status);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dir, file)));
    }

    [Fact]
    public async Task InstallMissingAsync_ModulePackChecksumMismatch_FailClosed()
    {
        string dir = Path.Combine(_root, "mods-pack-bad");
        Directory.CreateDirectory(dir);
        string file = OfficialModuleIds.DllFileName(OfficialModuleIds.WebDav);
        byte[] dll = Encoding.UTF8.GetBytes("webdav-dll");
        byte[] pack;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = zip.CreateEntry(file);
                using var es = entry.Open();
                es.Write(dll, 0, dll.Length);
            }
            pack = ms.ToArray();
        }

        string packUrl = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.5/SLDataAPI.Modules.zip";
        string api = "https://api.github.com/repos/DNTOF/SLDataAPI/releases?per_page=20";
        string wrong = UpdateCheckLogic.ComputeSha256Hex(Encoding.UTF8.GetBytes("tampered-pack"));

        var handler = new StubHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith(api, StringComparison.Ordinal))
            {
                string json = "[{\"tag_name\":\"v2.6.5_MEGAPATCH\",\"draft\":false,\"assets\":[" +
                              "{\"name\":\"SLDataAPI.Modules.zip\",\"browser_download_url\":\"" + packUrl + "\",\"digest\":\"sha256:" + wrong + "\"}" +
                              "]}]";
                return Json(json);
            }
            if (url == packUrl)
                return Bytes(pack);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var results = await ModuleDllFetcher.InstallMissingAsync(
            new[] { OfficialModuleIds.WebDav },
            dir, "2.6.5", releasesApiUrl: api, httpMessageHandler: handler,
            assemblyValidator: (_, _) => true);

        Assert.Equal(ModuleDllInstallStatus.ChecksumMismatch, results[0].Status);
        Assert.False(File.Exists(Path.Combine(dir, file)));
        Assert.Empty(Directory.GetFiles(dir, "*.dll"));
    }

    [Fact]
    public void SelectRelease_PrefersCurrentVersionWithModuleAssets()
    {
        string json = "[" +
                      "{\"tag_name\":\"v2.6.4_Profundis\",\"draft\":false,\"assets\":[{\"name\":\"SLDataAPI.dll\"}]}," +
                      "{\"tag_name\":\"v2.6.5-preview2_MEGAPATCH\",\"draft\":false,\"assets\":[{\"name\":\"SLDataAPI.Module.Map.dll\"}]}" +
                      "]";
        var obj = ModuleDllFetcher.SelectRelease(Encoding.UTF8.GetBytes(json), "2.6.5", "2.6.5-preview", out string err);
        Assert.NotNull(obj);
        Assert.Equal("v2.6.5-preview2_MEGAPATCH", obj!["tag_name"]!.ToString());
        Assert.Equal("", err);
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Bytes(byte[] data) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
