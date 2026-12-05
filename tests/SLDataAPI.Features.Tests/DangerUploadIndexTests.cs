// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using SLDataAPI;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class DangerUploadIndexTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DangerUploadIndex? _prevHook;

    public DangerUploadIndexTests()
    {
        Localization.SetLanguage("zh-CN");
        _prevHook = DangerFileService.UploadIndex;
        DangerFileService.UploadIndex = null;
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_upload_idx_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        DangerFileService.UploadIndex = _prevHook;
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private string IndexPath(string name = "danger-upload-index.json") => Path.Combine(_tempDir, name);

    private static string B64(byte[] b) => Convert.ToBase64String(b);

    private static string Sha(byte[] b)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(b).Select(x => x.ToString("x2")));
    }

    [Theory]
    [InlineData(0L, 24L)]
    [InlineData(-1L, 24L)]
    [InlineData(long.MinValue, 24L)]
    [InlineData(1L, 1L)]
    [InlineData(24L, 24L)]
    [InlineData(72L, 72L)]
    [InlineData(8760L, 8760L)]
    [InlineData(8761L, 8760L)]
    [InlineData(long.MaxValue, 8760L)]
    public void ClampMaxAgeHours_AppliesDefaultAndRange(long configured, long expected)
    {
        Assert.Equal(expected, DangerUploadIndex.ClampMaxAgeHours(configured));
    }

    [Fact]
    public void Config_DefaultDangerUploadPartMaxAgeHours_Is24()
    {
        var cfg = new Config();
        Assert.Equal(24L, cfg.DangerUploadPartMaxAgeHours);
    }

    [Fact]
    public void RegisterAndUnregister_PersistAcrossInstances_AndRegisterIsIdempotent()
    {
        string idxFile = IndexPath();
        string p1 = Path.Combine(_tempDir, "a.bin.upload_0001.sldpart");
        string p2 = Path.Combine(_tempDir, "b.bin.upload_0002.sldpart");

        var idx1 = new DangerUploadIndex(idxFile);
        Assert.Empty(idx1.Snapshot());

        // 首次登记写入索引文件
        Assert.True(idx1.Register(p1));
        Assert.True(idx1.Register(p2));
        Assert.True(File.Exists(idxFile));
        Assert.False(File.Exists(idxFile + ".tmp"));

        // 校验落盘 JSON 结构 {"parts":[...]}
        var savedObj = JObject.Parse(File.ReadAllText(idxFile));
        var partsArr = savedObj["parts"] as JArray;
        Assert.NotNull(partsArr);
        Assert.Equal(2, partsArr!.Count);

        // 幂等登记不改写磁盘文件
        var oldStamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(idxFile, oldStamp);
        Assert.False(idx1.Register(p1));
        Assert.Equal(oldStamp, File.GetLastWriteTimeUtc(idxFile));

        // 新实例加载得到相同集合
        var idx2 = new DangerUploadIndex(idxFile);
        Assert.Equal(2, idx2.Snapshot().Count);
        Assert.Contains(Path.GetFullPath(p1), idx2.Snapshot());
        Assert.Contains(Path.GetFullPath(p2), idx2.Snapshot());

        // Unregister 持久化移除，再次 Unregister 幂等返回 false
        Assert.True(idx2.Unregister(p1));
        Assert.False(idx2.Unregister(p1));

        var idx3 = new DangerUploadIndex(idxFile);
        Assert.Single(idx3.Snapshot());
        Assert.Equal(Path.GetFullPath(p2), idx3.Snapshot()[0]);
    }

    [Fact]
    public void CorruptOrMissingIndex_LoadsEmpty()
    {
        // 缺失文件
        var missing = new DangerUploadIndex(IndexPath("missing.json"));
        Assert.Empty(missing.Snapshot());

        // 损坏 JSON
        string corruptPath = IndexPath("corrupt.json");
        File.WriteAllText(corruptPath, "{ not valid json !!!");
        var corrupt = new DangerUploadIndex(corruptPath);
        Assert.Empty(corrupt.Snapshot());

        // parts 类型错误
        string wrongShapePath = IndexPath("wrong.json");
        File.WriteAllText(wrongShapePath, "{\"parts\":\"not-an-array\"}");
        var wrong = new DangerUploadIndex(wrongShapePath);
        Assert.Empty(wrong.Snapshot());
    }

    [Fact]
    public void Sweep_DeletesStale_KeepsFreshAndBoundary_DropsMissing()
    {
        string idxFile = IndexPath();
        string stalePart = Path.Combine(_tempDir, "old.bin.upload_0001.sldpart");
        string exactBoundaryPart = Path.Combine(_tempDir, "boundary.bin.upload_0002.sldpart");
        string freshPart = Path.Combine(_tempDir, "fresh.bin.upload_0003.sldpart");
        string missingPart = Path.Combine(_tempDir, "gone.bin.upload_0004.sldpart");

        File.WriteAllBytes(stalePart, new byte[1234]);
        File.WriteAllBytes(exactBoundaryPart, new byte[56]);
        File.WriteAllBytes(freshPart, new byte[78]);

        var nowUtc = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(stalePart, nowUtc.AddHours(-25));
        File.SetLastWriteTimeUtc(exactBoundaryPart, nowUtc.AddHours(-24)); // 恰好等于 cutoff -> 保留
        File.SetLastWriteTimeUtc(freshPart, nowUtc.AddHours(-1));

        var idx = new DangerUploadIndex(idxFile);
        idx.Register(stalePart);
        idx.Register(exactBoundaryPart);
        idx.Register(freshPart);
        idx.Register(missingPart);

        var res = idx.Sweep(TimeSpan.FromHours(24), nowUtc);

        // stale 删除
        Assert.Single(res.Deleted);
        Assert.Equal(Path.GetFullPath(stalePart), res.Deleted[0].Path);
        Assert.Equal(1234L, res.Deleted[0].Bytes);
        Assert.InRange(res.Deleted[0].AgeHours, 24.9, 25.1);
        Assert.False(File.Exists(stalePart));

        // boundary 与 fresh 保留
        Assert.Equal(2, res.Kept.Count);
        Assert.Contains(Path.GetFullPath(exactBoundaryPart), res.Kept);
        Assert.Contains(Path.GetFullPath(freshPart), res.Kept);
        Assert.True(File.Exists(exactBoundaryPart));
        Assert.True(File.Exists(freshPart));

        // 不存在文件静默丢弃
        Assert.Single(res.Dropped);
        Assert.Equal(Path.GetFullPath(missingPart), res.Dropped[0]);
        Assert.Empty(res.Failed);

        // 新实例重新加载，只剩 2 个保留项
        var reloaded = new DangerUploadIndex(idxFile);
        Assert.Equal(2, reloaded.Snapshot().Count);
        Assert.Contains(Path.GetFullPath(exactBoundaryPart), reloaded.Snapshot());
        Assert.Contains(Path.GetFullPath(freshPart), reloaded.Snapshot());
    }

    [Fact]
    public void Sweep_TamperedIndex_NeverDeletesNonSldpartOrRelativeOrTraversalPaths()
    {
        string idxFile = IndexPath();
        string importantTxt = Path.Combine(_tempDir, "important.txt");
        string realStalePart = Path.Combine(_tempDir, "real.bin.upload_0001.sldpart");
        string fakePartDir = Path.Combine(_tempDir, "fake.sldpart");
        Directory.CreateDirectory(fakePartDir);
        string traversalTarget = Path.Combine(_tempDir, "escaped.txt");

        File.WriteAllText(importantTxt, "keep-me");
        File.WriteAllText(traversalTarget, "keep-me-too");
        File.WriteAllBytes(realStalePart, new byte[42]);

        var nowUtc = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(importantTxt, nowUtc.AddHours(-100));
        File.SetLastWriteTimeUtc(traversalTarget, nowUtc.AddHours(-100));
        File.SetLastWriteTimeUtc(realStalePart, nowUtc.AddHours(-48));

        // 构造指向真实存在且已过期 .sldpart 文件的相对路径（若同盘符），验证绝不会按当前工作目录补全后删除
        string realRelSldpart = Path.Combine(_tempDir, "rel_exist.bin.upload_0009.sldpart");
        File.WriteAllBytes(realRelSldpart, new byte[16]);
        File.SetLastWriteTimeUtc(realRelSldpart, nowUtc.AddHours(-100));
        string computedRel = Path.GetRelativePath(Environment.CurrentDirectory, realRelSldpart);
        string relativeEntry = !DangerFileService.IsAbsolutePath(computedRel) ? computedRel : "relative_tampered.sldpart";
        string traversalRaw = Path.Combine(fakePartDir, "..", "escaped.txt");

        var tamperedJson = new JObject
        {
            ["parts"] = new JArray(importantTxt, relativeEntry, traversalRaw, realStalePart),
        };
        File.WriteAllText(idxFile, tamperedJson.ToString());

        var idx = new DangerUploadIndex(idxFile);
        var res = idx.Sweep(TimeSpan.FromHours(24), nowUtc);

        // 只有合法绝对 .sldpart 被删除
        Assert.Single(res.Deleted);
        Assert.Equal(Path.GetFullPath(realStalePart), res.Deleted[0].Path);
        Assert.False(File.Exists(realStalePart));

        // 被篡改指向的普通文件与相对路径 .sldpart 均完好无损
        Assert.True(File.Exists(importantTxt));
        Assert.Equal("keep-me", File.ReadAllText(importantTxt));
        Assert.True(File.Exists(traversalTarget));
        Assert.Equal("keep-me-too", File.ReadAllText(traversalTarget));
        Assert.True(File.Exists(realRelSldpart));

        // 篡改项均已被清出索引
        Assert.Empty(idx.Snapshot());
        Assert.Empty(new DangerUploadIndex(idxFile).Snapshot());
    }

    [Fact]
    public void Sweep_UndeletableFile_KeepsEntryAndReportsFailed_ThenDeletesOnceUnlocked()
    {
        string idxFile = IndexPath();
        string subDir = Path.Combine(_tempDir, "locked_dir");
        Directory.CreateDirectory(subDir);
        string lockedPart = Path.Combine(subDir, "busy.bin.upload_0001.sldpart");
        File.WriteAllBytes(lockedPart, new byte[64]);

        var nowUtc = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(lockedPart, nowUtc.AddHours(-48));

        var idx = new DangerUploadIndex(idxFile);
        idx.Register(lockedPart);

        if (OperatingSystem.IsWindows())
        {
            using (new FileStream(lockedPart, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var resLocked = idx.Sweep(TimeSpan.FromHours(24), nowUtc);
                Assert.Empty(resLocked.Deleted);
                Assert.Single(resLocked.Failed);
                Assert.Equal(Path.GetFullPath(lockedPart), resLocked.Failed[0]);
                Assert.True(File.Exists(lockedPart));
                Assert.Contains(Path.GetFullPath(lockedPart), idx.Snapshot());
            }

            // 解锁后下次清扫可正常删除
            var resUnlocked = idx.Sweep(TimeSpan.FromHours(24), nowUtc);
            Assert.Single(resUnlocked.Deleted);
            Assert.Empty(resUnlocked.Failed);
            Assert.False(File.Exists(lockedPart));
            Assert.Empty(idx.Snapshot());
        }
        else if (!string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
        {
            // 非 root Unix 环境通过只读父目录禁止 unlink
            try
            {
                File.SetUnixFileMode(subDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                var resLocked = idx.Sweep(TimeSpan.FromHours(24), nowUtc);
                Assert.Empty(resLocked.Deleted);
                Assert.Single(resLocked.Failed);
                Assert.True(File.Exists(lockedPart));
                Assert.Contains(Path.GetFullPath(lockedPart), idx.Snapshot());
            }
            finally
            {
                File.SetUnixFileMode(subDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var resUnlocked = idx.Sweep(TimeSpan.FromHours(24), nowUtc);
            Assert.Single(resUnlocked.Deleted);
            Assert.Empty(resUnlocked.Failed);
            Assert.False(File.Exists(lockedPart));
            Assert.Empty(idx.Snapshot());
        }
    }

    [Fact]
    public void DangerFileService_WriteChunkUpload_IntegratesWithUploadIndex_AcrossCommitAbortChecksumMismatchAndConflict()
    {
        string idxFile = IndexPath();
        var idx = new DangerUploadIndex(idxFile);
        DangerFileService.UploadIndex = idx;

        // 1. 分块写入后登记，final 提交成功后取消登记
        string target1 = Path.Combine(_tempDir, "commit.bin");
        const string id1 = "upload_commit1";
        byte[] payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        Assert.True(DangerUpload.TryGetPartPath(target1, id1, out string part1));

        var c1 = DangerFileService.WriteChunkUpload(target1, id1, 0, B64(payload.Take(4).ToArray()), false, null, false);
        Assert.Equal(200, c1.Status);
        Assert.Contains(Path.GetFullPath(part1), idx.Snapshot());
        Assert.Contains(Path.GetFullPath(part1), new DangerUploadIndex(idxFile).Snapshot());

        var c2 = DangerFileService.WriteChunkUpload(target1, id1, 4, B64(payload.Skip(4).ToArray()), true, Sha(payload), false);
        Assert.Equal(200, c2.Status);
        Assert.DoesNotContain(Path.GetFullPath(part1), idx.Snapshot());
        Assert.Empty(new DangerUploadIndex(idxFile).Snapshot());
        Assert.Equal(payload, File.ReadAllBytes(target1));

        // 2. UploadAbort 删除 part 后取消登记
        string target2 = Path.Combine(_tempDir, "abort.bin");
        const string id2 = "upload_abort01";
        Assert.True(DangerUpload.TryGetPartPath(target2, id2, out string part2));

        Assert.Equal(200, DangerFileService.WriteChunkUpload(target2, id2, 0, B64(payload), false, null, false).Status);
        Assert.Contains(Path.GetFullPath(part2), idx.Snapshot());

        var ab = DangerFileService.UploadAbort(target2, id2);
        Assert.Equal(200, ab.Status);
        Assert.False(File.Exists(part2));
        Assert.DoesNotContain(Path.GetFullPath(part2), idx.Snapshot());
        Assert.Empty(new DangerUploadIndex(idxFile).Snapshot());

        // 3. 校验失败（422）丢弃 part 并取消登记
        string target3 = Path.Combine(_tempDir, "badsha.bin");
        const string id3 = "upload_badsha1";
        Assert.True(DangerUpload.TryGetPartPath(target3, id3, out string part3));

        Assert.Equal(200, DangerFileService.WriteChunkUpload(target3, id3, 0, B64(payload.Take(4).ToArray()), false, null, false).Status);
        Assert.Contains(Path.GetFullPath(part3), idx.Snapshot());

        var bad = DangerFileService.WriteChunkUpload(target3, id3, 4, B64(payload.Skip(4).ToArray()), true, new string('0', 64), false);
        Assert.Equal(422, bad.Status);
        Assert.Equal("danger_upload_checksum_mismatch", bad.Code);
        Assert.False(File.Exists(part3));
        Assert.DoesNotContain(Path.GetFullPath(part3), idx.Snapshot());
        Assert.Empty(new DangerUploadIndex(idxFile).Snapshot());

        // 4. 目标已存在且 overwrite:false 返回 409 时保留 part 与索引登记，overwrite:true 提交后取消登记
        string target4 = Path.Combine(_tempDir, "conflict.bin");
        const string id4 = "upload_conf001";
        File.WriteAllBytes(target4, new byte[] { 9, 9 });
        Assert.True(DangerUpload.TryGetPartPath(target4, id4, out string part4));

        var conf = DangerFileService.WriteChunkUpload(target4, id4, 0, B64(payload), true, Sha(payload), overwrite: false);
        Assert.Equal(409, conf.Status);
        Assert.True(File.Exists(part4));
        Assert.Contains(Path.GetFullPath(part4), idx.Snapshot());

        var retryOk = DangerFileService.WriteChunkUpload(target4, id4, payload.Length, "", true, Sha(payload), overwrite: true);
        Assert.Equal(200, retryOk.Status);
        Assert.False(File.Exists(part4));
        Assert.DoesNotContain(Path.GetFullPath(part4), idx.Snapshot());
        Assert.Empty(new DangerUploadIndex(idxFile).Snapshot());
    }
}
