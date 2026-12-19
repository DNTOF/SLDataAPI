// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public sealed class DangerFileSandboxAdversarialTests : IDisposable
{
    private readonly string _base;
    private readonly string _root;
    private readonly string _outside;

    public DangerFileSandboxAdversarialTests()
    {
        Localization.SetLanguage("zh-CN");
        AuditFileGuard.ClearRegisteredPaths();
        _base = Path.Combine(Path.GetTempPath(), "sld_sbx_adv_" + Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_base, "root");
        _outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(Path.Combine(_root, "sub", "deep"));
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_root, "sub", "config.yml"), "ok: true");
        File.WriteAllText(Path.Combine(_outside, "secret.yml"), "secret: 1");
    }

    public void Dispose()
    {
        AuditFileGuard.ClearRegisteredPaths();
        Localization.SetLanguage("zh-CN");
        TryDeleteFile(Path.Combine(_root, "dangling.yml"));
        TryDeleteFile(Path.Combine(_root, "loop_a"));
        TryDeleteFile(Path.Combine(_root, "loop_b"));
        TryDeleteFile(Path.Combine(_root, "flink.yml"));
        TryDeleteDir(Path.Combine(_root, "dlink"));
        try { if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true); } catch { }
    }

    private static void TryDeleteFile(string p)
    {
        try { File.Delete(p); } catch { }
    }

    private static void TryDeleteDir(string p)
    {
        try { Directory.Delete(p); } catch { }
    }

    [Theory]
    [InlineData("../outside/secret.yml")]
    [InlineData("..\\outside\\secret.yml")]
    [InlineData("sub/../../outside/secret.yml")]
    [InlineData("sub\\..\\..\\outside\\secret.yml")]
    [InlineData("sub/deep/../../../outside/secret.yml")]
    [InlineData("/../outside/secret.yml")]
    [InlineData("sub/..//../../outside/secret.yml")]
    public void Resolve_DotDotAndMixedSeparatorTraversal_Rejected(string relPath)
    {
        Assert.Throws<ArgumentException>(() => FileSandbox.Resolve(_root, relPath));
    }

    [Theory]
    [InlineData("sub/config.yml\0.txt")]
    [InlineData("evil.exe\0.yml")]
    [InlineData("\0")]
    [InlineData("sub/\0/config.yml")]
    public void Resolve_NullByteInjection_Rejected(string relPath)
    {
        Assert.Throws<ArgumentException>(() => FileSandbox.Resolve(_root, relPath));
    }

    [Fact]
    public void Resolve_NullByteInRoot_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root + "\0bad", "sub/config.yml"));
    }

    [Theory]
    [InlineData(@"\\evil-server\share\secret.yml")]
    [InlineData("//evil-server/share/secret.yml")]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\\.\pipe\secret")]
    [InlineData(@"/\evil-server\share\a.yml")]
    [InlineData(@"\/evil-server/share/a.yml")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("C:relative.yml")]
    [InlineData("sub/config.yml:ads")]
    [InlineData("sub/config.yml::$DATA")]
    public void Resolve_UncDeviceDriveLetterAndAds_Rejected(string relPath)
    {
        Assert.Throws<ArgumentException>(() => FileSandbox.Resolve(_root, relPath));
    }

    [Theory]
    [InlineData("%2e%2e/outside/secret.yml")]
    [InlineData("%2e%2e%2foutside%2fsecret.yml")]
    [InlineData("%2e%2e%5coutside%5csecret.yml")]
    [InlineData("%252e%252e/outside/secret.yml")]
    [InlineData("sub/%2e%2e/%2e%2e/outside/secret.yml")]
    public void Resolve_PercentEncodedDotDot_NeverDecodedAndNeverEscapesRoot(string relPath)
    {
        // FileSandbox 不做 URL 解码，所有百分号序列必须保持为字面路径且严格位于 FileRoot 内部
        string resolved = FileSandbox.Resolve(_root, relPath);
        Assert.True(FileSandbox.IsInside(Path.GetFullPath(_root), resolved));
        Assert.False(File.Exists(resolved));
    }

    [Theory]
    [InlineData("/sub/config.yml")]
    [InlineData("sub/config.yml/")]
    [InlineData("/sub/deep/")]
    [InlineData("/")]
    [InlineData("")]
    public void Resolve_SingleLeadingOrTrailingSlash_StaysInsideRoot(string relPath)
    {
        string resolved = FileSandbox.Resolve(_root + Path.DirectorySeparatorChar, relPath);
        Assert.True(FileSandbox.IsInside(Path.GetFullPath(_root), resolved));
    }

    [Fact]
    public void Resolve_DanglingFileSymlink_Rejected()
    {
        string dangling = Path.Combine(_root, "dangling.yml");
        try { File.CreateSymbolicLink(dangling, Path.Combine(_outside, "future_secret.yml")); }
        catch { return; }

        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root, "dangling.yml"));
        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root, "dangling.yml/"));
    }

    [Fact]
    public void Resolve_SymlinkLoop_FailsClosed()
    {
        string loopA = Path.Combine(_root, "loop_a");
        string loopB = Path.Combine(_root, "loop_b");
        try
        {
            File.CreateSymbolicLink(loopA, loopB);
            File.CreateSymbolicLink(loopB, loopA);
        }
        catch { return; }

        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root, "loop_a"));
        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root, "loop_a/child.yml"));
    }

    [Fact]
    public void Resolve_DirectorySymlinkWithTrailingSlash_Rejected()
    {
        string dlink = Path.Combine(_root, "dlink");
        try { Directory.CreateSymbolicLink(dlink, _outside); }
        catch { return; }

        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root, "dlink/"));
        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root, "dlink/secret.yml"));
        Assert.Throws<InvalidOperationException>(() => FileSandbox.Resolve(_root, "sub/../dlink/secret.yml"));
    }

    [Fact]
    public void Resolve_ProtectedAuditFileAndRegisteredDir_ThrowsProtectedAuditFileException()
    {
        string protectedSub = Path.Combine(_root, "sub", "deep");
        AuditFileGuard.RegisterProtectedDirectory(protectedSub);

        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(_root, "sub/deep/any.yml"));
        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(_root, "control_log.json"));
        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(_root, "sub/danger-audit.log"));
        Assert.Throws<ProtectedAuditFileException>(() => FileSandbox.Resolve(_root, "sub/apikey.config"));
    }

    [Fact]
    public void FileUploadSessions_InvalidMaxBytes_Rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileUploadSessions(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileUploadSessions(-10));
    }

    [Fact]
    public void FileUploadSessions_AbortExpiredSession_ReturnsFalseAndCleansUp()
    {
        DateTime now = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var sessions = new FileUploadSessions(1024, () => now);
        string id = sessions.Begin("k1", "sub/config.yml");

        // 超过 TTL 后 Abort 必须先清扫过期会话并返回 false
        now = now.AddSeconds(FileUploadSessions.Ttl.TotalSeconds + 1);
        Assert.False(sessions.Abort(id, "k1"));
        Assert.Equal(0, sessions.Count);
    }

    [Fact]
    public void FileUploadSessions_NullChunkAndNegativeOffset_HandledSafely()
    {
        var sessions = new FileUploadSessions(1024);
        string id = sessions.Begin("k1", "sub/config.yml");

        Assert.Equal(0L, sessions.Append(id, "k1", "sub/config.yml", 0, null));
        Assert.Throws<ArgumentException>(() => sessions.Append(id, "k1", "sub/config.yml", -1, new byte[] { 1 }));

        byte[] completed = sessions.Complete(id, "k1", "sub/config.yml", null);
        Assert.Empty(completed);
    }

    [Fact]
    public void FileUploadSessions_LinuxCaseSensitivePathBinding_RejectsCaseMismatch()
    {
        if (PathPermissionHardener.IsWindowsPlatform())
            return;

        var sessions = new FileUploadSessions(1024);
        string id = sessions.Begin("k1", "sub/config.yml");
        Assert.Throws<ArgumentException>(() => sessions.Append(id, "k1", "sub/CONFIG.YML", 0, new byte[] { 1 }));
    }

    [Fact]
    public async Task FileUploadSessions_ConcurrentActors_ThreadSafeAndIsolated()
    {
        var sessions = new FileUploadSessions(4096);
        var errors = new ConcurrentQueue<Exception>();
        using var go = new ManualResetEventSlim(false);
        var tasks = new Task[4];

        for (int t = 0; t < tasks.Length; t++)
        {
            string actor = "actor_" + t;
            tasks[t] = Task.Run(() =>
            {
                go.Wait();
                try
                {
                    for (int i = 0; i < 20; i++)
                    {
                        string path = $"dir/{actor}_{i}.yml";
                        string id = sessions.Begin(actor, path);
                        byte[] part1 = Encoding.UTF8.GetBytes("hello:");
                        byte[] part2 = Encoding.UTF8.GetBytes(actor);
                        Assert.Equal(part1.Length, sessions.Append(id, actor, path, 0, part1));
                        Assert.Equal(part1.Length + part2.Length, sessions.Append(id, actor, path, part1.Length, part2));

                        byte[] combined = new byte[part1.Length + part2.Length];
                        Buffer.BlockCopy(part1, 0, combined, 0, part1.Length);
                        Buffer.BlockCopy(part2, 0, combined, part1.Length, part2.Length);

                        byte[] done = sessions.Complete(id, actor, path, FileUploadSessions.Sha256Hex(combined));
                        Assert.Equal(combined, done);
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            });
        }

        go.Set();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(errors);
        Assert.Equal(0, sessions.Count);
    }
}
