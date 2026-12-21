// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// 第 6 轮专项安全审查回归测试：验证鉴权常量时间比对、管理命令绕过变体拦截、
/// 审计脱敏转义引号、文件沙箱保留设备名/尾随点空格与符号链接实路径审计守卫。
/// </summary>
public sealed class SecurityAuditRegressionTests : IDisposable
{
    private readonly string _tempDir;

    public SecurityAuditRegressionTests()
    {
        Localization.SetLanguage("zh-CN");
        AuditFileGuard.ClearRegisteredPaths();
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_sec_reg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        AuditFileGuard.ClearRegisteredPaths();
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("s\"l\"da apikey list")]
    [InlineData("s\"\"ldataapi apikey create-root")]
    [InlineData("foo;sldataapi apikey list")]
    [InlineData("sldataapi;echo ok")]
    [InlineData("cmd=slda")]
    [InlineData("foo|slda")]
    [InlineData("foo/sldataapi")]
    [InlineData("sldataapi\u00A0apikey list")]
    [InlineData("slda\u3000apikey list")]
    [InlineData("sl\u200Bdataapi apikey list")]
    [InlineData("\uFF53\uFF4C\uFF44\uFF41\uFF54\uFF41\uFF41\uFF50\uFF49 apikey list")]
    [InlineData("\uFF53\uFF4C\uFF44\uFF41 apikey create x admin")]
    public void RemoteCommandGuard_RejectsObfuscatedAndSeparatorBypassVariants(string cmd)
    {
        Assert.True(RemoteCommandGuard.IsManagementCommand(cmd));
    }

    [Theory]
    [InlineData("roundrestart")]
    [InlineData("broadcast 5 hello")]
    [InlineData("mysldataapi_tool status")]
    [InlineData("list_players")]
    public void RemoteCommandGuard_AllowsBenignCommandsWithoutFalsePositives(string cmd)
    {
        Assert.False(RemoteCommandGuard.IsManagementCommand(cmd));
    }

    [Fact]
    public void ControlAuth_SecureEquals_ComparesExactMatchAndRejectsVariants()
    {
        Assert.True(ControlAuth.SecureEquals("Abc123!@#", "Abc123!@#"));
        Assert.True(ControlAuth.SecureEquals("", ""));
        Assert.False(ControlAuth.SecureEquals("Abc123!@#", "abc123!@#"));
        Assert.False(ControlAuth.SecureEquals("Abc123!@#", "Abc123!@# "));
        Assert.False(ControlAuth.SecureEquals("Abc123!@#", new string('A', 4096)));
    }

    [Fact]
    public void ControlAuditView_RedactSecrets_HandlesEscapedQuotesAndExtraSecretFields()
    {
        string input = "{\"password\":\"abc\\\"def\",\"x-sldataapi-key\":\"sld_live_secret123\",\"access_token\":\"tok\\\"xyz\",\"secret\":\"topsecret\"}";
        string redacted = ControlAuditView.RedactSecrets(input);

        Assert.DoesNotContain("abc", redacted);
        Assert.DoesNotContain("def", redacted);
        Assert.DoesNotContain("secret123", redacted);
        Assert.DoesNotContain("valtok", redacted);
        Assert.DoesNotContain("xyz", redacted);
        Assert.DoesNotContain("topsecret", redacted);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("CON.txt")]
    [InlineData("NUL.yml")]
    [InlineData("sub/AUX.cfg")]
    [InlineData("COM1.json")]
    [InlineData("LPT9.ini")]
    [InlineData("config.yml.")]
    [InlineData("config.yml ")]
    [InlineData("sub./file.yml")]
    [InlineData("sub /file.yml")]
    public void FileSandbox_Resolve_RejectsReservedDeviceNamesAndTrailingDotOrSpace(string relPath)
    {
        string root = Path.Combine(_tempDir, "sandbox");
        Directory.CreateDirectory(root);
        Assert.Throws<ArgumentException>(() => FileSandbox.Resolve(root, relPath));
    }

    [Fact]
    public void AuditFileGuard_TrailingDotStickyPathsAndSymlinkRootAreProtected()
    {
        string realDir = Path.Combine(_tempDir, "real_cfg");
        Directory.CreateDirectory(realDir);
        string customAudit = Path.Combine(realDir, "custom-ops.jsonl");
        File.WriteAllText(customAudit, "{}");

        // 1. 末尾单点号绕过同样受保护
        AuditFileGuard.RegisterStickyAuditPath(customAudit);
        Assert.True(AuditFileGuard.IsProtected(customAudit + "."));

        // 2. ReplaceRegistrations 替换配置后，历史 Sticky 审计路径仍受保护
        AuditFileGuard.ReplaceRegistrations(new[] { Path.Combine(realDir, "new-ops.jsonl") }, Array.Empty<string>());
        Assert.True(AuditFileGuard.IsProtected(customAudit));

        // 3. 符号链接父根访问受保护目录内非前缀文件（如 config.yml）时，通过真实路径解析拦截
        if (!OperatingSystem.IsWindows())
        {
            string linkDir = Path.Combine(_tempDir, "link_cfg");
            Directory.CreateSymbolicLink(linkDir, realDir);
            string cfgFile = Path.Combine(realDir, "config.yml");
            File.WriteAllText(cfgFile, "verify_token: secret");

            AuditFileGuard.RegisterProtectedDirectory(realDir);
            string viaLink = Path.Combine(linkDir, "config.yml");
            Assert.True(AuditFileGuard.IsProtected(viaLink));
            Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(linkDir, "config.yml"));
        }
    }
}
