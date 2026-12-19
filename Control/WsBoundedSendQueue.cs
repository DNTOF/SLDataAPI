// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SLDataAPI.Control;

/// <summary>有界 WebSocket 发送队列的入队结果。</summary>
public enum WsEnqueueResult
{
    /// <summary>成功入队，已唤醒单写者。</summary>
    Enqueued = 0,
    /// <summary>队列已满，首次触发慢消费者熔断（调用方应异步断开连接）。</summary>
    QueueFullSlowConsumer = 1,
    /// <summary>队列已关闭（含已触发慢消费者后），本帧直接丢弃。</summary>
    Closed = 2,
}

/// <summary>
/// RFC 6455 服务器→客户端 WebSocket 帧编码工具（纯逻辑，无 Unity / LabAPI 依赖）。
/// </summary>
public static class WsFrameCodec
{
    private const string Rfc6455Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    /// <summary>RFC 6455 控制帧最大载荷长度（125 字节 = 2 字节关闭码 + 最多 123 字节 UTF-8 原因）。</summary>
    public const int MaxCloseReasonBytes = 123;

    /// <summary>RFC 6455 控制帧总载荷上限（125 字节）。</summary>
    public const int MaxControlPayloadBytes = 125;

    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>判断请求头是否为 WebSocket 升级请求（忽略头名大小写，按逗号词元精确匹配）。</summary>
    public static bool IsWebSocketUpgrade(IDictionary<string, string>? headers)
    {
        if (headers == null)
            return false;

        bool upgrade = TryGetHeaderIgnoreCase(headers, "Upgrade", out string up) &&
                       HeaderContainsToken(up, "websocket");
        bool connection = TryGetHeaderIgnoreCase(headers, "Connection", out string conn) &&
                          HeaderContainsToken(conn, "upgrade");
        return upgrade && connection;
    }

    /// <summary>
    /// 校验 RFC 6455 WebSocket 握手必需请求头：
    ///   - 必须为合法升级请求（<c>Upgrade: websocket</c> 与 <c>Connection: Upgrade</c>）；
    ///   - 若携带 <c>Sec-WebSocket-Version</c> 必须为 <c>13</c>；
    ///   - 必须携带合法非空 <c>Sec-WebSocket-Key</c>（不含空白/控制字符，Base64 解码为 16 字节）。
    /// </summary>
    public static bool TryValidateHandshakeHeaders(
        IDictionary<string, string>? headers,
        out string wsKey,
        out string errorMessage)
    {
        wsKey = "";
        errorMessage = "";

        if (!IsWebSocketUpgrade(headers))
        {
            errorMessage = SLDataAPI.Services.Localization.B(222);
            return false;
        }

        if (TryGetHeaderIgnoreCase(headers!, "Sec-WebSocket-Version", out string ver) &&
            !string.Equals(ver.Trim(), "13", StringComparison.Ordinal))
        {
            errorMessage = SLDataAPI.Services.Localization.B(33);
            return false;
        }

        if (!TryGetHeaderIgnoreCase(headers!, "Sec-WebSocket-Key", out string rawKey))
        {
            errorMessage = SLDataAPI.Services.Localization.B(224);
            return false;
        }

        string trimmedKey = rawKey.Trim();
        if (trimmedKey.Length == 0 || !IsValidSecWebSocketKey(trimmedKey))
        {
            errorMessage = SLDataAPI.Services.Localization.B(224);
            return false;
        }

        wsKey = trimmedKey;
        return true;
    }

    /// <summary>校验客户端发送的 RFC 6455 Close 状态码是否允许在线路上传输（§7.4.1）。</summary>
    public static bool IsValidClientCloseCode(int code)
    {
        if (code >= 3000 && code <= 4999)
            return true;
        return code is 1000 or 1001 or 1002 or 1003 or 1007 or 1008 or 1009 or 1010 or 1011;
    }

    /// <summary>构造应答客户端 Close 帧的合法响应帧（0 字节载荷原样回空，否则仅回传合法 2 字节关闭码）。</summary>
    public static byte[] EncodeCloseAckFrame(byte[]? clientClosePayload)
    {
        if (clientClosePayload == null || clientClosePayload.Length < 2)
            return EncodeFrame(0x8, Array.Empty<byte>());
        return EncodeFrame(0x8, new[] { clientClosePayload[0], clientClosePayload[1] });
    }

    /// <summary>严格 UTF-8 解码：含非法字节序列时返回 false（调用方按 1007 关闭连接）。</summary>
    public static bool TryDecodeUtf8Strict(byte[] bytes, out string text)
    {
        text = "";
        if (bytes == null || bytes.Length == 0)
            return true;
        try
        {
            text = StrictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool TryGetHeaderIgnoreCase(IDictionary<string, string> headers, string name, out string value)
    {
        if (headers.TryGetValue(name, out string? direct) && direct != null)
        {
            value = direct;
            return true;
        }
        foreach (var kv in headers)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
            {
                value = kv.Value;
                return true;
            }
        }
        value = "";
        return false;
    }

    private static bool HeaderContainsToken(string headerValue, string expectedToken)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
            return false;
        string[] parts = headerValue.Split(',');
        for (int i = 0; i < parts.Length; i++)
        {
            if (string.Equals(parts[i].Trim(), expectedToken, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsValidSecWebSocketKey(string key)
    {
        if (key.Length > 64)
            return false;
        for (int i = 0; i < key.Length; i++)
        {
            if (key[i] <= 0x20 || key[i] == 0x7F)
                return false;
        }
        try
        {
            byte[] decoded = Convert.FromBase64String(key);
            return decoded.Length == 16;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>按 RFC 6455 计算 Sec-WebSocket-Accept 握手响应值。</summary>
    public static string ComputeAcceptKey(string wsKey)
    {
        using SHA1 sha1 = SHA1.Create();
        return Convert.ToBase64String(sha1.ComputeHash(Encoding.ASCII.GetBytes(wsKey + Rfc6455Guid)));
    }

    /// <summary>写出 RFC 6455 HTTP/1.1 101 升级响应头并 flush。</summary>
    public static void WriteHandshakeResponse(Stream stream, string wsKey)
    {
        string accept = ComputeAcceptKey(wsKey);
        byte[] handshake = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n" +
            "\r\n");
        stream.Write(handshake, 0, handshake.Length);
        stream.Flush();
    }

    /// <summary>阻塞读满 count 字节；返回 -1 表示连接断开或读取异常。</summary>
    public static int ReadExact(Stream stream, byte[] buf, int count)
    {
        int off = 0;
        while (off < count)
        {
            int n;
            try { n = stream.Read(buf, off, count - off); }
            catch { return -1; }
            if (n <= 0) return -1;
            off += n;
        }
        return count;
    }

    /// <summary>编码无掩码服务器→客户端 WebSocket 帧。</summary>
    public static byte[] EncodeFrame(int opcode, byte[] payload)
    {
        payload ??= Array.Empty<byte>();
        byte[] header;
        int off;
        if (payload.Length < 126)
        {
            header = new byte[2];
            header[0] = (byte)(0x80 | opcode);
            header[1] = (byte)payload.Length;
            off = 2;
        }
        else if (payload.Length < 65536)
        {
            header = new byte[4];
            header[0] = (byte)(0x80 | opcode);
            header[1] = 126;
            header[2] = (byte)(payload.Length >> 8);
            header[3] = (byte)(payload.Length & 0xFF);
            off = 4;
        }
        else
        {
            header = new byte[10];
            header[0] = (byte)(0x80 | opcode);
            header[1] = 127;
            long l = payload.Length;
            for (int i = 0; i < 8; i++) header[9 - i] = (byte)(l >> (8 * i));
            off = 10;
        }

        byte[] full = new byte[off + payload.Length];
        Array.Copy(header, full, off);
        if (payload.Length > 0)
            Array.Copy(payload, 0, full, off, payload.Length);
        return full;
    }

    /// <summary>编码 WebSocket Close 帧（opcode 0x8），自动按 UTF-8 字符边界截断原因文本至 123 字节以内。</summary>
    public static byte[] EncodeCloseFrame(int closeCode, string? reason)
    {
        byte[] reasonBytes = TruncateUtf8Safe(reason ?? "", MaxCloseReasonBytes);
        byte[] payload = new byte[2 + reasonBytes.Length];
        payload[0] = (byte)((closeCode >> 8) & 0xFF);
        payload[1] = (byte)(closeCode & 0xFF);
        if (reasonBytes.Length > 0)
            Array.Copy(reasonBytes, 0, payload, 2, reasonBytes.Length);
        return EncodeFrame(0x8, payload);
    }

    /// <summary>解析无掩码服务器 Close 帧的关闭码与原因文本（供单测校验）。</summary>
    public static bool TryDecodeCloseFrame(byte[] frame, out int closeCode, out string reason)
    {
        closeCode = 0;
        reason = "";
        if (frame == null || frame.Length < 4)
            return false;
        if ((frame[0] & 0x0F) != 0x8)
            return false;
        int len = frame[1] & 0x7F;
        if (len < 2 || len >= 126 || frame.Length < 2 + len)
            return false;
        closeCode = (frame[2] << 8) | frame[3];
        reason = len > 2 ? Encoding.UTF8.GetString(frame, 4, len - 2) : "";
        return true;
    }

    private static byte[] TruncateUtf8Safe(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text) || maxBytes <= 0)
            return Array.Empty<byte>();
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
            return Encoding.UTF8.GetBytes(text);

        int used = 0;
        int end = 0;
        int i = 0;
        while (i < text.Length)
        {
            int charLen = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                charLen = 2;
            int bytes = Encoding.UTF8.GetByteCount(text.ToCharArray(i, charLen));
            if (used + bytes > maxBytes)
                break;
            used += bytes;
            i += charLen;
            end = i;
        }

        return end == 0 ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(text.Substring(0, end));
    }
}

/// <summary>入站 WebSocket 帧读取状态。</summary>
public enum WsInboundReadStatus
{
    Ok = 0,
    Eof = 1,
    ProtocolError = 2,
}

/// <summary>解析后的单帧 RFC 6455 入站 WebSocket 帧（纯逻辑，无 Socket / LabAPI 依赖）。</summary>
public readonly struct WsInboundFrame
{
    public WsInboundReadStatus Status { get; }
    public int Opcode { get; }
    public bool Fin { get; }
    public byte[] Payload { get; }
    public int ErrorCloseCode { get; }
    public string ErrorReason { get; }

    public WsInboundFrame(
        WsInboundReadStatus status,
        int opcode,
        bool fin,
        byte[] payload,
        int errorCloseCode,
        string errorReason)
    {
        Status = status;
        Opcode = opcode;
        Fin = fin;
        Payload = payload ?? Array.Empty<byte>();
        ErrorCloseCode = errorCloseCode;
        ErrorReason = errorReason ?? "";
    }

    public static WsInboundFrame Eof() =>
        new WsInboundFrame(WsInboundReadStatus.Eof, 0, false, Array.Empty<byte>(), 0, "");

    public static WsInboundFrame Error(int closeCode, string reason) =>
        new WsInboundFrame(WsInboundReadStatus.ProtocolError, 0, false, Array.Empty<byte>(), closeCode, reason);

    public static WsInboundFrame Frame(int opcode, bool fin, byte[] payload) =>
        new WsInboundFrame(WsInboundReadStatus.Ok, opcode, fin, payload, 0, "");
}

/// <summary>
/// RFC 6455 入站 WebSocket 帧解析器与文本消息重组器（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 强制校验：
///   - RSV 位必须为 0（1002）；
///   - 8 字节扩展长度最高位（bit 63）必须为 0，防有符号 64 位溢出引发负长度异常（1002）；
///   - 客户端入站帧必须带掩码 MASK=1（1002，RFC 6455 §5.1）；
///   - 未知/保留 opcode 一律拒绝（1002）；
///   - 控制帧（Close/Ping/Pong）不得分片（FIN 必须为 1）且载荷不得超过 125 字节（1002，RFC 6455 §5.5）；
///   - Close 帧载荷不得为 1 字节，状态码必须合法（1002），原因文本必须为合法 UTF-8（1007）；
///   - 数据帧超过 <paramref name="maxPayloadBytes"/> 在分配载荷前立即拒绝（1009）。
/// </summary>
public static class WsInboundFrameReader
{
    public static WsInboundFrame ReadFrame(Stream stream, int maxPayloadBytes, bool requireMasked = true)
    {
        var head = new byte[2];
        if (WsFrameCodec.ReadExact(stream, head, 2) < 2)
            return WsInboundFrame.Eof();

        int b0 = head[0];
        int b1 = head[1];
        int opcode = b0 & 0x0F;
        bool fin = (b0 & 0x80) != 0;
        bool rsv = (b0 & 0x70) != 0;
        bool masked = (b1 & 0x80) != 0;
        long len = b1 & 0x7F;

        if (len == 126)
        {
            var ext = new byte[2];
            if (WsFrameCodec.ReadExact(stream, ext, 2) < 2)
                return WsInboundFrame.Eof();
            len = (ext[0] << 8) | ext[1];
        }
        else if (len == 127)
        {
            var ext = new byte[8];
            if (WsFrameCodec.ReadExact(stream, ext, 8) < 8)
                return WsInboundFrame.Eof();
            // RFC 6455 §5.2：64 位扩展长度最高位必须为 0，防止有符号 long 溢出成负数绕过上限检查
            if ((ext[0] & 0x80) != 0)
                return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(33));
            len = 0;
            for (int i = 0; i < 8; i++)
                len = (len << 8) | ext[i];
        }

        if (rsv)
            return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(225));

        if (requireMasked && !masked)
            return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(33));

        bool isControl = (opcode & 0x08) != 0;
        if (isControl)
        {
            if (opcode is not (0x8 or 0x9 or 0xA))
                return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(229));
            if (!fin || len > WsFrameCodec.MaxControlPayloadBytes)
                return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(33));
        }
        else if (opcode is not (0x0 or 0x1 or 0x2))
        {
            return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(229));
        }

        if (len < 0 || len > maxPayloadBytes)
            return WsInboundFrame.Error(1009, SLDataAPI.Services.Localization.B(226));

        var mask = new byte[4];
        if (masked && WsFrameCodec.ReadExact(stream, mask, 4) < 4)
            return WsInboundFrame.Eof();

        var payload = len == 0 ? Array.Empty<byte>() : new byte[(int)len];
        if (payload.Length > 0 && WsFrameCodec.ReadExact(stream, payload, payload.Length) < payload.Length)
            return WsInboundFrame.Eof();

        if (masked && payload.Length > 0)
        {
            for (int i = 0; i < payload.Length; i++)
                payload[i] ^= mask[i & 3];
        }

        if (opcode == 0x8)
        {
            if (payload.Length == 1)
                return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(33));
            if (payload.Length >= 2)
            {
                int closeCode = (payload[0] << 8) | payload[1];
                if (!WsFrameCodec.IsValidClientCloseCode(closeCode))
                    return WsInboundFrame.Error(1002, SLDataAPI.Services.Localization.B(33));
                if (payload.Length > 2)
                {
                    byte[] reasonSlice = new byte[payload.Length - 2];
                    Array.Copy(payload, 2, reasonSlice, 0, reasonSlice.Length);
                    if (!WsFrameCodec.TryDecodeUtf8Strict(reasonSlice, out _))
                        return WsInboundFrame.Error(1007, SLDataAPI.Services.Localization.B(33));
                }
            }
        }

        return WsInboundFrame.Frame(opcode, fin, payload);
    }
}

/// <summary>WebSocket 文本分片重组结果。</summary>
public enum WsAssembleOutcome
{
    NeedMoreFragments = 0,
    MessageComplete = 1,
    Error = 2,
}

/// <summary>
/// 文本数据帧分片重组状态机：拒绝二进制帧（1003）、意外续帧（1002）、未完成分片期间插入新文本帧（1002）、
/// 累计超限（1009，追加前即拒）、超时滴流（1008）与非法 UTF-8 文本（1007）。
/// </summary>
public sealed class WsTextMessageAssembler
{
    private readonly int _maxMessageBytes;
    private readonly int _maxAssemblySeconds;
    private readonly Func<DateTime> _utcNow;
    private readonly List<byte> _fragments = new List<byte>(1024);
    private bool _inMessage;
    private DateTime _messageStartedUtc;

    public WsTextMessageAssembler(
        int maxMessageBytes,
        int maxAssemblySeconds,
        Func<DateTime>? utcNow = null)
    {
        _maxMessageBytes = maxMessageBytes;
        _maxAssemblySeconds = maxAssemblySeconds;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public WsAssembleOutcome AppendDataFrame(
        int opcode,
        bool fin,
        byte[] payload,
        out string completedText,
        out int errorCloseCode,
        out string errorReason)
    {
        completedText = "";
        errorCloseCode = 0;
        errorReason = "";
        payload ??= Array.Empty<byte>();

        if (opcode == 0x2)
        {
            errorCloseCode = 1003;
            errorReason = SLDataAPI.Services.Localization.B(227);
            return WsAssembleOutcome.Error;
        }

        if (opcode == 0x1)
        {
            // RFC 6455 §5.4：上一个分片消息尚未以 FIN=1 结束前，不得开启新的数据帧
            if (_inMessage)
            {
                errorCloseCode = 1002;
                errorReason = SLDataAPI.Services.Localization.B(228);
                return WsAssembleOutcome.Error;
            }
            _fragments.Clear();
            _inMessage = true;
            _messageStartedUtc = _utcNow();
        }
        else if (opcode == 0x0)
        {
            if (!_inMessage)
            {
                errorCloseCode = 1002;
                errorReason = SLDataAPI.Services.Localization.B(228);
                return WsAssembleOutcome.Error;
            }
        }
        else
        {
            errorCloseCode = 1002;
            errorReason = SLDataAPI.Services.Localization.B(229);
            return WsAssembleOutcome.Error;
        }

        if ((long)_fragments.Count + payload.Length > _maxMessageBytes)
        {
            _fragments.Clear();
            _inMessage = false;
            errorCloseCode = 1009;
            errorReason = SLDataAPI.Services.Localization.B(226);
            return WsAssembleOutcome.Error;
        }

        if (payload.Length > 0)
            _fragments.AddRange(payload);

        if ((_utcNow() - _messageStartedUtc).TotalSeconds > _maxAssemblySeconds)
        {
            _fragments.Clear();
            _inMessage = false;
            errorCloseCode = 1008;
            errorReason = SLDataAPI.Services.Localization.B(230);
            return WsAssembleOutcome.Error;
        }

        if (!fin)
            return WsAssembleOutcome.NeedMoreFragments;

        byte[] raw = _fragments.ToArray();
        _fragments.Clear();
        _inMessage = false;

        if (!WsFrameCodec.TryDecodeUtf8Strict(raw, out completedText))
        {
            errorCloseCode = 1007;
            errorReason = SLDataAPI.Services.Localization.B(33);
            return WsAssembleOutcome.Error;
        }

        return WsAssembleOutcome.MessageComplete;
    }
}

/// <summary>
/// 有界异步发送队列（多生产者非阻塞入队 + 单写者顺序消费，纯逻辑，无 Unity / LabAPI 依赖）。
///
/// 关键不变量：
///   - <see cref="TryEnqueue"/> 仅持极短内存锁做 O(1) 入队，绝不执行 I/O、绝不阻塞调用方（含 Unity 主线程）；
///   - 队列满时立即熔断为慢消费者态：标记关闭、丢弃积压普通帧、可选挂入终态 Close 帧，并返回
///     <see cref="WsEnqueueResult.QueueFullSlowConsumer"/>（仅首次满队返回，避免重复触发断开）；
///   - 关闭后所有后续入队立即返回 <see cref="WsEnqueueResult.Closed"/> 并直接丢弃；
///   - <see cref="RunWriterLoopAsync"/> 是唯一写者，严格按 FIFO 顺序写出普通帧，并在收尾时写出终态帧（若有）。
/// </summary>
public sealed class WsBoundedSendQueue<T>
{
    private readonly object _gate = new object();
    private readonly Queue<T> _queue;
    private readonly SemaphoreSlim _signal = new SemaphoreSlim(0, 1);
    private readonly int _capacity;
    private readonly bool _hasSlowConsumerTerminalItem;
    private readonly T _slowConsumerTerminalItem;

    private bool _signaled;
    private bool _closed;
    private bool _slowConsumerTriggered;
    private bool _hasTerminalItem;
    private bool _terminalDelivered;
    private T _terminalItem = default!;
    private long _droppedAfterClose;

    public WsBoundedSendQueue(
        int capacity,
        T slowConsumerTerminalItem = default!,
        bool hasSlowConsumerTerminalItem = false)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "队列容量必须大于 0");

        _capacity = capacity;
        _queue = new Queue<T>(Math.Min(capacity, 64));
        _slowConsumerTerminalItem = slowConsumerTerminalItem;
        _hasSlowConsumerTerminalItem = hasSlowConsumerTerminalItem;
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_gate)
                return _queue.Count;
        }
    }

    public bool IsClosed
    {
        get
        {
            lock (_gate)
                return _closed;
        }
    }

    public bool SlowConsumerTriggered
    {
        get
        {
            lock (_gate)
                return _slowConsumerTriggered;
        }
    }

    public long DroppedAfterCloseCount => Interlocked.Read(ref _droppedAfterClose);

    /// <summary>
    /// 非阻塞入队。队满时立即触发慢消费者熔断并返回 <see cref="WsEnqueueResult.QueueFullSlowConsumer"/>；
    /// 已关闭时直接丢弃并返回 <see cref="WsEnqueueResult.Closed"/>。
    /// </summary>
    public WsEnqueueResult TryEnqueue(T item)
    {
        lock (_gate)
        {
            if (_closed)
            {
                Interlocked.Increment(ref _droppedAfterClose);
                return WsEnqueueResult.Closed;
            }

            if (_queue.Count >= _capacity)
            {
                _closed = true;
                _slowConsumerTriggered = true;
                _queue.Clear();
                if (_hasSlowConsumerTerminalItem)
                {
                    _hasTerminalItem = true;
                    _terminalItem = _slowConsumerTerminalItem;
                }
                SignalUnlocked();
                return WsEnqueueResult.QueueFullSlowConsumer;
            }

            _queue.Enqueue(item);
            SignalUnlocked();
            return WsEnqueueResult.Enqueued;
        }
    }

    /// <summary>关闭队列（不附加终态帧）。仅首次关闭返回 true。</summary>
    public bool TryComplete(bool dropPending = true)
    {
        lock (_gate)
        {
            if (_closed)
                return false;
            _closed = true;
            if (dropPending)
                _queue.Clear();
            SignalUnlocked();
            return true;
        }
    }

    /// <summary>关闭队列并挂入终态帧（如 WS Close 帧），由单写者写出后退出循环。仅首次关闭返回 true。</summary>
    public bool TryCompleteWithTerminal(T terminalItem, bool dropPending = true)
    {
        lock (_gate)
        {
            if (_closed)
                return false;
            _closed = true;
            if (dropPending)
                _queue.Clear();
            _hasTerminalItem = true;
            _terminalItem = terminalItem;
            SignalUnlocked();
            return true;
        }
    }

    /// <summary>单写者尝试取出下一条待写帧；返回 false 且 <paramref name="completed"/>=true 表示队列已排空并终止。</summary>
    public bool TryDequeueNext(out T item, out bool completed)
    {
        lock (_gate)
        {
            if (_queue.Count > 0)
            {
                item = _queue.Dequeue();
                completed = false;
                return true;
            }

            if (_closed)
            {
                if (_hasTerminalItem && !_terminalDelivered)
                {
                    _terminalDelivered = true;
                    item = _terminalItem;
                    completed = false;
                    return true;
                }

                item = default!;
                completed = true;
                return false;
            }

            item = default!;
            completed = false;
            return false;
        }
    }

    /// <summary>
    /// 独立单写者异步消费循环：严格按 FIFO 顺序调用 <paramref name="writeItemAsync"/>，
    /// 遇写入异常自动关闭队列、丢弃剩余帧并退出。
    /// </summary>
    public async Task RunWriterLoopAsync(
        Func<T, CancellationToken, Task> writeItemAsync,
        Action<Exception>? onWriteError = null,
        CancellationToken ct = default)
    {
        if (writeItemAsync == null)
            throw new ArgumentNullException(nameof(writeItemAsync));

        while (true)
        {
            if (TryDequeueNext(out T item, out bool completed))
            {
                try
                {
                    await writeItemAsync(item, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    TryComplete(dropPending: true);
                    try { onWriteError?.Invoke(ex); } catch { /* 忽略回调异常 */ }
                    return;
                }
                continue;
            }

            if (completed)
                return;

            try
            {
                await _signal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryComplete(dropPending: true);
                return;
            }

            lock (_gate)
                _signaled = false;
        }
    }

    private void SignalUnlocked()
    {
        if (!_signaled)
        {
            _signaled = true;
            _signal.Release();
        }
    }
}
