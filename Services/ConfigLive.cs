// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace SLDataAPI.Services;

/// <summary>
/// 实时配置访问器：HTTP / WS 服务在构造时拿到的 <see cref="Config"/> 只是兜底；
/// 每次判定都通过 <see cref="Current"/> 读取插件当前持有的配置对象，
/// 因此 <c>labapi reload configs</c>（LabAPI 会换掉 <c>Plugin.Config</c> 实例）之后，
/// 危险区闸门、子开关、限额等判定与 <c>/control/danger/status</c> 保持一致。
/// </summary>
public sealed class ConfigAccessor
{
    private readonly Func<Config?> _live;
    private readonly Config _fallback;

    public ConfigAccessor(Func<Config?> live, Config fallback)
    {
        _live = live ?? throw new ArgumentNullException(nameof(live));
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    }

    /// <summary>当前生效配置（插件已卸载等取不到实时配置时回退到构造时的快照）。</summary>
    public Config Current => _live() ?? _fallback;
}

/// <summary>
/// 必须重启才能生效的运行时快照（端口 / TLS / 传输方式等在启动时一次性绑定的设置）。
/// 热重载后这些设置仍按启动时的值运行，直到服务器重启。
/// </summary>
public static class RuntimeSettings
{
    private static volatile string _controlTransport = "http";

    /// <summary>启动时生效的 <c>control_transport</c>（<c>http</c> / <c>ws</c>，硬互斥；仅重启生效）。</summary>
    public static string ControlTransport => _controlTransport;

    public static bool IsWsTransport =>
        string.Equals(_controlTransport, "ws", StringComparison.OrdinalIgnoreCase);

    /// <summary>由 Plugin.Enable 在启动 HTTP 之前调用。</summary>
    private static Config? _startup;

    /// <summary>启动时的配置快照（属性浅拷贝）；热重载对比重启项时以它为准，避免改回去后仍告警。</summary>
    public static Config? Startup => _startup;

    public static void Capture(Config config)
    {
        string t = (config?.ControlTransport ?? "http").Trim();
        _controlTransport = t.Length == 0 ? "http" : t.ToLowerInvariant();
        _startup = config == null ? null : ConfigReloadDiff.Clone(config);
    }
}

/// <summary>配置热重载差异：哪些改动已立即生效，哪些需要重启服务器。</summary>
public sealed class ConfigReloadResult
{
    public List<string> Applied { get; } = new List<string>();
    public List<string> RestartRequired { get; } = new List<string>();
    public bool HasChanges => Applied.Count > 0 || RestartRequired.Count > 0;
}

/// <summary>
/// <c>labapi reload configs</c> 前后配置对比（纯逻辑，无 Unity / LabAPI 依赖）。
/// 仅"在启动时一次性绑定/初始化"的设置归入 <see cref="RestartOnly"/>，其余设置热重载后立即生效。
/// </summary>
public static class ConfigReloadDiff
{
    /// <summary>仅重启生效的配置项（YAML 键名）。</summary>
    public static readonly HashSet<string> RestartOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "http_port",
        "tls_mode",
        "control_transport",
        "push_interval_seconds",
        "voice_enabled",
        "voice_port",
        "voice_record_enabled",
        "voice_record_max_rounds",
        "voice_record_dir",
        "round_replay",
        "replay_max_rounds",
        "replay_max_frame_bytes",
        "webdav_upload_enabled",
        "webdav_url",
        "webdav_username",
        "webdav_password",
        "webdav_remote_path_prefix",
        "webdav_timeout_seconds",
        "webdav_max_retries",
        "webdav_retry_interval_seconds",
        "report_enabled",
        "report_max_records",
        "report_rate_limit",
        "report_rate_window_minutes",
        "control_log_enabled",
        "control_log_max_records",
        "danger_audit_log",
        "danger_audit_max_records",
        "log_directory",
        "auto_update_check",
        "auto_update_install",
        "auto_update_compat_allow_prerelease",
        "auto_update_check_interval_hours",
    };

    /// <summary>属性名（PascalCase）转 LabAPI YAML 键名（snake_case）。差异结果只报键名，从不输出配置值。</summary>
    public static string ToYamlKey(string propertyName)
    {
        var sb = new StringBuilder(propertyName.Length + 8);
        for (int i = 0; i < propertyName.Length; i++)
        {
            char c = propertyName[i];
            if (char.IsUpper(c))
            {
                if (i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>拷贝可读写实例属性（含字符串列表深拷贝），供启动快照使用；不共享可变集合引用。</summary>
    public static Config Clone(Config source)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        var dest = new Config();
        foreach (PropertyInfo p in typeof(Config).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length != 0)
                continue;
            object? val = p.GetValue(source);
            if (val is List<string> strList)
                val = new List<string>(strList);
            p.SetValue(dest, val);
        }
        return dest;
    }

    /// <param name="startup">启动时的配置快照。提供时，仅当重启项的新值仍与启动值不同才列入 <see cref="ConfigReloadResult.RestartRequired"/>（改回启动值不再告警）。</param>
    public static ConfigReloadResult Compare(Config? before, Config? after, Config? startup = null)
    {
        var result = new ConfigReloadResult();
        if (before == null || after == null)
            return result;

        foreach (PropertyInfo p in typeof(Config).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || p.GetIndexParameters().Length != 0)
                continue;

            object? a = p.GetValue(before);
            object? b = p.GetValue(after);
            if (ValuesEqual(a, b))
                continue;

            string key = ToYamlKey(p.Name);
            if (RestartOnly.Contains(key))
            {
                if (startup != null && ValuesEqual(p.GetValue(startup), b))
                    continue;
                result.RestartRequired.Add(key);
            }
            else
                result.Applied.Add(key);
        }

        result.Applied.Sort(StringComparer.Ordinal);
        result.RestartRequired.Sort(StringComparer.Ordinal);
        return result;
    }

    private static bool ValuesEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
            return true;

        if (a is IList<string> || b is IList<string>)
        {
            IList<string>? la = a as IList<string>;
            IList<string>? lb = b as IList<string>;
            int countA = la?.Count ?? 0;
            int countB = lb?.Count ?? 0;
            if (countA != countB)
                return false;
            for (int i = 0; i < countA; i++)
            {
                if (!string.Equals(la![i], lb![i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        return Equals(a, b);
    }
}