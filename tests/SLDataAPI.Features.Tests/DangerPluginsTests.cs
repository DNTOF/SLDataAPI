// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class DangerPluginsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DangerUploadIndex? _prevUploadIndex;

    public DangerPluginsTests()
    {
        Localization.SetLanguage("zh-CN");
        AuditFileGuard.ClearRegisteredPaths();
        _prevUploadIndex = DangerFileService.UploadIndex;
        DangerFileService.UploadIndex = null;
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_danger_plugins_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        DangerFileService.UploadIndex = _prevUploadIndex;
        AuditFileGuard.ClearRegisteredPaths();
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static string Sha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
    }

    private static string GetRealTestAssemblyPath()
    {
        string path = typeof(JObject).Assembly.Location;
        Assert.False(string.IsNullOrWhiteSpace(path));
        Assert.True(File.Exists(path), $"Test assembly not found: {path}");
        return path;
    }

    private static void StageFileViaUploadChunks(string stagingDir, string uploadId, byte[] bytes, DangerLimits? limits = null)
    {
        string sha = Sha256Hex(bytes);
        int half = bytes.Length / 2;
        var r1 = PluginInspector.UploadChunk(stagingDir, uploadId, 0, Convert.ToBase64String(bytes, 0, half), false, null, limits);
        Assert.Equal(200, r1.Status);
        var r2 = PluginInspector.UploadChunk(stagingDir, uploadId, half, Convert.ToBase64String(bytes, half, bytes.Length - half), true, sha, limits);
        Assert.Equal(200, r2.Status);
    }

    // ──────────────── 1. Framework detection heuristic ────────────────

    [Fact]
    public void DetectFramework_ByteArrays_ClassifiesExiledLabApiAndUnknown()
    {
        Assert.Equal("unknown", PluginInspector.DetectFramework(null));
        Assert.Equal("unknown", PluginInspector.DetectFramework(Array.Empty<byte>()));
        Assert.Equal("unknown", PluginInspector.DetectFramework(Encoding.ASCII.GetBytes("System.Core\0Newtonsoft.Json\0")));

        // Case-sensitive ASCII ordinal matching
        Assert.Equal("unknown", PluginInspector.DetectFramework(Encoding.ASCII.GetBytes("exiled.api")));
        Assert.Equal("unknown", PluginInspector.DetectFramework(Encoding.ASCII.GetBytes("labapi")));

        // LabApi only
        Assert.Equal("labapi", PluginInspector.DetectFramework(Encoding.ASCII.GetBytes("\0foo\0LabApi\0bar")));

        // Exiled.API only
        Assert.Equal("exiled", PluginInspector.DetectFramework(Encoding.ASCII.GetBytes("\0Exiled.API\0")));

        // Exiled.API takes precedence over LabApi regardless of byte order
        Assert.Equal("exiled", PluginInspector.DetectFramework(Encoding.ASCII.GetBytes("LabApi\0...\0Exiled.API")));
        Assert.Equal("exiled", PluginInspector.DetectFramework(Encoding.ASCII.GetBytes("Exiled.API\0...\0LabApi")));
    }

    [Fact]
    public void DetectFrameworkFromFile_DetectsMarkersAcross64KiBChunkBoundary()
    {
        // Place "Exiled.API" spanning bytes 65532..65541 across the 65536-byte streaming chunk boundary
        byte[] buf = new byte[70_000];
        byte[] labMarker = Encoding.ASCII.GetBytes("LabApi");
        byte[] exiledMarker = Encoding.ASCII.GetBytes("Exiled.API");
        Buffer.BlockCopy(labMarker, 0, buf, 100, labMarker.Length);
        Buffer.BlockCopy(exiledMarker, 0, buf, 65532, exiledMarker.Length);

        string exiledFile = Path.Combine(_tempDir, "boundary_exiled.bin");
        File.WriteAllBytes(exiledFile, buf);
        Assert.Equal("exiled", PluginInspector.DetectFrameworkFromFile(exiledFile));

        // LabApi spanning boundary without Exiled.API
        byte[] buf2 = new byte[70_000];
        Buffer.BlockCopy(labMarker, 0, buf2, 65534, labMarker.Length);
        string labFile = Path.Combine(_tempDir, "boundary_lab.bin");
        File.WriteAllBytes(labFile, buf2);
        Assert.Equal("labapi", PluginInspector.DetectFrameworkFromFile(labFile));
    }

    // ──────────────── 2. Target & file-name sanitising ────────────────

    [Theory]
    [InlineData("MyPlugin", true, "MyPlugin.dll")]
    [InlineData("Newtonsoft.Json", true, "Newtonsoft.Json.dll")]
    [InlineData("Plugin_01-beta.v2", true, "Plugin_01-beta.v2.dll")]
    [InlineData("SLDataAPI", true, "SLDataAPI.dll")]
    [InlineData("SLDataAPI.dll", true, "SLDataAPI.dll")]
    [InlineData("Already.DLL", true, "Already.dll")]
    [InlineData(null, false, null)]
    [InlineData("", false, null)]
    [InlineData("   ", false, null)]
    [InlineData("Has Space", false, null)]
    [InlineData(" Leading", false, null)]
    [InlineData("Trailing ", false, null)]
    [InlineData("bad/slash", false, null)]
    [InlineData("bad\\backslash", false, null)]
    [InlineData("../escape", false, null)]
    [InlineData("a..b", false, null)]
    [InlineData(".", false, null)]
    [InlineData("..", false, null)]
    [InlineData(".hidden", false, null)]
    [InlineData("trailing.", false, null)]
    [InlineData(".dll", false, null)]
    [InlineData("foo..dll", false, null)]
    [InlineData("bad:colon", false, null)]
    [InlineData("bad*star", false, null)]
    [InlineData("插件名", false, null)]
    public void TryBuildTargetFileName_SanitisesAndRejectsUnsafeNames(string? asmName, bool expectedOk, string? expectedFile)
    {
        bool ok = PluginInspector.TryBuildTargetFileName(asmName, out string? actualFile);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedFile, actualFile);
    }

    [Fact]
    public void TryBuildTargetFileName_RejectsOverlongName()
    {
        Assert.True(PluginInspector.TryBuildTargetFileName(new string('A', 128), out _));
        Assert.False(PluginInspector.TryBuildTargetFileName(new string('A', 129), out _));
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("", true, null)]
    [InlineData("   ", true, null)]
    [InlineData("labapi", true, "labapi")]
    [InlineData("LABAPI", true, "labapi")]
    [InlineData(" exiled ", true, "exiled")]
    [InlineData("unknown", false, null)]
    [InlineData("bepinex", false, null)]
    public void TryNormalizeTargetOverride_ValidatesAllowedTargets(string? raw, bool expectedOk, string? expectedTarget)
    {
        bool ok = PluginInspector.TryNormalizeTargetOverride(raw, out string? actual);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedTarget, actual);
    }

    // ──────────────── 3. Blockers matrix & self-overwrite ────────────────

    [Fact]
    public void BlockersMatrix_SelfOverwriteByNameAndByFileNameAndAllBlockers()
    {
        // Self-overwrite by assembly name (case-insensitive), even with a different file name
        var byName = PluginInspector.EvaluateBlockers(
            assemblyName: "sldataapi",
            targetFileName: "CustomFile.dll",
            validName: true,
            resolvedTarget: "labapi",
            exiledInstalled: false,
            targetDirAvailable: true);
        Assert.Contains("plugin_self_overwrite_forbidden", byName);
        Assert.Equal(403, PluginInspector.MapBlockerError(byName).Status);

        // Self-overwrite by target file name (case-insensitive), even when assembly name differs
        var byFileName = PluginInspector.EvaluateBlockers(
            assemblyName: "DifferentName",
            targetFileName: "SLDataAPI.DLL",
            validName: true,
            resolvedTarget: "exiled",
            exiledInstalled: true,
            targetDirAvailable: true);
        Assert.Contains("plugin_self_overwrite_forbidden", byFileName);
        Assert.Equal(403, PluginInspector.MapBlockerError(byFileName).Status);

        // Self-overwrite by target path matching self plugin path
        string selfPath = Path.Combine(_tempDir, "RenamedSelf.dll");
        var bySelfPath = PluginInspector.EvaluateBlockers(
            assemblyName: "RenamedSelf",
            targetFileName: "RenamedSelf.dll",
            validName: true,
            resolvedTarget: "labapi",
            exiledInstalled: false,
            targetDirAvailable: true,
            targetPath: selfPath,
            selfPluginPath: selfPath);
        Assert.Contains("plugin_self_overwrite_forbidden", bySelfPath);
        Assert.Equal(403, PluginInspector.MapBlockerError(bySelfPath).Status);

        // Invalid name -> 422 plugin_invalid_name
        var invalidName = PluginInspector.EvaluateBlockers(
            assemblyName: "Bad/Plugin",
            targetFileName: null,
            validName: false,
            resolvedTarget: "labapi",
            exiledInstalled: false,
            targetDirAvailable: true);
        Assert.Equal(new[] { "plugin_invalid_name" }, invalidName);
        Assert.Equal((422, "plugin_invalid_name"), (PluginInspector.MapBlockerError(invalidName).Status, PluginInspector.MapBlockerError(invalidName).Code));

        // Unknown framework without target -> 422 plugin_framework_unknown
        var unknownFw = PluginInspector.EvaluateBlockers(
            assemblyName: "GoodPlugin",
            targetFileName: "GoodPlugin.dll",
            validName: true,
            resolvedTarget: null,
            exiledInstalled: false,
            targetDirAvailable: false);
        Assert.Equal(new[] { "plugin_framework_unknown" }, unknownFw);
        Assert.Equal((422, "plugin_framework_unknown"), (PluginInspector.MapBlockerError(unknownFw).Status, PluginInspector.MapBlockerError(unknownFw).Code));

        // Exiled not installed -> 409 exiled_not_installed
        var noExiled = PluginInspector.EvaluateBlockers(
            assemblyName: "ExPlugin",
            targetFileName: "ExPlugin.dll",
            validName: true,
            resolvedTarget: "exiled",
            exiledInstalled: false,
            targetDirAvailable: false);
        Assert.Equal(new[] { "exiled_not_installed" }, noExiled);
        Assert.Equal((409, "exiled_not_installed"), (PluginInspector.MapBlockerError(noExiled).Status, PluginInspector.MapBlockerError(noExiled).Code));

        // LabAPI target dir missing -> 503 plugin_target_unavailable
        var noLabDir = PluginInspector.EvaluateBlockers(
            assemblyName: "LabPlugin",
            targetFileName: "LabPlugin.dll",
            validName: true,
            resolvedTarget: "labapi",
            exiledInstalled: false,
            targetDirAvailable: false);
        Assert.Equal(new[] { "plugin_target_unavailable" }, noLabDir);
        Assert.Equal((503, "plugin_target_unavailable"), (PluginInspector.MapBlockerError(noLabDir).Status, PluginInspector.MapBlockerError(noLabDir).Code));

        // Priority: self_overwrite beats framework_unknown -> 403
        var combined = PluginInspector.EvaluateBlockers(
            assemblyName: "SLDataAPI",
            targetFileName: "SLDataAPI.dll",
            validName: true,
            resolvedTarget: null,
            exiledInstalled: false,
            targetDirAvailable: false);
        Assert.Equal(new[] { "plugin_self_overwrite_forbidden", "plugin_framework_unknown" }, combined);
        Assert.Equal((403, "plugin_self_overwrite_forbidden"), (PluginInspector.MapBlockerError(combined).Status, PluginInspector.MapBlockerError(combined).Code));

        // Clean -> no blockers
        var clean = PluginInspector.EvaluateBlockers(
            assemblyName: "GoodPlugin",
            targetFileName: "GoodPlugin.dll",
            validName: true,
            resolvedTarget: "labapi",
            exiledInstalled: false,
            targetDirAvailable: true);
        Assert.Empty(clean);
    }

    // ──────────────── 4. Restart confirmation rule ────────────────

    [Theory]
    [InlineData("RESTART", true)]
    [InlineData("restart", false)]
    [InlineData("Restart", false)]
    [InlineData(" RESTART", false)]
    [InlineData("RESTART ", false)]
    [InlineData("RESTART\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("YES", false)]
    [InlineData("ERASE", false)]
    public void IsRestartConfirmed_RequiresExactMatch(string? confirm, bool expected)
    {
        Assert.Equal(expected, PluginInspector.IsRestartConfirmed(confirm));
    }

    // ──────────────── 5. Upload chunk, size cap, status, abort ────────────────

    [Fact]
    public void UploadChunk_PluginTooLarge_Returns413AndKeepsPart_ThenAbortCleansUp()
    {
        string stagingDir = Path.Combine(_tempDir, PluginInspector.StagingDirName);
        var limits = new DangerLimits(
            maxWholeFileBytes: 8_388_608,
            maxChunkBytes: 4_194_304,
            maxBodyBytes: 16_777_216,
            recordingChunkBytes: 4_194_304,
            pluginMaxBytes: 65_536); // minimum clamped 64 KiB

        const string id = "plug_cap_01";
        byte[] first = new byte[40_000];
        var r1 = PluginInspector.UploadChunk(stagingDir, id, 0, Convert.ToBase64String(first), false, null, limits);
        Assert.Equal(200, r1.Status);

        // Next 30_000 bytes would push total to 70_000 > 65_536 -> 413 plugin_too_large, part kept
        byte[] second = new byte[30_000];
        var r2 = PluginInspector.UploadChunk(stagingDir, id, 40_000, Convert.ToBase64String(second), false, null, limits);
        Assert.Equal(413, r2.Status);
        Assert.Equal("plugin_too_large", r2.Code);
        var d2 = JObject.FromObject(r2.Data!);
        Assert.Equal(65_536L, d2["limit_bytes"]!.Value<long>());

        // Status still reports part with 40_000 received bytes and staged: false
        var st = PluginInspector.UploadStatus(stagingDir, id);
        Assert.Equal(200, st.Status);
        var stObj = JObject.FromObject(st.Data!);
        Assert.True(stObj["exists"]!.Value<bool>());
        Assert.Equal(40_000L, stObj["received_bytes"]!.Value<long>());
        Assert.False(stObj["staged"]!.Value<bool>());

        // Abort deletes the kept part
        var ab = PluginInspector.UploadAbort(stagingDir, id);
        Assert.Equal(200, ab.Status);
        Assert.True(JObject.FromObject(ab.Data!)["deleted"]!.Value<bool>());
        Assert.Empty(Directory.GetFiles(stagingDir));
    }

    [Fact]
    public void UploadStatusAndAbort_CoverCompletedStagedDll_AndRejectInvalidUploadId()
    {
        string stagingDir = Path.Combine(_tempDir, PluginInspector.StagingDirName);
        Assert.False(Directory.Exists(stagingDir));

        // Invalid upload_id rejected without creating staging dir
        Assert.Equal(400, PluginInspector.UploadChunk(stagingDir, "../evil_0001", 0, "AA==", false, null).Status);
        Assert.Equal(400, PluginInspector.UploadStatus(stagingDir, "short").Status);
        Assert.Equal(400, PluginInspector.UploadAbort(stagingDir, "bad id 01").Status);
        Assert.False(Directory.Exists(stagingDir));

        // Upload a small completed staged file
        const string id = "plug_stat_01";
        byte[] payload = Encoding.UTF8.GetBytes("not-yet-inspected");
        StageFileViaUploadChunks(stagingDir, id, payload);

        var st = PluginInspector.UploadStatus(stagingDir, id);
        Assert.Equal(200, st.Status);
        var stObj = JObject.FromObject(st.Data!);
        Assert.False(stObj["exists"]!.Value<bool>());
        Assert.Equal(0L, stObj["received_bytes"]!.Value<long>());
        Assert.True(stObj["staged"]!.Value<bool>());

        // Abort deletes the completed staged .dll
        var ab1 = PluginInspector.UploadAbort(stagingDir, id);
        Assert.Equal(200, ab1.Status);
        Assert.True(JObject.FromObject(ab1.Data!)["deleted"]!.Value<bool>());

        var stAfter = PluginInspector.UploadStatus(stagingDir, id);
        Assert.False(JObject.FromObject(stAfter.Data!)["staged"]!.Value<bool>());

        // Second abort reports deleted: false
        var ab2 = PluginInspector.UploadAbort(stagingDir, id);
        Assert.Equal(200, ab2.Status);
        Assert.False(JObject.FromObject(ab2.Data!)["deleted"]!.Value<bool>());
    }

    // ──────────────── 6. Full inspect & install flow with real assembly ────────────────

    [Fact]
    public void InspectAndInstall_RealAssemblyFlow_CoversUnknownTargetOverrideConflictSha256ConfirmAndReplace()
    {
        string stagingDir = Path.Combine(_tempDir, PluginInspector.StagingDirName);
        string labApiDir = Path.Combine(_tempDir, "labapi_plugins");
        Directory.CreateDirectory(labApiDir);

        byte[] realDll = File.ReadAllBytes(GetRealTestAssemblyPath());
        string realSha = Sha256Hex(realDll);
        const string uploadId = "plug_real_01";

        // 1. Upload real Newtonsoft.Json.dll via chunked staging
        StageFileViaUploadChunks(stagingDir, uploadId, realDll);
        Assert.True(PluginInspector.TryResolveStagedPath(stagingDir, uploadId, out string stagedPath));
        Assert.True(File.Exists(stagedPath));

        // 2. Inspect without target -> unknown framework -> blocker plugin_framework_unknown
        //    Also pass StrongNameVerifyStatus.Invalid to prove strong_name is informational and never blocks.
        var inspUnknown = PluginInspector.InspectStaged(
            stagingDir, uploadId, targetOverride: null, labApiDir, exiledPluginsDir: null,
            verifyStrongName: _ => StrongNameVerifyStatus.Invalid);
        Assert.Equal(200, inspUnknown.Status);
        Assert.NotNull(inspUnknown.Inspect);
        var u = inspUnknown.Inspect!;
        Assert.Equal("Newtonsoft.Json", u.AssemblyName);
        Assert.Equal("Newtonsoft.Json.dll", u.FileName);
        Assert.Equal(realDll.Length, u.SizeBytes);
        Assert.Equal(realSha, u.Sha256);
        Assert.Equal("30ad4fe6b2a6aeed", u.PublicKeyToken);
        Assert.Equal("invalid", u.StrongName); // informational only
        Assert.Equal("unknown", u.Framework);
        Assert.Null(u.Target);
        Assert.Null(u.TargetDir);
        Assert.Null(u.TargetPath);
        Assert.False(u.Exists);
        Assert.False(u.OverwriteRequired);
        Assert.Null(u.ExistingSha256);
        Assert.False(u.ExiledInstalled);
        Assert.False(u.SelfOverwrite);
        Assert.False(u.Installable);
        Assert.Equal(new[] { "plugin_framework_unknown" }, u.Blockers);
        Assert.True(u.RestartNeeded);

        // Install without target -> 422 plugin_framework_unknown with inspect object in data
        var failUnknown = PluginInspector.InstallStaged(
            stagingDir, uploadId, targetOverride: null, overwrite: false, expectedSha256: null,
            restart: false, confirm: null, labApiDir, exiledPluginsDir: null,
            verifyStrongName: _ => StrongNameVerifyStatus.Invalid);
        Assert.Equal(422, failUnknown.Status);
        Assert.Equal("plugin_framework_unknown", failUnknown.Code);
        Assert.NotNull(JObject.FromObject(failUnknown.Data!)["inspect"]);
        Assert.True(File.Exists(stagedPath));

        // 3. Target exiled when EXILED is not installed -> 409 exiled_not_installed
        var failNoExiled = PluginInspector.InstallStaged(
            stagingDir, uploadId, targetOverride: "exiled", overwrite: false, expectedSha256: null,
            restart: false, confirm: null, labApiDir, exiledPluginsDir: null,
            verifyStrongName: _ => StrongNameVerifyStatus.Unavailable);
        Assert.Equal(409, failNoExiled.Status);
        Assert.Equal("exiled_not_installed", failNoExiled.Code);
        Assert.Equal("unavailable", JObject.FromObject(failNoExiled.Data!)["inspect"]!["strong_name"]!.Value<string>());

        // 4. Target labapi when labApiDir missing -> 503 plugin_target_unavailable
        var failNoLab = PluginInspector.InstallStaged(
            stagingDir, uploadId, targetOverride: "labapi", overwrite: false, expectedSha256: null,
            restart: false, confirm: null, labApiPluginsDir: Path.Combine(_tempDir, "missing_lab_dir"), exiledPluginsDir: null);
        Assert.Equal(503, failNoLab.Status);
        Assert.Equal("plugin_target_unavailable", failNoLab.Code);

        // 5. Target labapi with wrong expected_sha256 -> 409 plugin_sha256_mismatch
        var failSha = PluginInspector.InstallStaged(
            stagingDir, uploadId, targetOverride: "labapi", overwrite: false, expectedSha256: new string('0', 64),
            restart: false, confirm: null, labApiDir, exiledPluginsDir: null);
        Assert.Equal(409, failSha.Status);
        Assert.Equal("plugin_sha256_mismatch", failSha.Code);
        Assert.False(File.Exists(Path.Combine(labApiDir, "Newtonsoft.Json.dll")));
        Assert.True(File.Exists(stagedPath));

        // 6. Restart requested without exact "RESTART" -> 400 restart_confirmation_required, NOTHING installed
        var failConfirm = PluginInspector.InstallStaged(
            stagingDir, uploadId, targetOverride: "labapi", overwrite: false, expectedSha256: realSha,
            restart: true, confirm: "restart", labApiDir, exiledPluginsDir: null);
        Assert.Equal(400, failConfirm.Status);
        Assert.Equal("restart_confirmation_required", failConfirm.Code);
        Assert.False(File.Exists(Path.Combine(labApiDir, "Newtonsoft.Json.dll")));
        Assert.True(File.Exists(stagedPath));

        // 7. Clean install into labApiDir (no restart) -> installs, deletes staged DLL, no .sldtmp left
        var okInstall = PluginInspector.InstallStaged(
            stagingDir, uploadId, targetOverride: "labapi", overwrite: false, expectedSha256: realSha.ToUpperInvariant(),
            restart: false, confirm: null, labApiDir, exiledPluginsDir: null,
            verifyStrongName: _ => StrongNameVerifyStatus.Invalid);
        Assert.Equal(200, okInstall.Status);
        Assert.NotNull(okInstall.Install);
        var dOk = JObject.FromObject(okInstall.Data!);
        string targetPath = Path.Combine(labApiDir, "Newtonsoft.Json.dll");
        Assert.True(dOk["installed"]!.Value<bool>());
        Assert.Equal("Newtonsoft.Json", dOk["name"]!.Value<string>());
        Assert.Equal(u.Version, dOk["version"]!.Value<string>());
        Assert.Equal("unknown", dOk["framework"]!.Value<string>());
        Assert.Equal("labapi", dOk["target"]!.Value<string>());
        Assert.Equal(Path.GetFullPath(targetPath), dOk["target_path"]!.Value<string>());
        Assert.Equal(realSha, dOk["sha256"]!.Value<string>());
        Assert.Equal(realDll.Length, dOk["size_bytes"]!.Value<long>());
        Assert.False(dOk["replaced"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, dOk["replaced_sha256"]!.Type);
        Assert.True(dOk["restart_needed"]!.Value<bool>());
        Assert.False(dOk["restart_scheduled"]!.Value<bool>());
        Assert.Equal(JTokenType.Null, dOk["restart_in_seconds"]!.Type);
        Assert.False(string.IsNullOrWhiteSpace(dOk["note"]!.Value<string>()));

        Assert.True(File.Exists(targetPath));
        Assert.Equal(realDll, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists(targetPath + PluginInspector.TempInstallSuffix));
        Assert.False(File.Exists(stagedPath)); // staged file deleted after install

        // 8. Overwrite conflict & replace with replaced_sha256 + confirmed restart
        byte[] oldPlaceholder = Encoding.UTF8.GetBytes("previous-installed-version-bytes");
        string oldSha = Sha256Hex(oldPlaceholder);
        File.WriteAllBytes(targetPath, oldPlaceholder);

        const string uploadId2 = "plug_real_02";
        StageFileViaUploadChunks(stagingDir, uploadId2, realDll);
        Assert.True(PluginInspector.TryResolveStagedPath(stagingDir, uploadId2, out string stagedPath2));

        // Inspect detects existing file + existing_sha256
        var inspExist = PluginInspector.InspectStaged(stagingDir, uploadId2, "labapi", labApiDir, null);
        Assert.Equal(200, inspExist.Status);
        Assert.True(inspExist.Inspect!.Exists);
        Assert.True(inspExist.Inspect.OverwriteRequired);
        Assert.Equal(oldSha, inspExist.Inspect.ExistingSha256);
        Assert.True(inspExist.Inspect.Installable);

        // Install with overwrite: false -> 409 conflict with inspect, target unchanged, staged kept
        var conflict = PluginInspector.InstallStaged(
            stagingDir, uploadId2, "labapi", overwrite: false, expectedSha256: null,
            restart: false, confirm: null, labApiDir, null);
        Assert.Equal(409, conflict.Status);
        Assert.Equal("conflict", conflict.Code);
        Assert.Equal(oldSha, JObject.FromObject(conflict.Data!)["inspect"]!["existing_sha256"]!.Value<string>());
        Assert.Equal(oldPlaceholder, File.ReadAllBytes(targetPath));
        Assert.True(File.Exists(stagedPath2));

        // Install with overwrite: true + restart: true + confirm: "RESTART" -> replaces atomically
        var okReplace = PluginInspector.InstallStaged(
            stagingDir, uploadId2, "labapi", overwrite: true, expectedSha256: realSha,
            restart: true, confirm: "RESTART", labApiDir, null);
        Assert.Equal(200, okReplace.Status);
        var dRep = JObject.FromObject(okReplace.Data!);
        Assert.True(dRep["replaced"]!.Value<bool>());
        Assert.Equal(oldSha, dRep["replaced_sha256"]!.Value<string>());
        Assert.True(dRep["restart_scheduled"]!.Value<bool>());
        Assert.Equal(5, dRep["restart_in_seconds"]!.Value<int>());
        Assert.Equal(realDll, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists(targetPath + PluginInspector.TempInstallSuffix));
        Assert.False(File.Exists(stagedPath2));

        // Verify explicit audit body JSON schema (no file bytes)
        string auditJson = PluginInspector.BuildInstallAuditBody(okReplace.Install!);
        var auditObj = JObject.Parse(auditJson);
        Assert.Equal("Newtonsoft.Json", auditObj["name"]!.Value<string>());
        Assert.Equal(u.Version, auditObj["version"]!.Value<string>());
        Assert.Equal("unknown", auditObj["framework"]!.Value<string>());
        Assert.Equal(Path.GetFullPath(targetPath), auditObj["target_path"]!.Value<string>());
        Assert.Equal(realSha, auditObj["sha256"]!.Value<string>());
        Assert.Equal(realDll.Length, auditObj["size_bytes"]!.Value<long>());
        Assert.True(auditObj["overwrite"]!.Value<bool>());
        Assert.True(auditObj["replaced"]!.Value<bool>());
        Assert.Equal(oldSha, auditObj["replaced_sha256"]!.Value<string>());
        Assert.True(auditObj["restart_requested"]!.Value<bool>());
        Assert.Equal(uploadId2, auditObj["upload_id"]!.Value<string>());
        Assert.Null(auditObj["data_base64"]);

        string restartAuditJson = PluginInspector.BuildRestartAuditBody("plugin_install", 5, "root", uploadId2, "Newtonsoft.Json");
        var restartObj = JObject.Parse(restartAuditJson);
        Assert.Equal("plugin_install", restartObj["reason"]!.Value<string>());
        Assert.Equal(5, restartObj["in_seconds"]!.Value<int>());
        Assert.Equal("root", restartObj["by_key_id"]!.Value<string>());

        var wsEvent = PluginInspector.BuildRestartScheduledEventData("plugin_install", 5, "root");
        Assert.Equal("plugin_install", wsEvent["reason"]!.Value<string>());
        Assert.Equal(5, wsEvent["in_seconds"]!.Value<int>());
        Assert.Equal("root", wsEvent["by_key_id"]!.Value<string>());
    }

    [Fact]
    public void InspectAndInstall_ErrorCases_NotStaged_InvalidAssembly_InvalidTarget_SelfOverwrite()
    {
        string stagingDir = Path.Combine(_tempDir, PluginInspector.StagingDirName);
        string labApiDir = Path.Combine(_tempDir, "lab_err");
        Directory.CreateDirectory(labApiDir);

        // 1. Only partial .sldpart exists (not completed) -> 404 plugin_not_staged
        const string partialId = "plug_part_01";
        Assert.Equal(200, PluginInspector.UploadChunk(stagingDir, partialId, 0, Convert.ToBase64String(new byte[] { 1, 2, 3 }), false, null).Status);
        var notStaged = PluginInspector.InspectStaged(stagingDir, partialId, null, labApiDir, null);
        Assert.Equal(404, notStaged.Status);
        Assert.Equal("plugin_not_staged", notStaged.Code);

        // 2. Completed staged non-assembly garbage -> 422 plugin_invalid_assembly
        const string junkId = "plug_junk_01";
        StageFileViaUploadChunks(stagingDir, junkId, Encoding.UTF8.GetBytes("definitely not a PE/CLR assembly"));
        var invalidAsm = PluginInspector.InspectStaged(stagingDir, junkId, null, labApiDir, null);
        Assert.Equal(422, invalidAsm.Status);
        Assert.Equal("plugin_invalid_assembly", invalidAsm.Code);

        // 3. Invalid target override -> 400 invalid_argument
        var badTarget = PluginInspector.InspectStaged(stagingDir, junkId, "invalid_fw", labApiDir, null);
        Assert.Equal(400, badTarget.Status);
        Assert.Equal("invalid_argument", badTarget.Code);

        // 4. Self-overwrite via selfPluginPath on a real assembly -> 403 plugin_self_overwrite_forbidden
        byte[] realDll = File.ReadAllBytes(GetRealTestAssemblyPath());
        const string selfId = "plug_self_01";
        StageFileViaUploadChunks(stagingDir, selfId, realDll);
        string pretendSelf = Path.Combine(labApiDir, "Newtonsoft.Json.dll");
        var selfBlocked = PluginInspector.InstallStaged(
            stagingDir, selfId, targetOverride: "labapi", overwrite: true, expectedSha256: null,
            restart: false, confirm: null, labApiDir, null, selfPluginPath: pretendSelf);
        Assert.Equal(403, selfBlocked.Status);
        Assert.Equal("plugin_self_overwrite_forbidden", selfBlocked.Code);
        Assert.True(JObject.FromObject(selfBlocked.Data!)["inspect"]!["self_overwrite"]!.Value<bool>());
        Assert.False(File.Exists(pretendSelf));
    }

    // ──────────────── 7. Bounded staging directory sweep ────────────────

    [Fact]
    public void SweepStagingDirectory_OnlyDeletesExpiredDllAndSldpartDirectlyInsideStagingDir()
    {
        string stagingDir = Path.Combine(_tempDir, PluginInspector.StagingDirName);
        string nestedDir = Path.Combine(stagingDir, "nested");
        string siblingDir = Path.Combine(_tempDir, "other_plugins");
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(nestedDir);
        Directory.CreateDirectory(siblingDir);

        string idxPath = Path.Combine(_tempDir, "danger-upload-index.json");
        var uploadIndex = new DangerUploadIndex(idxPath);

        string expiredDll = Path.Combine(stagingDir, "old_upload_01.dll");
        string expiredPart = Path.Combine(stagingDir, "old_upload_02.dll.old_upload_02.sldpart");
        string boundaryDll = Path.Combine(stagingDir, "boundary_01.dll");
        string freshDll = Path.Combine(stagingDir, "fresh_01.dll");
        string unrelatedTxt = Path.Combine(stagingDir, "keep.txt");
        string nestedDll = Path.Combine(nestedDir, "nested_old.dll");
        string nestedPart = Path.Combine(nestedDir, "nested_old.sldpart");
        string outsideDll = Path.Combine(siblingDir, "installed_old.dll");
        string parentDll = Path.Combine(_tempDir, "parent_old.dll");

        foreach (string f in new[] { expiredDll, expiredPart, boundaryDll, freshDll, unrelatedTxt, nestedDll, nestedPart, outsideDll, parentDll })
            File.WriteAllBytes(f, new byte[] { 1, 2, 3, 4 });

        uploadIndex.Register(expiredPart);

        var nowUtc = new DateTime(2026, 12, 5, 18, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(expiredDll, nowUtc.AddHours(-25));
        File.SetLastWriteTimeUtc(expiredPart, nowUtc.AddHours(-30));
        File.SetLastWriteTimeUtc(boundaryDll, nowUtc.AddHours(-24)); // exactly cutoff -> kept
        File.SetLastWriteTimeUtc(freshDll, nowUtc.AddHours(-2));
        File.SetLastWriteTimeUtc(unrelatedTxt, nowUtc.AddHours(-100));
        File.SetLastWriteTimeUtc(nestedDll, nowUtc.AddHours(-100));
        File.SetLastWriteTimeUtc(nestedPart, nowUtc.AddHours(-100));
        File.SetLastWriteTimeUtc(outsideDll, nowUtc.AddHours(-100));
        File.SetLastWriteTimeUtc(parentDll, nowUtc.AddHours(-100));

        DangerUploadSweepResult sweep = PluginInspector.SweepStagingDirectory(stagingDir, TimeSpan.FromHours(24), nowUtc, uploadIndex);

        Assert.Equal(2, sweep.Deleted.Count);
        Assert.Contains(sweep.Deleted, d => string.Equals(d.Path, Path.GetFullPath(expiredDll), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(sweep.Deleted, d => string.Equals(d.Path, Path.GetFullPath(expiredPart), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, sweep.Kept.Count);
        Assert.Empty(sweep.Failed);

        // Deleted files gone; expired part unregistered from index
        Assert.False(File.Exists(expiredDll));
        Assert.False(File.Exists(expiredPart));
        Assert.Empty(uploadIndex.Snapshot());

        // Fresh, boundary, non-dll/sldpart, nested (non-recursive), and outside files untouched
        Assert.True(File.Exists(boundaryDll));
        Assert.True(File.Exists(freshDll));
        Assert.True(File.Exists(unrelatedTxt));
        Assert.True(File.Exists(nestedDll));
        Assert.True(File.Exists(nestedPart));
        Assert.True(File.Exists(outsideDll));
        Assert.True(File.Exists(parentDll));

        // Non-existent staging dir is a no-op and is not created
        string nonExistent = Path.Combine(_tempDir, "does-not-exist-staging");
        var emptySweep = PluginInspector.SweepStagingDirectory(nonExistent, TimeSpan.FromHours(24), nowUtc);
        Assert.Empty(emptySweep.Deleted);
        Assert.False(Directory.Exists(nonExistent));
    }

    // ──────────────── 8. AuditFileGuard & DangerAuditStore redaction ────────────────

    [Fact]
    public void AuditFileGuard_ProtectsDangerPluginStagingDirectory_AndDangerAuditCollapsesUploadChunkBody()
    {
        string cfgDir = Path.Combine(_tempDir, "cfg");
        string stagingDir = PluginInspector.ResolveStagingDir(cfgDir);
        string siblingDir = Path.Combine(cfgDir, PluginInspector.StagingDirName + "2");

        AuditFileGuard.RegisterProtectedDirectory(stagingDir);

        Assert.True(AuditFileGuard.IsProtected(stagingDir));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(stagingDir, "upload_0001.dll")));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(stagingDir, "upload_0001.dll.upload_0001.sldpart")));
        Assert.Throws<ProtectedAuditFileException>(() =>
            AuditFileGuard.EnsureAllowedForNonRoot(Path.Combine(stagingDir, "upload_0001.dll")));

        // Sibling prefix directory is NOT blocked
        Assert.False(AuditFileGuard.IsProtected(siblingDir));
        Assert.False(AuditFileGuard.IsProtected(Path.Combine(siblingDir, "other.dll")));

        // DangerAuditStore collapses data_base64 and unparsable bodies on plugins/upload_chunk
        string redactedValid = DangerAuditStore.PrepareAuditBody(
            "/control/danger/plugins/upload_chunk",
            "{\"upload_id\":\"plug_0001\",\"offset\":0,\"data_base64\":\"AAAA\",\"final\":false}");
        Assert.Contains("<base64 4 chars>", redactedValid);
        Assert.DoesNotContain("AAAA", redactedValid);

        string redactedBad = DangerAuditStore.PrepareAuditBody(
            "/control/danger/plugins/upload_chunk",
            "{broken-json-base64-payload");
        Assert.Equal("<unparsable body>", redactedBad);
    }
}
