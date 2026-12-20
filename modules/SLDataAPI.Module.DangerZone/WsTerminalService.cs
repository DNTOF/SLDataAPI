// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Services;

namespace SLDataAPI.Control;

/// <summary>
/// /control/danger/terminal/ws —— 危险区交互式远程系统终端 WebSocket 端点（默认关闭；仅限 root API Key + SLDataAPI 原生 TLS）。
///
/// 说明与限制：
///   - 复用既有 HttpServer 监听端口与同端口自签 TLS 嗅探，不新增任何端口或监听地址；
///   - 仅接受 SLDataAPI 原生 TLS（WSS）且持有唯一 root API Key 的连接，不接受明文或反向代理终止 TLS；
///   - 终端以游戏服务器进程当前的操作系统权限运行（无权限限制）；
///   - .NET Framework 4.8 无原生跨平台伪终端（PTY），采用重定向标准流（stdin/stdout/stderr）的持久 Shell 会话
///     （Windows 默认 <c>cmd.exe /Q</c> 或 <c>powershell -NoLogo -NoProfile</c>；Linux 优先 <c>/bin/bash</c> 否则 <c>/bin/sh</c>）；
///   - 不具备 TTY 终端能力：不支持全屏交互程序（如 vim / top / htop / nano）、交互式密码提示（如 ssh 口令交互）或窗口尺寸信号；
///   - 受总并发进程/会话上限（<c>terminal_max_sessions</c>，exec 与交互会话共用，超限 429 <c>too_many_requests</c>）、空闲超时（<c>terminal_idle_timeout_seconds</c>）、
///     最大会话时长（<c>terminal_max_session_seconds</c>）与单会话输出字节上限（<c>terminal_max_output_bytes</c>，触顶发送末帧后以 <c>output_limit</c> 自动关闭）约束；
///   - 每次建连、每行输入（脱敏后）与每次断开均追加写入 <c>terminal-audit.log</c>（JSON Lines）。
/// </summary>
public static class WsTerminalService
{
    private const int MaxInboundFrameBytes = 64 * 1024;
    private const int MaxMessageAssemblySeconds = 30;
    private const int SweepIntervalMs = 1000;

    private static readonly object RegistryLock = new object();
    private static readonly List<TerminalWsSession> Sessions = new List<TerminalWsSession>();
    private static TerminalSessionLimiter SessionLimiter => TerminalRunner.SessionLimiter;
    private static Timer? _expirySweeper;
    private static bool _keysChangedSubscribed;

    public static int ActiveSessionCount => SessionLimiter.ActiveCount;

    public static bool TryHandle(
        TcpClient client,
        Stream stream,
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        string remoteIp,
        Config config,
        bool isTls = false)
    {
        if (!path.Equals(TerminalAccess.WsPath, StringComparison.OrdinalIgnoreCase))
            return false;

        // 握手检查严格按序：control_enabled -> 401 -> 404 danger_zone_disabled -> 403 danger_zone_tls_required -> 403 danger_zone_root_required -> 404 danger_terminal_disabled -> upgrade validation 400 -> session cap 429 -> spawn -> 101
        if (!config.ControlEnabled)
        {
            WriteHttpJson(stream, 404, Localization.T("控制接口未启用", "Control API is disabled"),
                errorCode: Localization.CodeNotFound);
            return true;
        }

        string? apiKey = ApiKeyService.ExtractKeyFromHeaders(headers);
        if (!ApiKeyService.TryAuthenticate(remoteIp, apiKey, out var principal, out string authErr, out string authCode) ||
            principal == null)
        {
            LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI][WsTerminal] 鉴权失败 from {remoteIp}: {authErr}");
            WriteHttpJson(stream, 401, authErr, errorCode: authCode);
            return true;
        }

        DangerZoneDecision gate = DangerZoneGate.EvaluateForPath(
            TerminalAccess.WsPath,
            authenticated: true,
            dangerZoneEnabled: config.DangerZoneEnabled,
            filesEnabled: config.DangerFilesEnabled,
            terminalEnabled: config.DangerTerminalEnabled,
            recordingsEnabled: config.DangerRecordingsEnabled,
            pluginsEnabled: config.DangerPluginsEnabled,
            replaysEnabled: config.DangerReplaysEnabled,
            isNativeTls: isTls,
            isRoot: principal.IsRoot);
        if (!gate.Allowed)
        {
            DangerAuditService.RecordGateDenial(gate, principal.Id, remoteIp, TerminalAccess.WsPath, "");
            LogNoiseService.Warn(remoteIp, "gate:" + gate.Code, $"[SLDataAPI][WsTerminal] 危险区门控拒绝 key={principal.Id} tls={isTls} code={gate.Code} from {remoteIp}");
            WriteHttpJson(stream, gate.Status, gate.Message, new { code = gate.Code }, errorCode: gate.Code);
            return true;
        }

        if (method != "GET" || !WsFrameCodec.IsWebSocketUpgrade(headers))
        {
            string upgradeMsg = Localization.T(
                "该路径需要 WebSocket GET 升级请求（Upgrade: websocket）",
                "This path requires a WebSocket GET upgrade request (Upgrade: websocket)");
            DangerAuditService.Record(principal.Id, remoteIp, TerminalAccess.WsPath, "", success: false, status: 400, message: upgradeMsg);
            WriteHttpJson(
                stream,
                400,
                upgradeMsg,
                errorCode: Localization.CodeBadRequest);
            return true;
        }

        if (!WsFrameCodec.TryValidateHandshakeHeaders(headers, out string wsKey, out string hsErr))
        {
            DangerAuditService.Record(principal.Id, remoteIp, TerminalAccess.WsPath, "", success: false, status: 400, message: hsErr);
            WriteHttpJson(stream, 400, hsErr,
                errorCode: Localization.CodeBadRequest);
            return true;
        }

        TerminalSettings settings = TerminalService.BuildSettings(config);
        if (!SessionLimiter.TryAcquire(settings.MaxSessions, out IDisposable? lease) || lease == null)
        {
            string limitMsg = Localization.F(
                "远程终端并发会话数已达上限（上限 {0}）",
                "Remote terminal concurrent session limit reached (max {0})",
                settings.MaxSessions);
            DangerAuditService.Record(principal.Id, remoteIp, TerminalAccess.WsPath, "", success: false, status: 429, message: limitMsg);
            WriteHttpJson(
                stream,
                429,
                limitMsg,
                new { code = Localization.CodeTooManyRequests, max_sessions = settings.MaxSessions },
                errorCode: Localization.CodeTooManyRequests);
            return true;
        }

        using (lease)
        {
            string sessionId = Guid.NewGuid().ToString("N");
            var session = new TerminalWsSession(stream, sessionId, remoteIp, principal, settings, isTls);

            if (!session.TryStartProcess(out string spawnErr, out string spawnCode))
            {
                DangerAuditService.Record(principal.Id, remoteIp, TerminalAccess.WsPath, "", success: false, status: 500, message: spawnErr);
                WriteHttpJson(stream, 500, spawnErr, errorCode: spawnCode);
                return true;
            }

            try
            {
                WsFrameCodec.WriteHandshakeResponse(stream, wsKey);
            }
            catch (Exception ex)
            {
                Log.Debug($"[SLDataAPI][WsTerminal] 握手写入失败: {ex.Message}");
                session.AbortBeforeRun();
                return true;
            }

            client.ReceiveTimeout = 0;

            lock (RegistryLock)
            {
                Sessions.Add(session);
                EnsureExpirySweeper();
                EnsureKeysChangedSubscribedUnlocked();
            }

            Log.Info($"[SLDataAPI][WsTerminal] 终端会话开启 #{(sessionId.Length > 8 ? sessionId.Substring(0, 8) : sessionId)} key={principal.Id} from {remoteIp}（{SessionLimiter.ActiveCount}/{settings.MaxSessions}）");

            try
            {
                session.Run();
            }
            finally
            {
                lock (RegistryLock)
                {
                    Sessions.Remove(session);
                }
                session.EnsureClosed(TerminalPolicy.ReasonClientClosed, timedOut: false);
            }

            return true;
        }
    }

    /// <summary>断开全部活跃终端会话（保留清扫器与事件订阅，供配置热重载关闭危险区/终端开关时即时生效）。</summary>
    public static void DisconnectAll(string reason)
    {
        TerminalWsSession[] snapshot;
        lock (RegistryLock)
            snapshot = Sessions.ToArray();

        foreach (var s in snapshot)
        {
            Task.Run(() => s.EnsureClosed(reason, timedOut: false));
        }
    }

    /// <summary>按来源 IP 立即断开匹配的活跃终端 WebSocket 会话并终止其子进程树（用于 IP 暴力破解自动封禁）。</summary>
    public static void DisconnectByIp(string? remoteIp, string reason)
    {
        if (string.IsNullOrWhiteSpace(remoteIp) ||
            !IpBanPolicy.TryNormalizeIp(remoteIp, out string targetIp))
            return;

        TerminalWsSession[] snapshot;
        lock (RegistryLock)
            snapshot = Sessions.ToArray();

        string closeReason = string.IsNullOrWhiteSpace(reason) ? TerminalPolicy.ReasonKeyInvalidated : reason;
        foreach (var s in snapshot)
        {
            if (s.MatchesRemoteIp(targetIp))
                Task.Run(() => s.EnsureClosed(closeReason, timedOut: false));
        }
    }

    /// <summary>插件停用时终止全部活跃终端 WebSocket 会话及其子进程树。</summary>
    public static void ShutdownAll()
    {
        Timer? sweeper;
        TerminalWsSession[] snapshot;
        bool wasSubscribed;
        lock (RegistryLock)
        {
            sweeper = _expirySweeper;
            _expirySweeper = null;
            wasSubscribed = _keysChangedSubscribed;
            _keysChangedSubscribed = false;
            snapshot = Sessions.ToArray();
            Sessions.Clear();
        }

        if (wasSubscribed)
            ApiKeyService.KeysChanged -= OnApiKeysChanged;
        sweeper?.Dispose();
        foreach (var s in snapshot)
        {
            s.EnsureClosed(TerminalPolicy.ReasonServerShutdown, timedOut: false);
        }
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
        TerminalWsSession[] snapshot;
        lock (RegistryLock)
            snapshot = Sessions.ToArray();

        DateTime now = DateTime.UtcNow;
        foreach (var s in snapshot)
            s.CheckKeyValidityAsync(now);
    }

    private static void EnsureExpirySweeper()
    {
        if (_expirySweeper != null)
            return;

        _expirySweeper = new Timer(_ =>
        {
            try { ApiKeyService.SweepExpiredKeys(); } catch { /* 忽略 */ }
            TerminalWsSession[] snapshot;
            lock (RegistryLock)
            {
                snapshot = Sessions.ToArray();
            }
            DateTime now = DateTime.UtcNow;
            foreach (var s in snapshot)
            {
                s.CheckExpiry(now);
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
        catch
        {
            // 对端已断开忽略
        }
    }

    private sealed class TerminalWsSession
    {
        private readonly Stream _stream;
        private readonly string _sessionId;
        private readonly string _remoteIp;
        private readonly ApiKeyPrincipal _principal;
        private readonly string _keyId;
        private readonly TerminalSettings _settings;
        private readonly bool _isTls;
        private readonly TerminalSessionClock _clock;
        private readonly TerminalSessionCloseTracker _closeTracker = new TerminalSessionCloseTracker();
        private readonly TerminalInputLineBuffer _lineBuffer = new TerminalInputLineBuffer();
        private readonly object _lineBufferLock = new object();
        private readonly object _sendLock = new object();

        private TerminalInteractiveProcess? _process;
        private int? _exitCode;
        private volatile bool _socketClosed;

        public TerminalWsSession(
            Stream stream,
            string sessionId,
            string remoteIp,
            ApiKeyPrincipal principal,
            TerminalSettings settings,
            bool isTls)
        {
            _stream = stream;
            _sessionId = sessionId;
            _remoteIp = remoteIp;
            _principal = principal;
            _keyId = principal.Id;
            _settings = settings;
            _isTls = isTls;
            _clock = new TerminalSessionClock(
                DateTime.UtcNow,
                TimeSpan.FromSeconds(settings.IdleTimeoutSeconds),
                TimeSpan.FromSeconds(settings.MaxSessionSeconds));
        }

        public bool MatchesRemoteIp(string normalizedIp)
        {
            return !string.IsNullOrWhiteSpace(normalizedIp) &&
                   IpBanPolicy.TryNormalizeIp(_remoteIp, out string sessionIp) &&
                   string.Equals(sessionIp, normalizedIp, StringComparison.OrdinalIgnoreCase);
        }

        public bool TryStartProcess(out string errorMessage, out string errorCode)
        {
            if (!TerminalInteractiveProcess.TryStart(
                    _settings,
                    OnProcessOutput,
                    OnProcessExited,
                    out var proc,
                    out errorMessage,
                    out errorCode,
                    onOutputLimitExceeded: OnOutputLimitExceeded))
            {
                return false;
            }

            _process = proc;
            return true;
        }

        public void AbortBeforeRun()
        {
            _closeTracker.TryClose(TerminalPolicy.ReasonClientClosed, timedOut: false, outputTruncated: false, observedExitCode: null);
            try { _process?.Dispose(); } catch { /* 忽略 */ }
            try { _stream.Close(); } catch { /* 忽略 */ }
        }

        public void CheckExpiry(DateTime nowUtc)
        {
            if (_closeTracker.IsClosed)
                return;

            if (!IsSessionPolicyStillAllowed(nowUtc))
            {
                Log.Info($"[SLDataAPI][WsTerminal] 会话 Key 或实时开关/封禁失效，以 1008 断开 session={_sessionId} key={_keyId}");
                EnsureClosed(TerminalPolicy.ReasonKeyInvalidated, timedOut: false);
                return;
            }

            if (_clock.IsExpired(nowUtc, out string reason))
            {
                Log.Info($"[SLDataAPI][WsTerminal] 会话到期断开 session={_sessionId} reason={reason}");
                EnsureClosed(reason, timedOut: true);
            }
        }

        /// <summary>响应 ApiKeyService.KeysChanged：若 Key 已失效则异步终止子进程树并以 1008 断开（不阻塞事件线程）。</summary>
        public void CheckKeyValidityAsync(DateTime nowUtc)
        {
            if (_closeTracker.IsClosed || IsKeyStillValid(nowUtc))
                return;

            Task.Run(() =>
            {
                Log.Info($"[SLDataAPI][WsTerminal] 收到 Key 变更通知，Key 已失效并以 1008 断开 session={_sessionId} key={_keyId}");
                EnsureClosed(TerminalPolicy.ReasonKeyInvalidated, timedOut: false);
            });
        }

        private bool IsSessionPolicyStillAllowed(DateTime nowUtc)
        {
            Config? liveCfg = Plugin.Instance?.Config;
            if (liveCfg != null && (!liveCfg.ControlEnabled || !liveCfg.DangerZoneEnabled || !liveCfg.DangerTerminalEnabled))
                return false;
            if (IpBanService.IsBanned(_remoteIp))
                return false;
            return IsKeyStillValid(nowUtc);
        }

        private bool IsKeyStillValid(DateTime nowUtc)
        {
            ApiKeyService.TryGetActivePrincipal(_principal.Fingerprint, out ApiKeyPrincipal? current);
            return ApiKeySessionPolicy.EvaluateSession(
                _principal,
                current,
                nowUtc,
                requireRoot: true).IsValid;
        }

        public void Run()
        {
            WriteAudit(new TerminalAuditEntry
            {
                Utc = _clock.StartedUtc,
                Event = TerminalAuditLogger.EventWsOpen,
                KeyId = _keyId,
                RemoteAddress = _remoteIp,
                SessionId = _sessionId,
                TimedOut = false,
                Truncated = false,
            });

            DangerAuditService.Record(
                _keyId,
                _remoteIp,
                TerminalAccess.WsPath,
                "{\"event\":\"ws_open\",\"session_id\":\"" + _sessionId + "\"}",
                success: true,
                status: 101,
                message: "ok");

            SendJson(new JObject
            {
                ["type"] = "hello",
                ["server"] = "SLDataAPI",
                ["version"] = Plugin.Instance?.Version?.ToString() ?? "",
                ["session_id"] = _sessionId,
                ["shell"] = _process?.ShellExecutable ?? "",
                ["pty"] = false,
                ["idle_timeout_seconds"] = _settings.IdleTimeoutSeconds,
                ["max_session_seconds"] = _settings.MaxSessionSeconds,
                ["max_output_bytes"] = _settings.MaxOutputBytes,
                ["tls"] = _isTls,
                ["cert_fingerprint"] = TlsCertificateService.Mode == TlsMode.Off || TlsCertificateService.Fingerprint == null
                    ? JValue.CreateNull()
                    : new JValue(TlsCertificateService.Fingerprint),
                ["lang"] = Localization.Language,
            });

            var assembler = new WsTextMessageAssembler(MaxInboundFrameBytes, MaxMessageAssemblySeconds);

            while (!_socketClosed && !_closeTracker.IsClosed)
            {
                WsInboundFrame frame = WsInboundFrameReader.ReadFrame(_stream, MaxInboundFrameBytes, requireMasked: true);
                if (frame.Status == WsInboundReadStatus.Eof)
                    break;
                if (frame.Status == WsInboundReadStatus.ProtocolError)
                {
                    SendCloseFrame(frame.ErrorCloseCode, frame.ErrorReason);
                    break;
                }

                if (frame.Opcode == 0x8)
                {
                    TrySendFrame(0x8, frame.Payload);
                    break;
                }
                if (frame.Opcode == 0x9)
                {
                    TrySendFrame(0xA, frame.Payload);
                    continue;
                }
                if (frame.Opcode == 0xA)
                {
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
                    SendCloseFrame(closeCode, closeReason);
                    break;
                }
                if (outcome == WsAssembleOutcome.NeedMoreFragments)
                    continue;

                if (!HandleClientMessage(textMessage))
                    break;
            }
        }

        private bool HandleClientMessage(string rawJson)
        {
            if (!IsSessionPolicyStillAllowed(DateTime.UtcNow))
            {
                EnsureClosed(TerminalPolicy.ReasonKeyInvalidated, timedOut: false);
                return false;
            }

            if (string.IsNullOrEmpty(rawJson) || rawJson.IndexOf('\0') >= 0)
            {
                SendError(Localization.T("消息不是合法 JSON", "Message is not valid JSON"), Localization.CodeBadRequest);
                return true;
            }

            JObject msg;
            try
            {
                using var sr = new StringReader(rawJson);
                using var jr = new JsonTextReader(sr)
                {
                    DateParseHandling = DateParseHandling.None,
                    MaxDepth = ControlRequestBodyNormalizer.MaxJsonDepth,
                };
                if (JToken.Load(jr) is not JObject parsedObj)
                {
                    SendError(Localization.T("消息不是合法 JSON", "Message is not valid JSON"), Localization.CodeBadRequest);
                    return true;
                }
                while (jr.Read())
                {
                    if (jr.TokenType != JsonToken.Comment)
                    {
                        SendError(Localization.T("消息不是合法 JSON", "Message is not valid JSON"), Localization.CodeBadRequest);
                        return true;
                    }
                }
                msg = parsedObj;
            }
            catch
            {
                SendError(Localization.T("消息不是合法 JSON", "Message is not valid JSON"), Localization.CodeBadRequest);
                return true;
            }

            string type = (msg["type"]?.ToString() ?? "").Trim().ToLowerInvariant();
            switch (type)
            {
                case "ping":
                    SendJson(new JObject { ["type"] = "pong", ["lang"] = Localization.Language });
                    return true;

                case "input":
                case "stdin":
                {
                    string? data = msg["data"]?.ToString();
                    string? line = msg["line"]?.ToString();
                    string toWrite;
                    if (data != null)
                        toWrite = data;
                    else if (line != null)
                        toWrite = line + "\n";
                    else
                    {
                        SendError(
                            Localization.T("终端输入缺少 data 或 line 字段", "Terminal input requires a data or line field"),
                            Localization.CodeInvalidArgument);
                        return true;
                    }

                    if (toWrite.Length == 0)
                        return true;

                    _clock.RecordInput(DateTime.UtcNow);
                    RecordInputChunkForAudit(toWrite);

                    if (_process == null || !_process.TryWriteInput(toWrite))
                    {
                        SendError(
                            Localization.T("终端进程已结束，无法写入输入", "Terminal process has exited; cannot write input"),
                            Localization.CodeOperationFailed);
                    }
                    return true;
                }

                case "eof":
                    FlushRemainderInputToAudit();
                    _process?.CloseStandardInput();
                    return true;

                case "close":
                case "kill":
                    EnsureClosed(TerminalPolicy.ReasonClientClosed, timedOut: false);
                    return false;

                default:
                    SendError(
                        Localization.F(
                            "未知终端消息类型: {0}（支持 input / eof / close / ping）",
                            "Unknown terminal message type: {0} (supported: input / eof / close / ping)",
                            type),
                        Localization.CodeInvalidArgument);
                    return true;
            }
        }

        private void RecordInputChunkForAudit(string data)
        {
            IReadOnlyList<string> lines;
            lock (_lineBufferLock)
            {
                lines = _lineBuffer.Append(data);
            }

            foreach (string line in lines)
            {
                WriteAudit(new TerminalAuditEntry
                {
                    Utc = DateTime.UtcNow,
                    Event = TerminalAuditLogger.EventWsInput,
                    KeyId = _keyId,
                    RemoteAddress = _remoteIp,
                    SessionId = _sessionId,
                    Command = line,
                    TimedOut = false,
                    Truncated = false,
                });
            }
        }

        private void FlushRemainderInputToAudit()
        {
            string? remainder;
            lock (_lineBufferLock)
            {
                remainder = _lineBuffer.FlushRemainder();
            }

            if (!string.IsNullOrEmpty(remainder))
            {
                WriteAudit(new TerminalAuditEntry
                {
                    Utc = DateTime.UtcNow,
                    Event = TerminalAuditLogger.EventWsInput,
                    KeyId = _keyId,
                    RemoteAddress = _remoteIp,
                    SessionId = _sessionId,
                    Command = remainder,
                    TimedOut = false,
                    Truncated = false,
                });
            }
        }

        private void OnProcessOutput(string streamName, string data, bool truncated)
        {
            if (_closeTracker.IsClosed || _socketClosed)
                return;

            var frame = new JObject
            {
                ["type"] = "output",
                ["stream"] = streamName,
                ["data"] = data,
                ["truncated"] = truncated,
                ["lang"] = Localization.Language,
            };
            SendJson(frame);
        }

        private void OnOutputLimitExceeded()
        {
            Log.Info($"[SLDataAPI][WsTerminal] 会话输出达字节上限断开 session={_sessionId} max_bytes={_settings.MaxOutputBytes}");
            EnsureClosed(TerminalPolicy.ReasonOutputLimit, timedOut: false);
        }

        private void OnProcessExited(int exitCode)
        {
            _exitCode = exitCode;
            EnsureClosed(TerminalPolicy.ReasonProcessExited, timedOut: false);
        }

        public void EnsureClosed(string reason, bool timedOut)
        {
            bool outputTruncated = _process?.OutputTruncated ?? false;
            if (!_closeTracker.TryClose(reason, timedOut, outputTruncated, _exitCode))
                return;

            FlushRemainderInputToAudit();

            if (_closeTracker.KillProcessTree)
            {
                try { _process?.TerminateTree(); } catch { /* 忽略 */ }
            }

            DateTime endedUtc = DateTime.UtcNow;
            long durationMs = _clock.ElapsedMilliseconds(endedUtc);
            string finalReason = _closeTracker.Reason;
            int? finalExitCode = _closeTracker.ExitCode;
            bool finalTimedOut = _closeTracker.TimedOut;
            bool truncated = _closeTracker.Truncated;
            string exitMessage = TerminalPolicy.GetSessionExitMessage(finalReason);

            if (!_socketClosed)
            {
                SendJson(new JObject
                {
                    ["type"] = "exit",
                    ["session_id"] = _sessionId,
                    ["exit_code"] = finalExitCode.HasValue ? new JValue(finalExitCode.Value) : JValue.CreateNull(),
                    ["reason"] = finalReason,
                    ["timed_out"] = finalTimedOut,
                    ["truncated"] = truncated,
                    ["duration_ms"] = durationMs,
                    ["message"] = exitMessage,
                    ["lang"] = Localization.Language,
                });

                int wsCloseCode = TerminalPolicy.GetSessionWsCloseCode(finalReason, finalTimedOut);
                SendCloseFrame(wsCloseCode, finalReason);
            }

            _socketClosed = true;
            try { _stream.Close(); } catch { /* 忽略 */ }
            try { _process?.Dispose(); } catch { /* 忽略 */ }

            WriteAudit(new TerminalAuditEntry
            {
                Utc = endedUtc,
                Event = TerminalAuditLogger.EventWsClose,
                KeyId = _keyId,
                RemoteAddress = _remoteIp,
                SessionId = _sessionId,
                ExitCode = finalExitCode,
                DurationMs = durationMs,
                TimedOut = finalTimedOut,
                Truncated = truncated,
                Reason = finalReason,
            });
        }

        private void WriteAudit(TerminalAuditEntry entry)
        {
            if (!TerminalAuditLogger.TryAppendToFile(_settings.AuditLogPath, entry, out string? err) &&
                !string.IsNullOrEmpty(err))
            {
                Log.Warn($"[SLDataAPI][WsTerminal] 写入终端审计日志失败: {err}");
            }
        }

        private void SendError(string message, string code) =>
            SendJson(new JObject
            {
                ["type"] = "error",
                ["message"] = ErrorMessageSanitizer.SanitizeForClient(message),
                ["code"] = code,
                ["lang"] = Localization.Language,
            });

        private void SendJson(JObject obj) =>
            TrySendFrame(0x1, Encoding.UTF8.GetBytes(obj.ToString(Formatting.None)));

        private void SendCloseFrame(int code, string reason)
        {
            if (!_socketClosed)
            {
                try
                {
                    byte[] frame = WsFrameCodec.EncodeCloseFrame(code, reason);
                    lock (_sendLock)
                    {
                        _stream.Write(frame, 0, frame.Length);
                        _stream.Flush();
                    }
                }
                catch { /* 对端已断开忽略 */ }
            }
            _socketClosed = true;
        }

        private void TrySendFrame(int opcode, byte[] payload)
        {
            if (_socketClosed)
                return;
            try
            {
                byte[] frame = WsFrameCodec.EncodeFrame(opcode, payload);
                lock (_sendLock)
                {
                    _stream.Write(frame, 0, frame.Length);
                    _stream.Flush();
                }
            }
            catch
            {
                _socketClosed = true;
            }
        }

        private int ReadExact(byte[] buf, int count) => WsFrameCodec.ReadExact(_stream, buf, count);
    }
}
