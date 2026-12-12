// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using SLDataAPI.Auth;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public sealed class PathPermissionHardenerTests : IDisposable
{
    private readonly string _tempRoot;

    public PathPermissionHardenerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sld_perm_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        PathPermissionHardener.ResetWarnThrottle();
        PathPermissionHardener.UtcNowProvider = () => DateTime.UtcNow;
    }

    public void Dispose()
    {
        PathPermissionHardener.ResetWarnThrottle();
        PathPermissionHardener.UtcNowProvider = () => DateTime.UtcNow;
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // 测试清理兜底
        }
    }

    // ────────────── 1. Windows SDDL 纯逻辑构造与 SID 校验 ──────────────

    [Fact]
    public void BuildWindowsDaclSddl_Directory_ProducesProtectedOiciFaSddlWithUserSid()
    {
        const string userSid = "S-1-5-21-100000000-200000000-300000000-1001";
        string? sddl = PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: true, currentUserSid: userSid);

        Assert.Equal(
            $"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;{userSid})",
            sddl);
        Assert.StartsWith("D:P", sddl!, StringComparison.Ordinal);
        Assert.Contains("(A;OICI;FA;;;SY)", sddl, StringComparison.Ordinal);
        Assert.Contains("(A;OICI;FA;;;BA)", sddl, StringComparison.Ordinal);
        Assert.Contains($"(A;OICI;FA;;;{userSid})", sddl, StringComparison.Ordinal);

        // 绝不包含 Everyone / Users / Authenticated Users
        Assert.DoesNotContain("WD", sddl, StringComparison.Ordinal);
        Assert.DoesNotContain("BU", sddl, StringComparison.Ordinal);
        Assert.DoesNotContain("AU", sddl, StringComparison.Ordinal);
        Assert.DoesNotContain("S-1-1-0", sddl, StringComparison.Ordinal);
        Assert.DoesNotContain("S-1-5-32-545", sddl, StringComparison.Ordinal);
        Assert.DoesNotContain("S-1-5-11", sddl, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWindowsDaclSddl_File_ProducesProtectedNoInheritanceFaSddlWithUserSid()
    {
        const string userSid = "S-1-5-21-12345-67890-11111-1005";
        string? sddl = PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: false, currentUserSid: userSid);

        Assert.Equal(
            $"D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;{userSid})",
            sddl);
        Assert.StartsWith("D:P", sddl!, StringComparison.Ordinal);
        Assert.DoesNotContain("OICI", sddl, StringComparison.Ordinal);
        Assert.Contains("(A;;FA;;;SY)", sddl, StringComparison.Ordinal);
        Assert.Contains("(A;;FA;;;BA)", sddl, StringComparison.Ordinal);
        Assert.Contains($"(A;;FA;;;{userSid})", sddl, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PathPermissionHardener.LocalSystemSid)]
    [InlineData(PathPermissionHardener.BuiltinAdministratorsSid)]
    public void BuildWindowsDaclSddl_DeduplicatesWhenRunningAsSystemOrAdministrators(string wellKnownSid)
    {
        string? dirSddl = PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: true, currentUserSid: wellKnownSid);
        string? fileSddl = PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: false, currentUserSid: wellKnownSid);

        Assert.Equal("D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)", dirSddl);
        Assert.Equal("D:P(A;;FA;;;SY)(A;;FA;;;BA)", fileSddl);
        Assert.DoesNotContain(wellKnownSid, dirSddl!, StringComparison.Ordinal);
        Assert.DoesNotContain(wellKnownSid, fileSddl!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("S-1-")]
    [InlineData("S-1-5")]
    [InlineData("S-1-5-")]
    [InlineData("S-1--5-18")]
    [InlineData("S-1-5--18")]
    [InlineData("S-2-5-21-1000-1001")]
    [InlineData("s-1-5-21-1000-1001")]
    [InlineData("SY")]
    [InlineData("BA")]
    [InlineData("WD")]
    [InlineData("S-1-5-21-1)(A;;FA;;;WD")]
    [InlineData("S-1-5-21-1)(A;OICI;FA;;;WD")]
    [InlineData("S-1-5-21-1000-1001;WD")]
    [InlineData("S-1-5-21-1000-1001 ")]
    [InlineData(" S-1-5-21-1000-1001")]
    [InlineData("S-1-5-21-1000\n1001")]
    [InlineData("S-1-5-21-1000\0")]
    [InlineData("S-1-5-21-１００１")]
    [InlineData("S-1-5-1-2-3-4-5-6-7-8-9-10-11-12-13-14-15-16")]
    public void BuildWindowsDaclSddl_InvalidOrInjectionSid_ReturnsNull(string? badSid)
    {
        Assert.False(PathPermissionHardener.IsValidWindowsSid(badSid));
        Assert.Null(PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: true, currentUserSid: badSid));
        Assert.Null(PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: false, currentUserSid: badSid));
    }

    [Fact]
    public void IsValidWindowsSid_HandlesLengthLimitAndLegitimateServiceOrEntraSids()
    {
        string overlongSid = "S-1-5-" + new string('1', 200);
        Assert.False(PathPermissionHardener.IsValidWindowsSid(overlongSid));
        Assert.Null(PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: true, currentUserSid: overlongSid));

        string[] validSids =
        {
            "S-1-5-19",
            "S-1-5-20",
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464",
            "S-1-12-1-100-200-300-400",
        };
        foreach (string sid in validSids)
        {
            Assert.True(PathPermissionHardener.IsValidWindowsSid(sid));
            Assert.Equal(
                $"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;{sid})",
                PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: true, currentUserSid: sid));
            Assert.Equal(
                $"D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;{sid})",
                PathPermissionHardener.BuildWindowsDaclSddl(isDirectory: false, currentUserSid: sid));
        }
    }

    // ────────────── 2. 路径安全守卫（Windows & Unix 语义） ──────────────

    private static PathSafetyContext CreateSimulatedWindowsContext(string userName = "Admin")
    {
        string userHome = $@"C:\Users\{userName}";
        string appData = $@"{userHome}\AppData\Roaming";
        string scpRoot = $@"{appData}\SCP Secret Laboratory";
        string labApi = $@"{scpRoot}\LabAPI";
        string gameDir = @"D:\SteamLibrary\steamapps\common\SCP Secret Laboratory Dedicated Server";

        return new PathSafetyContext(
            isWindowsSemantics: true,
            forbiddenExactOrAncestorDirs: new[]
            {
                userHome,
                appData,
                $@"{userHome}\AppData\Local",
                $@"{userHome}\AppData\Local\Temp",
                @"C:\ProgramData",
                @"C:\Program Files",
                @"C:\Program Files (x86)",
                scpRoot,
                labApi,
                $@"{labApi}\configs",
                $@"{labApi}\configs\global",
                $@"{labApi}\plugins",
                $@"{labApi}\plugins\global",
                $@"{labApi}\dependencies",
                $@"{scpRoot}\EXILED",
                gameDir,
            },
            forbiddenSystemSubtreeRoots: new[]
            {
                @"C:\Windows",
                @"C:\Windows\System32",
            });
    }

    private static PathSafetyContext CreateSimulatedUnixContext(string userName = "scp")
    {
        string userHome = $"/home/{userName}";
        string appData = $"{userHome}/.config";
        string scpRoot = $"{appData}/SCP Secret Laboratory";
        string labApi = $"{scpRoot}/LabAPI";
        string gameDir = "/srv/scpsl-dedicated";

        return new PathSafetyContext(
            isWindowsSemantics: false,
            forbiddenExactOrAncestorDirs: new[]
            {
                "/",
                "/tmp",
                "/var",
                "/var/tmp",
                "/home",
                "/root",
                "/opt",
                "/srv",
                userHome,
                appData,
                scpRoot,
                labApi,
                $"{labApi}/configs",
                $"{labApi}/configs/global",
                $"{labApi}/plugins",
                $"{labApi}/plugins/global",
                gameDir,
            },
            forbiddenSystemSubtreeRoots: new[]
            {
                "/etc",
                "/usr",
                "/bin",
                "/sbin",
                "/lib",
                "/lib64",
                "/proc",
                "/sys",
                "/dev",
                "/boot",
            });
    }

    [Theory]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\SLDataAPI", true)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\SLDataAPI\", true)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\SLDataAPI\VoiceRecords", true)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\SLDataAPI\Replays", true)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\7777\SLDataAPI", true)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\global\SLDataAPI", true)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\7777\SLDataAPI\danger-plugin-staging", true)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\7777\SLDataAPI\audit", true)]
    [InlineData(@"C:\", false)]
    [InlineData(@"D:\", false)]
    [InlineData(@"C:", false)]
    [InlineData(@"\\server\share", false)]
    [InlineData(@"C:\Users", false)]
    [InlineData(@"C:\Users\Admin", false)]
    [InlineData(@"C:\Users\Admin\AppData", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\plugins", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\plugins\global", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\global", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\7777", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\SLDataAPI\..", false)]
    [InlineData(@"C:\Users\Admin\AppData\Roaming\SCP Secret Laboratory\SLDataAPI2", false)]
    [InlineData(@"C:\Users\Admin\AppData\Local\Temp", false)]
    [InlineData(@"C:\Windows\SLDataAPI", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\SCP Secret Laboratory Dedicated Server", false)]
    [InlineData(@"D:\CustomRecordings\VoiceRecords", false)]
    [InlineData(@"SLDataAPI", false)]
    [InlineData(@"./SLDataAPI", false)]
    public void IsSafeDedicatedDirectory_WindowsPaths_AllowsOnlyDedicatedAndRefusesSharedOrSystem(
        string path, bool expected)
    {
        PathSafetyContext ctx = CreateSimulatedWindowsContext();
        Assert.Equal(expected, PathPermissionHardener.IsSafeDedicatedDirectory(path, ctx));
    }

    [Theory]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/SLDataAPI", true)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/SLDataAPI/VoiceRecords", true)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/SLDataAPI/Replays", true)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/configs/7777/SLDataAPI", true)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/configs/7777/SLDataAPI/danger-plugin-staging", true)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/configs/7777/SLDataAPI/audit", true)]
    [InlineData("/tmp/unit_run_1/SLDataAPI", true)]
    [InlineData("/", false)]
    [InlineData("/tmp", false)]
    [InlineData("/etc", false)]
    [InlineData("/etc/SLDataAPI", false)]
    [InlineData("/usr/SLDataAPI", false)]
    [InlineData("/home", false)]
    [InlineData("/home/scp", false)]
    [InlineData("/home/scp/.config", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/plugins", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/plugins/global", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/configs", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/configs/global", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/LabAPI/configs/7777", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/SLDataAPI/..", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/SLDataAPI2", false)]
    [InlineData("/home/scp/.config/SCP Secret Laboratory/VoiceRecords", false)]
    [InlineData("/srv/scpsl-dedicated", false)]
    [InlineData("/var/log/my-recordings", false)]
    [InlineData("SLDataAPI", false)]
    public void IsSafeDedicatedDirectory_UnixPaths_AllowsOnlyDedicatedAndRefusesSharedOrSystem(
        string path, bool expected)
    {
        PathSafetyContext ctx = CreateSimulatedUnixContext();
        Assert.Equal(expected, PathPermissionHardener.IsSafeDedicatedDirectory(path, ctx));
    }

    [Fact]
    public void IsSafeDedicatedDirectory_UsernameLiterallyNamedSLDataAPI_DoesNotAllowUnrelatedHomeSubdirs()
    {
        PathSafetyContext winCtx = CreateSimulatedWindowsContext(userName: "SLDataAPI");
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory(@"C:\Users\SLDataAPI", winCtx));
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory(@"C:\Users\SLDataAPI\OtherApp", winCtx));
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory(@"C:\Users\SLDataAPI\AppData\Roaming\SCP Secret Laboratory", winCtx));
        Assert.True(PathPermissionHardener.IsSafeDedicatedDirectory(@"C:\Users\SLDataAPI\AppData\Roaming\SCP Secret Laboratory\SLDataAPI", winCtx));
        Assert.True(PathPermissionHardener.IsSafeDedicatedDirectory(@"C:\Users\SLDataAPI\AppData\Roaming\SCP Secret Laboratory\SLDataAPI\VoiceRecords", winCtx));

        PathSafetyContext unixCtx = CreateSimulatedUnixContext(userName: "SLDataAPI");
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory("/home/SLDataAPI", unixCtx));
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory("/home/SLDataAPI/other_app", unixCtx));
        Assert.True(PathPermissionHardener.IsSafeDedicatedDirectory("/home/SLDataAPI/.config/SCP Secret Laboratory/SLDataAPI", unixCtx));
    }

    [Theory]
    [InlineData("apikey.config", true)]
    [InlineData("apikey.config.tmp", true)]
    [InlineData("apikey.config.bak", true)]
    [InlineData("apikey_once_root.txt", true)]
    [InlineData("apikey_once_bot_1.txt.tmp", true)]
    [InlineData("ip-bans.json", true)]
    [InlineData("ip-bans.json.tmp", true)]
    [InlineData("ip-bans.json.bak", true)]
    [InlineData("sld_tls.pfx", true)]
    [InlineData("sld_tls.pwd", true)]
    [InlineData("sld_tls.pfx.tmp", true)]
    [InlineData("sld_tls.pwd.tmp", true)]
    [InlineData("sld_tls.pfx.bad-20261212-120000", true)]
    [InlineData("control_log.json", true)]
    [InlineData("control_log.json.tmp", true)]
    [InlineData("control_log_2026.json", true)]
    [InlineData("terminal-audit.log", true)]
    [InlineData("terminal-audit.log.tmp", true)]
    [InlineData("terminal-audit-2026.jsonl", true)]
    [InlineData("danger-audit.log", true)]
    [InlineData("danger-audit.log.tmp", true)]
    [InlineData("danger-audit-2026.jsonl", true)]
    [InlineData("danger-upload-index.json", true)]
    [InlineData("danger-upload-index.json.tmp", true)]
    [InlineData("config.yml", false)]
    [InlineData("server.log", false)]
    [InlineData("reports.json", false)]
    [InlineData("SLDataAPI.dll", false)]
    [InlineData("README.md", false)]
    [InlineData("notes.txt", false)]
    [InlineData("passwd", false)]
    [InlineData("control_logger.cs", false)]
    [InlineData("apikey.config2", false)]
    [InlineData("ip-bans.json2", false)]
    [InlineData("apikey_once_", false)]
    [InlineData("sld_tls.", false)]
    public void IsSensitiveFileName_MatchesOnlyExpectedSLDataAPISensitiveFiles(string name, bool expected)
    {
        Assert.Equal(expected, PathPermissionHardener.IsSensitiveFileName(name));
    }

    [Fact]
    public void IsSafeSensitiveFile_RefusesSystemSubtreesAndRootLevelFiles_AllowsMisconfiguredAuditFileOutsideDedicatedDir()
    {
        PathSafetyContext unixCtx = CreateSimulatedUnixContext();
        Assert.False(PathPermissionHardener.IsSafeSensitiveFile("/etc/apikey.config", unixCtx));
        Assert.False(PathPermissionHardener.IsSafeSensitiveFile("/usr/local/danger-audit.log", unixCtx));
        Assert.False(PathPermissionHardener.IsSafeSensitiveFile("/apikey.config", unixCtx));
        Assert.False(PathPermissionHardener.IsSafeSensitiveFile("/home/scp/.config/config.yml", unixCtx));
        // 误配到共享目录（如 %AppData% 或游戏目录）的审计日志：文件本身允许收紧，但其父目录绝不收紧
        Assert.True(PathPermissionHardener.IsSafeSensitiveFile("/home/scp/.config/danger-audit.log", unixCtx));
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory("/home/scp/.config", unixCtx));
        Assert.True(PathPermissionHardener.IsSafeSensitiveFile("/srv/scpsl-dedicated/terminal-audit.log", unixCtx));
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory("/srv/scpsl-dedicated", unixCtx));

        PathSafetyContext winCtx = CreateSimulatedWindowsContext();
        Assert.False(PathPermissionHardener.IsSafeSensitiveFile(@"C:\Windows\danger-audit.log", winCtx));
        Assert.False(PathPermissionHardener.IsSafeSensitiveFile(@"C:\apikey.config", winCtx));
        Assert.True(PathPermissionHardener.IsSafeSensitiveFile(@"C:\Users\Admin\AppData\Roaming\danger-audit.log", winCtx));
        Assert.False(PathPermissionHardener.IsSafeDedicatedDirectory(@"C:\Users\Admin\AppData\Roaming", winCtx));
    }

    // ────────────── 3. Linux 真实文件系统权限收紧与回退安全 ──────────────

    [Fact]
    public void HardenDirectory_AndSensitiveFiles_Set0700And0600OnLinux_IncludingUtf8Paths()
    {
        if (OperatingSystem.IsWindows())
            return;

        string slDir = Path.Combine(_tempRoot, "配置", "SLDataAPI");
        string voiceDir = Path.Combine(slDir, "VoiceRecords");
        string replayDir = Path.Combine(slDir, "Replays");
        string auditDir = Path.Combine(slDir, "audit");
        Directory.CreateDirectory(voiceDir);
        Directory.CreateDirectory(replayDir);
        Directory.CreateDirectory(auditDir);

        UnixFileMode looseDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        UnixFileMode looseFile = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                 UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        UnixFileMode expectedDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode expectedFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        File.SetUnixFileMode(slDir, looseDir);
        File.SetUnixFileMode(voiceDir, looseDir);
        File.SetUnixFileMode(replayDir, looseDir);
        File.SetUnixFileMode(auditDir, looseDir);

        string[] sensitiveFiles =
        {
            Path.Combine(slDir, "apikey.config"),
            Path.Combine(slDir, "apikey_once_root.txt"),
            Path.Combine(slDir, "ip-bans.json"),
            Path.Combine(slDir, "sld_tls.pfx"),
            Path.Combine(slDir, "sld_tls.pwd"),
            Path.Combine(slDir, "control_log.json"),
            Path.Combine(auditDir, "terminal-audit.log"),
            Path.Combine(auditDir, "danger-audit.log"),
            Path.Combine(slDir, "danger-upload-index.json"),
        };
        foreach (string f in sensitiveFiles)
        {
            File.WriteAllText(f, "secret");
            File.SetUnixFileMode(f, looseFile);
        }

        string nonSensitive = Path.Combine(slDir, "notes.txt");
        File.WriteAllText(nonSensitive, "hello");
        File.SetUnixFileMode(nonSensitive, looseFile);

        var warnings = new List<string>();
        Assert.Equal(PathHardenStatus.Hardened, PathPermissionHardener.HardenDirectory(slDir, warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.Hardened, PathPermissionHardener.HardenDirectory(voiceDir, warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.Hardened, PathPermissionHardener.HardenDirectory(replayDir, warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.Hardened, PathPermissionHardener.HardenDirectory(auditDir, warnLog: warnings.Add).Status);

        Assert.Equal(expectedDir, File.GetUnixFileMode(slDir));
        Assert.Equal(expectedDir, File.GetUnixFileMode(voiceDir));
        Assert.Equal(expectedDir, File.GetUnixFileMode(replayDir));
        Assert.Equal(expectedDir, File.GetUnixFileMode(auditDir));

        foreach (string f in sensitiveFiles)
        {
            PathHardenResult res = PathPermissionHardener.HardenSensitiveFile(f, warnLog: warnings.Add);
            Assert.Equal(PathHardenStatus.Hardened, res.Status);
            Assert.Equal(expectedFile, File.GetUnixFileMode(f));
        }

        // 非敏感文件必须被安全守卫拒绝且权限保持不变
        PathHardenResult nonSensitiveRes = PathPermissionHardener.HardenSensitiveFile(nonSensitive, warnLog: warnings.Add);
        Assert.Equal(PathHardenStatus.SkippedNotSensitiveFile, nonSensitiveRes.Status);
        Assert.Equal(looseFile, File.GetUnixFileMode(nonSensitive));
        Assert.Empty(warnings);
    }

    [Fact]
    public void HardenAll_MisconfiguredAuditInSharedDir_HardensFileOnlyAndLeavesSharedParentUntouched()
    {
        if (OperatingSystem.IsWindows())
            return;

        string sharedDir = Path.Combine(_tempRoot, "SCP Secret Laboratory");
        string slDir = Path.Combine(sharedDir, "SLDataAPI");
        Directory.CreateDirectory(slDir);

        UnixFileMode looseDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        UnixFileMode looseFile = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                 UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        UnixFileMode expectedDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode expectedFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        File.SetUnixFileMode(sharedDir, looseDir);
        File.SetUnixFileMode(slDir, looseDir);

        string misconfiguredAudit = Path.Combine(sharedDir, "danger-audit.log");
        string sharedOtherFile = Path.Combine(sharedDir, "server.log");
        string leftoverOnce = Path.Combine(slDir, "apikey_once_leftover.txt");
        string leftoverBadCert = Path.Combine(slDir, "sld_tls.pfx.bad-20261212-000000");

        foreach (string f in new[] { misconfiguredAudit, sharedOtherFile, leftoverOnce, leftoverBadCert })
        {
            File.WriteAllText(f, "data");
            File.SetUnixFileMode(f, looseFile);
        }

        PathHardenBatchSummary summary = PathPermissionHardener.HardenAll(
            directories: new[] { sharedDir, slDir },
            sensitiveFiles: new[] { misconfiguredAudit, sharedOtherFile },
            scanDedicatedDirectoriesForSensitiveFiles: true);

        Assert.Equal(1, summary.DirectoriesHardened);
        Assert.Equal(1, summary.DirectoriesSkipped);
        Assert.Equal(0, summary.DirectoriesFailed);
        Assert.Equal(3, summary.FilesHardened); // misconfiguredAudit + leftoverOnce + leftoverBadCert

        // 共享父目录与普通文件未被修改；SLDataAPI 目录与敏感文件已收紧
        Assert.Equal(looseDir, File.GetUnixFileMode(sharedDir));
        Assert.Equal(looseFile, File.GetUnixFileMode(sharedOtherFile));
        Assert.Equal(expectedDir, File.GetUnixFileMode(slDir));
        Assert.Equal(expectedFile, File.GetUnixFileMode(misconfiguredAudit));
        Assert.Equal(expectedFile, File.GetUnixFileMode(leftoverOnce));
        Assert.Equal(expectedFile, File.GetUnixFileMode(leftoverBadCert));
    }

    [Fact]
    public void IpBanPolicy_WriteAndAtomicReplace_KeepsIpBansJsonAt0600AndDedicatedDirAt0700()
    {
        if (OperatingSystem.IsWindows())
            return;

        string slDir = Path.Combine(_tempRoot, "SLDataAPI");
        Directory.CreateDirectory(slDir);
        UnixFileMode looseDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(slDir, looseDir);

        string banFile = Path.Combine(slDir, IpBanPolicy.DefaultFileName);
        var now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var policy = new IpBanPolicy(banFile, () => now);

        UnixFileMode expectedDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode expectedFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        // 第一次封禁：创建 ip-bans.json
        policy.RecordAuthRejection("203.0.113.10", configuredThreshold: 1, out bool banned1);
        Assert.True(banned1);
        Assert.True(File.Exists(banFile));
        Assert.Equal(expectedDir, File.GetUnixFileMode(slDir));
        Assert.Equal(expectedFile, File.GetUnixFileMode(banFile));

        // 外部放宽权限后，再次触发原子替换写入（File.Replace），应重新收紧为 0600
        File.SetUnixFileMode(banFile, expectedFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        policy.RecordAuthRejection("203.0.113.11", configuredThreshold: 1, out bool banned2);
        Assert.True(banned2);
        Assert.Equal(expectedFile, File.GetUnixFileMode(banFile));

        // 解封重写后仍保持 0600
        Assert.True(policy.Unban("203.0.113.10", out _));
        Assert.Equal(expectedFile, File.GetUnixFileMode(banFile));
    }

    [Fact]
    public void ApiKeyCreateDelivery_InDedicatedDir_HardensBothDirAndOnceFile()
    {
        if (OperatingSystem.IsWindows())
            return;

        string slDir = Path.Combine(_tempRoot, "SLDataAPI");
        Directory.CreateDirectory(slDir);
        UnixFileMode looseDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(slDir, looseDir);

        Assert.True(ApiKeyCreateDelivery.TryWriteOnceFile(slDir, "ops", "sld_live_secret_value_123", out string filePath, out string err));
        Assert.True(string.IsNullOrEmpty(err));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(slDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(filePath));
    }

    // ────────────── 4. 符号链接安全（绝不跟随） ──────────────

    [Fact]
    public void SymlinkSafety_RefusesSymlinkFileSymlinkDirAndFileUnderSymlinkDedicatedDir()
    {
        if (OperatingSystem.IsWindows())
            return;

        string outsideDir = Path.Combine(_tempRoot, "outside_victim");
        Directory.CreateDirectory(outsideDir);
        string victimFile = Path.Combine(outsideDir, "victim.txt");
        string victimApikey = Path.Combine(outsideDir, "apikey.config");
        File.WriteAllText(victimFile, "do-not-chmod");
        File.WriteAllText(victimApikey, "do-not-chmod-either");

        UnixFileMode looseDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        UnixFileMode looseFile = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                                 UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        File.SetUnixFileMode(outsideDir, looseDir);
        File.SetUnixFileMode(victimFile, looseFile);
        File.SetUnixFileMode(victimApikey, looseFile);

        // 场景 A：真实 SLDataAPI 目录内放一个指向外部文件的符号链接 apikey.config
        string realSlDir = Path.Combine(_tempRoot, "case_a", "SLDataAPI");
        Directory.CreateDirectory(realSlDir);
        string symlinkFile = Path.Combine(realSlDir, "apikey.config");
        File.CreateSymbolicLink(symlinkFile, victimFile);

        var warnings = new List<string>();
        PathHardenResult fileLinkRes = PathPermissionHardener.HardenSensitiveFile(symlinkFile, warnLog: warnings.Add);
        Assert.Equal(PathHardenStatus.SkippedSymlink, fileLinkRes.Status);
        Assert.Equal(looseFile, File.GetUnixFileMode(victimFile));

        // 场景 B：SLDataAPI 目录本身是指向外部目录的符号链接
        string caseBParent = Path.Combine(_tempRoot, "case_b");
        Directory.CreateDirectory(caseBParent);
        string symlinkSlDir = Path.Combine(caseBParent, "SLDataAPI");
        Directory.CreateSymbolicLink(symlinkSlDir, outsideDir);

        PathHardenResult dirLinkRes = PathPermissionHardener.HardenDirectory(symlinkSlDir, warnLog: warnings.Add);
        Assert.Equal(PathHardenStatus.SkippedSymlink, dirLinkRes.Status);
        Assert.Equal(looseDir, File.GetUnixFileMode(outsideDir));

        // 场景 C：经符号链接 SLDataAPI 目录访问其内部的真实文件 apikey.config，同样必须拒绝
        string throughLinkFile = Path.Combine(symlinkSlDir, "apikey.config");
        PathHardenResult throughLinkRes = PathPermissionHardener.HardenSensitiveFile(throughLinkFile, warnLog: warnings.Add);
        Assert.Equal(PathHardenStatus.SkippedSymlink, throughLinkRes.Status);
        Assert.Equal(looseFile, File.GetUnixFileMode(victimApikey));

        // 场景 D：悬空符号链接也应安全跳过不抛异常
        string danglingLink = Path.Combine(realSlDir, "apikey_once_dead.txt");
        File.CreateSymbolicLink(danglingLink, Path.Combine(_tempRoot, "does_not_exist_target"));
        PathHardenResult danglingRes = PathPermissionHardener.HardenSensitiveFile(danglingLink, warnLog: warnings.Add);
        Assert.Equal(PathHardenStatus.SkippedSymlink, danglingRes.Status);

        // 告警文本不得包含重复 [SLDataAPI] 前缀
        Assert.NotEmpty(warnings);
        foreach (string w in warnings)
            Assert.DoesNotContain("[SLDataAPI]", w);
    }

    // ────────────── 5. 不存在路径、异常容错与告警限频 ──────────────

    [Fact]
    public void NonExistentAndInvalidPaths_FailGracefullyWithoutThrowingOrWarning()
    {
        var warnings = new List<string>();

        Assert.Equal(PathHardenStatus.SkippedEmptyPath, PathPermissionHardener.HardenDirectory(null, warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.SkippedEmptyPath, PathPermissionHardener.HardenDirectory("   ", warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.SkippedEmptyPath, PathPermissionHardener.HardenSensitiveFile(null, warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.SkippedUnsafeDirectory, PathPermissionHardener.HardenDirectory("/tmp/bad\0path/SLDataAPI", warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.SkippedNotSensitiveFile, PathPermissionHardener.HardenSensitiveFile("/tmp/bad\0path/apikey.config", warnLog: warnings.Add).Status);

        string missingDir = Path.Combine(_tempRoot, "missing_parent", "SLDataAPI");
        string missingFile = Path.Combine(missingDir, "apikey.config");
        Assert.Equal(PathHardenStatus.SkippedNotFound, PathPermissionHardener.HardenDirectory(missingDir, warnLog: warnings.Add).Status);
        Assert.Equal(PathHardenStatus.SkippedNotFound, PathPermissionHardener.HardenSensitiveFile(missingFile, warnLog: warnings.Add).Status);

        // 不存在与守卫跳过属于预期无操作，不刷 WARN
        Assert.Empty(warnings);
    }

    [Fact]
    public void WarnLogger_IsThrottledPerPathAndSwallowsLoggerExceptions()
    {
        if (OperatingSystem.IsWindows())
            return;

        DateTime fakeNow = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        PathPermissionHardener.UtcNowProvider = () => fakeNow;

        string slDir = Path.Combine(_tempRoot, "throttle", "SLDataAPI");
        Directory.CreateDirectory(slDir);
        string symlinkFile = Path.Combine(slDir, "apikey.config");
        File.CreateSymbolicLink(symlinkFile, Path.Combine(_tempRoot, "nonexistent"));

        var warnings = new List<string>();
        for (int i = 0; i < 5; i++)
            Assert.Equal(PathHardenStatus.SkippedSymlink, PathPermissionHardener.HardenSensitiveFile(symlinkFile, warnLog: warnings.Add).Status);

        // 同一路径窗口内只输出 1 条 WARN
        Assert.Single(warnings);
        Assert.DoesNotContain("[SLDataAPI]", warnings[0]);

        // 超过 10 分钟限频窗口后再次输出
        fakeNow = fakeNow.AddMinutes(11);
        Assert.Equal(PathHardenStatus.SkippedSymlink, PathPermissionHardener.HardenSensitiveFile(symlinkFile, warnLog: warnings.Add).Status);
        Assert.Equal(2, warnings.Count);

        // 日志回调自身抛异常时绝不向外传播
        fakeNow = fakeNow.AddMinutes(11);
        PathHardenResult res = PathPermissionHardener.HardenSensitiveFile(
            symlinkFile,
            warnLog: _ => throw new InvalidOperationException("logger boom"));
        Assert.Equal(PathHardenStatus.SkippedSymlink, res.Status);
    }
}
