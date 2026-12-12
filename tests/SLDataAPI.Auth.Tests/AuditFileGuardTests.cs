// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public sealed class AuditFileGuardTests : IDisposable
{
    private readonly string _tempDir;

    public AuditFileGuardTests()
    {
        Localization.SetLanguage("zh-CN");
        AuditFileGuard.ClearRegisteredPaths();
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_audit_guard_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        AuditFileGuard.ClearRegisteredPaths();
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("control_log.json", true)]
    [InlineData("control_log.json.tmp", true)]
    [InlineData("control_log.json.bak", true)]
    [InlineData("control_log.json.1", true)]
    [InlineData("control_log_2026-12-05.json", true)]
    [InlineData("terminal-audit.log", true)]
    [InlineData("terminal-audit.log.tmp", true)]
    [InlineData("terminal-audit.log.bak", true)]
    [InlineData("terminal-audit.log.2", true)]
    [InlineData("terminal-audit-2026.jsonl", true)]
    [InlineData("danger-audit.log", true)]
    [InlineData("danger-audit.log.tmp", true)]
    [InlineData("danger-audit.log.bak", true)]
    [InlineData("danger-audit.log.1", true)]
    [InlineData("danger-audit-2026.jsonl", true)]
    [InlineData("danger-upload-index.json", true)]
    [InlineData("danger-upload-index.json.tmp", true)]
    [InlineData("danger-upload-index.json.bak", true)]
    [InlineData("apikey.config", true)]
    [InlineData("apikey.config.tmp", true)]
    [InlineData("apikey.config.bak", true)]
    [InlineData("apikey_once_root.txt", true)]
    [InlineData("apikey_once_bot_20261212.txt", true)]
    [InlineData("apikey_once_bot.txt.tmp", true)]
    [InlineData("ip-bans.json", true)]
    [InlineData("ip-bans.json.tmp", true)]
    [InlineData("ip-bans.json.bak", true)]
    [InlineData("sld_tls.pfx", true)]
    [InlineData("sld_tls.pwd", true)]
    [InlineData("sld_tls.pfx.tmp", true)]
    [InlineData("sld_tls.pwd.tmp", true)]
    [InlineData("config.yml", false)]
    [InlineData("server.log", false)]
    [InlineData("reports.json", false)]
    [InlineData("audit_notes.txt", false)]
    [InlineData("my_control.log", false)]
    public void MatchesAuditFileName_ProtectsAllAuditPatternsAndVariants(string name, bool expected)
    {
        Assert.Equal(expected, AuditFileGuard.MatchesAuditFileName(name, caseInsensitive: true));
        Assert.Equal(expected, AuditFileGuard.MatchesAuditFileName(name, caseInsensitive: false));
    }

    [Fact]
    public void MatchesAuditFileName_HonorsCaseInsensitiveFlagForWindows()
    {
        Assert.True(AuditFileGuard.MatchesAuditFileName("CONTROL_LOG.JSON", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("Terminal-Audit.Log.BAK", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("DANGER-AUDIT.LOG.TMP", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("DANGER-UPLOAD-INDEX.JSON", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("APIKEY.CONFIG", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("APIKEY_ONCE_ROOT.TXT", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("IP-BANS.JSON.TMP", caseInsensitive: true));
        Assert.True(AuditFileGuard.MatchesAuditFileName("SLD_TLS.PFX", caseInsensitive: true));

        Assert.False(AuditFileGuard.MatchesAuditFileName("CONTROL_LOG.JSON", caseInsensitive: false));
        Assert.False(AuditFileGuard.MatchesAuditFileName("Terminal-Audit.Log", caseInsensitive: false));
        Assert.False(AuditFileGuard.MatchesAuditFileName("DANGER-AUDIT.LOG", caseInsensitive: false));
        Assert.False(AuditFileGuard.MatchesAuditFileName("DANGER-UPLOAD-INDEX.JSON", caseInsensitive: false));
        Assert.False(AuditFileGuard.MatchesAuditFileName("APIKEY.CONFIG", caseInsensitive: false));
        Assert.False(AuditFileGuard.MatchesAuditFileName("APIKEY_ONCE_ROOT.TXT", caseInsensitive: false));
        Assert.False(AuditFileGuard.MatchesAuditFileName("IP-BANS.JSON", caseInsensitive: false));
    }

    [Fact]
    public void RegisteredCustomTerminalAndDangerAuditPaths_AreProtectedAlongWithVariants()
    {
        string customTerminal = Path.Combine(_tempDir, "ops-custom-term.jsonl");
        string customDanger = Path.Combine(_tempDir, "nested", "custom-dz.txt");
        string normalFile = Path.Combine(_tempDir, "server-output.log");

        AuditFileGuard.RegisterProtectedPath(customTerminal);
        AuditFileGuard.RegisterProtectedPath(customDanger);

        Assert.True(AuditFileGuard.IsProtected(customTerminal));
        Assert.True(AuditFileGuard.IsProtected(customTerminal + ".tmp"));
        Assert.True(AuditFileGuard.IsProtected(customTerminal + ".bak"));
        Assert.True(AuditFileGuard.IsProtected(customTerminal + ".1"));

        Assert.True(AuditFileGuard.IsProtected(customDanger));
        Assert.True(AuditFileGuard.IsProtected(customDanger + ".tmp"));

        Assert.False(AuditFileGuard.IsProtected(normalFile));
        Assert.False(AuditFileGuard.IsProtected(Path.Combine(_tempDir, "ops-custom-term-other.jsonl")));

        // Windows 大小写不敏感匹配自定义路径
        Assert.True(AuditFileGuard.IsProtected(customTerminal.ToUpperInvariant(), caseInsensitive: true));
    }

    [Fact]
    public void FileSandbox_Resolve_BlocksDefaultAndCustomAuditFiles_WithProtectedAuditFileException()
    {
        string root = Path.Combine(_tempDir, "fileroot");
        Directory.CreateDirectory(root);

        string dangerAudit = Path.Combine(root, "danger-audit.log");
        string controlAudit = Path.Combine(root, "control_log.json");
        string terminalAudit = Path.Combine(root, "terminal-audit.log");
        string customTerminalAudit = Path.Combine(root, "my_term_history.log");
        string allowedConfig = Path.Combine(root, "game.yml");

        File.WriteAllText(dangerAudit, "secret-danger-content");
        File.WriteAllText(controlAudit, "secret-control-content");
        File.WriteAllText(terminalAudit, "secret-terminal-content");
        File.WriteAllText(customTerminalAudit, "secret-custom-terminal-content");
        File.WriteAllText(allowedConfig, "ok: true");

        AuditFileGuard.RegisterProtectedPath(customTerminalAudit);

        // 普通文件放行
        Assert.Equal(Path.GetFullPath(allowedConfig), FileSandbox.Resolve(root, "game.yml"));

        // 所有默认与自定义审计文件（含不存在的 .bak/.tmp 写目标）均抛出 ProtectedAuditFileException，且消息不泄露文件内容或路径
        string[] blockedRelPaths =
        {
            "danger-audit.log",
            "danger-audit.log.tmp",
            "danger-audit.log.bak",
            "danger-upload-index.json",
            "danger-upload-index.json.tmp",
            "control_log.json",
            "terminal-audit.log",
            "my_term_history.log",
            "my_term_history.log.bak",
        };

        foreach (string lang in new[] { "zh-CN", "en" })
        {
            Localization.SetLanguage(lang);
            foreach (string rel in blockedRelPaths)
            {
                var ex = Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(root, rel));
                Assert.DoesNotContain("secret-", ex.Message);
                Assert.DoesNotContain(rel, ex.Message);
                Assert.Equal(Localization.CodeForbidden, Localization.ErrorCodeFor(403, ex.Message));
            }
        }
    }

    [Fact]
    public void FilterAllowedPaths_OmitsProtectedAndCustomAuditFiles_ForListings()
    {
        string customTerm = Path.Combine(_tempDir, "custom_term.log");
        string customDanger = Path.Combine(_tempDir, "custom_danger.log");
        AuditFileGuard.RegisterProtectedPaths(new[] { customTerm, customDanger });

        string[] candidates =
        {
            Path.Combine(_tempDir, "server.log"),
            Path.Combine(_tempDir, "control_log.json"),
            Path.Combine(_tempDir, "terminal-audit.log"),
            Path.Combine(_tempDir, "danger-audit.log"),
            Path.Combine(_tempDir, "danger-audit.log.tmp"),
            Path.Combine(_tempDir, "danger-upload-index.json"),
            customTerm,
            customDanger,
            Path.Combine(_tempDir, "round.txt"),
        };

        string[] allowed = AuditFileGuard.FilterAllowedPaths(candidates).ToArray();
        Assert.Equal(2, allowed.Length);
        Assert.Contains(Path.Combine(_tempDir, "server.log"), allowed);
        Assert.Contains(Path.Combine(_tempDir, "round.txt"), allowed);
    }

    [Theory]
    [InlineData("CONTRO~1.JSO", true, true)]
    [InlineData("TERMIN~2.LOG", true, true)]
    [InlineData("DANGER~1.LOG", true, true)]
    [InlineData("notes~1.txt", true, true)]
    [InlineData("CONTRO~1.JSO", false, false)]
    [InlineData("readme.txt", true, false)]
    public void WindowsShortNames_AreProtectedOnlyUnderWindowsSemantics(string name, bool windowsSemantics, bool expected)
    {
        string path = Path.Combine(Path.GetTempPath(), "sld_short", name);
        Assert.Equal(expected, AuditFileGuard.IsProtected(path, caseInsensitive: windowsSemantics));
    }

    [Fact]
    public void FileSandbox_Resolve_BlocksRecordingPatternsAndProtectedDirectory_AllowsSiblingPrefix()
    {
        string root = Path.Combine(_tempDir, "sandbox_rec");
        string voiceDir = Path.Combine(root, "VoiceRecords");
        string siblingDir = Path.Combine(root, "VoiceRecords2");
        Directory.CreateDirectory(voiceDir);
        Directory.CreateDirectory(siblingDir);

        string insideVoice = Path.Combine(voiceDir, "notes.txt");
        string siblingFile = Path.Combine(siblingDir, "notes.txt");
        string voiceSidecar = Path.Combine(root, "voice_round_1_20261205_120000.speakers.json");
        string replayFile = Path.Combine(root, "replay_round_1_20261205_120000.json");
        File.WriteAllText(insideVoice, "sensitive");
        File.WriteAllText(siblingFile, "public");
        File.WriteAllText(voiceSidecar, "{}");
        File.WriteAllText(replayFile, "{}");

        AuditFileGuard.RegisterProtectedDirectory(voiceDir);

        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(root, "VoiceRecords"));
        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(root, "VoiceRecords/notes.txt"));
        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(root, "voice_round_1_20261205_120000.speakers.json"));
        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(root, "replay_round_1_20261205_120000.json"));

        // Sibling prefix directory is NOT blocked
        Assert.Equal(Path.GetFullPath(siblingFile), FileSandbox.Resolve(root, "VoiceRecords2/notes.txt"));
    }

    [Fact]
    public void SelfFileProtection_BlocksApikeyIpBansSelfDllCustomTlsAndProtectedDataDir()
    {
        string root = Path.Combine(_tempDir, "sandbox_self");
        string pluginsDir = Path.Combine(root, "plugins");
        string customTlsDir = Path.Combine(root, "external_tls");
        string dataDir = Path.Combine(root, "SLDataAPI");
        string siblingDataDir = Path.Combine(root, "SLDataAPI2");

        Directory.CreateDirectory(pluginsDir);
        Directory.CreateDirectory(customTlsDir);
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(siblingDataDir);

        string selfDll = Path.Combine(pluginsDir, "SLDataAPI.dll");
        string otherDll = Path.Combine(pluginsDir, "OtherPlugin.yml");
        string customCert = Path.Combine(customTlsDir, "server.crt");
        string customKey = Path.Combine(customTlsDir, "server.key");
        string customTlsNote = Path.Combine(customTlsDir, "readme.txt");
        string insideDataConfig = Path.Combine(dataDir, "config.yml");
        string insideDataReports = Path.Combine(dataDir, "reports.json");
        string siblingConfig = Path.Combine(siblingDataDir, "config.yml");
        string looseApikey = Path.Combine(root, "apikey.config");
        string looseOnce = Path.Combine(root, "apikey_once_root.txt");
        string looseIpBans = Path.Combine(root, "ip-bans.json");
        string looseIpBansTmp = Path.Combine(root, "ip-bans.json.tmp");

        foreach (string f in new[]
        {
            selfDll, otherDll, customCert, customKey, customTlsNote,
            insideDataConfig, insideDataReports, siblingConfig,
            looseApikey, looseOnce, looseIpBans, looseIpBansTmp,
        })
            File.WriteAllText(f, "data");

        AuditFileGuard.ReplaceRegistrations(
            paths: new[] { selfDll, customCert, customKey, looseIpBans },
            directories: new[] { dataDir });

        // 所有受保护文件与目录均被 FileSandbox 拒绝（抛出 ProtectedAuditFileException -> 403 forbidden）
        string[] blockedRelPaths =
        {
            "apikey.config",
            "apikey.config.tmp",
            "apikey_once_root.txt",
            "apikey_once_admin.txt.tmp",
            "ip-bans.json",
            "ip-bans.json.tmp",
            "plugins/SLDataAPI.dll",
            "plugins/SLDataAPI.dll.tmp",
            "plugins/SLDataAPI.dll.bak",
            "external_tls/server.crt",
            "external_tls/server.crt.tmp",
            "external_tls/server.key",
            "external_tls/server.key.bak",
            "SLDataAPI",
            "SLDataAPI/config.yml",
            "SLDataAPI/reports.json",
        };

        foreach (string rel in blockedRelPaths)
            Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(root, rel));

        // 列表过滤同样隐藏所有受保护文件与目录
        string[] allEntries =
        {
            selfDll, otherDll, customCert, customKey, customTlsNote,
            dataDir, insideDataConfig, siblingDataDir, siblingConfig,
            looseApikey, looseOnce, looseIpBans, looseIpBansTmp,
        };
        string[] visible = AuditFileGuard.FilterAllowedPaths(allEntries).ToArray();
        Assert.Equal(4, visible.Length);
        Assert.Contains(otherDll, visible);
        Assert.Contains(customTlsNote, visible);
        Assert.Contains(siblingDataDir, visible);
        Assert.Contains(siblingConfig, visible);

        // 非受保护同前缀目录与普通文件正常放行
        Assert.Equal(Path.GetFullPath(otherDll), FileSandbox.Resolve(root, "plugins/OtherPlugin.yml"));
        Assert.Equal(Path.GetFullPath(customTlsNote), FileSandbox.Resolve(root, "external_tls/readme.txt"));
        Assert.Equal(Path.GetFullPath(siblingConfig), FileSandbox.Resolve(root, "SLDataAPI2/config.yml"));
    }

    [Fact]
    public void ReplaceRegistrations_AtomicallySwapsOldPathsAndDeduplicates()
    {
        string first = Path.Combine(_tempDir, "first.key");
        string second = Path.Combine(_tempDir, "second.key");
        string dirA = Path.Combine(_tempDir, "dirA");
        string dirB = Path.Combine(_tempDir, "dirB");

        AuditFileGuard.ReplaceRegistrations(new[] { first, first }, new[] { dirA, dirA });
        Assert.Single(AuditFileGuard.GetRegisteredPaths());
        Assert.Single(AuditFileGuard.GetRegisteredDirectories());
        Assert.True(AuditFileGuard.IsProtected(first));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(dirA, "a.yml")));

        AuditFileGuard.ReplaceRegistrations(new[] { second }, new[] { dirB });
        Assert.False(AuditFileGuard.IsProtected(first));
        Assert.False(AuditFileGuard.IsProtected(Path.Combine(dirA, "a.yml")));
        Assert.True(AuditFileGuard.IsProtected(second));
        Assert.True(AuditFileGuard.IsProtected(Path.Combine(dirB, "b.yml")));
    }

    [Theory]
    [InlineData("SLDATA~1/config.yml", true, true)]
    [InlineData("sub\\APIKEY~1.CON", true, true)]
    [InlineData("IP-BAN~1.JSO", true, true)]
    [InlineData("SLDATA~1/config.yml", false, false)]
    [InlineData("SLDataAPI2/config.yml", true, false)]
    [InlineData("normal/file.txt", true, false)]
    public void HasWindowsShortNameSegment_BlocksDirectoryAndFileShortNamesUnderWindowsSemantics(
        string relPath, bool windowsSemantics, bool expected)
    {
        Assert.Equal(expected, AuditFileGuard.HasWindowsShortNameSegment(relPath, caseInsensitive: windowsSemantics));
    }
}
