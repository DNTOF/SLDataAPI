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
        @"^v?(?<major>\d+)\.(?<minor>\d+)(?:\.(?<rev>\d+))?(?:[-_\s]+(?<suffix>.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PreReleaseTokenPattern = new Regex(
        @"(?<![A-Za-z0-9])(?:public-beta|private-beta|beta|rc|preview|pre|alpha|development|dev|nightly|demo|canary)\d*(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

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
        return ReadFromTypes(versionType, buildDataType, labPropsType);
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
        string compiled = ReadStaticMemberAsString(labPropsType, "CompiledVersion");
        if (!string.IsNullOrWhiteSpace(compiled))
            return compiled;
        return ReadStaticMemberAsString(labPropsType, "CurrentVersion");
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
