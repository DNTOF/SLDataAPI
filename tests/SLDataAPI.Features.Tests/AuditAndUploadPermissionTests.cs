// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class AuditAndUploadPermissionTests : IDisposable
{
    private readonly string _tempRoot;

    public AuditAndUploadPermissionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sld_writer_perm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        TerminalAuditLogger.Configure("");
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

    [Fact]
    public void TerminalAuditLogger_HardensFileAndDedicatedDir_DoesNotHardenSharedParent()
    {
        if (OperatingSystem.IsWindows())
            return;

        UnixFileMode looseDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        UnixFileMode expectedDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode expectedFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        // 场景 1：位于 SLDataAPI 专用子目录 -> 目录 0700 + 文件 0600
        string dedicatedAuditDir = Path.Combine(_tempRoot, "SLDataAPI", "audit");
        string dedicatedLog = Path.Combine(dedicatedAuditDir, "terminal-audit.log");
        TerminalAuditLogger.Configure(dedicatedLog);
        Assert.True(TerminalAuditLogger.TryWrite(new TerminalAuditEntry
        {
            Event = TerminalAuditLogger.EventExec,
            KeyId = "root",
            RemoteAddress = "127.0.0.1",
            Command = "echo hi",
            ExitCode = 0,
        }, out _));

        Assert.Equal(expectedDir, File.GetUnixFileMode(dedicatedAuditDir));
        Assert.Equal(expectedFile, File.GetUnixFileMode(dedicatedLog));

        // 外部放宽权限后再次追加，应重新收紧为 0600
        File.SetUnixFileMode(dedicatedLog, expectedFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.True(TerminalAuditLogger.TryWrite(new TerminalAuditEntry
        {
            Event = TerminalAuditLogger.EventExec,
            KeyId = "root",
            RemoteAddress = "127.0.0.1",
            Command = "echo again",
            ExitCode = 0,
        }, out _));
        Assert.Equal(expectedFile, File.GetUnixFileMode(dedicatedLog));

        // 场景 2：误配到共享目录 -> 仅收紧文件 0600，绝不改动共享父目录权限
        string sharedDir = Path.Combine(_tempRoot, "shared_logs");
        Directory.CreateDirectory(sharedDir);
        File.SetUnixFileMode(sharedDir, looseDir);
        string sharedLog = Path.Combine(sharedDir, "terminal-audit.log");
        Assert.True(TerminalAuditLogger.TryAppendToFile(sharedLog, new TerminalAuditEntry
        {
            Event = TerminalAuditLogger.EventExec,
            KeyId = "root",
            RemoteAddress = "127.0.0.1",
            Command = "whoami",
        }, out _));

        Assert.Equal(looseDir, File.GetUnixFileMode(sharedDir));
        Assert.Equal(expectedFile, File.GetUnixFileMode(sharedLog));
    }

    [Fact]
    public void DangerAuditStore_AppendProbeAndAtomicTrimReplace_Keep0600AndDedicatedDir0700()
    {
        if (OperatingSystem.IsWindows())
            return;

        UnixFileMode expectedDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode expectedFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        string slDir = Path.Combine(_tempRoot, "SLDataAPI");
        string logPath = Path.Combine(slDir, "danger-audit.log");
        var store = new DangerAuditStore(logPath, maxRecords: 5);
        store.Init();

        // 写入超过 maxRecords 10% 以上（>= 6 条触发 TrimToCapUnlocked 的 tmp + File.Replace 原子重写）
        for (int i = 0; i < 8; i++)
        {
            Assert.True(store.TryAppend(new DangerAuditEntry
            {
                KeyId = "root",
                Ip = "127.0.0.1",
                Endpoint = "/control/danger/status",
                Success = true,
                Status = 200,
                Message = "ok-" + i,
            }, out _));
        }

        Assert.Equal(expectedDir, File.GetUnixFileMode(slDir));
        Assert.Equal(expectedFile, File.GetUnixFileMode(logPath));

        // 外部放宽权限后经 TryProbeWritable，应重新收紧为 0600
        File.SetUnixFileMode(logPath, expectedFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.True(store.TryProbeWritable(out _));
        Assert.Equal(expectedFile, File.GetUnixFileMode(logPath));
    }

    [Fact]
    public void DangerUploadIndex_AtomicSaveAndReplace_Keeps0600AndDedicatedDir0700()
    {
        if (OperatingSystem.IsWindows())
            return;

        UnixFileMode expectedDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode expectedFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        string slDir = Path.Combine(_tempRoot, "SLDataAPI");
        string indexPath = Path.Combine(slDir, DangerUploadIndex.DefaultFileName);
        var index = new DangerUploadIndex(indexPath);

        string part1 = Path.Combine(_tempRoot, "file1.bin.sldpart");
        string part2 = Path.Combine(_tempRoot, "file2.bin.sldpart");
        Assert.True(index.Register(part1));
        Assert.Equal(expectedDir, File.GetUnixFileMode(slDir));
        Assert.Equal(expectedFile, File.GetUnixFileMode(indexPath));

        File.SetUnixFileMode(indexPath, expectedFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.True(index.Register(part2));
        Assert.Equal(expectedFile, File.GetUnixFileMode(indexPath));

        Assert.True(index.Unregister(part1));
        Assert.Equal(expectedFile, File.GetUnixFileMode(indexPath));
    }

    [Fact]
    public void PluginInspector_UploadChunk_HardensDedicatedStagingDirTo0700()
    {
        if (OperatingSystem.IsWindows())
            return;

        string configDir = Path.Combine(_tempRoot, "SLDataAPI");
        string stagingDir = PluginInspector.ResolveStagingDir(configDir);
        string payloadB64 = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 });

        PluginOperationResult res = PluginInspector.UploadChunk(
            stagingDir,
            uploadId: "upload_perm_0001",
            offset: 0,
            dataBase64: payloadB64,
            final: false,
            sha256: null,
            limits: DangerLimits.Default);

        Assert.True(res.Success);
        Assert.True(Directory.Exists(stagingDir));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(stagingDir));
    }
}
