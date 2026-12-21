// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SLDataAPI.Services;

/// <summary>危险区文件操作结果（纯逻辑，无 Unity / LabAPI / Newtonsoft 依赖）。</summary>
public sealed class DangerFileResult
{
    public int Status { get; }
    public bool Success { get; }
    public string Message { get; }
    public string? Code { get; }
    public object? Data { get; }

    private DangerFileResult(int status, bool success, string message, string? code, object? data)
    {
        Status = status;
        Success = success;
        Message = message;
        Code = code;
        Data = data;
    }

    public static DangerFileResult Ok(object? data, string message = "ok") =>
        new DangerFileResult(200, true, message, null, data);

    public static DangerFileResult BadRequest(string message) =>
        new DangerFileResult(400, false, message, Localization.CodeBadRequest, null);

    public static DangerFileResult NotFound(string message) =>
        new DangerFileResult(404, false, message, Localization.CodeNotFound, null);

    public static DangerFileResult Conflict(string message) =>
        new DangerFileResult(409, false, message, Localization.CodeConflict, null);

    public static DangerFileResult PayloadTooLarge(string message, string code, object data) =>
        new DangerFileResult(413, false, message, code, data);

    public static DangerFileResult Fail(int status, string message, string code, object? data) =>
        new DangerFileResult(status, false, message, code, data);

    public static DangerFileResult InternalError(string message) =>
        new DangerFileResult(500, false, ErrorMessageSanitizer.SanitizeForClient(message), Localization.CodeInternalError, null);
}

/// <summary>
/// 危险区无沙箱全文件系统服务（<c>/control/danger/files/*</c>）。
/// 无目录沙箱、无扩展名白名单；强制要求绝对路径（相对路径一律 400 <c>bad_request</c>），
/// 并按 <see cref="DangerLimits"/> 强制限制整文件与单块体积（超限在读取/解码前返回 413）。
/// 纯 IO 逻辑，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接。
/// </summary>
public static class DangerFileService
{
    public const int DefaultReadChunkLength = DangerLimits.DefaultReadChunkCap;

    private static volatile DangerUploadIndex? _uploadIndex;

    /// <summary>可选的可续传上传 <c>.sldpart</c> 索引（由运行时清理服务挂接，未启用或单测中可为 null）。</summary>
    public static DangerUploadIndex? UploadIndex
    {
        get => _uploadIndex;
        set => _uploadIndex = value;
    }

    /// <summary>判断路径是否为完整的绝对路径（拒绝相对路径、盘符相对路径如 C:foo、以及 Windows 下单斜杠 \foo）。</summary>
    public static bool IsAbsolutePath(string? path) =>
        IsAbsolutePath(path, Path.DirectorySeparatorChar == '\\');

    public static bool IsAbsolutePath(string? path, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string p = path!.Trim();
        if (p.IndexOf('\0') >= 0)
            return false;

        if (!isWindows)
            return p.Length >= 1 && p[0] == '/';

        // Windows: 盘符绝对路径（C:\... 或 C:/...）或 UNC（\\server\share 或 //server/share）
        if (p.Length >= 3 && IsAsciiLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'))
            return true;
        if (p.Length >= 2 && ((p[0] == '\\' && p[1] == '\\') || (p[0] == '/' && p[1] == '/')))
        {
            string rest = p.Substring(2);
            return rest.Length > 0 && rest[0] != '\\' && rest[0] != '/';
        }
        return false;
    }

    private static bool IsAsciiLetter(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    public static bool TryValidateAbsolutePath(string? rawPath, out string fullPath, out string error)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = Localization.T("缺少 path 参数（需要绝对路径）", "Missing path parameter (absolute path required)");
            return false;
        }

        string trimmed = rawPath!.Trim();
        if (!IsAbsolutePath(trimmed))
        {
            error = Localization.T("仅允许绝对路径，已拒绝相对路径", "Only absolute paths are allowed; relative path rejected");
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(trimmed);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = Localization.F("路径格式非法: {0}", "Invalid path format: {0}", ErrorMessageSanitizer.SanitizeException(ex));
            return false;
        }
    }

    public static DangerFileResult List(string? rawPath)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        try
        {
            if (File.Exists(fullPath))
                return DangerFileResult.BadRequest(Localization.F("路径是文件而非目录: {0}", "Path is a file, not a directory: {0}", fullPath));
            if (!Directory.Exists(fullPath))
                return DangerFileResult.NotFound(Localization.F("目录不存在: {0}", "Directory does not exist: {0}", fullPath));

            var entries = new List<object>();
            foreach (string d in Directory.GetDirectories(fullPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var di = new DirectoryInfo(d);
                    entries.Add(new
                    {
                        name = di.Name,
                        path = di.FullName,
                        is_dir = true,
                        size = 0L,
                        modified_utc = di.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture),
                    });
                }
                catch { /* 跳过无权限或瞬态消失项 */ }
            }

            foreach (string f in Directory.GetFiles(fullPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var fi = new FileInfo(f);
                    entries.Add(new
                    {
                        name = fi.Name,
                        path = fi.FullName,
                        is_dir = false,
                        size = fi.Length,
                        modified_utc = fi.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture),
                    });
                }
                catch { /* 跳过无权限或瞬态消失项 */ }
            }

            return DangerFileResult.Ok(new { path = fullPath, entries });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult Stat(string? rawPath)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        try
        {
            if (Directory.Exists(fullPath))
            {
                var di = new DirectoryInfo(fullPath);
                return DangerFileResult.Ok(new
                {
                    exists = true,
                    is_dir = true,
                    size = 0L,
                    modified_utc = di.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture),
                    created_utc = di.CreationTimeUtc.ToString("o", CultureInfo.InvariantCulture),
                });
            }

            if (File.Exists(fullPath))
            {
                var fi = new FileInfo(fullPath);
                return DangerFileResult.Ok(new
                {
                    exists = true,
                    is_dir = false,
                    size = fi.Length,
                    modified_utc = fi.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture),
                    created_utc = fi.CreationTimeUtc.ToString("o", CultureInfo.InvariantCulture),
                });
            }

            return DangerFileResult.Ok(new
            {
                exists = false,
                is_dir = false,
                size = 0L,
                modified_utc = (string?)null,
                created_utc = (string?)null,
            });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult Read(string? rawPath, DangerLimits? limits = null)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        DangerLimits effectiveLimits = limits ?? DangerLimits.Default;

        try
        {
            if (Directory.Exists(fullPath))
                return DangerFileResult.BadRequest(Localization.F("目标是目录而非文件: {0}", "Target is a directory, not a file: {0}", fullPath));
            if (!File.Exists(fullPath))
                return DangerFileResult.NotFound(Localization.F("文件不存在: {0}", "File does not exist: {0}", fullPath));

            long preLen = new FileInfo(fullPath).Length;
            if (preLen > effectiveLimits.MaxWholeFileBytes)
            {
                return DangerFileResult.PayloadTooLarge(
                    Localization.DangerFileTooLargeRead(preLen, effectiveLimits.MaxWholeFileBytes),
                    Localization.CodeDangerFileTooLarge,
                    new
                    {
                        code = Localization.CodeDangerFileTooLarge,
                        limit_bytes = effectiveLimits.MaxWholeFileBytes,
                        size = preLen,
                        use = "read_chunk",
                    });
            }

            byte[] bytes;
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long streamLen = fs.Length;
                if (streamLen > effectiveLimits.MaxWholeFileBytes)
                {
                    return DangerFileResult.PayloadTooLarge(
                        Localization.DangerFileTooLargeRead(streamLen, effectiveLimits.MaxWholeFileBytes),
                        Localization.CodeDangerFileTooLarge,
                        new
                        {
                            code = Localization.CodeDangerFileTooLarge,
                            limit_bytes = effectiveLimits.MaxWholeFileBytes,
                            size = streamLen,
                            use = "read_chunk",
                        });
                }

                int cap = effectiveLimits.MaxWholeFileBytes;
                using (var ms = new MemoryStream((int)Math.Min(streamLen, cap)))
                {
                    byte[] chunkBuf = new byte[Math.Min(65536, Math.Max(1024, cap))];
                    long totalRead = 0;
                    int n;
                    while ((n = fs.Read(chunkBuf, 0, chunkBuf.Length)) > 0)
                    {
                        totalRead += n;
                        if (totalRead > cap)
                        {
                            long observed = Math.Max(totalRead, fs.Length);
                            return DangerFileResult.PayloadTooLarge(
                                Localization.DangerFileTooLargeRead(observed, cap),
                                Localization.CodeDangerFileTooLarge,
                                new
                                {
                                    code = Localization.CodeDangerFileTooLarge,
                                    limit_bytes = cap,
                                    size = observed,
                                    use = "read_chunk",
                                });
                        }
                        ms.Write(chunkBuf, 0, n);
                    }
                    bytes = ms.ToArray();
                }
            }

            return DangerFileResult.Ok(new
            {
                data_base64 = Convert.ToBase64String(bytes),
                size = (long)bytes.Length,
            });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult ReadChunk(string? rawPath, long offset, int? requestedLength, DangerLimits? limits = null)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        if (offset < 0)
            return DangerFileResult.BadRequest(Localization.T("offset 不能小于 0", "offset cannot be negative"));

        DangerLimits effectiveLimits = limits ?? DangerLimits.Default;
        int length = requestedLength ?? effectiveLimits.DefaultReadChunkLength;
        if (length < 0)
            return DangerFileResult.BadRequest(Localization.T("length 不能小于 0", "length cannot be negative"));

        if (length > effectiveLimits.MaxChunkBytes)
        {
            return DangerFileResult.PayloadTooLarge(
                Localization.DangerChunkTooLarge(effectiveLimits.MaxChunkBytes),
                Localization.CodeDangerChunkTooLarge,
                new
                {
                    code = Localization.CodeDangerChunkTooLarge,
                    limit_bytes = effectiveLimits.MaxChunkBytes,
                });
        }

        try
        {
            if (Directory.Exists(fullPath))
                return DangerFileResult.BadRequest(Localization.F("目标是目录而非文件: {0}", "Target is a directory, not a file: {0}", fullPath));
            if (!File.Exists(fullPath))
                return DangerFileResult.NotFound(Localization.F("文件不存在: {0}", "File does not exist: {0}", fullPath));

            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long totalBytes = fs.Length;
                if (offset > totalBytes)
                {
                    return DangerFileResult.BadRequest(Localization.F(
                        "offset 超出文件大小（0..{0}）",
                        "offset exceeds file size (0..{0})",
                        totalBytes));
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
                return DangerFileResult.Ok(new
                {
                    data_base64 = Convert.ToBase64String(buf, 0, got),
                    offset,
                    length = got,
                    next_offset = nextOffset,
                    total_bytes = totalBytes,
                    size = totalBytes,
                    eof,
                });
            }
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult Write(string? rawPath, string? dataBase64, bool overwrite, DangerLimits? limits = null)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        if (dataBase64 == null)
            return DangerFileResult.BadRequest(Localization.T("缺少 data_base64 字段", "Missing data_base64 field"));

        DangerLimits effectiveLimits = limits ?? DangerLimits.Default;
        long estimated = DangerLimits.EstimateBase64DecodedBytes(dataBase64);
        if (estimated > effectiveLimits.MaxWholeFileBytes)
        {
            return DangerFileResult.PayloadTooLarge(
                Localization.DangerFileTooLargeWrite(effectiveLimits.MaxWholeFileBytes),
                Localization.CodeDangerFileTooLarge,
                new
                {
                    code = Localization.CodeDangerFileTooLarge,
                    limit_bytes = effectiveLimits.MaxWholeFileBytes,
                    use = "write_chunk",
                });
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(dataBase64);
        }
        catch (FormatException)
        {
            return DangerFileResult.BadRequest(Localization.T("data_base64 不是合法的 base64 编码", "data_base64 is not valid base64"));
        }

        if (bytes.Length > effectiveLimits.MaxWholeFileBytes)
        {
            return DangerFileResult.PayloadTooLarge(
                Localization.DangerFileTooLargeWrite(effectiveLimits.MaxWholeFileBytes),
                Localization.CodeDangerFileTooLarge,
                new
                {
                    code = Localization.CodeDangerFileTooLarge,
                    limit_bytes = effectiveLimits.MaxWholeFileBytes,
                    use = "write_chunk",
                });
        }

        try
        {
            if (Directory.Exists(fullPath))
                return DangerFileResult.BadRequest(Localization.F("目标是目录而非文件: {0}", "Target is a directory, not a file: {0}", fullPath));

            if (!overwrite && File.Exists(fullPath))
                return DangerFileResult.Conflict(Localization.F("目标文件已存在（未设置 overwrite: true）: {0}", "Target file already exists (overwrite is false): {0}", fullPath));

            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                Directory.CreateDirectory(parent);

            FileMode mode = overwrite ? FileMode.Create : FileMode.CreateNew;
            try
            {
                using (var fs = new FileStream(fullPath, mode, FileAccess.Write, FileShare.None))
                {
                    if (bytes.Length > 0)
                        fs.Write(bytes, 0, bytes.Length);
                    fs.Flush();
                }
            }
            catch (IOException) when (!overwrite && File.Exists(fullPath))
            {
                return DangerFileResult.Conflict(Localization.F("目标文件已存在（未设置 overwrite: true）: {0}", "Target file already exists (overwrite is false): {0}", fullPath));
            }

            return DangerFileResult.Ok(new
            {
                path = fullPath,
                size = (long)bytes.Length,
            });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult WriteChunk(string? rawPath, long offset, string? dataBase64, bool truncate, DangerLimits? limits = null)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        if (offset < 0)
            return DangerFileResult.BadRequest(Localization.T("offset 不能小于 0", "offset cannot be negative"));

        if (dataBase64 == null)
            return DangerFileResult.BadRequest(Localization.T("缺少 data_base64 字段", "Missing data_base64 field"));

        DangerLimits effectiveLimits = limits ?? DangerLimits.Default;
        long estimated = DangerLimits.EstimateBase64DecodedBytes(dataBase64);
        if (estimated > effectiveLimits.MaxChunkBytes)
        {
            return DangerFileResult.PayloadTooLarge(
                Localization.DangerChunkTooLarge(effectiveLimits.MaxChunkBytes),
                Localization.CodeDangerChunkTooLarge,
                new
                {
                    code = Localization.CodeDangerChunkTooLarge,
                    limit_bytes = effectiveLimits.MaxChunkBytes,
                });
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(dataBase64);
        }
        catch (FormatException)
        {
            return DangerFileResult.BadRequest(Localization.T("data_base64 不是合法的 base64 编码", "data_base64 is not valid base64"));
        }

        if (bytes.Length > effectiveLimits.MaxChunkBytes)
        {
            return DangerFileResult.PayloadTooLarge(
                Localization.DangerChunkTooLarge(effectiveLimits.MaxChunkBytes),
                Localization.CodeDangerChunkTooLarge,
                new
                {
                    code = Localization.CodeDangerChunkTooLarge,
                    limit_bytes = effectiveLimits.MaxChunkBytes,
                });
        }

        if (offset > long.MaxValue - bytes.Length)
            return DangerFileResult.BadRequest(Localization.T("offset 超出允许范围", "offset exceeds the maximum allowed range"));

        try
        {
            if (Directory.Exists(fullPath))
                return DangerFileResult.BadRequest(Localization.F("目标是目录而非文件: {0}", "Target is a directory, not a file: {0}", fullPath));

            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                Directory.CreateDirectory(parent);

            long finalSize;
            using (var fs = new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
            {
                fs.Seek(offset, SeekOrigin.Begin);
                if (bytes.Length > 0)
                    fs.Write(bytes, 0, bytes.Length);
                if (truncate)
                    fs.SetLength(offset + bytes.Length);
                fs.Flush();
                finalSize = fs.Length;
            }

            return DangerFileResult.Ok(new
            {
                path = fullPath,
                offset,
                written = bytes.Length,
                next_offset = offset + bytes.Length,
                total_bytes = finalSize,
                size = finalSize,
            });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    /// <summary>
    /// 可续传分块上传（upload_id 模式）：严格 offset、流式落盘到 .sldpart、final 时整文件 sha256 校验后原子提交。
    /// </summary>
    public static DangerFileResult WriteChunkUpload(
        string? rawPath,
        string? uploadId,
        long offset,
        string? dataBase64,
        bool final,
        string? sha256,
        bool overwrite,
        DangerLimits? limits = null)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        if (!DangerUpload.IsValidUploadId(uploadId))
            return DangerFileResult.BadRequest(Localization.T(
                "upload_id 非法（需匹配 [A-Za-z0-9_-]{8,64}）",
                "Invalid upload_id (must match [A-Za-z0-9_-]{8,64})"));

        if (offset < 0)
            return DangerFileResult.BadRequest(Localization.T("offset 不能小于 0", "offset cannot be negative"));

        if (final && !DangerUpload.IsValidSha256Hex(sha256))
            return DangerFileResult.BadRequest(Localization.T(
                "final=true 时必须提供 64 位十六进制 sha256",
                "sha256 (64 hex characters) is required when final=true"));

        if (dataBase64 == null)
        {
            if (!final)
                return DangerFileResult.BadRequest(Localization.T("缺少 data_base64 字段", "Missing data_base64 field"));
            dataBase64 = "";
        }

        DangerLimits effectiveLimits = limits ?? DangerLimits.Default;
        long estimated = DangerLimits.EstimateBase64DecodedBytes(dataBase64);
        if (estimated > effectiveLimits.MaxChunkBytes)
        {
            return DangerFileResult.PayloadTooLarge(
                Localization.DangerChunkTooLarge(effectiveLimits.MaxChunkBytes),
                Localization.CodeDangerChunkTooLarge,
                new { code = Localization.CodeDangerChunkTooLarge, limit_bytes = effectiveLimits.MaxChunkBytes });
        }

        byte[] bytes;
        try
        {
            bytes = dataBase64.Length == 0 ? Array.Empty<byte>() : Convert.FromBase64String(dataBase64);
        }
        catch (FormatException)
        {
            return DangerFileResult.BadRequest(Localization.T("data_base64 不是合法的 base64 编码", "data_base64 is not valid base64"));
        }

        if (bytes.Length > effectiveLimits.MaxChunkBytes)
        {
            return DangerFileResult.PayloadTooLarge(
                Localization.DangerChunkTooLarge(effectiveLimits.MaxChunkBytes),
                Localization.CodeDangerChunkTooLarge,
                new { code = Localization.CodeDangerChunkTooLarge, limit_bytes = effectiveLimits.MaxChunkBytes });
        }

        if (!DangerUpload.TryGetPartPath(fullPath, uploadId, out string partPath))
            return DangerFileResult.BadRequest(Localization.T("路径格式非法", "Invalid path format"));

        try
        {
            if (Directory.Exists(fullPath))
                return DangerFileResult.BadRequest(Localization.F("目标是目录而非文件: {0}", "Target is a directory, not a file: {0}", fullPath));

            long received = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;
            if (offset != received)
            {
                return DangerFileResult.Fail(409,
                    Localization.F("上传偏移不匹配（期望 {0}，收到 {1}）", "Upload offset mismatch (expected {0}, got {1})", received, offset),
                    Localization.CodeDangerUploadOffsetMismatch,
                    new { code = Localization.CodeDangerUploadOffsetMismatch, expected_offset = received, received_bytes = received });
            }

            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                Directory.CreateDirectory(parent);

            long newReceived;
            using (var fs = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
            {
                fs.Seek(offset, SeekOrigin.Begin);
                if (bytes.Length > 0)
                    fs.Write(bytes, 0, bytes.Length);
                fs.Flush();
                newReceived = fs.Length;
            }

            _uploadIndex?.Register(partPath);

            if (!final)
            {
                return DangerFileResult.Ok(new
                {
                    path = fullPath,
                    upload_id = uploadId,
                    offset,
                    written = bytes.Length,
                    next_offset = newReceived,
                    received_bytes = newReceived,
                    completed = false,
                });
            }

            string actual = DangerUpload.ComputeSha256Hex(partPath);
            string expected = sha256!.ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                bool discarded = false;
                try
                {
                    File.Delete(partPath);
                    discarded = true;
                }
                catch { /* 尽力清理 */ }
                if (discarded || !File.Exists(partPath))
                    _uploadIndex?.Unregister(partPath);
                return DangerFileResult.Fail(422,
                    Localization.T("整文件 sha256 校验失败，已丢弃上传临时文件", "Whole-file sha256 mismatch; the upload part file was discarded"),
                    Localization.CodeDangerUploadChecksumMismatch,
                    new { code = Localization.CodeDangerUploadChecksumMismatch, expected, actual });
            }

            if (File.Exists(fullPath) && !overwrite)
            {
                return DangerFileResult.Conflict(Localization.F(
                    "目标文件已存在（未设置 overwrite: true），上传临时文件已保留: {0}",
                    "Target file already exists (overwrite is false); the upload part file was kept: {0}", fullPath));
            }

            if (File.Exists(fullPath))
            {
                File.Replace(partPath, fullPath, destinationBackupFileName: null);
            }
            else
            {
                try
                {
                    File.Move(partPath, fullPath);
                }
                catch (IOException) when (File.Exists(fullPath))
                {
                    if (!overwrite)
                    {
                        return DangerFileResult.Conflict(Localization.F(
                            "目标文件已存在（未设置 overwrite: true），上传临时文件已保留: {0}",
                            "Target file already exists (overwrite is false); the upload part file was kept: {0}", fullPath));
                    }
                    File.Replace(partPath, fullPath, destinationBackupFileName: null);
                }
            }
            _uploadIndex?.Unregister(partPath);

            return DangerFileResult.Ok(new
            {
                path = fullPath,
                upload_id = uploadId,
                size = newReceived,
                total_bytes = newReceived,
                sha256 = actual,
                completed = true,
            });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult UploadStatus(string? rawPath, string? uploadId)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);
        if (!DangerUpload.TryGetPartPath(fullPath, uploadId, out string partPath))
            return DangerFileResult.BadRequest(Localization.T(
                "upload_id 非法（需匹配 [A-Za-z0-9_-]{8,64}）",
                "Invalid upload_id (must match [A-Za-z0-9_-]{8,64})"));

        try
        {
            bool exists = File.Exists(partPath);
            return DangerFileResult.Ok(new
            {
                path = fullPath,
                upload_id = uploadId,
                exists,
                received_bytes = exists ? new FileInfo(partPath).Length : 0L,
            });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult UploadAbort(string? rawPath, string? uploadId)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);
        if (!DangerUpload.TryGetPartPath(fullPath, uploadId, out string partPath))
            return DangerFileResult.BadRequest(Localization.T(
                "upload_id 非法（需匹配 [A-Za-z0-9_-]{8,64}）",
                "Invalid upload_id (must match [A-Za-z0-9_-]{8,64})"));

        try
        {
            bool deleted = false;
            if (File.Exists(partPath))
            {
                File.Delete(partPath);
                deleted = true;
            }
            _uploadIndex?.Unregister(partPath);
            return DangerFileResult.Ok(new { path = fullPath, upload_id = uploadId, deleted });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult Delete(string? rawPath, bool recursive)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
                if (fullPath.EndsWith(DangerUpload.PartSuffix, StringComparison.OrdinalIgnoreCase))
                    _uploadIndex?.Unregister(fullPath);
                return DangerFileResult.Ok(new { path = fullPath, deleted = true, is_dir = false });
            }

            if (Directory.Exists(fullPath))
            {
                Directory.Delete(fullPath, recursive);
                return DangerFileResult.Ok(new { path = fullPath, deleted = true, is_dir = true });
            }

            return DangerFileResult.NotFound(Localization.F("路径不存在: {0}", "Path does not exist: {0}", fullPath));
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult Mkdir(string? rawPath)
    {
        if (!TryValidateAbsolutePath(rawPath, out string fullPath, out string pathErr))
            return DangerFileResult.BadRequest(pathErr);

        try
        {
            if (File.Exists(fullPath))
                return DangerFileResult.Conflict(Localization.F("同名文件已存在，无法创建目录: {0}", "A file with the same name already exists; cannot create directory: {0}", fullPath));

            Directory.CreateDirectory(fullPath);
            return DangerFileResult.Ok(new { path = fullPath, created = true });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    public static DangerFileResult Move(string? rawFrom, string? rawTo, bool overwrite)
    {
        if (!TryValidateAbsolutePath(rawFrom, out string src, out string fromErr))
            return DangerFileResult.BadRequest(fromErr);
        if (!TryValidateAbsolutePath(rawTo, out string dst, out string toErr))
            return DangerFileResult.BadRequest(toErr);

        try
        {
            bool srcIsFile = File.Exists(src);
            bool srcIsDir = !srcIsFile && Directory.Exists(src);
            if (!srcIsFile && !srcIsDir)
                return DangerFileResult.NotFound(Localization.F("源路径不存在: {0}", "Source path does not exist: {0}", src));

            StringComparison pathCmp = Path.DirectorySeparatorChar == '\\'
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            string normSrc = TrimTrailingSeparatorPreservingRoot(src);
            string normDst = TrimTrailingSeparatorPreservingRoot(dst);

            if (string.Equals(normSrc, normDst, pathCmp))
            {
                if (!overwrite)
                    return DangerFileResult.Conflict(Localization.F("目标路径已存在（未设置 overwrite: true）: {0}", "Destination path already exists (overwrite is false): {0}", normDst));
                return DangerFileResult.Ok(new { from = normSrc, to = normDst, moved = true });
            }

            if (srcIsDir && IsDescendantPath(normSrc, normDst, pathCmp))
                return DangerFileResult.BadRequest(Localization.T("不能将目录移动到其自身子目录内", "Cannot move a directory into its own subdirectory"));

            bool dstIsFile = File.Exists(normDst);
            bool dstIsDir = !dstIsFile && Directory.Exists(normDst);
            if (dstIsFile || dstIsDir)
            {
                if (!overwrite)
                    return DangerFileResult.Conflict(Localization.F("目标路径已存在（未设置 overwrite: true）: {0}", "Destination path already exists (overwrite is false): {0}", normDst));

                if (srcIsFile && dstIsDir)
                    return DangerFileResult.BadRequest(Localization.T("不能用文件覆盖已存在的目录", "Cannot overwrite an existing directory with a file"));
                if (srcIsDir && dstIsFile)
                    return DangerFileResult.BadRequest(Localization.T("不能用目录覆盖已存在的文件", "Cannot overwrite an existing file with a directory"));

                if (dstIsFile)
                    File.Delete(normDst);
                else
                    Directory.Delete(normDst, recursive: true);
            }

            string? dstParent = Path.GetDirectoryName(normDst);
            if (!string.IsNullOrEmpty(dstParent) && !Directory.Exists(dstParent))
                Directory.CreateDirectory(dstParent);

            if (srcIsFile)
                File.Move(normSrc, normDst);
            else
                Directory.Move(normSrc, normDst);

            return DangerFileResult.Ok(new { from = normSrc, to = normDst, moved = true });
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return DangerFileResult.InternalError(ex.Message);
        }
    }

    private static string TrimTrailingSeparatorPreservingRoot(string path)
    {
        if (string.IsNullOrEmpty(path))
            return "";
        string? root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root) && string.Equals(path, root, StringComparison.Ordinal))
            return path;
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0)
            return Path.DirectorySeparatorChar.ToString();
        if (trimmed.Length == 2 && trimmed[1] == ':')
            return trimmed + Path.DirectorySeparatorChar;
        return trimmed;
    }

    private static bool IsDescendantPath(string ancestor, string candidate, StringComparison comparison)
    {
        if (string.IsNullOrEmpty(ancestor) || string.IsNullOrEmpty(candidate))
            return false;
        char sep = Path.DirectorySeparatorChar;
        string prefix = ancestor[ancestor.Length - 1] == sep ? ancestor : ancestor + sep;
        return candidate.Length > prefix.Length && candidate.StartsWith(prefix, comparison);
    }

    private static bool IsIoError(Exception ex) =>
        ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
        ex is NotSupportedException;
}
