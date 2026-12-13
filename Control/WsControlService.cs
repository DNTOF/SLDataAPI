// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Data;
using SLDataAPI.Auth;
using SLDataAPI.Services;
using SLDataAPI.Voice;

namespace SLDataAPI.Control;

/// <summary>
/// /control —— 控制接口的 WebSocket 长连接端点（v2.5.0 推出，代号 Yagami Light；
/// v2.5.4-preview 新增事件流推送 subscribe_events，代号 ENIGMA；
/// v2.5.4 正式版定名，代号 GIS,GNSS,RS!；对应平台 ws-control-design 的 Phase 3）。
///
/// /control/ 是公用的控制命名空间（与传输方式无关的地址语义）：
///   - 一次性调用：HTTP POST /control/*
///   - 长连接调用：WS 升级 /control 或 /ws/control（别名），call 里的 path 就是 /control/*
///   - 但同一时刻只有一条通路开放（control_transport 二选一硬互斥，见下）
///
/// 动机：HTTP /control/* 每次调用都要完整建链（TCP 握手 + HTTP 头 + 拆链），
/// 上游平台对同一台服务器高频调用时开销与延迟都显著；长连接复用后仅剩帧级开销。
///
/// 协议（JSON 文本帧，UTF-8，信封对齐平台端 call/result 设计）：
///   建连后 S→C {"type":"hello","version":...,"endpoints":"/control/*","tls":bool,"cert_fingerprint":string|null}
///   C→S {"type":"ping"}                          → S→C {"type":"pong"}
///   C→S {"type":"call","reqId","path","body"?}   → S→C {"type":"result","reqId","ok","status","data"/"message"}
/// path 必须是现有 /control/* 端点；语义与 HTTP POST 完全一致（同一个 ControlController 分发），
/// 平台可把 HTTP 调用一对一映射到 WS call，reqId 关联请求与响应（结果允许乱序返回）。
///
/// 鉴权（v2.6.0 推出，代号 PEAK）：与 HTTP 控制面同一套 API Key
/// （Authorization: Bearer / X-SLDataAPI-Key）；握手不再接受 ?key= / ?token= / X-Control-Token；ControlEnabled=false 时一律 404。
///
/// 连接方式互斥（Config.ControlTransport）：仅 "ws" 模式下本端点可用；
/// "http" 模式下握手直接 404（反之 ws 模式下 HTTP /control/* 同样 404），
/// 任何时刻只有一条控制通路。数据轮询接口 /get_sl_data 不受影响。
///
/// 限制：全局连接上限 8；单连接并发 call 上限 4（超出立即回失败 result）；
/// 单消息上限 256KB（超限按 1009 断开）；90s 无任何入站消息判定超时断开（客户端应 ~25s 心跳）。
///
/// 线程模型：每个连接占用 HttpServer 的一个工作线程（阻塞读循环）与一个并发闸位，
/// 受上述上限约束；游戏状态调用经 ControlController 内部的 MainThreadExecutor 派发主线程。
/// 数据轮询接口 /get_sl_data 与 HTTP /control/* 完全不受影响（保留作降级路径）。
/// </summary>
public static class WsControlService
{
    private const int MaxConcurrentCallsPerConnection = 4;
    private const int MaxMessageBytes = 256 * 1024;
    private const int IdleTimeoutMs = 90_000;
    private const int SweepIntervalMs = 20_000;
    private const int OutboundQueueCapacity = 256;
    private const int SlowConsumerCloseCode = 1013;
    private const int AsyncCloseGraceMs = 500;

    /// <summary>单条消息允许的最长组装时间：分片慢速滴流（夹 ping 保活绕过空闲超时）超过即断开。</summary>
    private const int MaxMessageAssemblySeconds = 30;

    private static readonly object RegistryLock = new();
    private static readonly List<Session> Sessions = new();
    private static long _sessionSequence;
    private static Timer? _idleSweeper;
    private static bool _keysChangedSubscribed;

    /// <summary>
    /// HttpServer 在解析完请求头后调用。返回 true 表示该连接已被本服务完整接管
    /// （无论握手成功进入会话、还是鉴权/上限失败已写完 HTTP 响应），调用方直接结束处理。
    /// 返回 false 表示不是 /ws/control 请求，继续走普通路由。
    /// </summary>
    public static bool TryHandle(
        System.Net.Sockets.TcpClient client, Stream stream, string method, string path, string query,
        Dictionary<string, string> headers, string remoteIp, Config config, bool isTls = false)
    {
        // /control/ 是与传输无关的公用命名空间：/control 与 /ws/control 都接受 WS 升级
        //（后者是早期别名，兼容已按旧文档对接的平台），call 里的 path 继续用 /control/*。
        if (!path.Equals("/control", StringComparison.OrdinalIgnoreCase) &&
            !path.Equals("/ws/control", StringComparison.OrdinalIgnoreCase))
            return false;

        if (method != "GET" || !IsWebSocketUpgrade(headers))
        {
            WriteHttpJson(stream, 400, Localization.T("该路径的 WebSocket 需要 GET 升级请求（Upgrade: websocket）；一次性调用请直接 POST /control/*",
                "This WebSocket path requires a GET upgrade request (Upgrade: websocket); for one-shot calls, POST /control/* directly"),
                errorCode: Localization.CodeBadRequest);
            return true;
        }

        if (!config.ControlEnabled)
        {
            // 与 HTTP /control/* 的门控行为一致：未启用时一律 404
            WriteHttpJson(stream, 404, Localization.T("控制接口未启用", "Control API is disabled"),
                errorCode: Localization.CodeNotFound);
            return true;
        }

        // 传输方式互斥（control_transport）：仅 ws 模式下 WS 通道开放，
        // http 模式下握手直接 404（反向同理：ws 模式下 HTTP /control/* 404）。
        // data.code 是给上游平台的机器可读协商信号。
        if (!RuntimeSettings.IsWsTransport)
        {
            WriteHttpJson(stream, 404, Localization.T("控制接口为 HTTP 模式（control_transport: http），WebSocket 未启用",
                    "Control API is in HTTP mode (control_transport: http); WebSocket is disabled"),
                new { code = "transport_mismatch", use = "http" }, errorCode: "transport_mismatch");
            return true;
        }

        // v2.6.0 推出，代号 PEAK：握手必须带 Authorization: Bearer 或 X-SLDataAPI-Key（不再接受 ?key= / ?token= / X-Control-Token）
        string? key = ApiKeyService.ExtractKeyFromHeaders(headers);
        if (!ApiKeyService.TryAuthenticate(remoteIp, key, out var principal, out string authErr, out string authCode) || principal == null)
        {
            LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI][WsControl] 鉴权失败 from {remoteIp}: {authErr}");
            WriteHttpJson(stream, 401, authErr, errorCode: authCode);
            return true;
        }

        int perKeyLimit = WsSessionAdmissionPolicy.ClampMaxSessionsPerKey(config.WsControlMaxSessionsPerKey);
        int globalMax = WsSessionAdmissionPolicy.ComputeGlobalMaxSessions(perKeyLimit);
        int rootReserve = WsSessionAdmissionPolicy.DefaultRootReservedSlots;

        // 快速预检（握手前）：单 Key 上限或全局/非 root 满额且无可淘汰对象时在此直接拒绝，省一次无谓握手
        lock (RegistryLock)
        {
            WsAdmissionDecision preDecision = WsSessionAdmissionPolicy.Evaluate(
                BuildDescriptorsUnlocked(),
                principal.Id,
                principal.Template,
                globalMax,
                perKeyLimit,
                rootReserve);
            if (!preDecision.Allowed)
            {
                WriteHttpJson(stream, preDecision.RejectHttpStatus, preDecision.RejectMessage,
                    errorCode: preDecision.RejectErrorCode);
                return true;
            }
        }
        if (!headers.TryGetValue("Sec-WebSocket-Key", out string? wsKey) || string.IsNullOrEmpty(wsKey))
        {
            WriteHttpJson(stream, 400, Localization.T("缺少 Sec-WebSocket-Key", "Missing Sec-WebSocket-Key"),
                errorCode: Localization.CodeBadRequest);
            return true;
        }

        // 握手（101），失败按普通 HTTP 400 结束
        try
        {
            string accept = Convert.ToBase64String(
                SHA1.Create().ComputeHash(Encoding.ASCII.GetBytes(wsKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            byte[] handshake = Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n" +
                "\r\n");
            stream.Write(handshake, 0, handshake.Length);
            stream.Flush();
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI][WsControl] 握手写入失败: {ex.Message}");
            return true;
        }

        // 长连接不设接收超时（心跳由协议层 ping/pong + 空闲清扫器负责）
        client.ReceiveTimeout = 0;

        long seq = Interlocked.Increment(ref _sessionSequence);
        var session = new Session(stream, remoteIp, principal, isTls, config, DateTime.UtcNow, seq);
        int current;
        Session? evictedSession = null;
        int evictCloseCode = WsSessionAdmissionPolicy.EvictionCloseCode;
        string evictReason = "";

        lock (RegistryLock)
        {
            // ★ 权威检查：预检与这里之间存在并发握手窗口，必须在 Add 同一临界区内二次校验，
            //   消除连接数 TOCTOU（L-01）；满额时原子选定并摘除最旧低权限会话，锁外异步断开
            WsAdmissionDecision decision = WsSessionAdmissionPolicy.Evaluate(
                BuildDescriptorsUnlocked(),
                principal.Id,
                principal.Template,
                globalMax,
                perKeyLimit,
                rootReserve);
            if (!decision.Allowed)
            {
                LogNoiseService.Warn(remoteIp, "conn_limit",
                    $"[SLDataAPI][WsControl] 并发握手准入被拒（key={principal.Id}, global={globalMax}, perKey={perKeyLimit}）from {remoteIp}");
                session.StartWriter();
                session.CloseWithAsync(WsSessionAdmissionPolicy.EvictionCloseCode, decision.RejectMessage);
                return true;
            }

            if (decision.EvictIndex >= 0 && decision.EvictIndex < Sessions.Count)
            {
                evictedSession = Sessions[decision.EvictIndex];
                Sessions.RemoveAt(decision.EvictIndex);
                evictCloseCode = decision.EvictCloseCode;
                evictReason = decision.EvictReason;
            }

            // 提前把 hello 放入发送队列首帧并启动唯一写者，确保即便紧接着发生广播或 Key 失效也能有序写出
            session.EnqueueHello();
            session.StartWriter();
            Sessions.Add(session);
            current = Sessions.Count;
            EnsureIdleSweeper();
            EnsureKeysChangedSubscribedUnlocked();
        }

        if (evictedSession != null)
        {
            LogNoiseService.Warn(evictedSession.RemoteIp, "ws_evicted",
                $"[SLDataAPI][WsControl] 连接池满额，已淘汰最旧低权限会话 key={evictedSession.KeyId}（为 {principal.Id}/{principal.Template} 让出席位）");
            evictedSession.CloseWithAsync(evictCloseCode, evictReason);
        }

        LogNoiseService.ControlChannelOpened(remoteIp, current, globalMax);

        try
        {
            session.Run();
        }
        finally
        {
            lock (RegistryLock) Sessions.Remove(session);
        }
        return true;
    }

    /// <summary>
    /// 向所有已连接且订阅了事件的会话广播事件（线程安全，任意线程可调用）。
    /// 供 Plugin 的事件处理器转发 LabAPI 事件到平台端。
    /// </summary>
    public static void BroadcastEvent(string eventType, JObject data)
    {
        Session[] snapshot;
        lock (RegistryLock) snapshot = Sessions.ToArray();
        foreach (var s in snapshot)
            s.PushEvent(eventType, data);
    }

    /// <summary>
    /// 向所有已连接且有权读取 /control/logs/status 的会话推送日志空间告警事件（不依赖 subscribe_events，线程安全）。
    /// </summary>
    public static void BroadcastLogUsageWarning(JObject data)
    {
        Session[] snapshot;
        lock (RegistryLock) snapshot = Sessions.ToArray();
        foreach (var s in snapshot)
            s.PushLogUsageWarning(data);
    }

    /// <summary>
    /// 向所有已连接且有权读取 /control/logs/status 的会话推送录音目录总大小告警事件（不依赖 subscribe_events，线程安全）。
    /// </summary>
    public static void BroadcastRecordingsSizeWarning(JObject data)
    {
        Session[] snapshot;
        lock (RegistryLock) snapshot = Sessions.ToArray();
        foreach (var s in snapshot)
            s.PushRecordingsSizeWarning(data);
    }

    /// <summary>
    /// 向所有已鉴权连接的 /ws/control 会话广播服务器计划重启事件（<c>server.restart_scheduled</c>，不依赖 subscribe_events，线程安全）。
    /// </summary>
    public static void BroadcastServerRestartScheduled(JObject data)
    {
        Session[] snapshot;
        lock (RegistryLock) snapshot = Sessions.ToArray();
        foreach (var s in snapshot)
            s.PushSystemEvent(PluginInspector.WsEventRestartScheduled, data);
    }

    /// <summary>
    /// 仅向已连接的 <c>root</c> <c>/ws/control</c> 会话推送 IP 自动封禁安全事件（<c>security.ip_banned</c>，不依赖 subscribe_events，线程安全）。
    /// 非 root 会话（duty / admin）绝不接收。
    /// </summary>
    public static void BroadcastIpBanned(JObject data)
    {
        Session[] snapshot;
        lock (RegistryLock) snapshot = Sessions.ToArray();
        foreach (var s in snapshot)
            s.PushRootSecurityEvent(IpBanPolicy.WsEventIpBanned, data);
    }

    /// <summary>插件停用时由 Plugin.Disable 调用：停清扫器、退订密钥变更事件并断开全部会话。</summary>
    public static void ShutdownAll()
    {
        Timer? sweeper;
        Session[] snapshot;
        bool wasSubscribed;
        lock (RegistryLock)
        {
            sweeper = _idleSweeper;
            _idleSweeper = null;
            wasSubscribed = _keysChangedSubscribed;
            _keysChangedSubscribed = false;
            snapshot = Sessions.ToArray();
            Sessions.Clear();
        }
        if (wasSubscribed)
            ApiKeyService.KeysChanged -= OnApiKeysChanged;
        sweeper?.Dispose();
        foreach (var s in snapshot)
            s.CloseAsync();
    }

    private static WsSessionDescriptor[] BuildDescriptorsUnlocked()
    {
        var arr = new WsSessionDescriptor[Sessions.Count];
        for (int i = 0; i < Sessions.Count; i++)
            arr[i] = Sessions[i].ToDescriptor();
        return arr;
    }

    private static void EnsureKeysChangedSubscribedUnlocked()
    {
        if (_keysChangedSubscribed)
            return;
        _keysChangedSubscribed = true;
        ApiKeyService.KeysChanged += OnApiKeysChanged;
    }

    private static void OnApiKeysChanged(ApiKeyChangeEventArgs ev)
    {
        Session[] snapshot;
        lock (RegistryLock) snapshot = Sessions.ToArray();
        foreach (var s in snapshot)
            s.RevalidateOnKeysChanged();
    }

    private static void EnsureIdleSweeper()
    {
        if (_idleSweeper != null) return;
        _idleSweeper = new Timer(_ =>
        {
            try { ApiKeyService.SweepExpiredKeys(); } catch { /* 忽略 */ }
            Session[] snapshot;
            lock (RegistryLock) snapshot = Sessions.ToArray();
            foreach (var s in snapshot)
            {
                if ((DateTime.UtcNow - s.LastActivity).TotalMilliseconds > IdleTimeoutMs)
                {
                    LogNoiseService.Verbose("[SLDataAPI][WsControl] 连接空闲超时，已断开");
                    s.CloseAsync();
                    continue;
                }
                s.RevalidateOnKeysChanged();
            }
        }, null, SweepIntervalMs, SweepIntervalMs);
    }

    private static bool IsWebSocketUpgrade(Dictionary<string, string> headers)
    {
        bool upgrade = headers.TryGetValue("Upgrade", out var up) &&
                       up.IndexOf("websocket", StringComparison.OrdinalIgnoreCase) >= 0;
        bool connection = headers.TryGetValue("Connection", out var conn) &&
                          conn.IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) >= 0;
        return upgrade && connection;
    }

    private static void WriteHttpJson(Stream stream, int code, string message, object? data = null, string? errorCode = null)
    {
        try
        {
            string safeMessage = ErrorMessageSanitizer.SanitizeForClient(message);
            string json = JsonConvert.SerializeObject(new ControlResponse
            {
                success = false,
                message = safeMessage,
                data = data,
                code = errorCode ?? Localization.ErrorCodeFor(code, safeMessage),
            });
            byte[] body = Encoding.UTF8.GetBytes(json);
            string reason = code switch
            {
                400 => "Bad Request",
                401 => "Unauthorized",
                403 => "Forbidden",
                404 => "Not Found",
                429 => "Too Many Requests",
                503 => "Service Unavailable",
                _ => "Error",
            };
            byte[] head = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {code} {reason}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Connection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }
        catch { /* 对端已断开则忽略 */ }
    }

    // ────────────── 单个控制 WS 会话 ──────────────
    private sealed class Session
    {
        private static readonly byte[] SlowConsumerCloseFrame =
            WsFrameCodec.EncodeCloseFrame(SlowConsumerCloseCode, "Slow consumer: outbound queue full");

        private readonly Stream _stream;
        private readonly string _remoteIp;
        private readonly DateTime _connectedAtUtc;
        private readonly long _sequence;
        // 建连基线权限（用于检测后续是否被吊销/过期/权限降级）与当前实时生效权限（每次复验同步更新）
        private readonly ApiKeyPrincipal _baselinePrincipal;
        private volatile ApiKeyPrincipal _currentPrincipal;
        private readonly bool _isTls;
        private readonly Config _fallbackConfig;
        // 实时配置：labapi reload configs 后危险区闸门随之生效（会话建立时的实例仅作兜底）
        private Config _config => Plugin.Instance?.Config ?? _fallbackConfig;
        // 有界异步发送队列（唯一单写者消费，主线程与事件广播永不触碰写锁或阻塞写 socket）
        private readonly WsBoundedSendQueue<byte[]> _sendQueue;
        private Task? _writerTask;
        private int _pendingCalls;
        private int _streamClosed;
        private int _forceCloseScheduled;
        private int _helloEnqueued;
        private int _writerStarted;
        private volatile bool _closed;

        public string KeyId => _baselinePrincipal.Id;
        public string RemoteIp => _remoteIp;
        public DateTime LastActivity = DateTime.UtcNow;
        public volatile bool EventsSubscribed; // 是否订阅服务器事件推送（subscribe_events 消息控制）

        public Session(
            Stream stream,
            string remoteIp,
            ApiKeyPrincipal principal,
            bool isTls,
            Config config,
            DateTime connectedAtUtc,
            long sequence)
        {
            _isTls = isTls;
            _stream = stream;
            _remoteIp = remoteIp;
            _connectedAtUtc = connectedAtUtc;
            _sequence = sequence;
            _baselinePrincipal = principal;
            _currentPrincipal = principal;
            _fallbackConfig = config;
            _sendQueue = new WsBoundedSendQueue<byte[]>(
                OutboundQueueCapacity,
                SlowConsumerCloseFrame,
                hasSlowConsumerTerminalItem: true);
        }

        public WsSessionDescriptor ToDescriptor() =>
            new WsSessionDescriptor(_baselinePrincipal.Id, _currentPrincipal.Template, _connectedAtUtc, _sequence);

        public void EnqueueHello()
        {
            if (Interlocked.Exchange(ref _helloEnqueued, 1) != 0)
                return;

            SendJson(new JObject
            {
                ["type"] = "hello",
                ["server"] = "SLDataAPI",
                ["version"] = Plugin.Instance?.Version?.ToString() ?? "",
                ["endpoints"] = "/control/*",
                ["features"] = EnabledFeatures(),
                // TLS（contract v1）：tls = 本连接是否加密；cert_fingerprint = 当前证书 SHA-256（tls_mode: off 时为 null）
                ["tls"] = _isTls,
                ["cert_fingerprint"] = TlsCertificateService.Mode == TlsMode.Off || TlsCertificateService.Fingerprint == null
                    ? JValue.CreateNull()
                    : new JValue(TlsCertificateService.Fingerprint),
                ["lang"] = Localization.Language,
            });
        }

        /// <summary>在 KeysChanged 或定期巡检时复验 Key 有效性；若已吊销/过期/删除/降权，立即以 1008 异步断开。</summary>
        public void RevalidateOnKeysChanged()
        {
            if (_closed) return;
            if (!TryRevalidatePrincipal(out _, out string invalidReason))
            {
                LogNoiseService.Warn(_remoteIp, "ws_key_invalidated",
                    $"[SLDataAPI][WsControl] 会话 Key 已失效（key={_baselinePrincipal.Id}），以 1008 断开 from {_remoteIp}: {invalidReason}");
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, invalidReason);
            }
        }

        /// <summary>实时向 ApiKeyService 复验当前会话 Key 状态，同步刷新最新权限视图。</summary>
        private bool TryRevalidatePrincipal(out ApiKeyPrincipal? livePrincipal, out string invalidReason)
        {
            ApiKeyService.TryGetActivePrincipal(_baselinePrincipal.Fingerprint, out ApiKeyPrincipal? current);
            ApiKeySessionCheckResult check = ApiKeySessionPolicy.EvaluateSession(
                _baselinePrincipal,
                current,
                DateTime.UtcNow,
                requiredReadPath: EventsSubscribed ? "ws:subscribe_events" : null);

            if (!check.IsValid || check.CurrentPrincipal == null)
            {
                livePrincipal = null;
                invalidReason = check.GetCloseReasonText();
                return false;
            }

            _currentPrincipal = check.CurrentPrincipal;
            livePrincipal = check.CurrentPrincipal;
            invalidReason = "";
            return true;
        }

        public void Close()
        {
            _closed = true;
            _sendQueue.TryComplete(dropPending: true);
            CloseStreamSafe();
        }

        /// <summary>异步关闭会话，绝不阻塞调用方（供主线程、广播、清扫器与停用使用）。</summary>
        public void CloseAsync()
        {
            _closed = true;
            _sendQueue.TryComplete(dropPending: true);
            Task.Run(CloseStreamSafe);
        }

        /// <summary>向该会话推送一条事件（仅非阻塞入队，线程安全，任意线程可调用）。</summary>
        public void PushEvent(string eventType, JObject data)
        {
            if (_closed || !EventsSubscribed) return;
            SendEventFrame(eventType, data);
        }

        /// <summary>向有权限读取 /control/logs/status 的会话推送日志空间告警事件（不要求 subscribe_events，非阻塞入队）。</summary>
        public void PushLogUsageWarning(JObject data)
        {
            if (_closed || !_currentPrincipal.Allows("/control/logs/status", wantWrite: false))
                return;
            SendEventFrame(LogUsagePolicy.WsEventName, data);
        }

        /// <summary>向有权限读取 /control/logs/status 的会话推送录音目录总大小告警事件（不要求 subscribe_events，非阻塞入队）。</summary>
        public void PushRecordingsSizeWarning(JObject data)
        {
            if (_closed || !_currentPrincipal.Allows("/control/logs/status", wantWrite: false))
                return;
            SendEventFrame(RecordingUsagePolicy.WsEventName, data);
        }

        /// <summary>向该会话推送系统级事件（如 server.restart_scheduled，不要求 subscribe_events，非阻塞入队）。</summary>
        public void PushSystemEvent(string eventType, JObject data)
        {
            if (_closed) return;
            SendEventFrame(eventType, data);
        }

        /// <summary>仅向 root 会话推送安全告警事件（如 security.ip_banned，不要求 subscribe_events，非阻塞入队）。</summary>
        public void PushRootSecurityEvent(string eventType, JObject data)
        {
            if (_closed || !IpBanPolicy.CanReceiveIpBannedEvent(_currentPrincipal.Template))
                return;
            SendEventFrame(eventType, data);
        }

        private void SendEventFrame(string eventType, JObject data)
        {
            var o = new JObject
            {
                ["type"] = "event",
                ["event"] = eventType,
                ["utc"] = DateTime.UtcNow.ToString("o"),
                ["data"] = data,
                ["lang"] = Localization.Language,
            };
            SendJson(o);
        }

        public void StartWriter()
        {
            if (Interlocked.Exchange(ref _writerStarted, 1) != 0)
                return;
            _writerTask = Task.Run(RunWriterLoopAsync);
        }

        /// <summary>阻塞读循环：握手已完成，启动独立单写者循环并处理 WS 入站帧直到连接关闭。运行在 HttpServer 工作线程。</summary>
        public void Run()
        {
            EnqueueHello();
            StartWriter();

            // 鉴权建连后：若当前处于日志空间或录音总大小告警态且该 Key 有权读取 /control/logs/status，立即推送一次
            try
            {
                if (_currentPrincipal.Allows("/control/logs/status", wantWrite: false))
                {
                    var latest = LogUsageService.GetLatestOrScan();
                    if (latest != null && latest.Warning)
                        PushLogUsageWarning(latest.ToDataJObject());

                    var recLatest = RecordingUsageService.Latest;
                    if (recLatest != null && recLatest.Exceeded)
                        PushRecordingsSizeWarning(recLatest.ToWsEventPayload());
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"[SLDataAPI][WsControl] 建连日志告警推送异常（忽略）: {ex.Message}");
            }

            var fragments = new List<byte>(1024);
            int messageOpcode = -1;
            DateTime messageStarted = DateTime.UtcNow;
            var head = new byte[2];

            while (!_closed)
            {
                if (ReadExact(head, 2) < 2) break;
                // ★ 不再在读帧头后刷新 LastActivity（L-04）：否则每 89 秒发 2 字节不完整帧头
                //   即可无限续命。LastActivity 只在完整帧处理完后统一刷新（见下方）。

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
                    if (ReadExact(ext, 2) < 2) break;
                    len = (ext[0] << 8) | ext[1];
                }
                else if (len == 127)
                {
                    var ext = new byte[8];
                    if (ReadExact(ext, 8) < 8) break;
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
                }

                if (rsv) { CloseWithAsync(1002, Localization.T("不支持扩展位", "Unsupported reserved bits")); break; }
                if (len > MaxMessageBytes) { CloseWithAsync(1009, Localization.T("消息过大", "Message too large")); break; }

                var mask = new byte[4];
                if (masked && ReadExact(mask, 4) < 4) break;
                var payload = new byte[len];
                if (len > 0 && ReadExact(payload, payload.Length) < payload.Length) break;
                if (masked)
                    for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];

                // 控制帧（close/ping/pong）：不参与分片，允许随时插队；完整帧处理完即刷新活动
                if (opcode == 0x8)
                {
                    _closed = true;
                    _sendQueue.TryCompleteWithTerminal(WsFrameCodec.EncodeFrame(0x8, payload), dropPending: true);
                    LastActivity = DateTime.UtcNow;
                    break;
                }
                if (opcode == 0x9) { TrySendFrame(0xA, payload); LastActivity = DateTime.UtcNow; continue; }
                if (opcode == 0xA) { LastActivity = DateTime.UtcNow; continue; }

                // 数据帧：仅支持文本
                if (opcode == 0x2) { CloseWithAsync(1003, Localization.T("仅支持文本帧", "Text frames only")); break; }
                if (opcode == 0x1)
                {
                    fragments.Clear();
                    messageOpcode = 0x1;
                    messageStarted = DateTime.UtcNow;
                }
                else if (opcode == 0x0)
                {
                    if (messageOpcode < 0) { CloseWithAsync(1002, Localization.T("意外的续帧", "Unexpected continuation frame")); break; }
                }
                else { CloseWithAsync(1002, Localization.T("未知 opcode", "Unknown opcode")); break; }

                fragments.AddRange(payload);
                if (fragments.Count > MaxMessageBytes) { CloseWithAsync(1009, Localization.T("消息过大", "Message too large")); break; }
                // 分片滴流防护：组装中的消息超时（攻击者可夹 ping 帧保活绕过空闲超时）
                if (messageOpcode >= 0 && (DateTime.UtcNow - messageStarted).TotalSeconds > MaxMessageAssemblySeconds)
                {
                    CloseWithAsync(1008, Localization.T("消息组装超时", "Message assembly timed out"));
                    break;
                }
                if (!fin) continue;

                messageOpcode = -1;
                byte[] message = fragments.ToArray();
                fragments.Clear();
                HandleTextMessage(Encoding.UTF8.GetString(message));
                LastActivity = DateTime.UtcNow; // 完整数据帧处理完（L-04）
            }

            FinishSessionOnReaderExit();
            Log.Debug($"[SLDataAPI][WsControl] 控制通道已断开 from {_remoteIp}");
        }

        private async Task RunWriterLoopAsync()
        {
            try
            {
                await _sendQueue.RunWriterLoopAsync(
                    async (frame, _) =>
                    {
                        await _stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
                        await _stream.FlushAsync().ConfigureAwait(false);
                    },
                    onWriteError: _ =>
                    {
                        _closed = true;
                        CloseStreamSafe();
                    }).ConfigureAwait(false);
            }
            catch
            {
                _closed = true;
            }
            finally
            {
                _closed = true;
                CloseStreamSafe();
            }
        }

        private void FinishSessionOnReaderExit()
        {
            _closed = true;
            if (!_sendQueue.IsClosed)
                _sendQueue.TryComplete(dropPending: true);

            Task? writer = _writerTask;
            if (writer != null)
            {
                try { writer.Wait(AsyncCloseGraceMs); } catch { /* 忽略 */ }
            }
            CloseStreamSafe();
        }

        private void CloseStreamSafe()
        {
            if (Interlocked.Exchange(ref _streamClosed, 1) != 0)
                return;
            try { _stream.Close(); } catch { /* 忽略 */ }
        }

        private void ScheduleForceCloseAfterGraceAsync()
        {
            if (Interlocked.Exchange(ref _forceCloseScheduled, 1) != 0)
                return;
            Task.Run(FinishCloseAfterGraceAsync);
        }

        private async Task FinishCloseAfterGraceAsync()
        {
            Task? writer = _writerTask;
            if (writer != null)
            {
                try
                {
                    await Task.WhenAny(writer, Task.Delay(AsyncCloseGraceMs)).ConfigureAwait(false);
                }
                catch { /* 忽略 */ }
            }
            CloseStreamSafe();
        }

        private void TriggerSlowConsumerDisconnectAsync()
        {
            Task.Run(async () =>
            {
                try
                {
                    LogNoiseService.Warn(_remoteIp, "ws_slow_consumer",
                        $"[SLDataAPI][WsControl] 慢消费者发送队列已满（上限 {OutboundQueueCapacity}），已断开 from {_remoteIp}");
                }
                catch { /* 忽略 */ }

                if (Interlocked.Exchange(ref _forceCloseScheduled, 1) == 0)
                    await FinishCloseAfterGraceAsync().ConfigureAwait(false);
            });
        }

        /// <summary>
        /// 已开启的扩展能力（hello 里告知客户端，便于平台按需启用 UI）：
        /// adapted_actions → /control/adapted/&lt;id&gt;/&lt;action&gt;；file_chunks → /control/files/{stat,read_chunk,write_chunk}。
        /// 均走 call 信封，鉴权 / ACL / 审计与其他 /control/* 一致。
        /// </summary>
        private static JArray EnabledFeatures()
        {
            var arr = new JArray();
            var cfg = Plugin.Instance?.Config;
            if (cfg?.AdaptedPluginActions == true) arr.Add("adapted_actions");
            if (cfg?.FileRootWs == true) arr.Add("file_chunks");
            if (cfg?.RoundReplay == true) arr.Add("round_replay");
            return arr;
        }

        private void HandleTextMessage(string text)
        {
            JObject msg;
            try { msg = JObject.Parse(text); }
            catch
            {
                SendError(Localization.T("消息不是合法 JSON", "Message is not valid JSON"), Localization.CodeBadRequest);
                return;
            }

            string type = msg["type"]?.ToString() ?? "";
            switch (type)
            {
                case "ping":
                    SendJson(new JObject { ["type"] = "pong", ["lang"] = Localization.Language });
                    return;

                case "subscribe_events":
                    if (!TryRevalidatePrincipal(out ApiKeyPrincipal? subPrincipal, out string subInvalidReason) || subPrincipal == null)
                    {
                        CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, subInvalidReason);
                        return;
                    }
                    if (!subPrincipal.Allows("ws:subscribe_events", wantWrite: false))
                    {
                        SendError(Localization.T("API Key 未授权 ws:subscribe_events", "API key is not authorized for ws:subscribe_events"), Localization.CodeForbidden);
                        return;
                    }
                    EventsSubscribed = true;
                    SendJson(new JObject { ["type"] = "events_subscribed", ["lang"] = Localization.Language });
                    return;

                case "unsubscribe_events":
                    EventsSubscribed = false;
                    SendJson(new JObject { ["type"] = "events_unsubscribed", ["lang"] = Localization.Language });
                    return;

                case "call":
                    HandleCall(msg);
                    return;

                default:
                    SendError(Localization.F("未知消息类型: {0}（支持 ping / subscribe_events / call）",
                            "Unknown message type: {0} (supported: ping / subscribe_events / call)", type),
                        Localization.CodeInvalidArgument);
                    return;
            }
        }

        private void HandleCall(JObject msg)
        {
            string reqId = msg["reqId"]?.ToString() ?? "";
            string path = msg["path"]?.ToString() ?? "";

            // 每次 call 入口实时复验 Key 状态（吊销/过期/删除/降权）并使用最新权限，绝不沿用建连时缓存的权限
            if (!TryRevalidatePrincipal(out ApiKeyPrincipal? livePrincipal, out string keyInvalidReason) || livePrincipal == null)
            {
                LogNoiseService.Warn(_remoteIp, "ws_key_invalidated",
                    $"[SLDataAPI][WsControl] call 入口复验 Key 失效（key={_baselinePrincipal.Id}），以 1008 断开 from {_remoteIp}: {keyInvalidReason}");
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, keyInvalidReason);
                return;
            }

            if (string.IsNullOrWhiteSpace(path) || !path.StartsWith("/control/", StringComparison.Ordinal))
            {
                SendResult(reqId, ok: false, status: 400,
                    message: Localization.T("path 必须是 /control/* 端点", "path must be a /control/* endpoint"),
                    code: Localization.CodeInvalidArgument);
                return;
            }

            if (!WsCallGate.TryEnter(ref _pendingCalls, MaxConcurrentCallsPerConnection))
            {
                SendResult(reqId, ok: false, status: 429,
                    message: Localization.F("并发调用过多（单连接上限 {0}）",
                        "Too many concurrent calls (per-connection limit {0})", MaxConcurrentCallsPerConnection),
                    code: Localization.CodeTooManyRequests);
                return;
            }

            if (!ControlRequestBodyNormalizer.TryNormalizeWsCallBody(msg["body"], out string bodyJson, out string bodyErr))
            {
                WsCallGate.Exit(ref _pendingCalls);
                SendResult(reqId, ok: false, status: 400, message: bodyErr, code: Localization.CodeBadRequest);
                return;
            }

            if (DangerZoneGate.IsAuthOnlyPath(path))
            {
                // /control/danger/status 与 /control/whoami：任意已鉴权 Key 可调用，绕过 ACL 与危险区门控
            }
            else if (DangerZoneGate.IsDangerZonePath(path))
            {
                DangerZoneDecision gate = DangerZoneGate.EvaluateForPath(
                    path,
                    authenticated: true,
                    dangerZoneEnabled: _config.DangerZoneEnabled,
                    filesEnabled: _config.DangerFilesEnabled,
                    terminalEnabled: _config.DangerTerminalEnabled,
                    recordingsEnabled: _config.DangerRecordingsEnabled,
                    pluginsEnabled: _config.DangerPluginsEnabled,
                    replaysEnabled: _config.DangerReplaysEnabled,
                    isNativeTls: _isTls,
                    isRoot: livePrincipal.IsRoot);
                if (!gate.Allowed)
                {
                    DangerAuditService.RecordGateDenial(gate, livePrincipal.Id, _remoteIp, path, bodyJson);
                    WsCallGate.Exit(ref _pendingCalls);
                    SendResult(reqId, ok: false, status: gate.Status, message: gate.Message, code: gate.Code);
                    return;
                }
            }
            else
            {
                bool wantWrite = EndpointAcl.IsWriteOperation(path, bodyJson);
                if (!livePrincipal.Allows(path, wantWrite))
                {
                    WsCallGate.Exit(ref _pendingCalls);
                    SendResult(reqId, ok: false, status: 403, message: Localization.Forbidden,
                        code: Localization.CodeForbidden);
                    return;
                }
            }

            string actorId = livePrincipal.Id;
            // 分发到线程池：读循环不被慢调用（主线程派发最长 5s）阻塞，可继续处理心跳
            Task.Run(() =>
            {
                try
                {
                    var (status, json) = ControlController.Handle(path, bodyJson, actorId, _remoteIp, _isTls);
                    JToken data;
                    try { data = JToken.Parse(json); }
                    catch { data = new JObject(); } // 解析失败兜底为空对象，绝不能是 JValue（索引会抛 InvalidOperationException）

                    // 只有 JObject 才能安全索引 message（JValue/标量索引会抛 "Cannot access child value"）
                    string? failMessage = status == 200 ? null
                        : (data is JObject jobj ? jobj["message"]?.ToString() : null);
                    string? failCode = status == 200 ? null : (data as JObject)?["code"]?.ToString();
                    SendResult(reqId, status == 200, status, failMessage, data, failCode);
                }
                catch (Exception ex)
                {
                    Log.Error($"[SLDataAPI][WsControl] call 异常 path={path}: {ex}");
                    SendResult(reqId, ok: false, status: 500, message: Localization.InternalError,
                        code: Localization.CodeInternalError);
                }
                finally
                {
                    WsCallGate.Exit(ref _pendingCalls);
                }
            });
        }

        private void SendResult(string reqId, bool ok, int status, string? message = null, JToken? data = null,
            string? code = null)
        {
            var o = new JObject
            {
                ["type"] = "result",
                ["reqId"] = reqId,
                ["ok"] = ok,
                ["status"] = status,
            };
            if (message != null) o["message"] = message;
            if (data != null) o["data"] = data;
            if (!string.IsNullOrEmpty(code)) o["code"] = code;
            o["lang"] = Localization.Language;
            SendJson(o);
        }

        private void SendError(string message, string code) =>
            SendJson(new JObject
            {
                ["type"] = "error",
                ["message"] = ErrorMessageSanitizer.SanitizeForClient(message),
                ["code"] = code,
                ["lang"] = Localization.Language,
            });

        private void SendJson(JObject o) =>
            TrySendFrame(0x1, Encoding.UTF8.GetBytes(o.ToString(Formatting.None)));

        private void TrySendFrame(int opcode, byte[] payload)
        {
            if (_closed) return;
            byte[] frame = WsFrameCodec.EncodeFrame(opcode, payload);
            WsEnqueueResult res = _sendQueue.TryEnqueue(frame);
            if (res == WsEnqueueResult.QueueFullSlowConsumer)
            {
                _closed = true;
                TriggerSlowConsumerDisconnectAsync();
            }
        }

        /// <summary>异步发送 close 帧并结束会话（协议错误/超限/吊销/淘汰场景），绝不阻塞调用方。</summary>
        public void CloseWithAsync(int code, string reason)
        {
            _closed = true;
            byte[] closeFrame = WsFrameCodec.EncodeCloseFrame(code, reason);
            _sendQueue.TryCompleteWithTerminal(closeFrame, dropPending: true);
            ScheduleForceCloseAfterGraceAsync();
        }

        /// <summary>阻塞读满 count 字节；返回 -1 表示连接断开（含被空闲清扫器关闭）。</summary>
        private int ReadExact(byte[] buf, int count)
        {
            int off = 0;
            while (off < count)
            {
                int n;
                try { n = _stream.Read(buf, off, count - off); }
                catch { return -1; }
                if (n <= 0) return -1;
                off += n;
            }
            return count;
        }
    }
}
