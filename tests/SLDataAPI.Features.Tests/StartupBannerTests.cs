// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class StartupBannerTests : IDisposable
{
    private const string Fingerprint =
        "BB:41:AD:C4:83:63:B7:9C:D5:7B:1A:07:D8:95:1C:24:7C:DF:4C:27:0F:CD:24:F4:23:0B:AD:71:04:58:82:C0";

    private const string LongDir =
        @"C:\Users\AllowCache\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\7779\SLDataAPI";

    public StartupBannerTests() => Localization.SetLanguage("zh-CN");

    public void Dispose() => Localization.SetLanguage("zh-CN");

    private static BannerFacts Facts(bool dev) => new BannerFacts
    {
        VersionText = "2.6.4 Profundis (LabAPI)",
        DeveloperMode = dev,
        Language = "zh-CN",
        ControlEnabled = true,
        ControlTransport = "ws",
        HttpPort = 18081,
        HttpBound = true,
        TlsMode = "optional",
        TlsHasCertificate = true,
        TlsFingerprint = Fingerprint,
        VoiceEnabled = true,
        VoicePort = 18082,
        RecordEnabled = true,
        RecordMaxRounds = 10,
        ReplayEnabled = true,
        ReplayMaxRounds = 5,
        ReplayMaxFrameBytes = 33554432,
        DangerEnabled = true,
        DangerFiles = true,
        DangerTerminal = true,
        DangerRecordings = true,
        DangerPlugins = true,
        DangerReplays = true,
        AdaptedActionsEnabled = true,
        FileRootWsEnabled = true,
        FileRootConfigured = false,
        WebdavEnabled = false,
        ConfigDir = LongDir,
        VoiceRecordDir = LongDir + @"\..\..\..\..\..\SLDataAPI\VoiceRecords",
        ReplayDir = LongDir + @"\..\Replays",
        ControlLogPath = LongDir + @"\control_log.json",
        DangerAuditPath = LongDir + @"\danger-audit.log",
        TerminalAuditPath = LongDir + @"\terminal-audit.log",
        ApiKeyCount = 2,
        ApiKeyPath = LongDir + @"\apikey.config",
        TerminalShell = "",
        TerminalEncoding = "auto",
        TerminalMaxSessions = 2,
        TerminalExecTimeoutSeconds = 30,
        TerminalIdleTimeoutSeconds = 300,
        TerminalMaxSessionSeconds = 1800,
        TerminalMaxOutputBytes = 1048576,
        DangerMaxWholeFileBytes = 8388608,
        DangerMaxChunkBytes = 4194304,
        DangerMaxBodyBytes = 16777216,
        DangerPluginMaxBytes = 16777216,
        DangerRecordingChunkBytes = 4194304,
        LogSummaryIntervalMinutes = 5,
        LogThrottleSeconds = 60,
    };

    // ────────────── 显示宽度 ──────────────

    [Theory]
    [InlineData("", 0)]
    [InlineData("abc", 3)]
    [InlineData("中文", 4)]
    [InlineData("端口 18081", 10)]
    [InlineData("（）", 4)]
    [InlineData("ＡＢ", 4)]
    [InlineData("a中b", 4)]
    public void DisplayWidth_CountsCjkAsTwoColumns(string s, int expected)
    {
        Assert.Equal(expected, StartupBanner.DisplayWidth(s));
    }

    [Fact]
    public void PadRight_PadsByDisplayWidth()
    {
        string p = StartupBanner.PadRight("中文", 10);
        Assert.Equal(10, StartupBanner.DisplayWidth(p));
        Assert.Equal("中文      ", p);
    }

    // ────────────── 换行：不截断、不加省略号 ──────────────

    [Fact]
    public void Wrap_ShortText_IsSingleLine()
    {
        Assert.Equal(new[] { "hello" }, StartupBanner.Wrap("hello", 20));
    }

    [Fact]
    public void Wrap_LongFingerprint_IsHardWrapped_WithoutLosingAnyCharacter()
    {
        List<string> lines = StartupBanner.Wrap(Fingerprint, StartupBanner.ValueWidth);
        Assert.True(lines.Count > 1);
        Assert.All(lines, l => Assert.True(StartupBanner.DisplayWidth(l) <= StartupBanner.ValueWidth));
        Assert.Equal(Fingerprint, string.Concat(lines));
        Assert.DoesNotContain(lines, l => l.Contains("…") || l.Contains("..."));
    }

    [Fact]
    public void Wrap_LongPath_PrefersSeparatorBreaks_AndKeepsAllText()
    {
        List<string> lines = StartupBanner.Wrap(LongDir, 30);
        Assert.All(lines, l => Assert.True(StartupBanner.DisplayWidth(l) <= 30, l));
        // 空格处断行会丢掉行尾空格，因此只比较去空白后的内容
        Assert.Equal(LongDir.Replace(" ", ""), string.Concat(lines).Replace(" ", ""));
    }

    [Fact]
    public void Wrap_CjkText_RespectsWidth()
    {
        string text = string.Concat(Enumerable.Repeat("中文长文本", 20));
        List<string> lines = StartupBanner.Wrap(text, 30);
        Assert.All(lines, l => Assert.True(StartupBanner.DisplayWidth(l) <= 30));
        Assert.Equal(text, string.Concat(lines));
    }

    // ────────────── 矩形框 ──────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Render_EveryLine_HasSameDisplayWidth_AndIsFramed(bool dev)
    {
        List<string> lines = StartupBannerContent.Render(Facts(dev));
        Assert.True(lines.Count >= (dev ? 16 : 6), "line count="+lines.Count);
        Assert.All(lines, l => Assert.Equal(StartupBanner.TotalWidth, StartupBanner.DisplayWidth(l)));

        string border = new string('=', StartupBanner.TotalWidth);
        Assert.Equal(border, lines[0]);
        Assert.Equal(border, lines[^1]);
        foreach (string l in lines.Where(x => x != border))
        {
            Assert.StartsWith("= ", l);
            Assert.EndsWith(" =", l);
        }
    }

    [Fact]
    public void Render_Title_ShowsVersionOnce()
    {
        string all = string.Join("\n", StartupBannerContent.Render(Facts(false)));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(all, "2\\.6\\.4"));
        Assert.Contains("SLDataAPI 2.6.4 Profundis", all);
    }

    [Fact]
    public void Render_DefaultMode_OmitsFingerprintAndPaths_EntirelyWithoutEllipsis()
    {
        List<string> lines = StartupBannerContent.Render(Facts(false));
        string all = string.Join("\n", lines);
        string compact = all.Replace("\n", "").Replace(" ", "").Replace("=", "");

        Assert.DoesNotContain("BB:41", all);
        Assert.DoesNotContain("SHA-256", all);
        Assert.DoesNotContain("C:\\", all);
        Assert.DoesNotContain("Users", all);
        Assert.DoesNotContain("terminal-audit", all);
        Assert.DoesNotContain("…", all);
        Assert.DoesNotContain("...", all);
        Assert.DoesNotContain("developer_mode", compact);

        Assert.Contains("TLS", all);
        Assert.Contains("optional (自签证书)", all);
        Assert.Contains("18081/ws", all);
        Assert.Contains("18082", all);
        Assert.Contains("files/terminal/recordings/plugins/replays", all);
        Assert.Contains("round_replay", all);
        Assert.Contains("API Key 2把", all);
        Assert.Contains("扩展功能", all);
        Assert.DoesNotContain("内测", all);
        Assert.DoesNotContain("勿用于公网", all);
        Assert.DoesNotContain("Beta", all, StringComparison.OrdinalIgnoreCase);
        Assert.True(lines.Count <= 8, "default banner should stay compact, got " + lines.Count);
    }

    [Fact]
    public void Render_DeveloperMode_ShowsFullFingerprint_AndAllPaths_WrappedNotCut()
    {
        List<string> lines = StartupBannerContent.Render(Facts(true));
        string all = string.Join("\n", lines);

        Assert.Contains("[developer_mode]", all);
        Assert.Contains("API Key", all);
        Assert.Contains("apikey.config", all);

        // 取出"SHA-256"行及其续行，拼回后必须等于完整指纹
        Assert.Equal(Fingerprint, ReadValue(lines, "SHA-256"));
        Assert.Equal(LongDir.Replace(" ", ""), ReadValue(lines, "配置目录").Replace(" ", ""));
        Assert.Contains(@"terminal-audit.log", string.Concat(lines.Select(Inner)));
        Assert.Contains("danger-audit.log", string.Concat(lines.Select(Inner)));
        Assert.Contains("并发 2", all);
        Assert.Contains("8388608B", all);
        Assert.DoesNotContain("…", all);
        Assert.True(lines.Count > 16, "developer banner should keep the full detailed block");
    }

    [Fact]
    public void Render_FingerprintAppearsExactlyOnce_InDeveloperMode()
    {
        List<string> lines = StartupBannerContent.Render(Facts(true));
        string joined = string.Concat(lines.Select(Inner)).Replace(" ", "");
        Assert.Equal(1, CountOccurrences(joined, Fingerprint.Replace(" ", "")));
    }

    [Fact]
    public void Render_DangerOff_ShowsSingleOffLine()
    {
        BannerFacts f = Facts(false);
        f.DangerEnabled = false;
        string all = string.Join("\n", StartupBannerContent.Render(f));
        Assert.Contains("危险区 关", all);
        Assert.DoesNotContain("files/", all);
        Assert.DoesNotContain("recordings", all);
    }

    [Fact]
    public void Render_NoFeatures_AndDisabledPieces()
    {
        BannerFacts f = Facts(false);
        f.AdaptedActionsEnabled = false;
        f.FileRootWsEnabled = false;
        f.ReplayEnabled = false;
        f.VoiceEnabled = false;
        f.RecordEnabled = false;
        f.TlsMode = "off";
        f.TlsHasCertificate = false;
        string all = string.Join("\n", StartupBannerContent.Render(f));
        Assert.DoesNotContain("内测", all);
        Assert.DoesNotContain("round_replay", all);
        Assert.Contains("TLS off", all);
        Assert.DoesNotContain("自签", all);
        Assert.DoesNotContain("18082", all);
        Assert.Contains("语音 关", all);
    }

    [Fact]
    public void Render_LeftoverSldataapiRecordOn_EchoExpressRecordOff_ShowsRecordOff()
    {
        BannerFacts f = Facts(false);
        bool leftoverVoiceEnabled = true;
        int leftoverVoicePort = 8082;
        bool leftoverRecordEnabled = true;
        int leftoverRecordMaxRounds = 10;
        Assert.True(leftoverVoiceEnabled);
        Assert.Equal(8082, leftoverVoicePort);
        Assert.True(leftoverRecordEnabled);
        Assert.Equal(10, leftoverRecordMaxRounds);

        EchoExpressLiveState live = EchoExpressBannerState.FromRuntime(
            voiceEnabled: true,
            voicePort: 8082,
            recordEnabled: false,
            recordMaxRounds: 10);
        ApplyLive(f, live);

        string all = string.Join("\n", StartupBannerContent.Render(f));
        Assert.Contains("语音 8082", all);
        Assert.Contains("录音 关", all);
        Assert.DoesNotContain("录音 开", all);
        Assert.Contains("回放 开/5局", all);
    }

    [Fact]
    public void Render_LeftoverSldataapiRecordOff_EchoExpressRecordOn_ShowsRecordOn()
    {
        BannerFacts f = Facts(false);
        bool leftoverRecordEnabled = false;
        int leftoverRecordMaxRounds = 10;
        Assert.False(leftoverRecordEnabled);

        EchoExpressLiveState live = EchoExpressBannerState.FromRuntime(
            voiceEnabled: true,
            voicePort: 8090,
            recordEnabled: true,
            recordMaxRounds: 3);
        ApplyLive(f, live);

        string all = string.Join("\n", StartupBannerContent.Render(f));
        Assert.Contains("语音 8090", all);
        Assert.Contains("录音 开/3局", all);
        Assert.DoesNotContain("录音 开/" + leftoverRecordMaxRounds + "局", all);
        Assert.DoesNotContain("录音 关", all);
    }

    [Fact]
    public void Render_EchoExpressNotLoaded_DoesNotClaimLeftoverRecordingOrVoiceOn()
    {
        BannerFacts f = Facts(false);
        bool leftoverVoiceEnabled = true;
        bool leftoverRecordEnabled = true;
        Assert.True(leftoverVoiceEnabled);
        Assert.True(leftoverRecordEnabled);

        ApplyLive(f, EchoExpressBannerState.Unloaded());

        string all = string.Join("\n", StartupBannerContent.Render(f));
        Assert.Contains("语音 关", all);
        Assert.Contains("录音 关", all);
        Assert.DoesNotContain("录音 开", all);
        Assert.DoesNotContain("语音 8082", all);
        Assert.DoesNotContain("语音 18082", all);
    }

    [Fact]
    public void Render_DeveloperMode_UsesEchoExpressRecordingState_NotLeftoverKey()
    {
        BannerFacts f = Facts(true);
        EchoExpressLiveState live = EchoExpressBannerState.FromRuntime(true, 8082, false, 10);
        ApplyLive(f, live);

        List<string> lines = StartupBannerContent.Render(f);
        Assert.Equal("关", ReadValue(lines, "录音"));
        Assert.Contains("启用 (端口 8082)", ReadValue(lines, "语音"));
    }

    [Fact]
    public void TryParseStatusJson_ReadsEchoExpressRecordingAndVoice()
    {
        const string json =
            "{\"ok\":true,\"plugin\":\"echoexpress\",\"voice\":{\"running\":true,\"port\":8082},\"recording\":{\"enabled\":false,\"max_rounds\":10}}";
        Assert.True(EchoExpressBannerState.TryParseStatusJson(json, out EchoExpressLiveState state));
        Assert.True(state.Loaded);
        Assert.True(state.VoiceEnabled);
        Assert.Equal(8082, state.VoicePort);
        Assert.False(state.RecordEnabled);
        Assert.Equal(10, state.RecordMaxRounds);
    }

    [Fact]
    public void Render_FileRootEmpty_IsExplained_WhenFileRootWsOn()
    {
        string all = string.Join("\n", StartupBannerContent.Render(Facts(false)));
        Assert.Contains("file_root_ws(空)", all);
        Assert.DoesNotContain("内测", all);
        Assert.DoesNotContain("勿用于公网", all);
    }

    [Theory]
    [InlineData(false, false, "zh-CN")]
    [InlineData(true, false, "zh-CN")]
    [InlineData(false, true, "zh-CN")]
    [InlineData(true, true, "zh-CN")]
    [InlineData(false, false, "en")]
    [InlineData(true, true, "en")]
    public void Render_NeverMentionsBetaLabels_AllFeaturesOn(bool developerMode, bool fileRootConfigured, string lang)
    {
        BannerFacts f = Facts(developerMode);
        f.AdaptedActionsEnabled = true;
        f.FileRootWsEnabled = true;
        f.ReplayEnabled = true;
        f.FileRootConfigured = fileRootConfigured;
        Localization.SetLanguage(lang);
        string all;
        try { all = string.Join("\n", StartupBannerContent.Render(f)); }
        finally { Localization.SetLanguage("zh-CN"); }
        Assert.DoesNotContain("内测", all);
        Assert.DoesNotContain("勿用于公网", all);
        Assert.DoesNotContain("beta", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("testing only", all, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("adapted_actions", all);
        Assert.Contains("round_replay", all);
        Assert.Contains("file_root_ws", all);
    }

    [Fact]
    public void Render_English_HasSameStructure_AndStillAligned()
    {
        List<string> zh = StartupBannerContent.Render(Facts(false));
        Localization.SetLanguage("en");
        List<string> en = StartupBannerContent.Render(Facts(false));
        Localization.SetLanguage("zh-CN");

        Assert.All(en, l => Assert.Equal(StartupBanner.TotalWidth, StartupBanner.DisplayWidth(l)));
        Assert.True(zh.Count <= 8);
        Assert.True(en.Count <= 9);
        string all = string.Join("\n", en);
        Assert.Contains("self-signed certificate", all);
        Assert.Contains("Features:", all);
        Assert.DoesNotContain("testing only", all);
        Assert.DoesNotContain("beta", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("自签", all);
        Assert.DoesNotContain("端口", all);
        Assert.DoesNotContain("危险区", all);
    }

    [Fact]
    public void Render_HttpNotBound_ReportsIt_AndWeakTokenNote()
    {
        BannerFacts f = Facts(false);
        f.HttpBound = false;
        Assert.Contains("HTTP 未绑定", string.Join("\n", StartupBannerContent.Render(f)));

        f.HttpBound = true;
        f.DataPlaneOk = false;
        Assert.Contains("数据口已关闭", string.Join("\n", StartupBannerContent.Render(f)));
    }

    // ────────────── 动态版本行格式化 ──────────────

    [Fact]
    public void FormatVersionText_DynamicProbeValues_AndMetadataNormalization()
    {
        Assert.Equal(
            "2.6.5-preview (LabAPI 1.1.7 / SCPSL 14.2.8)",
            StartupBannerContent.FormatVersionText("2.6.5-preview+abcdef12", "1.1.7+84b0da47", "14.2.8"));

        var snap15 = new GameVersionSnapshot(
            versionString: "15.0.0-public-beta-early-750ba439",
            parsed: GameVersionInfo.Parse("15.0.0-public-beta-early-750ba439"),
            activeHoliday: "None",
            buildType: "PublicBeta",
            buildDescription: "public-beta-early-750ba439",
            buildTimestamp: "",
            labApiVersion: "1.2.0.0",
            versioningAssembly: "Northwood.Versioning",
            is15Runtime: true);

        string v15 = StartupBannerContent.FormatVersionText("2.6.5-preview", snap15);
        Assert.Equal("2.6.5-preview (LabAPI 1.2.0 / SCPSL 15.0.0-public-beta-early-750ba439)", v15);

        // 长预发布版本号拼入横幅时仍严格按 70 列对齐且绝不截断
        BannerFacts f = Facts(false);
        f.VersionText = v15;
        List<string> rendered = StartupBannerContent.Render(f);
        Assert.All(rendered, l => Assert.Equal(StartupBanner.TotalWidth, StartupBanner.DisplayWidth(l)));
        string merged = string.Concat(rendered.Select(Inner));
        Assert.Contains("LabAPI 1.2.0", merged);
        Assert.Contains("15.0.0-public-beta-early-750ba439", merged);
    }

    [Fact]
    public void FormatVersionText_MissingVersions_DisplaysUnknownInChineseAndEnglish()
    {
        Localization.SetLanguage("zh-CN");
        Assert.Equal(
            "2.6.5-preview (LabAPI 未知 / SCPSL 未知)",
            StartupBannerContent.FormatVersionText("2.6.5-preview", (GameVersionSnapshot?)null));
        Assert.Equal(
            "2.6.5-preview (LabAPI 未知 / SCPSL 14.2.8)",
            StartupBannerContent.FormatVersionText("2.6.5-preview", "", "14.2.8"));
        Assert.Equal(
            "2.6.5-preview (LabAPI 1.2.0 / SCPSL 未知)",
            StartupBannerContent.FormatVersionText("2.6.5-preview", "1.2.0", "   "));

        Localization.SetLanguage("en");
        try
        {
            Assert.Equal(
                "2.6.5-preview (LabAPI unknown / SCPSL unknown)",
                StartupBannerContent.FormatVersionText("2.6.5-preview", null, null));
        }
        finally
        {
            Localization.SetLanguage("zh-CN");
        }
    }

    // ────────────── 工具 ──────────────

    private static void ApplyLive(BannerFacts facts, EchoExpressLiveState live)
    {
        facts.VoiceEnabled = live.Loaded && live.VoiceEnabled;
        facts.VoicePort = live.Loaded ? live.VoicePort : 0;
        facts.RecordEnabled = live.Loaded && live.RecordEnabled;
        facts.RecordMaxRounds = live.Loaded ? live.RecordMaxRounds : 0;
    }

    private static string Inner(string line) => line.Length >= 4 ? line.Substring(2, line.Length - 4).TrimEnd() : line;

    private static int CountOccurrences(string haystack, string needle)
    {
        int c = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { c++; i += needle.Length; }
        return c;
    }

    /// <summary>读取以 label 开头的行及其后续缩进行的值部分并拼接。</summary>
    private static string ReadValue(List<string> lines, string label)
    {
        var sb = new StringBuilder();
        bool inRow = false;
        foreach (string raw in lines)
        {
            if (raw.StartsWith("==")) { if (inRow) break; continue; }
            string inner = Inner(raw);
            string head = StartupBanner.PadRight(label, StartupBanner.LabelWidth);
            if (!inRow)
            {
                if (inner.StartsWith(head, StringComparison.Ordinal))
                {
                    inRow = true;
                    sb.Append(inner.Substring(head.Length));
                }
                continue;
            }

            // 续行：标签列全是空格
            if (inner.StartsWith(new string(' ', StartupBanner.LabelWidth), StringComparison.Ordinal) &&
                inner.Trim().Length > 0)
            {
                sb.Append(inner.Substring(StartupBanner.LabelWidth));
            }
            else
            {
                break;
            }
        }

        return sb.ToString();
    }
}