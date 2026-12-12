// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>15.0 兼容恢复选出的远程发布候选资产。</summary>
public sealed class CompatReleaseCandidate
{
    public string TagName { get; }
    public Version? Version { get; }
    public string AssetName { get; }
    public string DownloadUrl { get; }
    public bool IsPreRelease { get; }
    public bool IsSl15Asset { get; }
    public DateTimeOffset? PublishedAtUtc { get; }

    public CompatReleaseCandidate(
        string tagName,
        Version? version,
        string assetName,
        string downloadUrl,
        bool isPreRelease,
        bool isSl15Asset,
        DateTimeOffset? publishedAtUtc = null)
    {
        TagName = tagName;
        Version = version;
        AssetName = assetName;
        DownloadUrl = downloadUrl;
        IsPreRelease = isPreRelease;
        IsSl15Asset = isSl15Asset;
        PublishedAtUtc = publishedAtUtc;
    }
}

/// <summary>15.0 兼容恢复强制更新的执行结果。</summary>
public enum CompatUpdateOutcome
{
    Updated,
    SkippedAlreadyTriggered,
    SkippedIdentical,
    NoCompatibleRelease,
    Failed,
}

/// <summary>
/// 【临时过渡模块】SCP:SL 15.0 兼容性恢复壳。
/// SCP:SL 15.0 将游戏主程序集从 Assembly-CSharp.dll 拆分迁移至 Northwood.SCPSL.dll，
/// MEC 迁移至 DigitalDust.dll（GameCore.Version 迁移至 Northwood.Versioning.dll），
/// Assembly-CSharp.dll 退化为空壳。本模块仅用于 14.2.x 编译产物在 15.0 上启动失败时，
/// 捕获程序集/类型加载异常并后台强制拉取最新的兼容版本覆盖磁盘 DLL（重启后生效）。
/// 正式发布 SCP:SL 15.0 原生构建后应整文件删除本模块并移除 Plugin.cs / UpdateChecker.cs 中的临时接入。
/// 无 LabAPI / 游戏 DLL 静态依赖，可供单元测试直接链接。
/// </summary>
public static class Sl15CompatRecovery
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/DNTOF/SLDataAPI/releases/latest";
    public const string ReleasesListApiUrl = "https://api.github.com/repos/DNTOF/SLDataAPI/releases?per_page=10";
    public const string DefaultAssetFileName = "SLDataAPI.dll";
    public const string Sl15AssetFileName = UpdateCheckLogic.Sl15AssetFileName;

    private const int MaxExceptionDepth = 16;
    private const int MaxExceptionNodes = 64;

    private static readonly Regex MecTokenRegex = new Regex(
        @"(?<![A-Za-z0-9_])MEC(?![A-Za-z0-9_])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Lazy<HttpClient> DefaultHttp = new Lazy<HttpClient>(() =>
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SLDataAPI-Updater");
        return client;
    });

    // 单进程仅触发一次（single-flight），避免反复重试刷 GitHub API
    private static int _triggered;

    /// <summary>
    /// 判断异常是否属于程序集/类型/成员加载类兼容性失败。
    /// 有界递归展开 TypeInitializationException / TargetInvocationException / AggregateException。
    /// </summary>
    public static bool IsCompatFailure(Exception? ex)
    {
        if (ex == null)
            return false;

        int visited = 0;
        return IsCompatFailureCore(ex, depth: 0, ref visited);
    }

    private static bool IsCompatFailureCore(Exception ex, int depth, ref int visited)
    {
        if (visited >= MaxExceptionNodes)
            return false;
        visited++;

        if (ex is FileNotFoundException
            or FileLoadException
            or TypeLoadException
            or MissingMethodException
            or MissingFieldException
            or MissingMemberException
            or BadImageFormatException
            or ReflectionTypeLoadException)
        {
            return true;
        }

        if (depth >= MaxExceptionDepth)
            return false;

        if (ex is AggregateException agg)
        {
            var inners = agg.InnerExceptions;
            if (inners != null && inners.Count > 0)
            {
                for (int i = 0; i < inners.Count; i++)
                {
                    Exception? inner = inners[i];
                    if (inner != null && IsCompatFailureCore(inner, depth + 1, ref visited))
                        return true;
                }
                return false;
            }
            return agg.InnerException != null &&
                   IsCompatFailureCore(agg.InnerException, depth + 1, ref visited);
        }

        if (ex is TypeInitializationException or TargetInvocationException)
        {
            return ex.InnerException != null &&
                   IsCompatFailureCore(ex.InnerException, depth + 1, ref visited);
        }

        return false;
    }

    /// <summary>
    /// 探测当前进程是否运行在 SCP:SL 15.0 运行时上（零 15.0 DLL 静态引用）：
    /// 1) 检查已加载程序集名是否含 Northwood.SCPSL 或 DigitalDust；
    /// 2) 跨已加载程序集反射读取 GameCore.Version.VersionString（是否以 "15." 开头）。
    /// </summary>
    public static bool Is15Runtime()
    {
        try
        {
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            if (Has15RuntimeAssemblyName(loaded.Select(GetAssemblyShortName)))
                return true;

            string? versionText = TryReadGameVersionString(loaded);
            if (IsVersion15String(versionText))
                return true;
        }
        catch
        {
            /* 探测失败按非 15.0 处理，绝不抛出 */
        }
        return false;
    }

    /// <summary>纯逻辑：程序集短名称集合中是否包含 SCP:SL 15.0 特征程序集。</summary>
    public static bool Has15RuntimeAssemblyName(IEnumerable<string?>? assemblyNames)
    {
        if (assemblyNames == null)
            return false;

        foreach (string? name in assemblyNames)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (string.Equals(name, "Northwood.SCPSL", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "DigitalDust", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>纯逻辑：游戏版本字符串是否表示 15.x。</summary>
    public static bool IsVersion15String(string? versionString)
    {
        if (string.IsNullOrWhiteSpace(versionString))
            return false;
        string trimmed = versionString!.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed.Substring(1);
        return trimmed.StartsWith("15.", StringComparison.Ordinal);
    }

    /// <summary>
    /// 检查异常链文本（含 FileName / TypeName / LoaderExceptions）是否提及旧版 Assembly-CSharp 或 MEC。
    /// </summary>
    public static bool MentionsLegacyGameAssembly(Exception? ex)
    {
        if (ex == null)
            return false;
        int visited = 0;
        return MentionsLegacyGameAssemblyCore(ex, depth: 0, ref visited);
    }

    private static bool MentionsLegacyGameAssemblyCore(Exception ex, int depth, ref int visited)
    {
        if (visited >= MaxExceptionNodes)
            return false;
        visited++;

        if (TextMentionsLegacyGameAssembly(ex.Message))
            return true;

        if (ex is FileNotFoundException fnf && TextMentionsLegacyGameAssembly(fnf.FileName))
            return true;
        if (ex is FileLoadException fl && TextMentionsLegacyGameAssembly(fl.FileName))
            return true;
        if (ex is TypeLoadException tl && TextMentionsLegacyGameAssembly(tl.TypeName))
            return true;
        if (ex is BadImageFormatException bif && TextMentionsLegacyGameAssembly(bif.FileName))
            return true;
        if (ex is TypeInitializationException ti && TextMentionsLegacyGameAssembly(ti.TypeName))
            return true;

        if (depth >= MaxExceptionDepth)
            return false;

        if (ex is ReflectionTypeLoadException rtle && rtle.LoaderExceptions != null)
        {
            for (int i = 0; i < rtle.LoaderExceptions.Length; i++)
            {
                Exception? le = rtle.LoaderExceptions[i];
                if (le != null && MentionsLegacyGameAssemblyCore(le, depth + 1, ref visited))
                    return true;
            }
        }

        if (ex is AggregateException agg)
        {
            var inners = agg.InnerExceptions;
            if (inners != null && inners.Count > 0)
            {
                for (int i = 0; i < inners.Count; i++)
                {
                    Exception? inner = inners[i];
                    if (inner != null && MentionsLegacyGameAssemblyCore(inner, depth + 1, ref visited))
                        return true;
                }
                return false;
            }
        }

        if (ex is TypeInitializationException or TargetInvocationException or AggregateException)
        {
            return ex.InnerException != null &&
                   MentionsLegacyGameAssemblyCore(ex.InnerException, depth + 1, ref visited);
        }

        return false;
    }

    internal static bool TextMentionsLegacyGameAssembly(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (text!.IndexOf("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        return MecTokenRegex.IsMatch(text);
    }

    /// <summary>
    /// 是否应触发 15.0 兼容恢复：属于兼容性加载异常，且（处于 15.0 运行时 或 异常提及 Assembly-CSharp / MEC）。
    /// </summary>
    public static bool ShouldTriggerRecovery(Exception? ex, bool is15Runtime)
    {
        if (!IsCompatFailure(ex))
            return false;
        return is15Runtime || MentionsLegacyGameAssembly(ex);
    }

    /// <summary>运行时便捷重载：自动探测是否处于 15.0 运行时。</summary>
    public static bool ShouldTriggerRecovery(Exception? ex) =>
        ShouldTriggerRecovery(ex, Is15Runtime());

    /// <summary>
    /// 纯逻辑：从已解析的 latest 与 releases 列表中选出兼容恢复下载目标。
    /// 规则：
    /// 1) 先检查 latest；若无兼容候选，再回退到 releaseList（跳过 draft，允许 prerelease）；
    /// 2) is15=true 时优先选 SLDataAPI-15.dll；否则仅当远程版本严格大于 currentVersion 时接受 SLDataAPI.dll
    ///    （绝不重复下载同版本 14.x 发布）；
    /// 3) is15=false 时不选 SLDataAPI-15.dll，仅当远程版本严格大于 currentVersion 时接受 SLDataAPI.dll；
    /// 4) 列表回退时选取最新候选（优先 15.0 专用资产，其次按版本号、正式版优先、发布时间与列表顺序排序）。
    /// </summary>
    public static CompatReleaseCandidate? SelectRecoveryCandidate(
        JObject? latestRelease,
        JArray? releaseList,
        Version currentVersion,
        bool is15)
    {
        if (currentVersion == null)
            throw new ArgumentNullException(nameof(currentVersion));

        CompatReleaseCandidate? fromLatest = TryPickFromSingleRelease(latestRelease, currentVersion, is15);
        if (fromLatest != null)
            return fromLatest;

        if (releaseList == null || releaseList.Count == 0)
            return null;

        CompatReleaseCandidate? best = null;
        int bestIndex = int.MaxValue;
        for (int i = 0; i < releaseList.Count; i++)
        {
            if (releaseList[i] is not JObject relObj)
                continue;

            CompatReleaseCandidate? candidate = TryPickFromSingleRelease(relObj, currentVersion, is15);
            if (candidate == null)
                continue;

            if (best == null || IsBetterCandidate(candidate, i, best, bestIndex))
            {
                best = candidate;
                bestIndex = i;
            }
        }

        return best;
    }

    /// <summary>从 JSON 文本解析并选择恢复候选（解析失败按 null 安全降级）。</summary>
    public static CompatReleaseCandidate? SelectRecoveryCandidateFromJson(
        string? latestJson,
        string? releaseListJson,
        Version currentVersion,
        bool is15)
    {
        JObject? latest = TryParseJObject(latestJson);
        JArray? list = TryParseJArray(releaseListJson);
        return SelectRecoveryCandidate(latest, list, currentVersion, is15);
    }

    /// <summary>评估单个 Release JSON 是否可作为兼容恢复目标。</summary>
    public static CompatReleaseCandidate? TryPickFromSingleRelease(
        JObject? release,
        Version currentVersion,
        bool is15)
    {
        if (release == null || currentVersion == null)
            return null;

        if (release["draft"]?.Value<bool>() == true)
            return null;

        string tag = release["tag_name"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(tag))
            return null;

        bool isPre = release["prerelease"]?.Value<bool>() == true || UpdateCheckLogic.IsPreReleaseTag(tag);
        Version? remoteVersion = UpdateCheckLogic.TryParseVersion(tag, allowPreRelease: true, out Version parsed)
            ? parsed
            : null;
        DateTimeOffset? publishedAt = TryParseTimestamp(release["published_at"]?.ToString())
                                      ?? TryParseTimestamp(release["created_at"]?.ToString());

        if (is15)
        {
            string? sl15Url = UpdateCheckLogic.FindAssetDownloadUrl(release, Sl15AssetFileName);
            if (!string.IsNullOrEmpty(sl15Url))
            {
                return new CompatReleaseCandidate(
                    tag, remoteVersion, Sl15AssetFileName, sl15Url!, isPre, isSl15Asset: true, publishedAt);
            }
        }

        // 回退到 SLDataAPI.dll：仅在远程版本严格高于当前版本时允许，绝不重复下载同版本 14.x
        if (remoteVersion != null && IsVersionGreater(remoteVersion, currentVersion))
        {
            string? stdUrl = UpdateCheckLogic.FindAssetDownloadUrl(release, DefaultAssetFileName);
            if (!string.IsNullOrEmpty(stdUrl))
            {
                return new CompatReleaseCandidate(
                    tag, remoteVersion, DefaultAssetFileName, stdUrl!, isPre, isSl15Asset: false, publishedAt);
            }
        }

        return null;
    }

    /// <summary>
    /// 在后台线程池单次触发强制兼容更新（单进程 single-flight，绝不阻塞启动线程，绝不向外抛异常）。
    /// 绕过 72 小时检查间隔与 auto_update_install=false，完整复用既有安全校验并增加 SHA-256 去重。
    /// </summary>
    public static void TriggerInBackground(
        Version current,
        string? selfPath,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null)
    {
        if (Interlocked.CompareExchange(ref _triggered, 1, 0) != 0)
            return;

        _ = Task.Run(() => ForceCompatibilityUpdateCoreAsync(
            current,
            selfPath,
            logWarn,
            logInfo,
            is15: true,
            httpClient: null,
            expectedAsmName: null,
            useCustomPublicKeyToken: false,
            customPublicKeyToken: null,
            ct: CancellationToken.None));
    }

    /// <summary>
    /// 异步执行强制兼容更新（在线程池运行，单进程 single-flight，绝不向外抛异常）。
    /// </summary>
    public static Task<CompatUpdateOutcome> ForceCompatibilityUpdateAsync(
        Version current,
        string? selfPath,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null,
        CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _triggered, 1, 0) != 0)
            return Task.FromResult(CompatUpdateOutcome.SkippedAlreadyTriggered);

        return Task.Run(() => ForceCompatibilityUpdateCoreAsync(
            current,
            selfPath,
            logWarn,
            logInfo,
            is15: true,
            httpClient: null,
            expectedAsmName: null,
            useCustomPublicKeyToken: false,
            customPublicKeyToken: null,
            ct: ct));
    }

    /// <summary>仅供单元测试调用：绕过进程级 single-flight，可注入 HttpClient 与签名参数。</summary>
    internal static Task<CompatUpdateOutcome> RunCompatibilityUpdateForTestAsync(
        Version current,
        string? selfPath,
        bool is15,
        HttpClient httpClient,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null,
        string? expectedAsmName = null,
        bool useCustomPublicKeyToken = false,
        byte[]? customPublicKeyToken = null,
        CancellationToken ct = default) =>
        ForceCompatibilityUpdateCoreAsync(
            current,
            selfPath,
            logWarn,
            logInfo,
            is15,
            httpClient,
            expectedAsmName,
            useCustomPublicKeyToken,
            customPublicKeyToken,
            ct);

    private static async Task<CompatUpdateOutcome> ForceCompatibilityUpdateCoreAsync(
        Version current,
        string? selfPath,
        Action<string>? logWarn,
        Action<string>? logInfo,
        bool is15,
        HttpClient? httpClient,
        string? expectedAsmName,
        bool useCustomPublicKeyToken,
        byte[]? customPublicKeyToken,
        CancellationToken ct)
    {
        Action<string> warn = msg => SafeLog(logWarn, msg);
        Action<string> info = msg => SafeLog(logInfo ?? logWarn, msg);

        try
        {
            if (current == null)
            {
                warn("[SLDataAPI] 15.0 兼容恢复失败：当前版本号为空，请手动更新插件。");
                return CompatUpdateOutcome.Failed;
            }

            if (string.IsNullOrWhiteSpace(selfPath) || !File.Exists(selfPath))
            {
                warn("[SLDataAPI] 15.0 兼容恢复失败：找不到自身 DLL 路径（LabAPI FilePath），请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。");
                return CompatUpdateOutcome.Failed;
            }

            HttpClient http = httpClient ?? DefaultHttp.Value;

            // 步骤 1：先请求 /releases/latest
            CompatReleaseCandidate? candidate = null;
            string? latestJson = await TryFetchStringAsync(http, LatestReleaseApiUrl, ct).ConfigureAwait(false);
            JObject? latestObj = TryParseJObject(latestJson);
            if (latestObj != null)
                candidate = TryPickFromSingleRelease(latestObj, current, is15);

            // 步骤 2：latest 无兼容命中时回退至 /releases?per_page=10（跳过 draft，恢复路径允许 prerelease）
            if (candidate == null)
            {
                string? listJson = await TryFetchStringAsync(http, ReleasesListApiUrl, ct).ConfigureAwait(false);
                JArray? listArr = TryParseJArray(listJson);
                candidate = SelectRecoveryCandidate(latestRelease: null, listArr, current, is15);
            }

            if (candidate == null)
            {
                warn("[SLDataAPI] 15.0 兼容恢复：GitHub Releases 中暂未找到兼容的更新版本，请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。");
                return CompatUpdateOutcome.NoCompatibleRelease;
            }

            info($"[SLDataAPI] 15.0 兼容恢复：发现兼容发布 {candidate.TagName}（资产 {candidate.AssetName}），正在强制下载...");

            byte[]? data = await UpdateCheckLogic.DownloadDllBoundedAsync(
                http, candidate.DownloadUrl, UpdateCheckLogic.MaxDllBytes, warn, ct).ConfigureAwait(false);
            if (data == null)
                return CompatUpdateOutcome.Failed;

            Assembly selfAsm = typeof(Sl15CompatRecovery).Assembly;
            string asmName = expectedAsmName ?? selfAsm.GetName().Name ?? "SLDataAPI";
            byte[]? curToken = useCustomPublicKeyToken
                ? customPublicKeyToken
                : selfAsm.GetName().GetPublicKeyToken();

            PluginDllInstallStatus status = UpdateCheckLogic.VerifyAndInstallPluginDll(
                data,
                selfPath!,
                targetPath: selfPath!,
                expectedAsmName: asmName,
                currentPublicKeyToken: curToken,
                skipIfSameSha256: true,
                logWarn: warn);

            switch (status)
            {
                case PluginDllInstallStatus.SkippedIdentical:
                    warn($"[SLDataAPI] 15.0 兼容恢复：远程资产 {candidate.AssetName}（{candidate.TagName}）与当前磁盘文件 SHA-256 完全一致，跳过覆盖。");
                    return CompatUpdateOutcome.SkippedIdentical;

                case PluginDllInstallStatus.Installed:
                    string fileName = Path.GetFileName(selfPath!);
                    warn(
                        $"[SLDataAPI] 15.0 兼容恢复：已强制更新至 {candidate.TagName}（资产 {candidate.AssetName}），" +
                        $"{fileName} 已替换，请立即重启游戏服务器使兼容版本生效。旧版已备份为 {fileName}.bak。");
                    return CompatUpdateOutcome.Updated;

                default:
                    return CompatUpdateOutcome.Failed;
            }
        }
        catch (Exception ex)
        {
            warn($"[SLDataAPI] 15.0 兼容恢复失败（请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新）: {ex.Message}");
            return CompatUpdateOutcome.Failed;
        }
    }

    private static async Task<string?> TryFetchStringAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;
            return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsBetterCandidate(
        CompatReleaseCandidate candidate, int candidateIndex,
        CompatReleaseCandidate currentBest, int bestIndex)
    {
        if (candidate.IsSl15Asset != currentBest.IsSl15Asset)
            return candidate.IsSl15Asset;

        int verCmp = CompareNullableVersion(candidate.Version, currentBest.Version);
        if (verCmp != 0)
            return verCmp > 0;

        if (candidate.IsPreRelease != currentBest.IsPreRelease)
            return !candidate.IsPreRelease;

        if (candidate.PublishedAtUtc.HasValue && currentBest.PublishedAtUtc.HasValue)
        {
            int timeCmp = candidate.PublishedAtUtc.Value.CompareTo(currentBest.PublishedAtUtc.Value);
            if (timeCmp != 0)
                return timeCmp > 0;
        }

        return candidateIndex < bestIndex;
    }

    private static int CompareNullableVersion(Version? a, Version? b)
    {
        if (a == null && b == null) return 0;
        if (a == null) return -1;
        if (b == null) return 1;
        return NormalizeVersion(a).CompareTo(NormalizeVersion(b));
    }

    private static bool IsVersionGreater(Version remote, Version current) =>
        NormalizeVersion(remote) > NormalizeVersion(current);

    private static Version NormalizeVersion(Version v) =>
        new Version(v.Major, v.Minor, v.Build >= 0 ? v.Build : 0, v.Revision >= 0 ? v.Revision : 0);

    private static JObject? TryParseJObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try { return JObject.Parse(json!); }
        catch { return null; }
    }

    private static JArray? TryParseJArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try { return JArray.Parse(json!); }
        catch { return null; }
    }

    private static DateTimeOffset? TryParseTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return dto;
        return null;
    }

    private static string? GetAssemblyShortName(Assembly asm)
    {
        try { return asm.GetName().Name; }
        catch { return null; }
    }

    private static string? TryReadGameVersionString(Assembly[] loadedAssemblies)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        foreach (Assembly asm in loadedAssemblies)
        {
            Type? versionType;
            try
            {
                versionType = asm.GetType("GameCore.Version", throwOnError: false);
            }
            catch
            {
                continue;
            }
            if (versionType == null)
                continue;

            try
            {
                FieldInfo? field = versionType.GetField("VersionString", Flags);
                if (field != null && field.GetValue(null) is string fs && !string.IsNullOrWhiteSpace(fs))
                    return fs;

                PropertyInfo? prop = versionType.GetProperty("VersionString", Flags);
                if (prop != null && prop.GetValue(null, null) is string ps && !string.IsNullOrWhiteSpace(ps))
                    return ps;

                FieldInfo? majorField = versionType.GetField("Major", Flags);
                if (majorField != null)
                {
                    object? mv = majorField.GetValue(null);
                    if (mv != null && Convert.ToInt32(mv, CultureInfo.InvariantCulture) >= 15)
                        return Convert.ToInt32(mv, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + ".0.0";
                }

                PropertyInfo? majorProp = versionType.GetProperty("Major", Flags);
                if (majorProp != null)
                {
                    object? mv = majorProp.GetValue(null, null);
                    if (mv != null && Convert.ToInt32(mv, CultureInfo.InvariantCulture) >= 15)
                        return Convert.ToInt32(mv, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + ".0.0";
                }
            }
            catch
            {
                /* 忽略单个程序集反射异常，继续扫描 */
            }
        }
        return null;
    }

    private static void SafeLog(Action<string>? log, string message)
    {
        if (log == null)
            return;
        try { log(message); }
        catch { /* 日志失败绝不影响后台任务或导致未观察异常 */ }
    }
}
