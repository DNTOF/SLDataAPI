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
    public void CatalogAndDutyDefaults_ContainNoTerminalOrDangerEntries()
    {
        Assert.False(EndpointAcl.DefaultCatalog.ContainsKey("/control/terminal/"));
        Assert.False(EndpointAcl.DefaultCatalog.ContainsKey("/control/danger/"));
        Assert.False(EndpointAcl.DefaultCatalog.ContainsKey("/control/danger/terminal/"));

        Assert.False(EndpointAcl.DutyDefaults.ContainsKey("/control/terminal/"));
        Assert.False(EndpointAcl.DutyDefaults.ContainsKey("/control/danger/"));
        Assert.False(EndpointAcl.DutyDefaults.ContainsKey("/control/danger/terminal/"));
    }

    [Theory]
    [InlineData("/control/danger/terminal/exec")]
    [InlineData("/control/danger/terminal/ws")]
    [InlineData("/control/danger/terminal")]
    [InlineData("/CONTROL/DANGER/TERMINAL/EXEC")]
    public void IsTerminalEndpoint_RecognizesDangerTerminalNamespace(string path)
    {
        Assert.True(TerminalAccess.IsTerminalEndpoint(path));
        Assert.True(EndpointAcl.IsWriteOperation(path.ToLowerInvariant(), "{}"));
    }

    [Theory]
    [InlineData("/control/terminal/exec")]
    [InlineData("/control/terminal/ws")]
    [InlineData("/control/terminal")]
    [InlineData("/control/console/command")]
    [InlineData("/control/files/read")]
    [InlineData("/get_sl_data")]
    [InlineData("/get_hitbox_stats")]
    [InlineData("")]
    public void IsTerminalEndpoint_RejectsLegacyAndOtherPaths(string path)
    {
        Assert.False(TerminalAccess.IsTerminalEndpoint(path));
    }

    [Fact]
    public void RootOverNativeTls_AllowsTerminalAccess()
    {
        var decision = TerminalAccess.EvaluateAccess(
            authenticated: true, dangerZoneEnabled: true, isNativeTls: true, template: "root");
        Assert.True(decision.Allowed);
        Assert.Equal(200, decision.Status);
        Assert.Empty(decision.Code);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("duty")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("operator")]
    public void NonRootTemplates_RefusedWithDangerZoneRootRequired(string? template)
    {
        Localization.SetLanguage("zh-CN");
        var zhDecision = TerminalAccess.EvaluateAccess(
            authenticated: true, dangerZoneEnabled: true, isNativeTls: true, template: template);
        Assert.False(zhDecision.Allowed);
        Assert.Equal(403, zhDecision.Status);
        Assert.Equal("danger_zone_root_required", zhDecision.Code);

        Localization.SetLanguage("en");
        var enDecision = TerminalAccess.EvaluateAccess(
            authenticated: true, dangerZoneEnabled: true, isNativeTls: true, template: template);
        Assert.False(enDecision.Allowed);
        Assert.Equal(403, enDecision.Status);
        Assert.Equal("danger_zone_root_required", enDecision.Code);
    }

    [Fact]
    public void RootWithoutNativeTls_RefusedWithDangerZoneTlsRequired()
    {
        var decision = TerminalAccess.EvaluateAccess(
            authenticated: true, dangerZoneEnabled: true, isNativeTls: false, template: "root");
        Assert.False(decision.Allowed);
        Assert.Equal(403, decision.Status);
        Assert.Equal("danger_zone_tls_required", decision.Code);
    }

    [Fact]
    public void DisabledDangerZone_RefusedWith404DangerZoneDisabled()
    {
        var decision = TerminalAccess.EvaluateAccess(
            authenticated: true, dangerZoneEnabled: false, isNativeTls: true, template: "root");
        Assert.False(decision.Allowed);
        Assert.Equal(404, decision.Status);
        Assert.Equal("danger_zone_disabled", decision.Code);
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
        string raw = "curl -H \"X-SLDataAPI-Key: sld_live_AbCdEfGh123456789\" -d '{\"password\":\"p1\",\"user\":\"bob\"}' && echo sld_duty_ZzYyXx987654 sld_root_SuperSecretRootKey";
        string redacted = TerminalRedactor.Redact(raw);

        Assert.DoesNotContain("sld_live_AbCdEfGh123456789", redacted);
        Assert.DoesNotContain("sld_duty_ZzYyXx987654", redacted);
        Assert.DoesNotContain("sld_root_SuperSecretRootKey", redacted);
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
        Assert.Equal("sld_***", TerminalRedactor.SanitizeKeyId("sld_root_SecretRootKey"));
    }

    [Theory]
    [InlineData("Connect-Service -Password s3cr3t -Verbose", "Connect-Service -Password *** -Verbose")]
    [InlineData("Connect-Service -password s3cr3t", "Connect-Service -password ***")]
    [InlineData("Connect-Service -PASSWORD:s3cr3t -Force", "Connect-Service -PASSWORD:*** -Force")]
    [InlineData("Connect-Service -Password:s3cr3t", "Connect-Service -Password:***")]
    [InlineData("Connect-Service -password:s3cr3t", "Connect-Service -password:***")]
    [InlineData("Connect-Service -Password \"space secret\" -Recurse", "Connect-Service -Password *** -Recurse")]
    [InlineData("Connect-Service -Password:'quoted colon secret'", "Connect-Service -Password:***")]
    [InlineData("Invoke-RestMethod -Token tok_abc123 -Method Post", "Invoke-RestMethod -Token *** -Method Post")]
    [InlineData("Invoke-RestMethod -token:tok_abc123", "Invoke-RestMethod -token:***")]
    [InlineData("Send-Req -ApiKey ak_998877", "Send-Req -ApiKey ***")]
    [InlineData("Send-Req -apikey:ak_998877", "Send-Req -apikey:***")]
    [InlineData("Set-Vault -Secret top_sec_1", "Set-Vault -Secret ***")]
    [InlineData("Set-Vault -SECRET:top_sec_1", "Set-Vault -SECRET:***")]
    [InlineData("Get-Data -AccessToken at_xyz_001", "Get-Data -AccessToken ***")]
    [InlineData("Get-Data -accesstoken:at_xyz_001", "Get-Data -accesstoken:***")]
    [InlineData("Invoke-Command -Credential domain\\admin_secret", "Invoke-Command -Credential ***")]
    [InlineData("Invoke-Command -credential:my_cred_obj", "Invoke-Command -credential:***")]
    public void PowerShellNamedParameterPatterns_AreRedacted_CaseInsensitive(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
    }

    [Theory]
    [InlineData("https://user:password\u0040host", "https://user:***\u0040host")]
    [InlineData("http://admin:s3cr3t\u0040127.0.0.1:8080/api/v1", "http://admin:***\u0040127.0.0.1:8080/api/v1")]
    [InlineData("postgresql://dbuser:pa:ss\u0040db.internal:5432/app", "postgresql://dbuser:***\u0040db.internal:5432/app")]
    [InlineData("redis://:redis_secret\u0040127.0.0.1:6379/0", "redis://:***\u0040127.0.0.1:6379/0")]
    [InlineData("git clone https://oauth2:ghp_tok123\u0040example.com/org/repo.git", "git clone https://oauth2:***\u0040example.com/org/repo.git")]
    public void UrlUserInfoPatterns_AreRedacted(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
    }

    [Theory]
    [InlineData("curl -u user:pass https://example.com", "curl -u user:*** https://example.com")]
    [InlineData("curl -u user:first:second:third https://example.com", "curl -u user:*** https://example.com")]
    [InlineData("curl --user user:pass https://example.com", "curl --user user:*** https://example.com")]
    [InlineData("curl --USER user:pass https://example.com", "curl --USER user:*** https://example.com")]
    [InlineData("curl --user=user:pass https://example.com", "curl --user=user:*** https://example.com")]
    [InlineData("curl -u \"alice:space:pass\" https://example.com", "curl -u \"alice:***\" https://example.com")]
    [InlineData("curl -u 'alice:single:pass' https://example.com", "curl -u 'alice:***' https://example.com")]
    [InlineData("curl --user=\"alice:eq_pass\" https://example.com", "curl --user=\"alice:***\" https://example.com")]
    [InlineData("curl -u :token_as_pass https://example.com", "curl -u :*** https://example.com")]
    public void CurlUserColonPatterns_MaskPartAfterFirstColon(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
    }

    [Theory]
    [InlineData("certutil /p:MyPfxSecret -importpfx cert.pfx", "certutil /p:*** -importpfx cert.pfx")]
    [InlineData("tool.exe /P:UpperSecret /quiet", "tool.exe /P:*** /quiet")]
    [InlineData("deploy.exe /password:DeploySecret99", "deploy.exe /password:***")]
    [InlineData("deploy.exe /Password:\"Quoted Secret\" /v", "deploy.exe /Password:*** /v")]
    [InlineData("deploy.exe /PASSWORD:'Single Secret'", "deploy.exe /PASSWORD:***")]
    public void WindowsSlashPasswordPatterns_AreRedacted_CaseInsensitive(string raw, string expected)
    {
        Assert.Equal(expected, TerminalRedactor.Redact(raw));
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
    [InlineData("mysql -h 127.0.0.1 -P 3306 -u root app_db")]
    [InlineData("Get-ChildItem -Path C:\\x -Recurse -Force")]
    [InlineData("Get-ChildItem -path C:\\x")]
    [InlineData("powershell -NoLogo -NoProfile -Command \"Get-Process\"")]
    [InlineData("Connect-Service -Password -Force")]
    [InlineData("Connect-Service -Token -NoProfile")]
    [InlineData("Connect-Service -Secret --help")]
    [InlineData("Connect-Service -Password:-Force")]
    [InlineData("Get-Credential -UserName admin")]
    [InlineData("Get-Secret -Name vault_item")]
    [InlineData("https://example.com:8443/health")]
    [InlineData("https://alice\u0040example.com/repo.git")]
    [InlineData("https://example.com:8443/users/bob\u0040example.org")]
    [InlineData("https://example.com:8443?email=bob\u0040example.org")]
    [InlineData("curl -u alice https://example.com")]
    [InlineData("curl --user alice https://example.com")]
    [InlineData("git push -u origin feature:main")]
    [InlineData("scanner -u https://example.com:8443/health")]
    [InlineData("cmd /c dir C:\\Users /p")]
    [InlineData("tool.exe /path:C:\\x /port:3306")]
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
