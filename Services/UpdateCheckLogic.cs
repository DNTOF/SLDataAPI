// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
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

    /// <summary>Release 元数据 JSON 最大读取字节数（2 MiB）。</summary>
    public const int MaxReleaseJsonBytes = 2 * 1024 * 1024;

    /// <summary>自动更新下载最大手动重定向跳数。</summary>
    public const int MaxRedirects = 5;

    private static readonly System.Collections.Generic.HashSet<string> AllowedDownloadHosts =
        new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "api.github.com",
            "github.com",
            "raw.githubusercontent.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
            "codeload.github.com",
        };

    private const string GithubUserContentSuffix = ".githubusercontent.com";

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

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
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (IsReparsePointOrSymlink(path))
                return false;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string stamp = utc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            byte[] payload = Utf8NoBom.GetBytes("{\"last_check_utc\":\"" + stamp + "\"}");
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(payload, 0, payload.Length);
                fs.Flush(true);
            }
            if (IsReparsePointOrSymlink(path))
            {
                SafeDeleteFile(tmp);
                return false;
            }
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); }
                catch
                {
                    File.Copy(tmp, path, overwrite: true);
                    SafeDeleteFile(tmp);
                }
            }
            else
            {
                File.Move(tmp, path);
            }
            return true;
        }
        catch
        {
            SafeDeleteFile(tmp);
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

        JToken? tagToken = obj["tag_name"];
        if (tagToken == null || tagToken.Type != JTokenType.String)
        {
            detail = "缺少 tag_name";
            return UpdateCheckOutcome.Failed;
        }
        string tag = tagToken.Value<string>() ?? "";
        if (string.IsNullOrWhiteSpace(tag))
        {
            detail = "缺少 tag_name";
            return UpdateCheckOutcome.Failed;
        }

        if (!TryReadOptionalBool(obj, "prerelease", out bool isPrerelease) ||
            !TryReadOptionalBool(obj, "draft", out bool isDraft))
        {
            detail = "Release 元数据 prerelease/draft 字段格式非法";
            return UpdateCheckOutcome.Failed;
        }

        if (isPrerelease || isDraft || IsPreReleaseTag(tag))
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
        int cmp = CompareVersions(parsed, current);
        bool remoteIsPatch = IsPatchTag(tag);
        // 同版本号：preview→正式、正式→patch 视为更新；已是 patch 则同号 patch 不再提示。
        bool sameVersionStillNewer =
            cmp == 0 &&
            ((currentIsPreRelease && !remoteIsPatch) || (remoteIsPatch && !currentIsPatch));
        if (cmp < 0 || (cmp == 0 && !sameVersionStillNewer))
        {
            detail = tag;
            return UpdateCheckOutcome.UpToDate;
        }

        detail = tag;
        return UpdateCheckOutcome.UpdateAvailable;
    }

    /// <summary>
    /// 规整比较两个版本号（将缺失的 Build / Revision=-1 视作 0），消除 <c>2.6.5</c> 与 <c>2.6.5.0</c> 不相等的问题。
    /// </summary>
    public static int CompareVersions(Version? a, Version? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;

        int c = a.Major.CompareTo(b.Major);
        if (c != 0) return c;
        c = a.Minor.CompareTo(b.Minor);
        if (c != 0) return c;
        int ab = a.Build < 0 ? 0 : a.Build;
        int bb = b.Build < 0 ? 0 : b.Build;
        c = ab.CompareTo(bb);
        if (c != 0) return c;
        int ar = a.Revision < 0 ? 0 : a.Revision;
        int br = b.Revision < 0 ? 0 : b.Revision;
        return ar.CompareTo(br);
    }

    private static bool TryReadOptionalBool(JObject obj, string key, out bool value)
    {
        value = false;
        JToken? token = obj[key];
        if (token == null || token.Type == JTokenType.Null)
            return true;
        if (token.Type == JTokenType.Boolean)
        {
            value = token.Value<bool>();
            return true;
        }
        return false;
    }

    /// <summary>tag 是否为预发布版本：按 -_.+ 分段，任一段命中预发布标识词即判定。</summary>
    public static bool IsPreReleaseTag(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return false;
        foreach (string seg in tag.Split('-', '_', '.', '+'))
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
        foreach (string seg in tag.Split('-', '_', '.', '+'))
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

    /// <summary>容错解析版本号：支持 v2.1.0 / 2.1.0 / v2.6.5.1 等多段版本。预发布 tag 不解析。</summary>
    public static bool TryParseVersion(string tag, out Version version)
    {
        version = null!;
        if (string.IsNullOrEmpty(tag)) return false;
        if (IsPreReleaseTag(tag)) return false;
        var m = Regex.Match(tag, @"(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success || !Version.TryParse(m.Value, out var parsed))
            return false;
        version = parsed;
        return true;
    }

    /// <summary>校验自动更新下载地址：强制 HTTPS、无凭据/空白/控制字符、禁止 IP 字面量且必须在 GitHub Releases 白名单内。</summary>
    public static bool ValidateAllowedDownloadUrl(string? rawUrl, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            reason = "下载地址为空";
            return false;
        }

        string url = rawUrl!.Trim();
        for (int i = 0; i < url.Length; i++)
        {
            if (char.IsWhiteSpace(url[i]) || char.IsControl(url[i]))
            {
                reason = "下载地址包含空白或控制字符";
                return false;
            }
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            reason = "下载地址不是合法绝对 URL";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"仅允许 HTTPS 下载地址（实际为 {uri.Scheme}）";
            return false;
        }

        if (!uri.IsDefaultPort)
        {
            reason = $"下载地址仅允许默认 HTTPS 端口 443（实际为 {uri.Port}）";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            reason = "下载地址不允许包含凭据信息";
            return false;
        }

        string host = (uri.DnsSafeHost ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || System.Net.IPAddress.TryParse(host, out _))
        {
            reason = "下载地址主机名非法或为 IP 字面量";
            return false;
        }

        if (AllowedDownloadHosts.Contains(host) || IsValidGithubSubdomain(host))
            return true;

        reason = $"下载地址主机名不在 GitHub Releases 白名单内（{host}）";
        return false;
    }

    private static bool IsValidGithubSubdomain(string host)
    {
        if (!host.EndsWith(GithubUserContentSuffix, StringComparison.Ordinal))
            return false;
        string prefix = host.Substring(0, host.Length - GithubUserContentSuffix.Length);
        if (prefix.Length == 0)
            return false;

        foreach (string label in prefix.Split('.'))
        {
            if (label.Length == 0 || label.Length > 63 || !IsAsciiLowerAlNum(label[0]) || !IsAsciiLowerAlNum(label[label.Length - 1]))
                return false;
            for (int i = 0; i < label.Length; i++)
            {
                char c = label[i];
                if (!IsAsciiLowerAlNum(c) && c != '-')
                    return false;
            }
        }
        return true;
    }

    private static bool IsAsciiLowerAlNum(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

    internal static JObject? FindAsset(JObject? release, string assetFileName)
    {
        if (release == null || string.IsNullOrWhiteSpace(assetFileName))
            return null;
        if (release["assets"] is not JArray assets)
            return null;

        foreach (JToken token in assets)
        {
            if (token is not JObject obj)
                continue;
            if (obj["name"]?.Type != JTokenType.String)
                continue;
            string? name = obj["name"]!.Value<string>();
            if (string.Equals(name, assetFileName, StringComparison.OrdinalIgnoreCase))
                return obj;
        }
        return null;
    }

    internal static string? FindAssetDownloadUrl(JObject? release, string assetFileName)
    {
        JObject? asset = FindAsset(release, assetFileName);
        if (asset == null || asset["browser_download_url"]?.Type != JTokenType.String)
            return null;
        string? url = asset["browser_download_url"]!.Value<string>()?.Trim();
        return string.IsNullOrWhiteSpace(url) ? null : url;
    }

    /// <summary>
    /// 强制解析 GitHub Release 资产的 <c>digest</c>（形如 <c>sha256:&lt;64位十六进制&gt;</c>）：
    /// 缺失、null、空串或格式非法一律返回 false（fail-closed 拒绝安装）。
    /// </summary>
    public static bool TryExtractAssetSha256(JObject? asset, out string expectedSha256Hex)
    {
        expectedSha256Hex = "";
        if (asset == null)
            return false;
        JToken? token = asset["digest"];
        if (token == null || token.Type != JTokenType.String)
            return false;

        string raw = (token.Value<string>() ?? "").Trim();
        if (raw.Length == 0)
            return false;

        const string prefix = "sha256:";
        if (!raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        string hex = raw.Substring(prefix.Length).Trim();
        if (!IsValidSha256Hex(hex))
            return false;

        expectedSha256Hex = hex.ToLowerInvariant();
        return true;
    }

    /// <summary>计算字节数组的 SHA-256（小写 64 位十六进制）。</summary>
    public static string ComputeSha256Hex(byte[] data)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        using var sha = System.Security.Cryptography.SHA256.Create();
        byte[] hash = sha.ComputeHash(data);
        var sb = new StringBuilder(hash.Length * 2);
        for (int i = 0; i < hash.Length; i++)
            sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>校验字节数组是否匹配期望的 64 位 SHA-256 十六进制摘要（缺失或格式非法一律 fail-closed 拒绝）。</summary>
    public static bool VerifySha256IfExpected(byte[] data, string? expectedSha256Hex, out string actualSha256Hex)
    {
        actualSha256Hex = data == null ? "" : ComputeSha256Hex(data);
        if (data == null || string.IsNullOrWhiteSpace(expectedSha256Hex))
            return false;
        string expected = expectedSha256Hex!.Trim();
        if (!IsValidSha256Hex(expected))
            return false;
        return string.Equals(actualSha256Hex, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidSha256Hex(string s)
    {
        if (s.Length != 64)
            return false;
        for (int i = 0; i < 64; i++)
        {
            char c = s[i];
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok)
                return false;
        }
        return true;
    }

    /// <summary>流式下载资产并强制校验 HTTPS/白名单主机、逐跳重定向（最多 5 跳）与字节上限。</summary>
    internal static async Task<byte[]?> DownloadDllBoundedAsync(
        HttpClient http,
        string url,
        int maxBytes,
        Action<string> logWarn,
        CancellationToken ct = default)
    {
        if (maxBytes <= 0)
        {
            logWarn("[SLDataAPI] 下载上限配置非法，放弃自动更新。");
            return null;
        }

        string currentUrl = url;
        for (int hop = 0; ; hop++)
        {
            if (!ValidateAllowedDownloadUrl(currentUrl, out string urlErr))
            {
                logWarn($"[SLDataAPI] 下载地址未通过安全校验（{urlErr}），放弃自动更新。");
                return null;
            }

            var uri = new Uri(currentUrl, UriKind.Absolute);
            using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 || (code is >= 300 and < 400 && resp.Headers.Location != null))
            {
                if (hop >= MaxRedirects)
                {
                    logWarn($"[SLDataAPI] 下载重定向次数超过上限（{MaxRedirects}），放弃自动更新。");
                    return null;
                }
                Uri? loc = resp.Headers.Location;
                if (loc == null)
                {
                    logWarn($"[SLDataAPI] 下载重定向缺少 Location 头（HTTP {code}），放弃自动更新。");
                    return null;
                }
                try { currentUrl = (loc.IsAbsoluteUri ? loc : new Uri(uri, loc)).AbsoluteUri; }
                catch
                {
                    logWarn($"[SLDataAPI] 下载重定向地址非法（HTTP {code}），放弃自动更新。");
                    return null;
                }
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                logWarn($"[SLDataAPI] 下载失败: HTTP {code}，放弃自动更新。");
                return null;
            }

            long? contentLen = resp.Content.Headers.ContentLength;
            if (contentLen.HasValue && contentLen.Value > maxBytes)
            {
                logWarn($"[SLDataAPI] 下载文件大小 {contentLen.Value} 超过上限 {maxBytes} 字节，放弃自动更新。");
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
            if (contentLen.HasValue && total != contentLen.Value)
            {
                logWarn($"[SLDataAPI] 下载不完整或被中断（预期 {contentLen.Value} 字节，实际 {total} 字节），放弃自动更新。");
                return null;
            }
            return data;
        }
    }

    /// <summary>校验目标 DLL 路径合法性（防空路径、目录占用、非 .dll 或路径穿越片段）。</summary>
    internal static bool IsSafePluginTargetPath(string? targetPath, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(targetPath))
            return false;

        string raw = targetPath!.Trim();
        // 拒绝显式包含 '..' 路径穿越段
        string[] rawSegs = raw.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < rawSegs.Length; i++)
        {
            if (rawSegs[i] == "..")
                return false;
        }

        try { fullPath = Path.GetFullPath(raw); }
        catch { return false; }

        if (!fullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return false;
        if (Directory.Exists(fullPath))
            return false;

        string fileName = Path.GetFileName(fullPath);
        return !string.IsNullOrWhiteSpace(fileName) &&
               !string.Equals(fileName, ".dll", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 安全校验下载的 DLL 并通过 <c>.tmp</c> 原子替换目标文件（旧版备份为 <c>.bak</c>，回退复制失败自动从 <c>.bak</c> 回滚）。
    /// 校验项：路径安全 + 可选 SHA-256 摘要 + 合法 .NET 程序集 + 程序集名一致 + 正式公钥令牌 + StrongName 真验签。
    /// </summary>
    internal static PluginDllInstallStatus VerifyAndInstallPluginDll(
        byte[] data,
        string selfPath,
        string targetPath,
        string expectedAsmName,
        byte[]? currentPublicKeyToken,
        Action<string> logWarn,
        string? expectedSha256Hex = null)
    {
        if (data == null || data.Length == 0)
        {
            logWarn("[SLDataAPI] 下载文件为空，放弃自动更新。");
            return PluginDllInstallStatus.Failed;
        }

        if (!IsSafePluginTargetPath(targetPath, out string safeTargetPath))
        {
            logWarn("[SLDataAPI] 目标插件路径非法，放弃自动更新。");
            return PluginDllInstallStatus.Failed;
        }

        if (IsReparsePointOrSymlink(safeTargetPath))
        {
            logWarn("[SLDataAPI] 目标插件路径为符号链接或重解析点，拒绝自动更新。");
            return PluginDllInstallStatus.Failed;
        }

        if (!VerifySha256IfExpected(data, expectedSha256Hex, out string actualSha))
        {
            logWarn($"[SLDataAPI] 下载文件 SHA-256 校验缺失或失败（expected={expectedSha256Hex ?? "<missing>"}, actual={actualSha}），放弃自动更新。");
            return PluginDllInstallStatus.Failed;
        }

        string? targetDir = Path.GetDirectoryName(safeTargetPath);
        if (string.IsNullOrEmpty(targetDir) || IsReparsePointOrSymlink(targetDir!))
        {
            logWarn("[SLDataAPI] 插件目录不可用或为符号链接，放弃自动更新。");
            return PluginDllInstallStatus.Failed;
        }

        string tmp = Path.Combine(targetDir!, $".{Path.GetFileName(safeTargetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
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

        // 替换前再次校验临时文件未被篡改/替换为符号链接，防 TOCTOU
        if (IsReparsePointOrSymlink(tmp) || !VerifyTempFileSha256(tmp, actualSha))
        {
            logWarn("[SLDataAPI] 临时文件在安装前校验不一致或被替换，已删除并放弃自动更新。");
            SafeDeleteFile(tmp);
            return PluginDllInstallStatus.Failed;
        }

        // 原子替换（LabAPI 从字节加载插件，文件通常不占用；旧版备份为 .bak；回退复制失败时尽量从 .bak 回滚）
        string bakPath = safeTargetPath + ".bak";
        if (IsReparsePointOrSymlink(bakPath) || IsReparsePointOrSymlink(safeTargetPath))
        {
            logWarn("[SLDataAPI] 目标或备份路径为符号链接，已删除临时文件并放弃自动更新。");
            SafeDeleteFile(tmp);
            return PluginDllInstallStatus.Failed;
        }
        try
        {
            if (File.Exists(safeTargetPath))
            {
                try
                {
                    File.Replace(tmp, safeTargetPath, bakPath);
                }
                catch
                {
                    File.Copy(safeTargetPath, bakPath, overwrite: true);
                    try
                    {
                        File.Copy(tmp, safeTargetPath, overwrite: true);
                    }
                    catch
                    {
                        try
                        {
                            if (File.Exists(bakPath))
                                File.Copy(bakPath, safeTargetPath, overwrite: true);
                        }
                        catch { /* 回滚尽力而为 */ }
                        throw;
                    }
                    SafeDeleteFile(tmp);
                }
            }
            else
            {
                File.Move(tmp, safeTargetPath);
            }
            return PluginDllInstallStatus.Installed;
        }
        catch (Exception ex)
        {
            string fileName = Path.GetFileName(safeTargetPath);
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

    private static bool VerifyTempFileSha256(string filePath, string expectedLowerHex)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sha = System.Security.Cryptography.SHA256.Create();
            byte[] hash = sha.ComputeHash(fs);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return string.Equals(sb.ToString(), expectedLowerHex, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsReparsePointOrSymlink(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                try
                {
                    FileAttributes dangling = File.GetAttributes(path!);
                    return (dangling & FileAttributes.ReparsePoint) != 0;
                }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
            }
            FileAttributes attrs = File.GetAttributes(path!);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                return true;
#if NET6_0_OR_GREATER
            if (!string.IsNullOrEmpty(new FileInfo(path!).LinkTarget))
                return true;
#endif
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static void SafeDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
