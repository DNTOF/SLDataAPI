// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Text;

namespace SLDataAPI.Services;

/// <summary>
/// 启动横幅排版（纯逻辑）：按显示宽度（CJK 全角占 2 列）画 '=' 矩形框，长值在框内换行、不截断。
/// </summary>
public static class StartupBanner
{
    public const int TotalWidth = 70;
    public const int LabelWidth = 10;
    public const int InnerWidth = TotalWidth - 4;
    public const int ValueWidth = InnerWidth - LabelWidth;

    internal static readonly string Border = new string('=', TotalWidth);
    private static readonly string LabelIndent = new string(' ', LabelWidth);

    private static int CharWidth(int cp)
    {
        if (cp < 0x20 || (cp >= 0x7F && cp < 0xA0) || (cp >= 0x0300 && cp <= 0x036F) ||
            cp == 0x200B || cp == 0x200D || cp == 0xFE0F)
            return 0;

        return (cp >= 0x1100 && cp <= 0x115F) || (cp >= 0x2E80 && cp <= 0x303E) ||
               (cp >= 0x3041 && cp <= 0x33FF) || (cp >= 0x3400 && cp <= 0x4DBF) ||
               (cp >= 0x4E00 && cp <= 0x9FFF) || (cp >= 0xA000 && cp <= 0xA4CF) ||
               (cp >= 0xAC00 && cp <= 0xD7A3) || (cp >= 0xF900 && cp <= 0xFAFF) ||
               (cp >= 0xFE30 && cp <= 0xFE6F) || (cp >= 0xFF00 && cp <= 0xFF60) ||
               (cp >= 0xFFE0 && cp <= 0xFFE6) || (cp >= 0x1F300 && cp <= 0x1F64F) ||
               (cp >= 0x1F900 && cp <= 0x1F9FF) || (cp >= 0x20000 && cp <= 0x3FFFD)
            ? 2
            : 1;
    }

    private static int CharStepWidth(string s, int i, out int step)
    {
        int cp = s[i];
        if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
        {
            cp = char.ConvertToUtf32(s[i], s[i + 1]);
            step = 2;
        }
        else
        {
            step = 1;
        }
        return CharWidth(cp);
    }

    public static int DisplayWidth(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        int w = 0;
        for (int i = 0, step; i < s!.Length; i += step)
            w += CharStepWidth(s, i, out step);
        return w;
    }

    public static List<string> Wrap(string? text, int width)
    {
        var lines = new List<string>();
        if (width < 4) width = 4;
        string rest = (text ?? "").Replace("\r", "").Replace("\n", " ").Trim();
        if (rest.Length == 0)
        {
            lines.Add("");
            return lines;
        }

        while (rest.Length > 0)
        {
            int cut = 0, w = 0, lastBreak = -1, lastBreakW = 0;
            while (cut < rest.Length)
            {
                int cw = CharStepWidth(rest, cut, out int step);
                if (w + cw > width)
                {
                    if (cut == 0) cut = step;
                    break;
                }
                w += cw;
                cut += step;
                char c = rest[cut - 1];
                if (c == ' ' || c == ',' || c == '，' || c == ';' || c == '；' || c == '\\' || c == '/')
                {
                    lastBreak = cut;
                    lastBreakW = w;
                }
            }

            if (cut == rest.Length)
            {
                lines.Add(rest);
                break;
            }

            int take = lastBreak > 0 && lastBreakW * 2 >= width ? lastBreak : cut;
            lines.Add(rest.Substring(0, take).TrimEnd());
            rest = rest.Substring(take).TrimStart();
        }

        return lines;
    }

    public static string PadRight(string text, int width)
    {
        int w = DisplayWidth(text);
        return w >= width ? text : text + new string(' ', width - w);
    }

    internal static void AddFramed(List<string> dst, string text, string? label = null)
    {
        if (label != null && label.Length > 0 && string.IsNullOrWhiteSpace(text))
            return;

        List<string> wrapped = Wrap(text, label == null ? InnerWidth : ValueWidth);
        for (int i = 0; i < wrapped.Count; i++)
        {
            string prefix = label == null ? "" : (i == 0 ? PadRight(label, LabelWidth) : LabelIndent);
            dst.Add("= " + PadRight(prefix + wrapped[i], InnerWidth) + " =");
        }
    }
}

/// <summary>启动横幅所需的全部事实。</summary>
public sealed class BannerFacts
{
    public string VersionText = "", Language = "zh-CN", ControlTransport = "http", TlsMode = "off", TlsFingerprint = "";
    public string ApiKeyPath = "", ConfigDir = "", VoiceRecordDir = "", ReplayDir = "";
    public string ControlLogPath = "", TerminalAuditPath = "", DangerAuditPath = "";
    public string TerminalShell = "", TerminalEncoding = "";
    public bool DeveloperMode, ControlEnabled, HttpBound, DataPlaneOk = true, TlsHasCertificate;
    public bool VoiceEnabled, RecordEnabled, ReplayEnabled, WebdavEnabled;
    public bool DangerEnabled, DangerFiles, DangerTerminal, DangerRecordings, DangerPlugins, DangerReplays;
    public bool AdaptedActionsEnabled, FileRootWsEnabled, FileRootConfigured;
    public int HttpPort, VoicePort, RecordMaxRounds, ReplayMaxRounds, ApiKeyCount;
    public int TerminalMaxSessions, TerminalExecTimeoutSeconds, TerminalIdleTimeoutSeconds;
    public int TerminalMaxSessionSeconds, TerminalMaxOutputBytes, LogSummaryIntervalMinutes, LogThrottleSeconds;
    public long ReplayMaxFrameBytes, DangerMaxWholeFileBytes, DangerMaxChunkBytes;
    public long DangerMaxBodyBytes, DangerPluginMaxBytes, DangerRecordingChunkBytes;
}

/// <summary>启动横幅文案与渲染（zh-CN / en 由 <see cref="Localization"/> 决定）。</summary>
public static class StartupBannerContent
{
    private static string T(string zh, string en) => Localization.T(zh, en);
    private static string F(string zh, string en, params object[] args) => Localization.F(zh, en, args);
    private static string OnOff(bool on) => on ? T("开", "on") : T("关", "off");
    private static void Row(List<string> lines, string label, string value) => StartupBanner.AddFramed(lines, value, label);

    public static string FormatVersionText(string? pluginVersion, string? labApiVersion, string? gameVersion) =>
        StartupBannerVersion.Format(pluginVersion, labApiVersion, gameVersion, T(StartupBannerVersion.Unknown, "unknown"));

    public static string FormatVersionText(string? pluginVersion, GameVersionSnapshot? snapshot) =>
        FormatVersionText(pluginVersion, snapshot?.LabApiVersion, snapshot?.VersionString);

    public static List<string> Render(BannerFacts f)
    {
        var lines = new List<string>(f.DeveloperMode ? 24 : 7) { StartupBanner.Border };
        StartupBanner.AddFramed(lines, "SLDataAPI " + f.VersionText + (f.DeveloperMode ? "  [developer_mode]" : ""));

        string tls = TlsText(f, prefixed: !f.DeveloperMode);
        if (!f.DeveloperMode)
        {
            string head = !f.HttpBound
                ? T("HTTP 未绑定", "HTTP not bound") + ", " + tls + ", "
                : !f.ControlEnabled
                    ? T("控制关闭", "control off") + ", " + tls + ", "
                    : $"{f.HttpPort}/{f.ControlTransport.ToLowerInvariant()}, {tls}, ";
            head += F("API Key {0}把", "API Key {0}", f.ApiKeyCount);
            if (f.HttpBound && !f.DataPlaneOk)
                head += T("; 数据口已关闭", "; data port disabled");
            StartupBanner.AddFramed(lines, head);

            var mid = new StringBuilder()
                .Append(f.VoiceEnabled ? F("语音 {0}", "Voice {0}", f.VoicePort) : T("语音 关", "Voice off"))
                .Append(", ").Append(f.RecordEnabled ? F("录音 开/{0}局", "Record on/{0}", f.RecordMaxRounds) : T("录音 关", "Record off"))
                .Append(", ").Append(f.ReplayEnabled ? F("回放 开/{0}局", "Replay on/{0}", f.ReplayMaxRounds) : T("回放 关", "Replay off"));
            if (f.WebdavEnabled) mid.Append(", webdav ").Append(OnOff(true));
            mid.Append(", ").Append(f.Language);
            StartupBanner.AddFramed(lines, mid.ToString());

            if (!f.DangerEnabled)
            {
                StartupBanner.AddFramed(lines, T("危险区 关", "Danger off"));
            }
            else
            {
                var subs = new StringBuilder();
                AppendTag(subs, f.DangerFiles, "files", "/");
                AppendTag(subs, f.DangerTerminal, "terminal", "/");
                AppendTag(subs, f.DangerRecordings, "recordings", "/");
                AppendTag(subs, f.DangerPlugins, "plugins", "/");
                AppendTag(subs, f.DangerReplays, "replays", "/");
                StartupBanner.AddFramed(lines, F("危险区 开 (root+TLS) {0}", "Danger on (root+TLS) {0}",
                    subs.Length == 0 ? T("子开关均关", "all sub-switches off") : subs.ToString()));
            }

            string features = FeaturesText(f, detailed: false);
            if (features.Length > 0)
                StartupBanner.AddFramed(lines, F("扩展功能: {0}", "Features: {0}", features));
        }
        else
        {
            lines.Add(StartupBanner.Border);
            string ctrl = !f.ControlEnabled
                ? T("控制接口关闭", "control API off")
                : F("{0} 模式, API Key 鉴权", "{0} transport, API-key auth", f.ControlTransport.ToLowerInvariant());
            Row(lines, "HTTP/WS", !f.HttpBound
                ? T("HTTP 未绑定", "HTTP not bound")
                : F("端口 {0}, {1}", "port {0}, {1}", f.HttpPort, ctrl) +
                  (f.DataPlaneOk ? "" : T("; 数据口已关闭(verify_token 不合规)", "; data port disabled (weak verify_token)")));
            Row(lines, "TLS", tls);
            if (f.TlsHasCertificate && f.TlsFingerprint.Length > 0)
                Row(lines, "SHA-256", f.TlsFingerprint);
            Row(lines, T("语音", "Voice"), f.VoiceEnabled ? F("启用 (端口 {0})", "on (port {0})", f.VoicePort) : OnOff(false));
            Row(lines, T("录音", "Record"), f.RecordEnabled
                ? F("开, 保留 {0} 局, 按玩家分轨", "on, keep {0} rounds, per-player tracks", f.RecordMaxRounds)
                : OnOff(false));
            Row(lines, T("回放", "Replay"), f.ReplayEnabled
                ? F("开, 保留 {0} 局", "on, keep {0} rounds", f.ReplayMaxRounds)
                : OnOff(false));
            if (f.DangerEnabled)
            {
                Row(lines, T("危险区", "Danger"), T("开 (仅 root Key + 原生 TLS)", "on (root key + native TLS only)"));
                Row(lines, "", $"files {OnOff(f.DangerFiles)}, terminal {OnOff(f.DangerTerminal)}, recordings {OnOff(f.DangerRecordings)}, plugins {OnOff(f.DangerPlugins)}, replays {OnOff(f.DangerReplays)}");
            }
            else
            {
                Row(lines, T("危险区", "Danger"), OnOff(false));
            }
            string features = FeaturesText(f, detailed: true);
            Row(lines, T("扩展", "Features"), features.Length == 0 ? T("无", "none") : features);
            Row(lines, T("其它", "Other"), F("webdav {0}, 语言 {1}", "webdav {0}, language {1}", OnOff(f.WebdavEnabled), f.Language));
            Row(lines, "API Key", F("{0} 把, {1}", "{0} keys, {1}", f.ApiKeyCount, f.ApiKeyPath));
            Row(lines, T("配置目录", "Config"), f.ConfigDir);
            Row(lines, T("录音目录", "Rec dir"), f.VoiceRecordDir);
            Row(lines, T("回放目录", "Replay dir"), f.ReplayDir);
            Row(lines, T("控制审计", "Ctrl audit"), f.ControlLogPath);
            Row(lines, T("危险审计", "Danger audit"), f.DangerAuditPath);
            Row(lines, T("终端审计", "Term audit"), f.TerminalAuditPath);
            Row(lines, T("终端", "Terminal"), F(
                "shell {0}, 编码 {1}, 并发 {2}, exec 超时 {3}s, 空闲 {4}s, 最长 {5}s, 输出上限 {6}B",
                "shell {0}, encoding {1}, sessions {2}, exec timeout {3}s, idle {4}s, max {5}s, output cap {6}B",
                string.IsNullOrEmpty(f.TerminalShell) ? "auto" : f.TerminalShell, f.TerminalEncoding,
                f.TerminalMaxSessions, f.TerminalExecTimeoutSeconds, f.TerminalIdleTimeoutSeconds,
                f.TerminalMaxSessionSeconds, f.TerminalMaxOutputBytes));
            Row(lines, T("限额", "Limits"), F(
                "整文件 {0}B, 分块 {1}B, 请求体 {2}B, 插件 {3}B, 录音分块 {4}B, 回放帧 {5}B",
                "whole file {0}B, chunk {1}B, body {2}B, plugin {3}B, rec chunk {4}B, replay frame {5}B",
                f.DangerMaxWholeFileBytes, f.DangerMaxChunkBytes, f.DangerMaxBodyBytes,
                f.DangerPluginMaxBytes, f.DangerRecordingChunkBytes, f.ReplayMaxFrameBytes));
            Row(lines, T("日志", "Logging"), F(
                "聚合摘要 {0} 分钟, 告警限频 {1}s",
                "summary every {0} min, warning throttle {1}s",
                f.LogSummaryIntervalMinutes, f.LogThrottleSeconds));
        }

        lines.Add(StartupBanner.Border);
        return lines;
    }

    private static string TlsText(BannerFacts f, bool prefixed)
    {
        string s = prefixed ? "TLS " + f.TlsMode : f.TlsMode;
        if (f.TlsMode == "off") return s;
        return s + (f.TlsHasCertificate
            ? T(" (自签证书)", " (self-signed certificate)")
            : T(" (证书不可用)", " (certificate unavailable)"));
    }

    private static string FeaturesText(BannerFacts f, bool detailed)
    {
        var sb = new StringBuilder();
        AppendTag(sb, f.AdaptedActionsEnabled, "adapted_actions", ", ");
        if (f.FileRootWsEnabled)
        {
            AppendTag(sb, true, f.FileRootConfigured
                ? "file_root_ws"
                : detailed
                    ? T("file_root_ws(file_root 为空)", "file_root_ws (file_root empty)")
                    : T("file_root_ws(空)", "file_root_ws(empty)"), ", ");
        }
        AppendTag(sb, f.ReplayEnabled, "round_replay", ", ");
        return sb.ToString();
    }

    private static void AppendTag(StringBuilder sb, bool on, string tag, string sep)
    {
        if (!on) return;
        if (sb.Length > 0) sb.Append(sep);
        sb.Append(tag);
    }
}

/// <summary>启动横幅版本行文案（纯逻辑）：插件版本 + 运行时探测的 LabAPI / SCP:SL 版本。</summary>
public static class StartupBannerVersion
{
    public const string PluginLabel = "2.6.5-preview";
    public const string Unknown = "未知";

    public static string Normalize(string? version, string? unknownText = null)
    {
        string fallback = string.IsNullOrEmpty(unknownText) ? Unknown : unknownText!;
        if (string.IsNullOrWhiteSpace(version)) return fallback;
        var sb = new StringBuilder(version!.Length);
        foreach (char c in version)
            if (!char.IsControl(c)) sb.Append(c);
        string t = GameVersionInfo.NormalizeVersionText(sb.ToString());
        return t.Length == 0 ? fallback : t;
    }

    public static string Format(string? labApiVersion, string? gameVersion) =>
        Format(PluginLabel, labApiVersion, gameVersion, Unknown);

    public static string Format(string? pluginVersion, string? labApiVersion, string? gameVersion, string? unknownText = null)
    {
        string fb = string.IsNullOrEmpty(unknownText) ? Unknown : unknownText!;
        return $"{Normalize(pluginVersion, fb)} (LabAPI {Normalize(labApiVersion, fb)} / SCPSL {Normalize(gameVersion, fb)})";
    }
}
