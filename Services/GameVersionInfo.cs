// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace SLDataAPI.Services;

/// <summary>解析后的 SCP:SL 游戏版本结构（纯数据，无 Unity / LabAPI 依赖）。</summary>
public readonly struct ParsedGameVersion : IEquatable<ParsedGameVersion>
{
    public string Raw { get; }
    public int Major { get; }
    public int Minor { get; }
    public int Revision { get; }
    public string Suffix { get; }
    public bool IsValid { get; }

    /// <summary>是否为主版本 ≥ 15（即 SCP:SL 15.0 及后续版本）。</summary>
    public bool Is15OrNewer => IsValid && Major >= 15;

    /// <summary>版本后缀是否表示预发布 / 测试通道（beta / rc / preview / nightly / dev / demo）。</summary>
    public bool IsPreRelease => IsValid && GameVersionInfo.IsPreReleaseSuffix(Suffix);

    public ParsedGameVersion(string raw, int major, int minor, int revision, string suffix, bool isValid)
    {
        Raw = raw ?? "";
        Major = major;
        Minor = minor;
        Revision = revision;
        Suffix = suffix ?? "";
        IsValid = isValid;
    }

    public static ParsedGameVersion Invalid(string? raw = null) =>
        new ParsedGameVersion(raw ?? "", 0, 0, 0, "", isValid: false);

    public bool Equals(ParsedGameVersion other) =>
        IsValid == other.IsValid &&
        Major == other.Major &&
        Minor == other.Minor &&
        Revision == other.Revision &&
        string.Equals(Suffix, other.Suffix, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is ParsedGameVersion other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = IsValid ? 1 : 0;
            h = (h * 397) ^ Major;
            h = (h * 397) ^ Minor;
            h = (h * 397) ^ Revision;
            h = (h * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Suffix ?? "");
            return h;
        }
    }

    public override string ToString() =>
        !IsValid
            ? Raw
            : string.IsNullOrEmpty(Suffix)
                ? $"{Major}.{Minor}.{Revision}"
                : $"{Major}.{Minor}.{Revision}-{Suffix}";
}

/// <summary>通过反射探测到的游戏运行时版本与框架快照（纯数据，无游戏程序集静态引用）。</summary>
public sealed class GameVersionSnapshot
{
    public string VersionString { get; }
    public ParsedGameVersion Parsed { get; }
    public string ActiveHoliday { get; }
    public string BuildType { get; }
    public string BuildDescription { get; }
    public string BuildTimestamp { get; }
    public string LabApiVersion { get; }
    public string VersioningAssembly { get; }
    public bool Is15Runtime { get; }

    public GameVersionSnapshot(
        string versionString,
        ParsedGameVersion parsed,
        string activeHoliday,
        string buildType,
        string buildDescription,
        string buildTimestamp,
        string labApiVersion,
        string versioningAssembly,
        bool is15Runtime)
    {
        VersionString = versionString ?? "";
        Parsed = parsed;
        ActiveHoliday = string.IsNullOrWhiteSpace(activeHoliday) ? "None" : activeHoliday;
        BuildType = buildType ?? "";
        BuildDescription = buildDescription ?? "";
        BuildTimestamp = buildTimestamp ?? "";
        LabApiVersion = labApiVersion ?? "";
        VersioningAssembly = versioningAssembly ?? "";
        Is15Runtime = is15Runtime;
    }
}

/// <summary>
/// SCP:SL 游戏版本解析与跨程序集反射探测（纯逻辑，无 Unity / LabAPI / 游戏 DLL 静态依赖，可供单元测试直接链接）。
///
/// 14.2.x 中 <c>GameCore.Version</c> 与 <c>BuildData</c> 位于 <c>Assembly-CSharp.dll</c>；
/// 15.0 中二者整体迁移至 <c>Northwood.Versioning.dll</c>（命名空间不变，
/// <c>BuildData</c> 常量公开化，<c>VersionString</c> 如 <c>"15.0.0-public-beta-early-750ba439"</c>）。
/// 本类统一通过 <see cref="ReflectionLookup"/> 按类型名跨程序集读取，绝不因拆包抛出加载异常。
/// </summary>
public static class GameVersionInfo
{
    private static readonly Regex VersionPattern = new Regex(
        @"^v?(?<major>\d+)\.(?<minor>\d+)(?:\.(?<rev>\d+)(?:\.\d+)?)?(?:(?:[-_\s]+(?<suffix>[^+]+?))?(?:\+.*)?)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PreReleaseTokenPattern = new Regex(
        @"(?<![A-Za-z0-9])(?:public-beta|private-beta|beta|rc|preview|pre|alpha|development|dev|nightly|demo|canary)\d*(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TrailingZeroQuadVersionPattern = new Regex(
        @"^(?<tri>\d+\.\d+\.\d+)\.0$",
        RegexOptions.Compiled);

    /// <summary>
    /// 规范化版本号文本（纯逻辑）：
    ///   - 去除首尾空白；
    ///   - 去除紧跟数字前导的 <c>v</c>/<c>V</c>；
    ///   - 剥离 <c>+buildMetadata</c>（如构建工具附加的提交哈希）；
    ///   - 四段纯数字且末段为 <c>.0</c>（如 <c>1.2.0.0</c>）精简为三段（<c>1.2.0</c>）；
    ///     非零末段与预发布后缀原样保留。
    /// </summary>
    public static string NormalizeVersionText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        string s = raw!.Trim();
        if (s.Length >= 2 && (s[0] == 'v' || s[0] == 'V') && char.IsDigit(s[1]))
            s = s.Substring(1);

        int plus = s.IndexOf('+');
        if (plus >= 0)
            s = s.Substring(0, plus).TrimEnd();

        if (s.Length == 0)
            return "";

        var quad = TrailingZeroQuadVersionPattern.Match(s);
        if (quad.Success)
            return quad.Groups["tri"].Value;

        return s;
    }

    /// <summary>
    /// 通过反射安全读取程序集版本号（绝不抛异常）：
    /// 依次尝试 <see cref="AssemblyInformationalVersionAttribute"/>、
    /// <see cref="AssemblyFileVersionAttribute"/> 与 <see cref="AssemblyName.Version"/>，
    /// 并经 <see cref="NormalizeVersionText"/> 规范化；无法获取时返回空字符串。
    /// </summary>
    public static string ReadAssemblyVersion(Assembly? assembly)
    {
        if (assembly == null)
            return "";

        try
        {
            var infoAttr = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            string info = NormalizeVersionText(infoAttr?.InformationalVersion);
            if (!string.IsNullOrEmpty(info))
                return info;
        }
        catch
        {
            // 忽略特性反射异常
        }

        try
        {
            var fileAttr = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>();
            string fileVer = NormalizeVersionText(fileAttr?.Version);
            if (!string.IsNullOrEmpty(fileVer))
                return fileVer;
        }
        catch
        {
            // 忽略特性反射异常
        }

        try
        {
            Version? asmVer = assembly.GetName().Version;
            if (asmVer != null)
                return NormalizeVersionText(asmVer.ToString());
        }
        catch
        {
            // 忽略程序集名读取异常
        }

        return "";
    }

    /// <summary>
    /// 通过反射安全探测当前运行时已加载的 LabAPI 版本（绝不抛异常）：
    /// 优先读取 <c>LabApi.Features.LabApiProperties</c> 的公开版本成员，
    /// 不可用时回退读取已加载 <c>LabApi</c> 程序集的元数据版本；探测失败返回空字符串。
    /// </summary>
    public static string ProbeLabApiVersion()
    {
        var labPropsType = ReflectionLookup.FindType("LabApi.Features.LabApiProperties");
        return ReadLabApiVersion(labPropsType, FindLoadedAssemblyByShortName("LabApi"));
    }

    /// <summary>
    /// 从指定 LabAPI 属性类型与回退程序集解析 LabAPI 版本号（纯逻辑，供单元测试覆盖属性优先、程序集回退与探测失败路径）。
    /// </summary>
    public static string ReadLabApiVersion(Type? labApiPropertiesType, Assembly? fallbackLabApiAssembly = null)
    {
        string fromProps = ReadLabApiVersionFromType(labApiPropertiesType);
        if (!string.IsNullOrEmpty(fromProps))
            return fromProps;

        return ReadAssemblyVersion(fallbackLabApiAssembly);
    }

    /// <summary>
    /// 解析 SCP:SL 版本字符串（支持 <c>"14.2.8"</c>、<c>"14.2.8-release-halloween-963b276a"</c>、
    /// <c>"15.0.0-public-beta-early-750ba439"</c>、<c>"v15.0"</c> 等）。
    /// </summary>
    public static ParsedGameVersion Parse(string? versionString)
    {
        if (string.IsNullOrWhiteSpace(versionString))
            return ParsedGameVersion.Invalid(versionString);

        string trimmed = versionString!.Trim();
        var m = VersionPattern.Match(trimmed);
        if (!m.Success)
            return ParsedGameVersion.Invalid(trimmed);

        if (!int.TryParse(m.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(m.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
        {
            return ParsedGameVersion.Invalid(trimmed);
        }

        int rev = 0;
        if (m.Groups["rev"].Success &&
            !int.TryParse(m.Groups["rev"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out rev))
        {
            return ParsedGameVersion.Invalid(trimmed);
        }

        string suffix = m.Groups["suffix"].Success ? m.Groups["suffix"].Value.Trim() : "";
        return new ParsedGameVersion(trimmed, major, minor, rev, suffix, isValid: true);
    }

    /// <summary>判断版本后缀是否属于测试 / 预发布通道。</summary>
    public static bool IsPreReleaseSuffix(string? suffix)
    {
        if (string.IsNullOrWhiteSpace(suffix))
            return false;
        return PreReleaseTokenPattern.IsMatch(suffix!);
    }

    /// <summary>
    /// 从当前进程已加载程序集（兼容 <c>Northwood.Versioning</c> 与 <c>Assembly-CSharp</c>）
    /// 读取游戏版本字符串；无法读取时返回空字符串。
    /// </summary>
    public static string ReadGameVersionString()
    {
        var versionType = ReflectionLookup.FindType("GameCore.Version");
        return ReadVersionStringFromType(versionType);
    }

    /// <summary>
    /// 从当前进程已加载程序集读取当前生效节日（<c>GameCore.Version.ActiveHoliday</c>）；
    /// 无法读取时回落为 <c>"None"</c>。
    /// </summary>
    public static string ReadActiveHoliday()
    {
        var versionType = ReflectionLookup.FindType("GameCore.Version");
        return ReadActiveHolidayFromType(versionType);
    }

    /// <summary>读取完整版本快照（纯反射，不抛异常）。</summary>
    public static GameVersionSnapshot ProbeCurrentRuntime()
    {
        var versionType = ReflectionLookup.FindType("GameCore.Version");
        var buildDataType = ReflectionLookup.FindType("BuildData");
        var labPropsType = ReflectionLookup.FindType("LabApi.Features.LabApiProperties");
        var snap = ReadFromTypes(versionType, buildDataType, labPropsType);
        if (string.IsNullOrEmpty(snap.LabApiVersion))
        {
            string fallbackLabVer = ReadAssemblyVersion(FindLoadedAssemblyByShortName("LabApi"));
            if (!string.IsNullOrEmpty(fallbackLabVer))
            {
                return new GameVersionSnapshot(
                    versionString: snap.VersionString,
                    parsed: snap.Parsed,
                    activeHoliday: snap.ActiveHoliday,
                    buildType: snap.BuildType,
                    buildDescription: snap.BuildDescription,
                    buildTimestamp: snap.BuildTimestamp,
                    labApiVersion: fallbackLabVer,
                    versioningAssembly: snap.VersioningAssembly,
                    is15Runtime: snap.Is15Runtime);
            }
        }

        return snap;
    }

    /// <summary>
    /// 从指定反射类型读取完整版本快照（供单测使用假类型验证 14.x / 15.0 两套布局）。
    /// </summary>
    public static GameVersionSnapshot ReadFromTypes(
        Type? versionType,
        Type? buildDataType = null,
        Type? labApiPropertiesType = null)
    {
        string versionStr = ReadVersionStringFromType(versionType);
        ParsedGameVersion parsed = Parse(versionStr);

        string holiday = ReadActiveHolidayFromType(versionType);
        string buildType = ReadStaticMemberAsString(versionType, "BuildType");
        string buildDesc = ReadStaticMemberAsString(buildDataType, "BuildDescription");
        string buildTime = ReadStaticMemberAsString(buildDataType, "BuildTimestamp");
        string labVer = ReadLabApiVersionFromType(labApiPropertiesType);
        string verAsm = SafeAssemblyShortName(versionType);

        bool is15 = parsed.Is15OrNewer ||
                    string.Equals(verAsm, "Northwood.Versioning", StringComparison.OrdinalIgnoreCase);

        return new GameVersionSnapshot(
            versionString: versionStr,
            parsed: parsed,
            activeHoliday: holiday,
            buildType: buildType,
            buildDescription: buildDesc,
            buildTimestamp: buildTime,
            labApiVersion: labVer,
            versioningAssembly: verAsm,
            is15Runtime: is15);
    }

    internal static string ReadVersionStringFromType(Type? versionType)
    {
        if (versionType == null)
            return "";

        string direct = ReadStaticMemberAsString(versionType, "VersionString");
        if (!string.IsNullOrWhiteSpace(direct))
            return direct;

        if (TryReadStaticInt(versionType, "Major", out int major))
        {
            TryReadStaticInt(versionType, "Minor", out int minor);
            TryReadStaticInt(versionType, "Revision", out int rev);
            return $"{major}.{minor}.{rev}";
        }

        return "";
    }

    internal static string ReadActiveHolidayFromType(Type? versionType)
    {
        if (versionType == null)
            return "None";
        string val = ReadStaticMemberAsString(versionType, "ActiveHoliday");
        return string.IsNullOrWhiteSpace(val) ? "None" : val;
    }

    private static string ReadLabApiVersionFromType(Type? labPropsType)
    {
        if (labPropsType == null)
            return "";
        string current = NormalizeVersionText(ReadStaticMemberAsString(labPropsType, "CurrentVersion"));
        if (!string.IsNullOrEmpty(current))
            return current;
        string compiled = NormalizeVersionText(ReadStaticMemberAsString(labPropsType, "CompiledVersion"));
        if (!string.IsNullOrEmpty(compiled))
            return compiled;
        return NormalizeVersionText(ReadStaticMemberAsString(labPropsType, "Version"));
    }

    private static Assembly? FindLoadedAssemblyByShortName(string shortName)
    {
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (string.Equals(asm.GetName().Name, shortName, StringComparison.OrdinalIgnoreCase))
                        return asm;
                }
                catch
                {
                    // 忽略动态或受损程序集
                }
            }
        }
        catch
        {
            // 忽略 AppDomain 查询异常
        }

        return null;
    }

    private static string ReadStaticMemberAsString(Type? type, string memberName)
    {
        if (type == null)
            return "";
        var m = ReflectionLookup.FindMember(type, memberName);
        if (ReflectionLookup.TryGetValue(m, null, out object? val) && val != null)
            return val.ToString()?.Trim() ?? "";
        return "";
    }

    private static bool TryReadStaticInt(Type? type, string memberName, out int result)
    {
        result = 0;
        if (type == null)
            return false;
        var m = ReflectionLookup.FindMember(type, memberName);
        if (!ReflectionLookup.TryGetValue(m, null, out object? val) || val == null)
            return false;
        try
        {
            result = Convert.ToInt32(val, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SafeAssemblyShortName(Type? type)
    {
        try { return type?.Assembly.GetName().Name ?? ""; }
        catch { return ""; }
    }
}
