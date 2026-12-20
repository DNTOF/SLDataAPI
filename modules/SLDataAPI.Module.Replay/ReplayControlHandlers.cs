// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using SLDataAPI.Control;
using SLDataAPI.Modules;
using SLDataAPI.Replay;
using SLDataAPI.Services;

namespace SLDataAPI.Module.Replay;

internal static class ReplayControlHandlers
{
    public const string ReplayStreamPath = "/control/danger/replays/stream";
    private const int StreamCopyBufferBytes = 65536;

    private static readonly object ReplayCatalogLock = new object();
    private static readonly object StreamAuditLock = new object();
    private static readonly Dictionary<string, DateTime> StreamAuditSeenUtc = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan StreamAuditWindow = TimeSpan.FromSeconds(60);
    private static ReplayCatalog? _replayCatalog;
    private static string _replayCatalogRawDir = "";

    internal static bool ShouldAuditStreamTransfer(string? keyId, string replayId, string fileKind, bool rangeShouldAudit, DateTime? nowUtcOverride = null)
    {
        DateTime nowUtc = nowUtcOverride ?? DateTime.UtcNow;
        string key = (keyId ?? "") + "|" + replayId + "|" + fileKind;
        lock (StreamAuditLock)
        {
            if (StreamAuditSeenUtc.Count > 256)
            {
                var expired = new List<string>();
                foreach (var kv in StreamAuditSeenUtc)
                {
                    if (nowUtc - kv.Value >= StreamAuditWindow)
                        expired.Add(kv.Key);
                }
                for (int i = 0; i < expired.Count; i++)
                    StreamAuditSeenUtc.Remove(expired[i]);
            }

            if (StreamAuditSeenUtc.TryGetValue(key, out DateTime lastUtc) && nowUtc - lastUtc < StreamAuditWindow)
                return rangeShouldAudit;

            StreamAuditSeenUtc[key] = nowUtc;
            return true;
        }
    }

    internal static ReplayCatalog GetReplayCatalog()
    {
        string dir = ReplayRecorder.EffectiveDir;
        lock (ReplayCatalogLock)
        {
            if (_replayCatalog == null || !string.Equals(_replayCatalogRawDir, dir, StringComparison.Ordinal))
            {
                _replayCatalog = new ReplayCatalog(dir);
                _replayCatalogRawDir = dir;
            }
            return _replayCatalog;
        }
    }

    public static (int, string) DangerReplaysAction(string body, string kind)
    {
        JObject req;
        try
        {
            req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
        }
        catch
        {
            return (400, ControlController.FormatJson(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeBadRequest));
        }

        var cfg = Plugin.Instance?.Config;
        ReplayCatalog catalog = GetReplayCatalog();
        string currentRound = ReplayRecorder.CurrentRoundBase;

        ReplayCatalogResult res;
        switch (kind)
        {
            case "list":
            {
                int? limit = null;
                if (req["limit"] != null && req["limit"]!.Type != JTokenType.Null)
                {
                    if (req["limit"]!.Type != JTokenType.Integer)
                    {
                        return (400, ControlController.FormatJson(false, Localization.T("limit 参数格式非法", "Invalid limit parameter"),
                            code: Localization.CodeInvalidArgument));
                    }
                    try
                    {
                        limit = req["limit"]!.Value<int>();
                    }
                    catch
                    {
                        return (400, ControlController.FormatJson(false, Localization.T("limit 参数格式非法", "Invalid limit parameter"),
                            code: Localization.CodeInvalidArgument));
                    }
                }

                res = catalog.List(limit, cfg?.RoundReplay == true, currentRound);
                break;
            }

            case "frames":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                long fromMs = 0L;
                long? toMs = null;
                int? maxFrames = null;
                try
                {
                    if (req["from_ms"] != null && req["from_ms"]!.Type != JTokenType.Null)
                    {
                        if (req["from_ms"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        fromMs = req["from_ms"]!.Value<long>();
                    }
                    if (req["to_ms"] != null && req["to_ms"]!.Type != JTokenType.Null)
                    {
                        if (req["to_ms"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        toMs = req["to_ms"]!.Value<long>();
                    }
                    if (req["max_frames"] != null && req["max_frames"]!.Type != JTokenType.Null)
                    {
                        if (req["max_frames"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        maxFrames = req["max_frames"]!.Value<int>();
                    }
                }
                catch
                {
                    return (400, ControlController.FormatJson(false, Localization.T("from_ms、to_ms 或 max_frames 参数格式非法", "Invalid from_ms, to_ms, or max_frames parameter"),
                        code: Localization.CodeInvalidArgument));
                }

                res = catalog.GetFrames(id, fromMs, toMs, maxFrames, currentRound);
                break;
            }

            case "map":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                res = catalog.GetMap(id, currentRound);
                break;
            }

            case "read_chunk":
            {
                string? id = req["id"]?.Type == JTokenType.String ? req["id"]!.Value<string>() : null;
                string? file = req["file"]?.Type == JTokenType.String ? req["file"]!.Value<string>() : null;
                long offset = 0L;
                int? length = null;
                try
                {
                    if (req["offset"] != null && req["offset"]!.Type != JTokenType.Null)
                    {
                        if (req["offset"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        offset = req["offset"]!.Value<long>();
                    }
                    if (req["length"] != null && req["length"]!.Type != JTokenType.Null)
                    {
                        if (req["length"]!.Type != JTokenType.Integer)
                            throw new FormatException();
                        length = req["length"]!.Value<int>();
                    }
                }
                catch
                {
                    return (400, ControlController.FormatJson(false, Localization.T("offset 或 length 参数格式非法", "Invalid offset or length parameter"),
                        code: Localization.CodeBadRequest));
                }

                int cap = cfg != null
                    ? DangerLimits.ClampRecordingChunkBytes(cfg.DangerRecordingChunkBytes)
                    : DangerLimits.DefaultRecordingChunkBytes;
                res = catalog.ReadChunk(id, file, offset, length, cap, currentRound);
                break;
            }

            default:
                return (404, ControlController.FormatJson(false, Localization.NotFound, code: Localization.CodeNotFound));
        }

        return (res.Status, ControlController.FormatJson(res.Success, res.Message, res.Data!, code: res.Code));
    }

    public static bool TryHandleReplayStream(
        Config _config,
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
                HttpServer.SendJsonPublic(stream, 404, HttpServer.ErrPublic(Localization.T("控制接口未启用", "Control API is disabled"), Localization.CodeNotFound), omitBody: isHead);
                return true;
            }

            // 仅接受请求头 API Key，严禁从 query string 读取凭据
            string? apiKey = SLDataAPI.Auth.ApiKeyService.ExtractKeyFromHeaders(headers);
            if (!SLDataAPI.Auth.ApiKeyService.TryAuthenticate(remoteIp, apiKey, out var principal, out string authErr, out string authCode) ||
                principal == null)
            {
                LogNoiseService.Warn(remoteIp, "auth", $"[SLDataAPI][Control] 鉴权失败 from {remoteIp}: {authErr}");
                HttpServer.SendJsonPublic(stream, 401, HttpServer.ErrPublic(authErr, authCode), omitBody: isHead);
                return true;
            }

            DangerGateResult gate = SLDataApiModuleHost.EvaluateDangerGate(
                ReplayStreamPath,
                _config,
                authenticated: true,
                isNativeTls: isTls,
                isRoot: principal.IsRoot);
            if (!gate.Allowed)
            {
                SLDataApiModuleHost.DangerZone?.RecordGateDenial(gate, principal.Id, remoteIp, ReplayStreamPath, "");
                LogNoiseService.Warn(remoteIp, "gate:" + gate.Code, $"[SLDataAPI][Control] 危险区门控拒绝 key={principal.Id} template={principal.Template} tls={isTls} code={gate.Code} path={ReplayStreamPath}");
                HttpServer.SendJsonPublic(stream, gate.Status, HttpServer.ErrPublic(gate.Message, gate.Code, new { code = gate.Code }), omitBody: isHead);
                return true;
            }

            headers.TryGetValue("Range", out string? rangeHeader);

            if (!isGet && !isHead)
            {
                string msg405 = Localization.T("Method Not Allowed（该端点仅支持 GET / HEAD）", "Method Not Allowed (this endpoint only supports GET / HEAD)");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    SLDataApiModuleHost.DangerZone?.RecordAudit(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        BuildReplayStreamAuditBody("", "", rangeHeader),
                        success: false,
                        status: 405,
                        message: msg405);
                }
                HttpServer.SendJsonPublic(stream, 405, HttpServer.ErrPublic(msg405, Localization.CodeMethodNotAllowed), extraHeaders: "Allow: GET, HEAD\r\n");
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
                    SLDataApiModuleHost.DangerZone?.RecordAudit(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        BuildReplayStreamAuditBody("", "", rangeHeader),
                        success: false,
                        status: 400,
                        message: badQueryMsg);
                }
                HttpServer.SendJsonPublic(stream, 400, HttpServer.ErrPublic(badQueryMsg, Localization.CodeBadRequest), omitBody: isHead);
                return true;
            }

            var catalog = GetReplayCatalog();
            var resolved = catalog.ResolveFileForStream(id, file, SLDataAPI.Replay.ReplayRecorder.CurrentRoundBase);
            if (!resolved.Success)
            {
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    SLDataApiModuleHost.DangerZone?.RecordAudit(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        BuildReplayStreamAuditBody(id, file, rangeHeader),
                        success: false,
                        status: resolved.ErrorStatus,
                        message: resolved.ErrorMessage);
                }
                HttpServer.SendJsonPublic(
                    stream,
                    resolved.ErrorStatus,
                    HttpServer.ErrPublic(resolved.ErrorMessage, resolved.ErrorCode, new { code = resolved.ErrorCode }),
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
                    SLDataApiModuleHost.DangerZone?.RecordAudit(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        auditBody,
                        success: false,
                        status: 404,
                        message: missingMsg);
                }
                HttpServer.SendJsonPublic(stream, 404, HttpServer.ErrPublic(missingMsg, Localization.CodeReplayFileMissing, new { code = Localization.CodeReplayFileMissing }), omitBody: isHead);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Debug($"[SLDataAPI][ReplaysStream] 打开回放文件失败 id={resolved.Id} file={resolved.FileKind}: {ex.Message}");
                if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                {
                    SLDataApiModuleHost.DangerZone?.RecordAudit(
                        principal.Id,
                        remoteIp,
                        ReplayStreamPath,
                        auditBody,
                        success: false,
                        status: 500,
                        message: Localization.InternalError);
                }
                HttpServer.SendJsonPublic(stream, 500, HttpServer.ErrPublic(Localization.InternalError, Localization.CodeInternalError), omitBody: isHead);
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
                        SendRangeNotSatisfiable(stream, ReplayStreamPath, principal.Id, remoteIp, auditBody, selection, totalLength, isHead);
                        return true;
                    }

                    if (ShouldAuditStreamTransfer(principal.Id, resolved.Id, resolved.FileKind, selection.ShouldAudit))
                    {
                        SLDataApiModuleHost.TryRecordDangerAudit(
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

                ZipArchive archive;
                try
                {
                    archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
                }
                catch (InvalidDataException ex)
                {
                    Log.Debug($"[SLDataAPI][ReplaysStream] 回放 zip 损坏 id={resolved.Id} file={resolved.FileKind}: {ex.Message}");
                    if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                    {
                        SLDataApiModuleHost.DangerZone?.RecordAudit(
                            principal.Id,
                            remoteIp,
                            ReplayStreamPath,
                            auditBody,
                            success: false,
                            status: 500,
                            message: Localization.InternalError);
                    }
                    HttpServer.SendJsonPublic(stream, 500, HttpServer.ErrPublic(Localization.InternalError, Localization.CodeInternalError), omitBody: isHead);
                    return true;
                }

                using (archive)
                {
                    ZipArchiveEntry? entry = archive.GetEntry(resolved.EntryName!);
                    if (entry == null)
                    {
                        string missingMsg = Localization.F("回放文件不存在（{0}）: {1}", "Replay file not found ({0}): {1}", resolved.FileKind, resolved.Id);
                        if (HttpRange.ShouldAuditPreRangeError(rangeHeader))
                        {
                            SLDataApiModuleHost.DangerZone?.RecordAudit(
                                principal.Id,
                                remoteIp,
                                ReplayStreamPath,
                                auditBody,
                                success: false,
                                status: 404,
                                message: missingMsg);
                        }
                        HttpServer.SendJsonPublic(stream, 404, HttpServer.ErrPublic(missingMsg, Localization.CodeReplayFileMissing, new { code = Localization.CodeReplayFileMissing }), omitBody: isHead);
                        return true;
                    }

                    long entryTotal = entry.Length;
                    HttpRangeSelection entrySelection = HttpRange.Select(rangeHeader, entryTotal);
                    if (entrySelection.Status == 416)
                    {
                        SendRangeNotSatisfiable(stream, ReplayStreamPath, principal.Id, remoteIp, auditBody, entrySelection, entryTotal, isHead);
                        return true;
                    }

                    if (ShouldAuditStreamTransfer(principal.Id, resolved.Id, resolved.FileKind, entrySelection.ShouldAudit))
                    {
                        SLDataApiModuleHost.TryRecordDangerAudit(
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
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI][ReplaysStream] 流式响应中断或异常 from {remoteIp}: {ex.Message}");
            return true;
        }
    }

    private static string BuildReplayStreamAuditBody(string? id, string? file, string? rangeHeader)
    {
        var obj = new JObject
        {
            ["id"] = id ?? "",
            ["file"] = file ?? "",
            ["range"] = string.IsNullOrWhiteSpace(rangeHeader)
                ? JValue.CreateNull()
                : new JValue(rangeHeader!.Trim()),
        };
        return obj.ToString(Newtonsoft.Json.Formatting.None);
    }

    private static void SendRangeNotSatisfiable(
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
            SLDataApiModuleHost.DangerZone?.RecordAudit(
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
        HttpServer.SendJsonPublic(
            stream,
            416,
            HttpServer.ErrPublic(msg416, Localization.CodeRangeNotSatisfiable, new Dictionary<string, object?>
            {
                ["code"] = Localization.CodeRangeNotSatisfiable,
                ["total_bytes"] = totalLength,
            }),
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

        string reason = selection.Status == 206 ? "Partial Content" : "OK";
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(selection.Status).Append(' ').Append(reason).Append("\r\n");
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

    private static string ExtractQueryValue(string query, string key)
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
