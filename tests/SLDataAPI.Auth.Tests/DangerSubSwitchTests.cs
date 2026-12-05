// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class DangerSubSwitchTests : IDisposable
{
    public DangerSubSwitchTests() => Localization.SetLanguage("zh-CN");
    public void Dispose() => Localization.SetLanguage("zh-CN");

    [Theory]
    [InlineData("/control/danger/files/list", DangerFeature.Files)]
    [InlineData("/control/danger/files/upload_status", DangerFeature.Files)]
    [InlineData("/control/danger/files/upload_abort", DangerFeature.Files)]
    [InlineData("/control/danger/terminal/exec", DangerFeature.Terminal)]
    [InlineData("/control/danger/terminal/ws", DangerFeature.Terminal)]
    [InlineData("/control/danger/audit/query", DangerFeature.Audit)]
    [InlineData("/control/danger/audit/export", DangerFeature.Audit)]
    [InlineData("/control/danger/status", DangerFeature.Status)]
    [InlineData("/control/danger/unknown", DangerFeature.None)]
    [InlineData("/control/logs", DangerFeature.None)]
    public void ClassifyPath_MapsPathsToFeatures(string path, DangerFeature expected) =>
        Assert.Equal(expected, DangerZoneGate.ClassifyPath(path));

    [Theory]
    [InlineData("/control/danger/status", true)]
    [InlineData("/control/whoami", true)]
    [InlineData("/CONTROL/WHOAMI", true)]
    [InlineData("/control/danger/files/list", false)]
    [InlineData("/control/logs/status", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsAuthOnlyPath_OnlyStatusAndWhoAmI(string? path, bool expected)
    {
        Assert.Equal(expected, DangerZoneGate.IsAuthOnlyPath(path));
        if (path == "/control/danger/status")
            Assert.False(DangerZoneGate.RequiresGate(path));
        if (path == "/control/danger/files/list")
            Assert.True(DangerZoneGate.RequiresGate(path));
    }

    [Theory]
    // path, auth, master, files, terminal, tls, root -> status, code
    [InlineData("/control/danger/files/list", false, true, true, true, true, true, 401, "unauthorized")]
    [InlineData("/control/danger/files/list", true, false, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/terminal/exec", true, false, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/files/list", true, true, false, true, false, true, 403, "danger_zone_tls_required")]
    [InlineData("/control/danger/files/list", true, true, false, true, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/files/list", true, true, false, true, true, true, 404, "danger_files_disabled")]
    [InlineData("/control/danger/files/write_chunk", true, true, false, false, true, true, 404, "danger_files_disabled")]
    [InlineData("/control/danger/files/upload_status", true, true, false, true, true, true, 404, "danger_files_disabled")]
    [InlineData("/control/danger/terminal/exec", true, true, true, false, true, true, 404, "danger_terminal_disabled")]
    [InlineData("/control/danger/terminal/ws", true, true, true, false, true, true, 404, "danger_terminal_disabled")]
    [InlineData("/control/danger/terminal/ws", true, true, true, false, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/files/list", true, true, true, false, true, true, 200, "")]
    [InlineData("/control/danger/terminal/exec", true, true, false, true, true, true, 200, "")]
    [InlineData("/control/danger/audit/query", true, true, false, false, true, true, 200, "")]
    [InlineData("/control/danger/audit/export", true, true, false, false, true, true, 200, "")]
    [InlineData("/control/danger/audit/query", true, true, false, false, true, false, 403, "danger_zone_root_required")]
    public void EvaluateForPath_AppliesSubSwitchesAfterMasterTlsAndRoot(
        string path, bool auth, bool master, bool files, bool terminal, bool tls, bool root, int status, string code)
    {
        var d = DangerZoneGate.EvaluateForPath(path, auth, master, files, terminal, tls, root);
        Assert.Equal(status == 200, d.Allowed);
        Assert.Equal(status, d.Status);
        Assert.Equal(code, d.Code);
    }

    [Fact]
    public void SubSwitchMessages_AreLocalized()
    {
        Localization.SetLanguage("zh-CN");
        Assert.Contains("danger_files_enabled", Localization.DangerFilesDisabled);
        Assert.Contains("danger_terminal_enabled", Localization.DangerTerminalDisabled);
        Localization.SetLanguage("en");
        Assert.Contains("disabled", Localization.DangerFilesDisabled);
        Assert.Contains("disabled", Localization.DangerTerminalDisabled);
        Assert.Equal("danger_upload_offset_mismatch", Localization.CodeDangerUploadOffsetMismatch);
        Assert.Equal("danger_upload_checksum_mismatch", Localization.CodeDangerUploadChecksumMismatch);
    }
}
