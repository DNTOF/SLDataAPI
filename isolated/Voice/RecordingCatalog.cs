// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;

namespace SLDataAPI.Voice;

/// <summary>录音只读端点操作结果（纯逻辑，仅依赖 BCL + Newtonsoft，可供单元测试直接链接）。</summary>
public sealed class RecordingCatalogResult
{
    public int Status { get; }
    public bool Success { get; }
    public string Message { get; }
    public string? Code { get; }
    public object? Data { get; }

    private RecordingCatalogResult(int status, bool success, string message, string? code, object? data)
    {
        Status = status;
        Success = success;
        Message = message;
        Code = code;
        Data = data;
    }

    public static RecordingCatalogResult Ok(object? data, string message = "ok") =>
        new RecordingCatalogResult(200, true, message, null, data);

    public static RecordingCatalogResult Fail(int status, string message, string code, object? data = null) =>
        new RecordingCatalogResult(status, false, ErrorMessageSanitizer.SanitizeForClient(message), code, data);
}

/// <summary>录音流式端点解析结果（供 HttpServer GET/HEAD Range 复用相同校验、混音计划与错误码）。</summary>
public sealed class RecordingFileResolution
{
    public bool Success { get; }
    public int ErrorStatus { get; }
    public string ErrorCode { get; }
    public string ErrorMessage { get; }
    public string Id { get; }
    public string FileKind { get; }
    public string TrackId { get; }
    public string FullPath { get; }
    public RecordingMixPlan? MixPlan { get; }
    public string ContentType { get; }
    public string ContentDisposition { get; }

    public bool IsMix => MixPlan != null;

    private RecordingFileResolution(
        bool success,
        int errorStatus,
        string errorCode,
        string errorMessage,
        string id,
        string fileKind,
        string trackId,
        string fullPath,
        RecordingMixPlan? mixPlan,
        string contentType,
        string contentDisposition)
    {
        Success = success;
        ErrorStatus = errorStatus;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        Id = id;
        FileKind = fileKind;
        TrackId = trackId;
        FullPath = fullPath;
        MixPlan = mixPlan;
        ContentType = contentType;
        ContentDisposition = contentDisposition;
    }

    public static RecordingFileResolution OkFile(
        string id,
        string fileKind,
        string fullPath,
        string contentType,
        string contentDisposition,
        string trackId = "") =>
        new RecordingFileResolution(true, 200, "", "", id, fileKind, trackId, fullPath, null, contentType, contentDisposition);

    public static RecordingFileResolution OkMix(
        string id,
        RecordingMixPlan mixPlan,
        string contentType,
        string contentDisposition) =>
        new RecordingFileResolution(true, 200, "", "", id, RecordingCatalog.KindMix, "", "", mixPlan, contentType, contentDisposition);

    public static RecordingFileResolution Fail(int status, string code, string message) =>
        new RecordingFileResolution(false, status, code, ErrorMessageSanitizer.SanitizeForClient(message), "", "", "", "", null, "", "");
}

/// <summary>
/// 语音录音只读目录、分块读取与按需服务端混音服务（纯逻辑，仅依赖 BCL + Newtonsoft，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 安全约束：
///   - 录音 ID 必须严格匹配 <c>^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$</c>，track_id 必须严格匹配 <c>^(p[0-9]{1,9}|n[0-9]{1,10})$</c>，绝不接受客户端传入任意路径；
///   - 全部文件均仅由规范化文件名模板在录音目录内拼接，并通过完整目录前缀边界校验确保不越界；
///   - 仅当 <c>&lt;id&gt;.zip</c> 存在时视为已定稿（<c>finalized: true</c>）；进行中或仅有散件的回合在 <c>list</c> 中以 <c>finalized: false</c>、<c>layout: null</c> 列出，
///     但 <c>timeline</c> / <c>read_chunk</c> / <c>stream</c> 均返回 409 <c>recording_not_finalized</c>；
///   - 旧版 2.6.3 频道分轨 zip 仍可列出与下载（<c>layout: "legacy_channels"</c>、<c>mix_available: false</c>；混音返回 409 <c>recording_mix_unavailable</c>，时间轴返回 404 <c>recording_speakers_missing</c>）；
///   - zip 的 SHA-256 按 <c>(path, length, mtime)</c> 缓存；解析后的 <c>speakers.json</c> v2 按录音 ID 键值与 <c>(length, mtime)</c> 缓存；
///   - 不受整文件上限约束（录音包可达数百 MB），仅受 <c>danger_recording_chunk_bytes</c> 单块上限约束。
/// </summary>
public sealed class RecordingCatalog
{
    public const int DefaultListLimit = 50;
    public const int MinListLimit = 1;
    public const int MaxListLimit = 200;

    public const string KindMix = "mix";
    public const string KindTrack = "track";
    public const string KindZip = "zip";
    public const string KindSpeakers = "speakers";

    public const string LayoutPlayerTracks = SpeakerTimelineBuilder.LayoutName;
    public const string LayoutLegacyChannels = "legacy_channels";

    public const string ContentTypeWav = "audio/wav";
    public const string ContentTypeZip = "application/zip";
    public const string ContentTypeJson = "application/json";

    private const int MaxShaCacheEntries = 2048;
    private const int MaxIndexCacheEntries = 512;

    private static readonly Regex RecordingIdRegex = new Regex(
        @"\Avoice_round_([0-9]{1,9})_([0-9]{8})_([0-9]{6})\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _normalizedDir;
    private readonly Func<string, string> _sha256Computer;
    private readonly Func<string, string> _speakersTextReader;
    private readonly object _cacheLock = new object();
    private readonly Dictionary<string, Sha256CacheEntry> _shaCache;
    private readonly Dictionary<string, SpeakersIndexCacheEntry> _indexCache = new Dictionary<string, SpeakersIndexCacheEntry>(StringComparer.Ordinal);

    private readonly struct Sha256CacheEntry
    {
        public readonly long Length;
        public readonly long LastWriteUtcTicks;
        public readonly string Sha256;

        public Sha256CacheEntry(long length, long lastWriteUtcTicks, string sha256)
        {
            Length = length;
            LastWriteUtcTicks = lastWriteUtcTicks;
            Sha256 = sha256;
        }
    }

    private readonly struct SpeakersIndexCacheEntry
    {
        public readonly long Length;
        public readonly long LastWriteUtcTicks;
        public readonly ParsedRecordingIndex? Index;

        public SpeakersIndexCacheEntry(long length, long lastWriteUtcTicks, ParsedRecordingIndex? index)
        {
            Length = length;
            LastWriteUtcTicks = lastWriteUtcTicks;
            Index = index;
        }
    }

    private enum RoundState
    {
        Unknown = 0,
        InProgress = 1,
        Finalized = 2,
    }

    public string RecordDir => _normalizedDir;
    public bool IsDirConfigured => !string.IsNullOrEmpty(_normalizedDir);

    public RecordingCatalog(
        string? recordDir,
        Func<string, string>? sha256Computer = null,
        Func<string, string>? speakersTextReader = null)
    {
        _normalizedDir = TryNormalizeDirectory(recordDir) ?? "";
        _sha256Computer = sha256Computer ?? ComputeSha256Hex;
        _speakersTextReader = speakersTextReader ?? (path => File.ReadAllText(path, Encoding.UTF8));
        _shaCache = new Dictionary<string, Sha256CacheEntry>(
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    /// <summary>校验录音 ID 是否严格匹配 <c>^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$</c>。</summary>
    public static bool IsValidRecordingId(string? id) =>
        !string.IsNullOrEmpty(id) && RecordingIdRegex.IsMatch(id!);

    /// <summary>解析合法录音 ID 中的局号与开始时间。</summary>
    public static bool TryParseRecordingId(string? id, out int roundNumber, out DateTimeOffset? startedAt)
    {
        roundNumber = 0;
        startedAt = null;
        if (string.IsNullOrEmpty(id))
            return false;

        Match m = RecordingIdRegex.Match(id!);
        if (!m.Success)
            return false;

        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out roundNumber))
            return false;

        string stamp = m.Groups[2].Value + "_" + m.Groups[3].Value;
        if (DateTime.TryParseExact(stamp, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            DateTime localDt = DateTime.SpecifyKind(parsed, DateTimeKind.Local);
            try { startedAt = new DateTimeOffset(localDt); }
            catch (ArgumentOutOfRangeException) { startedAt = new DateTimeOffset(parsed, TimeSpan.Zero); }
        }

        return true;
    }

    /// <summary>钳制 list 的 limit（默认 50，范围 1..200）。</summary>
    public static int ClampLimit(int? limit)
    {
        if (!limit.HasValue)
            return DefaultListLimit;
        if (limit.Value < MinListLimit)
            return MinListLimit;
        if (limit.Value > MaxListLimit)
            return MaxListLimit;
        return limit.Value;
    }

    /// <summary>
    /// 校验候选文件路径严格位于基准目录内（完整规范化前缀边界检查，不误放行同前缀兄弟目录如 VoiceRecords2）。
    /// </summary>
    public static bool IsPathInsideDirectory(string? baseDir, string? candidatePath, bool? caseInsensitive = null)
    {
        string? normalizedDir = TryNormalizeDirectory(baseDir);
        if (string.IsNullOrEmpty(normalizedDir) || string.IsNullOrWhiteSpace(candidatePath))
            return false;

        string normalizedCandidate;
        try
        {
            normalizedCandidate = Path.GetFullPath(candidatePath!.Trim());
        }
        catch
        {
            return false;
        }

        StringComparison cmp = (caseInsensitive ?? (Path.DirectorySeparatorChar == '\\'))
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(normalizedCandidate, normalizedDir, cmp))
            return false;

        char last = normalizedDir![normalizedDir.Length - 1];
        if (last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar)
            return normalizedCandidate.StartsWith(normalizedDir, cmp);

        return normalizedCandidate.Length > normalizedDir.Length &&
               (normalizedCandidate[normalizedDir.Length] == Path.DirectorySeparatorChar ||
                normalizedCandidate[normalizedDir.Length] == Path.AltDirectorySeparatorChar) &&
               normalizedCandidate.StartsWith(normalizedDir, cmp);
    }

    /// <summary>仅按合法录音 ID 与已知文件种类（zip / speakers）解析录音目录内的安全绝对路径。</summary>
    public bool TryResolveSafeFilePath(string? id, string? fileKind, out string fullPath)
    {
        fullPath = "";
        if (!IsDirConfigured || !IsValidRecordingId(id))
            return false;

        string? fileName = FileNameForKind(id!, fileKind);
        if (fileName == null)
            return false;

        return TryResolveSafeFileName(fileName, out fullPath);
    }

    /// <summary>仅按合法录音 ID 与合法 track_id 解析玩家音轨 WAV 在录音目录内的安全绝对路径。</summary>
    public bool TryResolveSafeTrackPath(string? id, string? trackId, out string fullPath)
    {
        fullPath = "";
        if (!IsDirConfigured || !IsValidRecordingId(id) || !RecordingFiles.IsValidTrackId(trackId))
            return false;

        string fileName = RecordingFiles.TrackFileName(id!, trackId!);
        return TryResolveSafeFileName(fileName, out fullPath);
    }

    /// <summary>规范化文件种类名称（read_chunk 支持 mix / track / zip / speakers；stream 支持 mix / track / zip）。</summary>
    public static bool TryNormalizeFileKind(string? rawFile, bool allowSpeakers, out string normalizedKind)
    {
        normalizedKind = "";
        if (string.IsNullOrWhiteSpace(rawFile))
            return false;

        string k = rawFile!.Trim().ToLowerInvariant();
        if (k == KindMix || k == KindTrack || k == KindZip || (allowSpeakers && k == KindSpeakers))
        {
            normalizedKind = k;
            return true;
        }
        return false;
    }

    public static string ContentTypeForKind(string normalizedKind) => normalizedKind switch
    {
        KindMix => ContentTypeWav,
        KindTrack => ContentTypeWav,
        KindZip => ContentTypeZip,
        KindSpeakers => ContentTypeJson,
        _ => "application/octet-stream",
    };

    /// <summary>为已解析的混音计划打开惰性音轨文件会话（仅解析选中轨道的受限安全路径，按需打开与 seek）。</summary>
    public RecordingMixSession OpenMixSession(string recordingId, RecordingMixPlan plan)
    {
        if (plan == null)
            throw new ArgumentNullException(nameof(plan));

        var safePaths = new Dictionary<string, string>(plan.SelectedTrackIds.Count, StringComparer.Ordinal);
        for (int i = 0; i < plan.SelectedTrackIds.Count; i++)
        {
            string tid = plan.SelectedTrackIds[i];
            if (TryResolveSafeTrackPath(recordingId, tid, out string p))
                safePaths[tid] = p;
        }

        var source = new FileTrackSampleSource(safePaths, plan.Index.DataOffset);
        return new RecordingMixSession(plan, source);
    }

    /// <summary>列举录音目录中的录音回合（最新在前；含正在进行回合与旧版 2.6.3 频道归档 zip）。</summary>
    public RecordingCatalogResult List(int? limit, bool recordingEnabled, string? currentRoundBase = null)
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
                    if (!RecordingFiles.IsRecordingFileName(fileName))
                        continue;

                    string roundBase = RecordingFiles.RoundBaseOf(fileName);
                    if (!IsValidRecordingId(roundBase))
                        continue;

                    if (!groups.TryGetValue(roundBase, out List<string>? list))
                    {
                        list = new List<string>();
                        groups[roundBase] = list;
                    }
                    list.Add(filePath);
                }
            }

            if (!string.IsNullOrEmpty(currentRoundBase) && IsValidRecordingId(currentRoundBase))
            {
                if (!groups.ContainsKey(currentRoundBase!))
                    groups[currentRoundBase!] = new List<string>();
            }

            var ordered = groups
                .Select(kv =>
                {
                    TryParseRecordingId(kv.Key, out int rn, out DateTimeOffset? started);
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

            var recordingsArr = new JArray();
            foreach (var item in ordered)
            {
                recordingsArr.Add(BuildRecordingListEntry(item.Id, item.RoundNumber, item.StartedAt, item.Files));
            }

            var data = new JObject
            {
                ["dir_configured"] = IsDirConfigured,
                ["recording_enabled"] = recordingEnabled,
                ["count"] = recordingsArr.Count,
                ["recordings"] = recordingsArr,
            };
            return RecordingCatalogResult.Ok(data);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return RecordingCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>
    /// 返回指定已定稿回合的 <c>&lt;id&gt;.speakers.json</c> 对象。
    /// 若提供 <paramref name="include"/> 或 <paramref name="exclude"/>，按选中音轨过滤 <c>segments</c> 并附加 <c>unknown_ids</c>。
    /// </summary>
    public RecordingCatalogResult GetTimeline(
        string? id,
        IEnumerable<string>? include = null,
        IEnumerable<string>? exclude = null,
        string? currentRoundBase = null)
    {
        if (!IsValidRecordingId(id))
            return InvalidIdResult();

        string safeId = id!;
        try
        {
            RoundState state = ResolveRoundState(safeId, currentRoundBase);
            if (state == RoundState.Unknown)
                return NotFoundResult(safeId);
            if (state == RoundState.InProgress)
                return NotFinalizedResult(safeId);

            if (!TryResolveSafeFilePath(safeId, KindSpeakers, out string speakersPath) || !File.Exists(speakersPath))
            {
                return RecordingCatalogResult.Fail(
                    404,
                    Localization.F("该录音不存在说话人时间轴 sidecar（speakers.json 缺失）: {0}", "Speaker timeline sidecar (speakers.json) not found for recording: {0}", safeId),
                    Localization.CodeRecordingSpeakersMissing,
                    new { code = Localization.CodeRecordingSpeakersMissing });
            }

            string rawJson = _speakersTextReader(speakersPath);
            JObject speakersObj;
            try
            {
                speakersObj = ParseJObjectRaw(rawJson);
            }
            catch (Exception ex)
            {
                return RecordingCatalogResult.Fail(
                    500,
                    Localization.F("说话人时间轴文件解析失败: {0}", "Failed to parse speaker timeline file: {0}", ex.Message),
                    Localization.CodeInternalError);
            }

            if (include != null || exclude != null)
            {
                if (ParsedRecordingIndex.TryParse(speakersObj, out ParsedRecordingIndex? parsedIndex) && parsedIndex != null)
                {
                    TrackSelectionResult sel = RecordingMixer.SelectTracks(parsedIndex, include, exclude);
                    var selectedSet = new HashSet<string>(sel.SelectedTrackIds, StringComparer.Ordinal);
                    if (speakersObj["segments"] is JArray segsArr)
                    {
                        var filtered = new JArray();
                        for (int i = 0; i < segsArr.Count; i++)
                        {
                            if (segsArr[i] is JObject seg)
                            {
                                string tid = seg["track_id"]?.Type == JTokenType.String ? seg["track_id"]!.Value<string>() ?? "" : "";
                                if (selectedSet.Contains(tid))
                                    filtered.Add(seg);
                            }
                        }
                        speakersObj["segments"] = filtered;
                    }
                    speakersObj["unknown_ids"] = new JArray(sel.UnknownIds);
                }
                else
                {
                    var unknowns = new List<string>();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string s in (include ?? Array.Empty<string>()).Concat(exclude ?? Array.Empty<string>()))
                    {
                        string t = (s ?? "").Trim();
                        if (t.Length > 0 && seen.Add(t))
                            unknowns.Add(t);
                    }
                    speakersObj["unknown_ids"] = new JArray(unknowns);
                }
            }

            return RecordingCatalogResult.Ok(speakersObj);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return RecordingCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>分块读取已定稿录音的 mix / track / zip / speakers（不受整文件上限约束；mix 按需窗口混音绝不整轨落内存）。</summary>
    public RecordingCatalogResult ReadChunk(
        string? id,
        string? file,
        long offset,
        int? requestedLength,
        int recordingChunkCap,
        string? trackId = null,
        IEnumerable<string>? include = null,
        IEnumerable<string>? exclude = null,
        string? currentRoundBase = null)
    {
        if (!IsValidRecordingId(id))
            return InvalidIdResult();

        if (!TryNormalizeFileKind(file, allowSpeakers: true, out string normalizedFile))
        {
            return RecordingCatalogResult.Fail(
                400,
                Localization.T("无效 file 参数（仅支持 mix / track / zip / speakers）", "Invalid file parameter (supported: mix / track / zip / speakers)"),
                Localization.CodeInvalidArgument);
        }

        if (normalizedFile == KindTrack && !RecordingFiles.IsValidTrackId(trackId))
        {
            return RecordingCatalogResult.Fail(
                400,
                Localization.T("缺少或无效的 track_id 参数（需匹配 p<PlayerId> 或 n<netId>）", "Missing or invalid track_id parameter (must match p<PlayerId> or n<netId>)"),
                Localization.CodeInvalidArgument);
        }

        if (offset < 0)
        {
            return RecordingCatalogResult.Fail(
                400,
                Localization.T("offset 不能小于 0", "offset cannot be negative"),
                Localization.CodeBadRequest);
        }

        int cap = DangerLimits.ClampRecordingChunkBytes(recordingChunkCap);
        int length = requestedLength ?? Math.Min(cap, DangerLimits.DefaultReadChunkCap);
        if (length < 0)
        {
            return RecordingCatalogResult.Fail(
                400,
                Localization.T("length 不能小于 0", "length cannot be negative"),
                Localization.CodeBadRequest);
        }

        if (length > cap)
        {
            return RecordingCatalogResult.Fail(
                413,
                Localization.DangerChunkTooLarge(cap),
                Localization.CodeDangerChunkTooLarge,
                new
                {
                    code = Localization.CodeDangerChunkTooLarge,
                    limit_bytes = cap,
                });
        }

        RecordingFileResolution resolved = ResolveTargetInternal(id!, normalizedFile, trackId, include, exclude, currentRoundBase);
        if (!resolved.Success)
        {
            return RecordingCatalogResult.Fail(
                resolved.ErrorStatus,
                resolved.ErrorMessage,
                resolved.ErrorCode,
                new { code = resolved.ErrorCode });
        }

        try
        {
            if (resolved.IsMix)
            {
                RecordingMixPlan plan = resolved.MixPlan!;
                long totalBytes = plan.TotalBytes;
                if (offset > totalBytes)
                    return RangeNotSatisfiableResult(totalBytes);

                int toRead = (int)Math.Min((long)length, totalBytes - offset);
                byte[] buf = toRead == 0 ? Array.Empty<byte>() : new byte[toRead];
                int got = 0;
                if (toRead > 0)
                {
                    using var session = OpenMixSession(resolved.Id, plan);
                    got = session.ReadBytes(offset, buf, 0, toRead);
                }

                long nextOffset = offset + got;
                bool eof = nextOffset >= totalBytes;
                return RecordingCatalogResult.Ok(new
                {
                    id = resolved.Id,
                    file = resolved.FileKind,
                    offset,
                    length = got,
                    next_offset = nextOffset,
                    total_bytes = totalBytes,
                    eof,
                    data_base64 = Convert.ToBase64String(buf, 0, got),
                    content_type = resolved.ContentType,
                    unknown_ids = plan.UnknownIds,
                });
            }

            using (var fs = new FileStream(resolved.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long totalBytes = fs.Length;
                if (offset > totalBytes)
                    return RangeNotSatisfiableResult(totalBytes);

                fs.Seek(offset, SeekOrigin.Begin);
                int toRead = (int)Math.Min((long)length, totalBytes - offset);
                byte[] buf = toRead == 0 ? Array.Empty<byte>() : new byte[toRead];
                int got = 0;
                while (got < toRead)
                {
                    int n = fs.Read(buf, got, toRead - got);
                    if (n <= 0) break;
                    got += n;
                }

                long nextOffset = offset + got;
                bool eof = nextOffset >= totalBytes;
                if (resolved.FileKind == KindTrack)
                {
                    return RecordingCatalogResult.Ok(new
                    {
                        id = resolved.Id,
                        file = resolved.FileKind,
                        track_id = resolved.TrackId,
                        offset,
                        length = got,
                        next_offset = nextOffset,
                        total_bytes = totalBytes,
                        eof,
                        data_base64 = Convert.ToBase64String(buf, 0, got),
                        content_type = resolved.ContentType,
                    });
                }

                return RecordingCatalogResult.Ok(new
                {
                    id = resolved.Id,
                    file = resolved.FileKind,
                    offset,
                    length = got,
                    next_offset = nextOffset,
                    total_bytes = totalBytes,
                    eof,
                    data_base64 = Convert.ToBase64String(buf, 0, got),
                    content_type = resolved.ContentType,
                });
            }
        }
        catch (FileNotFoundException)
        {
            if (resolved.FileKind == KindTrack)
                return TrackNotFoundResult(resolved.Id, resolved.TrackId);
            return FileMissingResult(resolved.Id, resolved.FileKind);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return RecordingCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>解析 GET/HEAD Range 流式端点目标（仅支持 mix / track / zip，与 read_chunk 共用状态与错误码）。</summary>
    public RecordingFileResolution ResolveFileForStream(
        string? id,
        string? file,
        string? trackId = null,
        IEnumerable<string>? include = null,
        IEnumerable<string>? exclude = null,
        string? currentRoundBase = null)
    {
        if (!IsValidRecordingId(id))
        {
            return RecordingFileResolution.Fail(
                400,
                Localization.CodeInvalidRecordingId,
                Localization.T("无效录音 ID（需匹配 voice_round_<局号>_<yyyyMMdd>_<HHmmss>）", "Invalid recording ID (must match voice_round_<round>_<yyyyMMdd>_<HHmmss>)"));
        }

        if (!TryNormalizeFileKind(file, allowSpeakers: false, out string normalizedFile))
        {
            return RecordingFileResolution.Fail(
                400,
                Localization.CodeInvalidArgument,
                Localization.T("无效 file 参数（流式端点仅支持 mix / track / zip）", "Invalid file parameter (stream endpoint supports mix / track / zip only)"));
        }

        if (normalizedFile == KindTrack && !RecordingFiles.IsValidTrackId(trackId))
        {
            return RecordingFileResolution.Fail(
                400,
                Localization.CodeInvalidArgument,
                Localization.T("缺少或无效的 track_id 参数（需匹配 p<PlayerId> 或 n<netId>）", "Missing or invalid track_id parameter (must match p<PlayerId> or n<netId>)"));
        }

        return ResolveTargetInternal(id!, normalizedFile, trackId, include, exclude, currentRoundBase);
    }

    private RecordingFileResolution ResolveTargetInternal(
        string safeId,
        string normalizedFile,
        string? trackId,
        IEnumerable<string>? include,
        IEnumerable<string>? exclude,
        string? currentRoundBase)
    {
        try
        {
            RoundState state = ResolveRoundState(safeId, currentRoundBase);
            if (state == RoundState.Unknown)
            {
                return RecordingFileResolution.Fail(
                    404,
                    Localization.CodeRecordingNotFound,
                    Localization.F("录音不存在: {0}", "Recording not found: {0}", safeId));
            }
            if (state == RoundState.InProgress)
            {
                return RecordingFileResolution.Fail(
                    409,
                    Localization.CodeRecordingNotFinalized,
                    Localization.F("录音尚未定稿（回合进行中或仍在打包）: {0}", "Recording is not finalized yet (round in progress or still packing): {0}", safeId));
            }

            if (normalizedFile == KindMix)
            {
                ParsedRecordingIndex? index = TryGetCachedSpeakersIndex(safeId);
                if (index == null)
                {
                    return RecordingFileResolution.Fail(
                        409,
                        Localization.CodeRecordingMixUnavailable,
                        Localization.F("该录音不支持服务端混音（旧版布局或缺少 speakers.json）: {0}", "Server-side mix is not available for this recording (legacy layout or missing speakers.json): {0}", safeId));
                }

                RecordingMixPlan plan = RecordingMixer.BuildPlan(index, include, exclude);
                string mixDisp = $"attachment; filename=\"{RecordingFiles.MixDownloadFileName(safeId)}\"";
                return RecordingFileResolution.OkMix(safeId, plan, ContentTypeWav, mixDisp);
            }

            if (normalizedFile == KindTrack)
            {
                string safeTrackId = trackId!;
                if (!TryResolveSafeTrackPath(safeId, safeTrackId, out string trackPath) || !File.Exists(trackPath))
                {
                    return RecordingFileResolution.Fail(
                        404,
                        Localization.CodeRecordingTrackNotFound,
                        Localization.F("找不到指定音轨（{0}）: {1}", "Recording track not found ({0}): {1}", safeTrackId, safeId));
                }

                string trackDisp = $"attachment; filename=\"{RecordingFiles.TrackFileName(safeId, safeTrackId)}\"";
                return RecordingFileResolution.OkFile(safeId, KindTrack, trackPath, ContentTypeWav, trackDisp, safeTrackId);
            }

            if (!TryResolveSafeFilePath(safeId, normalizedFile, out string targetPath) || !File.Exists(targetPath))
            {
                return RecordingFileResolution.Fail(
                    404,
                    Localization.CodeRecordingFileMissing,
                    Localization.F("录音文件不存在（{0}）: {1}", "Recording file not found ({0}): {1}", normalizedFile, safeId));
            }

            string contentType = ContentTypeForKind(normalizedFile);
            string disposition = normalizedFile == KindZip
                ? $"attachment; filename=\"{RecordingFiles.ZipFileName(safeId)}\""
                : $"attachment; filename=\"{RecordingFiles.SpeakersFileName(safeId)}\"";

            return RecordingFileResolution.OkFile(safeId, normalizedFile, targetPath, contentType, disposition);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return RecordingFileResolution.Fail(500, Localization.CodeInternalError, ex.Message);
        }
    }

    private RoundState ResolveRoundState(string safeId, string? currentRoundBase)
    {
        if (TryResolveSafeFilePath(safeId, KindZip, out string zipPath) && File.Exists(zipPath))
            return RoundState.Finalized;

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
                if (!RecordingFiles.IsRecordingFileName(fileName))
                    continue;
                if (string.Equals(RecordingFiles.RoundBaseOf(fileName), safeId, StringComparison.Ordinal))
                    return RoundState.InProgress;
            }
        }

        return RoundState.Unknown;
    }

    private JObject BuildRecordingListEntry(string id, int roundNumber, DateTimeOffset? startedAt, List<string> groupFiles)
    {
        bool zipResolved = TryResolveSafeFilePath(id, KindZip, out string zipPath);
        FileInfo? zipInfo = zipResolved && File.Exists(zipPath) ? TryGetFileInfo(zipPath) : null;
        bool finalized = zipInfo != null;

        bool speakersAvailable = false;
        FileInfo? speakersInfo = null;
        ParsedRecordingIndex? parsedIndex = null;
        if (finalized && TryResolveSafeFilePath(id, KindSpeakers, out string speakersPath) && File.Exists(speakersPath))
        {
            speakersInfo = TryGetFileInfo(speakersPath);
            if (speakersInfo != null)
            {
                speakersAvailable = true;
                parsedIndex = TryGetCachedSpeakersIndex(id, speakersPath, speakersInfo);
            }
        }

        long looseTrackBytes = 0L;
        bool hasLoosePlayerTracks = false;
        if (finalized)
        {
            for (int i = 0; i < groupFiles.Count; i++)
            {
                if (RecordingFiles.TryParsePlayerTrackFileName(groupFiles[i], out string rb, out _) &&
                    string.Equals(rb, id, StringComparison.Ordinal))
                {
                    hasLoosePlayerTracks = true;
                    FileInfo? fi = TryGetFileInfo(groupFiles[i]);
                    if (fi != null)
                        looseTrackBytes += fi.Length;
                }
            }
        }

        string? layout;
        if (!finalized)
            layout = null;
        else if (parsedIndex != null || hasLoosePlayerTracks)
            layout = LayoutPlayerTracks;
        else
            layout = LayoutLegacyChannels;

        bool mixAvailable = finalized &&
                            string.Equals(layout, LayoutPlayerTracks, StringComparison.Ordinal) &&
                            speakersAvailable &&
                            parsedIndex != null;

        long sizeBytes = 0L;
        string? sha256 = null;
        if (finalized)
        {
            sizeBytes = zipInfo!.Length + looseTrackBytes + (speakersInfo?.Length ?? 0L);
            sha256 = GetOrComputeSha256(zipPath, zipInfo);
        }
        else
        {
            for (int i = 0; i < groupFiles.Count; i++)
            {
                FileInfo? fi = TryGetFileInfo(groupFiles[i]);
                if (fi != null)
                    sizeBytes += fi.Length;
            }
        }

        long? durationMs = finalized && parsedIndex != null ? (long?)parsedIndex.DurationMs : null;

        var participantsArr = new JArray();
        var tracksArr = new JArray();
        if (finalized && parsedIndex != null)
        {
            for (int i = 0; i < parsedIndex.Participants.Count; i++)
            {
                IndexedParticipant p = parsedIndex.Participants[i];
                participantsArr.Add(new JObject
                {
                    ["player_id"] = p.PlayerId,
                    ["userid"] = p.UserId,
                    ["nickname"] = p.Nickname,
                    ["track_id"] = p.TrackId,
                    ["segments"] = p.Segments,
                    ["speaking_ms"] = p.SpeakingMs,
                });
            }

            for (int i = 0; i < parsedIndex.Tracks.Count; i++)
            {
                IndexedTrack t = parsedIndex.Tracks[i];
                tracksArr.Add(new JObject
                {
                    ["track_id"] = t.TrackId,
                    ["player_id"] = t.PlayerId,
                    ["nickname"] = t.Nickname,
                    ["samples"] = t.Samples,
                    ["duration_ms"] = t.DurationMs,
                    ["size_bytes"] = t.SizeBytes,
                    ["sha256"] = t.Sha256,
                });
            }
        }

        var filesObj = new JObject
        {
            ["zip"] = finalized
                ? (JToken)new JObject
                {
                    ["file"] = RecordingFiles.ZipFileName(id),
                    ["size_bytes"] = zipInfo!.Length,
                }
                : JValue.CreateNull(),
            ["speakers"] = finalized && speakersAvailable && speakersInfo != null
                ? (JToken)new JObject
                {
                    ["file"] = RecordingFiles.SpeakersFileName(id),
                    ["size_bytes"] = speakersInfo.Length,
                }
                : JValue.CreateNull(),
        };

        string? startedAtStr = null;
        if (finalized && parsedIndex != null && !string.IsNullOrWhiteSpace(parsedIndex.StartedAt))
            startedAtStr = parsedIndex.StartedAt;
        else if (startedAt.HasValue)
            startedAtStr = startedAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        return new JObject
        {
            ["id"] = id,
            ["round_number"] = roundNumber,
            ["started_at"] = startedAtStr != null ? (JToken)new JValue(startedAtStr) : JValue.CreateNull(),
            ["finalized"] = finalized,
            ["layout"] = layout != null ? (JToken)new JValue(layout) : JValue.CreateNull(),
            ["duration_ms"] = durationMs.HasValue ? (JToken)new JValue(durationMs.Value) : JValue.CreateNull(),
            ["size_bytes"] = sizeBytes,
            ["sha256"] = sha256 != null ? (JToken)new JValue(sha256) : JValue.CreateNull(),
            ["mix_available"] = mixAvailable,
            ["speakers_available"] = speakersAvailable,
            ["participants"] = participantsArr,
            ["tracks"] = tracksArr,
            ["files"] = filesObj,
        };
    }

    private ParsedRecordingIndex? TryGetCachedSpeakersIndex(string safeId)
    {
        if (!TryResolveSafeFilePath(safeId, KindSpeakers, out string speakersPath) || !File.Exists(speakersPath))
            return null;
        FileInfo? fi = TryGetFileInfo(speakersPath);
        if (fi == null)
            return null;
        return TryGetCachedSpeakersIndex(safeId, speakersPath, fi);
    }

    private ParsedRecordingIndex? TryGetCachedSpeakersIndex(string safeId, string speakersPath, FileInfo fi)
    {
        long length = fi.Length;
        long mtimeTicks = fi.LastWriteTimeUtc.Ticks;

        lock (_cacheLock)
        {
            if (_indexCache.TryGetValue(safeId, out SpeakersIndexCacheEntry existing) &&
                existing.Length == length &&
                existing.LastWriteUtcTicks == mtimeTicks)
            {
                return existing.Index;
            }
        }

        ParsedRecordingIndex? parsed = null;
        try
        {
            string raw = _speakersTextReader(speakersPath);
            ParsedRecordingIndex.TryParseJson(raw, out parsed);
        }
        catch
        {
            parsed = null;
        }

        lock (_cacheLock)
        {
            if (_indexCache.Count >= MaxIndexCacheEntries)
                _indexCache.Clear();
            _indexCache[safeId] = new SpeakersIndexCacheEntry(length, mtimeTicks, parsed);
        }

        return parsed;
    }

    private string? GetOrComputeSha256(string fullPath, FileInfo fi)
    {
        long length = fi.Length;
        long mtimeTicks = fi.LastWriteTimeUtc.Ticks;

        lock (_cacheLock)
        {
            if (_shaCache.TryGetValue(fullPath, out Sha256CacheEntry existing) &&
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
            if (_shaCache.Count >= MaxShaCacheEntries)
                _shaCache.Clear();
            _shaCache[fullPath] = new Sha256CacheEntry(length, mtimeTicks, computed);
        }

        return computed;
    }

    private bool TryResolveSafeFileName(string fileName, out string fullPath)
    {
        fullPath = "";
        try
        {
            string candidate = Path.GetFullPath(Path.Combine(_normalizedDir, fileName));
            if (!IsPathInsideDirectory(_normalizedDir, candidate))
                return false;
            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? FileNameForKind(string safeId, string? kind)
    {
        if (string.IsNullOrEmpty(kind))
            return null;

        switch (kind!.Trim().ToLowerInvariant())
        {
            case KindZip: return RecordingFiles.ZipFileName(safeId);
            case KindSpeakers: return RecordingFiles.SpeakersFileName(safeId);
            default: return null;
        }
    }

    private static RecordingCatalogResult InvalidIdResult() =>
        RecordingCatalogResult.Fail(
            400,
            Localization.T("无效录音 ID（需匹配 voice_round_<局号>_<yyyyMMdd>_<HHmmss>）", "Invalid recording ID (must match voice_round_<round>_<yyyyMMdd>_<HHmmss>)"),
            Localization.CodeInvalidRecordingId,
            new { code = Localization.CodeInvalidRecordingId });

    private static RecordingCatalogResult NotFoundResult(string safeId) =>
        RecordingCatalogResult.Fail(
            404,
            Localization.F("录音不存在: {0}", "Recording not found: {0}", safeId),
            Localization.CodeRecordingNotFound,
            new { code = Localization.CodeRecordingNotFound });

    private static RecordingCatalogResult NotFinalizedResult(string safeId) =>
        RecordingCatalogResult.Fail(
            409,
            Localization.F("录音尚未定稿（回合进行中或仍在打包）: {0}", "Recording is not finalized yet (round in progress or still packing): {0}", safeId),
            Localization.CodeRecordingNotFinalized,
            new { code = Localization.CodeRecordingNotFinalized });

    private static RecordingCatalogResult TrackNotFoundResult(string safeId, string trackId) =>
        RecordingCatalogResult.Fail(
            404,
            Localization.F("找不到指定音轨（{0}）: {1}", "Recording track not found ({0}): {1}", trackId, safeId),
            Localization.CodeRecordingTrackNotFound,
            new { code = Localization.CodeRecordingTrackNotFound });

    private static RecordingCatalogResult FileMissingResult(string safeId, string fileKind) =>
        RecordingCatalogResult.Fail(
            404,
            Localization.F("录音文件不存在（{0}）: {1}", "Recording file not found ({0}): {1}", fileKind, safeId),
            Localization.CodeRecordingFileMissing,
            new { code = Localization.CodeRecordingFileMissing });

    private static RecordingCatalogResult RangeNotSatisfiableResult(long totalBytes) =>
        RecordingCatalogResult.Fail(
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

    private static string? TryNormalizeDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        try
        {
            string full = Path.GetFullPath(dir!.Trim());
            string? root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.Ordinal))
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsIoError(Exception ex) =>
        ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException;
}
