// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace SLDataAPI.Capture;

/// <summary>
/// 远程命令输出捕获路由器（纯逻辑，无 Harmony / Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 隔离规则：
///   1. 每个命令执行会话拥有独立 <see cref="CommandCaptureSession"/> 与独立缓冲区；
///   2. <c>CommandSender.Respond / Print</c> 仅路由至按引用相等（<see cref="object.ReferenceEquals"/>）
///      绑定了该发送者实例的活跃会话，其它玩家、本地控制台或并发会话的发送者输出绝不混入；
///   3. <c>ServerConsole.AddLog</c> 无发送者参数，仅路由至当前执行线程（<c>ThreadId</c>）上处于活跃态的最内层会话，
///      其它线程产生的后台日志或窗口外日志一律忽略；
///   4. 会话结束按自身句柄摘除（支持乱序结束与同线程嵌套），并发执行绝不串号；单会话带最大字符上限防内存膨胀。
/// </summary>
public sealed class CommandOutputCaptureRouter
{
    public const int DefaultMaxCharsPerSession = 256 * 1024;

    private sealed class ObjectReferenceEqualityComparer : IEqualityComparer<object>
    {
        public static readonly ObjectReferenceEqualityComparer Instance = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }

    internal sealed class SessionState
    {
        public long Id;
        public int ThreadId;
        public object? Sender;
        public int MaxChars;
        public StringBuilder Buffer = new();
        public bool Truncated;
        public bool Completed;
    }

    private readonly object _gate = new();
    private readonly Dictionary<int, List<SessionState>> _byThread = new();
    private readonly Dictionary<object, List<SessionState>> _bySender = new(ObjectReferenceEqualityComparer.Instance);
    private long _nextSessionId;

    /// <summary>当前活跃会话数（供诊断与单元测试断言）。</summary>
    public int ActiveSessionCount
    {
        get
        {
            lock (_gate)
            {
                int total = 0;
                foreach (var list in _byThread.Values)
                    total += list.Count;
                return total;
            }
        }
    }

    /// <summary>
    /// 启动一个隔离的命令输出捕获会话，绑定到指定 <paramref name="sender"/>（可空）与执行线程。
    /// 调用方应在命令执行结束后调用 <see cref="CommandCaptureSession.Complete"/> 或释放该作用域。
    /// </summary>
    public CommandCaptureSession BeginSession(
        object? sender = null,
        int? threadIdOverride = null,
        int maxChars = DefaultMaxCharsPerSession)
    {
        int tid = threadIdOverride ?? Environment.CurrentManagedThreadId;
        int cap = maxChars <= 0 ? DefaultMaxCharsPerSession : maxChars;
        var state = new SessionState
        {
            Id = Interlocked.Increment(ref _nextSessionId),
            ThreadId = tid,
            Sender = sender,
            MaxChars = cap,
        };

        lock (_gate)
        {
            if (!_byThread.TryGetValue(tid, out var threadList))
            {
                threadList = new List<SessionState>(2);
                _byThread[tid] = threadList;
            }
            threadList.Add(state);

            if (sender != null)
            {
                if (!_bySender.TryGetValue(sender, out var senderList))
                {
                    senderList = new List<SessionState>(1);
                    _bySender[sender] = senderList;
                }
                senderList.Add(state);
            }
        }

        return new CommandCaptureSession(this, state);
    }

    /// <summary>
    /// 路由一条来自 <c>CommandSender.Respond / Print</c> 的消息：仅写入按引用绑定了 <paramref name="sender"/> 的活跃会话。
    /// 未绑定发送者（无关玩家、本地控制台或已结束会话）直接忽略并返回 <c>false</c>。
    /// </summary>
    public bool RecordSenderOutput(object? sender, string? message)
    {
        if (sender == null || message == null)
            return false;

        lock (_gate)
        {
            if (!_bySender.TryGetValue(sender, out var list) || list.Count == 0)
                return false;

            SessionState target = list[list.Count - 1];
            if (target.Completed)
                return false;

            AppendBounded(target, message);
            return true;
        }
    }

    /// <summary>
    /// 路由一条来自 <c>ServerConsole.AddLog</c> 的控制台输出：仅写入当前执行线程的最内层活跃会话。
    /// 非捕获线程（后台任务、HTTP 线程、定时器等）或捕获窗口之外的日志直接忽略并返回 <c>false</c>。
    /// </summary>
    public bool RecordConsoleLog(string? message, int? threadIdOverride = null)
    {
        if (message == null)
            return false;

        int tid = threadIdOverride ?? Environment.CurrentManagedThreadId;
        lock (_gate)
        {
            if (!_byThread.TryGetValue(tid, out var list) || list.Count == 0)
                return false;

            SessionState target = list[list.Count - 1];
            if (target.Completed)
                return false;

            AppendBounded(target, message);
            return true;
        }
    }

    /// <summary>清空全部活跃会话（停服 / 卸载兜底）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            foreach (var list in _byThread.Values)
            {
                for (int i = 0; i < list.Count; i++)
                    list[i].Completed = true;
            }
            _byThread.Clear();
            _bySender.Clear();
        }
    }

    internal string CompleteSession(SessionState state)
    {
        lock (_gate)
        {
            if (state.Completed)
                return state.Buffer.ToString().TrimEnd('\r', '\n');

            state.Completed = true;

            if (_byThread.TryGetValue(state.ThreadId, out var threadList))
            {
                threadList.Remove(state);
                if (threadList.Count == 0)
                    _byThread.Remove(state.ThreadId);
            }

            if (state.Sender != null && _bySender.TryGetValue(state.Sender, out var senderList))
            {
                senderList.Remove(state);
                if (senderList.Count == 0)
                    _bySender.Remove(state.Sender);
            }

            return state.Buffer.ToString().TrimEnd('\r', '\n');
        }
    }

    private static void AppendBounded(SessionState state, string message)
    {
        if (state.Truncated)
            return;

        int remaining = state.MaxChars - state.Buffer.Length;
        if (remaining <= 0)
        {
            state.Truncated = true;
            return;
        }

        if (message.Length + Environment.NewLine.Length <= remaining)
        {
            state.Buffer.AppendLine(message);
        }
        else
        {
            int take = Math.Min(remaining, message.Length);
            if (take > 0)
                state.Buffer.Append(message, 0, take);
            state.Truncated = true;
        }
    }
}

/// <summary>单次远程命令输出捕获会话句柄（幂等结束，释放时自动摘除注册防泄漏）。</summary>
public sealed class CommandCaptureSession : IDisposable
{
    private readonly CommandOutputCaptureRouter _router;
    private readonly CommandOutputCaptureRouter.SessionState _state;

    internal CommandCaptureSession(CommandOutputCaptureRouter router, CommandOutputCaptureRouter.SessionState state)
    {
        _router = router;
        _state = state;
    }

    /// <summary>会话单调递增标识。</summary>
    public long SessionId => _state.Id;

    /// <summary>是否因输出超出单会话字符上限而被截断。</summary>
    public bool IsTruncated => _state.Truncated;

    /// <summary>结束本会话并取回仅属于本次命令执行上下文的输出（重复调用幂等返回同一文本）。</summary>
    public string Complete() => _router.CompleteSession(_state);

    public void Dispose()
    {
        _router.CompleteSession(_state);
    }
}
