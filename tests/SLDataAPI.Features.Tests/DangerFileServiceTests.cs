// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class DangerFileServiceTests : IDisposable
{
    private readonly string _tempDir;

    public DangerFileServiceTests()
    {
        Localization.SetLanguage("zh-CN");
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_danger_files_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("C:\\Windows\\System32", true, true)]
    [InlineData("C:/Temp/file.bin", true, true)]
    [InlineData("\\\\server\\share\\file.bin", true, true)]
    [InlineData("\\drive-relative", true, false)]
    [InlineData("/unix-style-on-win", true, false)]
    [InlineData("C:relative.txt", true, false)]
    [InlineData("relative/path.txt", true, false)]
    [InlineData("../escape.txt", true, false)]
    [InlineData("/etc/hosts", false, true)]
    [InlineData("/", false, true)]
    [InlineData("relative/path.txt", false, false)]
    [InlineData("./file.txt", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, true, false)]
    public void IsAbsolutePath_ValidatesPlatformRules(string? path, bool isWindows, bool expected)
    {
        Assert.Equal(expected, DangerFileService.IsAbsolutePath(path, isWindows));
    }

    [Fact]
    public void RelativePaths_RejectedWithBadRequest_AcrossAllOperations()
    {
        string rel = "sub/file.txt";
        string abs = Path.Combine(_tempDir, "abs.txt");

        AssertBadRequest(DangerFileService.List(rel));
        AssertBadRequest(DangerFileService.Stat(rel));
        AssertBadRequest(DangerFileService.Read(rel));
        AssertBadRequest(DangerFileService.ReadChunk(rel, 0, 10));
        AssertBadRequest(DangerFileService.Write(rel, Convert.ToBase64String(new byte[] { 1 }), overwrite: true));
        AssertBadRequest(DangerFileService.WriteChunk(rel, 0, Convert.ToBase64String(new byte[] { 1 }), truncate: false));
        AssertBadRequest(DangerFileService.Delete(rel, recursive: false));
        AssertBadRequest(DangerFileService.Mkdir(rel));
        AssertBadRequest(DangerFileService.Move(rel, abs, overwrite: true));
        AssertBadRequest(DangerFileService.Move(abs, rel, overwrite: true));
    }

    [Fact]
    public void WriteReadStatList_SupportsBinaryAnyExtensionAndNoSizeCap()
    {
        string nestedFile = Path.Combine(_tempDir, "a", "b", "payload.dll");
        // > 1.2 MiB 二进制内容，验证无扩展名白名单与无体积上限
        byte[] payload = new byte[1200 * 1024];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i & 0xFF);

        var writeOk = DangerFileService.Write(nestedFile, Convert.ToBase64String(payload), overwrite: false);
        Assert.Equal(200, writeOk.Status);
        Assert.True(writeOk.Success);

        // overwrite=false 时冲突返回 409 conflict
        var conflict = DangerFileService.Write(nestedFile, Convert.ToBase64String(new byte[] { 9 }), overwrite: false);
        Assert.Equal(409, conflict.Status);
        Assert.Equal("conflict", conflict.Code);

        // read 全文件返回完全一致的二进制内容
        var readRes = DangerFileService.Read(nestedFile);
        Assert.Equal(200, readRes.Status);
        var readObj = ToJObject(readRes.Data!);
        Assert.Equal(payload.Length, (long)readObj["size"]!);
        Assert.Equal(payload, Convert.FromBase64String((string)readObj["data_base64"]!));

        // stat 文件 / 目录 / 不存在路径
        var statFile = ToJObject(DangerFileService.Stat(nestedFile).Data!);
        Assert.True((bool)statFile["exists"]!);
        Assert.False((bool)statFile["is_dir"]!);
        Assert.Equal(payload.Length, (long)statFile["size"]!);
        Assert.False(string.IsNullOrEmpty((string?)statFile["modified_utc"]));
        Assert.False(string.IsNullOrEmpty((string?)statFile["created_utc"]));

        var statMissing = ToJObject(DangerFileService.Stat(Path.Combine(_tempDir, "missing.bin")).Data!);
        Assert.False((bool)statMissing["exists"]!);
        Assert.False((bool)statMissing["is_dir"]!);

        // list 返回精确字段结构
        var listRes = DangerFileService.List(Path.Combine(_tempDir, "a", "b"));
        Assert.Equal(200, listRes.Status);
        var entries = (JArray)ToJObject(listRes.Data!)["entries"]!;
        Assert.Single(entries);
        Assert.Equal("payload.dll", (string?)entries[0]["name"]);
        Assert.Equal(Path.GetFullPath(nestedFile), (string?)entries[0]["path"]);
        Assert.False((bool)entries[0]["is_dir"]!);
        Assert.Equal(payload.Length, (long)entries[0]["size"]!);
        Assert.False(string.IsNullOrEmpty((string?)entries[0]["modified_utc"]));

        // overwrite=true 允许覆盖
        byte[] small = Encoding.UTF8.GetBytes("replaced");
        var overwriteOk = DangerFileService.Write(nestedFile, Convert.ToBase64String(small), overwrite: true);
        Assert.Equal(200, overwriteOk.Status);
        Assert.Equal(small, File.ReadAllBytes(nestedFile));
    }

    [Fact]
    public void ReadChunkAndWriteChunk_SupportRandomAccessAndTruncate()
    {
        string path = Path.Combine(_tempDir, "chunks.bin");

        var w1 = DangerFileService.WriteChunk(path, 0, Convert.ToBase64String(Encoding.ASCII.GetBytes("HelloWorld")), truncate: false);
        Assert.Equal(200, w1.Status);

        // 覆盖中间部分，truncate=false 保持总长度 10
        var w2 = DangerFileService.WriteChunk(path, 5, Convert.ToBase64String(Encoding.ASCII.GetBytes("123")), truncate: false);
        Assert.Equal(200, w2.Status);
        Assert.Equal("Hello123ld", File.ReadAllText(path));

        // 读取分块并检查 eof
        var r1 = ToJObject(DangerFileService.ReadChunk(path, 0, 5).Data!);
        Assert.Equal("Hello", Encoding.ASCII.GetString(Convert.FromBase64String((string)r1["data_base64"]!)));
        Assert.Equal(0L, (long)r1["offset"]!);
        Assert.Equal(5, (int)r1["length"]!);
        Assert.Equal(10L, (long)r1["size"]!);
        Assert.False((bool)r1["eof"]!);

        var r2 = ToJObject(DangerFileService.ReadChunk(path, 5, 100).Data!);
        Assert.Equal("123ld", Encoding.ASCII.GetString(Convert.FromBase64String((string)r2["data_base64"]!)));
        Assert.True((bool)r2["eof"]!);

        // truncate=true 截断到 offset + written
        var w3 = DangerFileService.WriteChunk(path, 2, Convert.ToBase64String(Encoding.ASCII.GetBytes("XY")), truncate: true);
        Assert.Equal(200, w3.Status);
        Assert.Equal("HeXY", File.ReadAllText(path));
    }

    [Fact]
    public void MkdirMoveDelete_RespectOverwriteRecursiveAndNotFound()
    {
        string dirA = Path.Combine(_tempDir, "dirA");
        string dirB = Path.Combine(_tempDir, "dirB");
        Assert.Equal(200, DangerFileService.Mkdir(dirA).Status);
        Assert.True(Directory.Exists(dirA));

        string f1 = Path.Combine(dirA, "one.txt");
        string f2 = Path.Combine(dirB, "two.txt");
        File.WriteAllText(f1, "111");
        Directory.CreateDirectory(dirB);
        File.WriteAllText(f2, "222");

        // move overwrite=false 冲突 409
        var conflict = DangerFileService.Move(f1, f2, overwrite: false);
        Assert.Equal(409, conflict.Status);
        Assert.Equal("conflict", conflict.Code);

        // move overwrite=true 成功
        var moved = DangerFileService.Move(f1, f2, overwrite: true);
        Assert.Equal(200, moved.Status);
        Assert.False(File.Exists(f1));
        Assert.Equal("111", File.ReadAllText(f2));

        // 缺失文件删除 / 移动 / 读取 -> 404 not_found
        var missing = DangerFileService.Delete(f1, recursive: false);
        Assert.Equal(404, missing.Status);
        Assert.Equal("not_found", missing.Code);

        var missingRead = DangerFileService.Read(f1);
        Assert.Equal(404, missingRead.Status);
        Assert.Equal("not_found", missingRead.Code);

        // 非空目录 recursive=false -> 500 internal_error（IO 异常）
        var nonEmpty = DangerFileService.Delete(dirB, recursive: false);
        Assert.Equal(500, nonEmpty.Status);
        Assert.Equal("internal_error", nonEmpty.Code);
        Assert.True(Directory.Exists(dirB));

        // recursive=true 删除整个目录
        var recDel = DangerFileService.Delete(dirB, recursive: true);
        Assert.Equal(200, recDel.Status);
        Assert.False(Directory.Exists(dirB));
    }

    [Fact]
    public void EdgeCases_InvalidBase64_OutOfRangeOffset_MkdirFileConflict_MoveTypeMismatch()
    {
        string f = Path.Combine(_tempDir, "edge.bin");
        AssertBadRequest(DangerFileService.Write(f, "not-valid-base64!!!", overwrite: true));
        AssertBadRequest(DangerFileService.Write(f, null, overwrite: true));

        // 写空文件
        Assert.Equal(200, DangerFileService.Write(f, "", overwrite: false).Status);
        Assert.Equal(0, new FileInfo(f).Length);

        // offset 越界
        AssertBadRequest(DangerFileService.ReadChunk(f, -1, 10));
        AssertBadRequest(DangerFileService.ReadChunk(f, 10, 10));
        AssertBadRequest(DangerFileService.WriteChunk(f, -1, "", truncate: false));

        // mkdir 遇同名文件 -> 409 conflict
        var mkConflict = DangerFileService.Mkdir(f);
        Assert.Equal(409, mkConflict.Status);
        Assert.Equal("conflict", mkConflict.Code);

        // move 文件覆盖目录 -> 400 bad_request
        string d = Path.Combine(_tempDir, "sub");
        Directory.CreateDirectory(d);
        AssertBadRequest(DangerFileService.Move(f, d, overwrite: true));
    }

    private static void AssertBadRequest(DangerFileResult result)
    {
        Assert.Equal(400, result.Status);
        Assert.False(result.Success);
        Assert.Equal("bad_request", result.Code);
    }

    private static JObject ToJObject(object data) =>
        JObject.Parse(JsonConvert.SerializeObject(data));
}
