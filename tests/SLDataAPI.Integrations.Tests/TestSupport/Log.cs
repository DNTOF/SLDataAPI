// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Concurrent;

namespace SLDataAPI;

/// <summary>
/// 测试用日志门面：与插件内 Log 同名同签名，但不依赖 LabAPI Logger，只把消息记到内存里供断言。
/// </summary>
public static class Log
{
    public static readonly ConcurrentQueue<(string Level, string Message)> Entries = new();

    public static void Debug(string message) => Entries.Enqueue(("debug", message));
    public static void Info(string message) => Entries.Enqueue(("info", message));
    public static void Warn(string message) => Entries.Enqueue(("warn", message));
    public static void Error(string message) => Entries.Enqueue(("error", message));

    public static void Clear()
    {
        while (Entries.TryDequeue(out _)) { }
    }

    public static bool Contains(string level, string fragment) =>
        Entries.Any(e => e.Level == level && e.Message.Contains(fragment, StringComparison.Ordinal));
}
