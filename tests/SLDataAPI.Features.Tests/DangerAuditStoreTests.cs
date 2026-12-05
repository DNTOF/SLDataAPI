// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class DangerAuditStoreTests : IDisposable
{
    private readonly string _tempDir;

    public DangerAuditStoreTests()
    {
        Localization.SetLanguage("zh-CN");
        _tempDir = Path.Combine(Path.GetTempPath(), "sld_danger_audit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ResolveLogPath_HandlesDefaultRelativeAndAbsolutePaths()
    {
        string defaultPath = DangerAuditStore.ResolveLogPath("", _tempDir);
        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "danger-audit.log")), defaultPath);

        string relPath = DangerAuditStore.ResolveLogPath("sub/my-danger.jsonl", _tempDir);
        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "sub", "my-danger.jsonl")), relPath);

        string absTarget = Path.Combine(_tempDir, "abs", "custom-danger.log");
        string absPath = DangerAuditStore.ResolveLogPath(absTarget, _tempDir);
        Assert.Equal(Path.GetFullPath(absTarget), absPath);
    }

    [Theory]
    [InlineData(0, DangerAuditStore.DefaultMaxRecords)]
    [InlineData(-100, DangerAuditStore.DefaultMaxRecords)]
    [InlineData(1, 1)]
    [InlineData(5000, 5000)]
    [InlineData(10_000_000, 10_000_000)]
    [InlineData(50_000_000, 10_000_000)]
    public void ClampMaxRecords_AppliesDefaultAndUpperBound(int configured, int expected)
    {
        Assert.Equal(expected, DangerAuditStore.ClampMaxRecords(configured));
    }

    [Fact]
    public void ShouldAuditGateDenial_RecordsOnlyAuthenticated403Denials()
    {
        var unauth = DangerZoneGate.Evaluate(authenticated: false, dangerZoneEnabled: true, isNativeTls: true, isRoot: true);
        Assert.Equal(401, unauth.Status);
        Assert.False(DangerAuditStore.ShouldAuditGateDenial(unauth));

        var disabled = DangerZoneGate.Evaluate(authenticated: true, dangerZoneEnabled: false, isNativeTls: false, isRoot: false);
        Assert.Equal(404, disabled.Status);
        Assert.False(DangerAuditStore.ShouldAuditGateDenial(disabled));

        var noTls = DangerZoneGate.Evaluate(authenticated: true, dangerZoneEnabled: true, isNativeTls: false, isRoot: true);
        Assert.Equal(403, noTls.Status);
        Assert.Equal("danger_zone_tls_required", noTls.Code);
        Assert.True(DangerAuditStore.ShouldAuditGateDenial(noTls));

        var nonRoot = DangerZoneGate.Evaluate(authenticated: true, dangerZoneEnabled: true, isNativeTls: true, isRoot: false);
        Assert.Equal(403, nonRoot.Status);
        Assert.Equal("danger_zone_root_required", nonRoot.Code);
        Assert.True(DangerAuditStore.ShouldAuditGateDenial(nonRoot));

        var allowed = DangerZoneGate.Evaluate(authenticated: true, dangerZoneEnabled: true, isNativeTls: true, isRoot: true);
        Assert.True(allowed.Allowed);
        Assert.False(DangerAuditStore.ShouldAuditGateDenial(allowed));
    }

    [Fact]
    public void PrepareAuditBody_RedactsTerminalCommandsFilePayloadsBigFieldsAndSecrets()
    {
        // 终端命令脱敏
        string execBody = "{\"command\":\"curl -u alice:secretPass123 https://example.com -H 'X-SLDataAPI-Key: sld_root_TOPSECRET123'\"}";
        string preparedExec = DangerAuditStore.PrepareAuditBody("/control/danger/terminal/exec", execBody);
        Assert.DoesNotContain("secretPass123", preparedExec);
        Assert.DoesNotContain("sld_root_TOPSECRET123", preparedExec);
        Assert.Contains("alice:***", preparedExec);
        Assert.Contains("sld_***", preparedExec);

        // 文件写入 data_base64 折叠为长度标记
        string writeBody = "{\"path\":\"/tmp/a.bin\",\"data_base64\":\"SGVsbG8gV29ybGQ=\",\"overwrite\":true}";
        string preparedWrite = DangerAuditStore.PrepareAuditBody("/control/danger/files/write", writeBody);
        Assert.DoesNotContain("SGVsbG8gV29ybGQ=", preparedWrite);
        Assert.Contains("<base64 16 chars>", preparedWrite);

        string chunkBody = "{\"path\":\"/tmp/a.bin\",\"offset\":0,\"data_base64\":\"AAAA\",\"truncate\":false}";
        string preparedChunk = DangerAuditStore.PrepareAuditBody("/control/danger/files/write_chunk", chunkBody);
        Assert.DoesNotContain("\"AAAA\"", preparedChunk);
        Assert.Contains("<base64 4 chars>", preparedChunk);

        // 不可解析的 write 请求体不泄漏原始数据
        Assert.Equal("<unparsable body>", DangerAuditStore.PrepareAuditBody("/control/danger/files/write", "{not-json"));

        // 任意其他大字段同样折叠为长度标记
        string bigVal = new string('X', 5000);
        string bigBody = "{\"path\":\"/tmp/x\",\"extra\":\"" + bigVal + "\"}";
        string preparedBig = DangerAuditStore.PrepareAuditBody("/control/danger/files/stat", bigBody);
        Assert.DoesNotContain(bigVal, preparedBig);
        Assert.Contains("<text 5000 chars>", preparedBig);
    }

    [Fact]
    public void FormatJsonLine_EmitsExactSchemaAndSanitizesKeyId()
    {
        var utc = new DateTime(2026, 12, 5, 6, 30, 0, DateTimeKind.Utc);
        string line = DangerAuditStore.FormatJsonLine(new DangerAuditEntry
        {
            Utc = utc,
            KeyId = "sld_root_NeverWriteMe",
            Ip = "10.0.0.8",
            Endpoint = "/control/danger/files/read",
            Body = "{\"path\":\"/etc/hosts\"}",
            Success = true,
            Status = 200,
            Message = "ok",
        });

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("sld_root_NeverWriteMe", line);
        Assert.Contains($"\"utc\":\"{utc.ToString("o")}\"", line);

        JObject obj;
        using (var sr = new StringReader(line))
        using (var reader = new Newtonsoft.Json.JsonTextReader(sr) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None })
            obj = JObject.Load(reader);
        Assert.Equal(utc.ToString("o"), (string?)obj["utc"]);
        Assert.Equal("sld_***", (string?)obj["key_id"]);
        Assert.Equal("10.0.0.8", (string?)obj["ip"]);
        Assert.Equal("/control/danger/files/read", (string?)obj["endpoint"]);
        Assert.Equal("{\"path\":\"/etc/hosts\"}", (string?)obj["body"]);
        Assert.True((bool)obj["success"]!);
        Assert.Equal(200, (int)obj["status"]!);
        Assert.Equal("ok", (string?)obj["message"]);
    }

    [Fact]
    public void TryAppend_TracksLineCountAcrossInit_AndTrimsAtomicallyWhenExceedingCapByMoreThanTenPercent()
    {
        string logPath = Path.Combine(_tempDir, "danger-audit.log");
        var t0 = new DateTime(2026, 12, 5, 7, 0, 0, DateTimeKind.Utc);

        // 先写入 5 条并模拟重启后 Init 扫描计数
        var store1 = new DangerAuditStore(logPath, maxRecords: 10);
        Assert.Equal(0, store1.Init());
        for (int i = 1; i <= 5; i++)
        {
            Assert.True(store1.TryAppend(MakeEntry(t0.AddSeconds(i), i), out string? err), err);
        }
        Assert.Equal(5, store1.LineCount);

        // 重启后重新 Init，应识别既有 5 行
        var store2 = new DangerAuditStore(logPath, maxRecords: 10);
        Assert.Equal(5, store2.Init());
        Assert.Equal(5, store2.LineCount);

        // 追加至 11 条（cap=10，11 仅超过 10%，未“超过 10% 以上” -> 暂不重写）
        for (int i = 6; i <= 11; i++)
        {
            Assert.True(store2.TryAppend(MakeEntry(t0.AddSeconds(i), i), out string? err), err);
        }
        Assert.Equal(11, store2.LineCount);
        Assert.Equal(11, File.ReadAllLines(logPath).Count(l => !string.IsNullOrWhiteSpace(l)));

        // 追加第 12 条（超过 cap 20% > 10% -> 触发原子重写，只保留最新 10 条：3..12）
        Assert.True(store2.TryAppend(MakeEntry(t0.AddSeconds(12), 12), out string? trimErr), trimErr);
        Assert.Equal(10, store2.LineCount);
        Assert.False(File.Exists(logPath + ".tmp"));

        string[] remaining = File.ReadAllLines(logPath).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        Assert.Equal(10, remaining.Length);
        Assert.Equal("msg-3", (string?)JObject.Parse(remaining[0])["message"]);
        Assert.Equal("msg-12", (string?)JObject.Parse(remaining[9])["message"]);
    }

    [Fact]
    public void ExceedsTrimThreshold_ExactTenPercentBoundary()
    {
        Assert.False(DangerAuditStore.ExceedsTrimThreshold(100, 100));
        Assert.False(DangerAuditStore.ExceedsTrimThreshold(110, 100)); // 恰好 +10%，未超过 10%
        Assert.True(DangerAuditStore.ExceedsTrimThreshold(111, 100));  // +11%，触发裁剪

        Assert.False(DangerAuditStore.ExceedsTrimThreshold(110_000, 100_000));
        Assert.True(DangerAuditStore.ExceedsTrimThreshold(110_001, 100_000));
    }

    [Fact]
    public void TryAppend_WriteFailure_ReturnsFalseWithoutThrowing()
    {
        // 用已存在的目录路径充当文件路径，强制触发写入失败
        string badPath = Path.Combine(_tempDir, "dir_as_file");
        Directory.CreateDirectory(badPath);

        var store = new DangerAuditStore(badPath, maxRecords: 100);
        store.Init();

        bool ok = store.TryAppend(MakeEntry(DateTime.UtcNow, 1), out string? err);
        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    private static DangerAuditEntry MakeEntry(DateTime utc, int idx) =>
        new DangerAuditEntry
        {
            Utc = utc,
            KeyId = "root",
            Ip = "127.0.0.1",
            Endpoint = "/control/danger/files/stat",
            Body = "{\"path\":\"/tmp/f" + idx + "\"}",
            Success = true,
            Status = 200,
            Message = "msg-" + idx,
        };
}
