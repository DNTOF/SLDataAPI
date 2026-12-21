// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

public enum ModuleDllInstallStatus
{
    Installed = 0,
    SkippedAlreadyPresent = 1,
    ChecksumMismatch = 2,
    Failed = 3,
}

public sealed class ModuleDllInstallResult
{
    public string ModuleId { get; }
    public string FileName { get; }
    public ModuleDllInstallStatus Status { get; }
    public string TargetPath { get; }
    public string ExpectedSha256 { get; }
    public string ActualSha256 { get; }
    public string Message { get; }

    public ModuleDllInstallResult(
        string moduleId,
        string fileName,
        ModuleDllInstallStatus status,
        string targetPath,
        string expectedSha256,
        string actualSha256,
        string message)
    {
        ModuleId = moduleId ?? "";
        FileName = fileName ?? "";
        Status = status;
        TargetPath = targetPath ?? "";
        ExpectedSha256 = expectedSha256 ?? "";
        ActualSha256 = actualSha256 ?? "";
        Message = message ?? "";
    }

    public bool Succeeded =>
        Status is ModuleDllInstallStatus.Installed or ModuleDllInstallStatus.SkippedAlreadyPresent;
}

/// <summary>
/// 从 GitHub Releases 按当前核心版本拉取仓内模块 DLL：HTTPS 白名单、SHA-256 fail-closed、原子写入，
/// 目标已存在时绝不覆盖。
/// </summary>
public static class ModuleDllFetcher
{
    public const string DefaultReleasesApiUrl = "https://api.github.com/repos/DNTOF/SLDataAPI/releases?per_page=20";
    public const string ModulePackFileName = "SLDataAPI.Modules.zip";
    public const string UserAgent = "SLDataAPI-ModuleFetcher";
    public const int MaxDllBytes = 5 * 1024 * 1024;
    public const int MaxPackBytes = 32 * 1024 * 1024;
    public const int MaxReleaseJsonBytes = 2 * 1024 * 1024;
    public const int MaxChecksumFileBytes = 256 * 1024;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    public static async Task<IReadOnlyList<ModuleDllInstallResult>> InstallMissingAsync(
        IReadOnlyCollection<string> moduleIds,
        string modulesDirectory,
        string currentVersion,
        string? informationalVersion = null,
        string? releasesApiUrl = null,
        HttpClient? httpClient = null,
        HttpMessageHandler? httpMessageHandler = null,
        Func<byte[], string, bool>? assemblyValidator = null,
        Action<string>? warnLog = null,
        Action<string>? infoLog = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<ModuleDllInstallResult>();
        if (moduleIds == null || moduleIds.Count == 0)
            return results;

        HttpClient? owned = null;
        try
        {
            if (string.IsNullOrWhiteSpace(modulesDirectory))
            {
                foreach (string id in moduleIds)
                    results.Add(Fail(id, OfficialModuleIds.DllFileName(id), "", "模块目录为空，拒绝安装。"));
                return results;
            }

            string dir = Path.GetFullPath(modulesDirectory.Trim());
            if (File.Exists(dir) || PathPermissionHardener.IsSymbolicLinkOrReparsePoint(dir))
            {
                foreach (string id in moduleIds)
                    results.Add(Fail(id, OfficialModuleIds.DllFileName(id), dir, "模块目录不可用或为符号链接，拒绝安装。"));
                return results;
            }

            Directory.CreateDirectory(dir);
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(dir))
            {
                foreach (string id in moduleIds)
                    results.Add(Fail(id, OfficialModuleIds.DllFileName(id), dir, "模块目录为符号链接，拒绝安装。"));
                return results;
            }

            HttpClient client = httpClient ?? (httpMessageHandler != null
                ? (owned = CreateClient(httpMessageHandler))
                : CreateClient(null));

            string apiUrl = string.IsNullOrWhiteSpace(releasesApiUrl) ? DefaultReleasesApiUrl : releasesApiUrl!.Trim();
            var rel = await DownloadBoundedAsync(client, apiUrl, MaxReleaseJsonBytes, true, cancellationToken).ConfigureAwait(false);
            if (!rel.Ok)
            {
                foreach (string id in moduleIds)
                    results.Add(Fail(id, OfficialModuleIds.DllFileName(id), Path.Combine(dir, OfficialModuleIds.DllFileName(id)),
                        "无法获取 Release 信息 — " + rel.Error));
                return results;
            }

            JObject? release = SelectRelease(rel.Data, currentVersion, informationalVersion, out string selectErr);
            if (release == null)
            {
                foreach (string id in moduleIds)
                    results.Add(Fail(id, OfficialModuleIds.DllFileName(id), Path.Combine(dir, OfficialModuleIds.DllFileName(id)), selectErr));
                return results;
            }

            string? sumsText = await TryLoadSha256SumsAsync(client, release, cancellationToken).ConfigureAwait(false);
            byte[]? packBytes = null;

            foreach (string rawId in moduleIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string moduleId = (rawId ?? "").Trim();
                if (moduleId.Length == 0)
                    continue;
                string fileName = OfficialModuleIds.DllFileName(moduleId);
                string target = Path.Combine(dir, fileName);

                if (File.Exists(target) || Directory.Exists(target))
                {
                    results.Add(new ModuleDllInstallResult(moduleId, fileName, ModuleDllInstallStatus.SkippedAlreadyPresent,
                        target, "", "", "模块已存在，跳过覆盖: " + fileName));
                    continue;
                }

                byte[]? data = null;
                string expected = "";
                JObject? asset = FindAsset(release, fileName);
                if (asset != null)
                {
                    if (!TryResolveExpectedSha256(asset, sumsText, fileName, out expected, out string hashErr))
                    {
                        results.Add(Fail(moduleId, fileName, target, hashErr));
                        continue;
                    }
                    string url = asset["browser_download_url"]?.ToString()?.Trim() ?? "";
                    var dl = await DownloadBoundedAsync(client, url, MaxDllBytes, false, cancellationToken).ConfigureAwait(false);
                    if (!dl.Ok)
                    {
                        results.Add(Fail(moduleId, fileName, target, "下载失败 — " + dl.Error));
                        continue;
                    }
                    data = dl.Data;
                }
                else
                {
                    if (packBytes == null)
                    {
                        JObject? pack = FindAsset(release, ModulePackFileName);
                        if (pack == null)
                        {
                            results.Add(Fail(moduleId, fileName, target, "Release 中未找到 " + fileName + " 或 " + ModulePackFileName));
                            continue;
                        }
                        if (!TryResolveExpectedSha256(pack, sumsText, ModulePackFileName, out string packHash, out string packErr))
                        {
                            results.Add(Fail(moduleId, fileName, target, packErr));
                            continue;
                        }
                        string packUrl = pack["browser_download_url"]?.ToString()?.Trim() ?? "";
                        var packDl = await DownloadBoundedAsync(client, packUrl, MaxPackBytes, false, cancellationToken).ConfigureAwait(false);
                        if (!packDl.Ok)
                        {
                            results.Add(Fail(moduleId, fileName, target, "模块包下载失败 — " + packDl.Error));
                            continue;
                        }
                        string actualPack = UpdateCheckLogic.ComputeSha256Hex(packDl.Data);
                        if (!string.Equals(actualPack, packHash, StringComparison.OrdinalIgnoreCase))
                        {
                            results.Add(new ModuleDllInstallResult(moduleId, fileName, ModuleDllInstallStatus.ChecksumMismatch,
                                target, packHash, actualPack, "模块包 SHA-256 校验失败，已拒绝安装。"));
                            continue;
                        }
                        packBytes = packDl.Data;
                    }

                    if (!TryExtractDllFromPack(packBytes, fileName, out data, out string extractErr) || data == null)
                    {
                        results.Add(Fail(moduleId, fileName, target, extractErr));
                        continue;
                    }
                    if (!TryResolveExpectedSha256(null, sumsText, fileName, out expected, out string dllHashErr))
                    {
                        results.Add(Fail(moduleId, fileName, target, dllHashErr));
                        continue;
                    }
                }

                results.Add(VerifyAndInstallBytes(
                    moduleId, fileName, dir, data!, expected, assemblyValidator, warnLog, infoLog));
            }

            return results;
        }
        catch (OperationCanceledException)
        {
            foreach (string id in moduleIds)
            {
                if (results.Exists(r => string.Equals(r.ModuleId, id, StringComparison.OrdinalIgnoreCase)))
                    continue;
                results.Add(Fail(id, OfficialModuleIds.DllFileName(id), "", "模块下载已取消或超时。"));
            }
            return results;
        }
        catch (Exception ex)
        {
            warnLog?.Invoke("[SLDataAPI] 模块按需安装失败: " + ex.Message);
            foreach (string id in moduleIds)
            {
                if (results.Exists(r => string.Equals(r.ModuleId, id, StringComparison.OrdinalIgnoreCase)))
                    continue;
                results.Add(Fail(id, OfficialModuleIds.DllFileName(id), "", ex.GetType().Name + ": " + ex.Message));
            }
            return results;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>校验字节并原子写入 modules/；SHA-256 缺失或不匹配、目标已存在、校验失败时 fail-closed，不留下半成品 DLL。</summary>
    public static ModuleDllInstallResult VerifyAndInstallBytes(
        string moduleId,
        string fileName,
        string modulesDirectory,
        byte[] data,
        string? expectedSha256Hex,
        Func<byte[], string, bool>? assemblyValidator = null,
        Action<string>? warnLog = null,
        Action<string>? infoLog = null)
    {
        string target = "";
        string tmp = "";
        try
        {
            if (string.IsNullOrWhiteSpace(modulesDirectory) || string.IsNullOrWhiteSpace(fileName) ||
                fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                fileName.IndexOf("..", StringComparison.Ordinal) >= 0)
                return Fail(moduleId, fileName, "", "模块目标路径非法。");

            string dir = Path.GetFullPath(modulesDirectory.Trim());
            target = Path.Combine(dir, fileName);
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(dir) ||
                PathPermissionHardener.IsSymbolicLinkOrReparsePoint(target))
                return Fail(moduleId, fileName, target, "拒绝写入符号链接或重解析点。");

            if (File.Exists(target) || Directory.Exists(target))
                return new ModuleDllInstallResult(moduleId, fileName, ModuleDllInstallStatus.SkippedAlreadyPresent,
                    target, expectedSha256Hex ?? "", "", "模块已存在，跳过覆盖: " + fileName);

            if (data == null || data.Length == 0)
                return Fail(moduleId, fileName, target, "下载内容为空。");

            if (!UpdateCheckLogic.VerifySha256IfExpected(data, expectedSha256Hex, out string actual))
            {
                string msg = "SHA-256 校验缺失或失败（expected=" + (expectedSha256Hex ?? "<missing>") + ", actual=" + actual + "），已拒绝安装 " + fileName;
                warnLog?.Invoke("[SLDataAPI] " + msg);
                return new ModuleDllInstallResult(moduleId, fileName, ModuleDllInstallStatus.ChecksumMismatch,
                    target, expectedSha256Hex ?? "", actual, msg);
            }

            Func<byte[], string, bool> validate = assemblyValidator ?? DefaultAssemblyValidator;
            if (!validate(data, OfficialModuleIds.AssemblyName(moduleId)))
                return Fail(moduleId, fileName, target, "下载文件不是合法的 " + OfficialModuleIds.AssemblyName(moduleId) + " 程序集。");

            Directory.CreateDirectory(dir);
            tmp = Path.Combine(dir, "." + fileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }

            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(tmp) ||
                !string.Equals(ComputeFileSha256Hex(tmp), actual, StringComparison.OrdinalIgnoreCase))
            {
                SafeDelete(tmp);
                return Fail(moduleId, fileName, target, "临时文件在安装前被替换或校验不一致。");
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                SafeDelete(tmp);
                return new ModuleDllInstallResult(moduleId, fileName, ModuleDllInstallStatus.SkippedAlreadyPresent,
                    target, expectedSha256Hex ?? "", actual, "安装前发现模块已存在，跳过覆盖: " + fileName);
            }

            File.Move(tmp, target);
            tmp = "";
            string ok = "已安装模块 " + fileName + " (" + data.Length + " 字节, sha256=" + actual + ")";
            infoLog?.Invoke("[SLDataAPI] " + ok);
            return new ModuleDllInstallResult(moduleId, fileName, ModuleDllInstallStatus.Installed,
                target, expectedSha256Hex ?? "", actual, ok);
        }
        catch (Exception ex)
        {
            SafeDelete(tmp);
            if (!string.IsNullOrEmpty(target) && File.Exists(target) && !string.IsNullOrEmpty(tmp))
            {
                /* 目标若被本次失败写入则删除；Move 成功后 tmp 已清空 */
            }
            return Fail(moduleId, fileName, target, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            SafeDelete(tmp);
        }
    }

    public static bool DefaultAssemblyValidator(byte[] data, string expectedAsmName)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "sld_mod_" + Guid.NewGuid().ToString("N") + ".dll");
        try
        {
            File.WriteAllBytes(tmp, data);
            AssemblyName name = AssemblyName.GetAssemblyName(tmp);
            return string.Equals(name.Name, expectedAsmName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
        finally
        {
            SafeDelete(tmp);
        }
    }

    internal static JObject? SelectRelease(byte[] jsonBytes, string currentVersion, string? informationalVersion, out string error)
    {
        error = "";
        string json = Encoding.UTF8.GetString(jsonBytes ?? Array.Empty<byte>()).Trim().TrimStart('\uFEFF');
        JArray arr;
        try
        {
            JToken token = JToken.Parse(json);
            if (token is JArray a) arr = a;
            else if (token is JObject o) arr = new JArray(o);
            else
            {
                error = "Release JSON 格式非法";
                return null;
            }
        }
        catch (Exception ex)
        {
            error = "Release JSON 解析失败: " + ex.Message;
            return null;
        }

        string ver = (currentVersion ?? "").Trim().TrimStart('v', 'V');
        string info = (informationalVersion ?? "").Trim();
        JObject? versionMatch = null;
        JObject? moduleMatch = null;
        foreach (JToken item in arr)
        {
            if (item is not JObject obj)
                continue;
            if (obj["draft"]?.Type == JTokenType.Boolean && obj["draft"]!.Value<bool>())
                continue;
            string tag = obj["tag_name"]?.ToString() ?? "";
            bool hasModules = ReleaseHasModuleAssets(obj);
            if (hasModules && moduleMatch == null)
                moduleMatch = obj;
            if (TagMatchesVersion(tag, ver, info) && hasModules)
                return obj;
            if (TagMatchesVersion(tag, ver, info) && versionMatch == null)
                versionMatch = obj;
        }

        if (versionMatch != null)
            return versionMatch;
        if (moduleMatch != null)
            return moduleMatch;

        error = "未找到包含仓内模块资产的匹配 Release";
        return null;
    }

    internal static bool TagMatchesVersion(string tag, string version, string informational)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return false;
        string t = tag.Trim().TrimStart('v', 'V');
        if (!string.IsNullOrWhiteSpace(informational) &&
            t.StartsWith(informational.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.IsNullOrWhiteSpace(version))
            return false;
        return t.StartsWith(version, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryParseSha256Sums(string? content, string targetFileName, out string hexLower)
    {
        hexLower = "";
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(targetFileName))
            return false;

        foreach (string raw in content!.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length < 66 || line[0] == '#')
                continue;
            string hash = line.Substring(0, 64);
            if (!IsSha256Hex(hash) || !char.IsWhiteSpace(line[64]))
                continue;
            string name = line.Substring(64).Trim();
            if (name.StartsWith("*", StringComparison.Ordinal)) name = name.Substring(1);
            if (name.StartsWith("./", StringComparison.Ordinal) || name.StartsWith(".\\", StringComparison.Ordinal))
                name = name.Substring(2);
            if (string.Equals(name, targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                hexLower = hash.ToLowerInvariant();
                return true;
            }
        }
        return false;
    }

    private static bool ReleaseHasModuleAssets(JObject release)
    {
        if (FindAsset(release, ModulePackFileName) != null)
            return true;
        foreach (string id in OfficialModuleIds.All)
        {
            if (FindAsset(release, OfficialModuleIds.DllFileName(id)) != null)
                return true;
        }
        return false;
    }

    private static bool TryResolveExpectedSha256(JObject? asset, string? sumsText, string fileName, out string hex, out string error)
    {
        hex = "";
        error = "";
        if (asset != null && UpdateCheckLogic.TryExtractAssetSha256(asset, out hex))
            return true;
        if (!string.IsNullOrWhiteSpace(sumsText) && TryParseSha256Sums(sumsText, fileName, out hex))
            return true;
        error = "缺少 " + fileName + " 的 SHA-256（digest 或 SHA256SUMS.txt），拒绝安装未经校验的模块。";
        return false;
    }

    private static async Task<string?> TryLoadSha256SumsAsync(HttpClient client, JObject release, CancellationToken ct)
    {
        JObject? sums = FindAsset(release, "SHA256SUMS.txt") ?? FindAsset(release, "SHA256SUMS");
        if (sums == null)
            return null;
        string url = sums["browser_download_url"]?.ToString()?.Trim() ?? "";
        var dl = await DownloadBoundedAsync(client, url, MaxChecksumFileBytes, false, ct).ConfigureAwait(false);
        return dl.Ok ? Encoding.UTF8.GetString(dl.Data).TrimStart('\uFEFF') : null;
    }

    private static bool TryExtractDllFromPack(byte[] pack, string fileName, out byte[]? data, out string error)
    {
        data = null;
        error = "";
        try
        {
            using var ms = new MemoryStream(pack, writable: false);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string name = entry.Name;
                if (!string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (entry.FullName.IndexOf("..", StringComparison.Ordinal) >= 0)
                {
                    error = "模块包包含非法路径，已拒绝解压。";
                    return false;
                }
                if (entry.Length <= 0 || entry.Length > MaxDllBytes)
                {
                    error = "模块包内 " + fileName + " 大小非法。";
                    return false;
                }
                using Stream s = entry.Open();
                using var outMs = new MemoryStream();
                s.CopyTo(outMs);
                data = outMs.ToArray();
                return data.Length > 0;
            }
            error = "模块包中未找到 " + fileName;
            return false;
        }
        catch (Exception ex)
        {
            error = "模块包解压失败: " + ex.Message;
            return false;
        }
    }

    private static JObject? FindAsset(JObject release, string fileName)
    {
        if (release["assets"] is not JArray assets)
            return null;
        foreach (JToken t in assets)
        {
            if (t is JObject obj && string.Equals(obj["name"]?.ToString(), fileName, StringComparison.OrdinalIgnoreCase))
                return obj;
        }
        return null;
    }

    private static HttpClient CreateClient(HttpMessageHandler? handler)
    {
        var client = handler == null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, true)
            : new HttpClient(handler, disposeHandler: false);
        client.Timeout = DefaultTimeout;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    private static async Task<(bool Ok, byte[] Data, string Error)> DownloadBoundedAsync(
        HttpClient client, string url, int maxBytes, bool acceptGitHubJson, CancellationToken ct)
    {
        string currentUrl = url;
        for (int hop = 0; ; hop++)
        {
            if (!SettingToolFetcher.ValidateAllowedDownloadUrl(currentUrl, out string reason))
                return (false, Array.Empty<byte>(), "下载地址未通过安全校验（" + reason + "）");

            var uri = new Uri(currentUrl, UriKind.Absolute);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (acceptGitHubJson)
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 || (code is >= 300 and < 400 && resp.Headers.Location != null))
            {
                if (hop >= SettingToolFetcher.MaxRedirects)
                    return (false, Array.Empty<byte>(), "重定向次数超过上限");
                Uri? loc = resp.Headers.Location;
                if (loc == null)
                    return (false, Array.Empty<byte>(), "重定向缺少 Location");
                try { currentUrl = (loc.IsAbsoluteUri ? loc : new Uri(uri, loc)).AbsoluteUri; }
                catch { return (false, Array.Empty<byte>(), "重定向地址非法"); }
                continue;
            }

            if (!resp.IsSuccessStatusCode)
                return (false, Array.Empty<byte>(), "HTTP " + code);

            long? contentLen = resp.Content.Headers.ContentLength;
            if (contentLen.HasValue && contentLen.Value > maxBytes)
                return (false, Array.Empty<byte>(), "响应超过上限 " + maxBytes + " 字节");

            using Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buf = new byte[8192];
            long total = 0;
            while (true)
            {
                int n = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n <= 0) break;
                total += n;
                if (total > maxBytes)
                    return (false, Array.Empty<byte>(), "下载超过上限 " + maxBytes + " 字节");
                ms.Write(buf, 0, n);
            }
            return (true, ms.ToArray(), "");
        }
    }

    private static string ComputeFileSha256Hex(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha = System.Security.Cryptography.SHA256.Create();
        byte[] hash = sha.ComputeHash(fs);
        var sb = new StringBuilder(hash.Length * 2);
        for (int i = 0; i < hash.Length; i++)
            sb.Append(hash[i].ToString("x2"));
        return sb.ToString();
    }

    private static bool IsSha256Hex(string s)
    {
        if (s.Length != 64) return false;
        for (int i = 0; i < 64; i++)
        {
            char c = s[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        }
        return true;
    }

    private static ModuleDllInstallResult Fail(string moduleId, string fileName, string target, string message) =>
        new(moduleId, fileName, ModuleDllInstallStatus.Failed, target, "", "", message);

    private static void SafeDelete(string? path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
