// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>
/// 危险区可续传上传遗弃 <c>.sldpart</c> 临时文件与插件暂存目录自动清理服务：
/// 在 <c>danger_zone_enabled &amp;&amp; (danger_files_enabled || danger_plugins_enabled)</c> 开启时启动，
/// 挂接 <see cref="DangerFileService.UploadIndex"/>，启动时异步清扫一次并每小时周期清扫：
///   - 清扫 <c>danger-upload-index.json</c> 中登记的过期 <c>.sldpart</c>；
///   - 有界清扫 <c>&lt;configDir&gt;/danger-plugin-staging/</c> 直接子目录中过期的 <c>*.dll</c> 与 <c>*.sldpart</c>（绝不递归）。
/// 每删除一个过期文件向危险区审计写入一条 <c>system:upload_part_cleanup</c> 记录。
/// </summary>
public static class DangerUploadCleanupService
{
    private const int SweepIntervalMs = 3_600_000; // 1 小时

    private static readonly object Gate = new object();

    private static DangerUploadIndex? _index;
    private static string _stagingDir = "";
    private static TimeSpan _maxAge = TimeSpan.FromHours(DangerUploadIndex.DefaultMaxAgeHours);
    private static Timer? _timer;
    private static int _sweeping;

    /// <summary>由 Plugin.Enable（在 DangerAuditService.Init 之后）调用。</summary>
    public static void Init(Config? config, string configDir)
    {
        Stop();

        if (config == null || !config.DangerZoneEnabled || (!config.DangerFilesEnabled && !config.DangerPluginsEnabled))
            return;

        string indexPath = DangerUploadIndex.ResolveIndexPath(configDir);
        string stagingDir = PluginInspector.ResolveStagingDir(configDir);
        long maxAgeHours = DangerUploadIndex.ClampMaxAgeHours(config.DangerUploadPartMaxAgeHours);
        var index = new DangerUploadIndex(indexPath);
        TimeSpan maxAge = TimeSpan.FromHours(maxAgeHours);

        lock (Gate)
        {
            _index = index;
            _stagingDir = stagingDir;
            _maxAge = maxAge;
            DangerFileService.UploadIndex = index;
            _timer = new Timer(_ => RunSweepSafe(), null, SweepIntervalMs, SweepIntervalMs);
        }

        // 启动时异步执行一次清扫，避免阻塞插件 Enable
        Task.Run(() => RunSweepSafe());
    }

    /// <summary>由 Plugin.Disable 或出厂重置调用：停止定时器并清空挂接索引。</summary>
    public static void Stop()
    {
        Timer? t;
        lock (Gate)
        {
            t = _timer;
            _timer = null;
            _index = null;
            _stagingDir = "";
            DangerFileService.UploadIndex = null;
        }
        try { t?.Dispose(); } catch { /* ignore */ }
    }

    private static void RunSweepSafe()
    {
        if (Interlocked.CompareExchange(ref _sweeping, 1, 0) != 0)
            return;
        try
        {
            DangerUploadIndex? index;
            string stagingDir;
            TimeSpan maxAge;
            lock (Gate)
            {
                index = _index;
                stagingDir = _stagingDir;
                maxAge = _maxAge;
            }
            if (index == null)
                return;

            DateTime nowUtc = DateTime.UtcNow;
            DangerUploadSweepResult partResult = index.Sweep(maxAge, nowUtc);
            DangerUploadSweepResult stagingResult = PluginInspector.SweepStagingDirectory(stagingDir, maxAge, nowUtc, index);

            AuditDeletedItems(partResult.Deleted);
            AuditDeletedItems(stagingResult.Deleted);

            int totalDeleted = partResult.Deleted.Count + stagingResult.Deleted.Count;
            int totalFailed = partResult.Failed.Count + stagingResult.Failed.Count;
            int totalKept = partResult.Kept.Count + stagingResult.Kept.Count;
            if (totalDeleted > 0 || totalFailed > 0)
            {
                Log.Info(
                    $"[SLDataAPI][DangerUploadCleanup] 遗弃上传/插件暂存清理完成：" +
                    $"删除 {totalDeleted}（part {partResult.Deleted.Count}，staging {stagingResult.Deleted.Count}），" +
                    $"失败 {totalFailed}，保留 {totalKept}，丢弃失效项 {partResult.Dropped.Count}。");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI][DangerUploadCleanup] 后台清扫异常（忽略）: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _sweeping, 0);
        }
    }

    private static void AuditDeletedItems(System.Collections.Generic.IReadOnlyList<DeletedUploadPart> deletedItems)
    {
        foreach (DeletedUploadPart deleted in deletedItems)
        {
            string body = new JObject
            {
                ["path"] = deleted.Path,
                ["age_hours"] = Math.Round(deleted.AgeHours, 2),
                ["bytes"] = deleted.Bytes,
            }.ToString(Formatting.None);

            string message = Localization.T(
                "已自动清理过期的遗弃分块上传临时文件",
                "Auto-cleaned abandoned upload part");

            DangerAuditService.Record(
                keyId: "system",
                ip: "",
                endpoint: "system:upload_part_cleanup",
                body: body,
                success: true,
                status: 200,
                message: message);
        }
    }
}
