// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// HTTP/1.x 与 WebSocket (RFC 6455) 协议解析边界与对抗性输入测试：
/// 覆盖畸形请求行/请求头、走私防御、Content-Length 异常、分块传输拒绝、截断请求体、
/// WS 握手校验、帧长度 64 位溢出防御、未掩码/保留位/非法 opcode/控制帧违规/关闭帧校验与分片重组。
/// </summary>
public class HttpAndWsProtocolBoundaryTests
{
    private sealed class ChunkedMemoryStream : MemoryStream
    {
        private readonly int _maxChunkSize;
        public ChunkedMemoryStream(byte[] data, int maxChunkSize) : base(data) => _maxChunkSize = maxChunkSize;

        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(count, _maxChunkSize));
    }

    private static byte[] BuildClientWsFrame(
        int opcode,
        bool fin,
        byte[] payload,
        bool masked = true,
        int rsvBits = 0,
        byte[]? maskKey = null,
        bool force127Length = false)
    {
        using var ms = new MemoryStream();
        byte b0 = (byte)((fin ? 0x80 : 0) | ((rsvBits & 0x7) << 4) | (opcode & 0x0F));
        ms.WriteByte(b0);

        byte maskBit = masked ? (byte)0x80 : (byte)0x00;
        if (!force127Length && payload.Length < 126)
        {
            ms.WriteByte((byte)(maskBit | payload.Length));
        }
        else if (!force127Length && payload.Length <= 65535)
        {
            ms.WriteByte((byte)(maskBit | 126));
            ms.WriteByte((byte)(payload.Length >> 8));
            ms.WriteByte((byte)(payload.Length & 0xFF));
        }
        else
        {
            ms.WriteByte((byte)(maskBit | 127));
            ulong len = (ulong)payload.Length;
            for (int shift = 56; shift >= 0; shift -= 8)
                ms.WriteByte((byte)((len >> shift) & 0xFF));
        }

        byte[] key = maskKey ?? new byte[] { 0x37, 0xFA, 0x21, 0x3D };
        if (masked)
            ms.Write(key, 0, 4);

        for (int i = 0; i < payload.Length; i++)
            ms.WriteByte(masked ? (byte)(payload[i] ^ key[i & 3]) : payload[i]);

        return ms.ToArray();
    }

    // ────────────── HTTP 请求头解析 ──────────────

    [Fact]
    public void HttpParser_ValidPostRequest_ParsesMethodPathQueryAndJoinsXff()
    {
        string raw =
            "POST /control/round?debug=1 HTTP/1.1\r\n" +
            "Host: 127.0.0.1:7778\r\n" +
            "Content-Length: 18\r\n" +
            "X-Forwarded-For: 203.0.113.1\r\n" +
            "X-Forwarded-For: 198.51.100.2\r\n" +
            "\r\n" +
            "{\"action\":\"start\"}";
        byte[] bytes = Encoding.ASCII.GetBytes(raw);
        int headEnd = HttpProtocolParser.FindHeaderEnd(bytes, bytes.Length);
        Assert.True(headEnd > 0);

        Assert.True(HttpProtocolParser.TryParseRequestHead(bytes, headEnd, out var head, out string err));
        Assert.Equal("", err);
        Assert.NotNull(head);
        Assert.Equal("POST", head!.Method);
        Assert.Equal("/control/round", head.Path);
        Assert.Equal("debug=1", head.Query);
        Assert.Equal("HTTP/1.1", head.HttpVersion);
        Assert.Equal("203.0.113.1, 198.51.100.2", head.Headers["X-Forwarded-For"]);
        Assert.False(head.HasDuplicateContentLength);
        Assert.False(head.HasTransferEncoding);
    }

    [Theory]
    [InlineData("GET /get_sl_data HTTP/1.1\nHost: a\r\n\r\n")] // 裸 LF 走私
    [InlineData("GET /get_sl_data HTTP/1.1\rHost: a\r\n\r\n")] // 裸 CR 走私
    [InlineData("GET /get_sl_data HTTP/1.1\r\nHost: a\0b\r\n\r\n")] // NUL 注入
    [InlineData("GET /get_sl_data HTTP/1.1\r\nHost: a\r\n folded: b\r\n\r\n")] // obs-fold 续行
    [InlineData("GET /get_sl_data HTTP/1.1\r\nContent-Length : 5\r\n\r\n")] // 冒号前空格（RFC 7230 §3.2.4）
    [InlineData("GET /get_sl_data HTTP/1.1\r\nBad Header: 1\r\n\r\n")] // 头名含空格
    [InlineData("GET /get_sl_data HTTP/1.1\r\nNoColonHeader\r\n\r\n")] // 缺冒号
    [InlineData("GET /get_sl_data\r\nHost: a\r\n\r\n")] // 缺少 HTTP 版本
    [InlineData("GET /get_sl_data HTTP/2.0\r\nHost: a\r\n\r\n")] // 不支持的版本
    [InlineData("GET /get_sl_data extra HTTP/1.1\r\nHost: a\r\n\r\n")] // 请求行多余空格
    [InlineData("GET http://evil.example/a HTTP/1.1\r\nHost: a\r\n\r\n")] // 非 '/' 起始路径
    [InlineData("BAD METHOD /a HTTP/1.1\r\nHost: a\r\n\r\n")] // 非法方法名
    public void HttpParser_MalformedAndSmuggledHeaders_Rejected(string raw)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(raw);
        int headEnd = HttpProtocolParser.FindHeaderEnd(bytes, bytes.Length);
        Assert.True(headEnd > 0);
        Assert.False(HttpProtocolParser.TryParseRequestHead(bytes, headEnd, out var head, out _));
        Assert.Null(head);
    }

    [Fact]
    public void HttpParser_ContentLengthAndTransferEncoding_RejectsAmbiguousAndInvalid()
    {
        // 分块传输一律拒绝（防止 CL/TE 走私与无界流）
        Assert.False(HttpProtocolParser.TryParseContentLength("10", false, hasTransferEncoding: true, 0, out _, out _));

        // 重复 Content-Length 一律拒绝
        Assert.False(HttpProtocolParser.TryParseContentLength("10", hasDuplicateContentLength: true, false, 0, out _, out _));

        // 缺 Content-Length 但携带尾随请求体字节 → 拒绝
        Assert.False(HttpProtocolParser.TryParseContentLength(null, false, false, trailingBytesInHeadBuffer: 4, out _, out _));

        // 缺 Content-Length 且无请求体 → 允许（长度 0）
        Assert.True(HttpProtocolParser.TryParseContentLength(null, false, false, trailingBytesInHeadBuffer: 0, out long zeroLen, out _));
        Assert.Equal(0, zeroLen);

        // 非纯 ASCII 数字拒绝
        foreach (string bad in new[] { "", "  ", "-5", "+5", "12abc", "12, 12", "0x10", "1.5" })
            Assert.False(HttpProtocolParser.TryParseContentLength(bad, false, false, 0, out _, out _));

        // 超长十进制数字溢出 long → 饱和为 long.MaxValue 供调用方返回 413
        Assert.True(HttpProtocolParser.TryParseContentLength("9999999999999999999999999999", false, false, 0, out long huge, out _));
        Assert.Equal(long.MaxValue, huge);
    }

    [Fact]
    public void HttpParser_ReadExactBody_HandlesPrefixedFragmentedTruncatedAndTimeout()
    {
        byte[] headAndPrefix = Encoding.UTF8.GetBytes("POST /x HTTP/1.1\r\nContent-Length: 10\r\n\r\nABCD");
        int headEnd = HttpProtocolParser.FindHeaderEnd(headAndPrefix, headAndPrefix.Length);

        // 正常：4 字节前缀 + 6 字节逐字节到达
        using (var tail = new ChunkedMemoryStream(Encoding.UTF8.GetBytes("EFGHIJ"), maxChunkSize: 1))
        {
            var status = HttpProtocolParser.ReadExactBody(
                tail, headAndPrefix, headEnd, headAndPrefix.Length, 10, enforceDeadline: false, null, out byte[] body);
            Assert.Equal(HttpBodyReadStatus.Ok, status);
            Assert.Equal("ABCDEFGHIJ", Encoding.UTF8.GetString(body));
        }

        // 截断：声明 10 字节但对端只发 7 字节就 EOF → 必须返回 Truncated
        using (var shortTail = new MemoryStream(Encoding.UTF8.GetBytes("EFG")))
        {
            var status = HttpProtocolParser.ReadExactBody(
                shortTail, headAndPrefix, headEnd, headAndPrefix.Length, 10, enforceDeadline: false, null, out byte[] body);
            Assert.Equal(HttpBodyReadStatus.Truncated, status);
            Assert.Empty(body);
        }

        // 超时：读取过程中触发截止时间
        using (var tail = new ChunkedMemoryStream(Encoding.UTF8.GetBytes("EFGHIJ"), maxChunkSize: 2))
        {
            var status = HttpProtocolParser.ReadExactBody(
                tail, headAndPrefix, headEnd, headAndPrefix.Length, 10, enforceDeadline: true, () => true, out _);
            Assert.Equal(HttpBodyReadStatus.TimedOut, status);
        }
    }

    [Theory]
    [InlineData("/control/round", true)]
    [InlineData("/control/adapted/com.example/act", true)]
    [InlineData("/control/round/", false)]
    [InlineData("/control//round", false)]
    [InlineData("/control/./round", false)]
    [InlineData("/control/a/../round", false)]
    [InlineData("/control\\round", false)]
    [InlineData("/control/%72ound", false)]
    [InlineData("/CONTROL/round", false)]
    [InlineData("/get_sl_data", false)]
    public void HttpParser_IsValidControlPath_EnforcesCanonicalForm(string path, bool expected)
    {
        Assert.Equal(expected, HttpProtocolParser.IsValidControlPath(path));
    }

    // ────────────── WebSocket 握手校验 ──────────────

    [Fact]
    public void WsHandshake_RejectsSpoofedTokensBadVersionAndBadKey()
    {
        Assert.False(WsFrameCodec.IsWebSocketUpgrade(null));

        // 子串仿冒不得通过（必须按逗号分词精确匹配）
        var spoofUpgrade = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Upgrade"] = "notwebsocket",
            ["Connection"] = "Upgrade",
        };
        Assert.False(WsFrameCodec.IsWebSocketUpgrade(spoofUpgrade));

        var spoofConnection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Upgrade"] = "websocket",
            ["Connection"] = "keep-alive, downgrade_upgrade",
        };
        Assert.False(WsFrameCodec.IsWebSocketUpgrade(spoofConnection));

        // 合法多值 Connection + 非法 Version (12)
        var badVersion = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Upgrade"] = "WebSocket",
            ["Connection"] = "keep-alive, Upgrade",
            ["Sec-WebSocket-Version"] = "12",
            ["Sec-WebSocket-Key"] = "dGhlIHNhbXBsZSBub25jZQ==",
        };
        Assert.True(WsFrameCodec.IsWebSocketUpgrade(badVersion));
        Assert.False(WsFrameCodec.TryValidateHandshakeHeaders(badVersion, out _, out _));

        // 非 16 字节 Base64 Key
        var shortKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Upgrade"] = "websocket",
            ["Connection"] = "Upgrade",
            ["Sec-WebSocket-Version"] = "13",
            ["Sec-WebSocket-Key"] = Convert.ToBase64String(new byte[8]),
        };
        Assert.False(WsFrameCodec.TryValidateHandshakeHeaders(shortKey, out _, out _));

        // 合法 RFC 6455 标准示例 Key
        var valid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["upgrade"] = "websocket",
            ["connection"] = "keep-alive, upgrade",
            ["sec-websocket-version"] = "13",
            ["sec-websocket-key"] = "dGhlIHNhbXBsZSBub25jZQ==",
        };
        Assert.True(WsFrameCodec.TryValidateHandshakeHeaders(valid, out string key, out string err));
        Assert.Equal("", err);
        Assert.Equal("dGhlIHNhbXBsZSBub25jZQ==", key);
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", WsFrameCodec.ComputeAcceptKey(key));
    }

    // ────────────── WebSocket 入站帧解析 ──────────────

    [Fact]
    public void WsInboundFrameReader_64BitLengthMsbSet_ReturnsProtocolError1002WithoutOverflow()
    {
        // len == 127 且 64 位扩展长度最高位为 1（0x8000000000000001）：曾可触发有符号 long 溢出成负数
        byte[] malicious =
        {
            0x81, // FIN=1, Text
            0xFF, // MASK=1, len=127
            0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01,
            0x01, 0x02, 0x03, 0x04, // mask
            0x41,
        };
        using var ms = new MemoryStream(malicious);
        WsInboundFrame frame = WsInboundFrameReader.ReadFrame(ms, maxPayloadBytes: 1024);
        Assert.Equal(WsInboundReadStatus.ProtocolError, frame.Status);
        Assert.Equal(1002, frame.ErrorCloseCode);
    }

    [Fact]
    public void WsInboundFrameReader_RejectsUnmaskedRsvUnknownOpcodeAndBadControlFrames()
    {
        // 未掩码客户端帧 → 1002
        using (var ms = new MemoryStream(BuildClientWsFrame(0x1, true, Encoding.UTF8.GetBytes("hi"), masked: false)))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1002, f.ErrorCloseCode);
        }

        // RSV 位非零 → 1002
        using (var ms = new MemoryStream(BuildClientWsFrame(0x1, true, Encoding.UTF8.GetBytes("hi"), rsvBits: 0x4)))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1002, f.ErrorCloseCode);
        }

        // 保留数据/控制 opcode → 1002
        foreach (int badOp in new[] { 0x3, 0x7, 0xB, 0xF })
        {
            using var ms = new MemoryStream(BuildClientWsFrame(badOp, true, Array.Empty<byte>()));
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1002, f.ErrorCloseCode);
        }

        // 分片控制帧（Ping FIN=0）→ 1002
        using (var ms = new MemoryStream(BuildClientWsFrame(0x9, fin: false, Encoding.UTF8.GetBytes("p"))))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1002, f.ErrorCloseCode);
        }

        // 超长控制帧（Ping 126 字节）→ 1002
        using (var ms = new MemoryStream(BuildClientWsFrame(0x9, fin: true, new byte[126])))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1002, f.ErrorCloseCode);
        }

        // 超长数据帧（> maxPayloadBytes）→ 在分配前直接返回 1009
        byte[] hugeHeader =
        {
            0x81, 0xFE, 0x10, 0x00, // 4096 bytes declared, no payload needed
        };
        using (var ms = new MemoryStream(hugeHeader))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, maxPayloadBytes: 512);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1009, f.ErrorCloseCode);
        }
    }

    [Fact]
    public void WsInboundFrameReader_ValidatesCloseFramePayloadStatusCodeAndUtf8()
    {
        // 1 字节 Close 载荷 → 1002
        using (var ms = new MemoryStream(BuildClientWsFrame(0x8, true, new byte[] { 0x03 })))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1002, f.ErrorCloseCode);
        }

        // 非法状态码（RFC 6455 §7.4.1 保留/越界码）→ 1002
        foreach (int badCode in new[] { 0, 999, 1004, 1005, 1006, 1015, 2999, 5000 })
        {
            byte[] payload = { (byte)(badCode >> 8), (byte)(badCode & 0xFF) };
            using var ms = new MemoryStream(BuildClientWsFrame(0x8, true, payload));
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1002, f.ErrorCloseCode);
        }

        // 非法 UTF-8 关闭原因 → 1007
        byte[] badUtf8Close = { 0x03, 0xE8, 0xFF, 0xFE }; // 1000 + invalid UTF-8
        using (var ms = new MemoryStream(BuildClientWsFrame(0x8, true, badUtf8Close)))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.ProtocolError, f.Status);
            Assert.Equal(1007, f.ErrorCloseCode);
        }

        // 合法 Close (1000 + UTF-8 原因) → Ok，并生成合规 Close Ack 帧
        byte[] goodClose = { 0x03, 0xE8, (byte)'o', (byte)'k' };
        using (var ms = new MemoryStream(BuildClientWsFrame(0x8, true, goodClose)))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.Ok, f.Status);
            Assert.Equal(0x8, f.Opcode);
            byte[] ack = WsFrameCodec.EncodeCloseAckFrame(f.Payload);
            Assert.Equal(new byte[] { 0x88, 0x02, 0x03, 0xE8 }, ack);
        }

        // 空载荷 Close → Ok，Ack 为空关闭帧
        using (var ms = new MemoryStream(BuildClientWsFrame(0x8, true, Array.Empty<byte>())))
        {
            var f = WsInboundFrameReader.ReadFrame(ms, 1024);
            Assert.Equal(WsInboundReadStatus.Ok, f.Status);
            Assert.Equal(new byte[] { 0x88, 0x00 }, WsFrameCodec.EncodeCloseAckFrame(f.Payload));
        }
    }

    [Fact]
    public void WsInboundFrameReader_PrematureEof_ReturnsEof()
    {
        byte[] full = BuildClientWsFrame(0x1, true, Encoding.UTF8.GetBytes("hello world"));
        // 截断到一半
        byte[] truncated = new byte[full.Length - 3];
        Array.Copy(full, truncated, truncated.Length);

        using var ms = new MemoryStream(truncated);
        var f = WsInboundFrameReader.ReadFrame(ms, 1024);
        Assert.Equal(WsInboundReadStatus.Eof, f.Status);
    }

    // ────────────── WebSocket 分片重组器 ──────────────

    [Fact]
    public void WsTextMessageAssembler_ReassemblesSplitMultiByteUtf8AcrossFragments()
    {
        // 中文字符 "你好" UTF-8 共 6 字节，故意在多字节码点中间切分
        byte[] utf8 = Encoding.UTF8.GetBytes("{\"msg\":\"你好\"}");
        byte[] part1 = new byte[9]; // 包含 "你" 的前 1 个字节
        byte[] part2 = new byte[utf8.Length - 9];
        Array.Copy(utf8, 0, part1, 0, part1.Length);
        Array.Copy(utf8, 9, part2, 0, part2.Length);

        var now = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var asm = new WsTextMessageAssembler(maxMessageBytes: 1024, maxAssemblySeconds: 15, () => now);

        Assert.Equal(WsAssembleOutcome.NeedMoreFragments,
            asm.AppendDataFrame(0x1, fin: false, part1, out _, out _, out _));
        Assert.Equal(WsAssembleOutcome.MessageComplete,
            asm.AppendDataFrame(0x0, fin: true, part2, out string text, out _, out _));
        Assert.Equal("{\"msg\":\"你好\"}", text);
    }

    [Fact]
    public void WsTextMessageAssembler_RejectsBinaryInterleavedUnexpectedOversizedTimeoutAndBadUtf8()
    {
        var now = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var asm = new WsTextMessageAssembler(maxMessageBytes: 16, maxAssemblySeconds: 10, () => now);

        // 二进制帧 → 1003
        Assert.Equal(WsAssembleOutcome.Error,
            asm.AppendDataFrame(0x2, fin: true, new byte[] { 1, 2 }, out _, out int code, out _));
        Assert.Equal(1003, code);

        // 意外续帧 → 1002
        Assert.Equal(WsAssembleOutcome.Error,
            asm.AppendDataFrame(0x0, fin: true, Encoding.UTF8.GetBytes("a"), out _, out code, out _));
        Assert.Equal(1002, code);

        // 分片未结束前插入新文本帧 → 1002
        Assert.Equal(WsAssembleOutcome.NeedMoreFragments,
            asm.AppendDataFrame(0x1, fin: false, Encoding.UTF8.GetBytes("abc"), out _, out _, out _));
        Assert.Equal(WsAssembleOutcome.Error,
            asm.AppendDataFrame(0x1, fin: true, Encoding.UTF8.GetBytes("def"), out _, out code, out _));
        Assert.Equal(1002, code);

        // 累计超限 → 1009
        var asmSize = new WsTextMessageAssembler(maxMessageBytes: 8, maxAssemblySeconds: 10, () => now);
        Assert.Equal(WsAssembleOutcome.NeedMoreFragments,
            asmSize.AppendDataFrame(0x1, fin: false, Encoding.UTF8.GetBytes("12345"), out _, out _, out _));
        Assert.Equal(WsAssembleOutcome.Error,
            asmSize.AppendDataFrame(0x0, fin: true, Encoding.UTF8.GetBytes("6789"), out _, out code, out _));
        Assert.Equal(1009, code);

        // 组装超时 → 1008
        var asmTimeout = new WsTextMessageAssembler(maxMessageBytes: 64, maxAssemblySeconds: 10, () => now);
        Assert.Equal(WsAssembleOutcome.NeedMoreFragments,
            asmTimeout.AppendDataFrame(0x1, fin: false, Encoding.UTF8.GetBytes("ab"), out _, out _, out _));
        now = now.AddSeconds(11);
        Assert.Equal(WsAssembleOutcome.Error,
            asmTimeout.AppendDataFrame(0x0, fin: true, Encoding.UTF8.GetBytes("cd"), out _, out code, out _));
        Assert.Equal(1008, code);

        // 非法 UTF-8 → 1007
        var asmUtf8 = new WsTextMessageAssembler(maxMessageBytes: 64, maxAssemblySeconds: 10, () => now);
        Assert.Equal(WsAssembleOutcome.Error,
            asmUtf8.AppendDataFrame(0x1, fin: true, new byte[] { 0xC0, 0xAF }, out _, out code, out _));
        Assert.Equal(1007, code);
    }
}
