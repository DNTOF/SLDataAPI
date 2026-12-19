// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Data;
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

        if (method != "GET" || !IsWebSocketUpgrade(headers))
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

        if (!headers.TryGetValue("Sec-WebSocket-Key", out string? wsKey) || string.IsNullOrEmpty(wsKey))
        {
            string keyMsg = Localization.T("缺少 Sec-WebSocket-Key", "Missing Sec-WebSocket-Key");
            DangerAuditService.Record(principal.Id, remoteIp, TerminalAccess.WsPath, "", success: false, status: 400, message: keyMsg);
            WriteHttpJson(stream, 400, keyMsg,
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
            string json = JsonConvert.SerializeObject(new ControlResponse
            {
                success = false,
                message = message,
                data = data,
                code = errorCode ?? Localization.ErrorCodeFor(code, message),
            });
            byte[] body = Encoding.UTF8.GetBytes(json);
            string reason = code switch
            {
                400 => "Bad Request",
                401 => "Unauthorized",
                403 => "Forbidden",
                404 => "Not Found",
                429 => "Too Many Requests",
                500 => "Internal Server Error",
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

            if (!IsKeyStillValid(nowUtc))
            {
                Log.Info($"[SLDataAPI][WsTerminal] 会话 Key 失效，以 1008 断开 session={_sessionId} key={_keyId}");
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

            var fragments = new List<byte>(1024);
            int messageOpcode = -1;
            DateTime messageStarted = DateTime.UtcNow;
            var head = new byte[2];

            while (!_socketClosed && !_closeTracker.IsClosed)
            {
                if (ReadExact(head, 2) < 2)
                    break;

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

                if (rsv) { SendCloseFrame(1002, Localization.T("不支持扩展位", "Unsupported reserved bits")); break; }
                if (len > MaxInboundFrameBytes) { SendCloseFrame(1009, Localization.T("消息过大", "Message too large")); break; }

                var mask = new byte[4];
                if (masked && ReadExact(mask, 4) < 4) break;
                var payload = new byte[len];
                if (len > 0 && ReadExact(payload, payload.Length) < payload.Length) break;
                if (masked)
                {
                    for (int i = 0; i < payload.Length; i++)
                        payload[i] ^= mask[i & 3];
                }

                if (opcode == 0x8)
                {
                    TrySendFrame(0x8, payload);
                    break;
                }
                if (opcode == 0x9)
                {
                    TrySendFrame(0xA, payload);
                    continue;
                }
                if (opcode == 0xA)
                {
                    continue;
                }

                if (opcode == 0x2)
                {
                    SendCloseFrame(1003, Localization.T("仅支持文本帧", "Text frames only"));
                    break;
                }
                if (opcode == 0x1)
                {
                    fragments.Clear();
                    messageOpcode = 0x1;
                    messageStarted = DateTime.UtcNow;
                }
                else if (opcode == 0x0)
                {
                    if (messageOpcode < 0)
                    {
                        SendCloseFrame(1002, Localization.T("意外的续帧", "Unexpected continuation frame"));
                        break;
                    }
                }
                else
                {
                    SendCloseFrame(1002, Localization.T("未知 opcode", "Unknown opcode"));
                    break;
                }

                fragments.AddRange(payload);
                if (fragments.Count > MaxInboundFrameBytes)
                {
                    SendCloseFrame(1009, Localization.T("消息过大", "Message too large"));
                    break;
                }
                if (messageOpcode >= 0 && (DateTime.UtcNow - messageStarted).TotalSeconds > MaxMessageAssemblySeconds)
                {
                    SendCloseFrame(1008, Localization.T("消息组装超时", "Message assembly timed out"));
                    break;
                }
                if (!fin)
                    continue;

                messageOpcode = -1;
                byte[] message = fragments.ToArray();
                fragments.Clear();
                if (!HandleClientMessage(Encoding.UTF8.GetString(message)))
                    break;
            }
        }

        private bool HandleClientMessage(string rawJson)
        {
            if (!IsKeyStillValid(DateTime.UtcNow))
            {
                EnsureClosed(TerminalPolicy.ReasonKeyInvalidated, timedOut: false);
                return false;
            }

            JObject msg;
            try
            {
                msg = JObject.Parse(rawJson);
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
            string safeReason = reason ?? "";
            byte[] reasonBytes = Encoding.UTF8.GetBytes(safeReason);
            int copyLen = Math.Min(reasonBytes.Length, 120);
            byte[] payload = new byte[2 + copyLen];
            payload[0] = (byte)(code >> 8);
            payload[1] = (byte)(code & 0xFF);
            Array.Copy(reasonBytes, 0, payload, 2, copyLen);
            TrySendFrame(0x8, payload);
            _socketClosed = true;
        }

        private void TrySendFrame(int opcode, byte[] payload)
        {
            if (_socketClosed)
                return;
            try
            {
                byte[] frame = EncodeFrame(opcode, payload);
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

        private static byte[] EncodeFrame(int opcode, byte[] payload)
        {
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
            return full;
        }
    }
}
