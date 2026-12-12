// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace SLDataAPI.Services;

/// <summary>出厂重置计算结果：精确列出待删除文件、待清理空子目录与被保留的审计文件。</summary>
public sealed class FactoryResetPlanResult
{
    public IReadOnlyList<string> DeleteFiles { get; }
    public IReadOnlyList<string> DeleteDirectories { get; }
    public IReadOnlyList<string> KeepFiles { get; }

    public FactoryResetPlanResult(
        IReadOnlyList<string> deleteFiles,
        IReadOnlyList<string> deleteDirectories,
        IReadOnlyList<string> keepFiles)
    {
        DeleteFiles = deleteFiles;
        DeleteDirectories = deleteDirectories;
        KeepFiles = keepFiles;
    }
}

/// <summary>出厂重置二次确认挑战（4 位数字确认码，120 秒有效）。</summary>
public sealed class FactoryResetChallenge
{
    public string Code { get; }
    public DateTime IssuedUtc { get; }
    public DateTime ExpiresUtc { get; }

    public FactoryResetChallenge(string code, DateTime issuedUtc, DateTime expiresUtc)
    {
        Code = code;
        IssuedUtc = issuedUtc;
        ExpiresUtc = expiresUtc;
    }
}

/// <summary>重置命令解析动作类型。</summary>
public enum FactoryResetCommandAction
{
    Begin = 0,
    ConfirmShort = 1,
    ConfirmLegacy = 2,
    UsageError = 3,
}

/// <summary>本地控制台 <c>sldataapi reset</c> / <c>factory-reset</c> 参数解析结果。</summary>
public sealed class FactoryResetParsedArgs
{
    public FactoryResetCommandAction Action { get; }
    public string Code { get; }
    public string Keyword { get; }

    public FactoryResetParsedArgs(FactoryResetCommandAction action, string code = "", string keyword = "")
    {
        Action = action;
        Code = code ?? "";
        Keyword = keyword ?? "";
    }
}

/// <summary>
/// 出厂重置规划与执行纯逻辑（无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 清理范围：插件配置目录与数据目录下的全部 SLDataAPI 状态与配置文件（apikey.config 含 root、
/// ip-bans.json、自签 TLS 证书与密码文件、reports.json、update_check_state.json、一次性文件、缓存与插件 config.yml）。
/// 保留范围：控制审计日志、终端审计日志与危险区审计日志（包括自定义路径指向其他目录时）；
/// 语音录音与回放目录/文件（VoiceRecords / Replays / voice_round_* / replay_round_*）属于用户数据，原样保留不触碰；
/// 已安装的 LabAPI / EXILED 游戏插件亦不触碰。
/// </summary>
public static class FactoryResetPlan
{
    public const string ConfirmKeyword = "ERASE";
    public static readonly TimeSpan ConfirmationTtl = TimeSpan.FromSeconds(120);

    public const int CodeLength = 4;
    private const int MinNumericCode = 1000;
    private const int NumericCodeRange = 9000; // 1000..9999

    /// <summary>
    /// 解析 <c>sldataapi reset</c> / <c>sldataapi factory-reset</c> 的参数：
    ///   - 无参数 → 第 1 步（签发 4 位数字确认码）；
    ///   - <c>&lt;code&gt;</c> → 简短第 2 步（直接确认，无需 confirm / ERASE）；
    ///   - <c>confirm &lt;code&gt; &lt;ERASE&gt;</c> → 兼容旧版格式。
    /// </summary>
    public static FactoryResetParsedArgs ParseCommandArgs(IReadOnlyList<string>? arguments)
    {
        if (arguments == null || arguments.Count == 0)
            return new FactoryResetParsedArgs(FactoryResetCommandAction.Begin);

        string first = (arguments[0] ?? "").Trim();
        if (string.Equals(first, "confirm", StringComparison.OrdinalIgnoreCase))
        {
            if (arguments.Count < 3)
                return new FactoryResetParsedArgs(FactoryResetCommandAction.UsageError);

            string code = (arguments[1] ?? "").Trim();
            string keyword = (arguments[2] ?? "").Trim();
            return new FactoryResetParsedArgs(FactoryResetCommandAction.ConfirmLegacy, code, keyword);
        }

        if (arguments.Count == 1 && first.Length > 0)
            return new FactoryResetParsedArgs(FactoryResetCommandAction.ConfirmShort, first);

        return new FactoryResetParsedArgs(FactoryResetCommandAction.UsageError);
    }

    /// <summary>
    /// 根据候选文件列表、受保护审计文件路径与插件配置文件路径，纯内存计算删除清单与保留清单。
    /// </summary>
    public static FactoryResetPlanResult ComputePlan(
        IEnumerable<string>? candidateFiles,
        IEnumerable<string>? protectedAuditPaths,
        string? pluginConfigPath = null,
        IEnumerable<string>? candidateDirectories = null,
        bool? caseInsensitivePaths = null)
    {
        bool ignoreCase = caseInsensitivePaths ?? (Path.DirectorySeparatorChar == '\\');
        StringComparer cmp = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        StringComparison strCmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var protectedSet = new HashSet<string>(cmp);
        if (protectedAuditPaths != null)
        {
            foreach (string p in protectedAuditPaths)
            {
                string? norm = TryNormalizePath(p);
                if (!string.IsNullOrEmpty(norm))
                    protectedSet.Add(norm!);
            }
        }

        var deleteSet = new HashSet<string>(cmp);
        var keepSet = new HashSet<string>(cmp);

        // 所有受保护审计路径都列入 KeepFiles（即使指向配置目录之外的自定义路径）
        foreach (string p in protectedSet)
            keepSet.Add(p);

        if (candidateFiles != null)
        {
            foreach (string raw in candidateFiles)
            {
                string? norm = TryNormalizePath(raw);
                if (string.IsNullOrEmpty(norm))
                    continue;

                if (protectedSet.Contains(norm!))
                    keepSet.Add(norm!);
                else
                    deleteSet.Add(norm!);
            }
        }

        if (!string.IsNullOrWhiteSpace(pluginConfigPath))
        {
            string? normCfg = TryNormalizePath(pluginConfigPath!);
            if (!string.IsNullOrEmpty(normCfg) && !protectedSet.Contains(normCfg!))
                deleteSet.Add(normCfg!);
        }

        // 计算可安全删除的子目录：绝不能包含任何保留文件的祖先目录
        var deleteDirSet = new HashSet<string>(cmp);
        if (candidateDirectories != null)
        {
            foreach (string rawDir in candidateDirectories)
            {
                string? normDir = TryNormalizePath(rawDir);
                if (string.IsNullOrEmpty(normDir))
                    continue;
                if (IsAncestorOfAny(normDir!, keepSet, strCmp))
                    continue;
                deleteDirSet.Add(normDir!);
            }
        }

        var deleteFiles = deleteSet.OrderBy(p => p, cmp).ToList();
        var keepFiles = keepSet.OrderBy(p => p, cmp).ToList();
        var deleteDirs = deleteDirSet
            .OrderByDescending(p => p.Length)
            .ThenBy(p => p, cmp)
            .ToList();

        return new FactoryResetPlanResult(deleteFiles, deleteDirs, keepFiles);
    }

    /// <summary>扫描真实目录（插件配置目录 / 数据目录）并生成出厂重置计划。录音与回放属于用户数据，原样保留。</summary>
    public static FactoryResetPlanResult ScanDirectories(
        IEnumerable<string>? directories,
        IEnumerable<string>? protectedAuditPaths,
        string? pluginConfigPath = null,
        IEnumerable<string>? protectedUserDataDirectories = null,
        IEnumerable<string>? extraDeleteFiles = null)
    {
        bool ignoreCase = Path.DirectorySeparatorChar == '\\';
        StringComparer cmp = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        StringComparison strCmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var scannedDirs = new HashSet<string>(cmp);
        var files = new List<string>();
        var subDirs = new List<string>();
        var extraAudit = new List<string>();
        var untouchedUserDataPaths = new List<string>();

        var userDataDirs = new List<string>();
        if (protectedUserDataDirectories != null)
        {
            foreach (string d in protectedUserDataDirectories)
            {
                string? normUd = TryNormalizePath(d);
                if (!string.IsNullOrEmpty(normUd))
                    userDataDirs.Add(normUd!);
            }
        }

        if (protectedAuditPaths != null)
        {
            foreach (string p in protectedAuditPaths)
            {
                if (!string.IsNullOrWhiteSpace(p))
                    extraAudit.Add(p);
            }
        }

        if (directories != null)
        {
            foreach (string rawDir in directories)
            {
                string? normDir = TryNormalizePath(rawDir);
                if (string.IsNullOrEmpty(normDir) || !scannedDirs.Add(normDir!))
                    continue;
                if (!Directory.Exists(normDir))
                    continue;

                try
                {
                    foreach (string f in Directory.GetFiles(normDir!, "*", SearchOption.AllDirectories))
                    {
                        string? normF = TryNormalizePath(f);
                        if (string.IsNullOrEmpty(normF))
                            continue;
                        if (IsProtectedUserDataPath(normF!, normDir!, userDataDirs, strCmp))
                        {
                            untouchedUserDataPaths.Add(normF!);
                            continue;
                        }
                        files.Add(f);
                        if (IsKnownAuditFileName(Path.GetFileName(f)))
                            extraAudit.Add(f);
                    }
                }
                catch { /* 忽略单个不可访问目录 */ }

                try
                {
                    foreach (string d in Directory.GetDirectories(normDir!, "*", SearchOption.AllDirectories))
                    {
                        string? normSub = TryNormalizePath(d);
                        if (string.IsNullOrEmpty(normSub))
                            continue;
                        if (IsProtectedUserDataDirectory(normSub!, normDir!, userDataDirs, strCmp) ||
                            IsAncestorOfAny(normSub!, untouchedUserDataPaths, strCmp))
                            continue;
                        subDirs.Add(d);
                    }
                }
                catch { /* 忽略 */ }
            }
        }

        if (extraDeleteFiles != null)
        {
            foreach (string rawExtra in extraDeleteFiles)
            {
                string? normExtra = TryNormalizePath(rawExtra);
                if (string.IsNullOrEmpty(normExtra))
                    continue;
                if (IsProtectedUserDataPath(normExtra!, "", userDataDirs, strCmp))
                    continue;
                if (IsKnownAuditFileName(Path.GetFileName(normExtra!)))
                {
                    extraAudit.Add(normExtra!);
                    continue;
                }
                if (File.Exists(normExtra!))
                    files.Add(normExtra!);
            }
        }

        return ComputePlan(files, extraAudit, pluginConfigPath, subDirs);
    }

    /// <summary>执行出厂重置计划：删除 DeleteFiles 与空 DeleteDirectories，绝不触碰 KeepFiles。</summary>
    public static bool ExecutePlan(
        FactoryResetPlanResult plan,
        out List<string> deletedFiles,
        out List<string> failedDeletes)
    {
        deletedFiles = new List<string>();
        failedDeletes = new List<string>();
        if (plan == null)
            return false;

        foreach (string file in plan.DeleteFiles)
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                    deletedFiles.Add(file);
                }
            }
            catch (Exception ex)
            {
                failedDeletes.Add($"{file} ({ex.Message})");
            }
        }

        foreach (string dir in plan.DeleteDirectories)
        {
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir, recursive: false);
            }
            catch
            {
                // 非空或被占用子目录跳过
            }
        }

        return failedDeletes.Count == 0;
    }

    /// <summary>判断文件名是否为控制/终端/危险区审计日志（含可能的轮转或备份文件）。</summary>
    public static bool IsKnownAuditFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;
        string name = fileName!.Trim();
        if (name.Equals("control_log.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("terminal-audit.log", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("danger-audit.log", StringComparison.OrdinalIgnoreCase))
            return true;

        if (name.StartsWith("control_log", StringComparison.OrdinalIgnoreCase) &&
            (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (name.StartsWith("terminal-audit", StringComparison.OrdinalIgnoreCase) &&
            (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (name.StartsWith("danger-audit", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    /// <summary>判断文件名是否属于录音/回放用户数据（voice_round_* / replay_round_*），出厂重置原样保留。</summary>
    public static bool IsProtectedUserDataFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;
        string name = fileName!.Trim();
        return name.StartsWith("voice_round_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("replay_round_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProtectedUserDataPath(
        string normalizedPath,
        string scannedRoot,
        IReadOnlyList<string> userDataDirs,
        StringComparison cmp)
    {
        if (IsProtectedUserDataFileName(Path.GetFileName(normalizedPath)))
            return true;
        return IsProtectedUserDataDirectory(normalizedPath, scannedRoot, userDataDirs, cmp);
    }

    private static bool IsProtectedUserDataDirectory(
        string normalizedPath,
        string scannedRoot,
        IReadOnlyList<string> userDataDirs,
        StringComparison cmp)
    {
        for (int i = 0; i < userDataDirs.Count; i++)
        {
            string dir = userDataDirs[i];
            if (string.Equals(normalizedPath, dir, cmp))
                return true;
            string prefix = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normalizedPath.StartsWith(prefix, cmp))
                return true;
        }

        if (!string.IsNullOrEmpty(scannedRoot))
        {
            string rootPrefix = scannedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normalizedPath.StartsWith(rootPrefix, cmp))
            {
                string rel = normalizedPath.Substring(rootPrefix.Length);
                string[] parts = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i].Equals("VoiceRecords", StringComparison.OrdinalIgnoreCase) ||
                        parts[i].Equals("Replays", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>生成 4 位加密随机数字确认码（1000..9999，拒绝采样消除取模偏差）。</summary>
    public static string GenerateCode()
    {
        const uint range = NumericCodeRange;
        const uint limit = (uint.MaxValue / range) * range;
        byte[] buf = new byte[4];
        using (var rng = RandomNumberGenerator.Create())
        {
            while (true)
            {
                rng.GetBytes(buf);
                uint v = BitConverter.ToUInt32(buf, 0);
                if (v < limit)
                {
                    int code = MinNumericCode + (int)(v % range);
                    return code.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }
    }

    private static string? TryNormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            string full = Path.GetFullPath(path!.Trim());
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

    private static bool IsAncestorOfAny(string dirPath, IEnumerable<string> paths, StringComparison cmp)
    {
        string prefix = dirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (string p in paths)
        {
            if (string.Equals(p, dirPath, cmp) || p.StartsWith(prefix, cmp))
                return true;
        }
        return false;
    }
}

/// <summary>
/// 出厂重置双步确认状态机（纯逻辑，支持注入时钟与随机码生成器以便单测）。
/// 规则：
///   - 第 1 步签发 4 位数字随机码，有效期 120 秒；
///   - 第 2 步支持简短形式（直接提供确认码）及旧版形式（确认码 + 大写关键字 <c>ERASE</c>）；
///   - 错误确认码立即作废并要求重新生成，过期一律拒绝；成功消费后立即作废，防止重放。
/// </summary>
public sealed class FactoryResetConfirmationGate
{
    private readonly object _lock = new object();
    private readonly Func<DateTime> _utcNow;
    private readonly Func<string> _codeGenerator;
    private readonly TimeSpan _ttl;
    private FactoryResetChallenge? _pending;

    public FactoryResetConfirmationGate(
        Func<DateTime>? utcNow = null,
        Func<string>? codeGenerator = null,
        TimeSpan? ttl = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _codeGenerator = codeGenerator ?? FactoryResetPlan.GenerateCode;
        _ttl = ttl.HasValue && ttl.Value > TimeSpan.Zero ? ttl.Value : FactoryResetPlan.ConfirmationTtl;
    }

    public bool HasPending
    {
        get
        {
            lock (_lock)
                return _pending != null && _utcNow().ToUniversalTime() <= _pending.ExpiresUtc;
        }
    }

    public FactoryResetChallenge IssueChallenge()
    {
        lock (_lock)
        {
            DateTime now = _utcNow().ToUniversalTime();
            string code = (_codeGenerator() ?? "").Trim();
            if (string.IsNullOrEmpty(code))
                code = FactoryResetPlan.GenerateCode();
            _pending = new FactoryResetChallenge(code, now, now + _ttl);
            return _pending;
        }
    }

    /// <summary>简短确认流程（<c>sldataapi reset &lt;code&gt;</c>）：仅校验 4 位确认码，无需 confirm / ERASE。</summary>
    public bool TryConsume(string? suppliedCode, out string errorCode, out string errorMessage) =>
        TryConsumeCore(suppliedCode, requireKeyword: false, confirmKeyword: null, out errorCode, out errorMessage);

    /// <summary>兼容旧版确认流程（<c>sldataapi factory-reset confirm &lt;code&gt; ERASE</c>）：同时校验大写 ERASE 与确认码。</summary>
    public bool TryConsume(string? suppliedCode, string? confirmKeyword, out string errorCode, out string errorMessage) =>
        TryConsumeCore(suppliedCode, requireKeyword: true, confirmKeyword: confirmKeyword, out errorCode, out errorMessage);

    private bool TryConsumeCore(
        string? suppliedCode,
        bool requireKeyword,
        string? confirmKeyword,
        out string errorCode,
        out string errorMessage)
    {
        lock (_lock)
        {
            if (_pending == null)
            {
                errorCode = "factory_reset_not_pending";
                errorMessage = Localization.T(
                    "尚未发起出厂重置请求：请先执行 sldataapi reset 获取 4 位确认码",
                    "No factory-reset request is pending: run sldataapi reset first to get a 4-digit confirmation code");
                return false;
            }

            DateTime now = _utcNow().ToUniversalTime();
            if (now > _pending.ExpiresUtc)
            {
                _pending = null;
                errorCode = "factory_reset_expired";
                errorMessage = Localization.T(
                    "确认码已过期（有效期 120 秒），未删除任何文件；请重新执行 sldataapi reset",
                    "Confirmation code has expired (valid for 120 seconds); nothing was deleted. Run sldataapi reset again");
                return false;
            }

            if (requireKeyword && !string.Equals(confirmKeyword?.Trim(), FactoryResetPlan.ConfirmKeyword, StringComparison.Ordinal))
            {
                errorCode = "factory_reset_invalid_confirm";
                errorMessage = Localization.T(
                    "确认关键字不匹配：必须精确输入大写 ERASE，未删除任何文件",
                    "Confirmation keyword mismatch: you must type ERASE in uppercase; nothing was deleted");
                return false;
            }

            string supplied = (suppliedCode ?? "").Trim();
            if (!ConstantTimeEqualsCaseInsensitive(supplied, _pending.Code))
            {
                // 4 位数字码输错立即作废，防止猜测，要求重新执行 sldataapi reset 生成新码
                _pending = null;
                errorCode = "factory_reset_invalid_code";
                errorMessage = Localization.T(
                    "确认码错误，本次确认码已作废且未删除任何文件；请重新执行 sldataapi reset",
                    "Invalid confirmation code; code invalidated and nothing was deleted. Run sldataapi reset again");
                return false;
            }

            // 一次性消费，防止重放
            _pending = null;
            errorCode = "";
            errorMessage = "";
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock)
            _pending = null;
    }

    private static bool ConstantTimeEqualsCaseInsensitive(string a, string b)
    {
        string ua = a.ToUpperInvariant();
        string ub = b.ToUpperInvariant();
        int diff = ua.Length ^ ub.Length;
        int len = Math.Min(ua.Length, ub.Length);
        for (int i = 0; i < len; i++)
            diff |= ua[i] ^ ub[i];
        return diff == 0 && ua.Length > 0;
    }
}
