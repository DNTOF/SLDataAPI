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

/// <summary>15.0 兼容恢复更新策略（遵守 <c>auto_update_install</c> 与预发布独立开关）。</summary>
public readonly struct CompatRecoveryPolicy : IEquatable<CompatRecoveryPolicy>
{
    public bool AutoUpdateInstall { get; }
    public bool AllowPreRelease { get; }

    public CompatRecoveryPolicy(bool autoUpdateInstall, bool allowPreRelease)
    {
        AutoUpdateInstall = autoUpdateInstall;
        AllowPreRelease = allowPreRelease;
    }

    /// <summary>默认策略：允许自动安装（对齐 <c>Config.AutoUpdateInstall</c> 默认值），但仅接受正式版（禁止预发布）。</summary>
    public static CompatRecoveryPolicy Default => new CompatRecoveryPolicy(autoUpdateInstall: true, allowPreRelease: false);

    /// <summary>从已加载的插件 <see cref="Config"/> 构造策略；为 null 时回退默认策略。</summary>
    public static CompatRecoveryPolicy FromConfig(Config? config) =>
        config == null
            ? Default
            : new CompatRecoveryPolicy(config.AutoUpdateInstall, config.AutoUpdateCompatAllowPrerelease);

    public bool Equals(CompatRecoveryPolicy other) =>
        AutoUpdateInstall == other.AutoUpdateInstall && AllowPreRelease == other.AllowPreRelease;

    public override bool Equals(object? obj) => obj is CompatRecoveryPolicy other && Equals(other);

    public override int GetHashCode() => (AutoUpdateInstall ? 2 : 0) | (AllowPreRelease ? 1 : 0);
}

/// <summary>15.0 兼容恢复强制更新的执行结果。</summary>
public enum CompatUpdateOutcome
{
    Updated,
    SkippedAlreadyTriggered,
    SkippedInstallDisabled,
    SkippedIdentical,
    NoCompatibleRelease,
    Failed,
}

/// <summary>GitHub Releases 扫描摘要（用于在控制台明确输出扫描范围与最新标签）。</summary>
public sealed class CompatReleaseScanSummary
{
    public int ScannedCount { get; }
    public string? LatestTagSeen { get; }
    public bool LatestEndpointOk { get; }
    public bool ListEndpointOk { get; }
    public string? FetchError { get; }

    public CompatReleaseScanSummary(
        int scannedCount,
        string? latestTagSeen,
        bool latestEndpointOk,
        bool listEndpointOk,
        string? fetchError = null)
    {
        ScannedCount = scannedCount;
        LatestTagSeen = latestTagSeen;
        LatestEndpointOk = latestEndpointOk;
        ListEndpointOk = listEndpointOk;
        FetchError = fetchError;
    }
}

/// <summary>
/// 【临时过渡模块】SCP:SL 15.0 兼容性恢复壳。
/// SCP:SL 15.0 将游戏主程序集从 Assembly-CSharp.dll 拆分迁移至 Northwood.SCPSL.dll，
/// MEC 迁移至 DigitalDust.dll（GameCore.Version 迁移至 Northwood.Versioning.dll），
/// Assembly-CSharp.dll 退化为空壳。
/// LabAPI 1.2 在调用 Plugin.Enable() 之前就会扫描插件程序集类型（如 CommandLoader.RegisterCommands 调用
/// Assembly.GetTypes()），导致持有已迁移值类型字段（如 MEC.CoroutineHandle）的其它类型提前触发
/// ReflectionTypeLoadException，使 Enable() 永远无法进入。
/// 因此本模块采用「构造函数优先检测 + LoadConfigs 兜底 + Enable 第二道异常捕获」三层入口，
/// 统一由单进程 single-flight 门控防重入：在 15.0 运行时后台强制检查并拉取兼容版本覆盖磁盘 DLL（需重启生效），
/// 在 14.2.x 运行时仅执行一次缓存的程序集名快检即返回（零网络、零磁盘 IO、零日志）。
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
    private const int LazySelfPathRetryCount = 10;
    private const int LazySelfPathRetryDelayMs = 25;

    private static readonly string[] VersioningTypeCandidates =
    {
        "GameCore.Version",
        "Northwood.Versioning.Version",
        "Northwood.Versioning.GameVersion",
    };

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

    // 单进程仅触发一次（single-flight），跨构造函数 / LoadConfigs / Enable 共享，避免重复日志或刷 GitHub API
    private static int _triggered;

    // 进程级 15.0 宿主运行时探测缓存：0 = 未探测，1 = 否（14.x / 非 15.0），2 = 是（15.0 宿主运行时）
    private static int _runtime15Cache;

    // 当前插件程序集自身是否面向 15.0 编译缓存：0 = 未探测，1 = 否（14.x 构建），2 = 是（15.0 原生构建）
    private static int _buildFor15Cache;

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
    /// 探测当前进程是否运行在「不兼容的 SCP:SL 15.0 运行时」上：
    /// 仅当宿主为 15.0 运行时且当前插件程序集本身并非面向 15.0 编译（未静态引用 Northwood.SCPSL / DigitalDust）时返回 true；
    /// 15.0 原生构建运行在 15.0 服务器上返回 false（绝不误报或触发自覆盖）。
    /// 可在 Plugin 构造函数阶段安全调用（此时 Enable 未执行、Config 与 Plugin.Instance 均为 null）。
    /// </summary>
    public static bool IsIncompatible15Runtime() =>
        Is15Runtime() && !IsCurrentBuildTargeting15();

    /// <summary>
    /// 探测当前宿主服务器进程是否运行在 SCP:SL 15.0 运行时上（纯反射 / AppDomain 程序集检测，
    /// 零 Assembly-CSharp / MEC / Mirror / Northwood 静态引用，结果按进程缓存，绝不抛出）：
    /// 1) 已加载程序集短名称命中 Northwood.SCPSL 或 DigitalDust（忽略大小写）；
    /// 2) 已加载 Northwood.Versioning 且通过反射读到以 "15" 开头的游戏版本字符串；
    /// 3) 兜底跨游戏程序集反射读取 GameCore.Version.VersionString / Major。
    /// 无论当前插件是 14.x 构建还是 15.0 原生构建，均如实反映宿主运行时版本（供 UpdateChecker 优选 SLDataAPI-15.dll）。
    /// </summary>
    public static bool Is15Runtime()
    {
        int cached = Volatile.Read(ref _runtime15Cache);
        if (cached != 0)
            return cached == 2;

        bool detected = DetectIs15RuntimeCore();
        Volatile.Write(ref _runtime15Cache, detected ? 2 : 1);
        return detected;
    }

    /// <summary>
    /// 探测当前插件程序集自身是否是面向 SCP:SL 15.0 编译的原生构建（检查自身引用程序集清单，结果按进程缓存，绝不抛出）。
    /// </summary>
    public static bool IsCurrentBuildTargeting15()
    {
        int cached = Volatile.Read(ref _buildFor15Cache);
        if (cached != 0)
            return cached == 2;

        bool targeting15 = false;
        try
        {
            AssemblyName[] refs = typeof(Sl15CompatRecovery).Assembly.GetReferencedAssemblies();
            targeting15 = IsBuildTargeting15(refs.Select(r => r?.Name));
        }
        catch
        {
            /* 读取引用失败按 14.x 构建处理，绝不抛出 */
        }

        Volatile.Write(ref _buildFor15Cache, targeting15 ? 2 : 1);
        return targeting15;
    }

    /// <summary>纯逻辑：根据插件程序集的引用名称清单判定该构建是否原生面向 SCP:SL 15.0。</summary>
    public static bool IsBuildTargeting15(IEnumerable<string?>? referencedAssemblyNames) =>
        Has15RuntimeAssemblyName(referencedAssemblyNames);

    /// <summary>
    /// 纯逻辑：基于注入的宿主程序集短名称集合与可选的版本读取回调，判定宿主服务器是否运行在 SCP:SL 15.0 运行时上
    /// （与当前插件自身的构建目标无关，供 UpdateChecker 决策资产偏好及 2×2 兼容矩阵判定使用）。
    /// </summary>
    public static bool EvaluateIs15Runtime(
        IEnumerable<string?>? assemblyNames,
        Func<string?>? readVersioningVersion = null,
        Func<string?>? readFallbackVersion = null)
    {
        bool hasVersioning = false;
        if (assemblyNames != null)
        {
            foreach (string? name in assemblyNames)
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                if (Is15MarkerAssemblyName(name!))
                    return true;
                if (!hasVersioning &&
                    string.Equals(name, "Northwood.Versioning", StringComparison.OrdinalIgnoreCase))
                {
                    hasVersioning = true;
                }
            }
        }

        if (hasVersioning && readVersioningVersion != null)
        {
            try
            {
                if (IsVersion15String(readVersioningVersion()))
                    return true;
            }
            catch
            {
                /* 反射读取失败按未命中处理，绝不抛出 */
            }
        }

        if (readFallbackVersion != null)
        {
            try
            {
                if (IsVersion15String(readFallbackVersion()))
                    return true;
            }
            catch
            {
                /* 反射读取失败按未命中处理，绝不抛出 */
            }
        }

        return false;
    }

    /// <summary>
    /// 纯逻辑：基于注入的宿主程序集短名称集合、可选的版本读取回调以及当前插件引用程序集清单，
    /// 判定是否处于「不兼容的 SCP:SL 15.0 运行时」。
    /// 若当前插件构建已静态引用 Northwood.SCPSL / DigitalDust（即 15.0 原生构建），直接返回 false；
    /// 否则宿主命中 Northwood.SCPSL / DigitalDust 时直接短路返回 true，不调用反射回调；
    /// 命中 Northwood.Versioning 时仅当其可读版本以 "15" 开头才返回 true。
    /// </summary>
    public static bool EvaluateIsIncompatible15Runtime(
        IEnumerable<string?>? assemblyNames,
        Func<string?>? readVersioningVersion = null,
        Func<string?>? readFallbackVersion = null,
        IEnumerable<string?>? pluginReferencedAssemblies = null)
    {
        if (IsBuildTargeting15(pluginReferencedAssemblies))
            return false;

        return EvaluateIs15Runtime(assemblyNames, readVersioningVersion, readFallbackVersion);
    }

    private static bool DetectIs15RuntimeCore()
    {
        try
        {
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            Assembly? versioningAsm = null;

            for (int i = 0; i < loaded.Length; i++)
            {
                string? shortName = GetAssemblyShortName(loaded[i]);
                if (string.IsNullOrWhiteSpace(shortName))
                    continue;

                if (Is15MarkerAssemblyName(shortName!))
                    return true;

                if (versioningAsm == null &&
                    string.Equals(shortName, "Northwood.Versioning", StringComparison.OrdinalIgnoreCase))
                {
                    versioningAsm = loaded[i];
                }
            }

            if (versioningAsm != null)
            {
                string? v = TryReadGameVersionFromAssembly(versioningAsm, allowExportedScan: true);
                if (IsVersion15String(v))
                    return true;
            }

            string? fallbackVersion = TryReadGameVersionString(loaded);
            if (IsVersion15String(fallbackVersion))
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
            if (!string.IsNullOrWhiteSpace(name) && Is15MarkerAssemblyName(name!))
                return true;
        }
        return false;
    }

    private static bool Is15MarkerAssemblyName(string name) =>
        string.Equals(name, "Northwood.SCPSL", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "DigitalDust", StringComparison.OrdinalIgnoreCase);

    /// <summary>纯逻辑：游戏版本字符串是否表示 15.x。</summary>
    public static bool IsVersion15String(string? versionString)
    {
        if (string.IsNullOrWhiteSpace(versionString))
            return false;
        string trimmed = versionString!.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed.Substring(1);
        return trimmed.StartsWith("15.", StringComparison.Ordinal) ||
               trimmed.StartsWith("15-", StringComparison.Ordinal) ||
               string.Equals(trimmed, "15", StringComparison.Ordinal);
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
    /// 是否应触发 15.0 兼容恢复（14.x 构建路径）：属于兼容性加载异常，且（处于 15.0 运行时 或 异常提及 Assembly-CSharp / MEC）。
    /// </summary>
    public static bool ShouldTriggerRecovery(Exception? ex, bool is15Runtime) =>
        ShouldTriggerRecovery(ex, is15Runtime, isCurrentBuildFor15: false);

    /// <summary>
    /// 纯逻辑：是否应触发 15.0 兼容恢复。
    /// 当前插件已是 15.0 原生构建且运行在 15.0 宿主上时返回 false（避免把 15.0 下的常规缺成员异常误判为“旧版不兼容 15.0”）。
    /// </summary>
    public static bool ShouldTriggerRecovery(Exception? ex, bool is15Runtime, bool isCurrentBuildFor15)
    {
        if (isCurrentBuildFor15)
            return false;
        if (!IsCompatFailure(ex))
            return false;
        return is15Runtime || MentionsLegacyGameAssembly(ex);
    }

    /// <summary>运行时便捷重载：自动探测宿主 15.0 运行时与当前构建目标。</summary>
    public static bool ShouldTriggerRecovery(Exception? ex) =>
        ShouldTriggerRecovery(ex, Is15Runtime(), IsCurrentBuildTargeting15());

    /// <summary>
    /// 纯逻辑：从已解析的 latest 与 releases 列表中选出兼容恢复下载目标。
    /// 规则：
    /// 1) 先检查 latest；若无兼容候选，再回退到 releaseList（跳过 draft；默认仅允许正式版，仅当 <paramref name="allowPreRelease"/> 为 true 时允许 prerelease）；
    /// 2) is15=true 时优先选 SLDataAPI-15.dll；否则仅当远程版本严格大于 currentVersion 时接受 SLDataAPI.dll
    ///    （绝不重复下载同版本 14.x 发布）；
    /// 3) is15=false 时不选 SLDataAPI-15.dll，仅当远程版本严格大于 currentVersion 时接受 SLDataAPI.dll；
    /// 4) 列表回退时选取最新候选（优先 15.0 专用资产，其次按版本号、正式版优先、发布时间与列表顺序排序）。
    /// </summary>
    public static CompatReleaseCandidate? SelectRecoveryCandidate(
        JObject? latestRelease,
        JArray? releaseList,
        Version currentVersion,
        bool is15,
        bool allowPreRelease = false)
    {
        if (currentVersion == null)
            throw new ArgumentNullException(nameof(currentVersion));

        CompatReleaseCandidate? fromLatest = TryPickFromSingleRelease(latestRelease, currentVersion, is15, allowPreRelease);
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

            CompatReleaseCandidate? candidate = TryPickFromSingleRelease(relObj, currentVersion, is15, allowPreRelease);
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
        bool is15,
        bool allowPreRelease = false)
    {
        JObject? latest = TryParseJObject(latestJson);
        JArray? list = TryParseJArray(releaseListJson);
        return SelectRecoveryCandidate(latest, list, currentVersion, is15, allowPreRelease);
    }

    /// <summary>评估单个 Release JSON 是否可作为兼容恢复目标（默认仅接受正式版，<paramref name="allowPreRelease"/> 为 true 时接受预发布）。</summary>
    public static CompatReleaseCandidate? TryPickFromSingleRelease(
        JObject? release,
        Version currentVersion,
        bool is15,
        bool allowPreRelease = false)
    {
        if (release == null || currentVersion == null)
            return null;

        if (release["draft"]?.Value<bool>() == true)
            return null;

        string tag = release["tag_name"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(tag))
            return null;

        bool isPre = release["prerelease"]?.Value<bool>() == true || UpdateCheckLogic.IsPreReleaseTag(tag);
        if (isPre && !allowPreRelease)
            return null;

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
    /// 纯逻辑：从 <c>config.yml</c> 文本解析 <c>auto_update_install</c> 与 <c>auto_update_compat_allow_prerelease</c>，
    /// 供构造阶段 <c>Plugin.Config</c> 尚未由 LabAPI 加载时提前遵守服主配置（无 YamlDotNet 依赖）。
    /// 未出现的键保持默认值（<c>auto_update_install=true</c>、<c>auto_update_compat_allow_prerelease=false</c>）。
    /// </summary>
    public static bool TryReadPolicyFromConfigYaml(string? yamlContent, out CompatRecoveryPolicy policy)
    {
        bool autoInstall = true;
        bool allowPre = false;
        bool foundAny = false;

        if (!string.IsNullOrWhiteSpace(yamlContent))
        {
            using var reader = new StringReader(yamlContent!);
            string? rawLine;
            while ((rawLine = reader.ReadLine()) != null)
            {
                // 仅匹配顶层键（无前导缩进，避免误读注释或嵌套键）
                if (rawLine.Length == 0 || rawLine[0] == ' ' || rawLine[0] == '\t' || rawLine[0] == '#')
                    continue;

                int colon = rawLine.IndexOf(':');
                if (colon <= 0)
                    continue;

                string key = rawLine.Substring(0, colon).Trim();
                bool isInstallKey = string.Equals(key, "auto_update_install", StringComparison.OrdinalIgnoreCase);
                bool isPreKey = string.Equals(key, "auto_update_compat_allow_prerelease", StringComparison.OrdinalIgnoreCase);
                if (!isInstallKey && !isPreKey)
                    continue;

                string val = rawLine.Substring(colon + 1);
                int comment = val.IndexOf('#');
                if (comment >= 0)
                    val = val.Substring(0, comment);
                val = val.Trim().Trim('\'', '"').Trim();

                if (bool.TryParse(val, out bool parsedBool))
                {
                    if (isInstallKey) autoInstall = parsedBool;
                    else allowPre = parsedBool;
                    foundAny = true;
                }
            }
        }

        policy = new CompatRecoveryPolicy(autoInstall, allowPre);
        return foundAny;
    }

    /// <summary>
    /// 纯逻辑：按优先级解析兼容自愈策略：
    /// 1) 已加载的 <see cref="Config"/> 实例；
    /// 2) 磁盘上的 <c>config.yml</c>（覆盖构造函数阶段 <c>Config</c> 为 null 的时间窗口）；
    /// 3) 默认策略（<c>auto_update_install=true</c>、<c>auto_update_compat_allow_prerelease=false</c>）。
    /// </summary>
    public static CompatRecoveryPolicy ResolveRecoveryPolicy(
        Func<Config?>? configProvider,
        Func<string?>? configPathProvider = null,
        Func<string, string?>? readFileText = null)
    {
        if (configProvider != null)
        {
            try
            {
                Config? cfg = configProvider();
                if (cfg != null)
                    return CompatRecoveryPolicy.FromConfig(cfg);
            }
            catch { /* 读取失败继续走磁盘回退 */ }
        }

        if (configPathProvider != null)
        {
            string? path = SafeInvokeProvider(configPathProvider);
            if (!string.IsNullOrWhiteSpace(path))
            {
                string? yaml = null;
                try
                {
                    yaml = readFileText != null
                        ? readFileText(path!.Trim())
                        : (File.Exists(path!.Trim()) ? File.ReadAllText(path!.Trim()) : null);
                }
                catch { /* 读取失败回退默认策略 */ }

                if (!string.IsNullOrWhiteSpace(yaml))
                {
                    TryReadPolicyFromConfigYaml(yaml, out CompatRecoveryPolicy fromDisk);
                    return fromDisk;
                }
            }
        }

        return CompatRecoveryPolicy.Default;
    }

    /// <summary>生成构造 / LoadConfigs 阶段检测到 15.0 不兼容运行时的即时告警文本。</summary>
    public static string FormatIncompatible15StartWarning(
        Version? currentVersion,
        bool autoUpdateInstall = true,
        bool allowPreRelease = false)
    {
        string verText = currentVersion != null ? $"v{currentVersion}" : "未知版本";
        if (!autoUpdateInstall)
        {
            return $"检测到当前服务器运行在 SCP:SL 15.0 运行时，本插件版本（{verText}）不兼容 SCP:SL 15.0；" +
                   "配置 auto_update_install=false，仅输出告警不自动安装，请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。";
        }

        string channelHint = allowPreRelease
            ? "（已开启 auto_update_compat_allow_prerelease，允许预发布兼容版）"
            : "（默认仅安装正式版；如需安装预发布兼容版请设置 auto_update_compat_allow_prerelease: true）";
        return $"检测到当前服务器运行在 SCP:SL 15.0 运行时，本插件版本（{verText}）不兼容 SCP:SL 15.0；" +
               $"正在后台检查 GitHub 发布以获取兼容版本{channelHint}...";
    }

    /// <summary>
    /// 纯逻辑：构造 / LoadConfigs 早期兼容恢复决策辅助（默认按 <see cref="CompatRecoveryPolicy.Default"/> 判定）。
    /// </summary>
    public static bool TryRunCtorCompatDecision(
        bool isIncompatible15Runtime,
        ref int triggerFlag,
        Version? currentVersion,
        Action<string>? logWarn,
        Action? startBackground) =>
        TryRunCtorCompatDecision(
            isIncompatible15Runtime,
            ref triggerFlag,
            currentVersion,
            CompatRecoveryPolicy.Default,
            logWarn,
            startBackground);

    /// <summary>
    /// 纯逻辑：构造 / LoadConfigs 早期兼容恢复决策辅助（可注入运行时判定、策略与单次门控标志，便于单测验证）。
    /// 非 15.0 运行时立即返回 false（零日志、零回调、零副作用）；
    /// 15.0 运行时首次命中时输出告警：若 <c>auto_update_install=false</c> 则仅打告警绝不触发 <paramref name="startBackground"/>；
    /// 若允许自动安装则调用 <paramref name="startBackground"/>。重复调用静默返回 false。
    /// </summary>
    public static bool TryRunCtorCompatDecision(
        bool isIncompatible15Runtime,
        ref int triggerFlag,
        Version? currentVersion,
        CompatRecoveryPolicy policy,
        Action<string>? logWarn,
        Action? startBackground)
    {
        if (!isIncompatible15Runtime)
            return false;

        if (Interlocked.CompareExchange(ref triggerFlag, 1, 0) != 0)
            return false;

        SafeLog(logWarn, FormatIncompatible15StartWarning(currentVersion, policy.AutoUpdateInstall, policy.AllowPreRelease));
        if (!policy.AutoUpdateInstall)
            return true;

        try
        {
            startBackground?.Invoke();
        }
        catch
        {
            /* 构造阶段启动后台任务绝不向外抛异常 */
        }
        return true;
    }

    /// <summary>
    /// 构造 / LoadConfigs 早期入口：若处于 SCP:SL 15.0 不兼容运行时且尚未触发过恢复，
    /// 遵守 <c>auto_update_install</c> 与 <c>auto_update_compat_allow_prerelease</c>：
    /// 关闭自动安装时仅打告警不拉取；开启时默认仅安装正式版。14.2.x 下缓存快检后直接返回 false。
    /// </summary>
    public static bool TryTriggerEarlyRecovery(
        Version? current,
        Func<string?>? selfPathProvider,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null,
        Func<Config?>? configProvider = null,
        Func<string?>? configPathProvider = null)
    {
        if (!IsIncompatible15Runtime())
            return false;

        CompatRecoveryPolicy policy = ResolveRecoveryPolicy(configProvider, configPathProvider);
        return TryRunCtorCompatDecision(
            isIncompatible15Runtime: true,
            ref _triggered,
            current,
            policy,
            logWarn,
            () => LaunchBackgroundUpdateTask(
                current,
                explicitSelfPath: null,
                selfPathProvider,
                logWarn,
                logInfo,
                is15: true,
                policyProvider: () => ResolveRecoveryPolicy(configProvider, configPathProvider)));
    }

    /// <summary>
    /// Enable() 第二道兜底入口：捕获运行时兼容性异常后，与构造 / LoadConfigs 共用单次门控决定是否启动后台恢复。
    /// 遵守 <c>auto_update_install</c>（关闭时仅打告警不自动安装）与 <c>auto_update_compat_allow_prerelease</c>。
    /// </summary>
    public static bool TryTriggerFromException(
        Exception ex,
        Version? current,
        string? selfPath,
        Func<string?>? selfPathProvider,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null,
        Func<Config?>? configProvider = null,
        Func<string?>? configPathProvider = null)
    {
        if (Interlocked.CompareExchange(ref _triggered, 1, 0) != 0)
            return false;

        bool hostIs15 = Is15Runtime();
        CompatRecoveryPolicy policy = ResolveRecoveryPolicy(configProvider, configPathProvider);
        if (!policy.AutoUpdateInstall)
        {
            SafeLog(logWarn,
                hostIs15
                    ? $"检测到 SCP:SL 运行时兼容性异常（{ex.GetType().Name}: {ex.Message}），" +
                      "当前版本不兼容 SCP:SL 15.0；配置 auto_update_install=false，仅告警不自动安装，请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。"
                    : $"检测到 SCP:SL 运行时程序集兼容性异常（{ex.GetType().Name}: {ex.Message}）；" +
                      "配置 auto_update_install=false，仅告警不自动安装，请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。");
            return true;
        }

        SafeLog(logWarn,
            hostIs15
                ? $"检测到 SCP:SL 运行时兼容性异常（{ex.GetType().Name}: {ex.Message}），" +
                  "当前版本不兼容 SCP:SL 15.0；正在后台检查并下载兼容版本（完成后需重启服务器生效）。"
                : $"检测到 SCP:SL 运行时程序集兼容性异常（{ex.GetType().Name}: {ex.Message}），" +
                  "正在后台检查 GitHub 兼容版本（完成后需重启服务器生效）。");
        LaunchBackgroundUpdateTask(
            current,
            selfPath,
            selfPathProvider,
            logWarn,
            logInfo,
            is15: hostIs15,
            policyProvider: () => ResolveRecoveryPolicy(configProvider, configPathProvider));
        return true;
    }

    /// <summary>
    /// 将 Assembly.CodeBase 的 file:// URI 解码为本地路径；无效或非 file URI 返回 null。
    /// 支持含空格（%20）、非 ASCII 百分号编码以及路径中含 '#' 的情形。
    /// </summary>
    public static string? TryDecodeCodeBasePath(string? codeBase)
    {
        if (string.IsNullOrWhiteSpace(codeBase))
            return null;

        string trimmed = codeBase!.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || !uri.IsFile)
            return null;

        try
        {
            string localPath = uri.LocalPath;
            if (!string.IsNullOrEmpty(uri.Fragment))
            {
                string extra = Uri.UnescapeDataString(uri.Fragment);
                if (Path.DirectorySeparatorChar == '\\')
                    extra = extra.Replace('/', '\\');
                localPath += extra;
            }
            return string.IsNullOrWhiteSpace(localPath) ? null : localPath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 纯逻辑：按优先级解析插件自身 DLL 路径。
    /// 优先级：
    /// 1) primaryPath（通常为调用时传入的 LabAPI FilePath）；
    /// 2) lazyProviderPath（后台延迟读取的 Plugin.FilePath，用于覆盖构造时尚未赋值的时间窗口）；
    /// 3) assemblyLocation（Assembly.Location）；
    /// 4) assemblyCodeBase（URI 解码后的 Assembly.CodeBase）。
    /// 对 Location / CodeBase 回退会校验文件名或程序集名，避免字节加载时误命中 LabApi.dll / mscorlib.dll 等宿主文件。
    /// </summary>
    public static string? ResolveSelfPath(
        string? primaryPath,
        string? lazyProviderPath,
        string? assemblyLocation,
        string? assemblyCodeBase,
        Func<string, bool>? fileExists = null,
        string? expectedAssemblyName = null,
        Func<string, string?>? readAssemblyName = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;

        if (IsExistingPath(primaryPath, exists))
            return primaryPath!.Trim();

        if (IsExistingPath(lazyProviderPath, exists))
            return lazyProviderPath!.Trim();

        if (IsExistingPath(assemblyLocation, exists) &&
            IsMatchingAssemblyFallback(assemblyLocation!.Trim(), expectedAssemblyName, readAssemblyName))
        {
            return assemblyLocation!.Trim();
        }

        string? decodedCodeBase = TryDecodeCodeBasePath(assemblyCodeBase);
        if (IsExistingPath(decodedCodeBase, exists) &&
            IsMatchingAssemblyFallback(decodedCodeBase!, expectedAssemblyName, readAssemblyName))
        {
            return decodedCodeBase!;
        }

        return null;
    }

    /// <summary>纯逻辑：汇总已扫描的 GitHub Releases（跳过 draft，按 tag 去重计数并提取最新标签）。</summary>
    public static CompatReleaseScanSummary SummarizeScannedReleases(
        JObject? latestObj,
        JArray? listArr,
        bool latestEndpointOk,
        bool listEndpointOk,
        string? latestError = null,
        string? listError = null)
    {
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? latestTagSeen = null;

        if (latestObj != null && latestObj["draft"]?.Value<bool>() != true)
        {
            string? tag = latestObj["tag_name"]?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(tag))
            {
                latestTagSeen = tag;
                seenTags.Add(tag!);
            }
        }

        if (listArr != null)
        {
            for (int i = 0; i < listArr.Count; i++)
            {
                if (listArr[i] is not JObject relObj)
                    continue;
                if (relObj["draft"]?.Value<bool>() == true)
                    continue;

                string? tag = relObj["tag_name"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(tag))
                    continue;

                if (latestTagSeen == null)
                    latestTagSeen = tag;
                seenTags.Add(tag!);
            }
        }

        string? effectiveError = (!latestEndpointOk && !listEndpointOk)
            ? (listError ?? latestError)
            : null;

        return new CompatReleaseScanSummary(
            scannedCount: seenTags.Count,
            latestTagSeen: latestTagSeen,
            latestEndpointOk: latestEndpointOk,
            listEndpointOk: listEndpointOk,
            fetchError: effectiveError);
    }

    /// <summary>纯逻辑：格式化未找到可用兼容发布（或访问 GitHub 失败）时的最终控制台日志文本。</summary>
    public static string FormatNoCompatibleReleaseMessage(
        Version current,
        bool is15,
        CompatReleaseScanSummary summary,
        bool allowPreRelease = false)
    {
        string latestLabel = string.IsNullOrWhiteSpace(summary.LatestTagSeen) ? "无" : summary.LatestTagSeen!;
        if (summary.ScannedCount == 0 && !string.IsNullOrWhiteSpace(summary.FetchError))
        {
            return $"15.0 兼容恢复检查失败：无法获取 GitHub Releases（已扫描 0 个发布，原因：{summary.FetchError}）；" +
                   "请检查网络连接或前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。";
        }

        string preHint = allowPreRelease
            ? ""
            : "（默认仅安装正式版，如需允许预发布兼容构建请在配置中设置 auto_update_compat_allow_prerelease: true）";

        if (is15)
        {
            return $"15.0 兼容恢复检查完成：GitHub 上暂无 15.0 兼容构建 / 没有比当前版本（v{current}）更新的发布" +
                   $"（已扫描 {summary.ScannedCount} 个发布，最新标签：{latestLabel}）{preHint}。" +
                   "请等待 15.0 兼容构建发布或前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。";
        }

        return $"15.0 兼容恢复检查完成：GitHub 上没有比当前版本（v{current}）更新的发布" +
               $"（已扫描 {summary.ScannedCount} 个发布，最新标签：{latestLabel}）{preHint}。" +
               "请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。";
    }

    /// <summary>
    /// 在后台线程池单次触发兼容更新（单进程 single-flight，绝不阻塞启动线程，绝不向外抛异常）。
    /// 遵守 <paramref name="policy"/>（默认仅安装正式版；<c>AutoUpdateInstall=false</c> 时仅打告警不自动安装）。
    /// </summary>
    public static void TriggerInBackground(
        Version current,
        string? selfPath,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null,
        CompatRecoveryPolicy? policy = null) =>
        TriggerInBackground(current, selfPath, selfPathProvider: null, logWarn, logInfo, policy);

    /// <summary>
    /// 在后台线程池单次触发兼容更新（支持传入延迟读取的 selfPathProvider 与配置策略）。
    /// </summary>
    public static void TriggerInBackground(
        Version current,
        string? selfPath,
        Func<string?>? selfPathProvider,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null,
        CompatRecoveryPolicy? policy = null)
    {
        if (Interlocked.CompareExchange(ref _triggered, 1, 0) != 0)
            return;

        CompatRecoveryPolicy effective = policy ?? CompatRecoveryPolicy.Default;
        if (!effective.AutoUpdateInstall)
        {
            SafeLog(logWarn, FormatIncompatible15StartWarning(current, autoUpdateInstall: false, allowPreRelease: effective.AllowPreRelease));
            return;
        }

        LaunchBackgroundUpdateTask(current, selfPath, selfPathProvider, logWarn, logInfo, is15: Is15Runtime(), policyProvider: () => effective);
    }

    private static void LaunchBackgroundUpdateTask(
        Version? current,
        string? explicitSelfPath,
        Func<string?>? selfPathProvider,
        Action<string>? logWarn,
        Action<string>? logInfo,
        bool is15,
        Func<CompatRecoveryPolicy>? policyProvider)
    {
        _ = Task.Run(() => ForceCompatibilityUpdateCoreAsync(
            current,
            explicitSelfPath,
            selfPathProvider,
            allowAssemblyFallback: true,
            logWarn,
            logInfo,
            is15: is15,
            httpClient: null,
            expectedAsmName: null,
            useCustomPublicKeyToken: false,
            customPublicKeyToken: null,
            policy: null,
            policyProvider: policyProvider,
            ct: CancellationToken.None));
    }

    /// <summary>
    /// 异步执行兼容更新（在线程池运行，单进程 single-flight，绝不向外抛异常）。
    /// </summary>
    public static Task<CompatUpdateOutcome> ForceCompatibilityUpdateAsync(
        Version current,
        string? selfPath,
        Action<string>? logWarn = null,
        Action<string>? logInfo = null,
        CancellationToken ct = default,
        CompatRecoveryPolicy? policy = null)
    {
        if (Interlocked.CompareExchange(ref _triggered, 1, 0) != 0)
            return Task.FromResult(CompatUpdateOutcome.SkippedAlreadyTriggered);

        bool hostIs15 = Is15Runtime();
        return Task.Run(() => ForceCompatibilityUpdateCoreAsync(
            current,
            selfPath,
            selfPathProvider: null,
            allowAssemblyFallback: true,
            logWarn,
            logInfo,
            is15: hostIs15,
            httpClient: null,
            expectedAsmName: null,
            useCustomPublicKeyToken: false,
            customPublicKeyToken: null,
            policy: policy ?? CompatRecoveryPolicy.Default,
            policyProvider: null,
            ct: ct));
    }

    /// <summary>仅供单元测试调用：绕过进程级 single-flight，可注入 HttpClient、策略、延迟路径提供者与签名参数。</summary>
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
        CancellationToken ct = default,
        Func<string?>? selfPathProvider = null,
        bool allowAssemblyFallback = false,
        CompatRecoveryPolicy? policy = null) =>
        ForceCompatibilityUpdateCoreAsync(
            current,
            selfPath,
            selfPathProvider,
            allowAssemblyFallback,
            logWarn,
            logInfo,
            is15,
            httpClient,
            expectedAsmName,
            useCustomPublicKeyToken,
            customPublicKeyToken,
            policy: policy ?? CompatRecoveryPolicy.Default,
            policyProvider: null,
            ct);

    private static async Task<CompatUpdateOutcome> ForceCompatibilityUpdateCoreAsync(
        Version? current,
        string? selfPath,
        Func<string?>? selfPathProvider,
        bool allowAssemblyFallback,
        Action<string>? logWarn,
        Action<string>? logInfo,
        bool is15,
        HttpClient? httpClient,
        string? expectedAsmName,
        bool useCustomPublicKeyToken,
        byte[]? customPublicKeyToken,
        CompatRecoveryPolicy? policy,
        Func<CompatRecoveryPolicy>? policyProvider,
        CancellationToken ct)
    {
        Action<string> warn = msg => SafeLog(logWarn, msg);
        Action<string> info = msg => SafeLog(logInfo ?? logWarn, msg);

        try
        {
            CompatRecoveryPolicy effectivePolicy = policy
                ?? (policyProvider != null ? policyProvider() : CompatRecoveryPolicy.Default);
            if (!effectivePolicy.AutoUpdateInstall)
            {
                warn("15.0 兼容恢复：配置 auto_update_install=false，仅告警不自动下载或安装，请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。");
                return CompatUpdateOutcome.SkippedInstallDisabled;
            }

            bool allowPre = effectivePolicy.AllowPreRelease;

            if (current == null)
            {
                warn("15.0 兼容恢复失败：当前版本号为空，请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。");
                return CompatUpdateOutcome.Failed;
            }

            HttpClient http = httpClient ?? DefaultHttp.Value;

            // 步骤 1：先请求 /releases/latest
            CompatReleaseCandidate? candidate = null;
            var (latestJson, latestErr) = await TryFetchStringWithDetailAsync(http, LatestReleaseApiUrl, ct).ConfigureAwait(false);
            JObject? latestObj = TryParseJObject(latestJson);
            bool latestOk = latestObj != null;
            if (latestObj != null)
                candidate = TryPickFromSingleRelease(latestObj, current, is15, allowPre);

            // 步骤 2：latest 无兼容命中时回退至 /releases?per_page=10（跳过 draft，仅当 allowPre=true 时允许 prerelease）
            string? listJson = null;
            JArray? listArr = null;
            bool listOk = false;
            string? listErr = null;
            if (candidate == null)
            {
                (listJson, listErr) = await TryFetchStringWithDetailAsync(http, ReleasesListApiUrl, ct).ConfigureAwait(false);
                listArr = TryParseJArray(listJson);
                listOk = listArr != null;
                candidate = SelectRecoveryCandidate(latestRelease: null, listArr, current, is15, allowPre);
            }

            CompatReleaseScanSummary summary = SummarizeScannedReleases(
                latestObj,
                listArr,
                latestEndpointOk: latestOk,
                listEndpointOk: listOk,
                latestError: latestErr ?? (latestJson != null && !latestOk ? "latest 响应不是合法 JSON" : null),
                listError: listErr ?? (listJson != null && !listOk ? "releases 列表响应不是合法 JSON" : null));

            if (candidate == null)
            {
                warn(FormatNoCompatibleReleaseMessage(current, is15, summary, allowPre));
                return CompatUpdateOutcome.NoCompatibleRelease;
            }

            string latestLabel = string.IsNullOrWhiteSpace(summary.LatestTagSeen) ? candidate.TagName : summary.LatestTagSeen!;
            info($"15.0 兼容恢复：已扫描 {summary.ScannedCount} 个发布（最新标签：{latestLabel}），" +
                 $"选中发布 {candidate.TagName}（资产 {candidate.AssetName}），准备强制下载...");

            Assembly selfAsm = typeof(Sl15CompatRecovery).Assembly;
            string asmName = expectedAsmName ?? selfAsm.GetName().Name ?? "SLDataAPI";

            // 延迟解析自身 DLL 路径：此时网络查询已完成，LabAPI 构造后写入的 Plugin.FilePath 通常已就绪；
            // 若仍为空再回退至 Assembly.Location / URI 解码后的 CodeBase。
            string? resolvedSelfPath = await ResolveSelfPathLazyAsync(
                selfPath,
                selfPathProvider,
                allowAssemblyFallback ? selfAsm : null,
                asmName,
                ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(resolvedSelfPath) || !File.Exists(resolvedSelfPath))
            {
                warn($"15.0 兼容恢复失败：已选中兼容发布 {candidate.TagName}（资产 {candidate.AssetName}），" +
                     "但找不到自身 DLL 路径（LabAPI FilePath / Assembly.Location / CodeBase 均不可用），" +
                     "请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新。");
                return CompatUpdateOutcome.Failed;
            }

            byte[]? data = await UpdateCheckLogic.DownloadDllBoundedAsync(
                http, candidate.DownloadUrl, UpdateCheckLogic.MaxDllBytes, warn, ct).ConfigureAwait(false);
            if (data == null)
                return CompatUpdateOutcome.Failed;

            string incomingSha256Short = FormatShortSha256(UpdateCheckLogic.ComputeSha256(data));
            info($"15.0 兼容恢复：资产 {candidate.AssetName}（{candidate.TagName}）下载完成" +
                 $"（{data.Length} 字节，SHA-256：{incomingSha256Short}...），正在校验 SHA-256 与程序集签名并替换磁盘文件...");

            byte[]? curToken = useCustomPublicKeyToken
                ? customPublicKeyToken
                : selfAsm.GetName().GetPublicKeyToken();

            PluginDllInstallStatus status = UpdateCheckLogic.VerifyAndInstallPluginDll(
                data,
                resolvedSelfPath!,
                targetPath: resolvedSelfPath!,
                expectedAsmName: asmName,
                currentPublicKeyToken: curToken,
                skipIfSameSha256: true,
                logWarn: warn);

            switch (status)
            {
                case PluginDllInstallStatus.SkippedIdentical:
                    warn($"15.0 兼容恢复：SHA-256 校验结果一致（{incomingSha256Short}...），" +
                         $"远程资产 {candidate.AssetName}（{candidate.TagName}）与当前磁盘文件完全一致，跳过覆盖。");
                    return CompatUpdateOutcome.SkippedIdentical;

                case PluginDllInstallStatus.Installed:
                    string fileName = Path.GetFileName(resolvedSelfPath!);
                    warn(
                        $"15.0 兼容恢复：SHA-256 校验通过（新文件 {incomingSha256Short}... 与当前文件不同）且程序集/强名称验签通过；" +
                        $"已强制更新至 {candidate.TagName}（资产 {candidate.AssetName}），" +
                        $"{fileName} 已替换（旧版已备份为 {fileName}.bak），需重启服务器生效。");
                    return CompatUpdateOutcome.Updated;

                default:
                    return CompatUpdateOutcome.Failed;
            }
        }
        catch (Exception ex)
        {
            warn($"15.0 兼容恢复失败（请前往 https://github.com/DNTOF/SLDataAPI/releases 手动更新）: {ex.Message}");
            return CompatUpdateOutcome.Failed;
        }
    }

    private static async Task<string?> ResolveSelfPathLazyAsync(
        string? explicitSelfPath,
        Func<string?>? selfPathProvider,
        Assembly? fallbackAssembly,
        string? expectedAsmName,
        CancellationToken ct)
    {
        string? asmLocation = null;
        string? asmCodeBase = null;
        if (fallbackAssembly != null)
        {
            try { asmLocation = fallbackAssembly.Location; } catch { /* ignore */ }
            try
            {
#if NET5_0_OR_GREATER
#pragma warning disable SYSLIB0012
#endif
                asmCodeBase = fallbackAssembly.CodeBase;
#if NET5_0_OR_GREATER
#pragma warning restore SYSLIB0012
#endif
            }
            catch { /* ignore */ }
        }

        string? lazyPath = SafeInvokeProvider(selfPathProvider);
        string? resolved = ResolveSelfPath(
            explicitSelfPath,
            lazyPath,
            asmLocation,
            asmCodeBase,
            File.Exists,
            expectedAsmName);
        if (!string.IsNullOrEmpty(resolved))
            return resolved;

        if (selfPathProvider != null)
        {
            for (int i = 0; i < LazySelfPathRetryCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(LazySelfPathRetryDelayMs, ct).ConfigureAwait(false);
                lazyPath = SafeInvokeProvider(selfPathProvider);
                resolved = ResolveSelfPath(
                    explicitSelfPath,
                    lazyPath,
                    asmLocation,
                    asmCodeBase,
                    File.Exists,
                    expectedAsmName);
                if (!string.IsNullOrEmpty(resolved))
                    return resolved;
            }
        }

        return null;
    }

    private static string? SafeInvokeProvider(Func<string?>? provider)
    {
        if (provider == null)
            return null;
        try { return provider(); }
        catch { return null; }
    }

    private static bool IsExistingPath(string? path, Func<string, bool> exists)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try { return exists(path!.Trim()); }
        catch { return false; }
    }

    private static bool IsMatchingAssemblyFallback(
        string candidatePath,
        string? expectedAssemblyName,
        Func<string, string?>? readAssemblyName)
    {
        if (string.IsNullOrWhiteSpace(expectedAssemblyName))
            return true;

        string expected = expectedAssemblyName!.Trim();
        string fileName = Path.GetFileName(candidatePath);
        if (string.Equals(fileName, expected + ".dll", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            string? actualName = readAssemblyName != null
                ? readAssemblyName(candidatePath)
                : AssemblyName.GetAssemblyName(candidatePath).Name;
            return !string.IsNullOrWhiteSpace(actualName) &&
                   string.Equals(actualName!.Trim(), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string FormatShortSha256(byte[] hash)
    {
        if (hash == null || hash.Length == 0)
            return "";
        int len = Math.Min(6, hash.Length);
        char[] chars = new char[len * 2];
        const string Hex = "0123456789abcdef";
        for (int i = 0; i < len; i++)
        {
            byte b = hash[i];
            chars[i * 2] = Hex[b >> 4];
            chars[i * 2 + 1] = Hex[b & 0x0F];
        }
        return new string(chars);
    }

    private static async Task<(string? Body, string? Error)> TryFetchStringWithDetailAsync(
        HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string reason = string.IsNullOrWhiteSpace(resp.ReasonPhrase)
                    ? $"HTTP {(int)resp.StatusCode}"
                    : $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
                return (null, reason);
            }
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return (body, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "请求超时");
        }
        catch (Exception ex)
        {
            return (null, $"{ex.GetType().Name}: {ex.Message}");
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
        foreach (Assembly asm in loadedAssemblies)
        {
            string? shortName = GetAssemblyShortName(asm);
            if (IsSkippableNonGameAssembly(shortName))
                continue;

            string? version = TryReadGameVersionFromAssembly(asm, allowExportedScan: false);
            if (IsVersion15String(version))
                return version;
        }
        return null;
    }

    private static bool IsSkippableNonGameAssembly(string? shortName)
    {
        if (string.IsNullOrWhiteSpace(shortName))
            return false;
        string n = shortName!;
        return string.Equals(n, "mscorlib", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(n, "netstandard", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(n, "System", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(n, "UnityEngine", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("UnityEngine.", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("Unity.", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("Newtonsoft.", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(n, "YamlDotNet", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(n, "0Harmony", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("BouncyCastle.", StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryReadGameVersionFromAssembly(Assembly asm, bool allowExportedScan)
    {
        for (int i = 0; i < VersioningTypeCandidates.Length; i++)
        {
            Type? versionType;
            try
            {
                versionType = asm.GetType(VersioningTypeCandidates[i], throwOnError: false);
            }
            catch
            {
                continue;
            }

            if (versionType == null)
                continue;

            string? text = TryReadVersionMembersFromType(versionType);
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        if (allowExportedScan)
        {
            Type[] exported;
            try
            {
                exported = asm.GetExportedTypes();
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < exported.Length; i++)
            {
                Type t = exported[i];
                if (t == null || t.Name.IndexOf("Version", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                string? text = TryReadVersionMembersFromType(t);
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }

        return null;
    }

    private static string? TryReadVersionMembersFromType(Type versionType)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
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
                if (mv != null)
                {
                    int major = Convert.ToInt32(mv, CultureInfo.InvariantCulture);
                    if (major >= 15)
                        return major.ToString(CultureInfo.InvariantCulture) + ".0.0";
                }
            }

            PropertyInfo? majorProp = versionType.GetProperty("Major", Flags);
            if (majorProp != null)
            {
                object? mv = majorProp.GetValue(null, null);
                if (mv != null)
                {
                    int major = Convert.ToInt32(mv, CultureInfo.InvariantCulture);
                    if (major >= 15)
                        return major.ToString(CultureInfo.InvariantCulture) + ".0.0";
                }
            }
        }
        catch
        {
            /* 忽略单个类型反射异常 */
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
