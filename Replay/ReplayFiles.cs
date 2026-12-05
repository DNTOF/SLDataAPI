// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SLDataAPI.Replay;

/// <summary>
/// 回合移动回放（beta）文件名、ID 校验、配置钳制、目录边界与保留分组纯逻辑辅助
/// （仅依赖 BCL，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 一局回放在 Replays 目录下可能产出以下同组文件（共享基础名 &lt;base&gt; = replay_round_&lt;n&gt;_&lt;yyyyMMdd_HHmmss&gt;）：
///   - &lt;base&gt;.frames.jsonl.sldtmp   回合进行中逐帧写入的临时 JSON Lines 文件（定稿打包成功后删除）
///   - &lt;base&gt;.sldreplay.zip.sldtmp  定稿打包临时 zip（写完后原子改名为 .sldreplay.zip）
///   - &lt;base&gt;.sldreplay.zip         定稿归档包（含 map.json 与 frames.jsonl；列表/读取据此判定 finalized: true）
/// </summary>
public static class ReplayFiles
{
    public const string ReplayRoundPrefix = "replay_round_";
    public const string DefaultDirName = "Replays";

    public const string ZipSuffix = ".sldreplay.zip";
    public const string ZipTempSuffix = ".sldreplay.zip.sldtmp";
    public const string FramesTempSuffix = ".frames.jsonl.sldtmp";
    public const string MapTempSuffix = ".map.json.sldtmp";
    public const string FramesLooseSuffix = ".frames.jsonl";
    public const string MapLooseSuffix = ".map.json";

    public const string MapEntryName = "map.json";
    public const string FramesEntryName = "frames.jsonl";

    public const int DefaultMaxRounds = 5;
    public const int MinMaxRounds = 1;
    public const int MaxMaxRounds = 50;

    public const long DefaultMaxFrameBytes = 33_554_432L;  // 32 MiB
    public const long MinMaxFrameBytes = 1_048_576L;       // 1 MiB
    public const long MaxMaxFrameBytes = 536_870_912L;     // 512 MiB

    private static readonly Regex ReplayIdRegex = new Regex(
        @"\Areplay_round_([0-9]{1,9})_([0-9]{8})_([0-9]{6})\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>钳制回放保留局数：≤0 取默认 5，其余钳制在 1..50。</summary>
    public static int ClampMaxRounds(int value)
    {
        if (value <= 0) return DefaultMaxRounds;
        if (value < MinMaxRounds) return MinMaxRounds;
        if (value > MaxMaxRounds) return MaxMaxRounds;
        return value;
    }

    /// <summary>钳制单局未压缩 frames.jsonl 最大字节数：≤0 取默认 32 MiB，其余钳制在 1 MiB..512 MiB。</summary>
    public static long ClampMaxFrameBytes(long value)
    {
        if (value <= 0) return DefaultMaxFrameBytes;
        if (value < MinMaxFrameBytes) return MinMaxFrameBytes;
        if (value > MaxMaxFrameBytes) return MaxMaxFrameBytes;
        return value;
    }

    /// <summary>
    /// 解析默认回放目录：<c>%AppData%/SCP Secret Laboratory/SLDataAPI/Replays</c>（与 <c>VoiceRecords</c> 同级）。
    /// </summary>
    public static string ResolveDefaultDir() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SCP Secret Laboratory",
            "SLDataAPI",
            DefaultDirName);

    /// <summary>生成单局回放基础名：<c>replay_round_&lt;n&gt;_&lt;yyyyMMdd_HHmmss&gt;</c>（使用本地时间，与语音录音一致）。</summary>
    public static string FormatRoundBase(int roundNumber, DateTime localRoundStart)
    {
        int safeRound = roundNumber < 1 ? 1 : (roundNumber > 999_999_999 ? 999_999_999 : roundNumber);
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}{1}_{2:yyyyMMdd_HHmmss}",
            ReplayRoundPrefix,
            safeRound,
            localRoundStart);
    }

    public static string ZipFileName(string roundBase) => (roundBase ?? "") + ZipSuffix;

    public static string ZipTempFileName(string roundBase) => (roundBase ?? "") + ZipTempSuffix;

    public static string FramesTempFileName(string roundBase) => (roundBase ?? "") + FramesTempSuffix;

    public static string MapDownloadFileName(string roundBase) => (roundBase ?? "") + MapLooseSuffix;

    public static string FramesDownloadFileName(string roundBase) => (roundBase ?? "") + FramesLooseSuffix;

    /// <summary>校验回放 ID 是否严格匹配 <c>^replay_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$</c>。</summary>
    public static bool IsValidReplayId(string? id) =>
        !string.IsNullOrEmpty(id) && ReplayIdRegex.IsMatch(id!);

    /// <summary>解析合法回放 ID 中的局号与本地开始时间。</summary>
    public static bool TryParseReplayId(string? id, out int roundNumber, out DateTimeOffset? startedAt)
    {
        roundNumber = 0;
        startedAt = null;
        if (string.IsNullOrEmpty(id))
            return false;

        Match m = ReplayIdRegex.Match(id!);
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

    /// <summary>
    /// 把回放文件名（或完整路径）归到局基础名：识别并剥离
    /// <c>.sldreplay.zip.sldtmp</c> / <c>.sldreplay.zip</c> / <c>.frames.jsonl.sldtmp</c> /
    /// <c>.map.json.sldtmp</c> / <c>.frames.jsonl</c> / <c>.map.json</c> 后缀。
    /// </summary>
    public static string RoundBaseOf(string? fileName)
    {
        string name = ExtractFileName(fileName);
        if (name.Length == 0)
            return "";

        if (EndsWithIgnoreCase(name, ZipTempSuffix))
            return name.Substring(0, name.Length - ZipTempSuffix.Length);
        if (EndsWithIgnoreCase(name, ZipSuffix))
            return name.Substring(0, name.Length - ZipSuffix.Length);
        if (EndsWithIgnoreCase(name, FramesTempSuffix))
            return name.Substring(0, name.Length - FramesTempSuffix.Length);
        if (EndsWithIgnoreCase(name, MapTempSuffix))
            return name.Substring(0, name.Length - MapTempSuffix.Length);
        if (EndsWithIgnoreCase(name, FramesLooseSuffix))
            return name.Substring(0, name.Length - FramesLooseSuffix.Length);
        if (EndsWithIgnoreCase(name, MapLooseSuffix))
            return name.Substring(0, name.Length - MapLooseSuffix.Length);

        int fallbackDot = name.LastIndexOf('.');
        return fallbackDot > 0 ? name.Substring(0, fallbackDot) : name;
    }

    /// <summary>判断文件名（或路径）是否为本插件产出的回放文件（<c>replay_round_*</c> 且后缀属于回放文件族）。</summary>
    public static bool IsReplayFileName(string? fileName)
    {
        string name = ExtractFileName(fileName);
        if (name.Length <= ReplayRoundPrefix.Length)
            return false;
        if (!name.StartsWith(ReplayRoundPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        bool knownSuffix =
            EndsWithIgnoreCase(name, ZipTempSuffix) ||
            EndsWithIgnoreCase(name, ZipSuffix) ||
            EndsWithIgnoreCase(name, FramesTempSuffix) ||
            EndsWithIgnoreCase(name, MapTempSuffix) ||
            EndsWithIgnoreCase(name, FramesLooseSuffix) ||
            EndsWithIgnoreCase(name, MapLooseSuffix);

        if (!knownSuffix)
            return false;

        string roundBase = RoundBaseOf(name);
        return roundBase.Length > ReplayRoundPrefix.Length &&
               roundBase.StartsWith(ReplayRoundPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 校验候选文件路径严格位于基准目录内（完整规范化前缀边界检查，不误放行同前缀兄弟目录如 Replays2）。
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
    /// 按局基础名分组，保留最近 <paramref name="maxRounds"/> 局，返回待清理的旧局文件路径列表。
    /// 若提供 <paramref name="activeRoundBase"/>，正在录制中的局绝不参与计数或清理。
    /// <paramref name="maxRounds"/> &lt;= 0 时不清理，返回空列表。
    /// </summary>
    public static IReadOnlyList<string> SelectExpiredFiles(
        IEnumerable<(string Path, DateTime LastWriteUtc)>? files,
        int maxRounds,
        string? activeRoundBase = null)
    {
        if (maxRounds <= 0 || files == null)
            return Array.Empty<string>();

        var entries = files.Where(x => !string.IsNullOrWhiteSpace(x.Path)).ToList();
        if (entries.Count == 0)
            return Array.Empty<string>();

        string? active = string.IsNullOrWhiteSpace(activeRoundBase) ? null : activeRoundBase!.Trim();

        var groups = entries
            .GroupBy(x => RoundBaseOf(x.Path), StringComparer.OrdinalIgnoreCase)
            .Where(g => active == null || !string.Equals(g.Key, active, StringComparison.OrdinalIgnoreCase))
            .Select(g => new
            {
                Base = g.Key,
                Latest = g.Max(x => x.LastWriteUtc),
                Files = g.Select(x => x.Path).ToList(),
            })
            .OrderByDescending(g => g.Latest)
            .ThenByDescending(g => g.Base, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var toDelete = new List<string>();
        foreach (var old in groups.Skip(maxRounds))
            toDelete.AddRange(old.Files);
        return toDelete;
    }

    internal static string? TryNormalizeDirectory(string? dir)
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

    private static bool EndsWithIgnoreCase(string value, string suffix) =>
        value.Length > suffix.Length && value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    private static string ExtractFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        string trimmed = path!.Trim().TrimEnd('/', '\\');
        if (trimmed.Length == 0)
            return "";
        int slash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
    }
}
