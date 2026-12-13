// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Auth;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MEC;
using SLDataAPI.Control;
using SLDataAPI.Services;
using VoiceChat;
using VoiceChat.Networking;
using Player = LabApi.Features.Wrappers.Player;

namespace SLDataAPI.Voice;

/// <summary>
/// 游戏内语音转发服务（v2.3 推出，代号 SPY；当前代号 GIS,GNSS,RS!）。
///
/// 原理：LabAPI 的 SendingVoiceMessage 事件打在
/// VoiceTransceiver.ServerReceiveMessage 上——服务器端收到的所有语音
/// （近距离/对讲机/Intercom/SCP 频道…）都经过这里。每个包是独立的
/// Opus 帧（10ms @48kHz = 480 样本，约 100 包/秒——实测 Decode 返回 480），
/// 解码器按说话者分开维护（Opus 有状态）。
/// 解码为 48kHz 单声道 float32 PCM 后，通过 WebSocket 推送给监听端。
///
/// 端点（独立端口，默认 8082）：
///   GET /ws?key=xxx           → WebSocket 升级，实时语音流（二进制帧）
///   GET /status?key=xxx       → JSON：当前正在说话的玩家（昵称/角色/频道）
///
/// 鉴权：API Key（Authorization: Bearer / X-SLDataAPI-Key；与控制面同一套，不再使用 ControlToken）。
/// 未完成握手的连接占用独立 pending 池，不占已鉴权 MaxClients 席位。
/// 全部在主线程协程中轮询，避免线程安全问题（同 VoiceStreamPlugin 方案）。
///
/// 注意：按"说话者"维护的状态一律用 netId（uint）做键，绝不用 ReferenceHub——
/// 玩家断开后 Hub 的 GameObject 被销毁，ReferenceHub.GetHashCode 会抛 NRE，
/// 进而杀死 MEC 协程、整个转发停摆（线上真实踩过的坑）。
/// </summary>
public static class VoiceService
{
    private const int MaxClients = 8;               // 已鉴权监听客户端上限（防连接耗尽）
    private const int MaxPendingClients = 8;        // 未握手连接上限（与 MaxClients 分开，避免占满鉴权席位）
    private const float HandshakeTimeoutSec = 10f;  // 连接后完成握手的最长时间（防 Slowloris 式占用）
    private const float UnwritableDropSec = 3f;     // 发送缓冲持续不可写的判死时间（防主线程卡服）
    private const long MaxMessageBytes = 256 * 1024; // 入站单帧长度上限（L-02，防长度回绕/超大分配）

    private static TcpListener? _listener;
    private static CoroutineHandle _coroutine;
    private static volatile bool _running;
    private static readonly List<VoiceClient> Clients = new();
    private static readonly Queue<PcmPacket> OutQueue = new();
    private static readonly Dictionary<uint, VoiceChat.Codec.OpusDecoder> Decoders = new();
    // SCP-939 拟声录音（MimicryTransmitter）在客户端使用独立 OpusEncoder（encoderId=1），
    // 与主麦克风（encoderId=0）必须分轨解码，避免同时开麦与播录音（含 15.0 Intercom 拟声广播）时互相污染解码器状态。
    private static readonly Dictionary<uint, VoiceChat.Codec.OpusDecoder> MimicryDecoders = new();
    private static readonly Dictionary<uint, VoiceActivity> Activities = new();
    private static readonly Dictionary<uint, float> _lastPacketTime = new();
        // 每个说话者最近一个包的 FNV 哈希：LabAPI 的 SendingVoiceMessage 每个语音包
        // 只触发一次，这里按内容哈希判重属于纵深防御（防止未来事件源叠加导致重复入队）。
        // 绝不能用 (帧号,频道,长度) 判重——本作语音是 10ms Opus 帧（480 样本，约 100 包/秒），
        // 同一帧内常有两个长度相同的不同包，误删会丢掉一半音频（听着"混乱"的元凶）。
        private static readonly Dictionary<uint, ulong> _dupSeen = new();
        private static readonly Dictionary<uint, ulong> _mimicryDupSeen = new();
    private const int MaxQueuedPackets = 4096;
    private const int MaxSamplesPerPacket = 48000 * 120 / 1000;

    // 诊断统计（限流日志用）
    private static int _pktCount;
    private static int _totalPackets;
    private static float _lastStatsLog;
    private static float _lastHeartbeat;
    private static float _lastWarnLog;
    private static float _lastConnLog;
    private static int _keyCheckPending;
    private static long _lastObservedKeyGen;
    private static int _lastKeySweepTick;
    private const int KeySweepIntervalMs = 2_000;

    // ────────────── 生命周期 ──────────────

    public static void Start(int port)
    {
        if (_running) return;
        try
        {
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
        }
        catch (Exception ex)
        {
            _listener = null;
            Log.Error($"[SLDataAPI] 语音服务无法监听端口 {port}: {ex.Message}");
            return;
        }
        _running = true;
        _lastObservedKeyGen = ApiKeyService.Generation;
        _lastKeySweepTick = Environment.TickCount;
        Interlocked.Exchange(ref _keyCheckPending, 0);
        ApiKeyService.KeysChanged += OnApiKeysChanged;
        _coroutine = Timing.RunCoroutine(Tick());
        LogNoiseService.Verbose($"[SLDataAPI] 语音转发已启动: ws://<服务器IP>:{port}/ws");
    }

    public static void Stop()
    {
        if (!_running) return;
        _running = false;
        ApiKeyService.KeysChanged -= OnApiKeysChanged;
        if (_coroutine.IsRunning) Timing.KillCoroutines(_coroutine);
        try { _listener?.Stop(); } catch { /* 忽略 */ }
        _listener = null;
        foreach (var c in Clients)
        {
            try { c.Dispose(); } catch { /* 忽略 */ }
        }
        Clients.Clear();
        OutQueue.Clear();
        foreach (var d in Decoders.Values)
        {
            try { d.Dispose(); } catch { /* 忽略 */ }
        }
        Decoders.Clear();
        foreach (var d in MimicryDecoders.Values)
        {
            try { d.Dispose(); } catch { /* 忽略 */ }
        }
        MimicryDecoders.Clear();
        Activities.Clear();
        _lastPacketTime.Clear();
        _dupSeen.Clear();
        _mimicryDupSeen.Clear();
    }

    // ────────────── 语音事件入口（主线程事件回调） ──────────────

    /// <summary>语音事件入口：解码 Opus → 入队推送 + 更新说话状态。</summary>
    public static void HandleIncoming(Player? player, VoiceMessage msg)
    {
        if (!_running || player == null)
            return;

        // Speaker 优先取消息里的，缺失时退回玩家自身的 Hub
        ReferenceHub? speaker = msg.Speaker;
        if (speaker == null)
        {
            try { speaker = player.ReferenceHub; } catch { /* 忽略 */ }
        }
        if (speaker == null)
        {
            RateLimitedWarn("[SLDataAPI] 语音包被跳过: speaker 为 null");
            return;
        }

        uint netId;
        try { netId = speaker.netId; }
        catch (Exception ex)
        {
            RateLimitedWarn($"[SLDataAPI] 读取 netId 失败: {ex.Message}");
            return;
        }

        bool isMimicryStream = msg.Channel == VoiceChatChannel.Mimicry;
        var dupMap = isMimicryStream ? _mimicryDupSeen : _dupSeen;

        // 同一包去重：按内容哈希判重（Mimicry 拟声与常规麦分开追踪），
        // 两个不同的真实语音包（即使同帧同频道同长度）绝不会被误删。
        ulong hash = FnvHash(msg.Data, msg.DataLength);
        if (dupMap.TryGetValue(netId, out ulong prevHash) && prevHash == hash)
            return;
        dupMap[netId] = hash;

        var decoderMap = isMimicryStream ? MimicryDecoders : Decoders;
        VoiceChat.Codec.OpusDecoder dec;
        if (!decoderMap.TryGetValue(netId, out dec!))
        {
            try { dec = new VoiceChat.Codec.OpusDecoder(); }
            catch (Exception ex)
            {
                Log.Error($"[SLDataAPI] 创建 Opus 解码器失败: {ex}");
                return;
            }
            decoderMap[netId] = dec;
        }

        float[] buf = new float[MaxSamplesPerPacket];
        int samples;
        try { samples = dec.Decode(msg.Data, msg.DataLength, buf); }
        catch (Exception ex)
        {
            // 解码器状态损坏时自愈：丢弃重建，下一包恢复
            RateLimitedWarn($"[SLDataAPI] Opus 解码异常(已重置解码器): {ex.Message}");
            try { dec.Dispose(); } catch { /* 忽略 */ }
            decoderMap.Remove(netId);
            return;
        }
        if (samples <= 0) return;

        // 15.0 生效频道修正（对齐 StandardVoiceModule.ValidateReceive 优先级）：
        // SendingVoiceMessage 触发早于 ValidateReceive；回合结算阶段（RoundSummary.SummaryActive）
        // 除 Mimicry 外优先映射为 RoundSummary，非结算阶段满足 Intercom.CheckPerms 时映射为 Intercom；14.x 保持原值。
        byte effectiveChannel = (byte)msg.Channel;
#if SCPSL15
        try
        {
            bool roundSummaryActive = global::RoundSummary.SummaryActive;
            bool intercomBroadcast = !roundSummaryActive && PlayerRoles.Voice.Intercom.CheckPerms(speaker, msg.Channel);
            effectiveChannel = ScpSl15Compat.ResolveEffectiveVoiceChannel(
                (byte)msg.Channel, intercomBroadcast, roundSummaryActive);
        }
        catch { /* 忽略 */ }
#endif

        float now = UnityEngine.Time.time;

        // 说话状态（/status 用）：角色实时读。role_code 固定为 RoleTypeId 成员名，不随 language 变化。
        string roleCn = Localization.T("未知", "Unknown");
        string roleCode = "";
        try
        {
            roleCode = player.Role.ToString();
            roleCn = Localization.VoiceRoleText(roleCode);
        }
        catch { /* 忽略 */ }

        // 录音取证（可选）：复用解码结果，主线程入队、后台线程写盘；传入 player 供 sidecar 惰性采样快照
        int playerId = 0;
        try { playerId = player.PlayerId; } catch { /* 忽略 */ }
        VoiceRecorder.HandlePcm(netId, buf, samples,
            player.Nickname ?? "?", player.UserId ?? "?", roleCn, effectiveChannel,
            playerId, player);

        bool? onLandline = LandlineCallProbe.TryIsOnLandline(speaker);

        Activities[netId] = new VoiceActivity
        {
            PlayerId = player.PlayerId,
            Nickname = player.Nickname ?? "?",
            UserId = player.UserId ?? "?",
            Role = roleCn,
            RoleCode = roleCode,
            Channel = effectiveChannel,
            OnLandline = onLandline,
            LastSeen = now
        };

        // 诊断：语音包每 10 秒打一行统计（证明 事件触发→解码→入队 全链路通）
        _pktCount++;
        _totalPackets++;
        if (now - _lastStatsLog > 10f)
        {
            _lastStatsLog = now;
            // 诊断统计：降为 Debug 级（受 config.debug 开关控制），避免说话时每 10 秒刷一条 Info 占控制台
            Log.Debug($"[SLDataAPI] 语音流活跃: 近10秒 {_pktCount} 包, 最近说话者={player.Nickname} channel={effectiveChannel} samples={samples} clients={Clients.Count}");
            _pktCount = 0;
        }

        // 有已鉴权监听客户端才拷贝 PCM（省内存；pending 不计入）
        if (CountAuthenticated() == 0) return;

        // 新一段讲话检测：距上次该说话者的包超过 800ms 视为新一轮，
        // 强制重发 speaker 帧（客户端按 1.5s 超时清理条目，静默后再次说话
        // 若频道/角色未变会被去重逻辑跳过 → 前端有声音但不显示说话者的根因）
        bool newBurst = false;
        if (_lastPacketTime.TryGetValue(netId, out float lastT))
        {
            if (now - lastT > 0.8f) newBurst = true;
        }
        else newBurst = true;
        _lastPacketTime[netId] = now;

        var pkt = new PcmPacket
        {
            Channel = effectiveChannel,
            PlayerId = (ushort)(player.PlayerId & 0xFFFF),
            Nickname = player.Nickname ?? "?",
            UserId = player.UserId ?? "?",
            Role = roleCn,
            RoleCode = roleCode,
            OnLandline = onLandline,
            NewBurst = newBurst,
            Samples = new float[samples]
        };
        Array.Copy(buf, pkt.Samples, samples);

        OutQueue.Enqueue(pkt);
        while (OutQueue.Count > MaxQueuedPackets) OutQueue.Dequeue();
    }

    /// <summary>清理长时间未说话的播放器解码器/状态（Tick 内调用）。netId 键，无 Hub 访问。</summary>
    private static void Cleanup()
    {
        try
        {
            if (Decoders.Count == 0 && MimicryDecoders.Count == 0 && Activities.Count == 0 &&
                _lastPacketTime.Count == 0 && _dupSeen.Count == 0 && _mimicryDupSeen.Count == 0)
                return;
            float now = UnityEngine.Time.time;
            List<uint>? stale = null;
            foreach (var kv in Activities)
            {
                if (now - kv.Value.LastSeen > 6f)
                    (stale ??= new List<uint>()).Add(kv.Key);
            }
            // 清扫仅发出 0 采样帧（未写入 Activities）遗留的孤立解码器与去重键，防止原生 OpusDecoder 泄漏
            CollectOrphanedNetIds(Decoders.Keys, ref stale);
            CollectOrphanedNetIds(MimicryDecoders.Keys, ref stale);
            CollectOrphanedNetIds(_dupSeen.Keys, ref stale);
            CollectOrphanedNetIds(_mimicryDupSeen.Keys, ref stale);
            CollectOrphanedNetIds(_lastPacketTime.Keys, ref stale);
            if (stale != null)
            {
                foreach (uint netId in stale)
                {
                    if (Decoders.TryGetValue(netId, out var dec))
                    {
                        try { dec.Dispose(); } catch { /* 忽略 */ }
                        Decoders.Remove(netId);
                    }
                    if (MimicryDecoders.TryGetValue(netId, out var mdec))
                    {
                        try { mdec.Dispose(); } catch { /* 忽略 */ }
                        MimicryDecoders.Remove(netId);
                    }
                    Activities.Remove(netId);
                    VoiceRecorder.OnSpeakerGone(netId);
                    _lastPacketTime.Remove(netId);
                    _dupSeen.Remove(netId);
                    _mimicryDupSeen.Remove(netId);
                }
            }
        }
        catch (Exception ex)
        {
            RateLimitedWarn($"[SLDataAPI] Cleanup 异常: {ex.Message}");
        }
    }

    private static void CollectOrphanedNetIds(IEnumerable<uint> keys, ref List<uint>? stale)
    {
        foreach (uint netId in keys)
        {
            if (!Activities.ContainsKey(netId))
                (stale ??= new List<uint>()).Add(netId);
        }
    }

    // ────────────── 主循环（MEC 协程，主线程每帧） ──────────────

    private static IEnumerator<float> Tick()
    {
        while (_running)
        {
            // 任何异常都不能逃出协程（MEC 会把抛异常的协程直接杀掉）
            try { TickOnce(); }
            catch (Exception ex)
            {
                RateLimitedWarn($"[SLDataAPI] 语音主循环异常: {ex.Message}");
            }
            yield return Timing.WaitForOneFrame;
        }
    }

    private static void OnApiKeysChanged(ApiKeyChangeEventArgs ev)
    {
        // 主线程协程将在下一帧立刻执行 Key 复验与 1008 断连，避免跨线程直接操作 Clients 列表
        Interlocked.Exchange(ref _keyCheckPending, 1);
    }

    private static void RevalidateAuthenticatedClientsIfNeeded()
    {
        int tick = Environment.TickCount;
        if (unchecked(tick - _lastKeySweepTick) >= KeySweepIntervalMs)
        {
            _lastKeySweepTick = tick;
            try { ApiKeyService.SweepExpiredKeys(); } catch { /* 忽略 */ }
        }

        long currentGen = ApiKeyService.Generation;
        if (Interlocked.Exchange(ref _keyCheckPending, 0) == 0 && currentGen == _lastObservedKeyGen)
            return;

        _lastObservedKeyGen = currentGen;
        DateTime now = DateTime.UtcNow;
        for (int i = Clients.Count - 1; i >= 0; i--)
        {
            VoiceClient c = Clients[i];
            if (!c.IsOpen || !c.Authenticated || c.Principal == null)
                continue;

            ApiKeyService.TryGetActivePrincipal(c.Principal.Fingerprint, out ApiKeyPrincipal? latest);
            ApiKeySessionCheckResult check = ApiKeySessionPolicy.EvaluateSession(
                c.Principal,
                latest,
                now,
                requiredReadPath: "voice:/ws");
            if (!check.IsValid)
            {
                LogNoiseService.Warn(c.ClientIp, "voice_key_invalidated",
                    $"[SLDataAPI][Voice] 语音会话 Key 已失效（key={c.Principal.Id}），以 1008 断开: {check.GetCloseReasonText()}");
                c.CloseWithCode(ApiKeySessionPolicy.InvalidatedWsCloseCode, check.GetCloseReasonText());
                try { c.Dispose(); } catch { /* 忽略 */ }
                Clients.RemoveAt(i);
            }
        }
    }

    private static void TickOnce()
    {
        // 0. 密钥变更或定时过期巡检：立刻以 1008 断开 Key 已失效的已鉴权语音监听会话
        RevalidateAuthenticatedClientsIfNeeded();

        // 1. 接受新连接：pending 与已鉴权分池。未握手连接不得占满 MaxClients。
        try
        {
            while (_listener != null && _listener.Pending())
            {
                Socket sock = _listener.AcceptSocket();
                if (CountPending() >= MaxPendingClients)
                {
                    RateLimitedWarn($"[SLDataAPI] 语音未握手连接数已满（上限 {MaxPendingClients}），已拒绝新连接");
                    try { sock.Close(); } catch { /* 忽略 */ }
                    continue;
                }
                Clients.Add(new VoiceClient(sock));
                RateLimitedInfo("语音监听客户端已连接", CountAuthenticated());
            }
        }
        catch (Exception ex) when (_running)
        {
            RateLimitedWarn($"[SLDataAPI] 语音 Accept 异常: {ex.Message}");
        }

        // 2. 驱动每个客户端（握手/读帧/清理；含握手超时判定）
        for (int i = Clients.Count - 1; i >= 0; i--)
        {
            VoiceClient c = Clients[i];
            try
            {
                c.Pump();
                if (!c.IsOpen || c.HandshakeTimedOut)
                {
                    try { c.Dispose(); } catch { /* 忽略 */ }
                    Clients.RemoveAt(i);
                }
            }
            catch (Exception)
            {
                try { c.Dispose(); } catch { /* 忽略 */ }
                Clients.RemoveAt(i);
            }
        }

        // 3. 推送语音包
        int sent = 0;
        while (OutQueue.Count > 0 && sent < 32)
        {
            PcmPacket pkt = OutQueue.Dequeue();
            foreach (var c in Clients)
            {
                if (c.IsOpen && c.Authenticated)
                    c.SendVoice(pkt);
            }
            sent++;
        }

        // 4. 清理超时解码器
        Cleanup();

        // 5. 心跳日志：低频巡检（5 分钟一条），确认服务还活着（累计包数用于区分"没人说话"）
        float now = UnityEngine.Time.time;
        if (now - _lastHeartbeat > 300f)
        {
            _lastHeartbeat = now;
            LogNoiseService.Verbose($"[SLDataAPI] 语音心跳: 累计语音包={_totalPackets}, 已鉴权监听={CountAuthenticated()}/{MaxClients}, 握手中={CountPending()}/{MaxPendingClients}, 活跃说话者={Activities.Count}");
        }
    }

    // ────────────── /status JSON ──────────────

    public static string BuildStatusJson()
    {
        var sb = new StringBuilder();
        sb.Append("{\"ok\":true,\"speakers\":[");
        bool first = true;
        foreach (var kv in Activities)
        {
            if (UnityEngine.Time.time - kv.Value.LastSeen > 1.5f) continue; // 1.5s 内无新包视为停止
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"playerid\":").Append(kv.Value.PlayerId)
              .Append(",\"nickname\":\"").Append(JsonEscape(kv.Value.Nickname))
              .Append("\",\"userid\":\"").Append(JsonEscape(kv.Value.UserId))
              .Append("\",\"role\":\"").Append(JsonEscape(kv.Value.Role))
              .Append("\",\"channel\":").Append(kv.Value.Channel)
              .Append(",\"role_code\":\"").Append(JsonEscape(kv.Value.RoleCode))
              .Append('"');
            if (kv.Value.OnLandline.HasValue)
                sb.Append(",\"on_landline\":").Append(kv.Value.OnLandline.Value ? "true" : "false");
            sb.Append('}');
        }
        sb.Append("],\"lang\":\"").Append(JsonEscape(Localization.Language)).Append("\"}");
        return sb.ToString();
    }

    private static int CountAuthenticated()
    {
        int n = 0;
        foreach (var c in Clients)
        {
            if (c.Authenticated) n++;
        }
        return n;
    }

    private static int CountPending()
    {
        int n = 0;
        foreach (var c in Clients)
        {
            if (c.IsOpen && !c.Authenticated) n++;
        }
        return n;
    }

    // ────────────── 内部类型 ──────────────

    internal class PcmPacket
    {
        public byte Channel;
        public ushort PlayerId;
        public string Nickname = "";
        public string UserId = "";
        public string Role = "";
        public string RoleCode = "";
        public bool? OnLandline;
        public bool NewBurst;
        public float[] Samples = Array.Empty<float>();
    }

    private class VoiceActivity
    {
        public int PlayerId;
        public string Nickname = "";
        public string UserId = "";
        public string Role = "";
        public string RoleCode = "";
        public byte Channel;
        public bool? OnLandline;
        public float LastSeen;
    }

    // ────────────── 诊断日志限流 ──────────────

    private static void RateLimitedWarn(string message)
    {
        float now = UnityEngine.Time.time;
        if (now - _lastWarnLog > 10f)
        {
            _lastWarnLog = now;
            Log.Warn(message);
        }
    }

    private static void RateLimitedInfo(string what, int count)
    {
        float now = UnityEngine.Time.time;
        if (now - _lastConnLog > 10f)
        {
            _lastConnLog = now;
            LogNoiseService.Verbose($"[SLDataAPI] {what} (共 {count})");
        }
    }

    // ────────────── 单个客户端连接（HTTP 握手 + WS 帧） ──────────────

    private class VoiceClient : IDisposable
    {
        private readonly Socket _socket;
        private readonly NetworkStream _stream;
        private readonly byte[] _inBuf = new byte[4096];
        private int _inLen;
        private int _state; // 0=HTTP 待握手 1=已握手
        private int _frameSeq;

        // ── 同端口 TLS（contract v1）──
        // 传输状态：Undecided=尚未收到首字节；Plain=明文（沿用原 Socket 非阻塞读写）；
        // TlsHandshaking=后台线程握手中；Tls=握手完成（后台线程阻塞读 SslStream → 收件队列，主线程写）；Failed=握手失败。
        private const int TransportUndecided = 0, TransportPlain = 1, TransportTlsHandshaking = 2, TransportTls = 3, TransportFailed = -1;
        private const int MaxTlsRxQueueBytes = 64 * 1024;
        private volatile int _transport;
        private volatile SslStream? _ssl;
        private readonly object _rxLock = new();
        private readonly Queue<byte[]> _rxQueue = new();
        private int _rxQueuedBytes;
        private volatile bool _rxClosed;
        private readonly object _txLock = new();
        private readonly TlsMode _tlsMode;
        private ApiKeyPrincipal? _principal;
        private string _clientIp = "";

        public bool IsTls => _transport == TransportTls;

        public bool IsOpen => _socket.Connected && _state >= 0;
        public bool Authenticated => _state == 1;
        public ApiKeyPrincipal? Principal => _principal;
        public string ClientIp => _clientIp;

        /// <summary>连接时间（主线程时钟）：超过 HandshakeTimeoutSec 仍未完成握手则超时。</summary>
        // 用真实时钟（不受 timeScale 影响）：服务器进入 idle mode 时 Time.time 几乎停滞，
        // 用它计时会让未握手的连接（含卡在 TLS 握手前的连接）永不超时。
        private readonly int _connectedTick = Environment.TickCount;

        /// <summary>握手超时判定——连上后不发/慢发 HTTP 头的连接（Slowloris 式占用）强制断开。</summary>
        public bool HandshakeTimedOut =>
            _state == 0 && unchecked(Environment.TickCount - _connectedTick) > (int)(HandshakeTimeoutSec * 1000);

        public VoiceClient(Socket socket)
        {
            _socket = socket;
            _socket.NoDelay = true;
            _socket.ReceiveTimeout = 1;
            // ★ 卡服防护：发送超时兜底。发送缓冲满时 Socket.Send 会阻塞到超时；
            // 这里是主线程协程，绝不允许多帧/无限期阻塞（配合 PrepareSend 的 Poll 守卫，
            // 正常情况下永远走不到这个超时）。
            _socket.SendTimeout = 250;
            _stream = new NetworkStream(socket, false);
            _tlsMode = TlsCertificateService.Mode;
            // tls_mode: off → 不嗅探，直接明文（与引入 TLS 前完全一致）
            _transport = TlsPolicy.ShouldSniff(_tlsMode) ? TransportUndecided : TransportPlain;
        }

        public void Pump()
        {
            if (_state < 0) return;
            try
            {
                if (_transport == TransportUndecided)
                {
                    // 主线程不阻塞：只有已有字节可读时才窥视首字节（握手超时由 HandshakeTimedOut 兜底）
                    if (_socket.Available <= 0) return;
                    byte[] first = new byte[1];
                    int pn = _socket.Receive(first, 0, 1, SocketFlags.Peek);
                    if (pn <= 0) { _state = -1; return; }
                    if (TlsPolicy.IsTlsClientHello(_tlsMode, first[0]))
                    {
                        StartTlsInBackground();
                        return;
                    }
                    _transport = TransportPlain;
                }

                if (_transport == TransportTlsHandshaking) return; // 等后台握手
                if (_transport == TransportFailed) { _state = -1; return; }

                if (_transport == TransportTls)
                {
                    DrainTlsRx();
                }
                else
                {
                    while (_socket.Available > 0 && _inLen < _inBuf.Length)
                    {
                        int n = _socket.Receive(_inBuf, _inLen, _inBuf.Length - _inLen, SocketFlags.None);
                        if (n <= 0) { _state = -1; return; }
                        _inLen += n;
                    }
                }

                if (_state == 0)
                {
                    int headerEnd = FindHeaderEnd();
                    if (headerEnd >= 0)
                    {
                        string header = Encoding.ASCII.GetString(_inBuf, 0, headerEnd);
                        _inLen = 0;
                        HandleHttp(header);
                    }
                }
                else if (_state == 1)
                {
                    ProcessWsFrames();
                }

                if (_transport == TransportTls && _rxClosed && _state >= 0)
                {
                    lock (_rxLock)
                    {
                        if (_rxQueue.Count == 0) _state = -1; // 对端关闭且已处理完全部入站数据
                    }
                }
            }
            catch (SocketException) { _state = -1; }
            catch (IOException) { _state = -1; }
        }

        /// <summary>
        /// 后台线程：TLS 握手 + 阻塞读循环（主线程协程绝不能阻塞在握手 / SslStream.Read 上）。
        /// 握手总时长受 HandshakeTimedOut（连接后 10s 未完成 HTTP 握手即断开）约束：
        /// 主线程超时 Dispose 关闭 socket，后台的 AuthenticateAsServer / Read 随即抛出并退出。
        /// </summary>
        private void StartTlsInBackground()
        {
            var cert = TlsCertificateService.Current;
            if (cert == null) { _transport = TransportFailed; _state = -1; return; }
            _transport = TransportTlsHandshaking;
            var t = new Thread(() =>
            {
                SslStream? ssl = null;
                try
                {
                    _socket.ReceiveTimeout = (int)(HandshakeTimeoutSec * 1000);
                    ssl = new SslStream(new NetworkStream(_socket, false), leaveInnerStreamOpen: false);
                    ssl.AuthenticateAsServer(cert, false, TlsPolicy.ServerProtocols, false);
                    _socket.ReceiveTimeout = 0; // 已握手：读循环阻塞等待（Dispose 关闭 socket 时退出）
                    _ssl = ssl;
                    _transport = TransportTls;
                }
                catch (Exception ex)
                {
                    try { ssl?.Dispose(); } catch { /* 忽略 */ }
                    _transport = TransportFailed;
                    Log.Debug($"[SLDataAPI][Voice] TLS 握手失败: {ex.GetType().Name}: {ex.Message}");
                    return;
                }

                var buf = new byte[4096];
                try
                {
                    while (_state >= 0)
                    {
                        int n = ssl.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        var chunk = new byte[n];
                        Buffer.BlockCopy(buf, 0, chunk, 0, n);
                        lock (_rxLock)
                        {
                            // 入站只有 HTTP 头与 ping/close 小帧：积压超限说明对端在灌数据，判死
                            if (_rxQueuedBytes + n > MaxTlsRxQueueBytes) break;
                            _rxQueue.Enqueue(chunk);
                            _rxQueuedBytes += n;
                        }
                    }
                }
                catch { /* 连接关闭 / 超时 */ }
                finally { _rxClosed = true; }
            })
            {
                IsBackground = true,
                Name = "SLDataAPI-VoiceTls",
            };
            t.Start();
        }

        /// <summary>主线程：把后台收到的明文搬进 _inBuf（容量满则留在队列里下一轮再搬）。</summary>
        private void DrainTlsRx()
        {
            lock (_rxLock)
            {
                while (_rxQueue.Count > 0 && _inLen < _inBuf.Length)
                {
                    byte[] chunk = _rxQueue.Peek();
                    int space = _inBuf.Length - _inLen;
                    if (chunk.Length <= space)
                    {
                        Buffer.BlockCopy(chunk, 0, _inBuf, _inLen, chunk.Length);
                        _inLen += chunk.Length;
                        _rxQueue.Dequeue();
                        _rxQueuedBytes -= chunk.Length;
                    }
                    else
                    {
                        Buffer.BlockCopy(chunk, 0, _inBuf, _inLen, space);
                        _inLen += space;
                        var rest = new byte[chunk.Length - space];
                        Buffer.BlockCopy(chunk, space, rest, 0, rest.Length);
                        _rxQueue.Dequeue();
                        _rxQueuedBytes -= space;
                        // 放回队首：Queue 不支持 push-front，重建
                        var tmp = new Queue<byte[]>();
                        tmp.Enqueue(rest);
                        while (_rxQueue.Count > 0) tmp.Enqueue(_rxQueue.Dequeue());
                        while (tmp.Count > 0) _rxQueue.Enqueue(tmp.Dequeue());
                        break;
                    }
                }
            }
        }

        /// <summary>统一写出：明文走 Socket.Send；TLS 走 SslStream.Write（调用方已做 PrepareSend 可写性检查）。</summary>
        private void WriteRaw(byte[] data)
        {
            var ssl = _ssl;
            if (_transport == TransportTls && ssl != null)
            {
                lock (_txLock)
                {
                    ssl.Write(data, 0, data.Length);
                    ssl.Flush();
                }
            }
            else
            {
                _socket.Send(data);
            }
        }

        private int FindHeaderEnd()
        {
            for (int i = 0; i + 3 < _inLen; i++)
            {
                if (_inBuf[i] == '\r' && _inBuf[i + 1] == '\n' && _inBuf[i + 2] == '\r' && _inBuf[i + 3] == '\n')
                    return i + 4;
            }
            return -1;
        }

        private void HandleHttp(string header)
        {
            string firstLine = header.Split('\n')[0];
            string[] parts = firstLine.Split(' ');
            if (parts.Length < 2) { _state = -1; return; }
            string method = parts[0];
            string path = parts[1];

            string tcpIp = "";
            try { tcpIp = ((IPEndPoint)_socket.RemoteEndPoint).Address.ToString(); } catch { /* 忽略 */ }
            string? xff = ExtractCombinedHeader(header, "X-Forwarded-For");
            string clientIp = TrustedProxyPolicy.ResolveClientIp(tcpIp, xff, Plugin.Instance?.Config.TrustedProxies);

            if (IpBanService.IsBanned(clientIp))
            {
                string displayIp = IpBanPolicy.TryNormalizeIp(clientIp, out string normIp) ? normIp : clientIp;
                LogNoiseService.Warn(displayIp, "ip_banned", $"已拦截被封禁 IP 的语音请求: {displayIp}");
                SendHttp("403 Forbidden", "application/json", VoiceErrorJson(Localization.IpBanned, Localization.CodeIpBanned));
                _state = -1;
                return;
            }

            // tls_mode: required：明文语音连接（WS 升级与 /status）一律 426（data.code = tls_required）
            if (TlsPolicy.IsPlaintextRejected(_tlsMode, IsTls))
            {
                SendHttp("426 Upgrade Required", "application/json", TlsPolicy.BuildTlsRequiredJson());
                _state = -1;
                return;
            }

            // v2.6.0 推出，代号 PEAK：语音口 API Key（Authorization: Bearer / X-SLDataAPI-Key）；不再接受 X-Control-Token / ?key=
            string? key = ApiKeyService.ExtractKeyFromRawHeader(header);

            if (!ApiKeyService.TryAuthenticate(clientIp, key, out var principal, out string authErr, out string authCode) || principal == null)
            {
                LogNoiseService.Warn(clientIp, "auth", $"[SLDataAPI][Voice] 鉴权失败 from {clientIp}: {authErr}");
                SendHttp("401 Unauthorized", "application/json", VoiceErrorJson(authErr, authCode));
                _state = -1;
                return;
            }

            // 去掉 query 再匹配路径
            string pathOnly = path;
            int q = pathOnly.IndexOf('?');
            if (q >= 0) pathOnly = pathOnly.Substring(0, q);

            if (method == "GET" && pathOnly.StartsWith("/ws", StringComparison.OrdinalIgnoreCase))
            {
                if (!principal.Allows("voice:/ws", wantWrite: false))
                {
                    SendHttp("403 Forbidden", "application/json",
                        VoiceErrorJson(Localization.T("API Key 未授权 voice:/ws", "API key is not authorized for voice:/ws"),
                            Localization.CodeForbidden));
                    _state = -1;
                    return;
                }
                if (CountAuthenticated() >= MaxClients)
                {
                    SendHttp("503 Service Unavailable", "application/json",
                        VoiceErrorJson(Localization.T("语音已鉴权监听数已满", "Voice listener limit reached"),
                            Localization.CodeServiceUnavailable));
                    _state = -1;
                    return;
                }
                if (TryHandshake(header))
                {
                    _principal = principal;
                    _clientIp = clientIp;
                    _state = 1;
                    string fp = _tlsMode == TlsMode.Off || TlsCertificateService.Fingerprint == null
                        ? "null" : "\"" + JsonEscape(TlsCertificateService.Fingerprint) + "\"";
                    SendWsFrame(0x1, Encoding.UTF8.GetBytes(
                        "{\"type\":\"hello\",\"sampleRate\":48000,\"channels\":1,\"format\":\"float32\"," +
                        "\"tls\":" + (IsTls ? "true" : "false") + ",\"cert_fingerprint\":" + fp +
                        ",\"lang\":\"" + JsonEscape(Localization.Language) + "\"}"));
                }
                else _state = -1;
                return;
            }

            if (method == "GET" && pathOnly.StartsWith("/status", StringComparison.OrdinalIgnoreCase))
            {
                if (!principal.Allows("voice:/status", wantWrite: false))
                {
                    SendHttp("403 Forbidden", "application/json",
                        VoiceErrorJson(Localization.T("API Key 未授权 voice:/status", "API key is not authorized for voice:/status"),
                            Localization.CodeForbidden));
                    _state = -1;
                    return;
                }
                SendHttp("200 OK", "application/json", BuildStatusJson());
                _state = -1;
                return;
            }

            SendHttp("404 Not Found", "application/json",
                VoiceErrorJson(Localization.T("not found", "not found"), Localization.CodeNotFound));
            _state = -1;
        }

        private bool TryHandshake(string header)
        {
            string? wsKey = null;
            foreach (var line in header.Split('\n'))
            {
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                string name = line.Substring(0, idx).Trim();
                if (name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                    wsKey = line.Substring(idx + 1).Trim();
            }
            if (wsKey == null) return false;

            string accept = Convert.ToBase64String(
                SHA1.Create().ComputeHash(Encoding.ASCII.GetBytes(wsKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));

            string response =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n" +
                "\r\n";
            WriteRaw(Encoding.ASCII.GetBytes(response));
            return true;
        }

        private void ProcessWsFrames()
        {
            while (_inLen >= 2)
            {
                int b0 = _inBuf[0];
                int b1 = _inBuf[1];
                int opcode = b0 & 0x0F;
                bool masked = (b1 & 0x80) != 0;
                long len = b1 & 0x7F;
                int off = 2;
                if (len == 126)
                {
                    if (_inLen < 4) return;
                    len = (_inBuf[2] << 8) | _inBuf[3];
                    off = 4;
                }
                else if (len == 127)
                {
                    if (_inLen < 10) return;
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | _inBuf[2 + i];
                    off = 10;
                }

                // ★ 帧长度上限（L-02）：声明 2^32 长度时 (int)len 会回绕成 0 绕过缓冲检查，
                //   再 new byte[len] 抛 OverflowException 逃逸 Pump 的 catch——超限直接断连
                if (len > MaxMessageBytes)
                {
                    _state = -1;
                    return;
                }

                byte[]? mask = null;
                if (masked)
                {
                    if (_inLen < off + 4) return;
                    mask = new byte[4];
                    Array.Copy(_inBuf, off, mask, 0, 4);
                    off += 4;
                }
                // ★ N-01：区分「尚未收全」与「永远装不下」——_inBuf 固定 4096 字节，
                //   声明长度超过缓冲的帧即使等再多轮也收不全（Pump 无法再读），
                //   会永久卡死连接槽。合法入站帧只有 ping/close（都很小），直接断连。
                int total = off + (int)len;
                if (total > _inBuf.Length)
                {
                    _state = -1;
                    return;
                }
                if (_inLen < total) return; // 尚未收全：等下一轮 Pump

                byte[] payload = new byte[len];
                Array.Copy(_inBuf, off, payload, 0, (int)len);
                if (mask != null)
                    for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];

                int consumed = off + (int)len;
                Array.Copy(_inBuf, consumed, _inBuf, 0, _inLen - consumed);
                _inLen -= consumed;

                if (opcode == 0x8) { _state = -1; return; }       // close
                if (opcode == 0x9) { SendWsFrame(0xA, payload); } // ping → pong
            }
        }

        /// <summary>推送语音：说话者信息帧只在频道/角色变化或新一轮讲话时发（减少文本帧抢占带宽），
        /// 语音帧每包都发（含 channel/playerId，前端据此追踪频道切换）。</summary>
        public void SendVoice(PcmPacket pkt)
        {
            // 说话者信息帧去重：同一玩家同一频道不重复发（此前每 20ms 包都发一个
            // JSON 帧，大量文本帧与语音帧竞争，是"听起来卡顿"的主因之一）；
            // NewBurst 时强制重发（前端按 1.5s 超时清理条目，静默后再次说话若被去重
            // 跳过 → 前端有声音但不显示说话者）
            string key = pkt.OnLandline.HasValue
                ? $"{pkt.Channel}|{pkt.Role}|{pkt.Nickname}|{(pkt.OnLandline.Value ? "1" : "0")}"
                : $"{pkt.Channel}|{pkt.Role}|{pkt.Nickname}";
            string? lastKey;
            if (pkt.NewBurst || !_speakerKeys.TryGetValue(pkt.PlayerId, out lastKey) || lastKey != key)
            {
                string landlineField = pkt.OnLandline.HasValue
                    ? (pkt.OnLandline.Value ? ",\"on_landline\":true" : ",\"on_landline\":false")
                    : "";
                string json = $"{{\"type\":\"speaker\",\"nickname\":\"{JsonEscape(pkt.Nickname)}\",\"userid\":\"{JsonEscape(pkt.UserId)}\",\"playerid\":{pkt.PlayerId},\"role\":\"{JsonEscape(pkt.Role)}\",\"channel\":{pkt.Channel},\"role_code\":\"{JsonEscape(pkt.RoleCode)}\"{landlineField},\"lang\":\"{JsonEscape(Localization.Language)}\"}}";
                SendWsFrame(0x1, Encoding.UTF8.GetBytes(json));
                _speakerKeys[pkt.PlayerId] = key;
            }

            int count = pkt.Samples.Length;
            byte[] frame = new byte[8 + count * 4];
            frame[0] = 0x01; // 语音帧
            frame[1] = pkt.Channel;
            frame[2] = (byte)(pkt.PlayerId & 0xFF);
            frame[3] = (byte)(pkt.PlayerId >> 8);
            int seq = ++_frameSeq;
            frame[4] = (byte)(seq & 0xFF);
            frame[5] = (byte)((seq >> 8) & 0xFF);
            frame[6] = (byte)((seq >> 16) & 0xFF);
            frame[7] = (byte)((seq >> 24) & 0xFF);
            Buffer.BlockCopy(pkt.Samples, 0, frame, 8, count * 4);
            SendWsFrame(0x2, frame);
        }

        /// <summary>每客户端维护的 speaker 帧去重键（playerId → channel|role|nick）。</summary>
        private readonly Dictionary<ushort, string> _speakerKeys = new();

        /// <summary>持续不可写的起始时间（主线程时钟；-1 = 当前可写）。</summary>
        private float _unwritableSince = -1f;

        /// <summary>
        /// 发送前守卫：主线程绝不阻塞在 Send 上。TCP 发送缓冲满（对端停止收数据）时
        /// 本帧直接跳过（实时语音流允许丢帧）；持续不可写超过 UnwritableDropSec 判死连接。
        /// </summary>
        private bool PrepareSend()
        {
            try
            {
                if (_socket.Poll(0, SelectMode.SelectWrite))
                {
                    _unwritableSince = -1f;
                    return true;
                }
            }
            catch
            {
                _state = -1;
                return false;
            }

            if (_unwritableSince < 0f)
                _unwritableSince = UnityEngine.Time.time;
            else if (UnityEngine.Time.time - _unwritableSince > UnwritableDropSec)
                _state = -1; // 判死：对端长时间不收数据，下个循环回收
            return false;
        }

        /// <summary>向客户端非阻塞发送指定关闭码（如 1008）的 WebSocket Close 帧并标记关闭。</summary>
        public void CloseWithCode(int code, string reason)
        {
            try
            {
                if (PrepareSend())
                {
                    byte[] frame = WsFrameCodec.EncodeCloseFrame(code, reason);
                    WriteRaw(frame);
                }
            }
            catch { /* 忽略 */ }
            _state = -1;
        }

        private void SendWsFrame(int opcode, byte[] payload)
        {
            try
            {
                if (!PrepareSend()) return;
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
                Array.Copy(payload, 0, full, off, payload.Length);
                WriteRaw(full);
            }
            catch { _state = -1; }
        }

        private void SendHttp(string status, string contentType, string body)
        {
            if (!PrepareSend()) return;
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string head =
                $"HTTP/1.1 {status}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\n" +
                "Connection: close\r\n" +
                "\r\n";
            try
            {
                WriteRaw(Encoding.ASCII.GetBytes(head));
                WriteRaw(bodyBytes);
            }
            catch { /* 忽略 */ }
        }

        public void Dispose()
        {
            _state = -1;
            try { _ssl?.Dispose(); } catch { /* 忽略 */ }
            try { _socket.Close(); } catch { /* 忽略 */ }
            try { _stream.Dispose(); } catch { /* 忽略 */ }
        }
    }

    // ────────────── 工具 ──────────────

    /// <summary>FNV-1a 64 位哈希（判重用，非密码学用途）。</summary>
    private static ulong FnvHash(byte[] data, int len)
    {
        ulong h = 14695981039346656037UL;
        int n = len < data.Length ? len : data.Length;
        for (int i = 0; i < n; i++)
        {
            h ^= data[i];
            h *= 1099511628211UL;
        }
        return h;
    }

    /// <summary>从握手 HTTP 头中合并提取指定请求头（多行按 RFC 以 ", " 拼接，供 X-Forwarded-For 解析）。</summary>
    private static string? ExtractCombinedHeader(string header, string name)
    {
        StringBuilder? sb = null;
        foreach (var rawLine in header.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            int idx = line.IndexOf(':');
            if (idx <= 0) continue;
            if (!line.Substring(0, idx).Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;
            string val = line.Substring(idx + 1).Trim();
            if (val.Length == 0) continue;
            if (sb == null)
                sb = new StringBuilder(val);
            else
                sb.Append(", ").Append(val);
        }
        return sb?.ToString();
    }

    /// <summary>从握手 HTTP 头中提取指定请求头。</summary>
    private static string? ExtractHeader(string header, string name)
    {
        foreach (var line in header.Split('\n'))
        {
            int idx = line.IndexOf(':');
            if (idx <= 0) continue;
            if (line.Substring(0, idx).Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line.Substring(idx + 1).Trim();
        }
        return null;
    }

    private static string? ExtractQuery(string path, string name)
    {
        int q = path.IndexOf('?');
        if (q < 0) return null;
        foreach (var pair in path.Substring(q + 1).Split('&'))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string k = Uri.UnescapeDataString(pair.Substring(0, eq));
            if (k.Equals(name, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(pair.Substring(eq + 1));
        }
        return null;
    }

    private static string VoiceErrorJson(string message, string code) =>
        "{\"ok\":false,\"error\":\"" + JsonEscape(message) + "\",\"code\":\"" + JsonEscape(code) +
        "\",\"lang\":\"" + JsonEscape(Localization.Language) + "\"}";

    private static string JsonEscape(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 16);
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(' '); break;   // 换行 → 空格（保持日志行可读）
                case '\r': break;                    // 回车删除
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); // 其余控制字符转 \uXXXX（合法 JSON）
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }
}
