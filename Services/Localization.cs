// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace SLDataAPI.Services;

/// <summary>
/// 接口输出本地化（纯逻辑，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 约定：
///   - <c>zh-CN</c> 是默认语言，所有既有中文字符串必须与引入 i18n 前逐字一致；
///   - <c>en</c> 只影响本插件生成的 HTTP / WebSocket 文本，不翻译游戏内昵称、
///     控制台回显、封禁 / 踢出原因等外部内容；
///   - 映射一律按枚举成员名（<c>ToString()</c>）查表，不依赖数值；
///   - 稳定 code（role_code / team_code / phase_code / warhead_code / error.code）
///     与语言无关，调用方直接使用枚举成员名或本类的 Code 方法。
/// </summary>
public static class Localization
{
    public const string ChineseSimplified = "zh-CN";
    public const string English = "en";
    public const string DefaultLanguage = ChineseSimplified;

    private static volatile string _language = DefaultLanguage;

    /// <summary>当前输出语言：<c>zh-CN</c> 或 <c>en</c>。</summary>
    public static string Language => _language;

    /// <summary>写入 JSON 根对象 <c>lang</c> 字段的当前语言值。</summary>
    public static string Lang => _language;

    public static bool IsEnglish => string.Equals(_language, English, StringComparison.Ordinal);

    /// <summary>
    /// 设置输出语言。仅接受 <c>zh-CN</c> / <c>en</c>（大小写不敏感、忽略首尾空白）。
    /// 空值按默认 <c>zh-CN</c> 处理；非法值回退 <c>zh-CN</c> 并返回 false（由调用方打警告）。
    /// </summary>
    public static bool SetLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            _language = DefaultLanguage;
            return true;
        }

        string v = value!.Trim();
        if (string.Equals(v, ChineseSimplified, StringComparison.OrdinalIgnoreCase))
        {
            _language = ChineseSimplified;
            return true;
        }
        if (string.Equals(v, English, StringComparison.OrdinalIgnoreCase))
        {
            _language = English;
            return true;
        }

        _language = DefaultLanguage;
        return false;
    }

    /// <summary>把配置值规整为受支持的语言；非法值回退 <c>zh-CN</c>。</summary>
    public static string NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DefaultLanguage;
        string v = value!.Trim();
        if (string.Equals(v, ChineseSimplified, StringComparison.OrdinalIgnoreCase)) return ChineseSimplified;
        if (string.Equals(v, English, StringComparison.OrdinalIgnoreCase)) return English;
        return DefaultLanguage;
    }

    // 英文结果 -> 中文结果（仅 en 下写入）。ErrorCodeFor 用它把 en 文本还原成 zh 文本，
    // 保证 code 推断与语言无关。错误响应会立即推断，缓存只需覆盖最近产生的一批消息；
    // 超过上限直接清空，避免长期运行无界增长。
    private const int TranslationCacheLimit = 2048;
    private static readonly ConcurrentDictionary<string, string> EnglishToChinese =
        new(StringComparer.Ordinal);

    /// <summary>按当前语言返回 zh / en 文本；en 下记录映射供错误码推断还原中文。</summary>
    public static string T(string zh, string en)
    {
        if (!IsEnglish) return zh;
        if (!string.Equals(zh, en, StringComparison.Ordinal))
            RememberTranslation(en, zh);
        return en;
    }

    /// <summary>按当前语言返回格式化文本；en 下记录“英文结果 -> 中文结果”映射。</summary>
    public static string F(string zh, string en, params object?[]? args)
    {
        object?[] safeArgs = args ?? Array.Empty<object?>();
        if (!IsEnglish) return FormatSafe(zh, safeArgs);

        string enText = FormatSafe(en, safeArgs);
        if (!string.Equals(zh, en, StringComparison.Ordinal))
            RememberTranslation(enText, FormatSafe(zh, safeArgs));
        return enText;
    }

    private static string FormatSafe(string template, object?[] args)
    {
        if (string.IsNullOrEmpty(template)) return "";
        if (args.Length == 0) return template;
        try { return string.Format(template, args); }
        catch (FormatException) { return template; }
    }

    private static void RememberTranslation(string english, string chinese)
    {
        if (EnglishToChinese.Count >= TranslationCacheLimit)
            EnglishToChinese.Clear();
        EnglishToChinese[english] = chinese;
    }

    /// <summary>en 下把已知英文消息还原为对应的中文消息；未知消息原样返回。</summary>
    private static string ResolveChineseMessage(string message)
    {
        if (IsEnglish && EnglishToChinese.TryGetValue(message, out string? zh))
            return zh;
        return message;
    }

    // ────────────── 回合阶段 ──────────────

    /// <summary>阶段稳定代码：waiting / in_progress / ended。</summary>
    public static string PhaseCode(bool roundStarted, bool roundEnded) =>
        roundStarted ? "in_progress" : roundEnded ? "ended" : "waiting";

    /// <summary>
    /// 阶段显示文本。zh-CN 保持既有两态文案（未开始统一显示「等待开始」，即使回合已结束）；
    /// en 按实际状态给出 Waiting to start / In progress / Ended。
    /// </summary>
    public static string PhaseText(bool roundStarted, bool roundEnded) =>
        roundStarted
            ? B(47)
            : T("等待开始", roundEnded ? "Ended" : "Waiting to start");

    // ────────────── 核弹 ──────────────

    /// <summary>核弹稳定代码：inactive / armed / detonating / detonated。</summary>
    public static string WarheadCode(bool detonated, bool detonating, bool armed = false) =>
        detonated ? "detonated" : detonating ? "detonating" : armed ? "armed" : "inactive";

    /// <summary>
    /// 核弹显示文本。倒计时秒数沿用既有的整数截断。
    /// zh-CN 保持既有文案：仅拉起拉杆（armed）但尚未开始倒计时时仍显示「未激活」；
    /// en 下给出更准确的 "Armed"。
    /// </summary>
    public static string WarheadText(bool detonated, bool detonating, int countdownSeconds, bool armed = false)
    {
        if (detonated) return B(48);
        if (detonating) return BF(49, countdownSeconds);
        if (armed) return B(50);
        return B(51);
    }

    // ────────────── 阵营（数据接口 /get_sl_data） ──────────────

    /// <summary>阵营稳定代码：Team 枚举成员名（如 ClassD / ChaosInsurgency / FoundationForces / SCPs / Dead / OtherAlive）。</summary>
    public static string TeamCode(string teamName) => teamName ?? "";

    private static Dictionary<string, (string Zh, string En)> TeamNames => Unpack().Dicts["TeamNames"];

    /// <summary>阵营显示文本；未知成员名沿用既有「未知」兜底。</summary>
    public static string TeamText(string teamName)
    {
        if (teamName != null && TeamNames.TryGetValue(teamName, out var v))
            return T(v.Zh, v.En);
        return B(3);
    }

    // ────────────── 角色（数据接口 /get_sl_data） ──────────────

    /// <summary>角色稳定代码：RoleTypeId 枚举成员名（如 Spectator / Tutorial / NtfCaptain）。</summary>
    public static string RoleCode(string roleName) => roleName ?? "";

    // zh 值必须与改造前 DataCollector.GetRoleCN 逐字一致。
    // en 额外覆盖若干原表未列出的成员（原表这些成员的中文兜底为「未知(数字)」，保持不变）。
    private static Dictionary<string, (string Zh, string En)> DataRoleNames => Unpack().Dicts["DataRoleNames"];

    // 原中文表未覆盖、但 en 下可以给出明确英文名的成员；zh 仍走「未知(数字)」兜底。
    private static readonly Dictionary<string, string> DataRoleEnglishOnly =
        new(StringComparer.Ordinal)
        {
            ["NtfSpecialist"] = "NTF Specialist",
            ["Overwatch"] = "Overwatch",
            ["Filmmaker"] = "Filmmaker",
        };

    /// <summary>
    /// 数据接口角色显示文本。未知成员沿用改造前的 <c>未知(数值)</c> 中文兜底；
    /// en 下优先查英文补充表，仍未知则返回 <c>Unknown</c>。
    /// </summary>
    public static string DataRoleText(string roleName, int numericValue)
    {
        if (roleName != null && DataRoleNames.TryGetValue(roleName, out var v))
            return T(v.Zh, v.En);
        if (IsEnglish && roleName != null && DataRoleEnglishOnly.TryGetValue(roleName, out var en))
            return en;
        return IsEnglish ? "Unknown" : $"未知({numericValue})";
    }

    // ────────────── 角色（语音 /status 与 speaker 帧） ──────────────

    // zh 值必须与改造前 VoiceService.GetRoleCN 逐字一致。
    private static Dictionary<string, (string Zh, string En)> VoiceRoleNames => Unpack().Dicts["VoiceRoleNames"];

    /// <summary>语音角色显示文本；未知成员沿用改造前「枚举成员名」兜底。</summary>
    public static string VoiceRoleText(string roleName)
    {
        if (roleName != null && VoiceRoleNames.TryGetValue(roleName, out var v))
            return T(v.Zh, v.En);
        return roleName ?? "";
    }

    // ────────────── 设施区域 / 房间 / 物品（录音快照等） ──────────────

    private static Dictionary<string, (string Zh, string En)> ZoneNames => Unpack().Dicts["ZoneNames"];

    /// <summary>设施区域显示文本；未知或空值回退为枚举成员名。</summary>
    public static string ZoneText(string? zoneName)
    {
        if (zoneName != null && ZoneNames.TryGetValue(zoneName, out var v))
            return T(v.Zh, v.En);
        return zoneName ?? "";
    }

    // SCP:SL 15.0 重命名与新增房间展示映射；既有 14.x 房间沿用枚举成员名兜底以保持向后兼容。
    private static Dictionary<string, (string Zh, string En)> RoomNames => Unpack().Dicts["RoomNames"];

    /// <summary>房间显示文本；15.0 新增/改名房间给出中英文映射，其余回退为 RoomName 枚举成员名。</summary>
    public static string RoomText(string? roomName)
    {
        if (roomName != null && RoomNames.TryGetValue(roomName, out var v))
            return T(v.Zh, v.En);
        return roomName ?? "";
    }

    // SCP:SL 15.0 多层房间垂直子层（MapGeneration.Rooms.RoomLevelName）展示映射
    private static Dictionary<string, (string Zh, string En)> RoomLevelNames => Unpack().Dicts["RoomLevelNames"];

    /// <summary>多层房间垂直子层显示文本；未知或空值回退为 RoomLevelName 枚举成员名。</summary>
    public static string RoomLevelText(string? levelName)
    {
        if (levelName != null && RoomLevelNames.TryGetValue(levelName, out var v))
            return T(v.Zh, v.En);
        return levelName ?? "";
    }

    // 电梯组展示映射（覆盖 14.x 全部电梯与 15.0 新增 8 个电梯组）
    private static Dictionary<string, (string Zh, string En)> ElevatorNames => Unpack().Dicts["ElevatorNames"];

    /// <summary>电梯组显示文本；未知或空值回退为 ElevatorGroup 枚举成员名。</summary>
    public static string ElevatorText(string? elevatorGroupName)
    {
        if (elevatorGroupName != null && ElevatorNames.TryGetValue(elevatorGroupName, out var v))
            return T(v.Zh, v.En);
        return elevatorGroupName ?? "";
    }

    // 状态效果展示映射（覆盖常用效果与 SCP:SL 15.0 新增 4 项状态效果）
    private static Dictionary<string, (string Zh, string En)> EffectNames => Unpack().Dicts["EffectNames"];

    /// <summary>状态效果显示文本；未知或空值回退为效果类名。</summary>
    public static string EffectText(string? effectName)
    {
        if (effectName != null && EffectNames.TryGetValue(effectName, out var v))
            return T(v.Zh, v.En);
        return effectName ?? "";
    }

    /// <summary>物品显示文本；回退为 ItemType 枚举成员名。</summary>
    public static string ItemText(string? itemName) => itemName ?? "";

    // 死亡/伤害原因展示映射（覆盖 SCP:SL 15.0 新增 Scp953DamageHandler / TeslaDamageHandler 及常见死因）
    private static Dictionary<string, (string Zh, string En)> DamageCauseNames => Unpack().Dicts["DamageCauseNames"];

    /// <summary>
    /// 死亡/伤害原因显示文本（优先匹配 <c>causeCode:detailCode</c>，次选 <c>causeCode</c>，未命中回退原代码）。
    /// </summary>
    public static string DamageCauseText(string? causeCode, string? detailCode = null)
    {
        if (string.IsNullOrWhiteSpace(causeCode))
            return "";

        string cause = causeCode!.Trim();
        if (!string.IsNullOrWhiteSpace(detailCode))
        {
            string combined = cause + ":" + detailCode!.Trim();
            if (DamageCauseNames.TryGetValue(combined, out var detailed))
                return T(detailed.Zh, detailed.En);
        }

        if (DamageCauseNames.TryGetValue(cause, out var basic))
            return T(basic.Zh, basic.En);

        return cause;
    }

    // ────────────── 稳定错误码 ──────────────

    public const string CodeTimeout = "timeout";
    public const string CodeSymlinkForbidden = "symlink_forbidden";
    public const string CodeUnauthorized = "unauthorized";
    public const string CodeForbidden = "forbidden";
    public const string CodeNotFound = "not_found";
    public const string CodeInvalidArgument = "invalid_argument";
    public const string CodeBadRequest = "bad_request";
    public const string CodeMethodNotAllowed = "method_not_allowed";
    public const string CodePayloadTooLarge = "payload_too_large";
    public const string CodeRequestHeaderTooLarge = "request_header_too_large";
    public const string CodeConflict = "conflict";
    public const string CodeInternalError = "internal_error";
    public const string CodeNotImplemented = "not_implemented";
    public const string CodeServiceUnavailable = "service_unavailable";
    public const string CodeTooManyRequests = "too_many_requests";
    public const string CodeOperationFailed = "operation_failed";
    public const string CodeAuthLocked = "auth_locked";
    public const string CodeIpBanned = "ip_banned";
    public const string CodeTokenNotConfigured = "token_not_configured";
    public const string CodeDangerZoneDisabled = "danger_zone_disabled";
    public const string CodeDangerZoneTlsRequired = "danger_zone_tls_required";
    public const string CodeDangerZoneRootRequired = "danger_zone_root_required";
    public const string CodeDangerFileTooLarge = "danger_file_too_large";
    public const string CodeDangerFilesDisabled = "danger_files_disabled";
    public const string CodeDangerTerminalDisabled = "danger_terminal_disabled";
    public const string CodeDangerRecordingsDisabled = "danger_recordings_disabled";
    public const string CodeDangerPluginsDisabled = "danger_plugins_disabled";
    public const string CodeDangerReplaysDisabled = "danger_replays_disabled";
    public const string CodeDangerUploadOffsetMismatch = "danger_upload_offset_mismatch";
    public const string CodeDangerUploadChecksumMismatch = "danger_upload_checksum_mismatch";
    public const string CodeDangerChunkTooLarge = "danger_chunk_too_large";
    public const string CodeInvalidRecordingId = "invalid_recording_id";
    public const string CodeRecordingNotFound = "recording_not_found";
    public const string CodeRecordingNotFinalized = "recording_not_finalized";
    public const string CodeRecordingSpeakersMissing = "recording_speakers_missing";
    public const string CodeRecordingFileMissing = "recording_file_missing";
    public const string CodeRecordingTrackNotFound = "recording_track_not_found";
    public const string CodeRecordingMixUnavailable = "recording_mix_unavailable";
    public const string CodeInvalidReplayId = "invalid_replay_id";
    public const string CodeReplayNotFound = "replay_not_found";
    public const string CodeReplayNotFinalized = "replay_not_finalized";
    public const string CodeReplayFileMissing = "replay_file_missing";
    public const string CodeRangeNotSatisfiable = "range_not_satisfiable";
    public const string CodeRootKeyExists = "root_key_exists";
    public const string CodeRootKeyLocked = "root_key_locked";
    public const string CodeLogsSizeWarning = "logs_size_warning";
    public const string CodeLogsTooLarge = "logs_too_large";
    public const string CodeLogsTooManyFiles = "logs_too_many_files";
    public const string CodeLogsFileTooLarge = "logs_file_too_large";
    public const string CodeDangerAuditWriteFailed = "danger_audit_write_failed";
    public const string CodePluginTooLarge = "plugin_too_large";
    public const string CodePluginNotStaged = "plugin_not_staged";
    public const string CodePluginInvalidAssembly = "plugin_invalid_assembly";
    public const string CodePluginSelfOverwriteForbidden = "plugin_self_overwrite_forbidden";
    public const string CodeExiledNotInstalled = "exiled_not_installed";
    public const string CodePluginFrameworkUnknown = "plugin_framework_unknown";
    public const string CodePluginInvalidName = "plugin_invalid_name";
    public const string CodePluginTargetUnavailable = "plugin_target_unavailable";
    public const string CodePluginSha256Mismatch = "plugin_sha256_mismatch";
    public const string CodeRestartConfirmationRequired = "restart_confirmation_required";

    /// <summary>
    /// 当调用点没有显式 code 时，按状态码 + 文本推断一个稳定的 snake_case 错误码。
    /// en 下先通过 T/F 记录的“英文结果 -> 中文结果”映射还原成中文，再复用同一套判断，
    /// 因此 code 与当前语言无关；zh-CN 下直接使用原文本，推断结果与改造前完全一致。
    /// </summary>
    public static string ErrorCodeFor(int status, string? message)
    {
        string m = ResolveChineseMessage(message ?? "");

        if (Contains(m, "已被封禁", "has been banned", "ip_banned")) return CodeIpBanned;
        if (Contains(m, "锁定", "locked")) return CodeAuthLocked;
        if (Contains(m, "超时", "timed out", "timeout")) return CodeTimeout;
        if (Contains(m, "符号链接", "symbolic link", "junction")) return CodeSymlinkForbidden;
        // 必须早于 forbidden 的 "not allowed"：Method Not Allowed 不能被误判为权限错误。
        if (Contains(m, "method not allowed", "仅支持 POST", "only supports POST")) return CodeMethodNotAllowed;
        if (Contains(m, "未授权", "not authorized", "unauthorized", "not allowed")) return CodeForbidden;
        if (Contains(m, "找不到", "未找到", "不存在", "not found", "not registered")) return CodeNotFound;
        if (Contains(m, "未配置访问令牌", "token 错误或缺失", "缺少 API Key", "API Key 无效",
                "missing api key", "invalid api key", "token is missing", "token is invalid"))
            return CodeUnauthorized;
        if (Contains(m, "请求头过大", "request header")) return CodeRequestHeaderTooLarge;
        if (Contains(m, "单次读写上限", "whole-file limit")) return CodeDangerFileTooLarge;
        if (Contains(m, "单块上限", "single-chunk limit")) return CodeDangerChunkTooLarge;
        if (Contains(m, "payload too large", "内容过大", "文件过大", "too large"))
            return CodePayloadTooLarge;
        if (Contains(m, "method not allowed")) return CodeMethodNotAllowed;
        if (Contains(m, "bad request")) return CodeBadRequest;
        if (Contains(m, "内部错误", "internal error", "handler error")) return CodeInternalError;
        if (Contains(m, "尚未实现", "not implemented")) return CodeNotImplemented;
        if (Contains(m, "服务不可用", "service unavailable", "未启用", "disabled")) return CodeServiceUnavailable;
        if (Contains(m, "缺少", "missing", "无效", "invalid", "非法", "不支持", "not supported",
                "超出", "exceeds", "必须", "must be", "需要", "required"))
            return CodeInvalidArgument;
        if (Contains(m, "失败", "failed")) return CodeOperationFailed;

        switch (status)
        {
            case 400: return CodeInvalidArgument;
            case 401: return CodeUnauthorized;
            case 403: return CodeForbidden;
            case 404: return CodeNotFound;
            case 405: return CodeMethodNotAllowed;
            case 408: return CodeTimeout;
            case 409: return CodeConflict;
            case 413: return CodePayloadTooLarge;
            case 416: return CodeRangeNotSatisfiable;
            case 429: return CodeTooManyRequests;
            case 431: return CodeRequestHeaderTooLarge;
            case 500: return CodeInternalError;
            case 501: return CodeNotImplemented;
            case 503: return CodeServiceUnavailable;
            case 504: return CodeTimeout;
            default: return CodeOperationFailed;
        }
    }

    private static bool Contains(string text, params string[] needles)
    {
        foreach (string n in needles)
        {
            if (text.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    // ────────────── 关键固定文案（同时供测试锁定） ──────────────

    public static string TimeoutRequestHeaders =>
        B(52);

    public static string TimeoutRequestBody =>
        B(53);

    public static string TimeoutMainThread =>
        B(54);

    public static string SymlinkForbidden =>
        B(55);

    public static string FileRootNotConfigured =>
        B(56);

    public static string DangerZoneDisabled =>
        B(57);

    public static string DangerZoneTlsRequired =>
        B(58);

    public static string DangerZoneRootRequired =>
        B(59);

    public static string DangerFilesDisabled =>
        B(60);

    public static string DangerTerminalDisabled =>
        B(61);

    public static string DangerRecordingsDisabled =>
        B(62);

    public static string DangerPluginsDisabled =>
        B(63);

    public static string DangerReplaysDisabled =>
        B(64);

    public static string ProtectedAuditFileForbidden =>
        B(65);

    public static string DangerFileTooLargeRead(long size, long limitBytes) =>
        BF(66,
          size, limitBytes);

    public static string DangerFileTooLargeWrite(long limitBytes) =>
        BF(67,
          limitBytes);

    public static string DangerChunkTooLarge(long limitBytes) =>
        BF(68,
          limitBytes);

    public static string PayloadTooLargeWithLimit(long limitBytes) =>
        BF(69,
          limitBytes);

    public static string InternalError => B(70);

    public static string NotFound => B(71);

    public static string Forbidden => B(72);

    public static string IpBanned => B(73);

    private sealed class PackedData
    {
        public readonly string[] Zh;
        public readonly string[] En;
        public readonly Dictionary<string, Dictionary<string, (string Zh, string En)>> Dicts;
        public PackedData(string[] zh, string[] en, Dictionary<string, Dictionary<string, (string Zh, string En)>> dicts)
        {
            Zh = zh; En = en; Dicts = dicts;
        }
    }

    private static volatile PackedData? _packed;
    private static readonly object PackedLock = new();

    private static string Unesc(string s) => s.Replace('\x01', '\n').Replace('\x02', '\r').Replace('\x03', '\t');

    private static PackedData Unpack()
    {
        var p = _packed;
        if (p != null) return p;
        lock (PackedLock)
        {
            if (_packed != null) return _packed;
            using var ms = new System.IO.MemoryStream(PackedTable, writable: false);
            using var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Decompress);
            using var sr = new System.IO.StreamReader(gz, System.Text.Encoding.UTF8);
            int pairCount = int.Parse(sr.ReadLine()!);
            var zh = new string[pairCount];
            var en = new string[pairCount];
            for (int i = 0; i < pairCount; i++)
            {
                string line = sr.ReadLine()!;
                int tab = line.IndexOf('\t');
                zh[i] = Unesc(line.Substring(0, tab));
                en[i] = Unesc(line.Substring(tab + 1));
            }
            int dictCount = int.Parse(sr.ReadLine()!);
            var dicts = new Dictionary<string, Dictionary<string, (string Zh, string En)>>(dictCount, StringComparer.Ordinal);
            for (int d = 0; d < dictCount; d++)
            {
                string hdr = sr.ReadLine()!;
                int t0 = hdr.IndexOf('\t');
                int t1h = hdr.IndexOf('\t', t0 + 1);
                string dname = hdr.Substring(0, t0);
                var cmp = hdr.Substring(t0 + 1, t1h - t0 - 1) == "1" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                int cnt = int.Parse(hdr.Substring(t1h + 1));
                var map = new Dictionary<string, (string Zh, string En)>(cnt, cmp);
                for (int j = 0; j < cnt; j++)
                {
                    string row = sr.ReadLine()!;
                    int t1 = row.IndexOf('\t');
                    int t2 = row.IndexOf('\t', t1 + 1);
                    map[Unesc(row.Substring(0, t1))] = (Unesc(row.Substring(t1 + 1, t2 - t1 - 1)), Unesc(row.Substring(t2 + 1)));
                }
                dicts[dname] = map;
            }
            _packed = new PackedData(zh, en, dicts);
            return _packed;
        }
    }

    public static string B(int id)
    {
        var p = Unpack();
        if ((uint)id >= (uint)p.Zh.Length)
            return "";
        return T(p.Zh[id], p.En[id]);
    }

    public static string BF(int id, params object?[]? args)
    {
        var p = Unpack();
        if ((uint)id >= (uint)p.Zh.Length)
            return "";
        return F(p.Zh[id], p.En[id], args);
    }

    private static readonly byte[] PackedTable = new byte[]
    {
        31,139,8,0,26,229,38,107,2,255,205,125,107,115,212,72,150,232,103,233,87,40,122,99,
        227,218,55,218,24,220,175,105,188,61,17,198,208,221,236,2,77,96,122,122,99,39,38,8,
        185,74,182,53,84,73,181,146,10,227,158,232,8,27,48,46,191,13,216,152,135,13,24,108,
        204,203,15,30,77,219,46,140,63,220,127,114,167,164,170,250,52,127,225,158,71,166,164,122,
        216,152,222,221,136,27,209,131,75,82,230,201,147,39,207,59,79,230,180,124,254,153,90,30,
        28,47,110,175,250,191,189,42,15,141,7,55,215,253,145,7,165,237,237,127,188,27,11,102,
        31,248,147,183,252,177,155,127,239,191,164,180,219,86,151,217,173,57,70,202,214,147,70,178,
        85,179,108,45,209,163,91,221,134,123,32,130,80,188,188,2,64,184,123,241,249,168,63,254,
        186,56,125,63,152,201,105,127,59,248,139,86,94,216,60,172,253,237,208,47,181,176,244,76,
        38,101,26,73,205,76,167,141,164,169,123,70,170,79,107,128,46,141,212,94,45,228,151,10,
        27,163,18,70,121,174,191,244,120,0,134,241,167,214,130,185,113,127,100,193,191,253,36,24,
        30,47,93,222,230,193,254,241,46,231,111,223,240,135,199,11,249,241,96,108,24,154,249,35,
        79,130,217,183,197,59,87,252,254,119,165,157,169,210,194,216,63,222,13,51,46,103,123,12,
        215,32,208,174,225,121,166,213,221,224,54,106,150,1,200,232,240,198,185,96,56,128,167,235,
        233,142,167,121,182,230,233,231,13,205,232,234,50,18,158,214,224,122,102,42,165,57,89,203,
        130,110,90,175,233,245,104,212,48,155,209,46,232,169,172,225,10,244,131,185,103,197,251,75,
        202,143,214,121,203,238,181,212,96,242,122,33,255,54,120,181,16,204,13,11,194,173,109,150,
        94,46,32,42,90,38,149,237,54,45,45,105,27,46,80,216,211,140,139,25,27,240,211,181,
        4,209,44,235,232,158,105,91,154,221,249,87,64,65,141,119,47,190,219,242,215,175,249,147,
        107,254,213,219,48,83,237,184,123,204,210,59,83,70,146,224,214,235,174,245,232,56,136,214,
        235,152,30,182,140,186,72,28,231,158,5,119,222,148,231,94,105,188,98,167,117,175,103,47,
        44,163,86,234,177,127,63,126,226,216,81,205,223,154,244,115,179,192,66,176,68,133,141,113,
        192,174,56,253,132,64,136,6,64,98,83,79,153,63,3,153,77,134,165,95,208,205,20,98,
        161,134,157,139,249,27,193,189,57,232,31,220,90,11,110,14,5,115,47,8,68,172,111,210,
        76,82,103,199,240,178,142,165,121,198,69,79,45,173,45,5,243,75,193,214,20,240,165,127,
        247,129,191,120,39,120,177,80,30,126,19,204,95,246,23,95,150,222,44,149,30,62,47,108,
        188,1,198,40,79,15,248,171,119,128,101,75,107,191,17,43,20,151,175,251,83,19,200,201,
        107,51,48,20,96,230,218,89,39,97,32,142,158,145,206,216,142,238,152,192,163,41,59,113,
        30,57,165,203,35,54,201,24,192,186,240,152,245,122,12,203,51,19,76,236,46,152,79,22,
        120,168,21,177,115,250,52,32,28,179,27,172,73,210,85,121,221,180,182,211,199,181,127,51,
        250,128,119,1,137,194,246,14,208,73,107,3,64,182,99,254,76,112,14,107,71,12,221,129,
        113,130,220,77,237,223,155,58,78,28,213,61,29,122,53,81,175,97,229,164,233,186,200,135,
        8,232,188,1,242,147,133,21,169,15,193,118,170,1,52,170,98,124,13,136,85,218,1,18,
        223,87,36,32,228,18,88,96,211,1,190,144,173,64,53,128,160,41,199,45,96,116,32,189,
        104,90,11,4,105,186,115,47,152,88,130,55,193,205,21,255,93,127,61,176,173,64,12,64,
        30,104,149,72,1,31,197,134,153,191,92,190,141,235,7,226,95,90,191,204,43,196,90,138,
        193,134,208,50,134,147,54,9,134,171,245,26,142,1,188,217,107,117,59,172,94,28,36,181,
        133,28,239,24,255,153,173,152,8,242,198,226,75,127,34,15,220,82,238,191,83,30,184,17,
        12,247,131,134,225,145,247,64,31,16,141,192,197,134,215,186,128,186,30,178,12,106,71,203,
        72,237,58,57,36,210,195,231,254,212,72,121,186,31,214,212,207,61,40,223,94,220,99,196,
        94,32,152,99,92,176,145,227,96,140,164,145,50,188,58,180,11,70,175,23,243,243,193,240,
        50,105,185,59,225,50,107,197,213,133,226,212,85,255,218,118,33,15,195,228,220,84,18,62,
        232,25,83,107,214,240,55,240,16,74,232,224,64,105,117,3,40,1,235,87,218,153,43,62,
        25,13,38,150,253,220,91,73,27,132,10,230,64,206,1,85,106,238,174,159,223,42,108,76,
        240,76,252,201,103,160,136,253,185,39,145,106,158,123,225,207,173,51,24,127,114,29,134,62,
        97,39,244,84,91,50,13,146,208,172,157,49,210,182,103,200,167,96,99,35,200,77,250,87,
        7,99,237,135,131,27,227,133,237,57,180,66,71,13,11,236,196,97,45,154,85,90,183,244,
        110,35,13,242,6,58,46,13,79,73,23,52,115,213,220,26,181,4,172,5,232,135,78,208,
        222,23,141,68,22,197,212,235,113,236,108,119,15,252,53,128,174,136,4,106,73,207,177,83,
        114,233,14,132,194,148,112,12,22,102,128,79,139,32,100,27,196,73,179,45,208,4,161,214,
        210,186,28,59,77,48,83,56,75,105,67,0,178,107,195,215,134,61,230,110,90,77,221,122,
        218,144,109,27,15,168,142,13,56,199,89,117,229,22,80,22,40,24,172,77,2,105,66,18,
        23,242,131,188,112,133,141,254,96,100,68,163,126,164,23,238,250,143,47,1,59,131,204,128,
        161,0,225,137,47,76,97,99,36,24,30,5,219,200,172,7,86,216,132,185,30,96,83,129,
        42,165,77,11,17,64,34,232,41,160,66,178,15,40,104,186,30,80,153,38,110,91,6,183,
        194,22,192,245,122,42,101,247,178,68,136,185,183,226,26,101,225,125,159,224,217,202,129,0,
        2,145,75,16,10,140,44,232,74,195,107,84,129,27,129,147,132,42,164,5,48,52,102,182,
        248,252,34,109,25,45,58,195,23,125,154,168,241,159,97,245,141,191,40,237,204,6,2,154,
        30,97,78,214,155,95,183,106,168,57,247,1,77,5,205,247,9,62,127,162,21,54,182,128,
        103,129,196,90,197,146,21,118,230,139,51,183,65,166,121,46,128,101,97,107,194,31,124,91,
        200,223,12,158,44,4,243,59,100,199,34,48,166,75,147,7,66,36,133,30,49,180,206,172,
        153,242,154,128,65,42,215,2,248,48,226,105,64,152,59,216,208,195,33,19,149,2,100,221,
        26,6,10,214,55,10,155,131,161,189,11,5,158,101,247,239,253,3,165,237,213,96,252,33,
        168,163,194,206,106,48,189,249,95,96,32,154,90,5,206,48,59,212,147,186,5,194,26,51,
        158,21,51,17,10,238,83,232,233,161,49,253,20,85,93,218,78,154,93,38,234,186,223,195,
        73,106,101,163,194,198,74,240,168,63,248,117,212,207,173,147,33,14,230,23,24,207,210,234,
        186,191,61,179,135,116,105,135,176,49,72,6,168,34,212,222,203,143,253,201,107,100,223,155,
        88,249,130,190,5,243,1,126,93,200,161,154,63,63,196,26,153,61,15,232,249,49,68,212,
        152,238,172,250,60,176,96,64,48,196,153,192,163,89,115,64,221,1,111,84,118,98,201,60,
        84,95,28,27,15,104,223,70,24,107,158,99,118,119,131,193,4,165,106,161,44,219,93,172,
        16,133,96,128,53,69,39,55,230,210,24,7,180,147,191,99,21,14,212,46,3,48,254,55,
        130,241,193,142,48,245,89,44,216,213,35,36,128,75,145,111,137,132,96,163,185,85,156,150,
        184,152,247,151,216,19,70,51,186,95,210,34,77,137,69,137,138,172,0,34,132,106,104,26,
        250,186,61,250,5,35,148,48,33,184,173,53,62,31,112,173,201,14,118,167,97,128,236,26,
        93,40,163,7,180,227,150,155,65,71,196,11,125,114,98,240,253,19,244,128,234,57,186,229,
        166,120,28,176,210,229,153,29,96,89,152,42,248,43,196,27,254,202,108,241,197,99,212,223,
        241,150,232,185,218,54,8,29,184,136,13,41,51,13,216,97,99,176,116,142,14,108,229,184,
        141,245,1,199,33,142,201,81,14,253,178,39,248,74,192,173,154,24,238,208,47,141,106,123,
        91,71,199,241,99,154,255,126,48,184,190,82,190,117,31,29,124,144,164,247,239,25,52,15,
        216,204,3,176,187,87,124,50,30,250,226,184,190,131,185,96,99,176,248,116,139,59,43,2,
        96,198,176,146,232,253,254,103,214,200,146,155,222,149,5,182,109,16,192,26,165,239,141,107,
        70,254,111,34,5,174,48,145,149,122,72,188,0,169,96,100,137,5,27,72,0,218,186,252,
        240,90,113,115,128,149,130,140,13,130,185,126,136,38,112,66,26,132,20,33,166,192,122,218,
        223,90,170,162,7,1,24,21,92,214,74,176,163,226,32,231,48,81,140,139,9,136,53,65,
        14,27,210,250,69,130,136,146,10,227,184,141,241,120,161,229,23,87,229,152,150,29,164,226,
        112,14,220,42,20,147,201,169,194,123,48,130,75,254,200,125,176,48,76,63,86,67,160,181,
        139,47,243,254,189,81,160,90,144,155,242,175,221,66,117,47,60,136,97,14,107,200,223,0,
        174,34,7,50,100,241,140,99,95,48,147,6,145,167,11,172,30,68,47,68,202,195,145,195,
        235,245,101,12,226,92,35,221,201,177,91,154,227,143,70,181,56,188,9,214,165,52,114,41,
        152,93,82,32,136,6,126,7,237,157,208,122,108,8,21,244,62,149,191,48,190,16,97,130,
        139,11,17,58,160,76,225,61,197,246,204,96,99,60,97,110,142,36,80,190,103,8,33,78,
        50,98,76,120,230,5,227,48,43,70,70,208,69,16,173,90,34,235,56,72,112,49,52,118,
        0,56,42,174,230,175,163,176,58,165,199,87,139,119,111,34,53,180,6,48,151,158,102,3,
        45,28,152,122,163,138,154,229,229,37,127,241,13,176,129,191,184,140,52,124,240,206,127,55,
        89,158,191,23,188,158,81,206,192,56,216,161,7,60,34,32,31,51,191,238,116,51,81,244,
        20,40,128,52,56,227,157,122,146,80,130,166,74,236,55,250,54,193,244,90,48,54,160,157,
        69,33,234,50,156,166,99,86,194,70,22,102,94,226,117,13,110,77,20,23,86,49,154,135,
        208,218,131,153,52,157,48,172,110,12,194,171,123,73,90,184,217,12,68,167,20,23,200,85,
        212,45,140,179,82,102,2,216,173,18,140,192,94,173,122,27,78,29,115,44,139,227,152,9,
        138,79,253,104,22,129,33,11,215,133,230,146,83,108,114,100,40,163,219,221,70,8,163,214,
        250,136,133,237,170,191,87,197,159,187,244,254,109,205,127,127,37,198,244,57,193,94,205,156,
        191,112,155,255,133,127,156,51,147,127,108,254,23,136,6,60,227,143,200,12,152,193,32,106,
        118,129,204,130,104,2,249,216,244,238,213,177,81,21,115,214,50,152,38,137,63,168,212,66,
        243,204,180,1,63,40,120,51,93,248,144,232,33,231,193,72,42,31,106,160,130,189,241,250,
        20,250,87,229,208,8,99,196,201,71,40,64,83,148,84,105,23,177,11,122,91,192,12,0,
        64,164,114,98,173,193,147,17,108,119,250,135,142,179,21,93,200,101,16,220,227,210,231,138,
        158,24,124,228,134,192,53,4,79,87,251,201,232,236,64,231,205,211,192,92,3,99,0,101,
        69,228,116,142,108,2,194,56,172,245,186,172,25,191,63,123,246,180,214,44,26,52,255,111,
        116,67,139,143,7,170,81,118,193,0,39,122,80,179,216,49,248,224,249,129,234,169,11,28,
        244,99,53,228,248,180,79,26,94,143,157,212,78,161,255,201,62,144,82,251,74,13,102,214,
        131,241,213,104,138,131,175,203,179,43,160,139,64,13,152,93,125,231,60,240,69,45,13,104,
        92,90,125,15,238,5,122,249,239,182,202,119,38,131,185,45,191,255,29,76,27,38,18,172,
        60,244,135,182,252,137,75,229,252,173,210,234,98,51,152,166,102,255,221,75,162,246,34,251,
        138,24,163,144,59,45,76,254,129,190,116,74,99,19,1,139,71,206,29,196,26,213,43,119,
        88,171,192,66,42,59,205,133,217,130,196,0,45,146,16,105,82,166,81,107,232,2,37,104,
        59,232,64,116,233,217,148,247,169,70,172,242,41,121,215,189,134,126,94,100,36,73,54,29,
        227,175,196,206,224,9,254,152,73,234,158,17,71,139,3,92,202,99,30,80,75,59,119,33,
        222,7,87,13,36,13,245,73,55,124,1,67,4,11,152,187,90,188,180,129,62,169,109,161,
        155,174,250,253,215,75,171,11,193,236,219,195,160,133,193,0,202,79,32,219,164,152,93,204,
        130,6,59,253,193,155,188,210,70,170,49,122,62,110,177,6,23,226,94,122,59,8,112,96,
        17,80,3,93,126,2,110,8,166,232,102,223,96,135,233,183,254,234,24,208,189,3,150,47,
        101,59,64,147,242,173,87,193,8,210,57,84,201,40,69,73,13,228,232,112,168,145,40,35,
        196,249,193,132,97,98,116,5,70,21,219,105,13,17,36,152,31,122,216,96,9,27,171,49,
        225,199,194,246,141,255,10,50,157,118,146,147,56,31,131,72,97,35,95,220,218,193,52,12,
        165,94,36,70,185,208,199,245,39,215,48,223,50,190,80,94,216,129,248,45,88,121,4,170,
        14,68,213,191,251,30,189,37,224,233,129,57,100,209,27,227,254,214,52,96,246,127,251,167,
        225,191,210,232,82,8,25,218,51,88,224,200,96,224,33,104,252,194,198,52,167,92,112,165,
        243,147,104,161,151,71,209,253,203,143,243,112,140,12,38,27,208,253,33,223,103,116,167,120,
        247,85,241,238,42,187,61,96,42,252,205,75,197,21,145,186,81,78,234,166,213,228,245,96,
        254,64,36,96,208,225,8,137,3,214,55,138,24,210,96,168,33,18,76,233,221,160,97,187,
        63,213,112,147,0,77,132,14,95,50,20,15,102,45,224,195,140,109,185,64,193,70,13,166,
        163,153,28,181,164,117,36,39,15,131,126,253,5,50,71,148,157,197,207,82,191,34,143,227,
        179,13,190,22,187,175,232,168,203,244,6,241,62,70,158,96,47,17,151,48,205,15,58,50,
        97,180,130,155,68,43,216,153,50,173,36,232,76,118,210,32,118,106,2,99,155,206,216,104,
        136,34,200,174,176,66,64,70,112,36,192,139,246,39,127,43,223,120,15,26,7,86,7,200,
        5,193,76,105,96,26,30,97,77,255,10,14,34,246,97,181,25,70,61,104,183,128,175,86,
        30,150,222,142,128,166,209,190,5,131,112,134,34,35,97,169,64,45,226,68,81,186,53,183,
        47,221,9,206,78,2,220,75,235,60,27,18,32,4,169,6,9,190,53,84,0,168,107,51,
        16,113,35,198,134,155,128,168,3,200,44,193,171,193,205,161,66,254,109,241,249,90,241,210,
        102,104,102,226,172,7,47,57,236,170,64,9,127,107,224,141,103,108,211,242,88,225,72,141,
        166,53,200,134,82,155,201,109,9,100,131,120,148,211,168,250,227,47,203,183,159,250,99,91,
        145,163,40,17,224,78,135,181,36,238,62,57,231,126,134,176,245,156,97,9,157,217,165,167,
        92,3,241,56,74,95,53,252,26,215,170,100,77,62,208,61,54,122,20,251,71,41,71,127,
        226,126,113,250,190,118,246,68,135,198,185,90,138,191,198,201,138,204,130,203,134,91,20,32,
        122,147,160,220,175,21,242,143,138,83,87,139,249,28,172,31,246,168,198,44,244,87,35,240,
        168,53,33,196,68,240,13,16,100,2,21,141,139,158,76,60,226,58,55,129,130,184,216,71,
        13,116,161,215,244,68,194,200,160,74,175,135,121,69,18,168,180,186,83,158,93,173,192,129,
        19,152,104,17,221,40,246,151,41,253,16,30,179,195,7,87,163,11,86,216,253,192,114,80,
        155,184,23,191,235,226,212,131,22,155,35,208,21,248,243,131,56,121,152,157,183,244,212,7,
        208,146,205,246,133,217,46,48,227,140,187,61,83,190,255,250,131,200,113,254,1,36,239,67,
        84,139,26,238,11,193,93,225,198,80,228,109,190,15,162,40,188,222,15,224,39,90,237,11,
        185,250,16,227,196,187,123,47,152,126,191,15,226,129,132,244,125,152,114,212,106,159,100,171,
        7,177,145,220,149,137,92,48,127,153,5,8,36,189,176,51,15,198,30,119,64,86,23,208,
        247,33,249,80,208,187,212,197,174,27,107,88,148,77,55,180,234,180,63,152,4,211,130,172,
        45,116,44,135,152,81,178,5,66,94,237,143,154,63,62,3,230,181,180,150,247,175,222,142,
        18,47,226,123,152,116,0,175,18,147,223,104,186,206,37,122,178,160,244,253,220,85,127,126,
        22,251,77,222,100,109,108,198,227,83,202,206,116,246,65,184,11,99,244,66,100,108,52,33,
        42,81,146,134,63,54,114,26,60,6,23,115,90,244,203,72,210,107,96,45,21,80,243,7,
        151,252,171,131,254,234,102,56,11,240,38,240,119,29,244,15,238,134,62,110,65,27,21,248,
        51,100,229,39,252,0,65,84,31,122,1,85,19,225,220,137,91,103,18,7,43,39,17,135,
        30,159,5,190,167,89,240,136,139,203,254,250,100,237,44,224,83,61,252,149,118,130,231,194,
        50,239,130,23,6,182,128,24,143,91,141,153,140,109,43,73,87,119,32,233,75,214,167,66,
        13,96,0,137,110,243,244,237,210,218,26,248,214,160,168,80,167,25,142,99,215,132,196,85,
        145,110,180,239,58,55,12,225,117,97,251,106,196,245,107,75,236,9,40,177,108,62,71,184,
        157,224,81,89,149,92,31,238,129,74,63,32,218,140,215,142,159,214,234,238,198,139,237,208,
        245,1,136,169,152,55,192,49,42,190,206,131,187,1,174,42,165,117,43,246,17,75,203,143,
        160,49,167,177,0,166,158,76,98,112,18,165,92,59,113,11,47,169,37,33,58,162,28,244,
        135,54,231,117,247,124,60,111,109,247,90,156,189,206,90,0,9,125,193,170,141,61,177,75,
        167,254,57,180,220,127,249,243,79,174,8,105,255,162,197,183,77,121,61,115,87,203,215,239,
        227,122,231,183,138,207,71,163,236,225,24,16,166,52,244,140,82,135,133,141,103,48,71,127,
        190,95,217,5,108,123,229,14,37,21,152,104,98,119,27,230,131,197,43,162,190,0,247,20,
        9,101,132,43,168,211,128,252,177,27,194,55,215,65,151,85,236,246,242,130,81,66,81,84,
        212,224,112,205,0,16,247,133,166,38,138,249,21,118,128,192,215,40,189,191,1,206,105,105,
        224,142,63,149,11,174,221,42,225,34,14,239,115,22,2,79,64,186,193,178,123,229,24,173,
        34,91,27,205,142,189,73,55,155,78,235,196,103,141,152,201,67,63,121,228,26,32,45,55,
        115,138,119,55,252,169,49,255,218,72,105,229,49,167,246,240,3,56,231,180,234,41,8,193,
        28,75,212,249,96,190,3,233,130,160,130,254,188,208,0,111,7,97,38,229,91,57,8,241,
        21,207,246,112,19,23,133,92,138,53,9,156,208,220,193,204,122,121,168,178,7,233,161,4,
        136,147,87,213,3,84,9,44,175,112,163,106,71,98,109,65,102,161,222,120,145,101,100,107,
        51,187,228,239,8,37,201,242,131,42,107,231,30,44,9,211,129,57,107,174,191,180,115,141,
        227,52,237,199,179,237,156,88,189,203,176,56,52,131,152,174,152,95,134,110,178,98,96,88,
        97,75,40,204,84,202,238,102,253,41,50,81,34,187,15,139,65,81,220,5,3,2,52,29,
        148,147,238,201,1,90,133,41,141,5,65,180,177,110,90,89,180,163,140,120,238,106,241,101,
        158,48,229,100,187,63,254,0,236,128,92,180,59,88,153,117,2,70,198,52,99,55,6,47,
        216,50,220,170,2,165,174,131,234,19,11,201,69,86,34,209,152,117,82,168,57,131,213,95,
        195,212,34,190,234,50,141,84,82,197,95,123,239,152,96,139,125,236,148,96,51,222,210,245,
        199,6,253,169,231,197,167,91,197,219,219,152,35,102,237,68,240,8,152,216,217,196,249,99,
        108,218,219,3,148,116,51,122,130,242,196,177,114,3,1,154,32,251,59,131,229,133,124,112,
        107,13,69,233,245,12,166,127,123,60,47,115,184,185,153,106,127,240,183,139,15,16,27,250,
        107,155,66,95,96,199,116,214,165,77,84,93,104,102,189,19,52,20,38,22,101,119,24,51,
        236,45,84,130,156,139,216,7,166,233,248,67,43,193,248,106,97,103,33,24,88,139,0,199,
        231,129,89,255,36,110,91,36,96,57,80,176,192,73,34,72,188,12,194,126,108,228,49,81,
        54,53,46,201,42,182,8,66,252,122,108,215,83,33,8,14,30,12,241,44,252,151,247,10,
        91,19,66,209,99,8,53,139,229,63,100,207,24,152,140,139,31,7,185,103,202,89,52,128,
        30,65,161,173,78,161,152,109,174,216,115,76,114,182,76,105,0,165,129,192,64,42,50,18,
        188,9,45,144,32,219,68,40,20,39,214,192,3,253,123,255,64,113,121,0,38,3,63,32,
        104,7,227,89,133,90,113,251,26,112,90,61,164,0,82,167,129,44,228,146,11,8,168,217,
        153,78,61,113,254,83,240,3,205,11,192,213,159,82,132,222,68,40,127,90,133,179,131,242,
        179,23,162,76,12,237,232,41,136,64,151,31,5,247,166,164,10,136,239,149,162,123,161,96,
        19,128,140,108,32,205,157,180,207,17,245,90,229,190,68,152,25,168,24,7,243,159,60,74,
        110,189,144,207,23,182,103,184,142,143,200,69,235,86,103,224,248,226,68,213,121,128,200,5,
        178,199,186,213,23,179,218,31,64,32,62,81,150,183,143,89,158,74,20,107,56,71,32,149,
        252,29,235,20,115,59,246,88,44,30,191,252,240,74,240,168,95,212,118,209,106,1,154,50,
        157,23,81,47,24,29,70,183,253,180,99,116,165,204,238,30,47,102,253,184,254,148,16,255,
        241,204,9,185,148,184,146,50,141,214,10,17,14,238,25,84,17,145,17,40,237,76,3,205,
        48,229,188,10,54,250,26,22,232,174,220,44,206,44,113,58,30,211,75,191,221,47,223,153,
        12,27,72,34,225,88,92,86,73,53,177,32,239,148,81,130,177,108,76,25,160,60,203,119,
        46,109,188,218,78,167,9,186,1,200,208,167,101,48,23,213,87,73,8,57,0,216,36,48,
        159,236,102,199,119,127,181,210,111,175,99,41,176,248,130,33,46,225,142,105,90,191,104,166,
        179,233,112,116,88,206,140,203,101,195,156,246,198,229,16,43,17,14,202,121,80,97,44,78,
        200,50,46,127,241,77,197,112,103,36,72,145,103,52,226,218,43,236,197,217,229,221,199,138,
        207,154,55,172,234,15,18,91,84,211,149,59,103,53,96,43,244,228,234,176,63,248,36,120,
        176,80,126,54,86,43,250,130,135,98,52,67,91,13,54,188,143,245,174,30,83,5,53,44,
        19,12,191,71,107,144,139,202,95,216,98,179,223,34,252,173,137,135,193,175,163,218,63,183,
        101,50,232,221,253,115,115,71,251,105,173,195,0,91,224,105,39,244,78,27,172,62,216,236,
        230,14,242,164,193,140,187,96,96,38,52,104,212,113,226,28,118,104,198,119,104,110,79,217,
        210,221,70,55,131,92,31,177,229,150,232,49,168,58,232,35,198,64,130,85,141,33,221,141,
        40,236,137,215,37,210,39,206,193,130,141,65,119,73,40,48,138,156,209,253,192,205,59,92,
        19,144,45,87,110,136,199,16,14,115,171,173,154,72,57,83,149,71,197,160,98,211,84,238,
        84,166,4,84,209,70,236,60,77,62,99,243,203,67,107,7,160,85,243,1,239,162,167,133,
        84,199,205,6,174,87,226,189,123,131,32,201,240,138,83,120,136,131,27,235,204,105,182,134,
        110,155,28,24,73,11,6,25,134,128,180,59,67,147,37,242,199,74,186,77,215,163,143,42,
        199,126,128,39,56,245,160,218,57,141,153,243,82,238,57,220,158,139,138,2,72,104,239,68,
        65,125,232,106,52,107,189,46,253,240,55,223,50,211,150,214,6,10,155,143,131,177,161,226,
        214,38,135,112,184,173,23,101,67,41,249,89,59,66,227,97,138,231,107,1,227,218,243,110,
        25,87,214,24,142,135,53,7,184,183,213,101,162,51,10,218,28,162,80,94,123,152,76,152,
        186,230,108,78,33,191,88,28,30,83,218,56,83,83,177,223,182,91,134,90,229,86,28,102,
        99,46,31,84,202,226,75,229,172,236,107,90,9,219,33,241,198,130,0,86,29,210,73,21,
        2,95,229,167,138,183,236,170,242,153,1,42,109,192,194,109,142,193,196,222,109,10,86,166,
        25,12,79,51,86,173,94,48,154,169,150,5,217,66,156,48,136,247,210,26,194,138,128,195,
        245,59,34,95,160,110,42,14,63,245,111,12,128,183,198,28,33,25,22,252,213,180,102,233,
        105,174,175,80,253,119,155,165,241,53,174,207,226,30,193,131,73,254,129,2,116,231,82,88,
        217,192,53,196,96,145,57,111,224,63,188,231,15,77,42,109,233,116,214,50,101,201,16,165,
        13,44,84,121,224,67,162,155,79,163,85,86,4,234,228,103,146,225,69,164,227,117,187,241,
        4,131,158,166,144,139,67,170,200,183,87,196,123,25,76,81,252,78,62,189,221,69,19,10,
        245,93,113,226,169,191,250,150,39,127,58,165,247,129,140,135,137,17,158,123,56,95,84,129,
        249,5,36,145,68,155,235,141,68,11,8,103,48,119,41,163,50,174,216,17,170,249,183,188,
        63,242,0,215,234,56,206,180,27,60,61,47,12,172,16,55,42,200,137,246,103,122,104,254,
        141,184,229,202,80,53,81,209,132,153,2,170,137,249,14,65,112,85,32,189,255,63,179,84,
        226,130,86,125,57,143,69,111,200,4,212,24,66,170,51,130,132,248,14,27,30,170,154,20,
        21,86,197,230,69,12,98,212,227,198,122,188,38,25,233,245,205,224,222,92,13,35,193,138,
        38,251,98,156,36,154,85,210,42,196,6,37,138,26,148,30,142,50,185,41,229,70,48,42,
        169,22,49,15,70,84,212,160,83,239,150,75,82,143,116,229,135,179,12,187,134,120,220,29,
        153,176,193,109,252,160,12,106,20,68,193,191,204,153,240,227,163,36,113,151,238,82,30,203,
        15,231,74,195,175,170,134,253,167,51,223,29,129,134,255,116,230,204,119,223,29,137,253,106,
        107,35,158,146,164,182,83,182,83,59,232,238,157,67,29,112,231,74,48,57,89,122,191,233,
        79,94,2,223,12,181,124,143,153,56,111,161,86,108,214,92,207,176,18,102,234,156,219,227,
        224,230,98,51,186,200,54,186,21,241,177,193,84,130,195,140,41,91,7,150,26,99,90,100,
        236,125,0,145,56,104,23,76,215,236,52,83,240,170,106,242,122,42,5,237,61,67,79,35,
        209,108,52,110,205,208,218,232,133,65,226,40,84,1,168,160,193,94,48,26,213,168,231,55,
        212,132,235,133,56,154,197,48,156,190,167,140,115,248,145,185,187,186,71,104,193,100,140,91,
        211,37,62,8,35,32,14,180,205,223,3,225,11,219,243,39,63,55,91,90,120,162,212,116,
        137,13,131,59,207,84,236,81,213,21,89,44,62,150,152,100,245,104,252,146,149,95,237,104,
        242,251,46,227,241,71,49,18,63,196,51,98,113,175,30,23,72,182,169,85,198,228,181,171,
        44,45,223,8,121,8,17,45,189,185,31,204,188,1,192,146,185,206,153,73,165,178,109,21,
        126,150,209,205,155,168,24,253,83,42,42,236,72,27,57,195,239,247,167,240,201,229,22,180,
        225,98,196,229,235,32,148,161,141,99,97,225,194,50,112,167,130,55,121,224,146,226,139,23,
        133,141,254,194,214,86,113,121,157,219,147,203,198,214,61,67,3,253,47,55,44,77,196,197,
        138,188,46,193,169,18,95,144,157,104,102,150,40,116,4,15,193,113,189,166,12,80,210,182,
        168,127,99,5,166,140,20,144,171,182,176,182,6,17,138,89,193,111,228,202,43,44,137,16,
        226,27,95,150,10,50,200,67,40,133,119,183,252,193,92,113,107,25,11,194,168,46,86,234,
        14,177,177,115,247,77,48,254,48,148,110,141,75,119,217,38,53,11,67,83,137,138,172,191,
        160,90,140,112,178,18,33,170,207,14,161,193,128,173,90,162,199,230,179,145,73,179,171,203,
        32,106,134,13,66,127,129,157,28,166,89,180,246,33,239,22,54,86,112,201,98,172,240,39,
        250,34,145,170,226,8,182,223,66,71,134,105,87,90,228,226,200,219,160,127,32,60,228,72,
        165,16,108,162,48,177,144,140,52,99,67,152,238,195,82,19,240,80,179,86,120,122,136,204,
        21,15,18,95,76,201,159,18,4,249,68,209,108,184,145,118,252,40,207,224,7,209,234,248,
        209,106,244,67,175,96,47,224,194,207,82,67,135,64,172,252,224,147,242,229,39,162,75,59,
        59,6,164,78,67,94,5,110,100,170,85,90,206,42,99,168,82,122,186,174,150,224,178,114,
        252,94,79,67,28,250,37,52,17,156,55,70,170,179,155,113,40,114,51,72,158,208,203,16,
        251,32,241,236,48,38,104,227,152,69,166,197,205,232,189,86,51,249,199,60,253,248,137,74,
        170,56,138,79,161,194,162,212,116,109,220,171,82,219,31,24,2,205,128,213,21,48,248,209,
        108,58,221,247,163,103,166,92,237,247,148,102,39,177,59,21,106,52,196,32,197,75,177,153,
        92,113,74,29,172,67,41,230,141,10,173,43,130,17,12,247,25,97,230,145,227,232,174,4,
        183,126,5,205,134,222,126,238,38,50,0,98,92,173,134,69,44,211,192,40,198,58,91,232,
        9,192,152,148,74,211,201,63,163,1,152,33,226,26,139,112,165,121,9,14,144,106,138,149,
        18,119,195,3,223,185,48,251,153,235,192,181,224,62,156,238,210,172,44,35,200,47,105,173,
        66,207,49,214,58,76,112,89,217,8,39,148,22,130,143,27,161,64,201,215,51,254,216,96,
        233,209,32,106,60,158,146,0,139,105,26,2,109,240,110,104,194,206,166,56,227,217,137,155,
        207,122,38,131,162,130,198,137,187,169,33,100,65,93,156,106,135,0,192,36,19,210,10,2,
        8,210,202,162,199,109,35,69,46,157,121,148,65,236,100,26,34,251,21,197,52,220,229,112,
        140,148,85,10,1,143,158,174,13,136,233,18,21,185,113,164,185,146,152,238,180,251,24,173,
        42,45,18,195,94,34,19,195,126,63,66,192,163,125,44,191,11,93,76,162,204,59,46,28,
        99,2,109,90,14,124,169,133,248,5,179,203,156,132,241,115,207,129,253,217,48,137,211,130,
        103,218,52,127,109,179,188,61,133,103,137,169,81,220,111,151,59,51,97,130,165,33,5,46,
        69,162,143,51,66,32,62,58,150,219,81,89,169,12,75,65,221,192,224,92,112,128,216,158,
        105,107,130,118,221,184,164,216,9,188,75,17,253,11,29,82,21,253,139,183,241,232,191,124,
        235,215,210,212,82,149,19,156,246,186,48,82,232,209,109,55,142,112,215,110,145,70,172,61,
        214,28,8,160,98,113,232,14,2,255,253,32,51,35,90,240,215,15,131,23,11,152,151,147,
        7,106,48,3,138,66,211,139,199,158,194,125,125,49,220,158,33,146,105,129,121,179,48,204,
        113,13,250,23,140,93,214,221,79,116,84,191,103,125,2,214,132,100,61,16,195,165,42,244,
        119,156,180,245,162,48,238,1,82,79,71,163,121,31,52,46,12,237,124,174,56,86,184,202,
        26,36,148,6,238,162,28,19,39,139,5,32,80,19,232,228,200,222,152,172,160,242,125,222,
        211,96,163,26,83,251,99,172,98,10,249,37,254,84,218,122,94,200,139,74,91,204,159,16,
        76,202,252,209,182,133,240,79,42,243,117,173,50,111,34,14,57,195,231,216,177,104,210,64,
        194,66,11,82,130,25,8,201,88,216,120,143,103,159,232,128,29,124,136,83,16,154,9,234,
        57,134,72,212,209,161,57,51,9,139,50,253,146,79,150,131,12,150,54,176,22,94,249,55,
        147,114,183,157,125,34,129,145,54,45,64,142,247,130,43,218,115,181,135,114,132,75,53,118,
        105,207,152,166,113,58,33,174,158,147,53,190,41,173,173,148,239,191,6,0,165,39,253,176,
        140,84,168,245,77,105,249,17,29,163,143,144,167,158,2,125,236,167,125,195,175,46,216,102,
        194,144,253,224,101,214,194,215,141,42,95,239,113,14,67,7,203,69,95,146,221,148,210,216,
        101,255,238,27,201,227,7,155,90,190,248,2,22,237,224,55,242,204,192,176,82,211,145,51,
        199,152,105,162,29,61,193,232,212,181,85,59,40,107,208,216,203,225,206,210,100,227,127,117,
        114,40,226,230,145,200,104,139,50,237,85,176,197,83,202,15,97,57,51,44,121,134,110,7,
        80,249,208,6,24,16,255,101,63,222,19,178,250,10,121,143,92,213,250,250,222,179,187,177,
        12,161,59,101,119,234,41,222,61,5,104,130,213,7,41,123,190,185,19,92,95,225,180,74,
        185,127,64,225,20,124,83,47,170,233,78,199,214,147,9,172,7,112,141,48,223,74,39,49,
        197,70,162,191,254,178,152,127,22,114,59,131,96,126,40,13,140,248,139,79,5,184,112,87,
        151,247,13,33,46,104,101,198,64,85,230,197,210,131,52,78,28,64,132,88,91,212,158,91,
        49,39,9,121,168,86,192,242,245,135,243,175,242,62,152,102,52,15,172,158,28,111,63,122,
        173,110,71,208,59,119,239,225,78,127,124,41,207,208,46,136,93,103,65,247,66,204,101,176,
        28,241,124,140,194,173,219,177,177,242,80,100,120,88,83,4,111,245,14,54,242,233,75,153,
        53,76,27,46,213,105,236,231,44,169,108,251,145,231,72,25,181,240,44,118,93,164,194,178,
        145,80,149,136,177,170,24,64,190,254,48,3,200,85,116,61,59,3,127,146,226,20,204,190,
        40,93,191,43,200,253,131,13,255,221,102,5,19,252,164,59,184,197,88,151,13,226,119,45,
        201,20,47,87,243,130,21,231,173,13,196,87,92,227,243,162,176,125,131,110,232,88,243,7,
        230,88,250,249,76,127,252,10,37,121,121,18,122,150,124,49,147,216,252,160,61,93,26,132,
        203,118,177,114,170,65,92,1,164,187,174,145,238,76,153,6,239,191,137,170,89,17,216,138,
        112,160,230,38,165,208,146,83,156,86,181,12,244,46,92,3,25,224,226,60,100,170,134,6,
        174,78,213,208,22,54,159,43,139,213,210,151,134,158,129,29,85,162,23,166,231,26,169,174,
        152,254,8,15,140,137,99,116,60,3,85,156,80,19,95,201,200,223,185,4,166,26,198,98,
        100,152,113,115,96,153,63,41,236,204,163,17,223,124,203,203,241,73,49,127,191,176,209,31,
        145,179,195,3,182,226,164,59,18,82,80,14,243,205,13,120,241,149,184,124,226,147,14,244,
        176,184,204,31,201,255,73,99,20,129,243,216,18,144,184,118,43,148,179,170,117,196,194,60,
        26,91,57,171,159,135,102,194,104,240,49,152,234,165,144,23,53,137,74,112,186,3,12,230,
        32,0,136,143,2,99,121,95,23,33,41,174,236,18,55,69,197,42,74,107,174,134,194,236,
        32,94,225,67,84,170,225,85,230,73,62,95,167,32,9,170,153,168,134,247,84,161,73,176,
        86,82,4,126,178,200,143,253,178,70,245,239,253,151,78,232,157,184,222,60,206,110,204,142,
        71,239,14,104,162,169,172,95,223,141,107,15,200,91,177,88,70,99,214,83,204,57,146,211,
        10,255,144,124,28,78,173,242,254,110,125,195,75,59,200,88,106,154,10,55,94,101,77,27,
        224,113,206,172,49,88,242,53,203,10,251,61,98,176,93,6,192,171,53,112,136,48,126,98,
        233,194,211,227,212,143,125,63,238,7,62,153,244,242,106,147,72,241,193,68,75,186,182,67,
        173,29,31,191,214,33,71,101,225,226,113,215,205,26,216,82,68,237,97,21,127,132,61,215,
        32,34,125,26,194,214,97,212,46,79,15,128,233,143,123,148,85,215,85,69,187,180,177,26,
        102,89,110,17,219,165,173,57,154,30,158,58,192,45,242,115,120,60,230,92,175,27,59,107,
        240,237,94,231,10,234,244,105,220,99,8,61,169,227,65,30,113,66,226,28,219,145,125,15,
        182,103,239,216,46,79,69,94,22,156,61,60,123,123,206,77,232,224,249,97,226,184,255,93,
        232,114,198,51,170,21,237,232,64,169,26,158,140,228,45,97,174,88,212,254,181,227,135,83,
        154,184,213,78,86,175,211,241,199,240,16,43,3,167,118,226,46,59,127,228,9,136,21,87,
        68,97,162,238,205,123,44,11,37,14,81,218,18,85,231,5,235,156,144,230,254,149,29,196,
        167,16,73,174,30,227,146,12,80,171,49,95,100,63,200,139,226,71,224,153,20,102,3,82,
        218,169,31,79,68,254,137,38,130,188,221,230,87,133,132,191,120,167,176,125,155,203,255,63,
        30,3,8,142,204,20,123,173,116,242,125,255,131,203,218,210,221,7,137,170,72,227,16,96,
        205,83,7,232,123,125,16,209,247,250,253,241,238,22,62,9,9,220,23,29,240,22,233,198,
        239,142,157,213,252,241,161,226,214,50,99,10,2,241,99,134,174,111,59,172,245,26,157,46,
        53,166,250,146,187,92,205,28,244,47,151,214,47,131,137,198,27,66,238,190,9,38,150,232,
        204,122,236,52,56,103,149,162,145,40,115,19,219,39,194,33,179,60,70,88,125,216,80,59,
        104,99,43,95,172,100,25,77,110,15,70,211,48,79,247,211,234,193,68,41,80,170,242,112,
        62,38,10,233,140,250,94,199,228,177,152,133,203,221,98,199,234,119,59,213,15,86,134,0,
        238,122,46,30,161,1,202,17,168,248,153,120,97,79,58,140,68,83,216,0,111,255,11,77,
        74,205,151,232,162,138,96,248,169,255,114,166,176,61,14,46,110,232,207,70,183,85,117,130,
        99,165,6,111,115,193,192,26,31,102,81,78,10,119,58,60,170,162,134,183,15,240,29,142,
        254,198,178,114,22,143,54,118,225,78,177,75,53,76,106,112,101,210,95,188,137,91,50,249,
        21,108,240,163,21,94,190,32,106,200,133,133,197,62,210,73,183,51,9,160,71,232,123,243,
        163,192,166,152,191,82,122,52,200,106,37,196,73,120,173,125,145,70,17,173,107,196,48,236,
        34,132,43,18,173,216,97,25,113,70,70,3,5,239,102,59,221,132,99,118,26,231,232,88,
        173,27,55,53,117,14,201,212,233,33,243,154,140,61,93,224,82,21,126,208,49,93,8,33,
        170,58,98,0,39,210,241,146,18,50,164,193,219,90,106,99,145,189,225,52,170,36,49,145,
        180,199,184,93,28,5,162,6,145,184,199,26,132,101,57,224,21,227,85,58,44,170,200,24,
        119,112,79,97,124,70,156,27,9,51,253,180,237,1,156,146,198,194,96,128,35,183,71,73,
        220,32,218,48,156,166,88,37,108,88,149,79,41,77,45,118,27,33,139,95,140,255,25,129,
        2,214,165,205,215,238,137,86,34,32,133,45,166,52,96,92,186,252,45,194,72,94,183,88,
        181,41,65,215,247,80,242,189,26,3,48,55,226,126,49,46,254,221,88,1,41,146,53,45,
        57,78,205,196,241,24,195,11,226,54,86,52,81,229,227,79,141,151,31,206,151,31,94,41,
        206,220,46,230,111,139,75,177,234,33,139,59,223,52,80,66,207,232,9,180,217,33,118,34,
        157,35,144,252,148,35,14,28,192,77,217,30,198,115,21,215,206,33,144,58,19,97,252,153,
        136,140,252,135,200,87,179,100,187,145,139,15,28,137,1,94,62,144,3,136,43,128,10,219,
        19,124,31,39,47,35,221,7,42,46,1,228,55,165,213,167,120,7,7,81,86,169,62,92,
        84,77,141,86,13,239,254,112,154,176,192,27,220,131,110,35,92,82,227,2,215,117,211,237,
        93,22,4,219,148,0,199,97,68,139,223,143,109,112,247,77,249,249,173,248,251,255,1,156,
        123,204,238,158,122,141,84,180,63,243,179,124,48,8,76,139,188,224,25,239,109,88,29,6,
        245,136,199,72,182,166,185,21,122,201,163,47,138,207,71,69,72,56,53,225,95,165,155,172,
        78,218,201,108,138,175,74,22,202,76,94,223,76,249,250,84,74,92,106,230,112,209,52,237,
        30,164,185,143,77,91,221,86,82,79,69,7,133,255,191,68,74,196,223,158,211,167,126,173,
        158,53,244,244,41,52,77,202,65,229,75,181,163,253,180,171,192,63,248,63,245,91,12,135,
        200,18,125,107,59,9,104,225,223,223,42,15,161,154,81,162,79,106,123,10,12,205,81,229,
        40,184,53,10,253,110,58,170,182,227,78,204,113,48,161,96,17,173,68,159,18,252,246,91,
        240,106,76,161,215,90,244,94,61,10,225,160,82,90,190,228,175,221,47,245,15,42,29,104,
        4,177,228,217,85,127,192,59,30,219,82,230,5,67,225,171,36,21,122,163,98,138,227,140,
        157,50,36,202,45,159,197,17,192,13,190,107,183,36,26,218,105,170,30,1,86,83,59,18,
        38,30,224,113,61,165,184,124,205,95,121,236,175,190,85,194,119,234,183,192,134,88,9,244,
        93,86,119,146,10,198,240,171,24,149,241,75,141,222,170,167,188,174,211,124,88,66,41,108,
        206,251,235,239,139,163,83,77,254,163,231,254,224,175,202,169,179,223,106,226,35,182,235,48,
        96,122,186,229,197,26,130,170,131,182,212,80,126,197,150,237,16,200,128,171,27,107,24,140,
        13,5,99,75,254,234,45,106,43,190,51,61,65,124,208,132,101,60,65,206,38,255,253,128,
        63,249,2,17,168,38,172,22,182,229,174,103,204,174,148,1,86,71,246,12,86,150,130,123,
        16,24,143,214,246,148,77,185,227,73,240,251,179,73,195,9,59,78,60,240,23,183,112,173,
        106,58,202,166,98,68,131,206,28,218,97,207,242,204,144,63,49,90,183,103,216,22,150,41,
        115,232,171,207,144,249,154,98,127,241,245,193,207,191,166,199,216,95,122,253,245,151,252,24,
        253,37,32,7,249,49,246,23,95,127,253,25,119,142,253,37,32,95,9,152,209,95,124,253,
        217,161,67,159,211,115,197,15,130,243,5,227,22,251,43,112,108,145,200,53,197,126,169,71,
        145,55,192,57,229,101,212,37,77,64,252,139,211,175,74,219,143,235,172,159,14,196,144,210,
        80,79,66,212,179,89,248,215,212,83,74,0,22,243,201,168,34,159,213,83,32,232,10,234,
        154,220,213,242,32,58,178,32,11,180,67,171,254,9,247,130,42,132,231,139,255,118,225,41,
        173,190,15,110,110,151,160,209,248,243,58,34,132,248,227,117,230,238,110,194,17,126,223,69,
        144,252,171,119,247,39,72,229,91,247,203,51,59,21,82,84,95,132,115,179,213,34,92,87,
        218,128,156,165,71,151,96,13,126,191,216,69,32,126,175,252,197,32,252,94,65,140,64,236,
        87,34,119,19,189,221,184,125,119,137,250,56,105,221,69,19,236,34,196,31,39,173,191,79,
        34,171,100,142,75,142,34,201,139,4,54,152,29,0,153,173,20,216,31,46,24,78,47,230,
        114,98,226,28,190,83,191,53,83,233,180,126,30,87,250,218,21,127,251,37,126,13,223,169,
        255,1,50,29,25,233,19,120,102,174,157,179,36,184,249,163,148,182,243,116,79,215,166,63,
        182,165,208,87,45,246,89,253,222,208,47,244,197,219,227,229,242,97,123,250,90,209,254,152,
        133,177,118,2,44,239,200,61,127,240,5,54,146,175,52,196,68,237,200,58,93,58,126,159,
        91,199,82,90,241,200,54,187,210,92,179,50,154,125,160,224,15,245,140,109,135,190,198,31,
        212,142,159,143,93,244,12,204,188,9,64,16,19,151,47,135,224,52,249,85,61,145,248,185,
        29,79,74,81,176,213,94,49,219,118,190,24,23,227,180,19,237,255,161,69,205,180,118,245,
        251,202,110,241,73,199,186,125,95,221,13,70,251,206,49,12,171,199,206,186,70,75,197,104,
        193,198,83,127,117,177,69,107,248,211,217,166,131,135,26,105,200,168,173,22,126,128,169,125,
        7,138,164,77,204,171,173,60,27,205,10,63,104,109,162,197,17,209,226,72,77,139,35,208,
        162,29,53,183,164,50,111,250,193,240,97,59,177,13,136,68,37,112,14,4,193,162,49,112,
        176,191,117,35,6,17,191,17,249,79,64,248,155,146,107,240,153,122,146,148,230,70,222,127,
        121,137,174,47,211,232,187,122,42,123,222,232,48,83,182,194,27,118,133,173,25,108,32,183,
        234,240,11,82,23,196,189,35,11,66,4,61,164,248,227,81,217,194,198,40,182,150,111,100,
        19,245,24,252,65,73,144,163,31,250,154,198,57,120,40,26,165,56,253,107,240,112,13,222,
        200,161,100,31,237,224,33,110,220,82,211,184,165,78,227,150,42,189,197,77,67,148,100,67,
        149,86,9,134,195,21,10,199,230,21,170,24,154,219,181,196,219,181,212,182,107,81,121,77,
        143,132,173,184,205,145,104,64,96,46,28,47,100,170,182,112,84,228,165,202,65,169,109,75,
        109,219,150,154,182,45,216,246,72,28,238,145,10,184,71,170,225,30,137,195,61,82,1,247,
        72,37,25,105,115,8,25,71,137,221,136,182,21,228,118,36,73,121,247,8,91,68,179,68,
        165,43,148,48,252,141,17,31,158,42,104,209,30,199,185,189,2,231,246,106,156,219,227,56,
        183,87,224,220,94,137,243,207,39,77,203,196,82,46,170,54,4,120,66,189,172,79,114,229,
        87,56,142,148,15,217,190,98,200,106,48,45,187,128,105,217,11,76,45,54,159,237,2,230,
        179,189,192,124,86,3,230,243,93,192,124,190,23,152,207,107,192,124,177,11,152,47,246,2,
        243,133,122,140,118,91,89,144,15,41,135,254,160,30,209,157,78,35,249,147,233,24,74,249,
        198,64,97,99,190,184,125,77,225,151,26,190,85,191,195,2,81,188,4,54,184,113,61,24,
        221,81,228,51,24,167,139,240,182,188,50,24,92,190,166,208,131,122,18,181,233,9,59,113,
        30,44,229,85,48,178,124,147,191,66,175,241,96,242,121,245,8,237,136,41,197,129,119,133,
        119,139,10,63,169,167,109,19,28,86,120,141,151,223,175,93,87,228,179,122,36,101,24,24,
        19,43,193,175,3,165,133,126,69,62,195,7,211,130,48,90,41,13,189,41,222,125,165,136,
        71,21,76,125,210,212,19,109,24,78,123,138,191,115,185,116,101,178,252,108,209,31,152,83,
        196,39,141,191,225,157,194,137,44,222,172,162,148,174,92,43,207,13,149,198,23,148,240,29,
        124,117,28,186,183,88,41,13,78,149,238,244,43,225,11,12,124,187,12,196,21,183,114,6,
        158,41,242,89,253,22,188,239,30,36,200,236,51,127,112,88,32,38,94,170,199,45,113,250,
        69,41,223,153,194,45,255,240,5,208,236,2,21,130,28,177,109,242,211,243,120,33,252,200,
        131,114,255,125,69,126,210,232,27,10,103,203,193,175,72,28,99,127,233,245,151,127,224,199,
        232,175,218,150,182,12,215,212,21,127,96,201,223,185,165,136,71,8,195,211,96,81,218,117,
        88,145,144,11,190,82,221,250,206,22,191,62,236,226,44,228,75,205,207,61,45,230,158,5,
        55,159,250,67,249,240,101,7,54,145,237,51,84,221,18,126,11,134,175,197,155,158,166,175,
        178,109,183,100,175,176,53,177,153,191,120,197,191,250,58,124,41,152,78,245,12,192,69,1,
        86,103,69,141,96,207,226,43,50,189,252,245,48,151,16,158,19,117,53,184,136,123,183,119,
        217,235,229,70,88,165,205,110,175,184,249,133,50,191,97,23,173,65,124,109,140,58,183,28,
        250,234,203,202,222,248,102,143,238,248,89,246,7,134,243,64,69,239,134,97,23,72,160,238,
        128,10,135,152,227,225,58,124,12,230,251,193,187,164,151,106,47,91,79,165,124,107,199,95,
        159,14,94,207,176,129,85,218,82,153,30,93,19,182,85,197,203,181,109,76,179,41,226,86,
        220,99,242,133,154,54,19,142,125,174,199,76,42,39,241,151,246,253,129,227,7,142,30,168,
        120,80,255,170,155,169,78,19,226,67,255,238,157,242,198,125,229,95,197,179,154,52,93,39,
        155,65,159,185,248,234,186,191,50,133,177,201,242,35,176,50,202,105,221,241,204,68,202,208,
        142,202,38,42,253,95,28,133,94,172,112,203,120,137,207,196,63,33,87,224,162,107,193,116,
        94,240,140,214,230,121,122,226,252,255,3,124,57,186,26,10,110,0,0
    };

}
