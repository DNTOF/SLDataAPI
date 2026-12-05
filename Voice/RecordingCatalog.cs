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
        new RecordingCatalogResult(status, false, message, code, data);
}

/// <summary>录音流式端点解析结果（供 HttpServer GET/HEAD Range 复用相同校验与错误码）。</summary>
public sealed class RecordingFileResolution
{
    public bool Success { get; }
    public int ErrorStatus { get; }
    public string ErrorCode { get; }
    public string ErrorMessage { get; }
    public string Id { get; }
    public string FileKind { get; }
    public string FullPath { get; }
    public string ContentType { get; }
    public string ContentDisposition { get; }

    private RecordingFileResolution(
        bool success,
        int errorStatus,
        string errorCode,
        string errorMessage,
        string id,
        string fileKind,
        string fullPath,
        string contentType,
        string contentDisposition)
    {
        Success = success;
        ErrorStatus = errorStatus;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        Id = id;
        FileKind = fileKind;
        FullPath = fullPath;
        ContentType = contentType;
        ContentDisposition = contentDisposition;
    }

    public static RecordingFileResolution Ok(
        string id,
        string fileKind,
        string fullPath,
        string contentType,
        string contentDisposition) =>
        new RecordingFileResolution(true, 200, "", "", id, fileKind, fullPath, contentType, contentDisposition);

    public static RecordingFileResolution Fail(int status, string code, string message) =>
        new RecordingFileResolution(false, status, code, message, "", "", "", "", "");
}

/// <summary>
/// 语音录音只读目录与分块读取服务（纯逻辑，仅依赖 BCL + Newtonsoft，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 安全约束：
///   - 录音 ID 必须严格匹配 <c>^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$</c>，不接受客户端传入任意路径；
///   - 全部文件均仅由 <c>Path.Combine(recordDir, RecordingFiles.XxxFileName(id))</c> 解析，并通过规范化前缀检查确保不越出录音目录；
///   - 仅当 <c>&lt;id&gt;.zip</c> 存在时视为已定稿（<c>finalized: true</c>）；进行中或仅有散件的回合可被列出（<c>finalized: false</c>），
///     但 <c>timeline</c> / <c>read_chunk</c> / <c>stream</c> 均返回 409 <c>recording_not_finalized</c>；
///   - zip 的 SHA-256 在内存中按 <c>(path, length, mtime)</c> 缓存，避免重复全文件哈希；
///   - 不受整文件上限约束（录音包可达数百 MB），仅受 <c>danger_recording_chunk_bytes</c> 单块上限约束。
/// </summary>
public sealed class RecordingCatalog
{
    public const int DefaultListLimit = 50;
    public const int MinListLimit = 1;
    public const int MaxListLimit = 200;

    public const string KindZip = "zip";
    public const string KindPreview = "preview";
    public const string KindSpeakers = "speakers";

    public const string ContentTypeWav = "audio/wav";
    public const string ContentTypeZip = "application/zip";
    public const string ContentTypeJson = "application/json";

    private const int MaxShaCacheEntries = 2048;

    private static readonly Regex RecordingIdRegex = new Regex(
        @"\Avoice_round_([0-9]{1,9})_([0-9]{8})_([0-9]{6})\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _normalizedDir;
    private readonly Func<string, string> _sha256Computer;
    private readonly object _cacheLock = new object();
    private readonly Dictionary<string, Sha256CacheEntry> _shaCache;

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

    private enum RoundState
    {
        Unknown = 0,
        InProgress = 1,
        Finalized = 2,
    }

    public string RecordDir => _normalizedDir;
    public bool IsDirConfigured => !string.IsNullOrEmpty(_normalizedDir);

    public RecordingCatalog(string? recordDir, Func<string, string>? sha256Computer = null)
    {
        _normalizedDir = TryNormalizeDirectory(recordDir) ?? "";
        _sha256Computer = sha256Computer ?? ComputeSha256Hex;
        _shaCache = new Dictionary<string, Sha256CacheEntry>(
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    /// <summary>校验录音 ID 是否严格匹配 <c>^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$</c>。</summary>
    public static bool IsValidRecordingId(string? id) =>
        !string.IsNullOrEmpty(id) && RecordingIdRegex.IsMatch(id!);

    /// <summary>解析合法录音 ID 中的局号与本地带偏移开始时间（ISO-8601）。</summary>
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

    /// <summary>
    /// 仅按合法录音 ID 与已知文件种类解析录音目录内的安全绝对路径，并进行目录前缀 containment 校验。
    /// </summary>
    public bool TryResolveSafeFilePath(string? id, string? fileKind, out string fullPath)
    {
        fullPath = "";
        if (!IsDirConfigured || !IsValidRecordingId(id))
            return false;

        string? fileName = FileNameForKind(id!, fileKind);
        if (fileName == null)
            return false;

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

    /// <summary>规范化文件种类名称（read_chunk 支持 preview / zip / speakers；stream 仅支持 preview / zip）。</summary>
    public static bool TryNormalizeFileKind(string? rawFile, bool allowSpeakers, out string normalizedKind)
    {
        normalizedKind = "";
        if (string.IsNullOrWhiteSpace(rawFile))
            return false;

        string k = rawFile!.Trim().ToLowerInvariant();
        if (k == KindPreview || k == KindZip || (allowSpeakers && k == KindSpeakers))
        {
            normalizedKind = k;
            return true;
        }
        return false;
    }

    public static string ContentTypeForKind(string normalizedKind) => normalizedKind switch
    {
        KindPreview => ContentTypeWav,
        KindZip => ContentTypeZip,
        KindSpeakers => ContentTypeJson,
        _ => "application/octet-stream",
    };

    /// <summary>列举录音目录中的录音回合（最新在前；含正在进行或仅有散件的未定稿回合）。</summary>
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

    /// <summary>原样返回指定已定稿回合的 <c>&lt;id&gt;.speakers.json</c> 对象。</summary>
    public RecordingCatalogResult GetTimeline(string? id, string? currentRoundBase = null)
    {
        if (!IsValidRecordingId(id))
            return InvalidIdResult();

        string safeId = id!;
        try
        {
            RoundState state = ResolveRoundState(safeId, currentRoundBase);
            if (state == RoundState.Unknown)
            {
                return RecordingCatalogResult.Fail(
                    404,
                    Localization.F("录音不存在: {0}", "Recording not found: {0}", safeId),
                    Localization.CodeRecordingNotFound,
                    new { code = Localization.CodeRecordingNotFound });
            }
            if (state == RoundState.InProgress)
            {
                return RecordingCatalogResult.Fail(
                    409,
                    Localization.F("录音尚未定稿（回合进行中或仍在打包）: {0}", "Recording is not finalized yet (round in progress or still packing): {0}", safeId),
                    Localization.CodeRecordingNotFinalized,
                    new { code = Localization.CodeRecordingNotFinalized });
            }

            if (!TryResolveSafeFilePath(safeId, KindSpeakers, out string speakersPath) || !File.Exists(speakersPath))
            {
                return RecordingCatalogResult.Fail(
                    404,
                    Localization.F("该录音不存在说话人时间轴 sidecar（speakers.json 缺失）: {0}", "Speaker timeline sidecar (speakers.json) not found for recording: {0}", safeId),
                    Localization.CodeRecordingSpeakersMissing,
                    new { code = Localization.CodeRecordingSpeakersMissing });
            }

            string rawJson = File.ReadAllText(speakersPath, Encoding.UTF8);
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

            return RecordingCatalogResult.Ok(speakersObj);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return RecordingCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>分块读取已定稿录音的 preview / zip / speakers 文件（不受整文件上限约束）。</summary>
    public RecordingCatalogResult ReadChunk(
        string? id,
        string? file,
        long offset,
        int? requestedLength,
        int recordingChunkCap,
        string? currentRoundBase = null)
    {
        if (!IsValidRecordingId(id))
            return InvalidIdResult();

        if (!TryNormalizeFileKind(file, allowSpeakers: true, out string normalizedFile))
        {
            return RecordingCatalogResult.Fail(
                400,
                Localization.T("无效 file 参数（仅支持 preview / zip / speakers）", "Invalid file parameter (supported: preview / zip / speakers)"),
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

        RecordingFileResolution resolved = ResolveFileInternal(id!, normalizedFile, currentRoundBase);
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
            using (var fs = new FileStream(resolved.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long totalBytes = fs.Length;
                if (offset > totalBytes)
                {
                    return RecordingCatalogResult.Fail(
                        416,
                        Localization.F("请求的字节范围超出文件大小（总计 {0} 字节）", "Requested byte range exceeds file size (total {0} bytes)", totalBytes),
                        Localization.CodeRangeNotSatisfiable,
                        new
                        {
                            code = Localization.CodeRangeNotSatisfiable,
                            total_bytes = totalBytes,
                        });
                }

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
        catch (Exception ex) when (IsIoError(ex))
        {
            return RecordingCatalogResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>解析 GET/HEAD Range 流式端点对应的本地文件（仅支持 preview / zip，与 read_chunk 共用状态与错误码）。</summary>
    public RecordingFileResolution ResolveFileForStream(string? id, string? file, string? currentRoundBase = null)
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
                Localization.T("无效 file 参数（流式端点仅支持 preview / zip）", "Invalid file parameter (stream endpoint supports preview / zip only)"));
        }

        return ResolveFileInternal(id!, normalizedFile, currentRoundBase);
    }

    private RecordingFileResolution ResolveFileInternal(string safeId, string normalizedFile, string? currentRoundBase)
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
                : "inline";

            return RecordingFileResolution.Ok(safeId, normalizedFile, targetPath, contentType, disposition);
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

        long sizeBytes = 0L;
        string? sha256 = null;
        if (finalized)
        {
            sizeBytes = zipInfo!.Length;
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

        bool speakersAvailable = false;
        long speakersSizeBytes = 0L;
        long? durationMs = null;
        var participantsArr = new JArray();
        int? speakersPreviewSampleRate = null;
        int? speakersPreviewChannels = null;

        if (finalized && TryResolveSafeFilePath(id, KindSpeakers, out string speakersPath) && File.Exists(speakersPath))
        {
            FileInfo? speakersInfo = TryGetFileInfo(speakersPath);
            if (speakersInfo != null)
            {
                speakersAvailable = true;
                speakersSizeBytes = speakersInfo.Length;
                TryReadSpeakersSummary(
                    speakersPath,
                    out durationMs,
                    participantsArr,
                    out speakersPreviewSampleRate,
                    out speakersPreviewChannels);
            }
        }

        bool previewAvailable = false;
        long previewSizeBytes = 0L;
        JToken previewToken = JValue.CreateNull();
        if (finalized && TryResolveSafeFilePath(id, KindPreview, out string previewPath) && File.Exists(previewPath))
        {
            FileInfo? previewInfo = TryGetFileInfo(previewPath);
            if (previewInfo != null)
            {
                previewAvailable = true;
                previewSizeBytes = previewInfo.Length;

                int sampleRate;
                int channels;
                if (!TryReadWavMetadata(previewPath, out sampleRate, out channels))
                {
                    sampleRate = speakersPreviewSampleRate.HasValue && speakersPreviewSampleRate.Value > 0
                        ? speakersPreviewSampleRate.Value
                        : PreviewMixWriter.PreviewSampleRate;
                    channels = speakersPreviewChannels.HasValue && speakersPreviewChannels.Value > 0
                        ? speakersPreviewChannels.Value
                        : PreviewMixWriter.Channels;
                }

                previewToken = new JObject
                {
                    ["format"] = "wav",
                    ["sample_rate"] = sampleRate,
                    ["channels"] = channels,
                    ["size_bytes"] = previewSizeBytes,
                };
            }
        }

        var filesArr = new JArray();
        if (finalized)
        {
            filesArr.Add(new JObject
            {
                ["kind"] = KindZip,
                ["size_bytes"] = zipInfo!.Length,
            });
            if (previewAvailable)
            {
                filesArr.Add(new JObject
                {
                    ["kind"] = KindPreview,
                    ["size_bytes"] = previewSizeBytes,
                });
            }
            if (speakersAvailable)
            {
                filesArr.Add(new JObject
                {
                    ["kind"] = KindSpeakers,
                    ["size_bytes"] = speakersSizeBytes,
                });
            }
        }

        string? startedAtStr = startedAt.HasValue
            ? startedAt.Value.ToString("o", CultureInfo.InvariantCulture)
            : null;

        return new JObject
        {
            ["id"] = id,
            ["round_number"] = roundNumber,
            ["started_at"] = startedAtStr != null ? (JToken)new JValue(startedAtStr) : JValue.CreateNull(),
            ["finalized"] = finalized,
            ["duration_ms"] = durationMs.HasValue ? (JToken)new JValue(durationMs.Value) : JValue.CreateNull(),
            ["size_bytes"] = sizeBytes,
            ["sha256"] = sha256 != null ? (JToken)new JValue(sha256) : JValue.CreateNull(),
            ["preview_available"] = previewAvailable,
            ["preview"] = previewToken,
            ["speakers_available"] = speakersAvailable,
            ["participants"] = participantsArr,
            ["files"] = filesArr,
        };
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

    private static void TryReadSpeakersSummary(
        string speakersPath,
        out long? durationMs,
        JArray participantsOut,
        out int? previewSampleRate,
        out int? previewChannels)
    {
        durationMs = null;
        previewSampleRate = null;
        previewChannels = null;

        try
        {
            string raw = File.ReadAllText(speakersPath, Encoding.UTF8);
            JObject obj = ParseJObjectRaw(raw);

            JToken? durTok = obj["duration_ms"];
            if (durTok != null && (durTok.Type == JTokenType.Integer || durTok.Type == JTokenType.Float))
            {
                long dur = durTok.Value<long>();
                if (dur >= 0)
                    durationMs = dur;
            }

            if (obj["preview"] is JObject prevObj)
            {
                JToken? srTok = prevObj["sample_rate"];
                if (srTok != null && srTok.Type == JTokenType.Integer)
                    previewSampleRate = srTok.Value<int>();

                JToken? chTok = prevObj["channels"];
                if (chTok != null && chTok.Type == JTokenType.Integer)
                    previewChannels = chTok.Value<int>();
            }

            if (obj["participants"] is JArray parts)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    if (parts[i] is not JObject p)
                        continue;

                    participantsOut.Add(new JObject
                    {
                        ["player_id"] = p["player_id"]?.Type == JTokenType.Integer ? p["player_id"]!.Value<int>() : 0,
                        ["userid"] = p["userid"]?.ToString() ?? "",
                        ["nickname"] = p["nickname"]?.ToString() ?? "",
                        ["segments"] = p["segments"]?.Type == JTokenType.Integer ? p["segments"]!.Value<int>() : 0,
                        ["speaking_ms"] = p["speaking_ms"]?.Type == JTokenType.Integer ? p["speaking_ms"]!.Value<long>() : 0L,
                    });
                }
            }
        }
        catch
        {
            // 损坏的 sidecar 不阻断 list 返回
        }
    }

    private static bool TryReadWavMetadata(string wavPath, out int sampleRate, out int channels)
    {
        sampleRate = 0;
        channels = 0;

        try
        {
            using var fs = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 44)
                return false;

            int toRead = (int)Math.Min(fs.Length, 4096L);
            byte[] buf = new byte[toRead];
            int got = 0;
            while (got < toRead)
            {
                int n = fs.Read(buf, got, toRead - got);
                if (n <= 0) break;
                got += n;
            }
            if (got < 44)
                return false;

            if (buf[0] != (byte)'R' || buf[1] != (byte)'I' || buf[2] != (byte)'F' || buf[3] != (byte)'F' ||
                buf[8] != (byte)'W' || buf[9] != (byte)'A' || buf[10] != (byte)'V' || buf[11] != (byte)'E')
            {
                return false;
            }

            int pos = 12;
            while (pos + 8 <= got)
            {
                uint chunkSize = (uint)(buf[pos + 4] | (buf[pos + 5] << 8) | (buf[pos + 6] << 16) | (buf[pos + 7] << 24));
                if (buf[pos] == (byte)'f' && buf[pos + 1] == (byte)'m' && buf[pos + 2] == (byte)'t' && buf[pos + 3] == (byte)' ')
                {
                    if (chunkSize < 16 || pos + 8 + 16 > got)
                        return false;
                    int dataPos = pos + 8;
                    int ch = buf[dataPos + 2] | (buf[dataPos + 3] << 8);
                    uint sr = (uint)(buf[dataPos + 4] | (buf[dataPos + 5] << 8) | (buf[dataPos + 6] << 16) | (buf[dataPos + 7] << 24));
                    if (ch <= 0 || sr == 0 || sr > int.MaxValue)
                        return false;
                    channels = ch;
                    sampleRate = (int)sr;
                    return true;
                }

                long next = (long)pos + 8L + chunkSize + (chunkSize & 1u);
                if (next <= pos || next > got)
                    break;
                pos = (int)next;
            }
        }
        catch
        {
            // 非法或不可读 WAV 头则回退默认值
        }

        return false;
    }

    private static string? FileNameForKind(string safeId, string? kind)
    {
        if (string.IsNullOrEmpty(kind))
            return null;

        switch (kind!.Trim().ToLowerInvariant())
        {
            case KindZip: return RecordingFiles.ZipFileName(safeId);
            case KindPreview: return RecordingFiles.PreviewFileName(safeId);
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
