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

    /// <summary>判断请求头是否为 WebSocket 升级请求。</summary>
    public static bool IsWebSocketUpgrade(IDictionary<string, string> headers)
    {
        bool upgrade = headers.TryGetValue("Upgrade", out string? up) &&
                       up != null &&
                       up.IndexOf("websocket", StringComparison.OrdinalIgnoreCase) >= 0;
        bool connection = headers.TryGetValue("Connection", out string? conn) &&
                          conn != null &&
                          conn.IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) >= 0;
        return upgrade && connection;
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
