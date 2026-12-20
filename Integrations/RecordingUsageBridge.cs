// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Integrations;

/// <summary>
/// 录音目录占用状态的可选桥接（EchoExpress → SLDataAPI，单向推送）。
/// 设计：EchoExpress 保持独立项目，只在扫描完成后把「录音目录占用状态」交给本类缓存；
/// SLDataAPI 的 /control/logs/status 读取缓存的 <c>recordings</c> 对象，并在状态跃迁（超限 / 恢复）时
/// 通过 <see cref="Changed"/> 事件向 /ws/control 会话推送 <c>recordings.size_warning</c>。
/// 未安装 EchoExpress（从未发布）时缓存为空：/control/logs/status 不含 <c>recordings</c> 字段，行为与此前完全一致。
/// 安全：只接受已注册为 <see cref="PluginId"/> 的插件发布；载荷限长并重新按固定四字段构造（不透传任意内容）；
/// 订阅者异常逐个隔离；调用方线程不会被阻塞（仅更新缓存并触发回调）。
/// </summary>
public static class RecordingUsageBridge
{
    public const string PluginId = "echoexpress";
    public const string WsEventName = "recordings.size_warning";
    public const string TransitionNone = "none";
    public const string TransitionExceeded = "exceeded";
    public const string TransitionRecovered = "recovered";
    public const int MaxPayloadChars = 1024;

    private static readonly object Gate = new object();
    private static JObject? _latest;
    private static long _generation;

    /// <summary>状态跃迁（Exceeded / Recovered）时触发：参数为规整后的载荷副本。订阅者异常被隔离。</summary>
    public static event Action<JObject>? Changed;

    /// <summary>当前缓存的录音占用状态副本（未发布或已清除时返回 null）。</summary>
    public static JObject? GetLatest()
    {
        lock (Gate)
            return _latest == null ? null : (JObject)_latest.DeepClone();
    }

    /// <summary>缓存状态是否处于超限（用于新会话建连后的补推判断）。</summary>
    public static bool TryGetExceeded(out JObject? payload)
    {
        payload = null;
        lock (Gate)
        {
            if (_latest == null || _latest["exceeded"]?.Value<bool>() != true)
                return false;
            payload = (JObject)_latest.DeepClone();
            return true;
        }
    }

    /// <summary>
    /// 发布一次录音占用状态。<paramref name="transition"/> 取 none / exceeded / recovered，
    /// 仅后两者触发 <see cref="Changed"/>。返回 false 表示被拒绝（未注册插件、载荷畸形或超长）。
    /// </summary>
    public static bool Publish(string? pluginId, string? payloadJson, string? transition)
    {
        try
        {
            if (!string.Equals(pluginId, PluginId, StringComparison.Ordinal))
                return false;
            if (!PluginEndpointRegistry.TryGet(PluginId, out _))
                return false;
            if (!TryNormalizePayload(payloadJson, out JObject payload))
                return false;
            if (!TryParseTransition(transition, out bool edge))
                return false;

            lock (Gate)
            {
                _latest = payload;
                _generation++;
            }

            if (edge)
                RaiseChanged(payload);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>若已缓存录音占用状态，将其附加到 /control/logs/status 的 data.recordings 字段；从未发布或已清除时不附加。</summary>
    public static void AttachToLogsStatus(JObject? data)
    {
        if (data == null)
            return;
        JObject? recordings = GetLatest();
        if (recordings != null)
            data["recordings"] = recordings;
    }

    /// <summary>清除缓存（EchoExpress 注销 / 卸载时由注册表调用，之后 /control/logs/status 不再含 recordings）。</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            _latest = null;
            _generation++;
        }
    }

    /// <summary>仅供单元测试：清除缓存并移除所有订阅者。</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _latest = null;
            _generation = 0;
        }
        Changed = null;
    }

    internal static long Generation
    {
        get { lock (Gate) return _generation; }
    }

    private static void RaiseChanged(JObject payload)
    {
        Action<JObject>? handlers = Changed;
        if (handlers == null)
            return;

        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action<JObject>)d)((JObject)payload.DeepClone()); }
            catch { /* 单个订阅者异常不得影响桥接方与其他订阅者 */ }
        }
    }

    /// <summary>把外部载荷规整为固定四字段：total_bytes / warn_total_bytes / file_count / exceeded。</summary>
    internal static bool TryNormalizePayload(string? payloadJson, out JObject payload)
    {
        payload = new JObject();
        if (string.IsNullOrWhiteSpace(payloadJson) || payloadJson!.Length > MaxPayloadChars)
            return false;

        JObject src;
        try
        {
            using var reader = new JsonTextReader(new System.IO.StringReader(payloadJson))
            {
                MaxDepth = 4,
                DateParseHandling = DateParseHandling.None,
            };
            JToken tok = JToken.ReadFrom(reader);
            if (tok is not JObject o || reader.Read())
                return false;
            src = o;
        }
        catch
        {
            return false;
        }

        if (!TryReadNonNegativeLong(src["total_bytes"], out long total)) return false;
        if (!TryReadNonNegativeLong(src["warn_total_bytes"], out long warn)) return false;
        if (!TryReadNonNegativeLong(src["file_count"], out long files) || files > int.MaxValue) return false;
        if (src["exceeded"] is not JValue ev || ev.Type != JTokenType.Boolean) return false;

        payload = new JObject
        {
            ["total_bytes"] = total,
            ["warn_total_bytes"] = warn,
            ["file_count"] = (int)files,
            ["exceeded"] = ev.Value<bool>(),
        };
        return true;
    }

    private static bool TryReadNonNegativeLong(JToken? token, out long value)
    {
        value = 0;
        if (token is not JValue v || v.Type != JTokenType.Integer)
            return false;
        try
        {
            value = Convert.ToInt64(v.Value, CultureInfo.InvariantCulture);
        }
        catch
        {
            return false;
        }
        return value >= 0;
    }

    private static bool TryParseTransition(string? transition, out bool isEdge)
    {
        isEdge = false;
        if (string.IsNullOrEmpty(transition) ||
            string.Equals(transition, TransitionNone, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(transition, TransitionExceeded, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(transition, TransitionRecovered, StringComparison.OrdinalIgnoreCase))
        {
            isEdge = true;
            return true;
        }
        return false;
    }
}
