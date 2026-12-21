// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

public enum ModuleAuditMigrationOutcome
{
    SkippedDisabled = 0,
    SkippedAlreadyCompleted = 1,
    SkippedNoEvidence = 2,
    CompletedNothingToInstall = 3,
    CompletedInstalled = 4,
    IncompleteFailed = 5,
}

public sealed class ModuleAuditMigrationResult
{
    public ModuleAuditMigrationOutcome Outcome { get; set; }
    public List<string> DetectedModules { get; } = new();
    public List<string> AlreadyPresent { get; } = new();
    public List<string> Installed { get; } = new();
    public List<string> Failed { get; } = new();
    public List<string> Evidence { get; } = new();
    public bool RestartRequired { get; set; }
    public string Message { get; set; } = "";
}

public sealed class ModuleAuditMigrationMarker
{
    public bool completed { get; set; }
    public string core_version { get; set; } = "";
    public string completed_utc { get; set; } = "";
    public List<string> detected { get; set; } = new();
    public List<string> installed { get; set; } = new();
}

/// <summary>
/// 升级后根据历史审计日志按需安装仓内模块。启动时在模块宿主发现之前执行，
/// 以便本次启动即可加载新装 DLL；失败不写完成标记，下次启动重试。
/// </summary>
public static class ModuleAuditMigration
{
    public const string MarkerFileName = "module_audit_migration.json";
    public const string LastVersionFileName = "core_last_version.json";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(45);

    public static string MarkerPath(string? configDir) =>
        string.IsNullOrWhiteSpace(configDir) ? "" : Path.Combine(configDir, MarkerFileName);

    public static string LastVersionPath(string? configDir) =>
        string.IsNullOrWhiteSpace(configDir) ? "" : Path.Combine(configDir, LastVersionFileName);

    public static ModuleAuditMigrationMarker? LoadMarker(string? configDir)
    {
        string path = MarkerPath(configDir);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        try
        {
            return JsonConvert.DeserializeObject<ModuleAuditMigrationMarker>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    public static string? LoadLastSeenVersion(string? configDir)
    {
        string path = LastVersionPath(configDir);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        try
        {
            var obj = JObject.Parse(File.ReadAllText(path));
            return obj["version"]?.ToString();
        }
        catch
        {
            return null;
        }
    }

    public static bool ShouldRun(
        bool enabled,
        string currentVersion,
        ModuleAuditMigrationMarker? marker,
        string? lastSeenVersion,
        bool hasAuditEvidence,
        bool anyOfficialModuleMissing)
    {
        if (!enabled)
            return false;
        if (marker != null && marker.completed &&
            string.Equals(marker.core_version, currentVersion, StringComparison.OrdinalIgnoreCase))
            return false;

        bool upgraded = IsUpgrade(lastSeenVersion, currentVersion);
        bool firstModularRun = string.IsNullOrWhiteSpace(lastSeenVersion) && hasAuditEvidence && anyOfficialModuleMissing;
        bool incompleteRetry = marker != null && !marker.completed;
        return upgraded || firstModularRun || incompleteRetry || (hasAuditEvidence && anyOfficialModuleMissing && (marker == null || !marker.completed));
    }

    public static bool IsUpgrade(string? lastSeenVersion, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(lastSeenVersion) || string.IsNullOrWhiteSpace(currentVersion))
            return false;
        if (!UpdateCheckLogic.TryParseVersion(lastSeenVersion, out Version last))
        {
            // 预发布 informational 可能无法被 TryParseVersion 接受，退回字符串比较
            return !string.Equals(lastSeenVersion!.Trim(), currentVersion.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        if (!UpdateCheckLogic.TryParseVersion(currentVersion, out Version cur))
            return !string.Equals(lastSeenVersion!.Trim(), currentVersion.Trim(), StringComparison.OrdinalIgnoreCase);
        return UpdateCheckLogic.CompareVersions(cur, last) > 0;
    }

    public static HashSet<string> DiscoverPresentModules(string? pluginDirectory)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(pluginDirectory) || !Directory.Exists(pluginDirectory))
            return present;

        void Scan(string dir)
        {
            if (!Directory.Exists(dir) || PathPermissionHardener.IsSymbolicLinkOrReparsePoint(dir))
                return;
            foreach (string id in OfficialModuleIds.All)
            {
                string dll = Path.Combine(dir, OfficialModuleIds.DllFileName(id));
                if (File.Exists(dll) && !PathPermissionHardener.IsSymbolicLinkOrReparsePoint(dll))
                    present.Add(id);
            }
        }

        Scan(pluginDirectory!);
        Scan(Path.Combine(pluginDirectory!, "modules"));
        return present;
    }

    public static List<string> MissingNeededModules(IEnumerable<string> detected, HashSet<string> present)
    {
        var missing = new List<string>();
        foreach (string id in OfficialModuleIds.All)
        {
            if (detected.Contains(id, StringComparer.OrdinalIgnoreCase) && !present.Contains(id))
                missing.Add(id);
        }
        return missing;
    }

    /// <summary>启动入口：解析审计日志、按需下载模块。绝不向外抛出。</summary>
    public static ModuleAuditMigrationResult RunOnStartup(
        bool enabled,
        string? configDir,
        string? pluginDirectory,
        string currentVersion,
        string? informationalVersion = null,
        string? replayDir = null,
        Func<IReadOnlyCollection<string>, string, IReadOnlyList<ModuleDllInstallResult>>? installer = null,
        Action<string>? warnLog = null,
        Action<string>? infoLog = null)
    {
        var result = new ModuleAuditMigrationResult();
        try
        {
            if (!enabled)
            {
                result.Outcome = ModuleAuditMigrationOutcome.SkippedDisabled;
                result.Message = "配置 auto_install_modules_from_audit=false，跳过审计日志模块迁移。";
                infoLog?.Invoke("[SLDataAPI] " + result.Message);
                TrySaveLastVersion(configDir, currentVersion);
                return result;
            }

            if (string.IsNullOrWhiteSpace(configDir))
            {
                result.Outcome = ModuleAuditMigrationOutcome.IncompleteFailed;
                result.Message = "配置目录为空，跳过审计日志模块迁移。";
                warnLog?.Invoke("[SLDataAPI] " + result.Message);
                return result;
            }

            var marker = LoadMarker(configDir);
            string? lastSeen = LoadLastSeenVersion(configDir);
            var usage = AuditModuleUsage.ScanConfigDirectory(configDir, replayDir);
            var present = DiscoverPresentModules(pluginDirectory);
            bool anyMissing = OfficialModuleIds.All.Any(id => !present.Contains(id));
            bool hasEvidence = usage.Modules.Count > 0 || usage.FilesRead > 0;

            foreach (string m in usage.Modules.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                result.DetectedModules.Add(m);
            result.Evidence.AddRange(usage.Evidence);

            if (!ShouldRun(enabled, currentVersion, marker, lastSeen, hasEvidence, anyMissing))
            {
                result.Outcome = marker != null && marker.completed
                    ? ModuleAuditMigrationOutcome.SkippedAlreadyCompleted
                    : ModuleAuditMigrationOutcome.SkippedNoEvidence;
                result.Message = result.Outcome == ModuleAuditMigrationOutcome.SkippedAlreadyCompleted
                    ? "审计日志模块迁移已完成，跳过。"
                    : "未发现需要迁移的历史审计证据，跳过模块按需安装。";
                infoLog?.Invoke("[SLDataAPI] " + result.Message);
                TrySaveLastVersion(configDir, currentVersion);
                if (result.Outcome == ModuleAuditMigrationOutcome.SkippedNoEvidence)
                    TrySaveMarker(configDir, currentVersion, usage.Modules, Array.Empty<string>(), completed: true);
                return result;
            }

            infoLog?.Invoke("[SLDataAPI] 审计日志模块迁移：检测到模块 [" +
                            string.Join(", ", result.DetectedModules) + "]" +
                            (usage.Evidence.Count == 0 ? "" : "；证据 " + string.Join("; ", usage.Evidence.Take(12))));

            foreach (string id in OfficialModuleIds.All)
            {
                if (usage.Modules.Contains(id) && present.Contains(id))
                    result.AlreadyPresent.Add(id);
            }

            List<string> missing = MissingNeededModules(usage.Modules, present);
            if (missing.Count == 0)
            {
                result.Outcome = ModuleAuditMigrationOutcome.CompletedNothingToInstall;
                result.Message = "历史功能对应模块均已存在，无需下载。";
                infoLog?.Invoke("[SLDataAPI] " + result.Message);
                TrySaveMarker(configDir, currentVersion, usage.Modules, result.AlreadyPresent, completed: true);
                TrySaveLastVersion(configDir, currentVersion);
                return result;
            }

            if (string.IsNullOrWhiteSpace(pluginDirectory))
            {
                result.Outcome = ModuleAuditMigrationOutcome.IncompleteFailed;
                result.Failed.AddRange(missing);
                result.RestartRequired = true;
                result.Message = "找不到插件目录，无法安装缺失模块: " + string.Join(", ", missing);
                warnLog?.Invoke("[SLDataAPI] " + result.Message);
                TrySaveMarker(configDir, currentVersion, usage.Modules, result.Installed, completed: false);
                return result;
            }

            string modulesDir = Path.Combine(pluginDirectory!, "modules");
            IReadOnlyList<ModuleDllInstallResult> installs;
            if (installer != null)
            {
                installs = installer(missing, modulesDir);
            }
            else
            {
                using var cts = new CancellationTokenSource(DefaultTimeout);
                installs = ModuleDllFetcher.InstallMissingAsync(
                    missing, modulesDir, currentVersion, informationalVersion,
                    warnLog: warnLog, infoLog: infoLog, cancellationToken: cts.Token)
                    .GetAwaiter().GetResult();
            }

            foreach (var item in installs)
            {
                if (item.Status == ModuleDllInstallStatus.Installed)
                    result.Installed.Add(item.ModuleId);
                else if (item.Status == ModuleDllInstallStatus.SkippedAlreadyPresent)
                    result.AlreadyPresent.Add(item.ModuleId);
                else
                {
                    result.Failed.Add(item.ModuleId);
                    warnLog?.Invoke("[SLDataAPI] 模块安装失败 (" + item.FileName + "): " + item.Message);
                }
            }

            bool ok = result.Failed.Count == 0 && missing.All(id =>
                result.Installed.Contains(id, StringComparer.OrdinalIgnoreCase) ||
                result.AlreadyPresent.Contains(id, StringComparer.OrdinalIgnoreCase) ||
                DiscoverPresentModules(pluginDirectory).Contains(id));

            if (ok)
            {
                result.Outcome = result.Installed.Count > 0
                    ? ModuleAuditMigrationOutcome.CompletedInstalled
                    : ModuleAuditMigrationOutcome.CompletedNothingToInstall;
                result.RestartRequired = false;
                result.Message = result.Installed.Count > 0
                    ? "已按审计日志安装模块 [" + string.Join(", ", result.Installed) + "]，将在本次模块发现阶段加载。"
                    : "缺失模块已在安装过程中就绪。";
                infoLog?.Invoke("[SLDataAPI] " + result.Message);
                TrySaveMarker(configDir, currentVersion, usage.Modules, result.Installed, completed: true);
                TrySaveLastVersion(configDir, currentVersion);
            }
            else
            {
                result.Outcome = ModuleAuditMigrationOutcome.IncompleteFailed;
                result.RestartRequired = true;
                result.Message = "部分模块未能安装 [" + string.Join(", ", result.Failed) +
                                 "]，未写入完成标记，下次启动将重试。已安装的模块需重启或等待本次发现加载。";
                warnLog?.Invoke("[SLDataAPI] " + result.Message);
                TrySaveMarker(configDir, currentVersion, usage.Modules, result.Installed, completed: false);
            }

            return result;
        }
        catch (Exception ex)
        {
            result.Outcome = ModuleAuditMigrationOutcome.IncompleteFailed;
            result.RestartRequired = true;
            result.Message = "审计日志模块迁移异常（已隔离，不影响启动）: " + ex.Message;
            warnLog?.Invoke("[SLDataAPI] " + result.Message);
            return result;
        }
    }

    public static string CurrentCoreVersion()
    {
        try
        {
            Version? v = typeof(ModuleAuditMigration).Assembly.GetName().Version;
            if (v != null)
                return v.Major + "." + v.Minor + "." + v.Build;
        }
        catch { /* ignore */ }
        return "0.0.0";
    }

    public static string? CurrentInformationalVersion()
    {
        try
        {
            return typeof(ModuleAuditMigration).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        }
        catch
        {
            return null;
        }
    }

    private static void TrySaveMarker(
        string? configDir,
        string currentVersion,
        IEnumerable<string> detected,
        IEnumerable<string> installed,
        bool completed)
    {
        string path = MarkerPath(configDir);
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            var marker = new ModuleAuditMigrationMarker
            {
                completed = completed,
                core_version = currentVersion ?? "",
                completed_utc = DateTime.UtcNow.ToString("o"),
                detected = detected.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                installed = installed.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            };
            WriteJsonAtomic(path, JsonConvert.SerializeObject(marker, Formatting.Indented));
        }
        catch
        {
            /* 标记写失败时下次启动会再跑，保持幂等 */
        }
    }

    private static void TrySaveLastVersion(string? configDir, string currentVersion)
    {
        string path = LastVersionPath(configDir);
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            WriteJsonAtomic(path, "{\"version\":\"" + (currentVersion ?? "").Replace("\"", "") + "\"}");
        }
        catch
        {
            /* ignore */
        }
    }

    private static void WriteJsonAtomic(string path, string json)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(path))
            return;
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        if (File.Exists(path))
        {
            try { File.Replace(tmp, path, null); }
            catch
            {
                File.Copy(tmp, path, overwrite: true);
                try { File.Delete(tmp); } catch { /* ignore */ }
            }
        }
        else
        {
            File.Move(tmp, path);
        }
    }
}
