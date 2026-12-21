// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;

namespace SLDataAPI.Replay;

/// <summary>回放只读端点操作结果（纯逻辑，仅依赖 BCL + Newtonsoft，可供单元测试直接链接）。</summary>
public sealed class ReplayCatalogResult
{
    public int Status { get; }
    public bool Success { get; }
    public string Message { get; }
    public string? Code { get; }
    public object? Data { get; }

    private ReplayCatalogResult(int status, bool success, string message, string? code, object? data)
    {
        Status = status;
        Success = success;
        Message = message;
        Code = code;
        Data = data;
    }

    public static ReplayCatalogResult Ok(object? data, string message = "ok") =>
        new ReplayCatalogResult(200, true, message, null, data);

    public static ReplayCatalogResult Fail(int status, string message, string code, object? data = null) =>
        new ReplayCatalogResult(status, false, ErrorMessageSanitizer.SanitizeForClient(message), code, data);
}

/// <summary>回放流式端点解析结果（供 HttpServer GET/HEAD Range 复用校验、zip 条目与错误码）。</summary>
public sealed class ReplayStreamResolution
{
    public bool Success { get; }
    public int ErrorStatus { get; }
    public string ErrorCode { get; }
    public string ErrorMessage { get; }
    public string Id { get; }
    public string FileKind { get; }
    public string ZipPath { get; }
    public string? EntryName { get; }
    public long TotalBytes { get; }
    public string ContentType { get; }
    public string ContentDisposition { get; }

    public bool IsZipEntry => !string.IsNullOrEmpty(EntryName);

    private ReplayStreamResolution(
        bool success,
        int errorStatus,
        string errorCode,
        string errorMessage,
        string id,
        string fileKind,
        string zipPath,
        string? entryName,
        long totalBytes,
        string contentType,
        string contentDisposition)
    {
        Success = success;
        ErrorStatus = errorStatus;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        Id = id;
        FileKind = fileKind;
        ZipPath = zipPath;
        EntryName = entryName;
        TotalBytes = totalBytes;
        ContentType = contentType;
        ContentDisposition = contentDisposition;
    }

    public static ReplayStreamResolution Ok(
        string id,
        string fileKind,
        string zipPath,
        string? entryName,
        long totalBytes,
        string contentType,
        string contentDisposition) =>
        new ReplayStreamResolution(true, 200, "", "", id, fileKind, zipPath, entryName, totalBytes, contentType, contentDisposition);

    public static ReplayStreamResolution Fail(int status, string code, string message) =>
        new ReplayStreamResolution(false, status, code, ErrorMessageSanitizer.SanitizeForClient(message), "", "", "", null, 0L, "", "");
}

/// <summary>
/// 回合移动回放只读目录、帧窗口流式查询、地图读取与分块读取服务
/// （纯逻辑，仅依赖 BCL + Newtonsoft + System.IO.Compression，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 安全与性能约束：
///   - 回放 ID 必须严格匹配 <c>^replay_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$</c>，绝不接受客户端传入任意路径；
///   - 全部文件路径仅在回放目录内按模板拼接，并通过 <see cref="ReplayFiles.IsPathInsideDirectory"/> 边界校验；
///   - 仅当 <c>&lt;id&gt;.sldreplay.zip</c> 存在时判定为 <c>finalized: true</c>；进行中或仅有临时文件的回合在 <c>list</c> 中
///     仅返回 <c>{id, round_number, started_at, finalized: false, size_bytes}</c>，对其调用 <c>frames</c> / <c>map</c> / <c>read_chunk</c> / <c>stream</c>
///     一律返回 <c>409 replay_not_finalized</c>；
///   - <c>frames</c> 逐行流式读取 zip 内 <c>frames.jsonl</c>（不整文件载入内存）；<c>from_ms &gt; 0</c> 时从头线性扫描维护每位活跃玩家
///     截至 <c>from_ms</c> 的最新关键帧并在窗口前以 <c>"seed": true</c> 输出；
///   - <c>read_chunk</c> / <c>stream</c> 对 <c>map</c> / <c>frames</c> 流式解压并跳过前 <c>offset</c> 字节读取所需区间；
///   - zip 的 SHA-256 与 <c>map.json</c> 摘要均按 <c>(path, length, mtime)</c> 缓存。
/// </summary>
public sealed class ReplayCatalog
{
    public const int DefaultListLimit = 50;
    public const int MinListLimit = 1;
    public const int MaxListLimit = 200;

    public const int DefaultMaxFrames = 5000;
    public const int MinMaxFrames = 1;
    public const int MaxFramesPerRequest = 20000;

    public const string KindZip = "zip";
    public const string KindMap = "map";
    public const string KindFrames = "frames";

    public const string ContentTypeZip = "application/zip";
    public const string ContentTypeJson = "application/json";
    public const string ContentTypeNdjson = "application/x-ndjson";

    private const int MaxCacheEntries = 2048;

    private readonly string _normalizedDir;
    private readonly Func<string, string> _sha256Computer;
    private readonly Func<string, ReplayMapSummary?> _mapSummaryReader;
    private readonly object _cacheLock = new object();
    private readonly Dictionary<string, ShaCacheEntry> _shaCache;
    private readonly Dictionary<string, MapSummaryCacheEntry> _metaCache;

    private readonly struct ShaCacheEntry
    {
        public readonly long Length;
        public readonly long LastWriteUtcTicks;
        public readonly string Sha256;

        public ShaCacheEntry(long length, long lastWriteUtcTicks, string sha256)
        {
            Length = length;
            LastWriteUtcTicks = lastWriteUtcTicks;
            Sha256 = sha256;
        }
    }

    private readonly struct MapSummaryCacheEntry
    {
        public readonly long Length;
        public readonly long LastWriteUtcTicks;
        public readonly ReplayMapSummary? Summary;

        public MapSummaryCacheEntry(long length, long lastWriteUtcTicks, ReplayMapSummary? summary)
        {
            Length = length;
            LastWriteUtcTicks = lastWriteUtcTicks;
            Summary = summary;
        }
    }

    /// <summary>从 <c>map.json</c> 抽取的轻量级摘要（供 <c>list</c> 与 <c>frames</c> 头部复用并缓存）。</summary>
    public sealed class ReplayMapSummary
    {
        public int Version { get; set; } = ReplayFrameBuilder.FormatVersion;
        public string CoordSpace { get; set; } = ReplayFrameBuilder.CoordSpace;
        public string Units { get; set; } = ReplayFrameBuilder.Units;
        public int TickMs { get; set; } = ReplayFrameBuilder.TickMs;
        public int KeyframeMs { get; set; } = ReplayFrameBuilder.KeyframeIntervalMs;
        public int? RoundNumber { get; set; }
        public string? StartedAt { get; set; }
        public long? DurationMs { get; set; }
        public long? FrameCount { get; set; }
        public int? PlayerCount { get; set; }
        public bool Truncated { get; set; }
    }

    private enum RoundState
    {
        Unknown = 0,
        InProgress = 1,
        Finalized = 2,
    }

    public string ReplayDir => _normalizedDir;
    public bool IsDirConfigured => !string.IsNullOrEmpty(_normalizedDir);

    public ReplayCatalog(
        string? replayDir,
        Func<string, string>? sha256Computer = null,
        Func<string, ReplayMapSummary?>? mapSummaryReader = null)
    {
        _normalizedDir = ReplayFiles.TryNormalizeDirectory(replayDir) ?? "";
        _sha256Computer = sha256Computer ?? ComputeSha256Hex;
        _mapSummaryReader = mapSummaryReader ?? ReadMapSummaryFromZip;
        StringComparer pathCmp = Path.DirectorySeparatorChar == '\\'
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        _shaCache = new Dictionary<string, ShaCacheEntry>(pathCmp);
        _metaCache = new Dictionary<string, MapSummaryCacheEntry>(pathCmp);
    }

    /// <summary>钳制 list 的 limit（默认 50，范围 1..200）。</summary>
    public static int ClampLimit(int? limit)
    {
        if (!limit.HasValue) return DefaultListLimit;
        if (limit.Value < MinListLimit) return MinListLimit;
        if (limit.Value > MaxListLimit) return MaxListLimit;
        return limit.Value;
    }

    /// <summary>规范化文件种类（zip / map / frames）。</summary>
    public static bool TryNormalizeFileKind(string? rawFile, out string normalizedKind)
    {
        normalizedKind = "";
        if (string.IsNullOrWhiteSpace(rawFile))
            return false;

        string k = rawFile!.Trim().ToLowerInvariant();
        if (k == KindZip || k == KindMap || k == KindFrames)
        {
            normalizedKind = k;
            return true;
        }
        return false;
    }

    public static string ContentTypeForKind(string normalizedKind) => normalizedKind switch
    {
        KindZip => ContentTypeZip,
        KindMap => ContentTypeJson,
        KindFrames => ContentTypeNdjson,
        _ => "application/octet-stream",
    };

    /// <summary>仅按合法回放 ID 解析 <c>&lt;id&gt;.sldreplay.zip</c> 在回放目录内的安全绝对路径。</summary>
    public bool TryResolveSafeZipPath(string? id, out string fullPath)
    {
        fullPath = "";
        if (!IsDirConfigured || !ReplayFiles.IsValidReplayId(id))
            return false;

        string fileName = ReplayFiles.ZipFileName(id!);
        try
        {
            string candidate = Path.GetFullPath(Path.Combine(_normalizedDir, fileName));
            if (!ReplayFiles.IsPathInsideDirectory(_normalizedDir, candidate))
                return false;
            if (SLDataAPI.Services.PathPermissionHardener.IsSymbolicLinkOrReparsePoint(candidate))
                return false;
            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>列举回放目录中的所有回合（最新在前；进行中回合仅返回 id/round_number/started_at/finalized:false/size_bytes）。</summary>
    public ReplayCatalogResult List(int? limit, bool replayRecordingEnabled, string? currentRoundBase = null)
    {
        int effectiveLimit = ClampLimit(limit);

        try
        {
            var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            if (IsDirConfigured && Directory.Exists(_normalizedDir))
            {
                foreach (string filePath in Directory.EnumerateFiles(_normalizedDir))
                {
                    string fileName = Path.GetFileName(filePath);
                    if (!ReplayFiles.IsReplayFileName(fileName))
                        continue;

                    string roundBase = ReplayFiles.RoundBaseOf(fileName);
                    if (!ReplayFiles.IsValidReplayId(roundBase))
                        continue;

                    if (!groups.TryGetValue(roundBase, out List<string>? list))
                    {
                        list = new List<string>();
                        groups[roundBase] = list;
                    }
                    list.Add(filePath);
                }
            }

            if (!string.IsNullOrEmpty(currentRoundBase) && ReplayFiles.IsValidReplayId(currentRoundBase))
            {
                if (!groups.ContainsKey(currentRoundBase!))
                    groups[currentRoundBase!] = new List<string>();
            }

            var ordered = groups
                .Select(kv =>
                {
                    ReplayFiles.TryParseReplayId(kv.Key, out int rn, out DateTimeOffset? started);
                    return new
                    {
                        Id = kv.Key,
                        RoundNumber = rn,
                        StartedAt = started,
                        SortTime = started ?? DateTimeOffset.MinValue,
                        Files = kv.Value,
                    };
                })
                .OrderByDescending(x => x.SortTime)
                .ThenByDescending(x => x.RoundNumber)
                .ThenByDescending(x => x.Id, StringComparer.Ordinal)
                .Take(effectiveLimit)
                .ToList();

            var itemsArr = new JArray();
            foreach (var item in ordered)
                itemsArr.Add(BuildListEntry(item.Id, item.RoundNumber, item.StartedAt, item.Files));

            var data = new JObject
            {
                ["dir_configured"] = IsDirConfigured,
                ["recording_enabled"] = replayRecordingEnabled,
                ["count"] = itemsArr.Count,
                ["items"] = itemsArr,
            };
            return ReplayCatalogResult.Ok(data);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return ReplayCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>
    /// 流式读取已定稿回放的帧时间窗口：
    ///   - <c>from_ms &gt; 0</c> 时从头线性扫描，为每位在 <c>from_ms</c> 仍活跃的玩家先输出截至 <c>from_ms</c> 的最新关键帧并标记 <c>"seed": true</c>；
    ///   - 绝不将完整 <c>frames.jsonl</c> 载入内存；最多返回 <c>max_frames</c> 条（默认 5000，上限 20000）。
    /// </summary>
    public ReplayCatalogResult GetFrames(
        string? id,
        long fromMs = 0L,
        long? toMs = null,
        int? maxFrames = null,
        string? currentRoundBase = null)
    {
        if (!ReplayFiles.IsValidReplayId(id))
            return InvalidIdResult();

        if (fromMs < 0L || (toMs.HasValue && (toMs.Value < 0L || toMs.Value < fromMs)))
        {
            return ReplayCatalogResult.Fail(
                400,
                Localization.T("无效的 from_ms 或 to_ms 参数（需为非负整数且 to_ms >= from_ms）", "Invalid from_ms or to_ms parameter (must be non-negative integers with to_ms >= from_ms)"),
                Localization.CodeInvalidArgument);
        }

        if (maxFrames.HasValue && maxFrames.Value < MinMaxFrames)
        {
            return ReplayCatalogResult.Fail(
                400,
                Localization.T("无效的 max_frames 参数（需为正整数）", "Invalid max_frames parameter (must be a positive integer)"),
                Localization.CodeInvalidArgument);
        }

        int effectiveMax = maxFrames.HasValue
            ? Math.Min(maxFrames.Value, MaxFramesPerRequest)
            : DefaultMaxFrames;

        string safeId = id!;
        try
        {
            RoundState state = ResolveRoundState(safeId, currentRoundBase, out string zipPath);
            if (state == RoundState.Unknown)
                return NotFoundResult(safeId);
            if (state == RoundState.InProgress)
                return NotFinalizedResult(safeId);

            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            ZipArchiveEntry? mapEntry = archive.GetEntry(ReplayFiles.MapEntryName);
            if (mapEntry == null)
                return FileMissingResult(safeId, KindMap);

            ZipArchiveEntry? framesEntry = archive.GetEntry(ReplayFiles.FramesEntryName);
            if (framesEntry == null)
                return FileMissingResult(safeId, KindFrames);

            ReplayMapSummary headerSummary;
            try
            {
                using var mapSr = new StreamReader(mapEntry.Open(), Encoding.UTF8);
                JObject mapObj = ParseJObjectRaw(mapSr.ReadToEnd());
                headerSummary = ExtractSummary(mapObj);
            }
            catch (Exception ex)
            {
                return ReplayCatalogResult.Fail(
                    500,
                    Localization.F("回放元数据文件解析失败: {0}", "Failed to parse replay map metadata: {0}", ex.Message),
                    Localization.CodeInternalError);
            }

            var framesArr = new JArray();
            long? nextFromMs = null;
            bool truncatedWindow = false;

            Dictionary<int, JObject>? seedByPlayer = fromMs > 0L ? new Dictionary<int, JObject>() : null;
            List<JObject>? atFromExtras = fromMs > 0L ? new List<JObject>() : null;
            bool seedsFlushed = fromMs == 0L;

            bool FlushSeedsAndExtras()
            {
                if (seedsFlushed)
                    return true;
                seedsFlushed = true;

                if (seedByPlayer != null && seedByPlayer.Count > 0)
                {
                    foreach (KeyValuePair<int, JObject> kv in seedByPlayer.OrderBy(k => k.Key))
                    {
                        if (framesArr.Count >= effectiveMax)
                        {
                            truncatedWindow = true;
                            nextFromMs = fromMs;
                            return false;
                        }
                        var seedCopy = (JObject)kv.Value.DeepClone();
                        seedCopy["seed"] = true;
                        framesArr.Add(seedCopy);
                    }
                }

                if (atFromExtras != null && atFromExtras.Count > 0)
                {
                    for (int i = 0; i < atFromExtras.Count; i++)
                    {
                        if (framesArr.Count >= effectiveMax)
                        {
                            truncatedWindow = true;
                            nextFromMs = fromMs;
                            return false;
                        }
                        framesArr.Add(atFromExtras[i]);
                    }
                }

                return true;
            }

            using (var framesStream = framesEntry.Open())
            using (var sr = new StreamReader(framesStream, Encoding.UTF8))
            {
                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    JObject obj;
                    long tMs;
                    int pid;
                    bool isLeave;
                    bool isKf;
                    try
                    {
                        obj = ParseJObjectRaw(line);
                        JToken? tTok = obj["t_ms"];
                        if (tTok != null && tTok.Type != JTokenType.Null && tTok.Type != JTokenType.Integer)
                            continue;
                        tMs = tTok != null && tTok.Type == JTokenType.Integer ? tTok.Value<long>() : 0L;

                        JToken? pTok = obj["player_id"];
                        if (pTok != null && pTok.Type != JTokenType.Null && pTok.Type != JTokenType.Integer)
                            continue;
                        pid = pTok != null && pTok.Type == JTokenType.Integer ? pTok.Value<int>() : 0;

                        JToken? evTok = obj["event"];
                        isLeave = evTok != null && evTok.Type == JTokenType.String &&
                                  string.Equals(evTok.Value<string>(), "leave", StringComparison.Ordinal);
                        isKf = obj["kf"]?.Type == JTokenType.Boolean && obj["kf"]!.Value<bool>();
                    }
                    catch
                    {
                        continue;
                    }

                    if (!seedsFlushed)
                    {
                        if (tMs < fromMs)
                        {
                            if (pid > 0)
                            {
                                if (isLeave)
                                    seedByPlayer!.Remove(pid);
                                else if (isKf)
                                    seedByPlayer![pid] = obj;
                            }
                            continue;
                        }

                        if (tMs == fromMs)
                        {
                            if (pid > 0 && isKf && !isLeave)
                                seedByPlayer![pid] = obj;
                            else
                                atFromExtras!.Add(obj);
                            continue;
                        }

                        if (!FlushSeedsAndExtras())
                            break;
                    }

                    if (toMs.HasValue && tMs > toMs.Value)
                        break;

                    if (framesArr.Count >= effectiveMax)
                    {
                        truncatedWindow = true;
                        nextFromMs = tMs;
                        break;
                    }

                    framesArr.Add(obj);
                }
            }

            if (!seedsFlushed)
                FlushSeedsAndExtras();

            var headerObj = new JObject
            {
                ["version"] = headerSummary.Version,
                ["coord_space"] = headerSummary.CoordSpace,
                ["units"] = headerSummary.Units,
                ["tick_ms"] = headerSummary.TickMs,
                ["keyframe_ms"] = headerSummary.KeyframeMs,
            };

            var data = new JObject
            {
                ["id"] = safeId,
                ["header"] = headerObj,
                ["from_ms"] = fromMs,
                ["to_ms"] = toMs.HasValue ? (JToken)new JValue(toMs.Value) : JValue.CreateNull(),
                ["frames"] = framesArr,
                ["next_from_ms"] = nextFromMs.HasValue ? (JToken)new JValue(nextFromMs.Value) : JValue.CreateNull(),
                ["truncated_window"] = truncatedWindow,
            };
            return ReplayCatalogResult.Ok(data);
        }
        catch (FileNotFoundException)
        {
            return FileMissingResult(safeId, KindZip);
        }
        catch (InvalidDataException ex)
        {
            return ReplayCatalogResult.Fail(
                500,
                Localization.F("回放元数据文件解析失败: {0}", "Failed to parse replay map metadata: {0}", ex.Message),
                Localization.CodeInternalError);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return ReplayCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>返回指定已定稿回放包内的 <c>map.json</c> 对象。</summary>
    public ReplayCatalogResult GetMap(string? id, string? currentRoundBase = null)
    {
        if (!ReplayFiles.IsValidReplayId(id))
            return InvalidIdResult();

        string safeId = id!;
        try
        {
            RoundState state = ResolveRoundState(safeId, currentRoundBase, out string zipPath);
            if (state == RoundState.Unknown)
                return NotFoundResult(safeId);
            if (state == RoundState.InProgress)
                return NotFinalizedResult(safeId);

            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            ZipArchiveEntry? mapEntry = archive.GetEntry(ReplayFiles.MapEntryName);
            if (mapEntry == null)
                return FileMissingResult(safeId, KindMap);

            using var sr = new StreamReader(mapEntry.Open(), Encoding.UTF8);
            string rawJson = sr.ReadToEnd();
            JObject mapObj;
            try
            {
                mapObj = ParseJObjectRaw(rawJson);
            }
            catch (Exception ex)
            {
                return ReplayCatalogResult.Fail(
                    500,
                    Localization.F("回放元数据文件解析失败: {0}", "Failed to parse replay map metadata: {0}", ex.Message),
                    Localization.CodeInternalError);
            }

            return ReplayCatalogResult.Ok(mapObj);
        }
        catch (FileNotFoundException)
        {
            return FileMissingResult(safeId, KindZip);
        }
        catch (InvalidDataException ex)
        {
            return ReplayCatalogResult.Fail(
                500,
                Localization.F("回放元数据文件解析失败: {0}", "Failed to parse replay map metadata: {0}", ex.Message),
                Localization.CodeInternalError);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return ReplayCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>
    /// 分块读取已定稿回放的 <c>zip</c> / <c>map</c> / <c>frames</c>（与录音 <c>read_chunk</c> 共享信封与单块上限）。
    /// 对 <c>map</c> / <c>frames</c> 流式解压 zip 条目并跳过前 <c>offset</c> 字节，<c>total_bytes</c> 为未压缩条目长度。
    /// </summary>
    public ReplayCatalogResult ReadChunk(
        string? id,
        string? file,
        long offset,
        int? requestedLength,
        int chunkCap,
        string? currentRoundBase = null)
    {
        if (!ReplayFiles.IsValidReplayId(id))
            return InvalidIdResult();

        if (!TryNormalizeFileKind(file, out string normalizedFile))
        {
            return ReplayCatalogResult.Fail(
                400,
                Localization.T("无效 file 参数（仅支持 zip / map / frames）", "Invalid file parameter (supported: zip / map / frames)"),
                Localization.CodeInvalidArgument);
        }

        if (offset < 0L)
        {
            return ReplayCatalogResult.Fail(
                400,
                Localization.T("offset 不能小于 0", "offset cannot be negative"),
                Localization.CodeBadRequest);
        }

        int cap = DangerLimits.ClampRecordingChunkBytes(chunkCap);
        int length = requestedLength ?? Math.Min(cap, DangerLimits.DefaultReadChunkCap);
        if (length < 0)
        {
            return ReplayCatalogResult.Fail(
                400,
                Localization.T("length 不能小于 0", "length cannot be negative"),
                Localization.CodeBadRequest);
        }

        if (length > cap)
        {
            return ReplayCatalogResult.Fail(
                413,
                Localization.DangerChunkTooLarge(cap),
                Localization.CodeDangerChunkTooLarge,
                new
                {
                    code = Localization.CodeDangerChunkTooLarge,
                    limit_bytes = cap,
                });
        }

        string safeId = id!;
        try
        {
            RoundState state = ResolveRoundState(safeId, currentRoundBase, out string zipPath);
            if (state == RoundState.Unknown)
                return NotFoundResult(safeId);
            if (state == RoundState.InProgress)
                return NotFinalizedResult(safeId);

            if (normalizedFile == KindZip)
            {
                using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                long totalBytes = fs.Length;
                if (offset > totalBytes)
                    return RangeNotSatisfiableResult(totalBytes);

                fs.Seek(offset, SeekOrigin.Begin);
                int toRead = (int)Math.Min((long)length, totalBytes - offset);
                byte[] buf = toRead == 0 ? Array.Empty<byte>() : new byte[toRead];
                int got = ReadExactUpTo(fs, buf, toRead);
                return BuildChunkOk(safeId, normalizedFile, offset, got, totalBytes, buf);
            }

            string entryName = EntryNameForKind(normalizedFile)!;
            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false))
            {
                ZipArchiveEntry? entry = archive.GetEntry(entryName);
                if (entry == null)
                    return FileMissingResult(safeId, normalizedFile);

                long totalBytes = entry.Length;
                if (offset > totalBytes)
                    return RangeNotSatisfiableResult(totalBytes);

                int toRead = (int)Math.Min((long)length, totalBytes - offset);
                byte[] buf = toRead == 0 ? Array.Empty<byte>() : new byte[toRead];
                int got = 0;
                if (toRead > 0)
                {
                    using Stream entryStream = entry.Open();
                    SkipStreamBytes(entryStream, offset);
                    got = ReadExactUpTo(entryStream, buf, toRead);
                }

                return BuildChunkOk(safeId, normalizedFile, offset, got, totalBytes, buf);
            }
        }
        catch (FileNotFoundException)
        {
            return FileMissingResult(safeId, normalizedFile);
        }
        catch (InvalidDataException ex)
        {
            return ReplayCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return ReplayCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>解析 GET/HEAD Range 流式端点目标（支持 zip / map / frames，与 read_chunk 共用状态与错误码）。</summary>
    public ReplayStreamResolution ResolveFileForStream(
        string? id,
        string? file,
        string? currentRoundBase = null)
    {
        if (!ReplayFiles.IsValidReplayId(id))
        {
            return ReplayStreamResolution.Fail(
                400,
                Localization.CodeInvalidReplayId,
                Localization.T("无效回放 ID（需匹配 replay_round_<局号>_<yyyyMMdd>_<HHmmss>）", "Invalid replay ID (must match replay_round_<round>_<yyyyMMdd>_<HHmmss>)"));
        }

        if (!TryNormalizeFileKind(file, out string normalizedFile))
        {
            return ReplayStreamResolution.Fail(
                400,
                Localization.CodeInvalidArgument,
                Localization.T("无效 file 参数（仅支持 zip / map / frames）", "Invalid file parameter (supported: zip / map / frames)"));
        }

        string safeId = id!;
        try
        {
            RoundState state = ResolveRoundState(safeId, currentRoundBase, out string zipPath);
            if (state == RoundState.Unknown)
            {
                return ReplayStreamResolution.Fail(
                    404,
                    Localization.CodeReplayNotFound,
                    Localization.F("回放不存在: {0}", "Replay not found: {0}", safeId));
            }
            if (state == RoundState.InProgress)
            {
                return ReplayStreamResolution.Fail(
                    409,
                    Localization.CodeReplayNotFinalized,
                    Localization.F("回放尚未定稿（回合进行中或仍在打包）: {0}", "Replay is not finalized yet (round in progress or still packing): {0}", safeId));
            }

            if (normalizedFile == KindZip)
            {
                FileInfo? fi = TryGetFileInfo(zipPath);
                if (fi == null)
                {
                    return ReplayStreamResolution.Fail(
                        404,
                        Localization.CodeReplayFileMissing,
                        Localization.F("回放文件不存在（{0}）: {1}", "Replay file not found ({0}): {1}", normalizedFile, safeId));
                }

                string disp = $"attachment; filename=\"{ReplayFiles.ZipFileName(safeId)}\"";
                return ReplayStreamResolution.Ok(safeId, KindZip, zipPath, null, fi.Length, ContentTypeZip, disp);
            }

            string entryName = EntryNameForKind(normalizedFile)!;
            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false))
            {
                ZipArchiveEntry? entry = archive.GetEntry(entryName);
                if (entry == null)
                {
                    return ReplayStreamResolution.Fail(
                        404,
                        Localization.CodeReplayFileMissing,
                        Localization.F("回放文件不存在（{0}）: {1}", "Replay file not found ({0}): {1}", normalizedFile, safeId));
                }

                string downloadName = normalizedFile == KindMap
                    ? ReplayFiles.MapDownloadFileName(safeId)
                    : ReplayFiles.FramesDownloadFileName(safeId);
                string disp = $"attachment; filename=\"{downloadName}\"";
                return ReplayStreamResolution.Ok(safeId, normalizedFile, zipPath, entryName, entry.Length, ContentTypeForKind(normalizedFile), disp);
            }
        }
        catch (FileNotFoundException)
        {
            return ReplayStreamResolution.Fail(
                404,
                Localization.CodeReplayFileMissing,
                Localization.F("回放文件不存在（{0}）: {1}", "Replay file not found ({0}): {1}", normalizedFile, safeId));
        }
        catch (Exception ex) when (IsIoError(ex) || ex is InvalidDataException)
        {
            return ReplayStreamResolution.Fail(500, Localization.CodeInternalError, ex.Message);
        }
    }

    /// <summary>从顺序流中跳过最多 <paramref name="bytesToSkip"/> 字节（供 zip 条目 offset / Range 复用）。</summary>
    public static long SkipStreamBytes(Stream stream, long bytesToSkip)
    {
        if (bytesToSkip <= 0L)
            return 0L;

        byte[] discard = new byte[(int)Math.Min(65536L, bytesToSkip)];
        long remaining = bytesToSkip;
        long skipped = 0L;
        while (remaining > 0L)
        {
            int want = (int)Math.Min(discard.Length, remaining);
            int n = stream.Read(discard, 0, want);
            if (n <= 0)
                break;
            skipped += n;
            remaining -= n;
        }
        return skipped;
    }

    private RoundState ResolveRoundState(string safeId, string? currentRoundBase, out string zipPath)
    {
        zipPath = "";
        if (TryResolveSafeZipPath(safeId, out string candidateZip) && File.Exists(candidateZip))
        {
            zipPath = candidateZip;
            return RoundState.Finalized;
        }

        if (!string.IsNullOrEmpty(currentRoundBase) &&
            string.Equals(safeId, currentRoundBase, StringComparison.Ordinal))
        {
            return RoundState.InProgress;
        }

        if (IsDirConfigured && Directory.Exists(_normalizedDir))
        {
            foreach (string filePath in Directory.EnumerateFiles(_normalizedDir))
            {
                string fileName = Path.GetFileName(filePath);
                if (!ReplayFiles.IsReplayFileName(fileName))
                    continue;
                if (string.Equals(ReplayFiles.RoundBaseOf(fileName), safeId, StringComparison.Ordinal))
                    return RoundState.InProgress;
            }
        }

        return RoundState.Unknown;
    }

    private JObject BuildListEntry(string id, int roundNumber, DateTimeOffset? startedAt, List<string> groupFiles)
    {
        bool zipResolved = TryResolveSafeZipPath(id, out string zipPath);
        FileInfo? zipInfo = zipResolved && File.Exists(zipPath) ? TryGetFileInfo(zipPath) : null;
        bool finalized = zipInfo != null;

        if (!finalized)
        {
            long looseBytes = 0L;
            for (int i = 0; i < groupFiles.Count; i++)
            {
                FileInfo? fi = TryGetFileInfo(groupFiles[i]);
                if (fi != null)
                    looseBytes += fi.Length;
            }

            string? inProgressStarted = startedAt.HasValue
                ? startedAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)
                : null;

            return new JObject
            {
                ["id"] = id,
                ["round_number"] = roundNumber,
                ["started_at"] = inProgressStarted != null ? (JToken)new JValue(inProgressStarted) : JValue.CreateNull(),
                ["finalized"] = false,
                ["size_bytes"] = looseBytes,
            };
        }

        ReplayMapSummary? summary = GetOrReadMapSummary(zipPath, zipInfo!);
        string? sha256 = GetOrComputeSha256(zipPath, zipInfo!);

        int effectiveRound = summary?.RoundNumber ?? roundNumber;
        string? startedAtStr = !string.IsNullOrWhiteSpace(summary?.StartedAt)
            ? summary!.StartedAt
            : (startedAt.HasValue ? startedAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : null);

        return new JObject
        {
            ["id"] = id,
            ["round_number"] = effectiveRound,
            ["started_at"] = startedAtStr != null ? (JToken)new JValue(startedAtStr) : JValue.CreateNull(),
            ["finalized"] = true,
            ["duration_ms"] = summary?.DurationMs.HasValue == true ? (JToken)new JValue(summary.DurationMs.Value) : JValue.CreateNull(),
            ["size_bytes"] = zipInfo!.Length,
            ["sha256"] = sha256 != null ? (JToken)new JValue(sha256) : JValue.CreateNull(),
            ["frame_count"] = summary?.FrameCount.HasValue == true ? (JToken)new JValue(summary.FrameCount.Value) : JValue.CreateNull(),
            ["player_count"] = summary?.PlayerCount.HasValue == true ? (JToken)new JValue(summary.PlayerCount.Value) : JValue.CreateNull(),
            ["truncated"] = summary?.Truncated ?? false,
        };
    }

    private ReplayMapSummary? GetOrReadMapSummary(string zipPath, FileInfo fi)
    {
        long length = fi.Length;
        long mtimeTicks = fi.LastWriteTimeUtc.Ticks;

        lock (_cacheLock)
        {
            if (_metaCache.TryGetValue(zipPath, out MapSummaryCacheEntry existing) &&
                existing.Length == length &&
                existing.LastWriteUtcTicks == mtimeTicks)
            {
                return existing.Summary;
            }
        }

        ReplayMapSummary? parsed;
        try
        {
            parsed = _mapSummaryReader(zipPath);
        }
        catch
        {
            parsed = null;
        }

        lock (_cacheLock)
        {
            if (_metaCache.Count >= MaxCacheEntries)
                _metaCache.Clear();
            _metaCache[zipPath] = new MapSummaryCacheEntry(length, mtimeTicks, parsed);
        }

        return parsed;
    }

    private string? GetOrComputeSha256(string fullPath, FileInfo fi)
    {
        long length = fi.Length;
        long mtimeTicks = fi.LastWriteTimeUtc.Ticks;

        lock (_cacheLock)
        {
            if (_shaCache.TryGetValue(fullPath, out ShaCacheEntry existing) &&
                existing.Length == length &&
                existing.LastWriteUtcTicks == mtimeTicks)
            {
                return existing.Sha256;
            }
        }

        string computed;
        try
        {
            computed = _sha256Computer(fullPath);
        }
        catch
        {
            return null;
        }

        lock (_cacheLock)
        {
            if (_shaCache.Count >= MaxCacheEntries)
                _shaCache.Clear();
            _shaCache[fullPath] = new ShaCacheEntry(length, mtimeTicks, computed);
        }

        return computed;
    }

    private static ReplayMapSummary? ReadMapSummaryFromZip(string zipPath)
    {
        try
        {
            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
            ZipArchiveEntry? mapEntry = archive.GetEntry(ReplayFiles.MapEntryName);
            if (mapEntry == null)
                return null;
            using var sr = new StreamReader(mapEntry.Open(), Encoding.UTF8);
            JObject mapObj = ParseJObjectRaw(sr.ReadToEnd());
            return ExtractSummary(mapObj);
        }
        catch
        {
            return null;
        }
    }

    private static ReplayMapSummary ExtractSummary(JObject mapObj)
    {
        return new ReplayMapSummary
        {
            Version = mapObj["version"]?.Value<int?>() ?? ReplayFrameBuilder.FormatVersion,
            CoordSpace = mapObj["coord_space"]?.Type == JTokenType.String
                ? (mapObj["coord_space"]!.Value<string>() ?? ReplayFrameBuilder.CoordSpace)
                : ReplayFrameBuilder.CoordSpace,
            Units = mapObj["units"]?.Type == JTokenType.String
                ? (mapObj["units"]!.Value<string>() ?? ReplayFrameBuilder.Units)
                : ReplayFrameBuilder.Units,
            TickMs = mapObj["tick_ms"]?.Value<int?>() ?? ReplayFrameBuilder.TickMs,
            KeyframeMs = mapObj["keyframe_ms"]?.Value<int?>() ?? ReplayFrameBuilder.KeyframeIntervalMs,
            RoundNumber = mapObj["round_number"]?.Value<int?>(),
            StartedAt = mapObj["started_at"]?.Type == JTokenType.String ? mapObj["started_at"]!.Value<string>() : null,
            DurationMs = mapObj["duration_ms"]?.Value<long?>(),
            FrameCount = mapObj["frame_count"]?.Value<long?>(),
            PlayerCount = mapObj["player_count"]?.Value<int?>(),
            Truncated = mapObj["truncated"]?.Type == JTokenType.Boolean && mapObj["truncated"]!.Value<bool>(),
        };
    }

    private static ReplayCatalogResult BuildChunkOk(
        string id,
        string fileKind,
        long offset,
        int got,
        long totalBytes,
        byte[] buf)
    {
        long nextOffset = offset + got;
        bool eof = nextOffset >= totalBytes;
        return ReplayCatalogResult.Ok(new
        {
            id,
            file = fileKind,
            offset,
            length = got,
            next_offset = nextOffset,
            total_bytes = totalBytes,
            eof,
            data_base64 = Convert.ToBase64String(buf, 0, got),
            content_type = ContentTypeForKind(fileKind),
        });
    }

    private static int ReadExactUpTo(Stream stream, byte[] buf, int toRead)
    {
        int got = 0;
        while (got < toRead)
        {
            int n = stream.Read(buf, got, toRead - got);
            if (n <= 0) break;
            got += n;
        }
        return got;
    }

    private static string? EntryNameForKind(string normalizedKind) => normalizedKind switch
    {
        KindMap => ReplayFiles.MapEntryName,
        KindFrames => ReplayFiles.FramesEntryName,
        _ => null,
    };

    private static ReplayCatalogResult InvalidIdResult() =>
        ReplayCatalogResult.Fail(
            400,
            Localization.T("无效回放 ID（需匹配 replay_round_<局号>_<yyyyMMdd>_<HHmmss>）", "Invalid replay ID (must match replay_round_<round>_<yyyyMMdd>_<HHmmss>)"),
            Localization.CodeInvalidReplayId,
            new { code = Localization.CodeInvalidReplayId });

    private static ReplayCatalogResult NotFoundResult(string safeId) =>
        ReplayCatalogResult.Fail(
            404,
            Localization.F("回放不存在: {0}", "Replay not found: {0}", safeId),
            Localization.CodeReplayNotFound,
            new { code = Localization.CodeReplayNotFound });

    private static ReplayCatalogResult NotFinalizedResult(string safeId) =>
        ReplayCatalogResult.Fail(
            409,
            Localization.F("回放尚未定稿（回合进行中或仍在打包）: {0}", "Replay is not finalized yet (round in progress or still packing): {0}", safeId),
            Localization.CodeReplayNotFinalized,
            new { code = Localization.CodeReplayNotFinalized });

    private static ReplayCatalogResult FileMissingResult(string safeId, string fileKind) =>
        ReplayCatalogResult.Fail(
            404,
            Localization.F("回放文件不存在（{0}）: {1}", "Replay file not found ({0}): {1}", fileKind, safeId),
            Localization.CodeReplayFileMissing,
            new { code = Localization.CodeReplayFileMissing });

    private static ReplayCatalogResult RangeNotSatisfiableResult(long totalBytes) =>
        ReplayCatalogResult.Fail(
            416,
            Localization.F("请求的字节范围超出文件大小（总计 {0} 字节）", "Requested byte range exceeds file size (total {0} bytes)", totalBytes),
            Localization.CodeRangeNotSatisfiable,
            new
            {
                code = Localization.CodeRangeNotSatisfiable,
                total_bytes = totalBytes,
            });

    private static string ComputeSha256Hex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(fs);
        var sb = new StringBuilder(hash.Length * 2);
        for (int i = 0; i < hash.Length; i++)
            sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static JObject ParseJObjectRaw(string json)
    {
        using var sr = new StringReader(json);
        using var reader = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None };
        JToken token = JToken.Load(reader);
        if (token is not JObject obj)
            throw new JsonReaderException("Expected JSON object");
        return obj;
    }

    private static FileInfo? TryGetFileInfo(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? fi : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsIoError(Exception ex) =>
        ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException;
}
