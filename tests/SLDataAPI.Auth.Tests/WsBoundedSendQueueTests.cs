// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SLDataAPI.Control;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// H-2 回归测试：WsBoundedSendQueue 有界异步发送队列与单写者循环（非阻塞入队、满队慢消费者、顺序保持、关闭后丢弃、Close 帧编码）。
/// </summary>
public sealed class WsBoundedSendQueueTests
{
    [Fact]
    public async Task Enqueue_NeverBlocksCaller_EvenWhenWriterIsStalledOnSlowIo()
    {
        var writerStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWriter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] slowCloseFrame = WsFrameCodec.EncodeCloseFrame(1013, "Slow consumer");

        var queue = new WsBoundedSendQueue<byte[]>(
            capacity: 4,
            slowConsumerTerminalItem: slowCloseFrame,
            hasSlowConsumerTerminalItem: true);

        var written = new List<byte[]>();
        Task writerTask = Task.Run(() => queue.RunWriterLoopAsync(async (frame, _) =>
        {
            written.Add(frame);
            if (written.Count == 1)
            {
                writerStarted.TrySetResult(true);
                await releaseWriter.Task.ConfigureAwait(false);
            }
        }));

        // 第一帧立即被写者取走并卡在慢 I/O 上
        Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue(new byte[] { 1 }));
        Assert.True(await Task.WhenAny(writerStarted.Task, Task.Delay(3000)) == writerStarted.Task);

        // 写者阻塞期间，连续非阻塞入队直到填满容量并触发满队，耗时必须在毫秒级
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 4; i++)
            Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue(new byte[] { (byte)(i + 2) }));

        // 第 5 条（容量=4）立即触发慢消费者，绝不阻塞
        Assert.Equal(WsEnqueueResult.QueueFullSlowConsumer, queue.TryEnqueue(new byte[] { 99 }));
        // 后续入队全部直接丢弃，不重复触发慢消费者
        Assert.Equal(WsEnqueueResult.Closed, queue.TryEnqueue(new byte[] { 100 }));
        Assert.Equal(WsEnqueueResult.Closed, queue.TryEnqueue(new byte[] { 101 }));
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 500, $"非阻塞入队耗时过长: {sw.ElapsedMilliseconds}ms");
        Assert.True(queue.SlowConsumerTriggered);
        Assert.True(queue.IsClosed);
        Assert.Equal(0, queue.Count);
        Assert.Equal(2, queue.DroppedAfterCloseCount);

        // 放行慢 I/O 后，写者应跳过被丢弃的积压帧，直接写出 1013 Close 终态帧并干净退出
        releaseWriter.TrySetResult(true);
        Assert.True(await Task.WhenAny(writerTask, Task.Delay(3000)) == writerTask);

        Assert.Equal(2, written.Count);
        Assert.Equal(new byte[] { 1 }, written[0]);
        Assert.True(WsFrameCodec.TryDecodeCloseFrame(written[1], out int closeCode, out string reason));
        Assert.Equal(1013, closeCode);
        Assert.Equal("Slow consumer", reason);
    }

    [Fact]
    public async Task SingleWriter_PreservesStrictFifoOrder_UnderSequentialAndConcurrentProducers()
    {
        var queue = new WsBoundedSendQueue<int>(capacity: 512);
        var received = new List<int>();
        int concurrentWriters = 0;
        int maxConcurrentWriters = 0;

        Task writerTask = Task.Run(() => queue.RunWriterLoopAsync(async (item, _) =>
        {
            int active = Interlocked.Increment(ref concurrentWriters);
            if (active > maxConcurrentWriters)
                Interlocked.Exchange(ref maxConcurrentWriters, active);
            try
            {
                await Task.Yield();
                received.Add(item);
            }
            finally
            {
                Interlocked.Decrement(ref concurrentWriters);
            }
        }));

        for (int i = 0; i < 200; i++)
            Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue(i));

        Assert.True(queue.TryComplete(dropPending: false));
        Assert.True(await Task.WhenAny(writerTask, Task.Delay(5000)) == writerTask);

        Assert.Equal(1, maxConcurrentWriters);
        Assert.Equal(Enumerable.Range(0, 200).ToArray(), received.ToArray());
    }

    [Fact]
    public async Task ClosedQueue_DropsSubsequentEnqueues_AndDeliversTerminalCloseFrameOnce()
    {
        var queue = new WsBoundedSendQueue<string>(capacity: 16);
        var received = new List<string>();

        Task writerTask = Task.Run(() => queue.RunWriterLoopAsync((item, _) =>
        {
            received.Add(item);
            return Task.CompletedTask;
        }));

        Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue("a"));
        Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue("b"));
        Assert.True(queue.TryCompleteWithTerminal("CLOSE:1008", dropPending: false));
        // 重复关闭返回 false，不覆盖终态帧
        Assert.False(queue.TryCompleteWithTerminal("CLOSE:1000", dropPending: true));

        // 关闭后继续入队一律丢弃
        Assert.Equal(WsEnqueueResult.Closed, queue.TryEnqueue("c"));
        Assert.Equal(WsEnqueueResult.Closed, queue.TryEnqueue("d"));
        Assert.Equal(2, queue.DroppedAfterCloseCount);

        Assert.True(await Task.WhenAny(writerTask, Task.Delay(3000)) == writerTask);
        Assert.Equal(new[] { "a", "b", "CLOSE:1008" }, received.ToArray());
    }

    [Fact]
    public async Task WriteError_AutoClosesQueueAndDropsRemainingFrames()
    {
        var queue = new WsBoundedSendQueue<int>(capacity: 16);
        Exception? captured = null;

        Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue(1));
        Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue(2));
        Assert.Equal(WsEnqueueResult.Enqueued, queue.TryEnqueue(3));

        await queue.RunWriterLoopAsync(
            (item, _) => item == 2
                ? Task.FromException(new InvalidOperationException("socket broken"))
                : Task.CompletedTask,
            onWriteError: ex => captured = ex);

        Assert.NotNull(captured);
        Assert.True(queue.IsClosed);
        Assert.Equal(0, queue.Count);
        Assert.Equal(WsEnqueueResult.Closed, queue.TryEnqueue(4));
    }

    [Fact]
    public void CloseFrameCodec_TruncatesLongUtf8ReasonSafelyWithinRfcLimit()
    {
        string longChinese = new string('慢', 80); // 240 UTF-8 字节 > 123 字节上限
        byte[] frame = WsFrameCodec.EncodeCloseFrame(1013, longChinese);

        Assert.True(WsFrameCodec.TryDecodeCloseFrame(frame, out int code, out string reason));
        Assert.Equal(1013, code);
        Assert.True(Encoding.UTF8.GetByteCount(reason) <= WsFrameCodec.MaxCloseReasonBytes);
        Assert.True(reason.Length > 0);
        // 确认未截断产生 U+FFFD 替换字符
        Assert.DoesNotContain('\uFFFD', reason);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WsBoundedSendQueue<int>(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WsBoundedSendQueue<int>(-5));
    }
}
