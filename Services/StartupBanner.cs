// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Text;

namespace SLDataAPI.Services;

/// <summary>启动横幅里的一行事实：标签 + 值；<see cref="DeveloperOnly"/> 行仅在 developer_mode 下显示；<see cref="FullWidth"/> 行按内宽换行（无标签列）。</summary>
public readonly struct BannerRow
{
    public string Label { get; }
    public string Value { get; }
    public bool DeveloperOnly { get; }
    public bool FullWidth { get; }

    public BannerRow(string label, string value, bool developerOnly = false, bool fullWidth = false)
    {
        Label = label;
        Value = value;
        DeveloperOnly = developerOnly;
        FullWidth = fullWidth;
    }

    public static BannerRow Packed(string value) => new BannerRow("", value, developerOnly: false, fullWidth: true);
}

/// <summary>
/// 启动横幅排版（纯逻辑，无 Unity / LabAPI 依赖）：用 '=' 画矩形框，按"显示宽度"补齐
/// （CJK 全角字符占 2 列），长值在框内按值列缩进自动换行，绝不截断、不加省略号。
/// 每个返回元素是一整行，调用方应逐行输出（每行一次日志调用）以保持对齐。
/// </summary>
public static class StartupBanner
{
    /// <summary>整行总宽度（显示列）。加上 LabAPI 日志前缀（约 50 列）后约 120 列，避免在 LocalAdmin 里折行。</summary>
    public const int TotalWidth = 70;

    /// <summary>标签列宽度（显示列，含右侧空格）。</summary>
    public const int LabelWidth = 10;

    private const int Margin = 2; // "= " 与 " =" 各占 2 列

    public static int InnerWidth => TotalWidth - Margin * 2;

    public static int ValueWidth => InnerWidth - LabelWidth;

    /// <summary>字符显示宽度：东亚全角 / 宽字符 2 列，其它 1 列（零宽组合符 0 列）。</summary>
    public static int CharWidth(int codePoint)
    {
        if (codePoint == 0) return 0;
        if (codePoint < 0x20 || (codePoint >= 0x7F && codePoint < 0xA0)) return 0;
        if (codePoint >= 0x0300 && codePoint <= 0x036F) return 0; // 组合附加符
        if (codePoint == 0x200B || codePoint == 0x200D || codePoint == 0xFE0F) return 0;

        if ((codePoint >= 0x1100 && codePoint <= 0x115F) ||     // Hangul Jamo
            (codePoint >= 0x2E80 && codePoint <= 0x303E) ||     // CJK 部首 / 康熙 / CJK 符号与标点
            (codePoint >= 0x3041 && codePoint <= 0x33FF) ||     // 假名 / 注音 / 兼容
            (codePoint >= 0x3400 && codePoint <= 0x4DBF) ||     // CJK 扩展 A
            (codePoint >= 0x4E00 && codePoint <= 0x9FFF) ||     // CJK 统一表意文字
            (codePoint >= 0xA000 && codePoint <= 0xA4CF) ||     // 彝文
            (codePoint >= 0xAC00 && codePoint <= 0xD7A3) ||     // Hangul 音节
            (codePoint >= 0xF900 && codePoint <= 0xFAFF) ||     // CJK 兼容表意
            (codePoint >= 0xFE30 && codePoint <= 0xFE6F) ||     // CJK 兼容形式 / 小写变体
            (codePoint >= 0xFF00 && codePoint <= 0xFF60) ||     // 全角 ASCII 变体
            (codePoint >= 0xFFE0 && codePoint <= 0xFFE6) ||     // 全角符号
            (codePoint >= 0x1F300 && codePoint <= 0x1F64F) ||   // emoji
            (codePoint >= 0x1F900 && codePoint <= 0x1F9FF) ||
            (codePoint >= 0x20000 && codePoint <= 0x3FFFD))     // CJK 扩展 B+
        {
            return 2;
        }

        return 1;
    }

    public static int DisplayWidth(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        int w = 0;
        for (int i = 0; i < s!.Length; i++)
        {
            int cp = s[i];
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                cp = char.ConvertToUtf32(s[i], s[i + 1]);
                i++;
            }
            w += CharWidth(cp);
        }
        return w;
    }

    /// <summary>
    /// 把 <paramref name="text"/> 按显示宽度 <paramref name="width"/> 拆成多行：优先在空格 / 逗号后断开，
    /// 没有断点（长路径、指纹）时硬切；内容原样保留，不截断。
    /// </summary>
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
            if (DisplayWidth(rest) <= width)
            {
                lines.Add(rest);
                break;
            }

            // 找到不超过 width 的最长前缀
            int cut = 0;
            int w = 0;
            int lastBreak = -1;
            while (cut < rest.Length)
            {
                int cp = rest[cut];
                int step = 1;
                if (char.IsHighSurrogate(rest[cut]) && cut + 1 < rest.Length && char.IsLowSurrogate(rest[cut + 1]))
                {
                    cp = char.ConvertToUtf32(rest[cut], rest[cut + 1]);
                    step = 2;
                }

                int cw = CharWidth(cp);
                if (w + cw > width)
                    break;
                w += cw;
                cut += step;

                char c = rest[cut - 1];
                if (c == ' ' || c == ',' || c == '，' || c == ';' || c == '；' || c == '\\' || c == '/')
                    lastBreak = cut;
            }

            if (cut == 0)
                cut = 1; // 极端：单个字符比整行还宽，也至少前进一个字符

            int take = cut;
            // 有合适断点且断点不会让本行过短（至少过半）就在断点处断开
            if (cut < rest.Length && lastBreak > 0 && DisplayWidth(rest.Substring(0, lastBreak)) * 2 >= width)
                take = lastBreak;

            lines.Add(rest.Substring(0, take).TrimEnd());
            rest = rest.Substring(take).TrimStart();
        }

        return lines;
    }

    /// <summary>右侧补空格到指定显示宽度。</summary>
    public static string PadRight(string text, int width)
    {
        int w = DisplayWidth(text);
        return w >= width ? text : text + new string(' ', width - w);
    }

    private static string FrameLine(string content)
    {
        return "= " + PadRight(content, InnerWidth) + " =";
    }

    /// <summary>渲染整个框：上边框、标题、分隔线、各事实行（长值换行缩进）、下边框。</summary>
    public static List<string> Render(string title, IEnumerable<BannerRow> rows, bool developerMode)
    {
        string border = new string('=', TotalWidth);
        var result = new List<string> { border };

        foreach (string tl in Wrap(title, InnerWidth))
            result.Add(FrameLine(tl));

        // 开发者模式保留标题下的分隔线；默认模式学 cjjs，只保留上下边框，少占一行
        if (developerMode)
            result.Add(border);

        foreach (BannerRow row in rows)
        {
            if (row.DeveloperOnly && !developerMode)
                continue;
            if (string.IsNullOrWhiteSpace(row.Value) && !string.IsNullOrEmpty(row.Label))
                continue;

            if (row.FullWidth)
            {
                foreach (string line in Wrap(row.Value, InnerWidth))
                    result.Add(FrameLine(line));
                continue;
            }

            List<string> valueLines = Wrap(row.Value, ValueWidth);
            string label = row.Label ?? "";
            for (int i = 0; i < valueLines.Count; i++)
            {
                string left = i == 0 ? PadRight(label, LabelWidth) : new string(' ', LabelWidth);
                result.Add(FrameLine(left + valueLines[i]));
            }
        }

        result.Add(border);
        return result;
    }
}
/// <summary>启动横幅所需的全部事实（由 Plugin.Enable 填充；布局与文案在 <see cref="StartupBannerContent"/>）。</summary>
public sealed class BannerFacts
{
    public string VersionText { get; set; } = "";
    public bool DeveloperMode { get; set; }
    public string Language { get; set; } = "zh-CN";

    public bool ControlEnabled { get; set; }
    public string ControlTransport { get; set; } = "http";
    public int HttpPort { get; set; }
    public bool HttpBound { get; set; }
    public bool DataPlaneOk { get; set; } = true;

    public string TlsMode { get; set; } = "off";
    public bool TlsHasCertificate { get; set; }
    public string TlsFingerprint { get; set; } = "";

    public bool VoiceEnabled { get; set; }
    public int VoicePort { get; set; }

    public bool RecordEnabled { get; set; }
    public int RecordMaxRounds { get; set; }

    public bool ReplayEnabled { get; set; }
    public int ReplayMaxRounds { get; set; }
    public long ReplayMaxFrameBytes { get; set; }

    public bool DangerEnabled { get; set; }
    public bool DangerFiles { get; set; }
    public bool DangerTerminal { get; set; }
    public bool DangerRecordings { get; set; }
    public bool DangerPlugins { get; set; }
    public bool DangerReplays { get; set; }

    public bool AdaptedActionsEnabled { get; set; }
    public bool FileRootWsEnabled { get; set; }
    public bool FileRootConfigured { get; set; }

    public bool WebdavEnabled { get; set; }

    public int ApiKeyCount { get; set; }
    public string ApiKeyPath { get; set; } = "";

    // —— 仅 developer_mode 显示 ——
    public string ConfigDir { get; set; } = "";
    public string VoiceRecordDir { get; set; } = "";
    public string ReplayDir { get; set; } = "";
    public string ControlLogPath { get; set; } = "";
    public string TerminalAuditPath { get; set; } = "";
    public string DangerAuditPath { get; set; } = "";
    public string TerminalShell { get; set; } = "";
    public string TerminalEncoding { get; set; } = "";
    public int TerminalMaxSessions { get; set; }
    public int TerminalExecTimeoutSeconds { get; set; }
    public int TerminalIdleTimeoutSeconds { get; set; }
    public int TerminalMaxSessionSeconds { get; set; }
    public int TerminalMaxOutputBytes { get; set; }
    public long DangerMaxWholeFileBytes { get; set; }
    public long DangerMaxChunkBytes { get; set; }
    public long DangerMaxBodyBytes { get; set; }
    public long DangerPluginMaxBytes { get; set; }
    public long DangerRecordingChunkBytes { get; set; }
    public int LogSummaryIntervalMinutes { get; set; }
    public int LogThrottleSeconds { get; set; }
}

/// <summary>启动横幅的文案与取舍（zh-CN / en 由 <see cref="Localization"/> 决定）。</summary>
public static class StartupBannerContent
{
    private static string OnOff(bool on) => on ? Localization.T("开", "on") : Localization.T("关", "off");

    /// <summary>
    /// 动态拼装启动横幅版本文案（纯逻辑，不写死 LabAPI / SCPSL 版本号）：
    /// 形如 <c>2.6.5-preview (LabAPI 1.2.0 / SCPSL 15.0.0)</c>；
    /// 任一项探测失败（null / 空白）时显示「未知」（英文 <c>unknown</c>）。
    /// </summary>
    public static string FormatVersionText(string? pluginVersion, string? labApiVersion, string? gameVersion) =>
        StartupBannerVersion.Format(
            pluginVersion,
            labApiVersion,
            gameVersion,
            Localization.T(StartupBannerVersion.Unknown, "unknown"));

    /// <summary>基于运行时版本快照 <see cref="GameVersionSnapshot"/> 拼装启动横幅版本文案。</summary>
    public static string FormatVersionText(string? pluginVersion, GameVersionSnapshot? snapshot) =>
        FormatVersionText(pluginVersion, snapshot?.LabApiVersion, snapshot?.VersionString);

    public static string Title(BannerFacts f) =>
        "SLDataAPI " + f.VersionText + (f.DeveloperMode ? "  [developer_mode]" : "");

    public static List<BannerRow> Rows(BannerFacts f) =>
        f.DeveloperMode ? DetailedRows(f) : CompactRows(f);

    /// <summary>默认模式：把相关事实压缩到尽量少的整宽行（端口/TLS、语音/录音/回放、危险区、扩展功能）。</summary>
    public static List<BannerRow> CompactRows(BannerFacts f)
    {
        var rows = new List<BannerRow>();

        string tls = CompactTls(f);
        string keys = Localization.F("API Key {0}把", "API Key {0}", f.ApiKeyCount);
        string head;
        if (!f.HttpBound)
        {
            head = Localization.T("HTTP 未绑定", "HTTP not bound") + ", " + tls + ", " + keys;
        }
        else if (!f.ControlEnabled)
        {
            head = Localization.F("{0}, {1}, {2}", "{0}, {1}, {2}",
                Localization.T("控制关闭", "control off"), tls, keys);
        }
        else
        {
            head = Localization.F("{0}/{1}, {2}, {3}", "{0}/{1}, {2}, {3}",
                f.HttpPort, f.ControlTransport.ToLowerInvariant(), tls, keys);
        }
        if (f.HttpBound && !f.DataPlaneOk)
            head += Localization.T("; 数据口已关闭", "; data port disabled");
        rows.Add(BannerRow.Packed(head));

        string voice = f.VoiceEnabled
            ? Localization.F("语音 {0}", "Voice {0}", f.VoicePort)
            : Localization.T("语音 关", "Voice off");
        string rec = f.RecordEnabled
            ? Localization.F("录音 开/{0}局", "Record on/{0}", f.RecordMaxRounds)
            : Localization.T("录音 关", "Record off");
        string replay = f.ReplayEnabled
            ? Localization.F("回放 开/{0}局", "Replay on/{0}", f.ReplayMaxRounds)
            : Localization.T("回放 关", "Replay off");
        var mid = new List<string> { voice, rec, replay };
        if (f.WebdavEnabled) mid.Add("webdav " + OnOff(true));
        mid.Add(f.Language);
        rows.Add(BannerRow.Packed(string.Join(", ", mid)));

        rows.Add(BannerRow.Packed(CompactDanger(f)));

        string? features = CompactFeatures(f);
        if (features != null)
            rows.Add(BannerRow.Packed(features));

        return rows;
    }

    private static string CompactTls(BannerFacts f)
    {
        if (f.TlsMode == "off")
            return "TLS off";
        return "TLS " + f.TlsMode + (f.TlsHasCertificate
            ? Localization.T(" (自签证书)", " (self-signed certificate)")
            : Localization.T(" (证书不可用)", " (certificate unavailable)"));
    }

    private static string CompactDanger(BannerFacts f)
    {
        if (!f.DangerEnabled)
            return Localization.T("危险区 关", "Danger off");

        var on = new List<string>();
        if (f.DangerFiles) on.Add("files");
        if (f.DangerTerminal) on.Add("terminal");
        if (f.DangerRecordings) on.Add("recordings");
        if (f.DangerPlugins) on.Add("plugins");
        if (f.DangerReplays) on.Add("replays");
        string subs = on.Count == 0
            ? Localization.T("子开关均关", "all sub-switches off")
            : string.Join("/", on);
        return Localization.F("危险区 开 (root+TLS) {0}", "Danger on (root+TLS) {0}", subs);
    }

    /// <summary>无扩展功能开启时返回 null（默认模式不占一行）。</summary>
    private static string? CompactFeatures(BannerFacts f)
    {
        List<string> items = EnabledFeatureNames(f, detailed: false);
        if (items.Count == 0)
            return null;
        return Localization.F("扩展功能: {0}", "Features: {0}", string.Join(", ", items));
    }

    /// <summary>已开启的扩展功能名；file_root_ws 开启但 file_root 为空时附带中性提示。</summary>
    private static List<string> EnabledFeatureNames(BannerFacts f, bool detailed)
    {
        var items = new List<string>();
        if (f.AdaptedActionsEnabled) items.Add("adapted_actions");
        if (f.FileRootWsEnabled)
        {
            if (f.FileRootConfigured)
                items.Add("file_root_ws");
            else if (detailed)
                items.Add(Localization.T("file_root_ws(file_root 为空)", "file_root_ws (file_root empty)"));
            else
                items.Add(Localization.T("file_root_ws(空)", "file_root_ws(empty)"));
        }
        if (f.ReplayEnabled) items.Add("round_replay");
        return items;
    }

    public static List<BannerRow> DetailedRows(BannerFacts f)
    {
        var rows = new List<BannerRow>();

        // 控制 / HTTP
        string control;
        if (!f.ControlEnabled)
            control = Localization.T("控制接口关闭", "control API off");
        else
            control = Localization.F("{0} 模式, API Key 鉴权", "{0} transport, API-key auth", f.ControlTransport.ToLowerInvariant());

        string http;
        if (!f.HttpBound)
            http = Localization.T("HTTP 未绑定", "HTTP not bound");
        else
            http = Localization.F("端口 {0}, {1}", "port {0}, {1}", f.HttpPort, control) +
                   (f.DataPlaneOk ? "" : Localization.T("; 数据口已关闭(verify_token 不合规)", "; data port disabled (weak verify_token)"));
        rows.Add(new BannerRow("HTTP/WS", http));

        // TLS：默认只给模式 + 证书类型；完整指纹仅开发者模式
        string tls = f.TlsMode;
        if (f.TlsMode != "off")
            tls += f.TlsHasCertificate
                ? Localization.T(" (自签证书)", " (self-signed certificate)")
                : Localization.T(" (证书不可用)", " (certificate unavailable)");
        rows.Add(new BannerRow("TLS", tls));
        if (f.TlsHasCertificate && !string.IsNullOrEmpty(f.TlsFingerprint))
            rows.Add(new BannerRow("SHA-256", f.TlsFingerprint, developerOnly: true));

        rows.Add(new BannerRow(Localization.T("语音", "Voice"),
            f.VoiceEnabled ? Localization.F("启用 (端口 {0})", "on (port {0})", f.VoicePort) : OnOff(false)));

        rows.Add(new BannerRow(Localization.T("录音", "Record"),
            f.RecordEnabled
                ? Localization.F("开, 保留 {0} 局, 按玩家分轨", "on, keep {0} rounds, per-player tracks", f.RecordMaxRounds)
                : OnOff(false)));

        rows.Add(new BannerRow(Localization.T("回放", "Replay"),
            f.ReplayEnabled
                ? Localization.F("开, 保留 {0} 局", "on, keep {0} rounds", f.ReplayMaxRounds)
                : OnOff(false)));

        // 危险区：总开关 + 子开关紧凑列出
        if (f.DangerEnabled)
        {
            string subs = string.Join(", ", new[]
            {
                "files " + OnOff(f.DangerFiles),
                "terminal " + OnOff(f.DangerTerminal),
                "recordings " + OnOff(f.DangerRecordings),
                "plugins " + OnOff(f.DangerPlugins),
                "replays " + OnOff(f.DangerReplays),
            });
            rows.Add(new BannerRow(Localization.T("危险区", "Danger"),
                Localization.T("开 (仅 root Key + 原生 TLS)", "on (root key + native TLS only)")));
            rows.Add(new BannerRow("", subs));
        }
        else
        {
            rows.Add(new BannerRow(Localization.T("危险区", "Danger"), OnOff(false)));
        }

        // 扩展功能一行
        List<string> features = EnabledFeatureNames(f, detailed: true);
        rows.Add(new BannerRow(Localization.T("扩展", "Features"),
            features.Count == 0 ? Localization.T("无", "none") : string.Join(", ", features)));

        rows.Add(new BannerRow(Localization.T("其它", "Other"),
            Localization.F("webdav {0}, 语言 {1}", "webdav {0}, language {1}", OnOff(f.WebdavEnabled), f.Language)));

        rows.Add(new BannerRow("API Key",
            Localization.F("{0} 把, {1}", "{0} keys, {1}", f.ApiKeyCount, f.ApiKeyPath)));

        // —— 开发者模式：完整细节 ——
        rows.Add(new BannerRow(Localization.T("配置目录", "Config"), f.ConfigDir, developerOnly: true));
        rows.Add(new BannerRow(Localization.T("录音目录", "Rec dir"), f.VoiceRecordDir, developerOnly: true));
        rows.Add(new BannerRow(Localization.T("回放目录", "Replay dir"), f.ReplayDir, developerOnly: true));
        rows.Add(new BannerRow(Localization.T("控制审计", "Ctrl audit"), f.ControlLogPath, developerOnly: true));
        rows.Add(new BannerRow(Localization.T("危险审计", "Danger audit"), f.DangerAuditPath, developerOnly: true));
        rows.Add(new BannerRow(Localization.T("终端审计", "Term audit"), f.TerminalAuditPath, developerOnly: true));
        rows.Add(new BannerRow(Localization.T("终端", "Terminal"),
            Localization.F(
                "shell {0}, 编码 {1}, 并发 {2}, exec 超时 {3}s, 空闲 {4}s, 最长 {5}s, 输出上限 {6}B",
                "shell {0}, encoding {1}, sessions {2}, exec timeout {3}s, idle {4}s, max {5}s, output cap {6}B",
                string.IsNullOrEmpty(f.TerminalShell) ? "auto" : f.TerminalShell,
                f.TerminalEncoding,
                f.TerminalMaxSessions,
                f.TerminalExecTimeoutSeconds,
                f.TerminalIdleTimeoutSeconds,
                f.TerminalMaxSessionSeconds,
                f.TerminalMaxOutputBytes),
            developerOnly: true));
        rows.Add(new BannerRow(Localization.T("限额", "Limits"),
            Localization.F(
                "整文件 {0}B, 分块 {1}B, 请求体 {2}B, 插件 {3}B, 录音分块 {4}B, 回放帧 {5}B",
                "whole file {0}B, chunk {1}B, body {2}B, plugin {3}B, rec chunk {4}B, replay frame {5}B",
                f.DangerMaxWholeFileBytes, f.DangerMaxChunkBytes, f.DangerMaxBodyBytes,
                f.DangerPluginMaxBytes, f.DangerRecordingChunkBytes, f.ReplayMaxFrameBytes),
            developerOnly: true));
        rows.Add(new BannerRow(Localization.T("日志", "Logging"),
            Localization.F(
                "聚合摘要 {0} 分钟, 告警限频 {1}s",
                "summary every {0} min, warning throttle {1}s",
                f.LogSummaryIntervalMinutes, f.LogThrottleSeconds),
            developerOnly: true));

        return rows;
    }

    public static List<string> Render(BannerFacts f) =>
        StartupBanner.Render(Title(f), Rows(f), f.DeveloperMode);
}
/// <summary>
/// 启动横幅版本行文案（纯逻辑）：插件版本标签 + 运行时探测到的 LabAPI 版本与 SCP:SL 游戏版本。
/// 任一版本探测失败（空 / 空白）时以“未知”占位，不再在编译期写死框架或游戏版本号。
/// </summary>
public static class StartupBannerVersion
{
    /// <summary>插件自身版本标签（与插件版本一致，非框架 / 游戏版本）。</summary>
    public const string PluginLabel = "2.6.5-preview";

    /// <summary>探测失败时的占位文案。</summary>
    public const string Unknown = "未知";

    /// <summary>规范化探测到的版本字符串：剔除控制字符、去除前导 v / +构建元数据 / 四段末尾 .0；为空时返回未知占位。</summary>
    public static string Normalize(string? version, string? unknownText = null)
    {
        string fallback = string.IsNullOrEmpty(unknownText) ? Unknown : unknownText!;
        if (string.IsNullOrWhiteSpace(version))
            return fallback;
        var sb = new StringBuilder(version!.Length);
        foreach (char c in version)
        {
            if (!char.IsControl(c))
                sb.Append(c);
        }
        string t = GameVersionInfo.NormalizeVersionText(sb.ToString());
        return t.Length == 0 ? fallback : t;
    }

    /// <summary>生成形如 <c>2.6.5-preview (LabAPI 1.2.0 / SCPSL 15.0.0-...)</c> 的横幅版本文案。</summary>
    public static string Format(string? labApiVersion, string? gameVersion) =>
        Format(PluginLabel, labApiVersion, gameVersion, Unknown);

    /// <summary>自定义插件版本标签与未知占位文案的横幅版本格式化（供本地化与单元测试复用）。</summary>
    public static string Format(string? pluginVersion, string? labApiVersion, string? gameVersion, string? unknownText = null)
    {
        string fallback = string.IsNullOrEmpty(unknownText) ? Unknown : unknownText!;
        string plugin = Normalize(pluginVersion, fallback);
        string lab = Normalize(labApiVersion, fallback);
        string game = Normalize(gameVersion, fallback);
        return $"{plugin} (LabAPI {lab} / SCPSL {game})";
    }
}
