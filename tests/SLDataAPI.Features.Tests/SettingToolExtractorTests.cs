// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class SettingToolExtractorTests : IDisposable
{
    private const long ExpectedWindowsSize = 117760;
    private const string ExpectedWindowsSha256 = "8b3401461402e8fec89bf0aef5e5e53ebe33b7df677e5e22ac3ebfbe2d05138f";

    private const long ExpectedLinuxSize = 109200;
    private const string ExpectedLinuxSha256 = "990ac05b42aa43724825cb1f703a178bbca00a4a0df76f2d76f56260f345c789";

    private readonly string _tempRoot;

    public SettingToolExtractorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sld_setting_extract_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                if (OperatingSystem.IsLinux())
                {
                    try { File.SetUnixFileMode(_tempRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute); } catch { /* 清理兜底 */ }
                }

                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // 测试清理兜底
        }
    }

    [Fact]
    public void TryResolveTarget_WindowsAndLinux_ReturnExpectedNamesAndResources()
    {
        Assert.True(SettingToolExtractor.TryResolveTarget(SettingToolPlatform.Windows, out SettingToolTarget win));
        Assert.Equal(SettingToolPlatform.Windows, win.Platform);
        Assert.Equal("Setting.exe", win.FileName);
        Assert.Equal("SLDataAPI.Resources.Setting.exe.gz", win.ResourceName);
        Assert.False(win.RequiresExecutableBit);

        Assert.True(SettingToolExtractor.TryResolveTarget(SettingToolPlatform.Linux, out SettingToolTarget linux));
        Assert.Equal(SettingToolPlatform.Linux, linux.Platform);
        Assert.Equal("Setting", linux.FileName);
        Assert.Equal("SLDataAPI.Resources.Setting.gz", linux.ResourceName);
        Assert.True(linux.RequiresExecutableBit);

        Assert.False(SettingToolExtractor.TryResolveTarget(SettingToolPlatform.Unknown, out SettingToolTarget unknown));
        Assert.Equal(SettingToolPlatform.Unknown, unknown.Platform);
    }

    [Fact]
    public void EnsureExtracted_UnsupportedPlatform_SkipsSafelyWithoutWarningsOrFiles()
    {
        var warns = new List<string>();
        var debugs = new List<string>();

        SettingToolExtractResult result = SettingToolExtractor.EnsureExtracted(
            _tempRoot,
            warnLog: warns.Add,
            debugLog: debugs.Add,
            platformOverride: SettingToolPlatform.Unknown,
            resourceAssembly: typeof(SettingToolExtractorTests).Assembly);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolExtractStatus.SkippedUnsupportedPlatform, result.Status);
        Assert.Empty(warns);
        Assert.NotEmpty(debugs);
        Assert.Empty(Directory.GetFileSystemEntries(_tempRoot));
    }

    [Fact]
    public void EnsureExtracted_Windows_DecompressesValidPeBinaryWithExpectedSizeAndHash()
    {
        var warns = new List<string>();
        var infos = new List<string>();

        SettingToolExtractResult result = SettingToolExtractor.EnsureExtracted(
            _tempRoot,
            warnLog: warns.Add,
            infoLog: infos.Add,
            platformOverride: SettingToolPlatform.Windows,
            resourceAssembly: typeof(SettingToolExtractorTests).Assembly);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolExtractStatus.Extracted, result.Status);
        Assert.Empty(warns);
        Assert.Single(infos);
        Assert.Equal(ExpectedWindowsSize, result.BytesWritten);
        Assert.Equal(ExpectedWindowsSha256, result.Sha256);

        string targetPath = Path.Combine(_tempRoot, "Setting.exe");
        Assert.Equal(targetPath, result.TargetPath);
        Assert.True(File.Exists(targetPath));

        byte[] content = File.ReadAllBytes(targetPath);
        Assert.Equal(ExpectedWindowsSize, content.LongLength);
        Assert.Equal((byte)'M', content[0]);
        Assert.Equal((byte)'Z', content[1]);
        Assert.Equal(ExpectedWindowsSha256, SettingToolExtractor.ComputeFileSha256Hex(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public void EnsureExtracted_Linux_DecompressesValidElfBinaryWithExpectedSizeHashAndExecMode()
    {
        var warns = new List<string>();
        var infos = new List<string>();

        SettingToolExtractResult result = SettingToolExtractor.EnsureExtracted(
            _tempRoot,
            warnLog: warns.Add,
            infoLog: infos.Add,
            platformOverride: SettingToolPlatform.Linux,
            resourceAssembly: typeof(SettingToolExtractorTests).Assembly);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolExtractStatus.Extracted, result.Status);
        Assert.Empty(warns);
        Assert.Single(infos);
        Assert.Equal(ExpectedLinuxSize, result.BytesWritten);
        Assert.Equal(ExpectedLinuxSha256, result.Sha256);

        string targetPath = Path.Combine(_tempRoot, "Setting");
        Assert.Equal(targetPath, result.TargetPath);
        Assert.True(File.Exists(targetPath));

        byte[] content = File.ReadAllBytes(targetPath);
        Assert.Equal(ExpectedLinuxSize, content.LongLength);
        Assert.Equal(0x7F, content[0]);
        Assert.Equal((byte)'E', content[1]);
        Assert.Equal((byte)'L', content[2]);
        Assert.Equal((byte)'F', content[3]);
        Assert.Equal(ExpectedLinuxSha256, SettingToolExtractor.ComputeFileSha256Hex(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));

        if (OperatingSystem.IsLinux())
        {
            Assert.True(result.ExecutablePermissionApplied);
            UnixFileMode mode = File.GetUnixFileMode(targetPath);
            UnixFileMode expectedMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            Assert.Equal(expectedMode, mode);
            Assert.True((mode & UnixFileMode.UserExecute) != 0);
        }
    }

    [Fact]
    public void EnsureExtracted_WhenUpToDate_SkipsRewriteAndRestoresLinuxExecBit()
    {
        Assembly testAsm = typeof(SettingToolExtractorTests).Assembly;
        SettingToolExtractResult first = SettingToolExtractor.EnsureExtracted(
            _tempRoot,
            platformOverride: SettingToolPlatform.Linux,
            resourceAssembly: testAsm);
        Assert.Equal(SettingToolExtractStatus.Extracted, first.Status);

        string targetPath = first.TargetPath;
        DateTime sentinelUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(targetPath, sentinelUtc);

        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(
                targetPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        var warns = new List<string>();
        var debugs = new List<string>();
        SettingToolExtractResult second = SettingToolExtractor.EnsureExtracted(
            _tempRoot,
            warnLog: warns.Add,
            debugLog: debugs.Add,
            platformOverride: SettingToolPlatform.Linux,
            resourceAssembly: testAsm);

        Assert.True(second.Succeeded);
        Assert.Equal(SettingToolExtractStatus.SkippedUpToDate, second.Status);
        Assert.Equal(0, second.BytesWritten);
        Assert.Equal(ExpectedLinuxSha256, second.Sha256);
        Assert.Empty(warns);
        Assert.NotEmpty(debugs);
        Assert.Equal(sentinelUtc, File.GetLastWriteTimeUtc(targetPath));

        if (OperatingSystem.IsLinux())
        {
            Assert.True(second.ExecutablePermissionApplied);
            UnixFileMode expectedMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            Assert.Equal(expectedMode, File.GetUnixFileMode(targetPath));
        }
    }

    [Fact]
    public void EnsureExtracted_WhenOutdatedOrCorrupted_OverwritesWithUpdatedStatus()
    {
        Assembly testAsm = typeof(SettingToolExtractorTests).Assembly;
        string targetPath = Path.Combine(_tempRoot, "Setting.exe");
        File.WriteAllBytes(targetPath, new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04 });

        var warns = new List<string>();
        SettingToolExtractResult result = SettingToolExtractor.EnsureExtracted(
            _tempRoot,
            warnLog: warns.Add,
            platformOverride: SettingToolPlatform.Windows,
            resourceAssembly: testAsm);

        Assert.True(result.Succeeded);
        Assert.Equal(SettingToolExtractStatus.Updated, result.Status);
        Assert.Empty(warns);
        Assert.Equal(ExpectedWindowsSize, result.BytesWritten);
        Assert.Equal(ExpectedWindowsSha256, SettingToolExtractor.ComputeFileSha256Hex(targetPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public void EnsureExtracted_FailureCases_DoNotThrowAndEmitWarnings()
    {
        Assembly testAsm = typeof(SettingToolExtractorTests).Assembly;

        // 1. 空配置目录
        var emptyWarns = new List<string>();
        SettingToolExtractResult emptyRes = SettingToolExtractor.EnsureExtracted(
            "   ",
            warnLog: emptyWarns.Add,
            platformOverride: SettingToolPlatform.Linux,
            resourceAssembly: testAsm);
        Assert.False(emptyRes.Succeeded);
        Assert.Equal(SettingToolExtractStatus.Failed, emptyRes.Status);
        Assert.NotEmpty(emptyWarns);

        // 2. 配置目录路径已被普通文件占用
        string blockingFile = Path.Combine(_tempRoot, "not_a_dir");
        File.WriteAllText(blockingFile, "content");
        var fileDirWarns = new List<string>();
        SettingToolExtractResult fileDirRes = SettingToolExtractor.EnsureExtracted(
            blockingFile,
            warnLog: fileDirWarns.Add,
            platformOverride: SettingToolPlatform.Linux,
            resourceAssembly: testAsm);
        Assert.False(fileDirRes.Succeeded);
        Assert.Equal(SettingToolExtractStatus.Failed, fileDirRes.Status);
        Assert.NotEmpty(fileDirWarns);

        // 3. 目标文件路径已被同名目录占用
        string dirAsTargetRoot = Path.Combine(_tempRoot, "target_is_dir");
        Directory.CreateDirectory(Path.Combine(dirAsTargetRoot, "Setting"));
        var targetDirWarns = new List<string>();
        SettingToolExtractResult targetDirRes = SettingToolExtractor.EnsureExtracted(
            dirAsTargetRoot,
            warnLog: targetDirWarns.Add,
            platformOverride: SettingToolPlatform.Linux,
            resourceAssembly: testAsm);
        Assert.False(targetDirRes.Succeeded);
        Assert.Equal(SettingToolExtractStatus.Failed, targetDirRes.Status);
        Assert.NotEmpty(targetDirWarns);

        // 4. 程序集缺少内嵌资源
        string missingResRoot = Path.Combine(_tempRoot, "missing_res");
        var missingResWarns = new List<string>();
        SettingToolExtractResult missingRes = SettingToolExtractor.EnsureExtracted(
            missingResRoot,
            warnLog: missingResWarns.Add,
            platformOverride: SettingToolPlatform.Linux,
            resourceAssembly: typeof(object).Assembly);
        Assert.False(missingRes.Succeeded);
        Assert.Equal(SettingToolExtractStatus.Failed, missingRes.Status);
        Assert.NotEmpty(missingResWarns);

        // 5. Linux 只读目录不可写（非 root 时生效）
        if (OperatingSystem.IsLinux() && Environment.UserName != "root")
        {
            string readOnlyDir = Path.Combine(_tempRoot, "readonly_dir");
            Directory.CreateDirectory(readOnlyDir);
            File.SetUnixFileMode(
                readOnlyDir,
                UnixFileMode.UserRead | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            try
            {
                var roWarns = new List<string>();
                SettingToolExtractResult roRes = SettingToolExtractor.EnsureExtracted(
                    readOnlyDir,
                    warnLog: roWarns.Add,
                    platformOverride: SettingToolPlatform.Linux,
                    resourceAssembly: testAsm);
                Assert.False(roRes.Succeeded);
                Assert.Equal(SettingToolExtractStatus.Failed, roRes.Status);
                Assert.NotEmpty(roWarns);
            }
            finally
            {
                File.SetUnixFileMode(
                    readOnlyDir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
    }
}
