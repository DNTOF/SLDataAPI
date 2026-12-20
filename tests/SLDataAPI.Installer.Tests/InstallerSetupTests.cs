// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Net;
using System.Text;
using System.Text.Json;
using SLDataAPI.Installer;
using Xunit;

namespace SLDataAPI.Installer.Tests;

public sealed class InstallerSetupTests : IDisposable
{
    private readonly string _root;

    public InstallerSetupTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sld-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* 临时目录清理失败可忽略 */ }
    }

    [Fact]
    public void Scope_and_path_guards_reject_escape()
    {
        Assert.True(PathGuard.IsSafeScopeName("global"));
        Assert.True(PathGuard.IsSafeScopeName("7777"));
        Assert.False(PathGuard.IsSafeScopeName(".."));
        Assert.False(PathGuard.IsSafeScopeName("7777/../x"));
        Assert.False(PathGuard.IsSafeScopeName("global/evil"));
        Assert.Throws<InstallerException>(() => PathGuard.CombineUnder(_root, ".."));
        Assert.False(ComponentCatalog.IsSafeAssetFileName("../SLDataAPI.dll"));
        Assert.False(SafeHttpAllow("https://evil.example/a.dll"));
        Assert.False(SafeHttpAllow("http://github.com/DNTOF/SLDataAPI/releases/download/v1/a.dll"));
        Assert.True(SafeHttpAllow("https://github.com/DNTOF/SLDataAPI/releases/download/v1/SLDataAPI.dll"));
    }

    [Fact]
    public async Task Offline_edition_installs_core_module_and_writes_config_without_printing_token()
    {
        string labapi = CreateLabApi("7777");
        string payload = CreateOfflinePayload(includeDanger: true, includeEcho: true);
        var layout = LabApiLocator.Resolve(labapi, "7777");
        var source = OfflinePayloadSource.Load(payload, hostAssembly: null);
        var components = ComponentCatalog.ResolveSelection(new[] { "danger", "echo" });

        InstallResult result = await InstallEngine.InstallAsync(source, new InstallRequest
        {
            Layout = layout,
            Components = components,
            Prefer15 = true,
        });

        Assert.True(File.Exists(Path.Combine(labapi, "plugins", "7777", "SLDataAPI.dll")));
        Assert.True(File.Exists(Path.Combine(labapi, "plugins", "7777", "modules", "SLDataAPI.Module.DangerZone.dll")));
        Assert.True(File.Exists(Path.Combine(labapi, "plugins", "7777", "EchoExpress.dll")));
        Assert.True(File.Exists(result.Config.ConfigPath));
        Assert.True(File.Exists(result.Config.TokenFilePath));

        string yaml = File.ReadAllText(result.Config.ConfigPath);
        Assert.Contains("verify_token:", yaml);
        Assert.DoesNotContain("your_secret_token", yaml);
        Assert.Contains("danger_zone_enabled: false", yaml);
        Assert.Contains("control_enabled: false", yaml);

        string token = File.ReadAllText(result.Config.TokenFilePath).Trim();
        Assert.True(ConfigBootstrap.IsAcceptableVerifyToken(token));
        Assert.Contains(token, yaml);

        string checklist = string.Join('\n', result.Checklist);
        Assert.DoesNotContain(token, checklist);
        Assert.Contains("重启", checklist);
        Assert.Contains(result.Config.TokenFilePath, checklist);
    }

    [Fact]
    public async Task Offline_edition_refuses_checksum_mismatch()
    {
        string labapi = CreateLabApi("global");
        string payload = CreateOfflinePayload(includeDanger: false, includeEcho: false);
        string dll = Path.Combine(payload, "SLDataAPI.dll");
        File.WriteAllBytes(dll, FakeDll(0x11));

        var source = OfflinePayloadSource.Load(payload, hostAssembly: null);
        var layout = LabApiLocator.Resolve(labapi, "global");
        var ex = await Assert.ThrowsAsync<InstallerException>(() => InstallEngine.InstallAsync(source, new InstallRequest
        {
            Layout = layout,
            Components = ComponentCatalog.ResolveSelection(null),
        }));
        Assert.Contains("SHA-256", ex.Message);
        Assert.False(File.Exists(Path.Combine(labapi, "plugins", "global", "SLDataAPI.dll")));
    }

    [Fact]
    public async Task Online_edition_verifies_sha256_then_installs()
    {
        string labapi = CreateLabApi("7777");
        byte[] core = FakeDll(0x21);
        byte[] danger = FakeDll(0x22);
        using var server = LoopbackReleaseServer.Start(core, danger, mismatchCore: false);

        using var http = new SafeHttp(allowLoopbackHttp: true);
        using var source = new OnlinePayloadSource(http, tag: null, apiBase: server.ApiBase);
        var layout = LabApiLocator.Resolve(labapi, "7777");
        InstallResult result = await InstallEngine.InstallAsync(source, new InstallRequest
        {
            Layout = layout,
            Components = ComponentCatalog.ResolveSelection(new[] { "danger" }),
        });

        Assert.Equal(Checksum.Sha256Hex(core), Checksum.Sha256File(Path.Combine(labapi, "plugins", "7777", "SLDataAPI.dll")));
        Assert.Equal(Checksum.Sha256Hex(danger), Checksum.Sha256File(Path.Combine(labapi, "plugins", "7777", "modules", "SLDataAPI.Module.DangerZone.dll")));
        Assert.True(result.Config.WroteConfig);
    }

    [Fact]
    public async Task Online_edition_refuses_checksum_mismatch_and_does_not_write_plugin()
    {
        string labapi = CreateLabApi("global");
        using var server = LoopbackReleaseServer.Start(FakeDll(0x31), FakeDll(0x32), mismatchCore: true);
        using var http = new SafeHttp(allowLoopbackHttp: true);
        using var source = new OnlinePayloadSource(http, tag: null, apiBase: server.ApiBase);
        var layout = LabApiLocator.Resolve(labapi, "global");

        var ex = await Assert.ThrowsAsync<InstallerException>(() => InstallEngine.InstallAsync(source, new InstallRequest
        {
            Layout = layout,
            Components = ComponentCatalog.ResolveSelection(null),
        }));
        Assert.Contains("SHA-256", ex.Message);
        Assert.False(File.Exists(Path.Combine(labapi, "plugins", "global", "SLDataAPI.dll")));
        Assert.False(Directory.Exists(Path.Combine(labapi, "configs", "global", "SLDataAPI")) &&
                     File.Exists(Path.Combine(labapi, "configs", "global", "SLDataAPI", "config.yml")));
    }

    [Fact]
    public async Task Online_edition_refuses_missing_checksum()
    {
        string labapi = CreateLabApi("global");
        using var server = LoopbackReleaseServer.Start(FakeDll(0x41), FakeDll(0x42), mismatchCore: false, omitDigest: true);
        using var http = new SafeHttp(allowLoopbackHttp: true);
        using var source = new OnlinePayloadSource(http, tag: null, apiBase: server.ApiBase);
        var layout = LabApiLocator.Resolve(labapi, "global");
        var ex = await Assert.ThrowsAsync<InstallerException>(() => InstallEngine.InstallAsync(source, new InstallRequest
        {
            Layout = layout,
            Components = ComponentCatalog.ResolveSelection(null),
        }));
        Assert.Contains("SHA-256", ex.Message);
    }

    [Fact]
    public async Task Installer_refuses_symlink_plugin_directory()
    {
        if (OperatingSystem.IsWindows())
            return;

        string labapi = Path.Combine(_root, "LabAPI-link");
        Directory.CreateDirectory(Path.Combine(labapi, "configs", "global"));
        Directory.CreateDirectory(Path.Combine(labapi, "plugins"));
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(labapi, "plugins", "global"), outside);

        string payload = CreateOfflinePayload(false, false);
        var source = OfflinePayloadSource.Load(payload, null);
        var layout = LabApiLocator.Resolve(labapi, "global");
        await Assert.ThrowsAsync<InstallerException>(() => InstallEngine.InstallAsync(source, new InstallRequest
        {
            Layout = layout,
            Components = ComponentCatalog.ResolveSelection(null),
        }));
        Assert.Empty(Directory.GetFiles(outside));
    }

    [Fact]
    public void Locator_prefers_port_directory_with_core_dll()
    {
        string labapi = CreateLabApi("7777");
        Directory.CreateDirectory(Path.Combine(labapi, "plugins", "global"));
        File.WriteAllBytes(Path.Combine(labapi, "plugins", "7777", "SLDataAPI.dll"), FakeDll(0x51));
        var layout = LabApiLocator.Resolve(labapi, scopeOverride: null);
        Assert.Equal("7777", layout.Scope);
        Assert.Equal(Path.Combine(labapi, "plugins", "7777"), layout.PluginsDir);
        Assert.Equal(Path.Combine(labapi, "configs", "7777", "SLDataAPI"), layout.PluginConfigDir);
    }

    private string CreateLabApi(string scope)
    {
        string labapi = Path.Combine(_root, "LabAPI-" + scope + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(labapi, "plugins", scope));
        Directory.CreateDirectory(Path.Combine(labapi, "plugins", "global"));
        Directory.CreateDirectory(Path.Combine(labapi, "configs", scope));
        Directory.CreateDirectory(Path.Combine(labapi, "configs", "global"));
        Directory.CreateDirectory(Path.Combine(labapi, "dependencies", "global"));
        return labapi;
    }

    private string CreateOfflinePayload(bool includeDanger, bool includeEcho)
    {
        string payload = Path.Combine(_root, "payload-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(payload);
        var files = new List<object>();

        void Add(string id, string relative, byte[] bytes)
        {
            string path = Path.Combine(payload, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            files.Add(new { id, file = relative, sha256 = Checksum.Sha256Hex(bytes) });
        }

        Add("core", "SLDataAPI.dll", FakeDll(0x01));
        if (includeDanger)
            Add("danger", "modules/SLDataAPI.Module.DangerZone.dll", FakeDll(0x02));
        if (includeEcho)
            Add("echo", "EchoExpress.dll", FakeDll(0x03));

        File.WriteAllText(Path.Combine(payload, "manifest.json"), JsonSerializer.Serialize(new { files }));
        return payload;
    }

    private static byte[] FakeDll(byte marker)
    {
        var bytes = new byte[128];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        bytes[2] = marker;
        return bytes;
    }

    private static bool SafeHttpAllow(string url)
    {
        using var http = new SafeHttp();
        return http.ValidateUrl(url, out _);
    }

    private sealed class LoopbackReleaseServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public string ApiBase { get; }

        public static LoopbackReleaseServer Start(byte[] core, byte[] danger, bool mismatchCore, bool omitDigest = false)
        {
            var listener = new HttpListener();
            int port = GetFreePort();
            string prefix = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(prefix);
            listener.Start();

            string coreHash = mismatchCore ? new string('0', 64) : Checksum.Sha256Hex(core);
            string dangerHash = CheckSumOrPlaceholder(danger);
            string downloadBase = prefix.TrimEnd('/');
            return new LoopbackReleaseServer(listener, downloadBase, core, danger, coreHash, dangerHash, omitDigest);
        }

        private LoopbackReleaseServer(
            HttpListener listener,
            string apiBase,
            byte[] core,
            byte[] danger,
            string coreHash,
            string dangerHash,
            bool omitDigest)
        {
            _listener = listener;
            ApiBase = apiBase;
            _loop = Task.Run(() => ServeAsync(core, danger, coreHash, dangerHash, apiBase, omitDigest));
        }

        private async Task ServeAsync(byte[] core, byte[] danger, string coreHash, string dangerHash, string downloadBase, bool omitDigest)
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { break; }

                string path = ctx.Request.Url?.AbsolutePath ?? "";
                try
                {
                    if (path.Equals("/repos/DNTOF/SLDataAPI/releases/latest", StringComparison.OrdinalIgnoreCase))
                    {
                        string digestCore = omitDigest ? "" : $",\"digest\":\"sha256:{coreHash}\"";
                        string json =
                            "{\"tag_name\":\"test-release\",\"assets\":[" +
                            $"{{\"name\":\"SLDataAPI.dll\",\"browser_download_url\":\"{downloadBase}/files/SLDataAPI.dll\",\"size\":{core.Length}{digestCore}}}," +
                            $"{{\"name\":\"SLDataAPI.Module.DangerZone.dll\",\"browser_download_url\":\"{downloadBase}/files/SLDataAPI.Module.DangerZone.dll\",\"size\":{danger.Length},\"digest\":\"sha256:{dangerHash}\"}}" +
                            "]}";
                        await WriteAsync(ctx, 200, "application/json", Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
                    }
                    else if (path.Equals("/files/SLDataAPI.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteAsync(ctx, 200, "application/octet-stream", core).ConfigureAwait(false);
                    }
                    else if (path.Equals("/files/SLDataAPI.Module.DangerZone.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteAsync(ctx, 200, "application/octet-stream", danger).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteAsync(ctx, 404, "text/plain", Encoding.UTF8.GetBytes("missing")).ConfigureAwait(false);
                    }
                }
                catch
                {
                    try { ctx.Response.Abort(); } catch { /* ignore */ }
                }
            }
        }

        private static async Task WriteAsync(HttpListenerContext ctx, int status, string type, byte[] body)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = type;
            ctx.Response.ContentLength64 = body.Length;
            await ctx.Response.OutputStream.WriteAsync(body).ConfigureAwait(false);
            ctx.Response.Close();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { /* ignore */ }
            try { _listener.Close(); } catch { /* ignore */ }
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
            _cts.Dispose();
        }

        private static string CheckSumOrPlaceholder(byte[] data) => Checksum.Sha256Hex(data);

        private static int GetFreePort()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
