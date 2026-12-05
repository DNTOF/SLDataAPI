// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class DangerZoneGateTests : IDisposable
{
    public DangerZoneGateTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    [Theory]
    // 1. Not authenticated -> always 401 unauthorized regardless of other flags
    [InlineData(false, false, false, false, false, 401, "unauthorized")]
    [InlineData(false, false, false, true,  false, 401, "unauthorized")]
    [InlineData(false, false, true,  false, false, 401, "unauthorized")]
    [InlineData(false, false, true,  true,  false, 401, "unauthorized")]
    [InlineData(false, true,  false, false, false, 401, "unauthorized")]
    [InlineData(false, true,  false, true,  false, 401, "unauthorized")]
    [InlineData(false, true,  true,  false, false, 401, "unauthorized")]
    [InlineData(false, true,  true,  true,  false, 401, "unauthorized")]
    // 2. Authenticated, danger_zone_enabled=false -> 404 danger_zone_disabled
    [InlineData(true,  false, false, false, false, 404, "danger_zone_disabled")]
    [InlineData(true,  false, false, true,  false, 404, "danger_zone_disabled")]
    [InlineData(true,  false, true,  false, false, 404, "danger_zone_disabled")]
    [InlineData(true,  false, true,  true,  false, 404, "danger_zone_disabled")]
    // 3. Authenticated, enabled, not native TLS -> 403 danger_zone_tls_required
    [InlineData(true,  true,  false, false, false, 403, "danger_zone_tls_required")]
    [InlineData(true,  true,  false, true,  false, 403, "danger_zone_tls_required")]
    // 4. Authenticated, enabled, native TLS, not root -> 403 danger_zone_root_required
    [InlineData(true,  true,  true,  false, false, 403, "danger_zone_root_required")]
    // 5. All four satisfied -> 200 allowed
    [InlineData(true,  true,  true,  true,  true,  200, "")]
    public void Evaluate_AllSixteenCombinations_FollowStrictPriorityOrder(
        bool authenticated,
        bool dangerZoneEnabled,
        bool isNativeTls,
        bool isRoot,
        bool expectedAllowed,
        int expectedStatus,
        string expectedCode)
    {
        foreach (string lang in new[] { "zh-CN", "en" })
        {
            Localization.SetLanguage(lang);
            DangerZoneDecision decision = DangerZoneGate.Evaluate(
                authenticated, dangerZoneEnabled, isNativeTls, isRoot);

            Assert.Equal(expectedAllowed, decision.Allowed);
            Assert.Equal(expectedStatus, decision.Status);
            Assert.Equal(expectedCode, decision.Code);
            if (!expectedAllowed)
                Assert.False(string.IsNullOrWhiteSpace(decision.Message));
            else
                Assert.Empty(decision.Message);
        }
    }

    [Theory]
    [InlineData("/control/danger", true)]
    [InlineData("/control/danger/files/list", true)]
    [InlineData("/control/danger/terminal/exec", true)]
    [InlineData("/control/danger/terminal/ws", true)]
    [InlineData("/control/danger/audit/query", true)]
    [InlineData("/control/danger/audit/export", true)]
    [InlineData("/CONTROL/DANGER/FILES/READ", true)]
    [InlineData("/control/files/list", false)]
    [InlineData("/control/terminal/exec", false)]
    [InlineData("/control/logs/status", false)]
    [InlineData("/control/dangerous", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDangerZonePath_MatchesOnlyDangerNamespace(string? path, bool expected)
    {
        Assert.Equal(expected, DangerZoneGate.IsDangerZonePath(path));
    }

    [Fact]
    public void LogsStatusEndpoint_AllowedAsReadOnlyForDutyAdminAndRoot()
    {
        Assert.False(EndpointAcl.IsWriteOperation("/control/logs/status", "{}"));
        Assert.True(EndpointAcl.DefaultCatalog.TryGetValue("/control/logs/status", out bool catAllow) && catAllow);
        Assert.True(EndpointAcl.DutyDefaults.TryGetValue("/control/logs/status", out var dutyGrant));
        Assert.True(dutyGrant.Permits(wantWrite: false));
        Assert.False(dutyGrant.Permits(wantWrite: true));

        var duty = EndpointAcl.MergeEffective("duty", null, null);
        Assert.True(EndpointAcl.IsAllowed(duty, "/control/logs/status", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/logs/status", wantWrite: true));

        var admin = EndpointAcl.MergeEffective("admin", null, null);
        Assert.True(EndpointAcl.IsAllowed(admin, "/control/logs/status", wantWrite: false));

        var root = EndpointAcl.MergeEffective("root", null, null);
        Assert.True(EndpointAcl.IsAllowed(root, "/control/logs/status", wantWrite: false));
    }
}
