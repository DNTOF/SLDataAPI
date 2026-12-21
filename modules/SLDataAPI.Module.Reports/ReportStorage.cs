// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SLDataAPI.Services;

namespace SLDataAPI.Module.Reports;

/// <summary>举报记录（reports.json 内一条）。</summary>
public class ReportRecord
{
    public string id { get; set; } = "";
    public string reporter_steam64 { get; set; } = "";
    public string reporter_name { get; set; } = "";
    public string reporter_ip { get; set; } = "";
    public string target_steam64 { get; set; } = "";
    public string target_name { get; set; } = "";
    public string reason { get; set; } = "";
    public string reported_at { get; set; } = "";
    public string status { get; set; } = "pending"; // pending 未处理 | handled 已处理
}

/// <summary>reports.json 根结构。</summary>
public class ReportStore
{
    public List<ReportRecord> reports { get; set; } = new();
}

/// <summary>
/// 举报记录存储、超限清理、限流与玩家标识提取（纯逻辑，仅依赖 BCL + Newtonsoft + SLDataAPI.Log，
/// 无 Unity / LabAPI / MEC / SSS 依赖，可直接链接到 net8.0 单元测试项目）。
/// </summary>
public sealed class ReportStorage
{
    private readonly object _fileLock = new();
    private readonly object _rateLock = new();
    private readonly Dictionary<string, List<DateTime>> _submissionTimes = new(StringComparer.Ordinal);
    private bool _warnedFullPending;

    public string FilePath { get; }
    public int MaxRecords { get; }
    public int RateLimit { get; }
    public TimeSpan RateWindow { get; }

    public ReportStorage(string filePath, int maxRecords, int rateLimit, int rateWindowMinutes)
    {
        FilePath = filePath ?? "";
        MaxRecords = maxRecords > 0 ? maxRecords : 50;
        RateLimit = rateLimit > 0 ? rateLimit : 5;
        RateWindow = TimeSpan.FromMinutes(rateWindowMinutes > 0 ? rateWindowMinutes : 30);
    }

    // 审计文件保护核查：本存储仅读写初始化时固定的 <configDir>/reports.json，不接受调用方传入任意文件路径，非 root 无法借此读取受保护审计文件。

    /// <summary>读取全部未处理（pending）举报记录。端点 /control/reports action=list。</summary>
    public List<ReportRecord> ListPending()
    {
        lock (_fileLock)
        {
            return LoadAllUnlocked().Where(r => r != null && r.status == "pending").ToList();
        }
    }

    /// <summary>将指定记录标记为已处理（handled）。不存在或已处理返回 false。端点 action=handle。</summary>
    public bool MarkHandled(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        lock (_fileLock)
        {
            var all = LoadAllUnlocked();
            var rec = all.FirstOrDefault(r => r != null && string.Equals(r.id, id, StringComparison.Ordinal));
            if (rec == null || rec.status == "handled")
                return false;
            rec.status = "handled";
            SaveAllUnlocked(all);
            return true;
        }
    }

    /// <summary>追加一条举报记录并在超限时仅清理最旧的已处理记录。</summary>
    public void AppendRecord(ReportRecord record)
    {
        if (record == null)
            throw new ArgumentNullException(nameof(record));

        lock (_fileLock)
        {
            var all = LoadAllUnlocked();
            all.Add(record);

            // 超限自动清理：只删最旧的"已处理"记录；未处理记录绝不删除
            int overflow = all.Count - MaxRecords;
            if (overflow > 0)
            {
                var toRemove = all.Where(r => r.status == "handled")
                                  .OrderBy(r => r.reported_at, StringComparer.Ordinal)
                                  .Take(overflow)
                                  .ToList();
                if (toRemove.Count > 0)
                {
                    var removeSet = new HashSet<ReportRecord>(toRemove);
                    all.RemoveAll(r => removeSet.Contains(r));
                    Log.Info($"[SLDataAPI] 举报记录超限，已清理 {toRemove.Count} 条最旧的已处理记录（当前 {all.Count}/{MaxRecords}）");
                }
                else if (!_warnedFullPending)
                {
                    _warnedFullPending = true; // 只提示一次，避免每次写入刷屏
                    Log.Warn($"[SLDataAPI] 举报记录已达上限（{MaxRecords} 条）且全部未处理，无法自动清理——请平台端及时处理");
                }
            }
            else
            {
                _warnedFullPending = false;
            }

            SaveAllUnlocked(all);
        }
    }

    /// <summary>限流：窗口内次数已满返回 false；否则记账并返回 true。</summary>
    public bool TryConsumeRateSlot(string? key, DateTime? utcNow = null)
    {
        string safeKey = key ?? "";
        var now = utcNow ?? DateTime.UtcNow;
        lock (_rateLock)
        {
            if (_submissionTimes.Count > 256)
            {
                var staleKeys = new List<string>();
                foreach (var kv in _submissionTimes)
                {
                    kv.Value.RemoveAll(t => now - t > RateWindow);
                    if (kv.Value.Count == 0)
                        staleKeys.Add(kv.Key);
                }
                for (int i = 0; i < staleKeys.Count; i++)
                    _submissionTimes.Remove(staleKeys[i]);
            }

            if (!_submissionTimes.TryGetValue(safeKey, out var list))
            {
                list = new List<DateTime>();
                _submissionTimes[safeKey] = list;
            }
            list.RemoveAll(t => now - t > RateWindow);
            if (list.Count >= RateLimit)
                return false;
            list.Add(now);
            return true;
        }
    }

    /// <summary>steam64：UserId 前缀为纯数字时取其值；否则回落完整 UserId（northwood 账号等）。</summary>
    public static string ExtractSteam64(string? userId)
    {
        string uid = userId ?? "";
        string prefix = uid.Split('@')[0];
        return long.TryParse(prefix, out _) ? prefix : uid;
    }

    /// <summary>下拉选项尾部标识：steam64 尾 4 位（重名区分用）。</summary>
    public static string FormatTailId(string? userId)
    {
        string s = ExtractSteam64(userId);
        return s.Length >= 4 ? s.Substring(s.Length - 4) : s;
    }

    private List<ReportRecord> LoadAllUnlocked()
    {
        if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
            return new List<ReportRecord>();
        try
        {
            var raw = JsonConvert.DeserializeObject<ReportStore>(File.ReadAllText(FilePath))?.reports;
            return raw == null ? new List<ReportRecord>() : raw.Where(r => r != null).ToList();
        }
        catch (Exception ex)
        {
            Log.Warn($"[SLDataAPI] 举报记录文件解析失败（按空列表处理，原文件未删除）: {ex.Message}");
            return new List<ReportRecord>();
        }
    }

    /// <summary>原子写：拒绝符号链接并用唯一临时文件写入后原子替换，避免崩溃留下半个 json 或符号链接覆盖攻击。</summary>
    private void SaveAllUnlocked(List<ReportRecord> list)
    {
        if (string.IsNullOrEmpty(FilePath))
            return;
        string? dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(dir!))
                throw new IOException("Refusing to write reports into a symbolic link directory.");
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }
        if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(FilePath))
            throw new IOException("Refusing to overwrite a symbolic link reports file.");

        string json = JsonConvert.SerializeObject(new ReportStore { reports = list }, Formatting.Indented);
        string tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var sw = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                sw.Write(json);
                sw.Flush();
            }
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(FilePath))
                throw new IOException("Refusing to overwrite a symbolic link reports file.");
            if (File.Exists(FilePath))
                File.Replace(tmp, FilePath, destinationBackupFileName: null);
            else
                File.Move(tmp, FilePath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }
}
