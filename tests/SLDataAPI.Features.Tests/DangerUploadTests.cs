// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class DangerUploadTests : IDisposable
{
    private readonly string _dir;
    private const string Id = "upload_0001";

    public DangerUploadTests()
    {
        Localization.SetLanguage("zh-CN");
        _dir = Path.Combine(Path.GetTempPath(), "sld_danger_upload_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b);

    private static string Sha(byte[] b)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(b).Select(x => x.ToString("x2")));
    }

    private static JObject D(DangerFileResult r) => JObject.FromObject(r.Data!);

    private string Target(string name = "big.bin") => Path.Combine(_dir, name);

    private static byte[] Bytes(int n, byte seed = 1)
    {
        var b = new byte[n];
        for (int i = 0; i < n; i++) b[i] = (byte)(seed + i * 7);
        return b;
    }

    [Fact]
    public void UploadId_AndSha256_Validation()
    {
        Assert.True(DangerUpload.IsValidUploadId("abcdefgh"));
        Assert.True(DangerUpload.IsValidUploadId("a-b_C1234567890"));
        Assert.False(DangerUpload.IsValidUploadId("short"));
        Assert.False(DangerUpload.IsValidUploadId("../../etc/passwd"));
        Assert.False(DangerUpload.IsValidUploadId("abc def gh"));
        Assert.False(DangerUpload.IsValidUploadId(new string('a', 65)));
        Assert.False(DangerUpload.IsValidUploadId(null));
        Assert.True(DangerUpload.IsValidSha256Hex(new string('A', 64)));
        Assert.False(DangerUpload.IsValidSha256Hex(new string('g', 64)));
        Assert.False(DangerUpload.IsValidSha256Hex("abc"));
    }

    [Fact]
    public void PartPath_StaysInTargetDirectory()
    {
        Assert.True(DangerUpload.TryGetPartPath(Target(), Id, out string part));
        Assert.Equal(_dir, Path.GetDirectoryName(part));
        Assert.EndsWith(".sldpart", part);
        Assert.False(DangerUpload.TryGetPartPath(Target(), "../evil_evil", out _));
    }

    [Fact]
    public void MultiChunkUpload_ThenFinalSha256_CommitsAtomically()
    {
        byte[] all = Bytes(300);
        string path = Target();

        var r1 = DangerFileService.WriteChunkUpload(path, Id, 0, B64(all.Take(100).ToArray()), false, null, false);
        Assert.Equal(200, r1.Status);
        Assert.Equal(100, D(r1)["next_offset"]!.Value<long>());
        Assert.False(D(r1)["completed"]!.Value<bool>());
        Assert.False(File.Exists(path));

        var r2 = DangerFileService.WriteChunkUpload(path, Id, 100, B64(all.Skip(100).Take(100).ToArray()), false, null, false);
        Assert.Equal(200, r2.Status);
        Assert.Equal(200, D(r2)["received_bytes"]!.Value<long>());

        var r3 = DangerFileService.WriteChunkUpload(path, Id, 200, B64(all.Skip(200).ToArray()), true, Sha(all).ToUpperInvariant(), false);
        Assert.Equal(200, r3.Status);
        Assert.True(D(r3)["completed"]!.Value<bool>());
        Assert.Equal(300, D(r3)["total_bytes"]!.Value<long>());
        Assert.Equal(Sha(all), D(r3)["sha256"]!.Value<string>());
        Assert.Equal(all, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.sldpart"));
    }

    [Fact]
    public void WrongOrDuplicateOffset_Returns409WithExpectedOffset()
    {
        string path = Target();
        byte[] a = Bytes(50);
        Assert.Equal(200, DangerFileService.WriteChunkUpload(path, Id, 0, B64(a), false, null, false).Status);

        var dup = DangerFileService.WriteChunkUpload(path, Id, 0, B64(a), false, null, false);
        Assert.Equal(409, dup.Status);
        Assert.Equal("danger_upload_offset_mismatch", dup.Code);
        Assert.Equal(50, D(dup)["expected_offset"]!.Value<long>());

        var gap = DangerFileService.WriteChunkUpload(path, Id, 60, B64(a), false, null, false);
        Assert.Equal(409, gap.Status);
        Assert.Equal("danger_upload_offset_mismatch", gap.Code);

        var fresh = DangerFileService.WriteChunkUpload(path, "another_id_01", 5, B64(a), false, null, false);
        Assert.Equal(409, fresh.Status);
    }

    [Fact]
    public void WrongSha256_Returns422_AndDiscardsPart()
    {
        string path = Target();
        byte[] a = Bytes(64);
        var r = DangerFileService.WriteChunkUpload(path, Id, 0, B64(a), true, new string('0', 64), false);
        Assert.Equal(422, r.Status);
        Assert.Equal("danger_upload_checksum_mismatch", r.Code);
        Assert.Equal(Sha(a), D(r)["actual"]!.Value<string>());
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.sldpart"));
    }

    [Fact]
    public void FinalWithoutSha256_OrInvalidUploadId_IsBadRequest()
    {
        string path = Target();
        var noSha = DangerFileService.WriteChunkUpload(path, Id, 0, B64(Bytes(4)), true, null, false);
        Assert.Equal(400, noSha.Status);
        Assert.Equal("bad_request", noSha.Code);

        var badId = DangerFileService.WriteChunkUpload(path, "x/../y", 0, B64(Bytes(4)), false, null, false);
        Assert.Equal(400, badId.Status);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void ExistingTarget_ConflictKeepsPart_ThenOverwriteSucceeds()
    {
        string path = Target();
        File.WriteAllBytes(path, new byte[] { 9, 9, 9 });
        byte[] a = Bytes(40);

        var c = DangerFileService.WriteChunkUpload(path, Id, 0, B64(a), true, Sha(a), false);
        Assert.Equal(409, c.Status);
        Assert.Equal("conflict", c.Code);
        Assert.Equal(new byte[] { 9, 9, 9 }, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_dir, "*.sldpart"));

        // 重试：part 已含全部数据，最后一块为空数据 + overwrite:true
        var ok = DangerFileService.WriteChunkUpload(path, Id, 40, "", true, Sha(a), true);
        Assert.Equal(200, ok.Status);
        Assert.Equal(a, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.sldpart"));
    }

    [Fact]
    public void EmptyFinalChunk_AfterFullUpload_Commits()
    {
        string path = Target();
        byte[] a = Bytes(10);
        Assert.Equal(200, DangerFileService.WriteChunkUpload(path, Id, 0, B64(a), false, null, false).Status);
        var fin = DangerFileService.WriteChunkUpload(path, Id, 10, null, true, Sha(a), false);
        Assert.Equal(200, fin.Status);
        Assert.Equal(a, File.ReadAllBytes(path));
    }

    [Fact]
    public void Resume_UsesOnlyPartFile_StatusReportsReceivedBytes_AbortDeletes()
    {
        string path = Target();
        byte[] a = Bytes(30);
        Assert.Equal(200, DangerFileService.WriteChunkUpload(path, Id, 0, B64(a.Take(10).ToArray()), false, null, false).Status);

        var st = DangerFileService.UploadStatus(path, Id);
        Assert.Equal(200, st.Status);
        Assert.True(D(st)["exists"]!.Value<bool>());
        Assert.Equal(10, D(st)["received_bytes"]!.Value<long>());

        // "重启"后仅凭 part 文件继续
        var rest = DangerFileService.WriteChunkUpload(path, Id, 10, B64(a.Skip(10).ToArray()), true, Sha(a), false);
        Assert.Equal(200, rest.Status);

        var none = DangerFileService.UploadStatus(path, Id);
        Assert.False(D(none)["exists"]!.Value<bool>());
        Assert.Equal(0, D(none)["received_bytes"]!.Value<long>());

        Assert.Equal(200, DangerFileService.WriteChunkUpload(Target("b.bin"), Id, 0, B64(a), false, null, false).Status);
        var ab = DangerFileService.UploadAbort(Target("b.bin"), Id);
        Assert.True(D(ab)["deleted"]!.Value<bool>());
        Assert.False(D(DangerFileService.UploadAbort(Target("b.bin"), Id))["deleted"]!.Value<bool>());
        Assert.Equal(400, DangerFileService.UploadStatus(path, "bad").Status);
    }

    [Fact]
    public void ChunkOverCap_IsRefusedBeforeWriting()
    {
        var limits = new DangerLimits(8_388_608, 1024, 16_777_216);
        string path = Target();
        var r = DangerFileService.WriteChunkUpload(path, Id, 0, B64(new byte[2048]), false, null, false, limits);
        Assert.Equal(413, r.Status);
        Assert.Equal("danger_chunk_too_large", r.Code);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Write_OverwriteFalse_ExistingTarget_Is409Conflict_AndOverwriteTrueReplaces()
    {
        string path = Target("w.bin");
        Assert.Equal(200, DangerFileService.Write(path, B64(new byte[] { 1 }), false).Status);
        var c = DangerFileService.Write(path, B64(new byte[] { 2 }), false);
        Assert.Equal(409, c.Status);
        Assert.Equal("conflict", c.Code);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path));
        Assert.Equal(200, DangerFileService.Write(path, B64(new byte[] { 2 }), true).Status);
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void ReadChunk_ReturnsTotalBytesAndOffset()
    {
        string path = Target("r.bin");
        File.WriteAllBytes(path, Bytes(100));
        var r = DangerFileService.ReadChunk(path, 40, 30);
        Assert.Equal(200, r.Status);
        var d = D(r);
        Assert.Equal(40, d["offset"]!.Value<long>());
        Assert.Equal(100, d["total_bytes"]!.Value<long>());
        Assert.Equal(70, d["next_offset"]!.Value<long>());
        Assert.Equal(30, d["length"]!.Value<int>());
        Assert.False(d["eof"]!.Value<bool>());
    }
}
