// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class DangerZoneBoundaryAndAdversarialTests : IDisposable
{
    private readonly string _tempDir;

    public DangerZoneBoundaryAndAdversarialTests()
    {
        Localization.SetLanguage("zh-CN");
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_dz_adv_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        try
        {
            if (Directory.Exists(_tempDir))
            {
                foreach (string f in Directory.GetFiles(_tempDir, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    private static string Sha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    [Fact]
    public void DangerFileService_MoveDirectoryOntoSelfWithTrailingSlash_DoesNotDeleteSource()
    {
        string dir = Path.Combine(_tempDir, "precious");
        Directory.CreateDirectory(dir);
        string sentinel = Path.Combine(dir, "keep.txt");
        File.WriteAllText(sentinel, "do-not-lose");

        string dirWithTrailingSlash = dir + Path.DirectorySeparatorChar;

        // overwrite=false -> 409 conflict，原目录与内容必须完好
        var conflict = DangerFileService.Move(dirWithTrailingSlash, dir, overwrite: false);
        Assert.Equal(409, conflict.Status);
        Assert.Equal(Localization.CodeConflict, conflict.Code);
        Assert.True(File.Exists(sentinel));

        // overwrite=true -> 200 无损幂等，绝不能删除源目录
        var ok = DangerFileService.Move(dirWithTrailingSlash, dir, overwrite: true);
        Assert.Equal(200, ok.Status);
        Assert.True(Directory.Exists(dir));
        Assert.True(File.Exists(sentinel));
        Assert.Equal("do-not-lose", File.ReadAllText(sentinel));

        // 反向（无斜杠 -> 有斜杠）同样无损
        var okRev = DangerFileService.Move(dir, dirWithTrailingSlash, overwrite: true);
        Assert.Equal(200, okRev.Status);
        Assert.Equal("do-not-lose", File.ReadAllText(sentinel));
    }

    [Fact]
    public void DangerFileService_MoveDirectoryIntoOwnSubdirectory_Returns400WithoutDestroyingData()
    {
        string parent = Path.Combine(_tempDir, "parent_dir");
        string child = Path.Combine(parent, "child_dir");
        Directory.CreateDirectory(child);
        string childFile = Path.Combine(child, "important.bin");
        File.WriteAllText(childFile, "preserve-me");

        // 移动到已存在子目录（即使 overwrite=true）必须返回 400 且不删除 child_dir
        var resExisting = DangerFileService.Move(parent, child, overwrite: true);
        Assert.Equal(400, resExisting.Status);
        Assert.Equal(Localization.CodeBadRequest, resExisting.Code);
        Assert.True(File.Exists(childFile));
        Assert.Equal("preserve-me", File.ReadAllText(childFile));

        // 移动到尚不存在的深层子目录也必须返回 400 且不提前建空目录
        string nestedTarget = Path.Combine(parent, "not_created_parent", "moved");
        var resNested = DangerFileService.Move(parent, nestedTarget, overwrite: true);
        Assert.Equal(400, resNested.Status);
        Assert.False(Directory.Exists(Path.Combine(parent, "not_created_parent")));
    }

    [Fact]
    public void DangerFileService_WriteChunk_OffsetOverflow_Returns400InsteadOfThrowing()
    {
        string file = Path.Combine(_tempDir, "overflow.bin");
        string b64 = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 });

        var res = DangerFileService.WriteChunk(file, long.MaxValue, b64, truncate: true);
        Assert.Equal(400, res.Status);
        Assert.Equal(Localization.CodeBadRequest, res.Code);
        Assert.False(File.Exists(file));

        var resEdge = DangerFileService.WriteChunk(file, long.MaxValue - 2, b64, truncate: false);
        Assert.Equal(400, resEdge.Status);
    }

    [Theory]
    [InlineData("///", true, false)]
    [InlineData("\\\\\\", true, false)]
    [InlineData("\\\\", true, false)]
    [InlineData("//", true, false)]
    [InlineData("/tmp/a\0b", false, false)]
    [InlineData("C:\\a\0b", true, false)]
    [InlineData("\\\\server\\share\\file.bin", true, true)]
    [InlineData("//server/share/file.bin", true, true)]
    public void DangerFileService_IsAbsolutePath_RejectsSlashOnlyUncAndNullBytes(string path, bool isWindows, bool expected)
    {
        Assert.Equal(expected, DangerFileService.IsAbsolutePath(path, isWindows));
    }

    [Fact]
    public void DangerFileService_WriteChunkUpload_AtomicOverwriteAndInvalidUploadIdTraversal()
    {
        string target = Path.Combine(_tempDir, "atomic_target.bin");
        File.WriteAllBytes(target, Encoding.UTF8.GetBytes("original-v1"));

        byte[] payloadV2 = Encoding.UTF8.GetBytes("replacement-v2-content");
        string shaV2 = Sha256Hex(payloadV2);
        const string uploadId = "upload_atomic_01";

        // 1. overwrite=false -> 409 且保留原文件与 .sldpart
        var conflict = DangerFileService.WriteChunkUpload(
            target, uploadId, 0, Convert.ToBase64String(payloadV2), final: true, sha256: shaV2, overwrite: false);
        Assert.Equal(409, conflict.Status);
        Assert.Equal("original-v1", File.ReadAllText(target));
        Assert.True(DangerUpload.TryGetPartPath(target, uploadId, out string partPath));
        Assert.True(File.Exists(partPath));

        // 2. 用 overwrite=true 提交已上传完的 part（offset == received, 空末块）-> 原子替换
        var ok = DangerFileService.WriteChunkUpload(
            target, uploadId, payloadV2.Length, "", final: true, sha256: shaV2, overwrite: true);
        Assert.Equal(200, ok.Status);
        Assert.Equal(payloadV2, File.ReadAllBytes(target));
        Assert.False(File.Exists(partPath));

        // 3. 各种非法 upload_id 穿越尝试全部 400
        foreach (string badId in new[] { "../escape12", "a/b/cdef12", "short", "has space 1234", "id\0null1234", new string('a', 65) })
        {
            var bad = DangerFileService.WriteChunkUpload(target, badId, 0, "", final: false, sha256: null, overwrite: true);
            Assert.Equal(400, bad.Status);
        }
    }

    [Fact]
    public void DangerFileService_EmptyFileAndReadOnlyFileBoundaries()
    {
        string emptyFile = Path.Combine(_tempDir, "empty.bin");
        File.WriteAllBytes(emptyFile, Array.Empty<byte>());

        var readEmpty = DangerFileService.Read(emptyFile);
        Assert.Equal(200, readEmpty.Status);
        var readObj = JObject.Parse(JsonConvert.SerializeObject(readEmpty.Data));
        Assert.Equal(0L, readObj["size"]!.Value<long>());
        Assert.Equal("", readObj["data_base64"]!.ToString());

        var chunkEmpty = DangerFileService.ReadChunk(emptyFile, 0, 100);
        Assert.Equal(200, chunkEmpty.Status);
        var chunkObj = JObject.Parse(JsonConvert.SerializeObject(chunkEmpty.Data));
        Assert.True(chunkObj["eof"]!.Value<bool>());
        Assert.Equal(0, chunkObj["length"]!.Value<int>());

        // 空文件 offset=1 越界 -> 400
        Assert.Equal(400, DangerFileService.ReadChunk(emptyFile, 1, 10).Status);
        // 负数 length -> 400
        Assert.Equal(400, DangerFileService.ReadChunk(emptyFile, 0, -1).Status);
        // 路径为目录 -> read / write / write_chunk 均返回 400
        string subDir = Path.Combine(_tempDir, "subdir");
        Directory.CreateDirectory(subDir);
        Assert.Equal(400, DangerFileService.Read(subDir).Status);
        Assert.Equal(400, DangerFileService.Write(subDir, "", overwrite: true).Status);
        Assert.Equal(400, DangerFileService.WriteChunk(subDir, 0, "", truncate: false).Status);
        Assert.Equal(400, DangerFileService.List(emptyFile).Status);
    }

    [Fact]
    public void DangerAuditQuery_RejectsNonIntegerLimitAndNonStringFilters_AndSkipsCorruptControlEntry()
    {
        // 非整数 limit（布尔、浮点、字符串、负数、对象）一律拒绝
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"limit\":true}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"limit\":1.5}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"limit\":\"50\"}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"limit\":-5}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"limit\":{}}", out _, out _));

        // 非字符串过滤字段一律拒绝
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"key_id\":[\"a\"]}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"endpoint\":{\"p\":1}}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"ip\":12345}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"source\":true}", out _, out _));
        Assert.False(DangerAuditQuery.TryParseQueryFilter("{\"cursor\":[]}", out _, out _));

        // control_log.json 含单条畸形字段条目时，跳过坏条目而非丢弃整份日志
        string mixedControlLog = @"{
          ""entries"": [
            {""time"":""2026-12-20T01:00:00Z"",""actor"":""admin1"",""ip"":""10.0.0.1"",""endpoint"":""/control/round"",""body"":""{}"",""success"":true,""message"":""ok""},
            {""time"":""2026-12-20T01:01:00Z"",""actor"":""admin2"",""ip"":""10.0.0.2"",""endpoint"":""/control/round"",""body"":""{}"",""success"":""corrupt_bool"",""message"":""bad""},
            {""time"":""2026-12-20T01:02:00Z"",""actor"":""admin3"",""ip"":""10.0.0.3"",""endpoint"":""/control/round"",""body"":""{}"",""success"":false,""message"":""ok2""}
          ]
        }";

        var parsed = DangerAuditQuery.ParseControlLogJson(mixedControlLog);
        Assert.Equal(3, parsed.Count);
        Assert.True(parsed[0].Success);
        Assert.False(parsed[1].Success);
        Assert.Equal("admin3", parsed[2].KeyId);
    }

    [Fact]
    public void PluginInspector_RestartConfirmationSelfOverwriteAndInvalidNames_StrictlyEnforced()
    {
        Assert.True(PluginInspector.IsRestartConfirmed("RESTART"));
        Assert.False(PluginInspector.IsRestartConfirmed("restart"));
        Assert.False(PluginInspector.IsRestartConfirmed(" RESTART "));
        Assert.False(PluginInspector.IsRestartConfirmed(""));
        Assert.False(PluginInspector.IsRestartConfirmed(null));

        Assert.True(PluginInspector.IsSelfOverwrite("SLDataAPI", null));
        Assert.True(PluginInspector.IsSelfOverwrite("sldataapi", null));
        Assert.True(PluginInspector.IsSelfOverwrite("Other", "SLDataAPI.dll"));
        Assert.True(PluginInspector.IsSelfOverwrite("Other", "Other.dll", "/srv/plugins/custom.dll", "/srv/plugins/custom.dll"));
        Assert.False(PluginInspector.IsSelfOverwrite("OtherPlugin", "OtherPlugin.dll", "/srv/plugins/OtherPlugin.dll", "/srv/plugins/SLDataAPI.dll"));

        Assert.False(PluginInspector.TryBuildTargetFileName("../evil", out _));
        Assert.False(PluginInspector.TryBuildTargetFileName("a..b", out _));
        Assert.False(PluginInspector.TryBuildTargetFileName(".hidden", out _));
        Assert.False(PluginInspector.TryBuildTargetFileName("trailing.", out _));
        Assert.False(PluginInspector.TryBuildTargetFileName("bad/name", out _));
        Assert.False(PluginInspector.TryBuildTargetFileName("bad\\name", out _));
        Assert.False(PluginInspector.TryBuildTargetFileName(new string('A', 129), out _));
        Assert.True(PluginInspector.TryBuildTargetFileName("MyPlugin.Core", out string? fn));
        Assert.Equal("MyPlugin.Core.dll", fn);
    }

    [Theory]
    [InlineData("bytes=-0", 100, 416)]
    [InlineData("bytes=10-5", 100, 416)]
    [InlineData("bytes=100-120", 100, 416)]
    [InlineData("bytes=0-0", 0, 416)]
    [InlineData("bytes=-5", 0, 416)]
    [InlineData("bytes=abc-def", 100, 416)]
    [InlineData("bytes=0-99999999999999999999999", 100, 416)]
    [InlineData("bytes=0-10, 20-30", 100, 200)]
    [InlineData("items=0-5", 100, 200)]
    [InlineData("bytes=0-999", 100, 206)]
    [InlineData("bytes=-500", 100, 206)]
    [InlineData("bytes=99-", 100, 206)]
    public void HttpRange_BoundaryAndAdversarialHeaders_ReturnExpectedStatus(string header, long total, int expectedStatus)
    {
        HttpRangeSelection sel = HttpRange.Select(header, total);
        Assert.Equal(expectedStatus, sel.Status);
        if (expectedStatus == 416)
            Assert.Equal($"bytes */{total}", sel.ContentRangeHeader);
        if (expectedStatus == 206)
        {
            Assert.True(sel.Length > 0);
            Assert.True(sel.Start >= 0 && sel.End < total);
        }
    }

    [Fact]
    public void DangerZoneGate_PrecedenceOrderAndAllSubSwitches_Enforced()
    {
        // 1. 未鉴权优先 401
        var unauth = DangerZoneGate.EvaluateForPath("/control/danger/files/list", false, false, false, false, false, false, false, false, false);
        Assert.Equal(401, unauth.Status);

        // 2. 总开关关闭 404
        var masterOff = DangerZoneGate.EvaluateForPath("/control/danger/files/list", true, false, true, true, true, true, true, false, false);
        Assert.Equal(404, masterOff.Status);
        Assert.Equal(Localization.CodeDangerZoneDisabled, masterOff.Code);

        // 3. 非原生 TLS 403
        var noTls = DangerZoneGate.EvaluateForPath("/control/danger/files/list", true, true, true, true, true, true, true, false, false);
        Assert.Equal(403, noTls.Status);
        Assert.Equal(Localization.CodeDangerZoneTlsRequired, noTls.Code);

        // 4. 非 root Key 403
        var noRoot = DangerZoneGate.EvaluateForPath("/control/danger/files/list", true, true, true, true, true, true, true, true, false);
        Assert.Equal(403, noRoot.Status);
        Assert.Equal(Localization.CodeDangerZoneRootRequired, noRoot.Code);

        // 5. 各子开关独立隔离
        Assert.Equal(Localization.CodeDangerFilesDisabled,
            DangerZoneGate.EvaluateForPath("/control/danger/files/list", true, true, false, true, true, true, true, true, true).Code);
        Assert.Equal(Localization.CodeDangerTerminalDisabled,
            DangerZoneGate.EvaluateForPath("/control/danger/terminal/exec", true, true, true, false, true, true, true, true, true).Code);
        Assert.Equal(Localization.CodeDangerPluginsDisabled,
            DangerZoneGate.EvaluateForPath("/control/danger/plugins/inspect", true, true, true, true, true, false, true, true, true).Code);
        Assert.Equal(Localization.CodeDangerReplaysDisabled,
            DangerZoneGate.EvaluateForPath("/control/danger/replays/list", true, true, true, true, true, true, false, true, true).Code);
        Assert.True(DangerZoneGate.EvaluateForPath("/control/danger/audit/query", true, true, false, false, false, false, false, true, true).Allowed);
    }
}
