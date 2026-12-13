// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SLDataAPI.Control;
using SLDataAPI.Data;
using SLDataAPI.Integrations;

namespace SLDataAPI.Services;

public class HttpServer
{
    private readonly int _port;
    // 实时配置：labapi reload configs 会替换 Plugin.Config 实例，所有闸门判定都经此读取当前配置（启动时的实例仅作兜底）
    private readonly ConfigAccessor _cfg;
    private Config _config => _cfg.Current;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    // 并发连接上限：超出直接拒绝（快速失败），防止恶意连接风暴耗尽线程池
    private static readonly SemaphoreSlim Gate = new SemaphoreSlim(64, 64);

    // 请求头（请求行+头部）读取上限：防止无换行的超长头行造成内存 DoS
    private const int MaxHeaderBytes = 16384;

    // 请求总时限（收完头+体的最长时间）：防 Slowloris——慢速滴字节可以绕过单次 Read
    // 的接收超时（每 29s 发 1 字节即可无限占用连接），必须用总时限兜底。
    // 只约束"读请求"阶段，不影响控制端点最长 5s 的主线程派发与响应写出。
    private const int RequestDeadlineMs = 15000;

    private static int _queryTokenDeprecationLogged;

    public HttpServer(int port, Config config)
    {
        _port = port;
        _cfg = new ConfigAccessor(() => Plugin.Instance?.Config, config);
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();

        // TcpListener 绑定 0.0.0.0，避免 HttpListener 在 Windows 上依赖 http.sys / netsh urlacl。
        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Start();

        _acceptTask = Task.Run(() => AcceptLoop(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _acceptTask?.Wait(1000); } catch { }
        _cts?.Dispose();
        _cts = null;
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpListener? listener = _listener;
            if (listener == null)
            {
                // Start() 尚未调用或已 Stop()
                await Task.Delay(100, ct);
                continue;
            }

            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync();
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            var _ = Task.Run(() => HandleClient(client));
        }
    }

    private void HandleClient(TcpClient client)
    {
        // 连接数饱和时立即拒绝，不排队（避免线程池被慢连接拖垮）
        if (!Gate.Wait(0))
        {
            try { client.Close(); } catch { /* 忽略 */ }
            return;
        }

        try
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    // Socket 超时：必须大于控制接口的主线程派发超时（5s）+ 网络余量。
                    // 旧版 8s 时主线程操作（effect/state 等）处理稍慢就直接断连，
                    // 客户端（webui 代理）表现为"代理转发失败 / 502"。
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 30000;

                    string remoteIp = "unknown";
                    try { remoteIp = ((IPEndPoint)client.Client.RemoteEndPoint)?.Address.ToString() ?? "unknown"; }
                    catch { }

                    // ---- Slowloris 防护：请求必须整体在时限内送达（含 TLS 嗅探与握手）----
                    int startTick = Environment.TickCount;

                    // ---- 同端口 TLS 嗅探（tls_mode != off）：窥视首字节，0x16 = TLS ClientHello ----
                    // off 时完全不碰连接（行为与引入 TLS 前一致）。
                    bool isTls = false;
                    Stream stream = client.GetStream();
                    TlsMode tlsMode = TlsCertificateService.Mode;
                    if (TlsPolicy.ShouldSniff(tlsMode))
                    {
                        int first = TlsTransport.PeekFirstByte(client.Client, RequestDeadlineMs);
                        if (first < 0)
                        {
                            // 超时未发任何字节 / 已断开：静默关闭（不给慢连接回包机会）
                            try { stream.Dispose(); } catch { }
                            return;
                        }
                        if (TlsPolicy.IsTlsClientHello(tlsMode, first))
                        {
                            var cert = TlsCertificateService.Current;
                            if (cert == null)
                            {
                                try { stream.Dispose(); } catch { }
                                return;
                            }
                            int remaining = RequestDeadlineMs - unchecked(Environment.TickCount - startTick);
                            var ssl = TlsTransport.TryAuthenticateServer(stream, cert,
                                Math.Min(TlsTransport.HandshakeTimeoutMs, Math.Max(1000, remaining)), out string tlsErr);
                            if (ssl == null)
                            {
                                Log.Debug($"[SLDataAPI] {tlsErr} from {remoteIp}");
                                return;
                            }
                            stream = ssl;
                            isTls = true;
                        }
                    }

                        using (stream)
                        {
                            // ---- 读请求头（请求行+头部），上限 16KB ----
                            byte[] headBuf = new byte[MaxHeaderBytes];
                            int headLen = 0;
                            int headEnd = -1;
                            while (headLen < headBuf.Length)
                            {
                                int n = stream.Read(headBuf, headLen, headBuf.Length - headLen);
                                if (n <= 0) break;
                                headLen += n;
                                headEnd = FindHeaderEnd(headBuf, headLen);
                                if (headEnd >= 0) break;
                                if (unchecked(Environment.TickCount - startTick) > RequestDeadlineMs)
                                {
                                    SendJson(stream, 408, Err(Localization.TimeoutRequestHeaders, Localization.CodeTimeout));
                                    return;
                                }
                            }
                        if (headEnd < 0)
                        {
                            SendJson(stream, 431, Err(Localization.T("请求头过大或格式非法", "Request headers too large or malformed"), Localization.CodeRequestHeaderTooLarge));
                            return;
                        }

                        string headText = Encoding.ASCII.GetString(headBuf, 0, headEnd);
                        string[] headLines = headText.Split('\n');
                        if (headLines.Length == 0)
                        {
                            SendJson(stream, 400, Err(Localization.T("bad request", "bad request"), Localization.CodeBadRequest));
                            return;
                        }

                        string requestLine = headLines[0].TrimEnd('\r');
                        var parts = requestLine.Split(' ');
                        if (parts.Length < 2)
                        {
                            SendJson(stream, 400, Err(Localization.T("bad request", "bad request"), Localization.CodeBadRequest));
                            return;
                        }

                        string method = parts[0];
                        string rawTarget = parts[1];

                        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        bool hasDuplicateContentLength = false;
                        bool hasTransferEncoding = false;
                        for (int i = 1; i < headLines.Length; i++)
                        {
                            string line = headLines[i].TrimEnd('\r');
                            if (line.Length == 0) continue;
                            int idx = line.IndexOf(':');
                            if (idx <= 0) continue;
                            string hName = line.Substring(0, idx).Trim();
                            string hVal = line.Substring(idx + 1).Trim();
                            if (string.Equals(hName, "Content-Length", StringComparison.OrdinalIgnoreCase) &&
                                headers.ContainsKey("Content-Length"))
                            {
                                hasDuplicateContentLength = true;
                            }
                            if (string.Equals(hName, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                            {
                                hasTransferEncoding = true;
                            }
                            if (string.Equals(hName, "X-Forwarded-For", StringComparison.OrdinalIgnoreCase) &&
                                headers.TryGetValue("X-Forwarded-For", out string? prevXff) &&
                                !string.IsNullOrEmpty(prevXff))
                            {
                                headers[hName] = prevXff + ", " + hVal;
                            }
                            else
                            {
                                headers[hName] = hVal;
                            }
                        }

                        // ---- 可信代理与客户端 IP 解析：仅 TCP 来源命中 trusted_proxies 时从右向左解析 XFF，否则忽略 XFF ----
                        headers.TryGetValue("X-Forwarded-For", out string? xffHeader);
                        remoteIp = SLDataAPI.Auth.TrustedProxyPolicy.ResolveClientIp(
                            remoteIp,
                            xffHeader,
                            _config.TrustedProxies);

                        string path = rawTarget;
                        string query = "";
                        int qIdx = rawTarget.IndexOf('?');
                        if (qIdx >= 0)
                        {
                            path = rawTarget.Substring(0, qIdx);
                            query = rawTarget.Substring(qIdx + 1);
                        }

                        // ---- IP 暴力破解封禁拦截（入口处早于鉴权与请求体读取，直接 403 ip_banned，限频记日志）----
                        if (SLDataAPI.Auth.IpBanService.IsBanned(remoteIp))
                        {
                            string displayIp = SLDataAPI.Auth.IpBanPolicy.TryNormalizeIp(remoteIp, out string normIp)
                                ? normIp
                                : remoteIp;
                            LogNoiseService.Warn(displayIp, "ip_banned", $"已拦截被封禁 IP 的请求: {displayIp} ({method} {path})");
                            SendJson(
                                stream,
                                403,
                                Err(Localization.IpBanned, Localization.CodeIpBanned, new { code = Localization.CodeIpBanned }),
                                omitBody: string.Equals(method, "HEAD", StringComparison.Ordinal));
                            return;
                        }

                        // ---- tls_mode: required：明文 HTTP 与明文 WS 升级一律 426（data.code = tls_required）----
                        if (TlsPolicy.IsPlaintextRejected(tlsMode, isTls))
                        {
                            SendJson(stream, 426, TlsPolicy.BuildTlsRequiredJson());
                            return;
                        }

                        // ---- 读请求体（Content-Length 严格校验；普通请求上限 64 KiB，危险区 write/write_chunk 经预检后受 danger_max_body_bytes 约束） ----
                        headers.TryGetValue("Content-Length", out string? rawContentLength);
                        if (!DangerLimits.TryParseHttpContentLength(
                                rawContentLength,
                                hasDuplicateContentLength,
                                hasTransferEncoding,
                                headLen - headEnd,
                                out long contentLength,
                                out string clErr))
                        {
                            SendJson(stream, 400, Err(clErr, Localization.CodeBadRequest));
                            return;
                        }

                        bool allowLargeDangerUpload = false;
                        if (contentLength > DangerLimits.StandardHttpBodyLimitBytes)
                        {
                            if (!DangerLimits.IsLargeBodyDangerPath(path))
                            {
                                SendJson(stream, 413, Err(
                                    Localization.PayloadTooLargeWithLimit(DangerLimits.StandardHttpBodyLimitBytes),
                                    Localization.CodePayloadTooLarge,
                                    new { code = Localization.CodePayloadTooLarge, limit_bytes = DangerLimits.StandardHttpBodyLimitBytes }));
                                return;
                            }

                            // 仅在危险区文件写入先通过 control_enabled / transport / auth / POST / DangerZoneGate 后才校验大请求体上限（防止未鉴权内存 DoS）
                            if (!_config.ControlEnabled)
                            {
                                SendJson(stream, 404, Err(Localization.T("控制接口未启用", "Control API is disabled"), Localization.CodeNotFound));
                                return;
                            }
                            if (RuntimeSettings.IsWsTransport)
                            {
                                SendJson(stream, 404, Newtonsoft.Json.JsonConvert.SerializeObject(new ControlResponse
                                {
                                    success = false,
                                    message = Localization.T("控制接口已切换为 WebSocket 模式（control_transport: ws），HTTP /control/* 已禁用", "Control API switched to WebSocket mode (control_transport: ws); HTTP /control/* is disabled"),
                                    data = new { code = "transport_mismatch", use = "ws" },
                                    code = "transport_mismatch",
                                }));
                                return;
                            }
                            string? preKey = SLDataAPI.Auth.ApiKeyService.ExtractKeyFromHeaders(headers);
                            if (!SLDataAPI.Auth.ApiKeyService.TryAuthenticate(remoteIp, preKey, out var prePrincipal, out string preErr, out string preCode) || prePrincipal == null)
                            {
                                LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI][Control] 鉴权失败 from {remoteIp}: {preErr}");
                                SendJson(stream, 401, Err(preErr, preCode));
                                return;
                            }
                            if (method != "POST")
                            {
                                SendJson(stream, 405, Err(Localization.T("控制接口仅支持 POST", "Control API only supports POST"), Localization.CodeMethodNotAllowed));
                                return;
                            }
                            DangerZoneDecision preGate = DangerZoneGate.EvaluateForPath(
                                path,
                                authenticated: true,
                                dangerZoneEnabled: _config.DangerZoneEnabled,
                                filesEnabled: _config.DangerFilesEnabled,
                                terminalEnabled: _config.DangerTerminalEnabled,
                                recordingsEnabled: _config.DangerRecordingsEnabled,
                                pluginsEnabled: _config.DangerPluginsEnabled,
                                replaysEnabled: _config.DangerReplaysEnabled,
                                isNativeTls: isTls,
                                isRoot: prePrincipal.IsRoot);
                            if (!preGate.Allowed)
                            {
                                DangerAuditService.RecordGateDenial(preGate, prePrincipal.Id, remoteIp, path, "");
                                LogNoiseService.Warn(remoteIp, "gate:" + preGate.Code, $"[SLDataAPI][Control] 危险区门控拒绝 key={prePrincipal.Id} template={prePrincipal.Template} tls={isTls} code={preGate.Code} path={path}");
                                SendJson(stream, preGate.Status, Err(preGate.Message, preGate.Code, new { code = preGate.Code }));
                                return;
                            }
                            int maxDangerBody = DangerLimits.ClampBodyBytes(_config.DangerMaxBodyBytes);
                            if (contentLength > maxDangerBody)
                            {
                                string tooLargeMsg = Localization.PayloadTooLargeWithLimit(maxDangerBody);
                                DangerAuditService.Record(
                                    prePrincipal.Id,
                                    remoteIp,
                                    path,
                                    $"<payload too large: {contentLength} bytes>",
                                    success: false,
                                    status: 413,
                                    message: tooLargeMsg);
                                SendJson(stream, 413, Err(
                                    tooLargeMsg,
                                    Localization.CodePayloadTooLarge,
                                    new { code = Localization.CodePayloadTooLarge, limit_bytes = maxDangerBody }));
                                return;
                            }
                            allowLargeDangerUpload = true;
                        }

                        string body = "";
                        if (contentLength > 0)
                        {
                            // 头缓冲里可能已读入了部分 body 前缀，先接上再补读
                            int bodyLen = (int)contentLength;
                            var bodyBuf = new byte[bodyLen];
                            int total = 0;
                            int prefixLen = headLen - headEnd;
                            if (prefixLen > 0)
                            {
                                int copy = Math.Min(prefixLen, bodyLen);
                                Array.Copy(headBuf, headEnd, bodyBuf, 0, copy);
                                total = copy;
                            }
                            while (total < bodyLen)
                            {
                                int n = stream.Read(bodyBuf, total, bodyLen - total);
                                if (n <= 0) break;
                                total += n;
                                if (!allowLargeDangerUpload && unchecked(Environment.TickCount - startTick) > RequestDeadlineMs)
                                {
                                    SendJson(stream, 408, Err(Localization.TimeoutRequestBody, Localization.CodeTimeout));
                                    return;
                                }
                            }
                            body = Encoding.UTF8.GetString(bodyBuf, 0, total);
                        }

                        // ---- 控制接口 WebSocket 升级（v2.5）----
                        // /ws/control 长连接：call/result 信封，语义与 /control/* HTTP 完全一致。
                        // 返回 true 表示连接已被完整接管（含整个 WS 会话生命周期）。
                        if (WsControlService.TryHandle(client, stream, method, path, query, headers, remoteIp, _config, isTls))
                            return;

                        // ---- 危险区交互式终端 WebSocket 升级（WSS GET /control/danger/terminal/ws，仅限 root Key + 原生 TLS）----
                        if (WsTerminalService.TryHandle(client, stream, method, path, query, headers, remoteIp, _config, isTls))
                            return;

                        // ---- 危险区录音流式下载/预览（GET/HEAD /control/danger/recordings/stream，支持 HTTP Range，仅限 root + 原生 TLS + danger_recordings_enabled；忽略 control_transport）----
                        if (TryHandleRecordingStream(stream, method, path, query, headers, remoteIp, isTls))
                            return;

                        // ---- 危险区回放流式下载（GET/HEAD /control/danger/replays/stream，支持 HTTP Range，仅限 root + 原生 TLS + danger_replays_enabled；忽略 control_transport）----
                        if (TryHandleReplayStream(stream, method, path, query, headers, remoteIp, isTls))
                            return;

                        Route(stream, remoteIp, method, path, query, headers, body, isTls);
                    }
                }
                catch
                {
                    // 单个连接出错不影响其他连接，也不影响 accept 循环
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>在缓冲区内找 \r\n\r\n（请求头结束标记），找不到返回 -1。</summary>
    private static int FindHeaderEnd(byte[] buf, int len)
    {
        for (int i = 0; i + 3 < len; i++)
        {
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i + 4;
        }
        return -1;
    }

    private void Route(Stream stream, string remoteIp, string method, string path, string query,
        Dictionary<string, string> headers, string body, bool isTls)
    {
        try
        {
            // ---- 只读数据接口（原有行为不变） ----
            if (path == "/get_sl_data")
            {
                if (method != "GET")
                {
                    SendJson(stream, 405, Err(Localization.T("Method Not Allowed", "Method Not Allowed"), Localization.CodeMethodNotAllowed));
                    return;
                }

                if (!TryAuthorizeDataPlane(stream, remoteIp, query, headers, "数据接口"))
                    return;

                // 快照模式：BuildJson 只读 volatile 快照 + 局部 Clone + 主线程派发，无共享可变状态，无需加锁
                string json = DataCollector.BuildJson();
                SendJson(stream, 200, json);
                return;
            }

            // ---- 命中部位统计只读数据接口（与 /get_sl_data 同源鉴权，不阻塞主线程） ----
            if (path == "/get_hitbox_stats")
            {
                if (method != "GET")
                {
                    SendJson(stream, 405, Err(Localization.T("Method Not Allowed", "Method Not Allowed"), Localization.CodeMethodNotAllowed));
                    return;
                }

                if (!TryAuthorizeDataPlane(stream, remoteIp, query, headers, "命中统计接口"))
                    return;

                string playerIdRaw;
                string userIdRaw;
                string userIdAltRaw;
                string recentRaw;
                try
                {
                    playerIdRaw = ExtractQueryValue(query, "player_id");
                    userIdRaw = ExtractQueryValue(query, "userid");
                    userIdAltRaw = ExtractQueryValue(query, "user_id");
                    recentRaw = ExtractQueryValue(query, "recent");
                }
                catch (UriFormatException)
                {
                    SendJson(stream, 400, Err(
                        Localization.T("URL 查询参数格式非法", "Invalid URL query string encoding"),
                        Localization.CodeInvalidArgument));
                    return;
                }

                if (!HitboxStatsQuery.TryParse(playerIdRaw, userIdRaw, userIdAltRaw, recentRaw, out HitboxStatsQuery parsed, out string? parseErr))
                {
                    SendJson(stream, 400, Err(parseErr!, Localization.CodeInvalidArgument));
                    return;
                }

                var snapshot = SLDataAPI.Capture.HitboxStatsBridge.BuildSnapshot(
                    parsed.PlayerId,
                    parsed.UserId,
                    parsed.IncludeRecent);
                SendJson(stream, 200, snapshot.ToString(Newtonsoft.Json.Formatting.None));
                return;
            }


            // ---- Adapted plugin discovery (verify_token, same as get_sl_data) ----
            if (path == "/plugins/adapted")
            {
                if (method != "GET")
                {
                    SendJson(stream, 405, Err(Localization.T("Method Not Allowed", "Method Not Allowed"), Localization.CodeMethodNotAllowed));
                    return;
                }

                if (!TryAuthorizeDataPlane(stream, remoteIp, query, headers, "/plugins/adapted"))
                    return;

                // Authoritative full list: use latest main-thread snapshot from DataCollector.
                var snapAp = DataCollector.CachedData?.adapted_plugins ?? PluginEndpointRegistry.Snapshot(includeLiveStatus: false);
                SendJson(stream, 200, Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    success = true,
                    adapted_plugins = snapAp,
                    lang = Localization.Language,
                }));
                return;
            }

            // ---- Adapted plugin read-only subpath: GET /plugins/<id>/<route> ----
            if (path.StartsWith("/plugins/", StringComparison.Ordinal) && path != "/plugins/adapted")
            {
                if (method != "GET")
                {
                    SendJson(stream, 405, Err(Localization.T("Method Not Allowed", "Method Not Allowed"), Localization.CodeMethodNotAllowed));
                    return;
                }

                if (!TryAuthorizeDataPlane(stream, remoteIp, query, headers, "adapted route"))
                    return;

                // Expected: /plugins/{plugin_id}/{route_path}  (exactly two segments after /plugins/)
                string rest = path.Substring("/plugins/".Length);
                string[] segs = rest.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length != 2)
                {
                    SendJson(stream, 404, Err(Localization.T("路径不存在（需要 /plugins/<plugin_id>/<route>）", "Path not found (expected /plugins/<plugin_id>/<route>)"), Localization.CodeNotFound));
                    return;
                }

                string pluginId = Uri.UnescapeDataString(segs[0]);
                string routePath = Uri.UnescapeDataString(segs[1]);

                // Path traversal / charset guards also inside HandleRouteOnMainThread
                if (pluginId.Contains("..") || routePath.Contains(".."))
                {
                    SendJson(stream, 400, Err(Localization.T("invalid path", "invalid path"), Localization.CodeInvalidArgument));
                    return;
                }

                var (st, routeBody) = MainThreadExecutor.RunOnMainThread(
                    () => PluginEndpointRegistry.HandleRouteOnMainThread(pluginId, routePath),
                    out var routeEx,
                    timeoutMs: PluginEndpointRegistry.RouteTimeoutMs);

                if (routeEx != null)
                {
                    Log.Warn($"[SLDataAPI] adapted route dispatch failed: {routeEx.Message}");
                    SendJson(stream, 504, Err(Localization.T("route timeout or dispatch failed", "route timeout or dispatch failed"), Localization.CodeTimeout));
                    return;
                }

                if (st == 204)
                {
                    SendJson(stream, 200, "{\"lang\":\"" + Localization.Language + "\"}");
                    return;
                }

                SendJson(stream, st, string.IsNullOrEmpty(routeBody)
                    ? Err(Localization.T("empty", "empty"), "empty_response")
                    : EnsureRootLang(routeBody));
                return;
            }

            // ---- 控制接口 ----
            if (path.StartsWith("/control/"))
            {
                if (!_config.ControlEnabled)
                {
                    SendJson(stream, 404, Err(Localization.T("控制接口未启用", "Control API is disabled"), Localization.CodeNotFound));
                    return;
                }

                // 传输方式互斥（control_transport）：ws 模式下 HTTP 控制端点整体禁用，
                // 只留 WS 一条通路（http 模式下本检查不触发，HTTP 正常）。
                // data.code = transport_mismatch 是给上游平台的机器可读协商信号：
                // 收到后应改走 /ws/control 的 call 通道重试。
                if (RuntimeSettings.IsWsTransport)
                {
                    SendJson(stream, 404, Newtonsoft.Json.JsonConvert.SerializeObject(new ControlResponse
                    {
                        success = false,
                        message = Localization.T("控制接口已切换为 WebSocket 模式（control_transport: ws），HTTP /control/* 已禁用", "Control API switched to WebSocket mode (control_transport: ws); HTTP /control/* is disabled"),
                        data = new { code = "transport_mismatch", use = "ws" },
                        code = "transport_mismatch",
                    }));
                    return;
                }

                // v2.6.0 推出，代号 PEAK：控制面 API Key（Bearer / X-SLDataAPI-Key）；不再接受 X-Control-Token / ?token=
                string? apiKey = SLDataAPI.Auth.ApiKeyService.ExtractKeyFromHeaders(headers);
                if (!SLDataAPI.Auth.ApiKeyService.TryAuthenticate(remoteIp, apiKey, out var principal, out string authErr, out string authCode))
                {
                    LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI][Control] 鉴权失败 from {remoteIp}: {authErr}");
                    SendJson(stream, 401, Err(authErr, authCode));
                    return;
                }

                if (method != "POST")
                {
                    SendJson(stream, 405, Err(Localization.T("控制接口仅支持 POST", "Control API only supports POST"), Localization.CodeMethodNotAllowed));
                    return;
                }

                if (DangerZoneGate.IsAuthOnlyPath(path))
                {
                    // /control/danger/status 与 /control/whoami：任意已鉴权 Key 可调用，绕过 ACL 与危险区门控；
                    // 仍先做 JSON 对象规范化校验，杜绝畸形或非对象请求体进入控制器。
                    if (!ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(body, out string normalizedAuthBody, out string authBodyErr))
                    {
                        SendJson(stream, 400, Err(authBodyErr, Localization.CodeBadRequest));
                        return;
                    }
                    body = normalizedAuthBody;
                }
                else if (DangerZoneGate.IsDangerZonePath(path))
                {
                    DangerZoneDecision gate = DangerZoneGate.EvaluateForPath(
                        path,
                        authenticated: principal != null,
                        dangerZoneEnabled: _config.DangerZoneEnabled,
                        filesEnabled: _config.DangerFilesEnabled,
                        terminalEnabled: _config.DangerTerminalEnabled,
                        recordingsEnabled: _config.DangerRecordingsEnabled,
                        pluginsEnabled: _config.DangerPluginsEnabled,
                        replaysEnabled: _config.DangerReplaysEnabled,
                        isNativeTls: isTls,
                        isRoot: principal?.IsRoot == true);
                    if (!gate.Allowed)
                    {
                        DangerAuditService.RecordGateDenial(gate, principal?.Id, remoteIp, path, body);
                        LogNoiseService.Warn(remoteIp, "gate:" + gate.Code, $"[SLDataAPI][Control] 危险区门控拒绝 key={principal?.Id} template={principal?.Template} tls={isTls} code={gate.Code} path={path}");
                        SendJson(stream, gate.Status, Err(gate.Message, gate.Code, new { code = gate.Code }));
                        return;
                    }

                    if (!ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(body, out string normalizedDangerBody, out string dangerBodyErr))
                    {
                        DangerAuditService.Record(principal?.Id, remoteIp, path, body, success: false, status: 400, message: dangerBodyErr);
                        SendJson(stream, 400, Err(dangerBodyErr, Localization.CodeBadRequest));
                        return;
                    }
                    body = normalizedDangerBody;
                }
                else
                {
                    // 在 ACL 权限判定与业务分发前校验请求体为 JSON 对象并规范化重序列化（Formatting.None），
                    // 防止单引号/无引号键/注释/尾随 NUL 等非标准 JSON 变体制造解析差异绕过读写判定。
                    if (!ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(body, out string normalizedBody, out string bodyErr))
                    {
                        SendJson(stream, 400, Err(bodyErr, Localization.CodeBadRequest));
                        return;
                    }
                    body = normalizedBody;

                    bool wantWrite = SLDataAPI.Auth.EndpointAcl.IsWriteOperation(path, body);
                    if (principal == null || !principal.Allows(path, wantWrite))
                    {
                        LogNoiseService.Warn(remoteIp, "acl", $"[SLDataAPI][Control] 端点未授权 key={principal?.Id} path={path} write={wantWrite}");
                        SendJson(stream, 403, Err(Localization.Forbidden, Localization.CodeForbidden));
                        return;
                    }
                }

                var (status, json) = ControlController.Handle(path, body, principal!.Id, remoteIp, isTls);
                SendJson(stream, status, json);
                return;
            }

            SendJson(stream, 404, Err(Localization.NotFound, Localization.CodeNotFound));
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 路由处理异常: {ex}");
            try { SendJson(stream, 500, Err(Localization.InternalError, Localization.CodeInternalError)); } catch { }
        }
    }

    /// <summary>
    /// 数据口鉴权：弱/默认 verify_token fail-closed（不比较、不放行）；
    /// 令牌来自 Authorization / X-SLDataAPI-Token，兼容 <c>?token=</c>。
    /// </summary>
    private bool TryAuthorizeDataPlane(Stream stream, string remoteIp, string query,
        Dictionary<string, string> headers, string logTag)
    {
        if (!ControlAuth.IsAcceptableVerifyToken(_config.VerifyToken))
        {
            SendJson(stream, 503, Err(
                Localization.T("数据接口已关闭：verify_token 未设置为强随机值（禁止出厂默认/空/弱口令）。请修改 config.yml 后重启。", "Data API is disabled: verify_token is not a strong random value (factory default, empty, and weak values are rejected). Update config.yml and restart."), Localization.CodeTokenNotConfigured));
            return false;
        }

        string reqToken = ControlAuth.ExtractDataPlaneToken(headers, query);
        if (ControlAuth.QueryHasTokenParam(query) &&
            (headers == null || ControlAuth.ExtractDataPlaneToken(headers, "") == "") &&
            Interlocked.Exchange(ref _queryTokenDeprecationLogged, 1) == 0)
        {
            Log.Warn("[SLDataAPI] 数据口仍在使用 URL ?token=（可能进入访问日志/代理日志）。请改用 Authorization: Bearer 或 X-SLDataAPI-Token；?token= 已弃用，后续版本将移除。");
        }

        if (!ControlAuth.TryAuthenticate(remoteIp, reqToken, _config.VerifyToken ?? "", out string err, highPrivilege: false))
        {
            SLDataAPI.Auth.IpBanService.RecordAuthRejection(remoteIp);
            LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI] {logTag} 鉴权失败 from {remoteIp}: {err} {ControlAuth.DescribeMismatch(reqToken, _config.VerifyToken)}");
            SendJson(stream, 403, Err(err, Localization.ErrorCodeFor(403, err)));
            return false;
        }

        return true;
    }

    private const string RecordingStreamPath = "/control/danger/recordings/stream";
    private const string ReplayStreamPath = "/control/danger/replays/stream";

    /// <summary>
    /// 危险区录音流式读取（<c>GET/HEAD /control/danger/recordings/stream?id=&lt;id&gt;&amp;file=mix|track|zip[&amp;track_id=][&amp;include=][&amp;exclude=][&amp;t_ms=]</c>）。
    /// 顺序：control_enabled (404) → 仅请求头 API Key (401) → DangerZoneGate (含全部子开关) → GET/HEAD (405) → 参数与录音状态校验 → Range/t_ms 流式传输。
    /// 故意忽略 <c>control_transport</c>（字节流端点而非控制面 RPC 调用）。
    /// </summary>
    private bool TryHandleRecordingStream(
        Stream stream,
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        string remoteIp,
        bool isTls)
    {
        if (!path.Equals(RecordingStreamPath, StringComparison.OrdinalIgnoreCase))
            return false;

        bool isHead = string.Equals(method, "HEAD", StringComparison.Ordinal);
        bool isGet = string.Equals(method, "GET", StringComparison.Ordinal);

        try
        {
            if (!_config.ControlEnabled)
            {
                SendJson(stream, 404, Err(Localization.T("控制接口未启用", "Control API is disabled"), Localization.CodeNotFound), omitBody: isHead);
                return true;
            }

            // 仅接受请求头 API Key，严禁从 query string 读取凭据
            string? apiKey = SLDataAPI.Auth.ApiKeyService.ExtractKeyFromHeaders(headers);
            if (!SLDataAPI.Auth.ApiKeyService.TryAuthenticate(remoteIp, apiKey, out var principal, out string authErr, out string authCode) ||
                principal == null)
            {
                LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI][Control] 鉴权失败 from {remoteIp}: {authErr}");
                SendJson(stream, 401, Err(authErr, authCode), omitBody: isHead);
                return true;
            }

            DangerZoneDecision gate = DangerZoneGate.EvaluateForPath(
                RecordingStreamPath,
                authenticated: true,
                dangerZoneEnabled: _config.DangerZoneEnabled,
                filesEnabled: _config.DangerFilesEnabled,
                terminalEnabled: _config.DangerTerminalEnabled,
                recordingsEnabled: _config.DangerRecordingsEnabled,
                pluginsEnabled: _config.DangerPluginsEnabled,
                replaysEnabled: _config.DangerReplaysEnabled,
                isNativeTls: isTls,
                isRoot: principal.IsRoot);
            if (!gate.Allowed)
            {
                DangerAuditService.RecordGateDenial(gate, principal.Id, remoteIp, RecordingStreamPath, "");
                LogNoiseService.Warn(remoteIp, "gate:" + gate.Code, $"[SLDataAPI][Control] 危险区门控拒绝 key={principal.Id} template={principal.Template} tls={isTls} code={gate.Code} path={RecordingStreamPath}");
                SendJson(stream, gate.Status, Err(gate.Message, gate.Code, new { code = gate.Code }), omitBody: isHead);
                return true;
            }

            headers.TryGetValue("Range", out string? rangeHeader);

            if (!isGet && !isHead)
            {
                string msg405 = Localization.T("Method Not Allowed（该端点仅支持 GET / HEAD）", "Method Not Allowed (this endpoint only supports GET / HEAD)");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        BuildRecordingStreamAuditBody("", "", "", "", "", "", rangeHeader),
                        success: false,
                        status: 405,
                        message: msg405);
                }
                SendJson(stream, 405, Err(msg405, Localization.CodeMethodNotAllowed), extraHeaders: "Allow: GET, HEAD\r\n");
                return true;
            }

            string id;
            string file;
            string trackId;
            string includeRaw;
            string excludeRaw;
            string tMsRaw;
            try
            {
                id = ExtractQueryValue(query, "id");
                file = ExtractQueryValue(query, "file");
                trackId = ExtractQueryValue(query, "track_id");
                includeRaw = ExtractQueryValue(query, "include");
                excludeRaw = ExtractQueryValue(query, "exclude");
                tMsRaw = ExtractQueryValue(query, "t_ms");
            }
            catch (UriFormatException)
            {
                string badQueryMsg = Localization.T("URL 查询参数格式非法", "Invalid URL query string encoding");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        BuildRecordingStreamAuditBody("", "", "", "", "", "", rangeHeader),
                        success: false,
                        status: 400,
                        message: badQueryMsg);
                }
                SendJson(stream, 400, Err(badQueryMsg, Localization.CodeBadRequest), omitBody: isHead);
                return true;
            }

            bool hasRangeHeader = !string.IsNullOrWhiteSpace(rangeHeader);
            bool useTimeSeek = false;
            double timeSeekMs = 0.0;
            if (!hasRangeHeader && !string.IsNullOrWhiteSpace(tMsRaw))
            {
                if (!HttpRange.TryParseTimeSeekMs(tMsRaw, out timeSeekMs))
                {
                    string badTMsMsg = Localization.T("无效的 t_ms 参数（需为非负数值）", "Invalid t_ms parameter (must be a non-negative number)");
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        BuildRecordingStreamAuditBody(id, file, trackId, includeRaw, excludeRaw, tMsRaw, rangeHeader),
                        success: false,
                        status: 400,
                        message: badTMsMsg);
                    SendJson(stream, 400, Err(badTMsMsg, Localization.CodeInvalidArgument), omitBody: isHead);
                    return true;
                }
                useTimeSeek = true;
            }

            var catalog = ControlController.GetRecordingCatalog();
            var includeList = SLDataAPI.Voice.RecordingMixer.ParseCsvSelectors(includeRaw);
            var excludeList = SLDataAPI.Voice.RecordingMixer.ParseCsvSelectors(excludeRaw);
            var resolved = catalog.ResolveFileForStream(
                id,
                file,
                trackId,
                includeList,
                excludeList,
                SLDataAPI.Voice.VoiceRecorder.CurrentRoundBase);
            if (!resolved.Success)
            {
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        BuildRecordingStreamAuditBody(id, file, trackId, includeRaw, excludeRaw, tMsRaw, rangeHeader),
                        success: false,
                        status: resolved.ErrorStatus,
                        message: resolved.ErrorMessage);
                }
                SendJson(
                    stream,
                    resolved.ErrorStatus,
                    Err(resolved.ErrorMessage, resolved.ErrorCode, new { code = resolved.ErrorCode }),
                    omitBody: isHead);
                return true;
            }

            if (useTimeSeek && resolved.FileKind == SLDataAPI.Voice.RecordingCatalog.KindZip)
            {
                string badTMsZipMsg = Localization.T("t_ms 参数不支持用于 zip 文件", "The t_ms parameter is not supported for zip files");
                DangerAuditService.Record(
                    principal.Id,
                    remoteIp,
                    RecordingStreamPath,
                    BuildRecordingStreamAuditBody(resolved.Id, resolved.FileKind, resolved.TrackId, includeRaw, excludeRaw, tMsRaw, rangeHeader),
                    success: false,
                    status: 400,
                    message: badTMsZipMsg);
                SendJson(stream, 400, Err(badTMsZipMsg, Localization.CodeInvalidArgument), omitBody: isHead);
                return true;
            }

            string auditBody = BuildRecordingStreamAuditBody(resolved.Id, resolved.FileKind, resolved.TrackId, includeRaw, excludeRaw, tMsRaw, rangeHeader);

            if (resolved.IsMix)
            {
                var mixPlan = resolved.MixPlan!;
                long totalLength = mixPlan.TotalBytes;
                HttpRangeSelection selection = useTimeSeek
                    ? HttpRange.SelectForWavTimeSeek(timeSeekMs, totalLength)
                    : HttpRange.Select(rangeHeader, totalLength);

                if (selection.Status == 416)
                {
                    SendRecordingRangeNotSatisfiable(stream, principal.Id, remoteIp, auditBody, selection, totalLength, isHead);
                    return true;
                }

                if (selection.ShouldAudit)
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        auditBody,
                        success: true,
                        status: selection.Status,
                        message: "ok");
                }

                WriteRecordingStreamHeaders(stream, resolved, selection);

                if (!isHead && selection.Length > 0)
                {
                    using var mixSession = catalog.OpenMixSession(resolved.Id, mixPlan);
                    byte[] block = new byte[65536];
                    long cursor = selection.Start;
                    long remaining = selection.Length;
                    while (remaining > 0)
                    {
                        int want = (int)Math.Min(block.Length, remaining);
                        int produced = mixSession.ReadBytes(cursor, block, 0, want);
                        if (produced <= 0)
                            break;
                        stream.Write(block, 0, produced);
                        cursor += produced;
                        remaining -= produced;
                    }
                }

                stream.Flush();
                return true;
            }

            FileStream? fs = null;
            try
            {
                fs = new FileStream(resolved.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (FileNotFoundException)
            {
                bool isTrack = resolved.FileKind == SLDataAPI.Voice.RecordingCatalog.KindTrack;
                string missingCode = isTrack ? Localization.CodeRecordingTrackNotFound : Localization.CodeRecordingFileMissing;
                string missingMsg = isTrack
                    ? Localization.F("找不到指定音轨（{0}）: {1}", "Recording track not found ({0}): {1}", resolved.TrackId, resolved.Id)
                    : Localization.F("录音文件不存在（{0}）: {1}", "Recording file not found ({0}): {1}", resolved.FileKind, resolved.Id);
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        auditBody,
                        success: false,
                        status: 404,
                        message: missingMsg);
                }
                SendJson(
                    stream,
                    404,
                    Err(missingMsg, missingCode, new { code = missingCode }),
                    omitBody: isHead);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Debug($"[SLDataAPI][RecordingsStream] 打开录音文件失败 id={resolved.Id} file={resolved.FileKind}: {ex.Message}");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        auditBody,
                        success: false,
                        status: 500,
                        message: Localization.InternalError);
                }
                SendJson(stream, 500, Err(Localization.InternalError, Localization.CodeInternalError), omitBody: isHead);
                return true;
            }

            using (fs)
            {
                long totalLength = fs.Length;
                HttpRangeSelection selection = useTimeSeek
                    ? HttpRange.SelectForWavTimeSeek(timeSeekMs, totalLength)
                    : HttpRange.Select(rangeHeader, totalLength);

                if (selection.Status == 416)
                {
                    SendRecordingRangeNotSatisfiable(stream, principal.Id, remoteIp, auditBody, selection, totalLength, isHead);
                    return true;
                }

                // 仅在无 Range 或起始偏移为 0 时记一条危险区审计（避免媒体播放器连续 Range 分片刷屏）
                if (selection.ShouldAudit)
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        RecordingStreamPath,
                        auditBody,
                        success: true,
                        status: selection.Status,
                        message: "ok");
                }

                WriteRecordingStreamHeaders(stream, resolved, selection);

                if (!isHead && selection.Length > 0)
                {
                    fs.Seek(selection.Start, SeekOrigin.Begin);
                    byte[] block = new byte[65536];
                    long remaining = selection.Length;
                    while (remaining > 0)
                    {
                        int want = (int)Math.Min(block.Length, remaining);
                        int read = fs.Read(block, 0, want);
                        if (read <= 0)
                            break;
                        stream.Write(block, 0, read);
                        remaining -= read;
                    }
                }

                stream.Flush();
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI][RecordingsStream] 流式响应中断或异常 from {remoteIp}: {ex.Message}");
            return true;
        }
    }

    private static void SendRecordingRangeNotSatisfiable(
        Stream stream,
        string actorKeyId,
        string remoteIp,
        string auditBody,
        HttpRangeSelection selection,
        long totalLength,
        bool isHead)
    {
        string msg416 = Localization.F("请求的字节范围超出文件大小（总计 {0} 字节）", "Requested byte range exceeds file size (total {0} bytes)", totalLength);
        if (selection.ShouldAudit)
        {
            DangerAuditService.Record(
                actorKeyId,
                remoteIp,
                RecordingStreamPath,
                auditBody,
                success: false,
                status: 416,
                message: msg416);
        }

        string extra416 =
            $"Content-Range: {selection.ContentRangeHeader}\r\n" +
            "Accept-Ranges: bytes\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n";
        SendJson(
            stream,
            416,
            Err(msg416, Localization.CodeRangeNotSatisfiable, new { code = Localization.CodeRangeNotSatisfiable, total_bytes = totalLength }),
            extraHeaders: extra416,
            omitBody: isHead);
    }

    private static void WriteRecordingStreamHeaders(
        Stream stream,
        SLDataAPI.Voice.RecordingFileResolution resolved,
        HttpRangeSelection selection)
    {
        // 复用既有 30s 写超时，防止卡死客户端永久占用工作线程
        try
        {
            if (stream.CanTimeout)
                stream.WriteTimeout = 30000;
        }
        catch { /* 仍受底层 Socket.SendTimeout 约束 */ }

        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(selection.Status).Append(' ').Append(ReasonPhrase(selection.Status)).Append("\r\n");
        sb.Append("Content-Type: ").Append(resolved.ContentType).Append("\r\n");
        if (selection.ContentRangeHeader != null)
            sb.Append("Content-Range: ").Append(selection.ContentRangeHeader).Append("\r\n");
        sb.Append("Content-Length: ").Append(selection.Length).Append("\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        sb.Append("Content-Disposition: ").Append(resolved.ContentDisposition).Append("\r\n");
        sb.Append("Connection: close\r\n");
        sb.Append("\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(headerBytes, 0, headerBytes.Length);
    }

    private static string BuildRecordingStreamAuditBody(
        string? id,
        string? file,
        string? trackId,
        string? include,
        string? exclude,
        string? tMs,
        string? rangeHeader)
    {
        var obj = new Newtonsoft.Json.Linq.JObject
        {
            ["id"] = id ?? "",
            ["file"] = file ?? "",
            ["range"] = string.IsNullOrWhiteSpace(rangeHeader)
                ? Newtonsoft.Json.Linq.JValue.CreateNull()
                : new Newtonsoft.Json.Linq.JValue(rangeHeader!.Trim()),
        };
        if (!string.IsNullOrWhiteSpace(trackId))
            obj["track_id"] = trackId!.Trim();
        if (!string.IsNullOrWhiteSpace(include))
            obj["include"] = include!.Trim();
        if (!string.IsNullOrWhiteSpace(exclude))
            obj["exclude"] = exclude!.Trim();
        if (!string.IsNullOrWhiteSpace(tMs))
            obj["t_ms"] = tMs!.Trim();
        return obj.ToString(Newtonsoft.Json.Formatting.None);
    }

    /// <summary>
    /// 危险区回放流式读取（<c>GET/HEAD /control/danger/replays/stream?id=&lt;id&gt;&amp;file=zip|map|frames</c>）。
    /// 顺序与审计策略同录音流式端点：control_enabled (404) → 仅请求头 API Key (401) → DangerZoneGate → GET/HEAD (405) → Range 流式传输。
    /// 故意忽略 <c>control_transport</c>；<c>zip</c> 直接文件 seek，<c>map</c>/<c>frames</c> 解压条目并按 Range 跳过前导字节。
    /// </summary>
    private bool TryHandleReplayStream(
        Stream stream,
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        string remoteIp,
        bool isTls)
    {
        if (!path.Equals(ReplayStreamPath, StringComparison.OrdinalIgnoreCase))
            return false;

        bool isHead = string.Equals(method, "HEAD", StringComparison.Ordinal);
        bool isGet = string.Equals(method, "GET", StringComparison.Ordinal);

        try
        {
            if (!_config.ControlEnabled)
            {
                SendJson(stream, 404, Err(Localization.T("控制接口未启用", "Control API is disabled"), Localization.CodeNotFound), omitBody: isHead);
                return true;
            }

            // 仅接受请求头 API Key，严禁从 query string 读取凭据
            string? apiKey = SLDataAPI.Auth.ApiKeyService.ExtractKeyFromHeaders(headers);
            if (!SLDataAPI.Auth.ApiKeyService.TryAuthenticate(remoteIp, apiKey, out var principal, out string authErr, out string authCode) ||
                principal == null)
            {
                LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI][Control] 鉴权失败 from {remoteIp}: {authErr}");
                SendJson(stream, 401, Err(authErr, authCode), omitBody: isHead);
                return true;
            }

            DangerZoneDecision gate = DangerZoneGate.EvaluateForPath(
                ReplayStreamPath,
                authenticated: true,
                dangerZoneEnabled: _config.DangerZoneEnabled,
                filesEnabled: _config.DangerFilesEnabled,
                terminalEnabled: _config.DangerTerminalEnabled,
                recordingsEnabled: _config.DangerRecordingsEnabled,
                pluginsEnabled: _config.DangerPluginsEnabled,
                replaysEnabled: _config.DangerReplaysEnabled,
                isNativeTls: isTls,
                isRoot: principal.IsRoot);
            if (!gate.Allowed)
            {
                DangerAuditService.RecordGateDenial(gate, principal.Id, remoteIp, ReplayStreamPath, "");
                LogNoiseService.Warn(remoteIp, "gate:" + gate.Code, $"[SLDataAPI][Control] 危险区门控拒绝 key={principal.Id} template={principal.Template} tls={isTls} code={gate.Code} path={ReplayStreamPath}");
                SendJson(stream, gate.Status, Err(gate.Message, gate.Code, new { code = gate.Code }), omitBody: isHead);
                return true;
            }

            headers.TryGetValue("Range", out string? rangeHeader);

            if (!isGet && !isHead)
            {
                string msg405 = Localization.T("Method Not Allowed（该端点仅支持 GET / HEAD）", "Method Not Allowed (this endpoint only supports GET / HEAD)");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        BuildReplayStreamAuditBody("", "", rangeHeader),
                        success: false,
                        status: 405,
                        message: msg405);
                }
                SendJson(stream, 405, Err(msg405, Localization.CodeMethodNotAllowed), extraHeaders: "Allow: GET, HEAD\r\n");
                return true;
            }

            string id;
            string file;
            try
            {
                id = ExtractQueryValue(query, "id");
                file = ExtractQueryValue(query, "file");
            }
            catch (UriFormatException)
            {
                string badQueryMsg = Localization.T("URL 查询参数格式非法", "Invalid URL query string encoding");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        BuildReplayStreamAuditBody("", "", rangeHeader),
                        success: false,
                        status: 400,
                        message: badQueryMsg);
                }
                SendJson(stream, 400, Err(badQueryMsg, Localization.CodeBadRequest), omitBody: isHead);
                return true;
            }

            var catalog = ControlController.GetReplayCatalog();
            var resolved = catalog.ResolveFileForStream(id, file, SLDataAPI.Replay.ReplayRecorder.CurrentRoundBase);
            if (!resolved.Success)
            {
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        BuildReplayStreamAuditBody(id, file, rangeHeader),
                        success: false,
                        status: resolved.ErrorStatus,
                        message: resolved.ErrorMessage);
                }
                SendJson(
                    stream,
                    resolved.ErrorStatus,
                    Err(resolved.ErrorMessage, resolved.ErrorCode, new { code = resolved.ErrorCode }),
                    omitBody: isHead);
                return true;
            }

            string auditBody = BuildReplayStreamAuditBody(resolved.Id, resolved.FileKind, rangeHeader);

            FileStream? fs = null;
            try
            {
                fs = new FileStream(resolved.ZipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (FileNotFoundException)
            {
                string missingMsg = Localization.F("回放文件不存在（{0}）: {1}", "Replay file not found ({0}): {1}", resolved.FileKind, resolved.Id);
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        auditBody,
                        success: false,
                        status: 404,
                        message: missingMsg);
                }
                SendJson(stream, 404, Err(missingMsg, Localization.CodeReplayFileMissing, new { code = Localization.CodeReplayFileMissing }), omitBody: isHead);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Debug($"[SLDataAPI][ReplaysStream] 打开回放文件失败 id={resolved.Id} file={resolved.FileKind}: {ex.Message}");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        auditBody,
                        success: false,
                        status: 500,
                        message: Localization.InternalError);
                }
                SendJson(stream, 500, Err(Localization.InternalError, Localization.CodeInternalError), omitBody: isHead);
                return true;
            }

            using (fs)
            {
                if (!resolved.IsZipEntry)
                {
                    long totalLength = fs.Length;
                    HttpRangeSelection selection = HttpRange.Select(rangeHeader, totalLength);
                    if (selection.Status == 416)
                    {
                        SendStreamRangeNotSatisfiable(stream, ReplayStreamPath, principal.Id, remoteIp, auditBody, selection, totalLength, isHead);
                        return true;
                    }

                    if (selection.ShouldAudit)
                    {
                        DangerAuditService.Record(
                            principal.Id,
                            remoteIp,
                            ReplayStreamPath,
                            auditBody,
                            success: true,
                            status: selection.Status,
                            message: "ok");
                    }

                    WriteStreamHeaders(stream, resolved.ContentType, resolved.ContentDisposition, selection);

                    if (!isHead && selection.Length > 0)
                    {
                        fs.Seek(selection.Start, SeekOrigin.Begin);
                        byte[] block = new byte[65536];
                        long remaining = selection.Length;
                        while (remaining > 0)
                        {
                            int want = (int)Math.Min(block.Length, remaining);
                            int read = fs.Read(block, 0, want);
                            if (read <= 0)
                                break;
                            stream.Write(block, 0, read);
                            remaining -= read;
                        }
                    }

                    stream.Flush();
                    return true;
                }

                using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
                ZipArchiveEntry? entry = archive.GetEntry(resolved.EntryName!);
                if (entry == null)
                {
                    string missingMsg = Localization.F("回放文件不存在（{0}）: {1}", "Replay file not found ({0}): {1}", resolved.FileKind, resolved.Id);
                    if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                    {
                        DangerAuditService.Record(
                            principal.Id,
                            remoteIp,
                            ReplayStreamPath,
                            auditBody,
                            success: false,
                            status: 404,
                            message: missingMsg);
                    }
                    SendJson(stream, 404, Err(missingMsg, Localization.CodeReplayFileMissing, new { code = Localization.CodeReplayFileMissing }), omitBody: isHead);
                    return true;
                }

                long entryTotal = entry.Length;
                HttpRangeSelection entrySelection = HttpRange.Select(rangeHeader, entryTotal);
                if (entrySelection.Status == 416)
                {
                    SendStreamRangeNotSatisfiable(stream, ReplayStreamPath, principal.Id, remoteIp, auditBody, entrySelection, entryTotal, isHead);
                    return true;
                }

                if (entrySelection.ShouldAudit)
                {
                    DangerAuditService.Record(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        auditBody,
                        success: true,
                        status: entrySelection.Status,
                        message: "ok");
                }

                WriteStreamHeaders(stream, resolved.ContentType, resolved.ContentDisposition, entrySelection);

                if (!isHead && entrySelection.Length > 0)
                {
                    using Stream entryStream = entry.Open();
                    SLDataAPI.Replay.ReplayCatalog.SkipStreamBytes(entryStream, entrySelection.Start);
                    byte[] block = new byte[65536];
                    long remaining = entrySelection.Length;
                    while (remaining > 0)
                    {
                        int want = (int)Math.Min(block.Length, remaining);
                        int read = entryStream.Read(block, 0, want);
                        if (read <= 0)
                            break;
                        stream.Write(block, 0, read);
                        remaining -= read;
                    }
                }

                stream.Flush();
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI][ReplaysStream] 流式响应中断或异常 from {remoteIp}: {ex.Message}");
            return true;
        }
    }

    private static void SendStreamRangeNotSatisfiable(
        Stream stream,
        string endpointPath,
        string actorKeyId,
        string remoteIp,
        string auditBody,
        HttpRangeSelection selection,
        long totalLength,
        bool isHead)
    {
        string msg416 = Localization.F("请求的字节范围超出文件大小（总计 {0} 字节）", "Requested byte range exceeds file size (total {0} bytes)", totalLength);
        if (selection.ShouldAudit)
        {
            DangerAuditService.Record(
                actorKeyId,
                remoteIp,
                endpointPath,
                auditBody,
                success: false,
                status: 416,
                message: msg416);
        }

        string extra416 =
            $"Content-Range: {selection.ContentRangeHeader}\r\n" +
            "Accept-Ranges: bytes\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n";
        SendJson(
            stream,
            416,
            Err(msg416, Localization.CodeRangeNotSatisfiable, new { code = Localization.CodeRangeNotSatisfiable, total_bytes = totalLength }),
            extraHeaders: extra416,
            omitBody: isHead);
    }

    private static void WriteStreamHeaders(
        Stream stream,
        string contentType,
        string contentDisposition,
        HttpRangeSelection selection)
    {
        try
        {
            if (stream.CanTimeout)
                stream.WriteTimeout = 30000;
        }
        catch { /* 仍受底层 Socket.SendTimeout 约束 */ }

        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(selection.Status).Append(' ').Append(ReasonPhrase(selection.Status)).Append("\r\n");
        sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        if (selection.ContentRangeHeader != null)
            sb.Append("Content-Range: ").Append(selection.ContentRangeHeader).Append("\r\n");
        sb.Append("Content-Length: ").Append(selection.Length).Append("\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        sb.Append("Content-Disposition: ").Append(contentDisposition).Append("\r\n");
        sb.Append("Connection: close\r\n");
        sb.Append("\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(headerBytes, 0, headerBytes.Length);
    }

    private static string BuildReplayStreamAuditBody(string? id, string? file, string? rangeHeader)
    {
        var obj = new Newtonsoft.Json.Linq.JObject
        {
            ["id"] = id ?? "",
            ["file"] = file ?? "",
            ["range"] = string.IsNullOrWhiteSpace(rangeHeader)
                ? Newtonsoft.Json.Linq.JValue.CreateNull()
                : new Newtonsoft.Json.Linq.JValue(rangeHeader!.Trim()),
        };
        return obj.ToString(Newtonsoft.Json.Formatting.None);
    }

    private static void SendJson(Stream stream, int code, string jsonBody, string? extraHeaders = null, bool omitBody = false)
    {
        byte[] bodyBytes = string.IsNullOrEmpty(jsonBody)
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes(jsonBody);

        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(ReasonPhrase(code)).Append("\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
        if (!string.IsNullOrEmpty(extraHeaders))
            sb.Append(extraHeaders);
        sb.Append("Connection: close\r\n");
        sb.Append("\r\n");

        byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(header, 0, header.Length);
        if (!omitBody && bodyBytes.Length > 0)
            stream.Write(bodyBytes, 0, bodyBytes.Length);
        stream.Flush();
    }

    private static string ReasonPhrase(int code)
    {
        switch (code)
        {
            case 200: return "OK";
            case 206: return "Partial Content";
            case 400: return "Bad Request";
            case 401: return "Unauthorized";
            case 403: return "Forbidden";
            case 404: return "Not Found";
            case 405: return "Method Not Allowed";
            case 408: return "Request Timeout";
            case 409: return "Conflict";
            case 413: return "Payload Too Large";
            case 416: return "Range Not Satisfiable";
            case 426: return "Upgrade Required";
            case 429: return "Too Many Requests";
            case 431: return "Request Header Fields Too Large";
            case 500: return "Internal Server Error";
            case 501: return "Not Implemented";
            case 504: return "Gateway Timeout";
            default: return "Unknown";
        }
    }

    private static string Err(string message, string? code = null, object? data = null)
    {
        string safeMessage = ErrorMessageSanitizer.SanitizeForClient(message);
        return Newtonsoft.Json.JsonConvert.SerializeObject(new ControlResponse
        {
            success = false,
            message = safeMessage,
            data = data,
            code = code ?? Localization.ErrorCodeFor(400, safeMessage),
        });
    }

    /// <summary>
    /// 适配插件路由可能直接返回 JSON 对象；在其根对象追加 lang（已有 lang / 非对象体原样返回）。
    /// </summary>
    private static string EnsureRootLang(string json)
    {
        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(json);
            if (token is Newtonsoft.Json.Linq.JObject obj && obj["lang"] == null)
            {
                obj["lang"] = Localization.Language;
                return obj.ToString(Newtonsoft.Json.Formatting.None);
            }
        }
        catch { /* 非 JSON 文本：原样透传 */ }
        return json;
    }

    /// <summary>从 URL 查询串提取首个指定键的值（WsControlService 复用）。</summary>
    internal static string ExtractQueryValue(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return "";
        foreach (var pair in query.Split('&'))
        {
            if (string.IsNullOrEmpty(pair)) continue;
            int eq = pair.IndexOf('=');
            string k = eq >= 0 ? pair.Substring(0, eq) : pair;
            string v = eq >= 0 ? pair.Substring(eq + 1) : "";
            if (k == key)
                return Uri.UnescapeDataString(v);
        }
        return "";
    }
}
