// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>插件 DLL 校验与替换结果。</summary>
public enum PluginDllInstallStatus
{
    Installed,
    SkippedIdentical,
    Failed,
}

/// <summary>GitHub latest 评估结果（无网络、无 LabAPI）。</summary>
public enum UpdateCheckOutcome
{
    UpToDate,
    PreReleaseSkipped,
    UpdateAvailable,
    Failed,
}

/// <summary>磁盘文件强名称验签结果（真验签，非公钥令牌元数据）。</summary>
public enum StrongNameVerifyStatus
{
    /// <summary>签名有效且已强制验证。</summary>
    Verified,
    /// <summary>文件缺失、损坏或签名无效。</summary>
    Invalid,
    /// <summary>原生验签 API 不可用（非 Windows / mscoree 缺失等）。</summary>
    Unavailable,
}

/// <summary>自动安装前签名闸门决策（令牌快筛 + 真验签）。</summary>
public enum AutoInstallSignatureDecision
{
    Allow,
    RefuseUnsignedCurrent,
    RefuseTokenMismatch,
    RefuseNotOfficialToken,
    RefuseSignatureInvalid,
    RefuseVerifyUnavailable,
}

/// <summary>
/// 更新检查的纯逻辑：状态文件、是否到期、解析 GitHub latest JSON / 版本 tag。
/// 无 Unity / LabAPI 依赖，可供单元测试直接链接。
/// </summary>
public static class UpdateCheckLogic
{
    public const string StateFileName = "update_check_state.json";
    public const int DefaultIntervalHours = 72;

    /// <summary>下载 DLL 字节上限（5 MiB），防止异常/恶意超大文件引发内存膨胀。</summary>
    public const int MaxDllBytes = 5 * 1024 * 1024;

    /// <summary>SCP:SL 15.0 专用发布资产文件名。</summary>
    public const string Sl15AssetFileName = "SLDataAPI-15.dll";

    /// <summary>正式发布构建的公钥令牌（与 SECURITY.md / key.snk 一致）。</summary>
    public const string ExpectedPublicKeyTokenHex = "3ec73bb20070fa9c";

    private static readonly Regex PreReleaseSegmentRegex = new Regex(
        @"^(?:beta|alpha|preview|pre|prerelease|rc|dev|nightly|canary|snapshot)\d*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>同三位版本号下的正式 patch 渠道标记（非预发布）：如 2.6.2-patch。</summary>
    private static readonly Regex PatchSegmentRegex = new Regex(
        @"^patch\d*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LastCheckJson = new Regex(
        @"""last_check_utc""\s*:\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string StatePath(string? configDir)
    {
        if (string.IsNullOrWhiteSpace(configDir))
            return "";
        return Path.Combine(configDir, StateFileName);
    }

    /// <summary>
    /// interval ≤ 0：每次询问都到期（仅启动检查、不周期）。
    /// lastCheck 为空：到期（首次 / 无状态文件）。
    /// </summary>
    public static bool IsDue(DateTime? lastCheckUtc, DateTime nowUtc, TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
            return true;
        if (!lastCheckUtc.HasValue)
            return true;
        return nowUtc >= lastCheckUtc.Value.ToUniversalTime() + interval;
    }

    public static TimeSpan DelayUntilDue(DateTime? lastCheckUtc, DateTime nowUtc, TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero || !lastCheckUtc.HasValue)
            return TimeSpan.Zero;
        TimeSpan remain = lastCheckUtc.Value.ToUniversalTime() + interval - nowUtc.ToUniversalTime();
        return remain > TimeSpan.Zero ? remain : TimeSpan.Zero;
    }

    public static TimeSpan IntervalFromHours(int hours)
    {
        if (hours <= 0)
            return TimeSpan.Zero;
        if (hours > 24 * 365)
            hours = 24 * 365;
        return TimeSpan.FromHours(hours);
    }

    public static DateTime? LoadLastCheckUtc(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            string text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var m = LastCheckJson.Match(text);
            string raw = m.Success ? m.Groups[1].Value : text.Trim();
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
                return utc;
        }
        catch
        {
            /* 损坏则视为无状态，下次会再查 */
        }
        return null;
    }

    public static bool TrySaveLastCheckUtc(string? path, DateTime utc)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string stamp = utc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            File.WriteAllText(path, "{\"last_check_utc\":\"" + stamp + "\"}", Encoding.UTF8);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsDueFromFile(string? path, DateTime nowUtc, TimeSpan interval) =>
        IsDue(LoadLastCheckUtc(path), nowUtc, interval);

    /// <summary>当前程序集公钥令牌是否为非空强名称。</summary>
    public static bool IsSignedPublicKeyToken(byte[]? token) =>
        token != null && token.Length > 0;

    /// <summary>
    /// 历史辅助：仅表示当前程序集是否未强签名。
    /// 自动安装闸门已改为允许「未签名当前 → 正式已签名入站」引导升级；请用 <see cref="DecideAutoInstallSignature"/>。
    /// </summary>
    public static bool ShouldRefuseAutoInstallBecauseUnsigned(byte[]? currentPublicKeyToken) =>
        !IsSignedPublicKeyToken(currentPublicKeyToken);

    /// <summary>已签名构建要求新文件令牌与当前一致。</summary>
    public static bool PublicKeyTokensMatch(byte[]? current, byte[]? incoming) =>
        IsSignedPublicKeyToken(current) &&
        IsSignedPublicKeyToken(incoming) &&
        current!.SequenceEqual(incoming!);

    /// <summary>令牌是否为正式发布公钥令牌（<see cref="ExpectedPublicKeyTokenHex"/>）。</summary>
    public static bool MatchesExpectedPublicKeyToken(byte[]? token)
    {
        if (!IsSignedPublicKeyToken(token))
            return false;
        byte[]? expected = TryParsePublicKeyTokenHex(ExpectedPublicKeyTokenHex);
        return expected != null && token!.SequenceEqual(expected);
    }

    /// <summary>解析 16 位小写/大写十六进制公钥令牌；非法则 null。</summary>
    public static byte[]? TryParsePublicKeyTokenHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 16)
            return null;
        var bytes = new byte[8];
        for (int i = 0; i < 8; i++)
        {
            if (!byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out bytes[i]))
                return null;
        }
        return bytes;
    }

    /// <summary>
    /// 自动安装签名闸门：入站必须是正式发布令牌 + StrongName 真验签（fail-closed）。
    /// 当前未签名时允许引导升级到已验签正式包（不校验当前文件签名、不要求令牌一致）。
    /// 当前已签名时仍要求令牌一致，并对当前磁盘插件文件验签（<paramref name="currentFileVerify"/> 为 null 则跳过该项）。
    /// </summary>
    public static AutoInstallSignatureDecision DecideAutoInstallSignature(
        byte[]? currentToken,
        byte[]? incomingToken,
        StrongNameVerifyStatus incomingVerify,
        StrongNameVerifyStatus? currentFileVerify = null)
    {
        if (!MatchesExpectedPublicKeyToken(incomingToken))
            return AutoInstallSignatureDecision.RefuseNotOfficialToken;

        if (incomingVerify == StrongNameVerifyStatus.Unavailable)
            return AutoInstallSignatureDecision.RefuseVerifyUnavailable;
        if (incomingVerify != StrongNameVerifyStatus.Verified)
            return AutoInstallSignatureDecision.RefuseSignatureInvalid;

        // 未签名当前 → 正式已签名入站：引导升级，只验入站
        if (!IsSignedPublicKeyToken(currentToken))
            return AutoInstallSignatureDecision.Allow;

        if (!PublicKeyTokensMatch(currentToken, incomingToken))
            return AutoInstallSignatureDecision.RefuseTokenMismatch;

        if (currentFileVerify == StrongNameVerifyStatus.Unavailable)
            return AutoInstallSignatureDecision.RefuseVerifyUnavailable;
        if (currentFileVerify.HasValue && currentFileVerify.Value != StrongNameVerifyStatus.Verified)
            return AutoInstallSignatureDecision.RefuseSignatureInvalid;

        return AutoInstallSignatureDecision.Allow;
    }

    /// <summary>评估 GitHub /releases/latest JSON。detail 不含机密。</summary>
    /// <param name="currentIsPreRelease">当前运行的是预发布构建（如 2.6.2-preview）时为 true：同版本号的正式版（2.6.2）也视为更新。</param>
    /// <param name="currentIsPatch">当前已是同号 patch 构建（如 2.6.2-patch）时为 true：同版本号的 patch Latest 不再提示。</param>
    public static UpdateCheckOutcome EvaluateLatestRelease(string? json, Version current, out Version? remote, out string detail,
        bool currentIsPreRelease = false, bool currentIsPatch = false)
    {
        remote = null;
        detail = "";
        if (string.IsNullOrWhiteSpace(json))
        {
            detail = "响应为空";
            return UpdateCheckOutcome.Failed;
        }

        JObject obj;
        try
        {
            obj = JObject.Parse(json);
        }
        catch (Exception ex)
        {
            detail = "JSON 解析失败: " + ex.Message;
            return UpdateCheckOutcome.Failed;
        }

        string tag = obj["tag_name"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(tag))
        {
            detail = "缺少 tag_name";
            return UpdateCheckOutcome.Failed;
        }

        if (obj["prerelease"]?.Value<bool>() == true || obj["draft"]?.Value<bool>() == true ||
            IsPreReleaseTag(tag))
        {
            detail = tag;
            return UpdateCheckOutcome.PreReleaseSkipped;
        }

        if (!TryParseVersion(tag, out var parsed))
        {
            detail = "无法解析版本: " + tag;
            return UpdateCheckOutcome.Failed;
        }

        remote = parsed;
        bool remoteIsPatch = IsPatchTag(tag);
        // 同三位版本号：preview→正式、正式→patch 视为更新；已是 patch 则同号 patch 不再提示。
        bool sameVersionStillNewer =
            parsed == current &&
            ((currentIsPreRelease && !remoteIsPatch) || (remoteIsPatch && !currentIsPatch));
        if (parsed < current || (parsed == current && !sameVersionStillNewer))
        {
            detail = tag;
            return UpdateCheckOutcome.UpToDate;
        }

        detail = tag;
        return UpdateCheckOutcome.UpdateAvailable;
    }

    /// <summary>tag 是否为预发布版本：按 -_. 分段，任一段命中预发布标识词即判定。</summary>
    public static bool IsPreReleaseTag(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return false;
        foreach (string seg in tag.Split('-', '_', '.'))
        {
            if (PreReleaseSegmentRegex.IsMatch(seg))
                return true;
        }
        return false;
    }

    /// <summary>InformationalVersion（如 "2.6.2-preview CODENAME"）是否标记为预发布：按空格与 -_.+ 分段判定。</summary>
    public static bool IsPreReleaseInformationalVersion(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return false;
        foreach (string seg in informational!.Split(new[] { ' ', '-', '_', '.', '+' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (PreReleaseSegmentRegex.IsMatch(seg))
                return true;
        }
        return false;
    }

    /// <summary>tag 是否为同号正式 patch（如 v2.6.2-patch_Holiday26）；patch 不是预发布。</summary>
    public static bool IsPatchTag(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return false;
        foreach (string seg in tag.Split('-', '_', '.'))
        {
            if (PatchSegmentRegex.IsMatch(seg))
                return true;
        }
        return false;
    }

    /// <summary>InformationalVersion（如 "2.6.2-patch Holiday26"）是否标记为 patch 渠道。</summary>
    public static bool IsPatchInformationalVersion(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return false;
        foreach (string seg in informational!.Split(new[] { ' ', '-', '_', '.', '+' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (PatchSegmentRegex.IsMatch(seg))
                return true;
        }
        return false;
    }

    /// <summary>容错解析版本号：支持 v2.1.0 / 2.1.0 等。预发布 tag 不解析。</summary>
    public static bool TryParseVersion(string tag, out Version version) =>
        TryParseVersion(tag, allowPreRelease: false, out version);

    /// <summary>
    /// 容错解析三位版本号：支持 v2.6.3_Saluton / v2.6.4-preview_Profundis / v2.6.4 等。
    /// allowPreRelease=false 时拒绝预发布 tag（常规稳定版更新通道）；true 仅用于 15.0 兼容恢复路径。
    /// </summary>
    public static bool TryParseVersion(string tag, bool allowPreRelease, out Version version)
    {
        version = null!;
        if (string.IsNullOrEmpty(tag)) return false;
        if (!allowPreRelease && IsPreReleaseTag(tag)) return false;
        var m = Regex.Match(tag, @"(\d+)\.(\d+)\.(\d+)");
        if (!m.Success || !Version.TryParse(m.Value, out var parsed))
            return false;
        version = parsed;
        return true;
    }

    /// <summary>
    /// 从单个 GitHub Release JSON 中按名称选择 DLL 资产下载链接：
    /// preferSl15Asset=true 时优先匹配 SLDataAPI-15.dll，未命中再回退到 defaultDllFile（SLDataAPI.dll）。
    /// </summary>
    public static string? TrySelectReleaseAssetUrl(
        JObject? release,
        string defaultDllFile,
        bool preferSl15Asset,
        out string pickedAssetName)
    {
        pickedAssetName = "";
        if (release == null)
            return null;

        if (preferSl15Asset)
        {
            string? sl15Url = FindAssetDownloadUrl(release, Sl15AssetFileName);
            if (!string.IsNullOrEmpty(sl15Url))
            {
                pickedAssetName = Sl15AssetFileName;
                return sl15Url;
            }
        }

        if (!string.IsNullOrWhiteSpace(defaultDllFile))
        {
            string? fallbackUrl = FindAssetDownloadUrl(release, defaultDllFile);
            if (!string.IsNullOrEmpty(fallbackUrl))
            {
                pickedAssetName = defaultDllFile;
                return fallbackUrl;
            }
        }

        return null;
    }

    internal static string? FindAssetDownloadUrl(JObject release, string assetFileName)
    {
        if (release["assets"] is not JArray assets)
            return null;

        foreach (JToken token in assets)
        {
            string? name = token["name"]?.ToString();
            if (!string.Equals(name, assetFileName, StringComparison.OrdinalIgnoreCase))
                continue;
            string? url = token["browser_download_url"]?.ToString();
            if (!string.IsNullOrWhiteSpace(url))
                return url;
        }
        return null;
    }

    /// <summary>计算内存字节数组的 SHA-256 摘要。</summary>
    public static byte[] ComputeSha256(byte[] data)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(data);
    }

    /// <summary>计算磁盘文件的 SHA-256 摘要；文件不存在或读取失败返回 null。</summary>
    public static byte[]? TryComputeFileSha256(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            using var sha = SHA256.Create();
            using var fs = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return sha.ComputeHash(fs);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>比较待写入字节与现有磁盘文件的 SHA-256 是否完全一致。</summary>
    public static bool IsSameFileSha256(byte[]? incomingData, string? existingFilePath)
    {
        if (incomingData == null || incomingData.Length == 0)
            return false;
        byte[]? existingHash = TryComputeFileSha256(existingFilePath);
        if (existingHash == null)
            return false;
        byte[] incomingHash = ComputeSha256(incomingData);
        return existingHash.SequenceEqual(incomingHash);
    }

    /// <summary>流式下载资产并强制限制字节上限（防恶意超大文件引发内存膨胀）。</summary>
    internal static async Task<byte[]?> DownloadDllBoundedAsync(
        HttpClient http,
        string url,
        int maxBytes,
        Action<string> logWarn,
        CancellationToken ct = default)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            logWarn($"[SLDataAPI] 下载失败: HTTP {(int)resp.StatusCode}，放弃自动更新。");
            return null;
        }

        using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        while (true)
        {
            int n = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
            if (total > maxBytes)
            {
                logWarn($"[SLDataAPI] 下载文件超过上限 {maxBytes} 字节（已读取 {total}），放弃自动更新。");
                return null;
            }
            ms.Write(buffer, 0, n);
        }

        byte[] data = ms.ToArray();
        if (data.Length <= 0)
        {
            logWarn("[SLDataAPI] 下载文件为空，放弃自动更新。");
            return null;
        }
        return data;
    }

    /// <summary>
    /// 安全校验下载的 DLL 并通过 <c>.tmp</c> 原子替换目标文件（旧版备份为 <c>.bak</c>）。
    /// 校验项：可选 SHA-256 一致跳过 + 合法 .NET 程序集 + 程序集名一致 + 正式公钥令牌 + StrongName 真验签。
    /// </summary>
    internal static PluginDllInstallStatus VerifyAndInstallPluginDll(
        byte[] data,
        string selfPath,
        string targetPath,
        string expectedAsmName,
        byte[]? currentPublicKeyToken,
        bool skipIfSameSha256,
        Action<string> logWarn)
    {
        if (data == null || data.Length == 0)
        {
            logWarn("[SLDataAPI] 下载文件为空，放弃自动更新。");
            return PluginDllInstallStatus.Failed;
        }

        if (skipIfSameSha256 && IsSameFileSha256(data, selfPath))
            return PluginDllInstallStatus.SkippedIdentical;

        string tmp = targetPath + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, data);
        }
        catch (Exception ex)
        {
            logWarn($"[SLDataAPI] 写入临时文件失败: {ex.Message}，放弃自动更新。");
            SafeDeleteFile(tmp);
            return PluginDllInstallStatus.Failed;
        }

        AssemblyName newName;
        try
        {
            newName = AssemblyName.GetAssemblyName(tmp);
        }
        catch
        {
            logWarn("[SLDataAPI] 下载文件不是合法程序集，已删除并放弃自动更新。");
            SafeDeleteFile(tmp);
            return PluginDllInstallStatus.Failed;
        }

        if (!string.Equals(newName.Name, expectedAsmName, StringComparison.OrdinalIgnoreCase))
        {
            logWarn($"[SLDataAPI] 下载程序集名称 {newName.Name} 与自身不一致，已删除并放弃。");
            SafeDeleteFile(tmp);
            return PluginDllInstallStatus.Failed;
        }

        // 入站：正式发布令牌 + StrongName 真验签；当前未签名允许引导升级，已签名则令牌一致并验当前文件
        byte[]? newToken = newName.GetPublicKeyToken();
        var incomingVerify = StrongNameVerifier.VerifyFile(tmp);
        StrongNameVerifyStatus? currentVerify = IsSignedPublicKeyToken(currentPublicKeyToken)
            ? StrongNameVerifier.VerifyFile(selfPath)
            : null;
        var decision = DecideAutoInstallSignature(
            currentPublicKeyToken, newToken, incomingVerify, currentVerify);
        if (decision != AutoInstallSignatureDecision.Allow)
        {
            logWarn(SignatureRefuseMessage(decision));
            SafeDeleteFile(tmp);
            return PluginDllInstallStatus.Failed;
        }

        // 原子替换（LabAPI 从字节加载插件，文件通常不占用；旧版备份为 .bak）
        try
        {
            if (File.Exists(targetPath))
            {
                try
                {
                    File.Replace(tmp, targetPath, targetPath + ".bak");
                }
                catch
                {
                    File.Copy(targetPath, targetPath + ".bak", overwrite: true);
                    File.Copy(tmp, targetPath, overwrite: true);
                    SafeDeleteFile(tmp);
                }
            }
            else
            {
                File.Move(tmp, targetPath);
            }
            return PluginDllInstallStatus.Installed;
        }
        catch (Exception ex)
        {
            string fileName = Path.GetFileName(targetPath);
            logWarn($"[SLDataAPI] 自动替换失败（文件可能被占用）: {ex.Message}。已保留 {fileName}.tmp，可手动替换。");
            return PluginDllInstallStatus.Failed;
        }
    }

    internal static string SignatureRefuseMessage(AutoInstallSignatureDecision decision) =>
        decision switch
        {
            AutoInstallSignatureDecision.RefuseUnsignedCurrent =>
                "[SLDataAPI] 签名校验未通过：当前未签名且入站不符合正式已签名要求，拒绝自动替换。",
            AutoInstallSignatureDecision.RefuseTokenMismatch =>
                "[SLDataAPI] 下载程序集公钥令牌与当前版本不一致（可能被篡改），拒绝自动替换。",
            AutoInstallSignatureDecision.RefuseNotOfficialToken =>
                "[SLDataAPI] 下载程序集公钥令牌不是正式发布令牌，拒绝自动替换。",
            AutoInstallSignatureDecision.RefuseSignatureInvalid =>
                "[SLDataAPI] 强名称验签失败（下载文件或当前插件文件签名无效），拒绝自动替换。",
            AutoInstallSignatureDecision.RefuseVerifyUnavailable =>
                "[SLDataAPI] 强名称验签 API 不可用，拒绝自动安装（fail-closed）。",
            _ =>
                "[SLDataAPI] 签名校验未通过，拒绝自动替换。",
        };

    private static void SafeDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
