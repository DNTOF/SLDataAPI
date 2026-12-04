// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Auth;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class TerminalAccessTests : IDisposable
{
    public TerminalAccessTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    [Fact]
    public void CatalogAndDutyDefaults_TerminalInCatalogOnly_NeverInDutyDefaults()
    {
        Assert.True(EndpointAcl.DefaultCatalog.TryGetValue("/control/terminal/", out bool catAllow));
        Assert.True(catAllow);

        Assert.False(EndpointAcl.DutyDefaults.ContainsKey("/control/terminal/"));
        Assert.False(EndpointAcl.DutyDefaults.ContainsKey("/control/terminal/exec"));
        Assert.False(EndpointAcl.DutyDefaults.ContainsKey("/control/terminal/ws"));
    }

    [Theory]
    [InlineData("/control/terminal/exec")]
    [InlineData("/control/terminal/ws")]
    [InlineData("/control/terminal")]
    [InlineData("/CONTROL/TERMINAL/EXEC")]
    public void IsTerminalEndpoint_RecognizesTerminalNamespace(string path)
    {
        Assert.True(TerminalAccess.IsTerminalEndpoint(path));
        Assert.True(EndpointAcl.IsWriteOperation(path.ToLowerInvariant(), "{}"));
    }

    [Theory]
    [InlineData("/control/console/command")]
    [InlineData("/control/files/read")]
    [InlineData("/get_sl_data")]
    [InlineData("")]
    public void IsTerminalEndpoint_IgnoresOtherPaths(string path)
    {
        Assert.False(TerminalAccess.IsTerminalEndpoint(path));
    }

    [Fact]
    public void AdminDefault_AllowsTerminalExecAndWs()
    {
        var adminGrants = EndpointAcl.MergeEffective("admin", null, null);

        Assert.True(TerminalAccess.IsAuthorized("admin", adminGrants, TerminalAccess.ExecPath, out string err1, out string code1));
        Assert.Empty(err1);
        Assert.Empty(code1);

        Assert.True(TerminalAccess.IsAuthorized("admin", adminGrants, TerminalAccess.WsPath, out string err2, out string code2));
        Assert.Empty(err2);
        Assert.Empty(code2);
    }

    [Fact]
    public void DutyDefault_RejectedWithForbiddenInBothLanguages()
    {
        var dutyGrants = EndpointAcl.MergeEffective("duty", null, null);

        Localization.SetLanguage("zh-CN");
        Assert.False(TerminalAccess.IsAuthorized("duty", dutyGrants, TerminalAccess.ExecPath, out string zhErr, out string zhCode));
        Assert.Equal("forbidden", zhCode);
        Assert.Contains("admin", zhErr);

        Localization.SetLanguage("en");
        Assert.False(TerminalAccess.IsAuthorized("duty", dutyGrants, TerminalAccess.WsPath, out string enErr, out string enCode));
        Assert.Equal("forbidden", enCode);
        Assert.Contains("admin", enErr);
    }

    [Fact]
    public void DutyWithExplicitAclOverride_StillRejected()
    {
        var overrideMap = new Dictionary<string, object>
        {
            ["/control/terminal/"] = true,
            ["/control/terminal/exec"] = true,
            ["/control/terminal/ws"] = true,
        };
        var dutyGrants = EndpointAcl.MergeEffective("duty", null, overrideMap);

        // 即使底层 EndpointAcl 字典里出现了 true，TerminalAccess 仍按 template == admin 硬拦
        Assert.True(EndpointAcl.IsAllowed(dutyGrants, TerminalAccess.ExecPath, wantWrite: true));
        Assert.False(TerminalAccess.IsAuthorized("duty", dutyGrants, TerminalAccess.ExecPath, out _, out string execCode));
        Assert.Equal("forbidden", execCode);

        Assert.False(TerminalAccess.IsAuthorized("duty", dutyGrants, TerminalAccess.WsPath, out _, out string wsCode));
        Assert.Equal("forbidden", wsCode);
    }

    [Fact]
    public void DutyWithAllControlTrueTemplate_StillRejected()
    {
        var tmpl = new Dictionary<string, object> { ["*"] = EndpointAcl.AllControlTrue };
        var dutyGrants = EndpointAcl.MergeEffective("duty", tmpl, null);

        Assert.False(TerminalAccess.IsAuthorized("duty", dutyGrants, TerminalAccess.ExecPath, out _, out string code));
        Assert.Equal("forbidden", code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("guest")]
    [InlineData("operator")]
    public void NonAdminTemplates_AlwaysRejectedEvenWithFullGrants(string? template)
    {
        var fullGrants = EndpointAcl.MergeEffective("admin", null, null);
        Assert.False(TerminalAccess.IsAuthorized(template, fullGrants, TerminalAccess.ExecPath, out _, out string code));
        Assert.Equal("forbidden", code);
    }

    [Fact]
    public void AdminWithExplicitDenyOverride_RespectsPerKeyRestriction()
    {
        var denyOverride = new Dictionary<string, object>
        {
            ["/control/terminal/"] = false,
        };
        var restrictedAdmin = EndpointAcl.MergeEffective("admin", null, denyOverride);

        Assert.False(TerminalAccess.IsAuthorized("admin", restrictedAdmin, TerminalAccess.ExecPath, out _, out string code));
        Assert.Equal("forbidden", code);
    }
}

public class TerminalRedactorTests
{
    [Theory]
    [InlineData("password=supersecret", "password=***")]
    [InlineData("passwd=my_pass_123", "passwd=***")]
    [InlineData("pwd=db_pass_99", "pwd=***")]
    [InlineData("MYSQL_PWD=rootpass mysql -u root", "MYSQL_PWD=*** mysql -u root")]
    [InlineData("token=tok_abcdef", "token=***")]
    [InlineData("secret=top_secret_val", "secret=***")]
    [InlineData("apikey=ak_12345", "apikey=***")]
    [InlineData("api_key=ak_67890", "api_key=***")]
    [InlineData("key=master_key_val", "key=***")]
    [InlineData("PASSWORD=\"quoted secret\" echo done", "PASSWORD=*** echo done")]
    [InlineData("curl \"https://127.0.0.1/api?token=abc123&page=2\"", "curl \"https://127.0.0.1/api?token=***&page=2\"")]
    public void KeyValuePatterns_AreRedacted(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
    }

    [Theory]
    [InlineData("app --password secret_val --verbose", "app --password *** --verbose")]
    [InlineData("app --password=secret_val --verbose", "app --password=*** --verbose")]
    [InlineData("app --password \"space secret\" --verbose", "app --password *** --verbose")]
    [InlineData("app --token my_tok_99 --env prod", "app --token *** --env prod")]
    [InlineData("app --token=my_tok_99 --env prod", "app --token=*** --env prod")]
    [InlineData("app --api-key k_secret --dry-run", "app --api-key *** --dry-run")]
    [InlineData("app --secret 'single quoted'", "app --secret ***")]
    public void LongCliOptionPatterns_AreRedacted(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
    }

    [Theory]
    [InlineData("mysql -u root -psupersecret mydb", "mysql -u root -p*** mydb")]
    [InlineData("mysql -u root -p supersecret mydb", "mysql -u root -p *** mydb")]
    [InlineData("mysql -h 127.0.0.1 -P 3306 -u root -pMyPass123 app_db", "mysql -h 127.0.0.1 -P 3306 -u root -p*** app_db")]
    [InlineData("-p standalone_pass", "-p ***")]
    [InlineData("-pattached_pass", "-p***")]
    public void MysqlDashPPatterns_AreRedacted_WhilePreservingUppercasePort(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
    }

    [Theory]
    [InlineData("curl -H \"Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.x.y\" https://example.com/status",
        "curl -H \"Authorization: Bearer ***\" https://example.com/status")]
    [InlineData("curl -H 'Authorization: Basic dXNlcjpwYXNz' https://example.com",
        "curl -H 'Authorization: Basic ***' https://example.com")]
    [InlineData("Authorization: raw_auth_secret", "Authorization: ***")]
    [InlineData("echo Bearer tok_xyz_987", "echo Bearer ***")]
    public void AuthorizationAndBearerPatterns_AreRedacted(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
    }

    [Fact]
    public void SldApiKeysAndJsonSecrets_AreRedacted()
    {
        string raw = "curl -H \"X-SLDataAPI-Key: sld_live_AbCdEfGh123456789\" -d '{\"password\":\"p1\",\"user\":\"bob\"}' && echo sld_duty_ZzYyXx987654";
        string redacted = TerminalRedactor.Redact(raw);

        Assert.DoesNotContain("sld_live_AbCdEfGh123456789", redacted);
        Assert.DoesNotContain("sld_duty_ZzYyXx987654", redacted);
        Assert.DoesNotContain("\"p1\"", redacted);
        Assert.Contains("sld_***", redacted);
        Assert.Contains("\"user\":\"bob\"", redacted);
    }

    [Fact]
    public void SanitizeKeyId_NeverAllowsRawSecretKey()
    {
        Assert.Equal("ops-admin", TerminalRedactor.SanitizeKeyId("ops-admin"));
        Assert.Equal("sld_***", TerminalRedactor.SanitizeKeyId("sld_live_SecretKeyShouldNeverAppear"));
        Assert.Equal("sld_***", TerminalRedactor.SanitizeKeyId("sld_duty_SecretDutyKey"));
    }

    [Theory]
    [InlineData("echo hello world && ls -la /var/log")]
    [InlineData("pwd")]
    [InlineData("pwd -P")]
    [InlineData("mkdir -p /tmp/build/output && rmdir -p /tmp/empty/sub")]
    [InlineData("git log --no-pager -n 5 --oneline")]
    [InlineData("curl https://example.com/app-prod/health --max-time 5")]
    [InlineData("monkey=banana donkey=kong port=8080 user=admin")]
    [InlineData("mysql -u root -p -e \"SHOW DATABASES\"")]
    public void OrdinaryCommands_HaveNoFalseLossOfText(string ordinaryCommand)
    {
        Assert.Equal(ordinaryCommand, TerminalRedactor.Redact(ordinaryCommand));
    }

    [Fact]
    public void InputLineBuffer_AggregatesSplitFrames_PreventingChunkSplitRedactionBypass()
    {
        var buffer = new TerminalInputLineBuffer();

        Assert.Empty(buffer.Append("mysql -u root -p"));
        var lines = buffer.Append("my_split_secret\r\necho ok\npartial_tail");

        Assert.Equal(2, lines.Count);
        Assert.Equal("mysql -u root -p***", TerminalRedactor.Redact(lines[0]));
        Assert.Equal("echo ok", TerminalRedactor.Redact(lines[1]));

        string? tail = buffer.FlushRemainder();
        Assert.Equal("partial_tail", tail);
        Assert.Null(buffer.FlushRemainder());
    }
}
