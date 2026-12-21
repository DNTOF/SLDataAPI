// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>单次自动清理删除的遗弃上传临时文件记录。</summary>
public readonly struct DeletedUploadPart
{
    public string Path { get; }
    public double AgeHours { get; }
    public long Bytes { get; }

    public DeletedUploadPart(string path, double ageHours, long bytes)
    {
        Path = path ?? "";
        AgeHours = ageHours;
        Bytes = bytes;
    }
}

/// <summary>单次 <see cref="DangerUploadIndex.Sweep"/> 清扫结果。</summary>
public sealed class DangerUploadSweepResult
{
    public IReadOnlyList<DeletedUploadPart> Deleted { get; }
    public IReadOnlyList<string> Dropped { get; }
    public IReadOnlyList<string> Failed { get; }
    public IReadOnlyList<string> Kept { get; }

    public DangerUploadSweepResult(
        IReadOnlyList<DeletedUploadPart> deleted,
        IReadOnlyList<string> dropped,
        IReadOnlyList<string> failed,
        IReadOnlyList<string> kept)
    {
        Deleted = deleted;
        Dropped = dropped;
        Failed = failed;
        Kept = kept;
    }
}

/// <summary>
/// 危险区可续传上传 <c>.sldpart</c> 临时文件持久化索引与过期清扫（纯逻辑，仅依赖 BCL + Newtonsoft，无 Unity / LabAPI 依赖）。
///
/// 设计与边界：
///   - 持久化文件：<c>&lt;configDir&gt;/danger-upload-index.json</c>，格式 <c>{"parts":["&lt;绝对路径&gt;", ...]}</c>；
///   - 有界、无全盘扫描：只追踪本插件写入并登记的 part 文件；索引丢失（或出厂重置删除索引）前的历史遗留孤儿 part 不会被自动发现；
///   - 构造时加载（文件缺失或损坏视为空集）；仅当集合发生变化时原子写盘（tmp + replace/move）；
///   - 清扫强安全校验：仅允许删除「绝对路径且以 <c>.sldpart</c> 结尾」的文件，即使索引被篡改也绝不会删除其它文件；
///   - 过期条件：<c>LastWriteTimeUtc &lt; nowUtc - maxAge</c>；不存在的条目静默移除；删除失败保留条目待下次重试；清扫结束后最多保存一次。
/// </summary>
public sealed class DangerUploadIndex
{
    public const string DefaultFileName = "danger-upload-index.json";
    public const long DefaultMaxAgeHours = 24L;
    public const long MinMaxAgeHours = 1L;
    public const long MaxMaxAgeHours = 8760L;

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _lock = new object();
    private readonly string _indexPath;
    private readonly bool _caseInsensitive;
    private readonly StringComparer _comparer;
    private readonly StringComparison _comparison;
    private readonly HashSet<string> _parts;

    public string IndexFilePath => _indexPath;

    public DangerUploadIndex(string indexFilePath, bool? caseInsensitive = null)
    {
        _indexPath = string.IsNullOrWhiteSpace(indexFilePath) ? "" : Path.GetFullPath(indexFilePath.Trim());
        _caseInsensitive = caseInsensitive ?? (Path.DirectorySeparatorChar == '\\');
        _comparer = _caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        _comparison = _caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        _parts = new HashSet<string>(_comparer);

        LoadInitial();
    }

    /// <summary>钳制遗弃 part 最大保留小时数：≤0 取默认 24，其余钳制在 1..8760。</summary>
    public static long ClampMaxAgeHours(long value)
    {
        if (value <= 0) return DefaultMaxAgeHours;
        if (value < MinMaxAgeHours) return MinMaxAgeHours;
        if (value > MaxMaxAgeHours) return MaxMaxAgeHours;
        return value;
    }

    /// <summary>解析索引文件默认路径：<c>&lt;configDir&gt;/danger-upload-index.json</c>。</summary>
    public static string ResolveIndexPath(string? configDir)
    {
        string baseDir = string.IsNullOrWhiteSpace(configDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory",
                "SLDataAPI")
            : configDir!.Trim();

        return Path.GetFullPath(Path.Combine(baseDir, DefaultFileName));
    }

    /// <summary>登记一个 <c>.sldpart</c> 绝对路径（幂等：已存在时不写盘；非法或非 <c>.sldpart</c> 路径忽略）。</summary>
    public bool Register(string? partPath)
    {
        if (!TryNormalizeSafePartPath(partPath, out string normalized))
            return false;

        lock (_lock)
        {
            if (!_parts.Add(normalized))
                return false;

            SaveUnlocked();
            return true;
        }
    }

    /// <summary>取消登记指定 part 路径（不存在时不写盘）。</summary>
    public bool Unregister(string? partPath)
    {
        if (string.IsNullOrWhiteSpace(partPath))
            return false;

        string key = TryNormalizeSafePartPath(partPath, out string normalized)
            ? normalized
            : partPath!.Trim();

        lock (_lock)
        {
            if (!_parts.Remove(key))
                return false;

            SaveUnlocked();
            return true;
        }
    }

    /// <summary>返回当前已登记路径的有序快照。</summary>
    public IReadOnlyList<string> Snapshot()
    {
        lock (_lock)
            return _parts.OrderBy(p => p, _comparer).ToArray();
    }

    /// <summary>
    /// 清扫过期 part 文件：仅绝对路径且以 <c>.sldpart</c> 结尾的文件允许删除；
    /// <c>LastWriteTimeUtc &lt; nowUtc - maxAge</c> 判定过期；不存在的文件静默丢弃；删除失败保留条目；
    /// 整个清扫结束后若集合有变化则保存一次。
    /// </summary>
    public DangerUploadSweepResult Sweep(TimeSpan maxAge, DateTime nowUtc)
    {
        DateTime now = nowUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)
            : nowUtc.ToUniversalTime();
        TimeSpan effectiveAge = maxAge < TimeSpan.Zero ? TimeSpan.Zero : maxAge;
        DateTime cutoff = now - effectiveAge;

        var deleted = new List<DeletedUploadPart>();
        var dropped = new List<string>();
        var failed = new List<string>();
        var kept = new List<string>();

        lock (_lock)
        {
            string[] current = _parts.OrderBy(p => p, _comparer).ToArray();
            bool dirty = false;

            foreach (string entry in current)
            {
                // 强安全防线：被篡改的相对路径或非 .sldpart 路径绝不触碰磁盘，仅从索引移除
                if (!TryNormalizeSafePartPath(entry, out string safePath))
                {
                    _parts.Remove(entry);
                    dropped.Add(entry);
                    dirty = true;
                    continue;
                }

                if (!File.Exists(safePath))
                {
                    _parts.Remove(entry);
                    dropped.Add(entry);
                    dirty = true;
                    continue;
                }

                DateTime lastWriteUtc;
                long bytes;
                try
                {
                    var fi = new FileInfo(safePath);
                    if (!fi.Exists)
                    {
                        _parts.Remove(entry);
                        dropped.Add(entry);
                        dirty = true;
                        continue;
                    }
                    lastWriteUtc = fi.LastWriteTimeUtc;
                    bytes = fi.Length;
                }
                catch
                {
                    if (!File.Exists(safePath))
                    {
                        _parts.Remove(entry);
                        dropped.Add(entry);
                        dirty = true;
                    }
                    else
                    {
                        failed.Add(entry);
                    }
                    continue;
                }

                if (lastWriteUtc >= cutoff)
                {
                    kept.Add(entry);
                    continue;
                }

                try
                {
                    File.Delete(safePath);
                    double ageHours = Math.Max(0.0, (now - lastWriteUtc).TotalHours);
                    _parts.Remove(entry);
                    deleted.Add(new DeletedUploadPart(safePath, ageHours, bytes));
                    dirty = true;
                }
                catch (FileNotFoundException)
                {
                    _parts.Remove(entry);
                    dropped.Add(entry);
                    dirty = true;
                }
                catch (DirectoryNotFoundException)
                {
                    _parts.Remove(entry);
                    dropped.Add(entry);
                    dirty = true;
                }
                catch
                {
                    // 删除失败（如文件正被占用）：保留索引项，待下次清扫重试
                    failed.Add(entry);
                }
            }

            if (dirty)
                SaveUnlocked();
        }

        return new DangerUploadSweepResult(deleted, dropped, failed, kept);
    }

    /// <summary>校验路径是否为合法绝对路径且规范化后以 <c>.sldpart</c> 结尾（拒绝相对路径与经 <c>..</c> 逃逸后缀的路径）。</summary>
    public bool TryNormalizeSafePartPath(string? rawPath, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string trimmed = rawPath!.Trim();
        // 先校验原始串是绝对路径，绝不对相对路径调用 Path.GetFullPath（否则会按当前工作目录转成绝对路径）
        if (!DangerFileService.IsAbsolutePath(trimmed))
            return false;

        string full;
        try
        {
            full = Path.GetFullPath(trimmed);
        }
        catch
        {
            return false;
        }

        if (!DangerFileService.IsAbsolutePath(full))
            return false;

        if (!full.EndsWith(DangerUpload.PartSuffix, _comparison))
            return false;

        normalized = full;
        return true;
    }

    private void LoadInitial()
    {
        if (string.IsNullOrWhiteSpace(_indexPath) || !File.Exists(_indexPath))
            return;

        PathPermissionHardener.HardenDedicatedParentDirectoryOf(_indexPath);
        PathPermissionHardener.TryHardenSensitiveFile(_indexPath);

        try
        {
            string text = File.ReadAllText(_indexPath, Encoding.UTF8);
            var obj = JObject.Parse(text);
            if (obj["parts"] is not JArray arr)
                return;

            foreach (JToken token in arr)
            {
                if (token.Type != JTokenType.String)
                    continue;

                string raw = ((string?)token ?? "").Trim();
                if (raw.Length == 0)
                    continue;

                if (TryNormalizeSafePartPath(raw, out string norm))
                    _parts.Add(norm);
                else
                    _parts.Add(raw); // 保留原串以便 Sweep 明确剔除，绝不按当前目录补全
            }
        }
        catch
        {
            // 文件损坏或不可读视为空集
            _parts.Clear();
        }
    }

    private bool SaveUnlocked()
    {
        if (string.IsNullOrWhiteSpace(_indexPath))
            return false;

        string tmpPath = _indexPath + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(_indexPath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                PathPermissionHardener.TryHardenDirectory(dir);
            }

            string[] ordered = _parts.OrderBy(p => p, _comparer).ToArray();
            var obj = new JObject
            {
                ["parts"] = new JArray(ordered),
            };
            byte[] bytes = Utf8NoBom.GetBytes(obj.ToString(Formatting.None));

            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush();
            }
            PathPermissionHardener.TryHardenSensitiveFile(tmpPath);

            if (File.Exists(_indexPath))
            {
                try
                {
                    File.Replace(tmpPath, _indexPath, destinationBackupFileName: null);
                }
                catch (FileNotFoundException)
                {
                    File.Move(tmpPath, _indexPath);
                }
            }
            else
            {
                File.Move(tmpPath, _indexPath);
            }
            PathPermissionHardener.TryHardenSensitiveFile(_indexPath);

            return true;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore */ }
            return false;
        }
    }
}
