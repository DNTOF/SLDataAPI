// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Auth;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class ControlAuditViewTests
{
    [Fact]
    public void Root_SeesAllEntriesBodiesAndIp()
    {
        Assert.True(ControlAuditView.IsPrivilegedViewer("root"));
        Assert.Equal("all", ControlAuditView.ScopeForViewer("root"));
        Assert.True(ControlAuditView.CanSeeIp("root"));
        Assert.True(ControlAuditView.CanSeeEntry("ops-admin", "root", "root"));
        Assert.True(ControlAuditView.CanSeeEntry("duty1", "root", "root"));

        string body = ControlAuditView.BodyForViewer(
            "{\"command\":\"ban 1\"}", "ops-admin", "root", "root");
        Assert.Contains("ban 1", body);
        Assert.DoesNotContain(ControlAuditView.RedactedBody, body);
    }

    [Fact]
    public void Admin_IsSelfScoped_CannotSeeOtherEntriesOrIp()
    {
        Assert.False(ControlAuditView.IsPrivilegedViewer("admin"));
        Assert.Equal("self", ControlAuditView.ScopeForViewer("admin"));
        Assert.False(ControlAuditView.CanSeeIp("admin"));

        // 仅看自己的条目，不看他人
        Assert.True(ControlAuditView.CanSeeEntry("admin1", "admin1", "admin"));
        Assert.True(ControlAuditView.CanSeeEntry("ADMIN1", "admin1", "admin"));
        Assert.False(ControlAuditView.CanSeeEntry("admin2", "admin1", "admin"));
        Assert.False(ControlAuditView.CanSeeEntry("root", "admin1", "admin"));

        Assert.Equal(ControlAuditView.RedactedBody,
            ControlAuditView.BodyForViewer("{\"command\":\"ban 1\"}", "admin2", "admin1", "admin"));
        Assert.Contains("ban 1",
            ControlAuditView.BodyForViewer("{\"command\":\"ban 1\"}", "admin1", "admin1", "admin"));
    }

    [Fact]
    public void Duty_IsSelfScoped_CannotSeeOtherKeyOrIp()
    {
        Assert.False(ControlAuditView.IsPrivilegedViewer("duty"));
        Assert.Equal("self", ControlAuditView.ScopeForViewer("duty"));
        Assert.False(ControlAuditView.CanSeeIp("duty"));

        Assert.False(ControlAuditView.CanSeeEntry("admin-key", "duty1", "duty"));
        string body = ControlAuditView.BodyForViewer(
            "{\"command\":\"ban 1\"}", "admin-key", "duty1", "duty");
        Assert.Equal(ControlAuditView.RedactedBody, body);
    }

    [Fact]
    public void Duty_CanSeeOwnEntryAndPayload()
    {
        Assert.True(ControlAuditView.CanSeeEntry("duty1", "duty1", "duty"));
        string body = ControlAuditView.BodyForViewer(
            "{\"action\":\"list\"}", "duty1", "duty1", "duty");
        Assert.Contains("list", body);
    }

    [Fact]
    public void UnknownViewer_CannotSeeEntriesOrBodies()
    {
        Assert.Equal("self", ControlAuditView.ScopeForViewer(null));
        Assert.False(ControlAuditView.CanSeeIp(null));
        Assert.False(ControlAuditView.CanSeeEntry("ops", null, "duty"));
        Assert.Equal(ControlAuditView.RedactedBody,
            ControlAuditView.BodyForViewer("{\"x\":1}", "ops", null, "duty"));
    }

    [Fact]
    public void RedactSecrets_MasksLiveDutyRootKeysAndJsonFields()
    {
        string raw = "{\"command\":\"sldataapi\",\"token\":\"abc\",\"api_key\":\"sld_live_ABCDEF123456\"} Bearer sld_duty_ZZZ extra sld_root_TOPSECRET999";
        string redacted = ControlAuditView.RedactSecrets(raw);
        Assert.DoesNotContain("sld_live_ABCDEF123456", redacted);
        Assert.DoesNotContain("sld_duty_ZZZ", redacted);
        Assert.DoesNotContain("sld_root_TOPSECRET999", redacted);
        Assert.Contains("sld_***", redacted);
        Assert.Contains("Bearer ***", redacted);
        Assert.Contains("\"***\"", redacted);
    }

    [Fact]
    public void RedactSecrets_MasksBasicAuthCustomHeadersAndExtendedJsonSecretFields()
    {
        string raw = "Authorization: Basic dXNlcjpzZWNyZXQ= X-SLDataAPI-Key: super_key_1 X-DNTOF-Voice-Key: voice_key_2 " +
                     "{\"refresh_token\":\"rt_123\",\"client_secret\":\"cs_456\",\"tls_password\":\"tp_789\",\"passphrase\":\"pp_000\"}";
        string redacted = ControlAuditView.RedactSecrets(raw);
        Assert.DoesNotContain("dXNlcjpzZWNyZXQ=", redacted);
        Assert.DoesNotContain("super_key_1", redacted);
        Assert.DoesNotContain("voice_key_2", redacted);
        Assert.DoesNotContain("rt_123", redacted);
        Assert.DoesNotContain("cs_456", redacted);
        Assert.DoesNotContain("tp_789", redacted);
        Assert.DoesNotContain("pp_000", redacted);
        Assert.Contains("Basic ***", redacted);
    }

    [Theory]
    [InlineData("/control/moderation/kick", true)]
    [InlineData("/control/console/command", true)]
    [InlineData("console:sldataapi cert regen", true)]
    [InlineData("/control/danger", false)]
    [InlineData("/control/danger/files/read", false)]
    [InlineData("/control/danger/files/write", false)]
    [InlineData("/control/danger/audit/query", false)]
    [InlineData("/control/danger/terminal/exec", false)]
    [InlineData("/CONTROL/DANGER/TERMINAL/WS", false)]
    [InlineData("terminal:exec", false)]
    [InlineData("terminal:ws_open", false)]
    public void IsControlAuditEndpoint_ExcludesDangerAndTerminalEntries(string endpoint, bool expected)
    {
        Assert.Equal(expected, ControlAuditView.IsControlAuditEndpoint(endpoint));
    }
}
