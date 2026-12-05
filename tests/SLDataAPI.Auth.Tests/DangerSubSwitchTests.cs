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
    [InlineData("/control/danger/recordings/list", DangerFeature.Recordings)]
    [InlineData("/control/danger/recordings/timeline", DangerFeature.Recordings)]
    [InlineData("/control/danger/recordings/read_chunk", DangerFeature.Recordings)]
    [InlineData("/control/danger/recordings/stream", DangerFeature.Recordings)]
    [InlineData("/CONTROL/DANGER/RECORDINGS/LIST", DangerFeature.Recordings)]
    [InlineData("/control/danger/plugins/list", DangerFeature.Plugins)]
    [InlineData("/control/danger/plugins/upload", DangerFeature.Plugins)]
    [InlineData("/control/danger/plugins/upload_chunk", DangerFeature.Plugins)]
    [InlineData("/control/danger/plugins/upload_status", DangerFeature.Plugins)]
    [InlineData("/control/danger/plugins/upload_abort", DangerFeature.Plugins)]
    [InlineData("/control/danger/plugins/inspect", DangerFeature.Plugins)]
    [InlineData("/control/danger/plugins/install", DangerFeature.Plugins)]
    [InlineData("/control/danger/plugins/restart", DangerFeature.Plugins)]
    [InlineData("/control/danger/replays/list", DangerFeature.Replays)]
    [InlineData("/control/danger/replays/frames", DangerFeature.Replays)]
    [InlineData("/control/danger/replays/map", DangerFeature.Replays)]
    [InlineData("/control/danger/replays/read_chunk", DangerFeature.Replays)]
    [InlineData("/control/danger/replays/stream", DangerFeature.Replays)]
    [InlineData("/CONTROL/DANGER/REPLAYS/FRAMES", DangerFeature.Replays)]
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
    // path, auth, master, files, terminal, recordings, plugins, replays, tls, root -> status, code
    [InlineData("/control/danger/files/list", false, true, true, true, true, true, true, true, true, 401, "unauthorized")]
    [InlineData("/control/danger/recordings/list", false, true, true, true, true, true, true, true, true, 401, "unauthorized")]
    [InlineData("/control/danger/plugins/list", false, true, true, true, true, true, true, true, true, 401, "unauthorized")]
    [InlineData("/control/danger/replays/list", false, true, true, true, true, true, true, true, true, 401, "unauthorized")]
    [InlineData("/control/danger/files/list", true, false, true, true, true, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/terminal/exec", true, false, true, true, true, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/recordings/list", true, false, true, true, true, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/recordings/stream", true, false, true, true, true, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/plugins/list", true, false, true, true, true, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/replays/list", true, false, true, true, true, true, true, true, true, 404, "danger_zone_disabled")]
    [InlineData("/control/danger/files/list", true, true, false, true, true, true, true, false, true, 403, "danger_zone_tls_required")]
    [InlineData("/control/danger/recordings/list", true, true, true, true, false, true, true, false, true, 403, "danger_zone_tls_required")]
    [InlineData("/control/danger/recordings/stream", true, true, true, true, false, true, true, false, true, 403, "danger_zone_tls_required")]
    [InlineData("/control/danger/plugins/list", true, true, true, true, true, false, true, false, true, 403, "danger_zone_tls_required")]
    [InlineData("/control/danger/replays/list", true, true, true, true, true, true, false, false, true, 403, "danger_zone_tls_required")]
    [InlineData("/control/danger/files/list", true, true, false, true, true, true, true, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/recordings/list", true, true, true, true, false, true, true, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/recordings/stream", true, true, true, true, false, true, true, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/plugins/list", true, true, true, true, true, false, true, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/replays/list", true, true, true, true, true, true, false, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/files/list", true, true, false, true, true, true, true, true, true, 404, "danger_files_disabled")]
    [InlineData("/control/danger/files/write_chunk", true, true, false, false, false, false, false, true, true, 404, "danger_files_disabled")]
    [InlineData("/control/danger/files/upload_status", true, true, false, true, true, true, true, true, true, 404, "danger_files_disabled")]
    [InlineData("/control/danger/terminal/exec", true, true, true, false, true, true, true, true, true, 404, "danger_terminal_disabled")]
    [InlineData("/control/danger/terminal/ws", true, true, true, false, true, true, true, true, true, 404, "danger_terminal_disabled")]
    [InlineData("/control/danger/terminal/ws", true, true, true, false, true, true, true, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/recordings/list", true, true, true, true, false, true, true, true, true, 404, "danger_recordings_disabled")]
    [InlineData("/control/danger/recordings/stream", true, true, true, true, false, true, true, true, true, 404, "danger_recordings_disabled")]
    [InlineData("/control/danger/plugins/list", true, true, true, true, true, false, true, true, true, 404, "danger_plugins_disabled")]
    [InlineData("/control/danger/replays/list", true, true, true, true, true, true, false, true, true, 404, "danger_replays_disabled")]
    [InlineData("/control/danger/replays/frames", true, true, true, true, true, true, false, true, true, 404, "danger_replays_disabled")]
    [InlineData("/control/danger/replays/map", true, true, true, true, true, true, false, true, true, 404, "danger_replays_disabled")]
    [InlineData("/control/danger/replays/read_chunk", true, true, true, true, true, true, false, true, true, 404, "danger_replays_disabled")]
    [InlineData("/control/danger/replays/stream", true, true, true, true, true, true, false, true, true, 404, "danger_replays_disabled")]
    [InlineData("/control/danger/replays/stream", true, true, true, true, true, true, false, false, true, 403, "danger_zone_tls_required")]
    [InlineData("/control/danger/replays/stream", true, true, true, true, true, true, false, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/files/list", true, true, true, false, false, false, false, true, true, 200, "")]
    [InlineData("/control/danger/terminal/exec", true, true, false, true, false, false, false, true, true, 200, "")]
    [InlineData("/control/danger/recordings/list", true, true, false, false, true, false, false, true, true, 200, "")]
    [InlineData("/control/danger/recordings/stream", true, true, false, false, true, false, false, true, true, 200, "")]
    [InlineData("/control/danger/plugins/list", true, true, false, false, false, true, false, true, true, 200, "")]
    [InlineData("/control/danger/replays/list", true, true, false, false, false, false, true, true, true, 200, "")]
    [InlineData("/control/danger/replays/frames", true, true, false, false, false, false, true, true, true, 200, "")]
    [InlineData("/control/danger/replays/map", true, true, false, false, false, false, true, true, true, 200, "")]
    [InlineData("/control/danger/replays/read_chunk", true, true, false, false, false, false, true, true, true, 200, "")]
    [InlineData("/control/danger/replays/stream", true, true, false, false, false, false, true, true, true, 200, "")]
    [InlineData("/control/danger/audit/query", true, true, false, false, false, false, false, true, true, 200, "")]
    [InlineData("/control/danger/audit/export", true, true, false, false, false, false, false, true, true, 200, "")]
    [InlineData("/control/danger/audit/query", true, true, false, false, false, false, false, true, false, 403, "danger_zone_root_required")]
    [InlineData("/control/danger/unknown", true, true, false, false, false, false, false, true, true, 200, "")]
    public void EvaluateForPath_AppliesSubSwitchesAfterMasterTlsAndRoot(
        string path, bool auth, bool master, bool files, bool terminal, bool recordings, bool plugins, bool replays, bool tls, bool root, int status, string code)
    {
        var d = DangerZoneGate.EvaluateForPath(path, auth, master, files, terminal, recordings, plugins, replays, tls, root);
        Assert.Equal(status == 200, d.Allowed);
        Assert.Equal(status, d.Status);
        Assert.Equal(code, d.Code);
    }

    [Fact]
    public void EvaluateForPath_AllSubSwitches_ExhaustivePriorityMatrix()
    {
        var cases = new[]
        {
            ("/control/danger/recordings/list", "danger_recordings_disabled", 0),
            ("/control/danger/plugins/status", "danger_plugins_disabled", 1),
            ("/control/danger/replays/list", "danger_replays_disabled", 2),
        };

        foreach (var (path, disabledCode, idx) in cases)
        {
            foreach (bool auth in new[] { false, true })
            foreach (bool master in new[] { false, true })
            foreach (bool tls in new[] { false, true })
            foreach (bool root in new[] { false, true })
            foreach (bool subEnabled in new[] { false, true })
            {
                bool rec = idx == 0 ? subEnabled : !subEnabled;
                bool plg = idx == 1 ? subEnabled : !subEnabled;
                bool rep = idx == 2 ? subEnabled : !subEnabled;

                var d = DangerZoneGate.EvaluateForPath(path, auth, master, false, false, rec, plg, rep, tls, root);

                if (!auth) { Assert.Equal(401, d.Status); Assert.Equal("unauthorized", d.Code); }
                else if (!master) { Assert.Equal(404, d.Status); Assert.Equal("danger_zone_disabled", d.Code); }
                else if (!tls) { Assert.Equal(403, d.Status); Assert.Equal("danger_zone_tls_required", d.Code); }
                else if (!root) { Assert.Equal(403, d.Status); Assert.Equal("danger_zone_root_required", d.Code); }
                else if (!subEnabled) { Assert.Equal(404, d.Status); Assert.Equal(disabledCode, d.Code); }
                else { Assert.True(d.Allowed); Assert.Equal(200, d.Status); Assert.Equal("", d.Code); }
            }
        }
    }

    [Fact]
    public void SubSwitchMessages_AreLocalized()
    {
        Localization.SetLanguage("zh-CN");
        Assert.Contains("danger_files_enabled", Localization.DangerFilesDisabled);
        Assert.Contains("danger_terminal_enabled", Localization.DangerTerminalDisabled);
        Assert.Contains("danger_recordings_enabled", Localization.DangerRecordingsDisabled);
        Assert.Contains("danger_plugins_enabled", Localization.DangerPluginsDisabled);
        Assert.Contains("danger_replays_enabled", Localization.DangerReplaysDisabled);
        Localization.SetLanguage("en");
        Assert.Contains("disabled", Localization.DangerFilesDisabled);
        Assert.Contains("disabled", Localization.DangerTerminalDisabled);
        Assert.Contains("disabled", Localization.DangerRecordingsDisabled);
        Assert.Contains("disabled", Localization.DangerPluginsDisabled);
        Assert.Contains("disabled", Localization.DangerReplaysDisabled);
        Assert.Equal("danger_recordings_disabled", Localization.CodeDangerRecordingsDisabled);
        Assert.Equal("danger_plugins_disabled", Localization.CodeDangerPluginsDisabled);
        Assert.Equal("danger_replays_disabled", Localization.CodeDangerReplaysDisabled);
        Assert.Equal("danger_upload_offset_mismatch", Localization.CodeDangerUploadOffsetMismatch);
        Assert.Equal("danger_upload_checksum_mismatch", Localization.CodeDangerUploadChecksumMismatch);
    }
}
