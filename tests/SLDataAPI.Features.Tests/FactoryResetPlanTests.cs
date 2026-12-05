// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class FactoryResetPlanTests : IDisposable
{
    private readonly string _tempRoot;

    public FactoryResetPlanTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sld_factory_reset_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void ScanAndExecute_WipesStateAndConfig_KeepsControlAndTerminalAuditLogs()
    {
        string cfgDir = Path.Combine(_tempRoot, "configs", "7777", "SLDataAPI");
        string dataDir = Path.Combine(_tempRoot, "data", "SLDataAPI");
        string externalAuditDir = Path.Combine(_tempRoot, "external_audits");
        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(Path.Combine(cfgDir, "cache"));
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(externalAuditDir);

        // 待清理文件
        string configYml = Path.Combine(cfgDir, "config.yml");
        string apikeyCfg = Path.Combine(cfgDir, "apikey.config");
        string tlsPfx = Path.Combine(cfgDir, "sld_tls.pfx");
        string tlsPwd = Path.Combine(cfgDir, "sld_tls.pwd");
        string reportsJson = Path.Combine(cfgDir, "reports.json");
        string updateState = Path.Combine(cfgDir, "update_check_state.json");
        string onceFile = Path.Combine(cfgDir, "apikey_once_root.txt");
        string cacheFile = Path.Combine(cfgDir, "cache", "session.tmp");
        string dataState = Path.Combine(dataDir, "extra_state.json");

        // 必须保留的审计文件（控制审计、终端审计与危险区审计：包含默认名、轮转/备份与自定义外部路径）
        string controlAudit = Path.Combine(cfgDir, "control_log.json");
        string defaultTermAudit = Path.Combine(cfgDir, "terminal-audit.log");
        string customTermAudit = Path.Combine(externalAuditDir, "custom-term.jsonl");
        string defaultDangerAudit = Path.Combine(cfgDir, "danger-audit.log");
        string rotatedDangerAudit = Path.Combine(cfgDir, "danger-audit.log.1");
        string customDangerAudit = Path.Combine(externalAuditDir, "custom-danger.jsonl");

        foreach (string f in new[]
        {
            configYml, apikeyCfg, tlsPfx, tlsPwd, reportsJson, updateState, onceFile, cacheFile, dataState,
            controlAudit, defaultTermAudit, customTermAudit, defaultDangerAudit, rotatedDangerAudit, customDangerAudit
        })
            File.WriteAllText(f, "content-" + Path.GetFileName(f));

        var plan = FactoryResetPlan.ScanDirectories(
            directories: new[] { cfgDir, dataDir },
            protectedAuditPaths: new[] { controlAudit, customTermAudit, customDangerAudit },
            pluginConfigPath: configYml);

        // 校验规划结果
        Assert.Contains(Path.GetFullPath(configYml), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(apikeyCfg), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(tlsPfx), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(tlsPwd), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(reportsJson), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(updateState), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(onceFile), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(cacheFile), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(dataState), plan.DeleteFiles);

        Assert.DoesNotContain(Path.GetFullPath(controlAudit), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(defaultTermAudit), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(customTermAudit), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(defaultDangerAudit), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(rotatedDangerAudit), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(customDangerAudit), plan.DeleteFiles);

        Assert.Contains(Path.GetFullPath(controlAudit), plan.KeepFiles);
        Assert.Contains(Path.GetFullPath(defaultTermAudit), plan.KeepFiles);
        Assert.Contains(Path.GetFullPath(customTermAudit), plan.KeepFiles);
        Assert.Contains(Path.GetFullPath(defaultDangerAudit), plan.KeepFiles);
        Assert.Contains(Path.GetFullPath(rotatedDangerAudit), plan.KeepFiles);
        Assert.Contains(Path.GetFullPath(customDangerAudit), plan.KeepFiles);

        // 执行清理
        Assert.True(FactoryResetPlan.ExecutePlan(plan, out var deleted, out var failed));
        Assert.Empty(failed);
        Assert.Equal(9, deleted.Count);

        // 所有配置与状态已清空
        Assert.False(File.Exists(configYml));
        Assert.False(File.Exists(apikeyCfg));
        Assert.False(File.Exists(tlsPfx));
        Assert.False(File.Exists(tlsPwd));
        Assert.False(File.Exists(reportsJson));
        Assert.False(File.Exists(updateState));
        Assert.False(File.Exists(onceFile));
        Assert.False(File.Exists(cacheFile));
        Assert.False(File.Exists(dataState));
        Assert.False(Directory.Exists(Path.Combine(cfgDir, "cache")));

        // 全部审计文件原封不动保留
        Assert.True(File.Exists(controlAudit));
        Assert.True(File.Exists(defaultTermAudit));
        Assert.True(File.Exists(customTermAudit));
        Assert.True(File.Exists(defaultDangerAudit));
        Assert.True(File.Exists(rotatedDangerAudit));
        Assert.True(File.Exists(customDangerAudit));
        Assert.Equal("content-control_log.json", File.ReadAllText(controlAudit));
        Assert.Equal("content-custom-term.jsonl", File.ReadAllText(customTermAudit));
        Assert.Equal("content-danger-audit.log", File.ReadAllText(defaultDangerAudit));
        Assert.Equal("content-custom-danger.jsonl", File.ReadAllText(customDangerAudit));
    }

    [Theory]
    [InlineData("control_log.json", true)]
    [InlineData("terminal-audit.log", true)]
    [InlineData("danger-audit.log", true)]
    [InlineData("danger-audit.log.1", true)]
    [InlineData("danger-audit.log.bak", true)]
    [InlineData("danger-audit-2026.jsonl", true)]
    [InlineData("config.yml", false)]
    [InlineData("apikey.config", false)]
    [InlineData("danger-upload-index.json", false)]
    public void IsKnownAuditFileName_RecognizesDangerAuditPatterns(string fileName, bool expected)
    {
        Assert.Equal(expected, FactoryResetPlan.IsKnownAuditFileName(fileName));
    }

    [Fact]
    public void ScanAndExecute_DeletesDangerUploadIndex_NotInKeepList()
    {
        string cfgDir = Path.Combine(_tempRoot, "cfg_idx");
        Directory.CreateDirectory(cfgDir);

        string uploadIndex = Path.Combine(cfgDir, "danger-upload-index.json");
        string dangerAudit = Path.Combine(cfgDir, "danger-audit.log");
        File.WriteAllText(uploadIndex, "{\"parts\":[]}");
        File.WriteAllText(dangerAudit, "{}");

        var plan = FactoryResetPlan.ScanDirectories(
            directories: new[] { cfgDir },
            protectedAuditPaths: new[] { dangerAudit });

        Assert.Contains(Path.GetFullPath(uploadIndex), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(uploadIndex), plan.KeepFiles);
        Assert.Contains(Path.GetFullPath(dangerAudit), plan.KeepFiles);

        Assert.True(FactoryResetPlan.ExecutePlan(plan, out _, out var failed));
        Assert.Empty(failed);
        Assert.False(File.Exists(uploadIndex));
        Assert.True(File.Exists(dangerAudit));
    }

    [Fact]
    public void ConfirmationGate_RejectsMissingWrongKeywordWrongCodeExpiredAndReplay()
    {
        DateTime clock = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var gate = new FactoryResetConfirmationGate(
            utcNow: () => clock,
            codeGenerator: () => "AB34CD");

        // 未签发前拒绝
        Assert.False(gate.TryConsume("AB34CD", "ERASE", out string c0, out _));
        Assert.Equal("factory_reset_not_pending", c0);

        // 签发 6 位确认码，有效期 120s
        var ch = gate.IssueChallenge();
        Assert.Equal("AB34CD", ch.Code);
        Assert.Equal(6, ch.Code.Length);
        Assert.Equal(clock.AddSeconds(120), ch.ExpiresUtc);

        // 关键字大小写不对 -> 拒绝
        Assert.False(gate.TryConsume("AB34CD", "erase", out string c1, out _));
        Assert.Equal("factory_reset_invalid_confirm", c1);

        // 确认码错误 -> 拒绝
        Assert.False(gate.TryConsume("ZZZZZZ", "ERASE", out string c2, out _));
        Assert.Equal("factory_reset_invalid_code", c2);

        // 恰好 120 秒仍有效并成功消费一次
        clock = clock.AddSeconds(120);
        Assert.True(gate.TryConsume("AB34CD", "ERASE", out string cOk, out string errOk), errOk);
        Assert.Empty(cOk);

        // 一次性：同一确认码禁止重放
        Assert.False(gate.TryConsume("AB34CD", "ERASE", out string cReplay, out _));
        Assert.Equal("factory_reset_not_pending", cReplay);

        // 重新签发并超过 120 秒 -> 过期拒绝
        gate.IssueChallenge();
        clock = clock.AddSeconds(121);
        Assert.False(gate.TryConsume("AB34CD", "ERASE", out string cExp, out _));
        Assert.Equal("factory_reset_expired", cExp);
    }

    [Fact]
    public void GeneratedConfirmationCode_IsSixRandomAlphanumericChars()
    {
        string code = FactoryResetPlan.GenerateCode();
        Assert.Equal(6, code.Length);
        Assert.All(code, ch => Assert.True(char.IsLetterOrDigit(ch)));
    }

    [Fact]
    public void ScanAndExecute_KeepsVoiceRecordsAndReplaysUntouchedAsUserData()
    {
        string cfgDir = Path.Combine(_tempRoot, "configs", "7777", "SLDataAPI");
        string sharedDataDir = Path.Combine(_tempRoot, "SLDataAPI");
        string voiceDir = Path.Combine(sharedDataDir, "VoiceRecords");
        string replayDir = Path.Combine(sharedDataDir, "Replays");
        string customVoiceDir = Path.Combine(cfgDir, "MyRecordings");
        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(voiceDir);
        Directory.CreateDirectory(replayDir);
        Directory.CreateDirectory(customVoiceDir);

        string configYml = Path.Combine(cfgDir, "config.yml");
        string stateFile = Path.Combine(sharedDataDir, "extra_state.json");
        string voiceZip = Path.Combine(voiceDir, "voice_round_1_20261205_120000.zip");
        string voiceTrack = Path.Combine(voiceDir, "voice_round_1_20261205_120000.player_p7.wav");
        string voiceTrackNet = Path.Combine(voiceDir, "voice_round_1_20261205_120000.player_n42.wav");
        string voiceSidecar = Path.Combine(voiceDir, "voice_round_1_20261205_120000.speakers.json");
        string replayFile = Path.Combine(replayDir, "replay_round_1_20261205_120000.json");
        string replayZip = Path.Combine(replayDir, "replay_round_2_20261205_120500.sldreplay.zip");
        string replayZipTmp = Path.Combine(replayDir, "replay_round_3_20261205_121000.sldreplay.zip.sldtmp");
        string replayFramesTmp = Path.Combine(replayDir, "replay_round_3_20261205_121000.frames.jsonl.sldtmp");
        string customRecording = Path.Combine(customVoiceDir, "custom_note.txt");

        foreach (string f in new[] { configYml, stateFile, voiceZip, voiceTrack, voiceTrackNet, voiceSidecar, replayFile, replayZip, replayZipTmp, replayFramesTmp, customRecording })
            File.WriteAllText(f, "data-" + Path.GetFileName(f));

        // Even when sharedDataDir (containing VoiceRecords/Replays) and cfgDir (containing customVoiceDir) are scanned,
        // recordings and replays are user data and must remain untouched.
        var plan = FactoryResetPlan.ScanDirectories(
            directories: new[] { cfgDir, sharedDataDir },
            protectedAuditPaths: Array.Empty<string>(),
            pluginConfigPath: configYml,
            protectedUserDataDirectories: new[] { customVoiceDir, replayDir });

        Assert.Contains(Path.GetFullPath(configYml), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(stateFile), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(voiceZip), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(voiceTrack), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(voiceTrackNet), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(voiceSidecar), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(replayFile), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(replayZip), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(replayZipTmp), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(replayFramesTmp), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(customRecording), plan.DeleteFiles);

        Assert.True(FactoryResetPlan.ExecutePlan(plan, out var deleted, out var failed));
        Assert.Empty(failed);
        Assert.Equal(2, deleted.Count);

        Assert.False(File.Exists(configYml));
        Assert.False(File.Exists(stateFile));
        Assert.True(File.Exists(voiceZip));
        Assert.True(File.Exists(voiceTrack));
        Assert.True(File.Exists(voiceTrackNet));
        Assert.True(File.Exists(voiceSidecar));
        Assert.True(File.Exists(replayFile));
        Assert.True(File.Exists(replayZip));
        Assert.True(File.Exists(replayZipTmp));
        Assert.True(File.Exists(replayFramesTmp));
        Assert.True(File.Exists(customRecording));
    }

    [Fact]
    public void ScanAndExecute_WipesDangerPluginStagingDir_NeverTouchesInstalledLabApiOrExiledPlugins()
    {
        string cfgDir = Path.Combine(_tempRoot, "configs", "7777", "SLDataAPI");
        string stagingDir = PluginInspector.ResolveStagingDir(cfgDir);
        string voiceDir = Path.Combine(_tempRoot, "SLDataAPI", "VoiceRecords");
        string labApiPluginsDir = Path.Combine(_tempRoot, "LabAPI", "plugins", "7777");
        string exiledPluginsDir = Path.Combine(_tempRoot, "EXILED", "Plugins");

        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(voiceDir);
        Directory.CreateDirectory(labApiPluginsDir);
        Directory.CreateDirectory(exiledPluginsDir);

        string stagedDll = Path.Combine(stagingDir, "upload_0001.dll");
        string stagedPart = Path.Combine(stagingDir, "upload_0002.dll.upload_0002.sldpart");
        string dangerAudit = Path.Combine(cfgDir, "danger-audit.log");
        string installedLabPlugin = Path.Combine(labApiPluginsDir, "InstalledLab.dll");
        string installedExiledPlugin = Path.Combine(exiledPluginsDir, "InstalledExiled.dll");
        string voiceZip = Path.Combine(voiceDir, "voice_round_1_20261205_120000.zip");

        File.WriteAllBytes(stagedDll, new byte[] { 1, 2, 3 });
        File.WriteAllBytes(stagedPart, new byte[] { 4, 5, 6 });
        File.WriteAllText(dangerAudit, "{\"endpoint\":\"plugin_install\"}\n");
        File.WriteAllBytes(installedLabPlugin, new byte[] { 7, 8, 9 });
        File.WriteAllBytes(installedExiledPlugin, new byte[] { 10, 11, 12 });
        File.WriteAllBytes(voiceZip, new byte[] { 13, 14, 15 });

        // Simulate FactoryResetCommand: only user data dirs (VoiceRecords) are passed as protectedUserDataDirectories,
        // NOT danger-plugin-staging even though AuditFileGuard protects it from non-root paths.
        var plan = FactoryResetPlan.ScanDirectories(
            directories: new[] { cfgDir },
            protectedAuditPaths: new[] { dangerAudit },
            pluginConfigPath: Path.Combine(cfgDir, "config.yml"),
            protectedUserDataDirectories: new[] { voiceDir });

        Assert.Contains(Path.GetFullPath(stagedDll), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(stagedPart), plan.DeleteFiles);
        Assert.Contains(Path.GetFullPath(stagingDir), plan.DeleteDirectories);
        Assert.DoesNotContain(Path.GetFullPath(dangerAudit), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(installedLabPlugin), plan.DeleteFiles);
        Assert.DoesNotContain(Path.GetFullPath(installedExiledPlugin), plan.DeleteFiles);

        Assert.True(FactoryResetPlan.ExecutePlan(plan, out _, out var failed));
        Assert.Empty(failed);

        Assert.False(File.Exists(stagedDll));
        Assert.False(File.Exists(stagedPart));
        Assert.False(Directory.Exists(stagingDir));
        Assert.True(File.Exists(dangerAudit));
        Assert.True(File.Exists(installedLabPlugin));
        Assert.True(File.Exists(installedExiledPlugin));
        Assert.True(File.Exists(voiceZip));
    }
}
