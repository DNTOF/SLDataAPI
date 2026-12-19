// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SLDataAPI.Services;

/// <summary>
/// 危险区可续传分块上传的纯逻辑辅助（无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 协议（无服务端内存状态，重启安全）：
///   - <c>upload_id</c> 匹配 <c>[A-Za-z0-9_-]{8,64}</c>；分块先写入目标同目录的 <c>&lt;文件名&gt;.&lt;upload_id&gt;.sldpart</c>；
///   - 已接收字节数 = part 文件当前长度，<c>offset</c> 必须严格等于它，否则 409 <c>danger_upload_offset_mismatch</c>；
///   - <c>final=true</c> 时必须带 <c>sha256</c>，对整个 part 文件流式计算并比对，不一致 422 <c>danger_upload_checksum_mismatch</c>（part 被删除）；
///   - 校验通过后按 <c>overwrite</c> 原子提交到目标路径（已存在且 overwrite!=true → 409 <c>conflict</c>，part 保留）。
/// </summary>
public static class DangerUpload
{
    public const string PartSuffix = ".sldpart";

    private static readonly Regex UploadIdPattern = new Regex("^[A-Za-z0-9_-]{8,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Pattern = new Regex("^[0-9a-fA-F]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsValidUploadId(string? uploadId) =>
        !string.IsNullOrEmpty(uploadId) && UploadIdPattern.IsMatch(uploadId!);

    public static bool IsValidSha256Hex(string? value) =>
        !string.IsNullOrEmpty(value) && Sha256Pattern.IsMatch(value!);

    /// <summary>计算 part 文件路径：目标同目录，名称仅由目标文件名 + 校验过的 upload_id + 固定后缀组成，不可能逃出目标目录。</summary>
    public static bool TryGetPartPath(string targetFullPath, string? uploadId, out string partPath)
    {
        partPath = "";
        if (!IsValidUploadId(uploadId) || string.IsNullOrEmpty(targetFullPath))
            return false;

        string? dir = Path.GetDirectoryName(targetFullPath);
        string name = Path.GetFileName(targetFullPath);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name))
            return false;

        partPath = Path.Combine(dir, name + "." + uploadId + PartSuffix);
        return true;
    }

    /// <summary>流式计算文件 SHA-256（小写十六进制），不把整个文件读入内存。</summary>
    public static string ComputeSha256Hex(string filePath)
    {
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(fs);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
