// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class TerminalFeatureTests : IDisposable
{
    public TerminalFeatureTests()
    {
        Localization.SetLanguage("zh-CN");
        TerminalRunner.ResetSpawnCounterForTests();
    }

    public void Dispose()
    {
        Localization.SetLanguage("zh-CN");
        TerminalRunner.KillAllActiveExecs();
    }

    // ────────────── 1) 默认关闭与禁用态不启动任何进程 ──────────────

    [Fact]
    public void ConfigDefaults_DangerZoneDisabledAndExpectedLimits()
    {
        var cfg = new Config();
        Assert.False(cfg.DangerZoneEnabled);
        Assert.Null(typeof(Config).GetProperty("TerminalEnabled"));
        Assert.Equal("", cfg.TerminalShell);
        Assert.Equal("", cfg.TerminalWorkingDirectory);
        Assert.Equal(30, cfg.TerminalExecTimeoutSeconds);
        Assert.Equal(300, cfg.TerminalIdleTimeoutSeconds);
        Assert.Equal(1800, cfg.TerminalMaxSessionSeconds);
        Assert.Equal(2, cfg.TerminalMaxSessions);
        Assert.Equal(1048576, cfg.TerminalMaxOutputBytes);
        Assert.Equal("", cfg.TerminalAuditLog);
        Assert.Equal(1073741824L, cfg.LogWarnTotalBytes);
        Assert.Equal(104857600L, cfg.LogWarnFileBytes);
        Assert.Equal(1000, cfg.LogWarnFileCount);
    }

    [Fact]
    public void DisabledDangerZone_ExecAndInteractive_ReturnDangerZoneDisabled_WithoutSpawningProcess()
    {
        var disabled = new TerminalSettings(
            enabled: false,
            shell: "",
            workingDirectory: "",
            execTimeoutSeconds: 30,
            idleTimeoutSeconds: 300,
            maxSessionSeconds: 1800,
            maxSessions: 2,
            maxOutputBytes: 1048576,
            auditLog: "");

        TerminalRunner.ResetSpawnCounterForTests();

        Localization.SetLanguage("zh-CN");
        Assert.False(TerminalRunner.TryExecute(disabled, "echo should_not_run", 5, out var res, out string zhErr, out string zhCode));
        Assert.Null(res);
        Assert.Equal("danger_zone_disabled", zhCode);
        Assert.Contains("danger_zone_enabled", zhErr);
        Assert.Equal(0, TerminalRunner.TotalProcessesSpawned);

        Localization.SetLanguage("en");
        Assert.False(TerminalInteractiveProcess.TryStart(disabled, (_, _, _) => { }, _ => { }, out var proc, out string enErr, out string enCode));
        Assert.Null(proc);
        Assert.Equal("danger_zone_disabled", enCode);
        Assert.Contains("disabled", enErr);
        Assert.Equal(0, TerminalRunner.TotalProcessesSpawned);
    }

    // ────────────── 2) 配置钳制、单次超时上限与跨平台 Shell 解析 ──────────────

    [Fact]
    public void SettingsNormalization_ClampsInvalidAndOversizedValues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "sld_term_cfg_" + Guid.NewGuid().ToString("N"));
        var s = new TerminalSettings(
            enabled: true,
            shell: "  ",
            workingDirectory: "  ",
            execTimeoutSeconds: -10,
            idleTimeoutSeconds: 0,
            maxSessionSeconds: 9999999,
            maxSessions: 999,
            maxOutputBytes: -1,
            auditLog: "",
            defaultConfigDir: tempDir);

        Assert.Equal(30, s.ExecTimeoutSeconds);
        Assert.Equal(300, s.IdleTimeoutSeconds);
        Assert.Equal(TerminalSettings.MaxSessionSecondsLimit, s.MaxSessionSeconds);
        Assert.Equal(TerminalSettings.MaxSessionsLimit, s.MaxSessions);
        Assert.Equal(1048576, s.MaxOutputBytes);
        Assert.Equal(Path.Combine(tempDir, "terminal-audit.log"), s.AuditLogPath);
    }

    [Fact]
    public void PerCallTimeout_CappedByConfig_AndRejectsNonPositive()
    {
        Assert.True(TerminalPolicy.TryResolveExecTimeout(null, 30, out int tDefault, out _));
        Assert.Equal(30, tDefault);

        Assert.True(TerminalPolicy.TryResolveExecTimeout(10, 30, out int tWithin, out _));
        Assert.Equal(10, tWithin);

        Assert.True(TerminalPolicy.TryResolveExecTimeout(120, 30, out int tCapped, out _));
        Assert.Equal(30, tCapped);

        Assert.False(TerminalPolicy.TryResolveExecTimeout(0, 30, out _, out string errZero));
        Assert.NotEmpty(errZero);

        Localization.SetLanguage("en");
        Assert.False(TerminalPolicy.TryResolveExecTimeout(-3, 30, out _, out string errNeg));
        Assert.Contains("greater than 0", errNeg);
    }

    [Fact]
    public void ResolveShell_SelectsExpectedDefaultsOnWindowsAndLinux()
    {
        var winDefault = TerminalPolicy.ResolveShell("", isWindows: true, _ => false);
        Assert.Equal("cmd.exe", winDefault.FileName);
        Assert.Equal("/Q", winDefault.InteractiveArguments);
        Assert.Equal(TerminalShellKind.Cmd, winDefault.Kind);

        var winPs = TerminalPolicy.ResolveShell("powershell", isWindows: true, _ => false);
        Assert.Equal(TerminalShellKind.PowerShell, winPs.Kind);
        Assert.Equal("-NoLogo -NoProfile", winPs.InteractiveArguments);

        var linuxWithBash = TerminalPolicy.ResolveShell("", isWindows: false, path => path == "/bin/bash");
        Assert.Equal("/bin/bash", linuxWithBash.FileName);
        Assert.Equal(TerminalShellKind.Posix, linuxWithBash.Kind);

        var linuxFallbackSh = TerminalPolicy.ResolveShell("", isWindows: false, _ => false);
        Assert.Equal("/bin/sh", linuxFallbackSh.FileName);
        Assert.Equal(TerminalShellKind.Posix, linuxFallbackSh.Kind);
    }

    // ────────────── 3) 会话空闲超时与最大生命周期逻辑 ──────────────

    [Fact]
    public void SessionClock_IdleTimeoutAndInputRenewalAndMaxLifetime()
    {
        var t0 = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var clock = new TerminalSessionClock(
            t0,
            idleTimeout: TimeSpan.FromSeconds(300),
            maxLifetime: TimeSpan.FromSeconds(1800));

        Assert.False(clock.IsExpired(t0.AddSeconds(299), out _));

        // 未输入满 300s 触发 idle_timeout
        Assert.True(clock.IsExpired(t0.AddSeconds(300), out string idleReason));
        Assert.Equal(TerminalPolicy.ReasonIdleTimeout, idleReason);

        // 若在 250s 时有终端输入，则顺延空闲窗口
        clock.RecordInput(t0.AddSeconds(250));
        Assert.False(clock.IsExpired(t0.AddSeconds(549), out _));
        Assert.True(clock.IsExpired(t0.AddSeconds(550), out string idleReason2));
        Assert.Equal(TerminalPolicy.ReasonIdleTimeout, idleReason2);

        // 即使持续输入，达到 1800s 最大存活时长也必须强制触发 max_session_timeout
        for (int sec = 300; sec <= 1790; sec += 100)
            clock.RecordInput(t0.AddSeconds(sec));

        Assert.True(clock.IsExpired(t0.AddSeconds(1800), out string maxReason));
        Assert.Equal(TerminalPolicy.ReasonMaxSessionTimeout, maxReason);
    }

    // ────────────── 4) 并发会话上限（Session Cap） ──────────────

    [Fact]
    public void SessionLimiter_EnforcesConcurrentCap_AndReleasesIdempotently()
    {
        var limiter = new TerminalSessionLimiter();

        Assert.True(limiter.TryAcquire(maxSessions: 2, out var lease1));
        Assert.True(limiter.TryAcquire(maxSessions: 2, out var lease2));
        Assert.Equal(2, limiter.ActiveCount);

        // 超出上限拒绝
        Assert.False(limiter.TryAcquire(maxSessions: 2, out var lease3));
        Assert.Null(lease3);
        Assert.Equal(2, limiter.ActiveCount);

        // 幂等释放：重复 Dispose 不会把计数扣成负数或误放多个槽位
        lease1!.Dispose();
        lease1.Dispose();
        Assert.Equal(1, limiter.ActiveCount);

        Assert.True(limiter.TryAcquire(maxSessions: 2, out var lease4));
        Assert.Equal(2, limiter.ActiveCount);

        lease2!.Dispose();
        lease4!.Dispose();
        Assert.Equal(0, limiter.ActiveCount);
    }

    [Fact]
    public void ExecConcurrencyCap_RejectsOverCapWithoutSpawning_WritesAuditReason_AndReleasesSlotInFinally()
    {
        var limiter = new TerminalSessionLimiter();
        var settings = CreateEnabledSettings(execTimeoutSeconds: 10);

        Assert.True(limiter.TryAcquire(maxSessions: 2, out var lease1));
        Assert.True(limiter.TryAcquire(maxSessions: 2, out var lease2));
        Assert.Equal(2, limiter.ActiveCount);

        TerminalRunner.ResetSpawnCounterForTests();

        // 已达并发上限：zh-CN / en 均返回 too_many_requests，且绝不派生任何子进程
        Localization.SetLanguage("zh-CN");
        Assert.False(TerminalRunner.TryExecute(settings, "echo should_not_spawn", 5, out var blockedZh, out string zhErr, out string zhCode, limiter));
        Assert.Null(blockedZh);
        Assert.Equal(Localization.CodeTooManyRequests, zhCode);
        Assert.Contains("上限", zhErr);
        Assert.Equal(0, TerminalRunner.TotalProcessesSpawned);

        Localization.SetLanguage("en");
        Assert.False(TerminalRunner.TryExecute(settings, "echo should_not_spawn", 5, out var blockedEn, out string enErr, out string enCode, limiter));
        Assert.Null(blockedEn);
        Assert.Equal(Localization.CodeTooManyRequests, enCode);
        Assert.Contains("limit reached", enErr);
        Assert.Equal(0, TerminalRunner.TotalProcessesSpawned);

        // 验证超限审计记录包含 reason=too_many_requests 且命令参数已脱敏
        string auditJson = TerminalAuditLogger.FormatJsonLine(new TerminalAuditEntry
        {
            Utc = new DateTime(2026, 12, 4, 14, 0, 0, DateTimeKind.Utc),
            Event = TerminalAuditLogger.EventExec,
            KeyId = "ops-admin",
            RemoteAddress = "127.0.0.1",
            Command = "Connect-App -Password top_secret",
            ExitCode = null,
            DurationMs = 0,
            TimedOut = false,
            Truncated = false,
            Reason = zhCode,
        });
        var auditObj = JObject.Parse(auditJson);
        Assert.Equal("exec", (string?)auditObj["event"]);
        Assert.Equal("too_many_requests", (string?)auditObj["reason"]);
        Assert.Equal("Connect-App -Password ***", (string?)auditObj["command"]);

        // 释放一个槽位后，exec 可正常获取槽位执行，并在 finally 中自动归还槽位
        lease1!.Dispose();
        Assert.Equal(1, limiter.ActiveCount);

        Localization.SetLanguage("zh-CN");
        Assert.True(TerminalRunner.TryExecute(settings, "echo exec_slot_released_ok", 10, out var okRes, out string okErr, out string okCode, limiter), okErr);
        Assert.NotNull(okRes);
        Assert.Equal("", okCode);
        Assert.Contains("exec_slot_released_ok", okRes!.Stdout);
        Assert.Equal(1, limiter.ActiveCount);

        lease2!.Dispose();
        Assert.Equal(0, limiter.ActiveCount);
    }

    // ────────────── 5) 输出字节上限截断（含多字节 UTF-8 / 代理项对边界） ──────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(10)]
    public void OutputLimiter_TruncatesCleanlyOnUtf8AndSurrogateBoundaries(int maxBytes)
    {
        var limiter = new TerminalOutputLimiter(maxBytes);
        // 含中文（3 字节 UTF-8）与代理项对 Emoji（4 字节 UTF-8）
        string sample = "A中\U0001F680文BC";

        string accepted = limiter.Accept(sample, out bool truncated);
        Assert.True(truncated);
        Assert.True(limiter.Truncated);

        byte[] utf8 = Encoding.UTF8.GetBytes(accepted);
        Assert.True(utf8.Length <= maxBytes);
        // 验证往返无孤立代理项（U+FFFD 替换符）
        Assert.DoesNotContain('\uFFFD', Encoding.UTF8.GetString(utf8));

        // 已截断后继续写入返回空串且保持 Truncated
        Assert.Equal("", limiter.Accept("more", out bool stillTruncated));
        Assert.True(stillTruncated);
    }

    [Fact]
    public void OutputLimitCloseReason_PureLogic_SignalsOnce_MarksTruncated_AndWinsCloseRace()
    {
        Assert.Equal("output_limit", TerminalPolicy.ReasonOutputLimit);

        var limiter = new TerminalOutputLimiter(maxBytes: 10);
        Assert.Equal("01234", limiter.Accept("01234", out bool trunc1, out bool first1));
        Assert.False(trunc1);
        Assert.False(first1);

        // 本块触发上限：保留前 5 字节并唯一一次报告 reachedLimitFirstTime=true
        Assert.Equal("56789", limiter.Accept("56789ABCDEF", out bool trunc2, out bool first2));
        Assert.True(trunc2);
        Assert.True(first2);

        // 后续块不再重复触发 reachedLimitFirstTime
        Assert.Equal("", limiter.Accept("more", out bool trunc3, out bool first3));
        Assert.True(trunc3);
        Assert.False(first3);

        var tracker = new TerminalSessionCloseTracker();
        Assert.True(tracker.TryClose(TerminalPolicy.ReasonOutputLimit, timedOut: false, outputTruncated: limiter.Truncated, observedExitCode: null));
        Assert.True(tracker.IsClosed);
        Assert.Equal(TerminalPolicy.ReasonOutputLimit, tracker.Reason);
        Assert.True(tracker.Truncated);
        Assert.False(tracker.TimedOut);
        Assert.True(tracker.KillProcessTree);
        Assert.Equal(4003, TerminalPolicy.GetSessionWsCloseCode(tracker.Reason, tracker.TimedOut));

        // 终止子进程树后触发的 process_exited 或后续 client_closed 不得覆盖 output_limit
        Assert.False(tracker.TryClose(TerminalPolicy.ReasonProcessExited, timedOut: false, outputTruncated: true, observedExitCode: -1));
        Assert.False(tracker.TryClose(TerminalPolicy.ReasonClientClosed, timedOut: false, outputTruncated: true, observedExitCode: null));
        Assert.Equal(TerminalPolicy.ReasonOutputLimit, tracker.Reason);
        Assert.True(tracker.Truncated);

        Localization.SetLanguage("zh-CN");
        Assert.Contains("字节上限", TerminalPolicy.GetSessionExitMessage(TerminalPolicy.ReasonOutputLimit));
        Localization.SetLanguage("en");
        Assert.Contains("output byte limit", TerminalPolicy.GetSessionExitMessage(TerminalPolicy.ReasonOutputLimit));

        string closeAuditJson = TerminalAuditLogger.FormatJsonLine(new TerminalAuditEntry
        {
            Utc = new DateTime(2026, 12, 4, 14, 5, 0, DateTimeKind.Utc),
            Event = TerminalAuditLogger.EventWsClose,
            KeyId = "ops-admin",
            RemoteAddress = "127.0.0.1",
            SessionId = "sess_out_cap",
            ExitCode = tracker.ExitCode,
            DurationMs = 120,
            TimedOut = tracker.TimedOut,
            Truncated = tracker.Truncated,
            Reason = tracker.Reason,
        });
        var closeObj = JObject.Parse(closeAuditJson);
        Assert.Equal("ws_close", (string?)closeObj["event"]);
        Assert.Equal("output_limit", (string?)closeObj["reason"]);
        Assert.True((bool)closeObj["truncated"]!);
        Assert.False((bool)closeObj["timed_out"]!);
    }

    // ────────────── 6) 真实跨平台子进程执行：正常退出、输出截断、超时杀进程树、交互会话与 JSONL 审计 ──────────────

    [Fact]
    public void RunnerExec_CapturesStdoutAndExitCode_CrossPlatform()
    {
        var settings = CreateEnabledSettings();
        bool ok = TerminalRunner.TryExecute(settings, "echo sld_exec_ok", 10, out var result, out string err, out _);

        Assert.True(ok, err);
        Assert.NotNull(result);
        Assert.Equal(0, result!.ExitCode);
        Assert.False(result.TimedOut);
        Assert.False(result.Truncated);
        Assert.Contains("sld_exec_ok", result.Stdout);
    }

    [Fact]
    public void RunnerExec_TruncatesLargeOutput_AndFlagsTruncated()
    {
        var settings = CreateEnabledSettings(maxOutputBytes: 24);
        string longText = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        bool ok = TerminalRunner.TryExecute(settings, "echo " + longText, 10, out var result, out string err, out _);

        Assert.True(ok, err);
        Assert.NotNull(result);
        Assert.True(result!.Truncated);
        Assert.False(result.TimedOut);
        Assert.True(Encoding.UTF8.GetByteCount(result.Stdout) <= 24);
    }

    [Fact]
    public void RunnerExec_TimeoutKillsProcessTree_CrossPlatform()
    {
        var settings = CreateEnabledSettings(execTimeoutSeconds: 1);
        string sleepCmd = TerminalPolicy.IsWindowsPlatform()
            ? "powershell -NoLogo -NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 10\""
            : "sleep 10";

        bool ok = TerminalRunner.TryExecute(settings, sleepCmd, 1, out var result, out string err, out _);

        Assert.True(ok, err);
        Assert.NotNull(result);
        Assert.True(result!.TimedOut);
        Assert.True(result.DurationMs < 9000, $"Expected fast kill after 1s timeout, took {result.DurationMs}ms");
    }

    [Fact]
    public void InteractiveProcess_StreamsOutputAndExitsCleanly_CrossPlatform()
    {
        var settings = CreateEnabledSettings();
        var outputChunks = new ConcurrentQueue<string>();
        using var exitedEvent = new ManualResetEventSlim(false);
        int observedExit = -999;

        bool started = TerminalInteractiveProcess.TryStart(
            settings,
            (stream, data, _) =>
            {
                if (stream == "stdout")
                    outputChunks.Enqueue(data);
            },
            code =>
            {
                observedExit = code;
                exitedEvent.Set();
            },
            out var proc,
            out string err,
            out _);

        Assert.True(started, err);
        Assert.NotNull(proc);

        using (proc!)
        {
            Assert.True(proc.TryWriteInput("echo interactive_ping_123\n"));
            Assert.True(proc.TryWriteInput("exit 0\n"));
            Assert.True(exitedEvent.Wait(TimeSpan.FromSeconds(10)), "Interactive shell did not exit in time");
        }

        string combined = string.Concat(outputChunks.ToArray());
        Assert.Contains("interactive_ping_123", combined);
        Assert.Equal(0, observedExit);
    }

    [Fact]
    public void InteractiveProcess_ReachingMaxOutputBytes_EmitsFinalTruncatedChunkAndKillsProcess_CrossPlatform()
    {
        var settings = CreateEnabledSettings(maxOutputBytes: 24);
        var frames = new ConcurrentQueue<(string Data, bool Truncated)>();
        using var limitReachedEvent = new ManualResetEventSlim(false);
        using var exitedEvent = new ManualResetEventSlim(false);

        bool started = TerminalInteractiveProcess.TryStart(
            settings,
            (_, data, truncated) => frames.Enqueue((data, truncated)),
            _ => exitedEvent.Set(),
            out var proc,
            out string err,
            out _,
            onOutputLimitExceeded: () => limitReachedEvent.Set());

        Assert.True(started, err);
        Assert.NotNull(proc);

        using (proc!)
        {
            // 不发送 exit：验证触及输出字节上限后会自动通知 output_limit 并终止 Shell 子进程树
            proc.TryWriteInput("echo 0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ\n");
            Assert.True(limitReachedEvent.Wait(TimeSpan.FromSeconds(10)), "Output limit callback was not triggered");
            Assert.True(exitedEvent.Wait(TimeSpan.FromSeconds(10)), "Interactive shell was not terminated after output_limit");
            Assert.True(proc.OutputTruncated);
        }

        var snapshot = frames.ToArray();
        Assert.NotEmpty(snapshot);
        Assert.True(snapshot[snapshot.Length - 1].Truncated);
        int totalUtf8 = 0;
        foreach (var f in snapshot)
            totalUtf8 += Encoding.UTF8.GetByteCount(f.Data);
        Assert.True(totalUtf8 <= 24);
    }

    [Fact]
    public void AuditLogger_AppendsRedactedJsonLines_NeverWritesSecretKey()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "sld_audit_test_" + Guid.NewGuid().ToString("N"));
        string logPath = Path.Combine(tempDir, "terminal-audit.log");

        try
        {
            Assert.True(TerminalAuditLogger.TryAppendToFile(logPath, new TerminalAuditEntry
            {
                Utc = new DateTime(2026, 12, 4, 13, 0, 0, DateTimeKind.Utc),
                Event = TerminalAuditLogger.EventExec,
                KeyId = "admin-ops",
                RemoteAddress = "127.0.0.1",
                SessionId = null,
                Command = "mysql -u root -psuper_secret_pw --token tok_999",
                ExitCode = 0,
                DurationMs = 37,
                TimedOut = false,
                Truncated = false,
            }, out string? err1), err1);

            Assert.True(TerminalAuditLogger.TryAppendToFile(logPath, new TerminalAuditEntry
            {
                Utc = new DateTime(2026, 12, 4, 13, 0, 5, DateTimeKind.Utc),
                Event = TerminalAuditLogger.EventWsClose,
                KeyId = "sld_live_AccidentalSecretKeyPassedIn",
                RemoteAddress = "10.0.0.5",
                SessionId = "sess01",
                Command = null,
                ExitCode = -1,
                DurationMs = 300000,
                TimedOut = true,
                Truncated = false,
                Reason = TerminalPolicy.ReasonIdleTimeout,
            }, out string? err2), err2);

            string[] lines = File.ReadAllLines(logPath);
            Assert.Equal(2, lines.Length);

            var row1 = JObject.Parse(lines[0]);
            Assert.Equal("exec", (string?)row1["event"]);
            Assert.Equal("admin-ops", (string?)row1["key_id"]);
            Assert.Equal("127.0.0.1", (string?)row1["remote_address"]);
            Assert.Equal("mysql -u root -p*** --token ***", (string?)row1["command"]);
            Assert.Equal(0, (int?)row1["exit_code"]);
            Assert.Equal(37L, (long?)row1["duration_ms"]);
            Assert.False((bool)row1["timed_out"]!);

            var row2 = JObject.Parse(lines[1]);
            Assert.Equal("ws_close", (string?)row2["event"]);
            Assert.Equal("sld_***", (string?)row2["key_id"]);
            Assert.DoesNotContain("AccidentalSecretKeyPassedIn", lines[1]);
            Assert.Equal("sess01", (string?)row2["session_id"]);
            Assert.True((bool)row2["timed_out"]!);
            Assert.Equal("idle_timeout", (string?)row2["reason"]);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static TerminalSettings CreateEnabledSettings(int execTimeoutSeconds = 10, int maxOutputBytes = 1048576) =>
        new TerminalSettings(
            enabled: true,
            shell: "",
            workingDirectory: "",
            execTimeoutSeconds: execTimeoutSeconds,
            idleTimeoutSeconds: 300,
            maxSessionSeconds: 1800,
            maxSessions: 2,
            maxOutputBytes: maxOutputBytes,
            auditLog: "");

    [Theory]
    [InlineData("process_exited", false, 1000)]
    [InlineData("client_closed", false, 1000)]
    [InlineData("server_shutdown", false, 1001)]
    [InlineData("key_invalidated", false, 1008)]
    [InlineData("idle_timeout", true, 4001)]
    [InlineData("max_session_timeout", true, 4002)]
    [InlineData("output_limit", false, 4003)]
    [InlineData("something_else", false, 1000)]
    [InlineData(null, false, 1000)]
    public void SessionWsCloseCode_DistinguishesIdleMaxSessionOutputLimitAndOthers(string? reason, bool timedOut, int expected) =>
        Assert.Equal(expected, TerminalPolicy.GetSessionWsCloseCode(reason, timedOut));
}
