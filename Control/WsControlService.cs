// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Integrations;
using SLDataAPI.Modules;
using SLDataAPI.Services;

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

        if (method != "GET" || !WsFrameCodec.IsWebSocketUpgrade(headers))
        {
            WriteHttpJson(stream, 400, Localization.B(222),
                errorCode: Localization.CodeBadRequest);
            return true;
        }

        if (!config.ControlEnabled)
        {
            // 与 HTTP /control/* 的门控行为一致：未启用时一律 404
            WriteHttpJson(stream, 404, Localization.B(42),
                errorCode: Localization.CodeNotFound);
            return true;
        }

        // 传输方式互斥（control_transport）：仅 ws 模式下 WS 通道开放，
        // http 模式下握手直接 404（反向同理：ws 模式下 HTTP /control/* 404）。
        // data.code 是给上游平台的机器可读协商信号。
        if (!RuntimeSettings.IsWsTransport)
        {
            WriteHttpJson(stream, 404, Localization.B(223),
                new Dictionary<string, object?> { ["code"] = "transport_mismatch", ["use"] = "http" }, errorCode: "transport_mismatch");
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
        if (!WsFrameCodec.TryValidateHandshakeHeaders(headers, out string wsKey, out string hsErr))
        {
            WriteHttpJson(stream, 400, hsErr,
                errorCode: Localization.CodeBadRequest);
            return true;
        }

        // 握手（101），失败按普通 HTTP 400 结束
        try
        {
            WsFrameCodec.WriteHandshakeResponse(stream, wsKey);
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
                session.FinishSessionOnReaderExit();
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

    private static Session[] SnapshotSessions()
    {
        lock (RegistryLock) return Sessions.ToArray();
    }

    /// <summary>
    /// 向所有已连接且订阅了事件的会话广播事件（线程安全，任意线程可调用）。
    /// 供 Plugin 的事件处理器转发 LabAPI 事件到平台端。
    /// </summary>
    public static void BroadcastEvent(string eventType, JObject data)
    {
        foreach (var s in SnapshotSessions())
            s.PushEvent(eventType, data);
    }

    /// <summary>
    /// 向所有已连接且有权读取 /control/logs/status 的会话推送日志空间告警事件（不依赖 subscribe_events，线程安全）。
    /// </summary>
    public static void BroadcastLogUsageWarning(JObject data)
    {
        foreach (var s in SnapshotSessions())
            s.PushLogUsageWarning(data);
    }

    /// <summary>
    /// 向所有已连接且有权读取 /control/logs/status 的会话推送 EchoExpress 录音目录总大小告警事件（不依赖 subscribe_events，线程安全）。
    /// </summary>
    public static void BroadcastRecordingUsageWarning(JObject data)
    {
        foreach (var s in SnapshotSessions())
            s.PushRecordingUsageWarning(data);
    }

    /// <summary>
    /// 向所有已鉴权连接的 /ws/control 会话广播服务器计划重启事件（<c>server.restart_scheduled</c>，不依赖 subscribe_events，线程安全）。
    /// </summary>
    public static void BroadcastServerRestartScheduled(JObject data)
    {
        foreach (var s in SnapshotSessions())
            s.PushSystemEvent("server.restart_scheduled", data);
    }

    /// <summary>
    /// 仅向已连接的 <c>root</c> <c>/ws/control</c> 会话推送 IP 自动封禁安全事件（<c>security.ip_banned</c>，不依赖 subscribe_events，线程安全）。
    /// 非 root 会话（duty / admin）绝不接收。
    /// </summary>
    public static void BroadcastIpBanned(JObject data)
    {
        foreach (var s in SnapshotSessions())
            s.PushRootSecurityEvent(IpBanPolicy.WsEventIpBanned, data);
    }

    /// <summary>断开当前全部 /ws/control 会话但不停用清扫器或退订事件（供热重载关闭 control_enabled 使用）。</summary>
    public static void DisconnectAll(int closeCode, string reason)
    {
        foreach (var s in SnapshotSessions())
            s.CloseWithAsync(closeCode, reason);
    }

    /// <summary>立即断开指定 IP 的所有已建立 /ws/control 会话（供 IP 自动封禁实时生效）。</summary>
    public static void DisconnectByIp(string? remoteIp, int closeCode, string reason)
    {
        if (string.IsNullOrWhiteSpace(remoteIp))
            return;
        string targetKey = TrustedProxyPolicy.NormalizeRateLimitKey(remoteIp);
        foreach (var s in SnapshotSessions())
        {
            if (string.Equals(TrustedProxyPolicy.NormalizeRateLimitKey(s.RemoteIp), targetKey, StringComparison.OrdinalIgnoreCase))
                s.CloseWithAsync(closeCode, reason);
        }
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
        foreach (var s in SnapshotSessions())
            s.RevalidateOnKeysChanged();
    }

    private static void EnsureIdleSweeper()
    {
        if (_idleSweeper != null) return;
        _idleSweeper = new Timer(_ =>
        {
            try { ApiKeyService.SweepExpiredKeys(); } catch { /* 忽略 */ }
            foreach (var s in SnapshotSessions())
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

    private static void WriteHttpJson(Stream stream, int code, string message, object? data = null, string? errorCode = null)
    {
        try
        {
            string resolvedCode = errorCode ?? Localization.ErrorCodeFor(code, ErrorMessageSanitizer.SanitizeForClient(message));
            HttpServer.SendJsonPublic(stream, code, HttpServer.ErrPublic(message, resolvedCode, data));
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

        /// <summary>在 KeysChanged 或定期巡检时复验 Key 与实时开关/封禁状态；失效立即以 1008 异步断开。</summary>
        public void RevalidateOnKeysChanged()
        {
            if (_closed) return;
            if (!_config.ControlEnabled || !RuntimeSettings.IsWsTransport)
            {
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, Localization.B(42));
                return;
            }
            if (IpBanService.IsBanned(_remoteIp))
            {
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, Localization.IpBanned);
                return;
            }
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
        public void PushLogUsageWarning(JObject data) => PushLogsStatusEvent(LogUsagePolicy.WsEventName, data);

        /// <summary>向有权限读取 /control/logs/status 的会话推送录音目录总大小告警事件（不要求 subscribe_events，非阻塞入队）。</summary>
        public void PushRecordingUsageWarning(JObject data) => PushLogsStatusEvent(RecordingUsageBridge.WsEventName, data);

        private void PushLogsStatusEvent(string eventType, JObject data)
        {
            if (_closed || !_currentPrincipal.Allows("/control/logs/status", wantWrite: false))
                return;
            SendEventFrame(eventType, data);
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

                    if (RecordingUsageBridge.TryGetExceeded(out JObject? recWarning) && recWarning != null)
                        PushRecordingUsageWarning(recWarning);
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"[SLDataAPI][WsControl] 建连日志告警推送异常（忽略）: {ex.Message}");
            }

            var assembler = new WsTextMessageAssembler(MaxMessageBytes, MaxMessageAssemblySeconds);

            while (!_closed)
            {
                WsInboundFrame frame = WsInboundFrameReader.ReadFrame(_stream, MaxMessageBytes, requireMasked: true);
                if (frame.Status == WsInboundReadStatus.Eof)
                    break;
                if (frame.Status == WsInboundReadStatus.ProtocolError)
                {
                    CloseWithAsync(frame.ErrorCloseCode, frame.ErrorReason);
                    break;
                }

                // ★ 不再在读帧头后刷新 LastActivity（L-04）：只在完整合法帧处理完后统一刷新。
                // 控制帧（close/ping/pong）：不参与分片，允许随时插队
                if (frame.Opcode == 0x8)
                {
                    _closed = true;
                    _sendQueue.TryCompleteWithTerminal(WsFrameCodec.EncodeCloseAckFrame(frame.Payload), dropPending: true);
                    LastActivity = DateTime.UtcNow;
                    break;
                }
                if (frame.Opcode == 0x9)
                {
                    TrySendFrame(0xA, frame.Payload);
                    LastActivity = DateTime.UtcNow;
                    continue;
                }
                if (frame.Opcode == 0xA)
                {
                    LastActivity = DateTime.UtcNow;
                    continue;
                }

                WsAssembleOutcome outcome = assembler.AppendDataFrame(
                    frame.Opcode,
                    frame.Fin,
                    frame.Payload,
                    out string textMessage,
                    out int closeCode,
                    out string closeReason);
                if (outcome == WsAssembleOutcome.Error)
                {
                    CloseWithAsync(closeCode, closeReason);
                    break;
                }
                if (outcome == WsAssembleOutcome.NeedMoreFragments)
                    continue;

                HandleTextMessage(textMessage);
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

        internal void FinishSessionOnReaderExit()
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
            if (cfg?.FileRootWs == true && SLDataApiModuleHost.DangerZone != null) arr.Add("file_chunks");
            if (cfg?.RoundReplay == true && SLDataApiModuleHost.Replay != null && SLDataApiModuleHost.DangerZone != null) arr.Add("round_replay");
            return arr;
        }

        private void HandleTextMessage(string text)
        {
            if (text.IndexOf('\0') >= 0)
            {
                SendError(Localization.B(231), Localization.CodeBadRequest);
                return;
            }

            JObject msg;
            try
            {
                using var sr = new StringReader(text);
                using var jr = new JsonTextReader(sr)
                {
                    DateParseHandling = DateParseHandling.None,
                    MaxDepth = ControlRequestBodyNormalizer.MaxJsonDepth,
                };
                if (JToken.Load(jr) is not JObject obj)
                {
                    SendError(Localization.B(231), Localization.CodeBadRequest);
                    return;
                }
                while (jr.Read())
                {
                    if (jr.TokenType != JsonToken.Comment)
                    {
                        SendError(Localization.B(231), Localization.CodeBadRequest);
                        return;
                    }
                }
                var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JProperty prop in obj.Properties())
                {
                    if (!seenKeys.Add(prop.Name))
                    {
                        SendError(Localization.B(231), Localization.CodeBadRequest);
                        return;
                    }
                }
                msg = obj;
            }
            catch
            {
                SendError(Localization.B(231), Localization.CodeBadRequest);
                return;
            }

            if (!_config.ControlEnabled || !RuntimeSettings.IsWsTransport)
            {
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, Localization.B(42));
                return;
            }
            if (IpBanService.IsBanned(_remoteIp))
            {
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, Localization.IpBanned);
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
                        SendError(Localization.B(232), Localization.CodeForbidden);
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
                    SendError(Localization.BF(233, type),
                        Localization.CodeInvalidArgument);
                    return;
            }
        }

        private void HandleCall(JObject msg)
        {
            JToken? reqIdToken = msg["reqId"];
            string reqId = "";
            if (reqIdToken != null && reqIdToken.Type != JTokenType.Null)
            {
                if (reqIdToken.Type != JTokenType.String && reqIdToken.Type != JTokenType.Integer)
                {
                    SendResult("", ok: false, status: 400, message: Localization.B(231), code: Localization.CodeBadRequest);
                    return;
                }
                reqId = reqIdToken.ToString();
                if (reqId.Length > 128)
                {
                    SendResult("", ok: false, status: 400, message: Localization.B(231), code: Localization.CodeBadRequest);
                    return;
                }
            }
            string path = msg["path"]?.ToString() ?? "";

            if (!_config.ControlEnabled || !RuntimeSettings.IsWsTransport)
            {
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, Localization.B(42));
                return;
            }
            if (IpBanService.IsBanned(_remoteIp))
            {
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, Localization.IpBanned);
                return;
            }

            // 每次 call 入口实时复验 Key 状态（吊销/过期/删除/降权）并使用最新权限，绝不沿用建连时缓存的权限
            if (!TryRevalidatePrincipal(out ApiKeyPrincipal? livePrincipal, out string keyInvalidReason) || livePrincipal == null)
            {
                LogNoiseService.Warn(_remoteIp, "ws_key_invalidated",
                    $"[SLDataAPI][WsControl] call 入口复验 Key 失效（key={_baselinePrincipal.Id}），以 1008 断开 from {_remoteIp}: {keyInvalidReason}");
                CloseWithAsync(ApiKeySessionPolicy.InvalidatedWsCloseCode, keyInvalidReason);
                return;
            }

            if (!HttpProtocolParser.IsValidControlPath(path))
            {
                SendResult(reqId, ok: false, status: 400,
                    message: Localization.B(234),
                    code: Localization.CodeInvalidArgument);
                return;
            }

            if (!WsCallGate.TryEnter(ref _pendingCalls, MaxConcurrentCallsPerConnection))
            {
                SendResult(reqId, ok: false, status: 429,
                    message: Localization.BF(235, MaxConcurrentCallsPerConnection),
                    code: Localization.CodeTooManyRequests);
                return;
            }

            bool dispatched = false;
            try
            {
                if (!ControlRequestBodyNormalizer.TryNormalizeWsCallBody(msg["body"], out string bodyJson, out string bodyErr))
                {
                    SendResult(reqId, ok: false, status: 400, message: bodyErr, code: Localization.CodeBadRequest);
                    return;
                }

                if (SLDataApiModuleHost.IsAuthOnlyPath(path))
                {
                    // /control/danger/status 与 /control/whoami：任意已鉴权 Key 可调用，绕过 ACL 与危险区门控
                }
                else if (SLDataApiModuleHost.IsDangerZonePath(path))
                {
                    if (SLDataApiModuleHost.DangerZone == null)
                    {
                        var (st503, body503) = SLDataApiModuleHost.BuildModuleNotLoadedResponse("SLDataAPI.Module.DangerZone", path);
                        JObject data503 = JObject.Parse(body503);
                        SendResult(reqId, ok: false, status: st503, message: data503["message"]?.ToString(), data: data503, code: SLDataApiModuleHost.CodeModuleNotLoaded);
                        return;
                    }
                    DangerGateResult gate = SLDataApiModuleHost.EvaluateDangerGate(
                        path, _config, authenticated: true, isNativeTls: _isTls, isRoot: livePrincipal.IsRoot);
                    if (!gate.Allowed)
                    {
                        SLDataApiModuleHost.TryRecordDangerGateDenial(gate, livePrincipal.Id, _remoteIp, path, bodyJson);
                        SendResult(reqId, ok: false, status: gate.Status, message: gate.Message, code: gate.Code);
                        return;
                    }
                }
                else
                {
                    bool wantWrite = EndpointAcl.IsWriteOperation(path, bodyJson);
                    if (!livePrincipal.Allows(path, wantWrite))
                    {
                        SendResult(reqId, ok: false, status: 403, message: Localization.Forbidden,
                            code: Localization.CodeForbidden);
                        return;
                    }
                }

                string actorId = livePrincipal.Id;
                dispatched = true;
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
            finally
            {
                if (!dispatched)
                    WsCallGate.Exit(ref _pendingCalls);
            }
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
    }
}
