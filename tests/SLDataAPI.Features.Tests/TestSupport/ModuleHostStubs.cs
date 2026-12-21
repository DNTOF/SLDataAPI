// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;

namespace LabApi.Features.Wrappers
{
    public class Player { }
}

namespace SLDataAPI
{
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
    }
}

namespace SLDataAPI.Services
{
    /// <summary>
    /// 测试用主线程派发桩：直接同步执行委托，并支持按需注入超时/异常用于桥接失败路径单测。
    /// </summary>
    public static class MainThreadExecutor
    {
        public static Func<Exception?>? NextErrorFactory { get; set; }

        public static T RunOnMainThread<T>(Func<T> func, out Exception error, int timeoutMs = 5000)
        {
            _ = timeoutMs;
            Exception? injected = NextErrorFactory?.Invoke();
            if (injected != null)
            {
                error = injected;
                return default!;
            }
            try
            {
                error = null!;
                return func();
            }
            catch (Exception ex)
            {
                error = ex;
                return default!;
            }
        }
    }
}

namespace SLDataAPI.Integrations
{
    /// <summary>
    /// 测试用外部插件注册表桩（避免跨测试套件重复链接 Integrations/PluginEndpointRegistry.cs）。
    /// </summary>
    public static class PluginEndpointRegistry
    {
        public const int RouteTimeoutMs = 3000;

        public static Func<string, bool>? TryGetOverride { get; set; }
        public static Func<string, string, string?, (int status, string json)>? HandleRouteOverride { get; set; }

        public static void ResetStubOverrides()
        {
            TryGetOverride = null;
            HandleRouteOverride = null;
        }

        public static bool TryGet(string id, out object? info)
        {
            info = null;
            return TryGetOverride != null && TryGetOverride(id);
        }

        public static (int status, string? json) HandleActionOnMainThread(
            string pluginId,
            string actionName,
            string bodyJson,
            string actor,
            string transport)
        {
            _ = pluginId;
            _ = actionName;
            _ = bodyJson;
            _ = actor;
            _ = transport;
            return (0, null);
        }

        public static (int status, string json) HandleRouteOnMainThread(string pluginId, string routePath, string? query = null)
        {
            if (HandleRouteOverride != null)
                return HandleRouteOverride(pluginId, routePath, query);
            return (0, "");
        }
    }
}
