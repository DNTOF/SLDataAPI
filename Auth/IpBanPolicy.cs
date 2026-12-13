// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;

namespace SLDataAPI.Auth;

/// <summary>单条永久 IP 封禁记录（由 5 分钟滑动窗口暴力破解保护生成，须经本地控制台解封）。</summary>
public sealed class IpBanRecord
{
    public string Ip { get; }
    public DateTime BannedAtUtc { get; }
    public int HitCount { get; }
    public int Threshold { get; }

    public IpBanRecord(string ip, DateTime bannedAtUtc, int hitCount, int threshold)
    {
        Ip = ip ?? "";
        BannedAtUtc = bannedAtUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(bannedAtUtc, DateTimeKind.Utc)
            : bannedAtUtc.ToUniversalTime();
        HitCount = Math.Max(0, hitCount);
        Threshold = Math.Max(0, threshold);
    }

    public JObject ToWsEventPayload() => IpBanPolicy.BuildWsEventPayload(this);
}

/// <summary>
/// 5 分钟滑动窗口鉴权暴力破解自动 IP 封禁策略（纯逻辑，时钟可注入，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 规则：
///   - 统计同一规范化 IP 在 5 分钟（300 秒）滑动窗口内的全部鉴权拒绝（包括普通失败与 <c>auth_locked</c> 锁定期间的继续请求）；
///   - 达到或超过 <c>auth_ban_threshold</c>（默认 40；0 禁用；钳制 0..100000）立即永久封禁，原子写入 <c>ip-bans.json</c>；
///   - 环回地址绝对免疫（<c>127.0.0.0/8</c>、<c>::1</c>、<c>::ffff:127.x.x.x</c>、<c>localhost</c> 及所有 <see cref="IPAddress.IsLoopback"/>）：
///     永不计次、永不封禁、加载磁盘文件时也忽略；
///   - IP 规范化键：IPv4 映射的 IPv6 地址（<c>::ffff:a.b.c.d</c>）统一规整为 IPv4；
///   - <c>security.ip_banned</c> WS 事件仅推送给 <c>root</c> 会话（非 root 的 duty / admin 永不接收）。
/// </summary>
public sealed class IpBanPolicy
{
    public const string DefaultFileName = "ip-bans.json";
    public const string WsEventIpBanned = "security.ip_banned";
    public const int WindowSeconds = 300;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(WindowSeconds);

    public const int DefaultThreshold = 40;
    public const int MaxThreshold = 100000;
    private const int MaxTrackedAttemptIps = 4096;

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new object();
    private readonly string _filePath;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<string>? _logWarn;
    private readonly Func<string?, bool>? _isTrustedProxy;
    private readonly Dictionary<string, IpBanRecord> _bans = new Dictionary<string, IpBanRecord>(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<DateTime>> _attempts = new Dictionary<string, Queue<DateTime>>(StringComparer.Ordinal);

    public string FilePath => _filePath;

    public IpBanPolicy(
        string? persistenceFilePath = null,
        Func<DateTime>? utcNow = null,
        Action<string>? logWarn = null,
        Func<string?, bool>? isTrustedProxy = null)
    {
        _filePath = string.IsNullOrWhiteSpace(persistenceFilePath)
            ? ""
            : Path.GetFullPath(persistenceFilePath!.Trim());
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _logWarn = logWarn;
        _isTrustedProxy = isTrustedProxy;

        LoadInitial();
    }

    /// <summary>钳制自动封禁阈值：≤0 视为 0（关闭自动封禁），上限 100000。</summary>
    public static int ClampThreshold(int configuredThreshold)
    {
        if (configuredThreshold <= 0)
            return 0;
        if (configuredThreshold > MaxThreshold)
            return MaxThreshold;
        return configuredThreshold;
    }

    /// <summary>解析 <c>ip-bans.json</c> 默认落盘路径（与 <c>apikey.config</c> 同目录）。</summary>
    public static string ResolveBanFilePath(string? configDir)
    {
        string baseDir = string.IsNullOrWhiteSpace(configDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory",
                "SLDataAPI")
            : configDir!.Trim();

        return Path.GetFullPath(Path.Combine(baseDir, DefaultFileName));
    }

    /// <summary>
    /// 判断地址是否为环回地址（含 <c>127.0.0.0/8</c>、<c>::1</c>、<c>::ffff:127.x.x.x</c>、<c>localhost</c> 及一切
    /// <see cref="IPAddress.IsLoopback"/>）。环回地址永不计入封禁统计、永不被封禁。
    /// </summary>
    public static bool IsLoopback(string? rawIp)
    {
        if (string.IsNullOrWhiteSpace(rawIp))
            return false;

        string candidate = StripBracketsAndScope(rawIp!);
        if (candidate.Length == 0)
            return false;

        if (candidate.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            candidate.Equals("localhost.", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!IPAddress.TryParse(candidate, out IPAddress? addr))
            return false;

        if (addr.IsIPv4MappedToIPv6)
            addr = addr.MapToIPv4();

        if (IPAddress.IsLoopback(addr))
            return true;

        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = addr.GetAddressBytes();
            if (bytes.Length == 4 && bytes[0] == 127)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 将原始 IP 字符串规整为唯一键：去方括号与 IPv6 ScopeId，IPv4 映射 IPv6（<c>::ffff:a.b.c.d</c>）转为 IPv4，统一小写。
    /// 空串、<c>unknown</c> 或非法 IP 返回 false。
    /// </summary>
    public static bool TryNormalizeIp(string? rawIp, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(rawIp))
            return false;

        string candidate = StripBracketsAndScope(rawIp!);
        if (candidate.Length == 0 ||
            candidate.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!IPAddress.TryParse(candidate, out IPAddress? addr))
            return false;

        if (addr.IsIPv4MappedToIPv6)
            addr = addr.MapToIPv4();

        if (addr.AddressFamily == AddressFamily.InterNetworkV6 && addr.ScopeId != 0)
            addr = new IPAddress(addr.GetAddressBytes());

        normalized = addr.ToString().ToLowerInvariant();
        return normalized.Length > 0;
    }

    /// <summary>仅限 <c>root</c> 会话接收 <c>security.ip_banned</c> 事件（供 WS 分发与单元测试复用）。</summary>
    public static bool CanReceiveIpBannedEvent(string? template) =>
        RootKeyPolicy.IsRootTemplate(template);

    /// <summary>仅限 <c>root</c> 会话接收 <c>security.ip_banned</c> 事件。</summary>
    public static bool CanReceiveIpBannedEvent(bool isRoot) => isRoot;

    /// <summary>从连接会话集合中筛选出有权接收 <c>security.ip_banned</c> 事件的会话（仅 root）。</summary>
    public static IReadOnlyList<T> FilterIpBannedRecipients<T>(
        IEnumerable<T>? sessions,
        Func<T, string?> templateSelector)
    {
        if (sessions == null || templateSelector == null)
            return Array.Empty<T>();

        var result = new List<T>();
        foreach (T session in sessions)
        {
            if (CanReceiveIpBannedEvent(templateSelector(session)))
                result.Add(session);
        }
        return result;
    }

    /// <summary>构建 <c>security.ip_banned</c> WS 事件载荷。</summary>
    public static JObject BuildWsEventPayload(IpBanRecord record)
    {
        if (record == null)
            throw new ArgumentNullException(nameof(record));

        return new JObject
        {
            ["ip"] = record.Ip,
            ["attempts_in_window"] = record.HitCount,
            ["window_seconds"] = WindowSeconds,
            ["threshold"] = record.Threshold,
            ["banned_at_utc"] = record.BannedAtUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// 生成封禁与失败计数键：IPv4（含 <c>::ffff:a.b.c.d</c>）按完整地址，IPv6（含显式 <c>/64</c>）按 <c>/64</c> 前缀聚合。
    /// </summary>
    public static bool TryNormalizeBanKey(string? rawIp, out string normalizedKey) =>
        TrustedProxyPolicy.TryNormalizeRateLimitKey(rawIp, out normalizedKey);

    private bool IsExemptTrustedProxy(string? rawIp, TrustedProxyList? overrideTrustedProxies = null)
    {
        if (overrideTrustedProxies != null)
            return overrideTrustedProxies.IsTrusted(rawIp);
        return _isTrustedProxy != null && _isTrustedProxy(rawIp);
    }

    /// <summary>判断 IP 当前是否处于封禁状态（环回地址与可信代理始终返回 false；IPv6 按 /64 前缀匹配）。</summary>
    public bool IsBanned(string? rawIp, TrustedProxyList? trustedProxies = null)
    {
        if (IsLoopback(rawIp) || IsExemptTrustedProxy(rawIp, trustedProxies))
            return false;
        if (!TryNormalizeBanKey(rawIp, out string key))
            return false;

        lock (_gate)
            return _bans.ContainsKey(key);
    }

    /// <summary>当前被封禁 IP 数量。</summary>
    public int BannedCount
    {
        get
        {
            lock (_gate)
                return _bans.Count;
        }
    }

    /// <summary>返回当前被封禁列表快照（按封禁时间倒序，同时间按 IP 升序）。</summary>
    public IReadOnlyList<IpBanRecord> ListBans()
    {
        lock (_gate)
        {
            return _bans.Values
                .OrderByDescending(b => b.BannedAtUtc)
                .ThenBy(b => b.Ip, StringComparer.Ordinal)
                .ToArray();
        }
    }

    /// <summary>查询某 IP 在当前 5 分钟滑动窗口内已累计的鉴权拒绝次数（主要供测试与诊断；IPv6 按 /64 聚合）。</summary>
    public int GetAttemptsInWindow(string? rawIp, TrustedProxyList? trustedProxies = null)
    {
        if (IsLoopback(rawIp) || IsExemptTrustedProxy(rawIp, trustedProxies) || !TryNormalizeBanKey(rawIp, out string key))
            return 0;

        DateTime now = NowUtc();
        lock (_gate)
        {
            if (!_attempts.TryGetValue(key, out Queue<DateTime>? q))
                return 0;

            PruneQueue(q, now);
            if (q.Count == 0)
            {
                _attempts.Remove(key);
                return 0;
            }
            return q.Count;
        }
    }

    /// <summary>
    /// 记录一次鉴权拒绝（普通鉴权失败或 <c>auth_locked</c> 锁定期间的拒绝均调用）。
    /// 若本次触发新封禁，设置 <paramref name="newlyBanned"/>=true 并返回新生成的 <see cref="IpBanRecord"/>；
    /// 环回地址、可信代理、阈值 ≤ 0（已关闭）或无法解析的地址均不会计次或封禁。
    /// IPv4 按完整地址计数，IPv6 按 <c>/64</c> 前缀聚合计数。
    /// </summary>
    public IpBanRecord? RecordAuthRejection(
        string? rawIp,
        int configuredThreshold,
        out bool newlyBanned,
        TrustedProxyList? trustedProxies = null)
    {
        newlyBanned = false;
        int threshold = ClampThreshold(configuredThreshold);
        if (threshold <= 0)
            return null;

        if (IsLoopback(rawIp) || IsExemptTrustedProxy(rawIp, trustedProxies))
            return null;

        if (!TryNormalizeBanKey(rawIp, out string key))
            return null;

        DateTime now = NowUtc();
        lock (_gate)
        {
            if (_bans.TryGetValue(key, out IpBanRecord? existing))
                return existing;

            if (!_attempts.TryGetValue(key, out Queue<DateTime>? q))
            {
                if (_attempts.Count >= MaxTrackedAttemptIps)
                    SweepStaleAttemptsUnlocked(now);

                q = new Queue<DateTime>(Math.Min(threshold, 64));
                _attempts[key] = q;
            }

            PruneQueue(q, now);
            q.Enqueue(now);

            if (q.Count < threshold)
                return null;

            int attemptsInWindow = q.Count;
            var record = new IpBanRecord(key, now, attemptsInWindow, threshold);
            _bans[key] = record;
            _attempts.Remove(key);
            SaveUnlocked();
            newlyBanned = true;
            return record;
        }
    }

    /// <summary>
    /// 解封单个 IP（或 IPv6 /64 前缀），并清空其滑动窗口失败计数。
    /// 若原先处于封禁列表则返回 true 并持久化；未在封禁列表则返回 false（仍会清除其窗口计数）。
    /// </summary>
    public bool Unban(string? rawIp, out string? normalizedIp)
    {
        normalizedIp = null;
        if (!TryNormalizeBanKey(rawIp, out string key))
            return false;

        normalizedIp = key;
        lock (_gate)
        {
            _attempts.Remove(key);
            if (!_bans.Remove(key))
                return false;

            SaveUnlocked();
            return true;
        }
    }

    /// <summary>清空全部 IP 封禁与失败计数并持久化，返回本次解封的 IP 数量。</summary>
    public int ClearAll()
    {
        lock (_gate)
        {
            int removed = _bans.Count;
            _bans.Clear();
            _attempts.Clear();
            if (removed > 0 || (!string.IsNullOrWhiteSpace(_filePath) && File.Exists(_filePath)))
                SaveUnlocked();
            return removed;
        }
    }

    /// <summary>仅清空内存中的封禁表与失败计数（不写盘，供出厂重置删除 <c>ip-bans.json</c> 前调用）。</summary>
    public void ClearInMemoryOnly()
    {
        lock (_gate)
        {
            _bans.Clear();
            _attempts.Clear();
        }
    }

    private DateTime NowUtc()
    {
        DateTime dt = _utcNow();
        return dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : dt.ToUniversalTime();
    }

    private static void PruneQueue(Queue<DateTime> q, DateTime nowUtc)
    {
        while (q.Count > 0 && nowUtc - q.Peek() > Window)
            q.Dequeue();
    }

    private void SweepStaleAttemptsUnlocked(DateTime nowUtc)
    {
        var staleKeys = new List<string>();
        foreach (var kv in _attempts)
        {
            PruneQueue(kv.Value, nowUtc);
            if (kv.Value.Count == 0)
                staleKeys.Add(kv.Key);
        }

        foreach (string k in staleKeys)
            _attempts.Remove(k);

        // 若单窗口内遭遇海量伪造 IPv6 源地址洪泛导致表满，清空旧计数以防内存无界增长
        if (_attempts.Count >= MaxTrackedAttemptIps)
            _attempts.Clear();
    }

    private static string StripBracketsAndScope(string raw)
    {
        string s = raw.Trim();
        if (s.StartsWith("[", StringComparison.Ordinal))
        {
            int close = s.IndexOf(']');
            if (close > 1)
                s = s.Substring(1, close - 1).Trim();
        }
        int pct = s.IndexOf('%');
        if (pct >= 0)
            s = s.Substring(0, pct).Trim();
        return s;
    }

    private void LoadInitial()
    {
        if (string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath))
            return;

        PathPermissionHardener.HardenDedicatedParentDirectoryOf(_filePath);
        PathPermissionHardener.TryHardenSensitiveFile(_filePath);

        try
        {
            string text = File.ReadAllText(_filePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text))
                return;

            JObject root;
            using (var sr = new StringReader(text))
            using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
            {
                root = JObject.Load(jr);
            }
            if (root["bans"] is not JArray arr)
            {
                _logWarn?.Invoke($"ip-bans.json 格式缺少 bans 数组，按空封禁列表处理：{_filePath}");
                return;
            }

            foreach (JToken token in arr)
            {
                if (token is not JObject item)
                    continue;

                string? rawIp = item["ip"]?.Type == JTokenType.String ? item["ip"]!.Value<string>() : null;
                if (string.IsNullOrWhiteSpace(rawIp) || IsLoopback(rawIp))
                    continue;

                if (!TryNormalizeBanKey(rawIp, out string ip))
                    continue;

                DateTime bannedAtUtc = NowUtc();
                string? tsRaw = item["banned_at_utc"]?.Type == JTokenType.String
                    ? item["banned_at_utc"]!.Value<string>()
                    : null;
                if (!string.IsNullOrWhiteSpace(tsRaw) &&
                    DateTime.TryParse(tsRaw, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed))
                {
                    bannedAtUtc = DateTime.SpecifyKind(parsed.ToUniversalTime(), DateTimeKind.Utc);
                }

                int hitCount = item["hit_count"]?.Type == JTokenType.Integer
                    ? Math.Max(0, item["hit_count"]!.Value<int>())
                    : 0;
                int threshold = item["threshold"]?.Type == JTokenType.Integer
                    ? Math.Max(0, item["threshold"]!.Value<int>())
                    : hitCount;

                _bans[ip] = new IpBanRecord(ip, bannedAtUtc, hitCount, threshold);
            }
        }
        catch (Exception ex)
        {
            _bans.Clear();
            _logWarn?.Invoke($"读取 ip-bans.json 失败，已按空封禁列表继续运行（原文件未删除）：{ex.Message}");
        }
    }

    private bool SaveUnlocked()
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            return false;

        string tmpPath = _filePath + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                PathPermissionHardener.TryHardenDirectory(dir);
            }

            var arr = new JArray();
            foreach (IpBanRecord b in _bans.Values
                         .OrderByDescending(x => x.BannedAtUtc)
                         .ThenBy(x => x.Ip, StringComparer.Ordinal))
            {
                arr.Add(new JObject
                {
                    ["ip"] = b.Ip,
                    ["banned_at_utc"] = b.BannedAtUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                    ["hit_count"] = b.HitCount,
                    ["threshold"] = b.Threshold,
                });
            }

            var root = new JObject
            {
                ["bans"] = arr,
            };

            byte[] bytes = Utf8NoBom.GetBytes(root.ToString(Formatting.Indented));
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush();
            }
            PathPermissionHardener.TryHardenSensitiveFile(tmpPath);

            if (File.Exists(_filePath))
            {
                try
                {
                    File.Replace(tmpPath, _filePath, destinationBackupFileName: null);
                }
                catch (FileNotFoundException)
                {
                    File.Move(tmpPath, _filePath);
                }
            }
            else
            {
                File.Move(tmpPath, _filePath);
            }
            PathPermissionHardener.TryHardenSensitiveFile(_filePath);

            return true;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore */ }
            _logWarn?.Invoke($"写入 ip-bans.json 失败（内存封禁仍生效）：{ex.Message}");
            return false;
        }
    }
}
