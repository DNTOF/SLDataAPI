// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SLDataAPI.Capture;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class CommandOutputCaptureRouterTests
{
    [Fact]
    public void IsolatesBySenderAndThread_IgnoresUnrelatedSendersAndBackgroundLogs()
    {
        var router = new CommandOutputCaptureRouter();
        var senderA = new object();
        var unrelatedSender = new object();

        using var sessionA = router.BeginSession(sender: senderA, threadIdOverride: 101);

        Assert.True(router.RecordSenderOutput(senderA, "reply-A-1"));
        Assert.True(router.RecordConsoleLog("log-A-1", threadIdOverride: 101));

        // 无关发送者与其它线程日志绝不混入
        Assert.False(router.RecordSenderOutput(unrelatedSender, "ra-admin-secret"));
        Assert.False(router.RecordConsoleLog("http-background-heartbeat", threadIdOverride: 202));
        Assert.False(router.RecordConsoleLog("voice-worker-frame", threadIdOverride: 303));

        Assert.True(router.RecordSenderOutput(senderA, "reply-A-2"));

        string captured = sessionA.Complete();
        Assert.Equal("reply-A-1" + Environment.NewLine + "log-A-1" + Environment.NewLine + "reply-A-2", captured);
        Assert.Equal(0, router.ActiveSessionCount);

        // 会话结束后再来的输出一律忽略
        Assert.False(router.RecordSenderOutput(senderA, "late-reply"));
        Assert.False(router.RecordConsoleLog("late-log", threadIdOverride: 101));
    }

    [Fact]
    public void OutOfOrderCompletion_DoesNotCrossTalkBetweenConcurrentSessions()
    {
        var router = new CommandOutputCaptureRouter();
        var senderA = new object();
        var senderB = new object();

        var sessionA = router.BeginSession(sender: senderA, threadIdOverride: 10);
        var sessionB = router.BeginSession(sender: senderB, threadIdOverride: 20);

        router.RecordSenderOutput(senderA, "A-1");
        router.RecordConsoleLog("A-log", threadIdOverride: 10);
        router.RecordSenderOutput(senderB, "B-1");
        router.RecordConsoleLog("B-log", threadIdOverride: 20);

        // 先结束早开启的 sessionA，不能弹走 sessionB 的缓冲
        string outA = sessionA.Complete();
        Assert.Equal("A-1" + Environment.NewLine + "A-log", outA);
        Assert.Equal(1, router.ActiveSessionCount);

        router.RecordSenderOutput(senderB, "B-2");
        Assert.False(router.RecordSenderOutput(senderA, "A-after-close"));

        string outB = sessionB.Complete();
        Assert.Equal("B-1" + Environment.NewLine + "B-log" + Environment.NewLine + "B-2", outB);
        Assert.Equal(0, router.ActiveSessionCount);
    }

    [Fact]
    public void SameThreadNestedSessions_RouteToInnermostSession()
    {
        var router = new CommandOutputCaptureRouter();
        var outerSender = new object();
        var innerSender = new object();

        using var outer = router.BeginSession(outerSender, threadIdOverride: 55);
        router.RecordConsoleLog("outer-before", threadIdOverride: 55);

        using (var inner = router.BeginSession(innerSender, threadIdOverride: 55))
        {
            router.RecordConsoleLog("inner-log", threadIdOverride: 55);
            router.RecordSenderOutput(innerSender, "inner-reply");
            router.RecordSenderOutput(outerSender, "outer-direct-reply");
            Assert.Equal("inner-log" + Environment.NewLine + "inner-reply", inner.Complete());
        }

        router.RecordConsoleLog("outer-after", threadIdOverride: 55);
        Assert.Equal(
            "outer-before" + Environment.NewLine + "outer-direct-reply" + Environment.NewLine + "outer-after",
            outer.Complete());
        Assert.Equal(0, router.ActiveSessionCount);
    }

    [Fact]
    public void MaxCharsCap_TruncatesExcessOutputSafely()
    {
        var router = new CommandOutputCaptureRouter();
        var sender = new object();

        using var session = router.BeginSession(sender, threadIdOverride: 77, maxChars: 12);
        router.RecordSenderOutput(sender, "12345");
        router.RecordSenderOutput(sender, "abcdefghijklmno");
        router.RecordSenderOutput(sender, "ignored");

        string captured = session.Complete();
        Assert.True(session.IsTruncated);
        Assert.True(captured.Length <= 12);
    }

    [Fact]
    public async Task ParallelSessionsWithBackgroundNoise_ZeroCrossTalk()
    {
        var router = new CommandOutputCaptureRouter();
        using var cts = new CancellationTokenSource();

        // 持续制造无关控制台与发送者噪音的后台任务
        var noiseTask = Task.Run(() =>
        {
            var noiseSender = new object();
            while (!cts.IsCancellationRequested)
            {
                router.RecordConsoleLog("NOISE_CONSOLE_LINE");
                router.RecordSenderOutput(noiseSender, "NOISE_SENDER_LINE");
            }
        });

        try
        {
            var workers = Enumerable.Range(0, 12).Select(workerId => Task.Run(() =>
            {
                for (int iter = 0; iter < 30; iter++)
                {
                    var sender = new object();
                    string tag = $"W{workerId}-I{iter}";
                    using var session = router.BeginSession(sender);
                    router.RecordSenderOutput(sender, tag + ":S1");
                    router.RecordConsoleLog(tag + ":C1");
                    Thread.Yield();
                    router.RecordSenderOutput(sender, tag + ":S2");
                    string output = session.Complete();

                    string[] lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                    Assert.Equal(new[] { tag + ":S1", tag + ":C1", tag + ":S2" }, lines);
                }
            })).ToArray();

            await Task.WhenAll(workers);
        }
        finally
        {
            cts.Cancel();
            await noiseTask;
        }

        Assert.Equal(0, router.ActiveSessionCount);
    }
}
