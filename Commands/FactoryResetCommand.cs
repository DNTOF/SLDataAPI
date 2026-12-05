// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CommandSystem;
using LabApi.Features.Wrappers;
using LabApi.Loader;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using SLDataAPI.Services;

namespace SLDataAPI.Commands;

/// <summary>
/// sldataapi factory-reset：仅限服务器本地控制台（ServerConsoleSender），双步确认后清空 SLDataAPI 配置与数据
/// （含 root Key、TLS 证书与插件 config.yml），保留控制、终端与危险区审计日志，然后自动重启游戏服务器。
/// 不提供任何 HTTP / WS 端点。
/// </summary>
public sealed class FactoryResetCommand : ICommand, IUsageProvider
{
    private static readonly FactoryResetConfirmationGate ConfirmationGate = new FactoryResetConfirmationGate();

    public string Command => "factory-reset";
    public string[] Aliases => new[] { "factoryreset" };
    public string Description => "清空 SLDataAPI 数据与配置（保留审计日志）并重启服务器，仅限本地控制台双步确认";
    public string[] Usage => new[] { "[confirm <code> ERASE]" };

    internal static void ClearPendingConfirmation() => ConfirmationGate.Clear();

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (ApikeyConsoleGuardLogic.Reject(sender is ServerConsoleSender, out string guardErr))
        {
            response = guardErr.Replace("sldataapi apikey", "sldataapi factory-reset");
            return false;
        }

        if (arguments.Count == 0)
            return BeginReset(out response);

        string sub = arguments.Array![arguments.Offset] ?? "";
        if (string.Equals(sub, "confirm", StringComparison.OrdinalIgnoreCase))
        {
            if (arguments.Count < 3)
            {
                response = "用法: sldataapi factory-reset confirm <code> ERASE\n必须提供第 1 步生成的 6 位确认码与大写 ERASE；未删除任何文件。";
                return false;
            }
            string code = arguments.Array![arguments.Offset + 1] ?? "";
            string keyword = arguments.Array![arguments.Offset + 2] ?? "";
            return ConfirmReset(code, keyword, out response);
        }

        response = "用法:\n  sldataapi factory-reset\n  sldataapi factory-reset confirm <code> ERASE";
        return false;
    }

    private static bool BeginReset(out string response)
    {
        FactoryResetPlanResult plan = BuildCurrentPlan();
        FactoryResetChallenge challenge = ConfirmationGate.IssueChallenge();

        var sb = new StringBuilder();
        sb.AppendLine("========== SLDataAPI 出厂重置预检（尚未删除任何文件） ==========");
        sb.AppendLine($"将删除的文件（共 {plan.DeleteFiles.Count} 个）：");
        if (plan.DeleteFiles.Count == 0)
            sb.AppendLine("  (无)");
        else
        {
            foreach (string f in plan.DeleteFiles)
                sb.AppendLine("  [DEL]  " + f);
        }

        sb.AppendLine($"将保留的审计日志（共 {plan.KeepFiles.Count} 个）：");
        if (plan.KeepFiles.Count == 0)
            sb.AppendLine("  (无)");
        else
        {
            foreach (string f in plan.KeepFiles)
                sb.AppendLine("  [KEEP] " + f);
        }

        sb.AppendLine();
        sb.AppendLine("确认执行后将立即清空上述文件（含 apikey.config 与 root Key、TLS 证书与密码、插件 config.yml），并自动重启服务器。");
        sb.AppendLine($"本次 6 位确认码：{challenge.Code}（120 秒内有效，截止 {challenge.ExpiresUtc:HH:mm:ss} UTC）");
        sb.AppendLine($"确认命令：sldataapi factory-reset confirm {challenge.Code} ERASE");
        response = sb.ToString();
        return true;
    }

    private static bool ConfirmReset(string code, string keyword, out string response)
    {
        if (!ConfirmationGate.TryConsume(code, keyword, out string errCode, out string errMsg))
        {
            response = $"出厂重置已拒绝 [{errCode}]: {errMsg}";
            return false;
        }

        FactoryResetPlanResult plan = BuildCurrentPlan();

        // 审计日志会被保留：在清空前记录一条本地控制台出厂重置条目（actor = console，无远端 IP）
        try
        {
            ControlLogService.Record("console:sldataapi factory-reset", "", true,
                $"factory-reset confirmed on local console: delete {plan.DeleteFiles.Count} files, keep {plan.KeepFiles.Count} audit files",
                actor: "console", ip: "");
        }
        catch { /* 审计写入失败不阻断出厂重置 */ }

        // 先停止后台写状态的服务，避免文件删除后又立即被后台任务写回
        try { WsTerminalService.ShutdownAll(); } catch { /* ignore */ }
        try { TerminalService.Shutdown(); } catch { /* ignore */ }
        try { DangerUploadCleanupService.Stop(); } catch { /* ignore */ }
        try { DangerAuditService.Shutdown(); } catch { /* ignore */ }
        try { WsControlService.ShutdownAll(); } catch { /* ignore */ }
        try { ControlController.ClearFileUploads(); } catch { /* ignore */ }
        try { ControlController.ClearPluginStaged(); } catch { /* ignore */ }
        try { UpdateChecker.Stop(); } catch { /* ignore */ }
        try { LogUsageService.Stop(); } catch { /* ignore */ }

        FactoryResetPlan.ExecutePlan(plan, out List<string> deleted, out List<string> failed);

        Log.Warn($"[SLDataAPI] 本地控制台已执行 factory-reset：已删除 {deleted.Count} 个文件，失败 {failed.Count} 个，保留 {plan.KeepFiles.Count} 个审计文件；即将重启服务器。");

        var sb = new StringBuilder();
        sb.AppendLine($"SLDataAPI 出厂重置已完成：已删除 {deleted.Count} 个文件，保留 {plan.KeepFiles.Count} 个审计日志。");
        if (failed.Count > 0)
        {
            sb.AppendLine($"以下 {failed.Count} 个文件未能删除：");
            foreach (string fail in failed)
                sb.AppendLine("  [FAIL] " + fail);
        }
        sb.AppendLine("正在触发服务器重启（LabAPI Server.Restart）...");

        try
        {
            Server.Restart();
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] factory-reset 触发服务器重启失败: {ex}");
            sb.AppendLine($"警告：自动重启调用异常（{ex.Message}），请手动重启服务器。");
        }

        response = sb.ToString();
        return true;
    }

    private static FactoryResetPlanResult BuildCurrentPlan()
    {
        var dirs = new List<string>();
        string? pluginConfigPath = null;

        try
        {
            var plugin = Plugin.Instance;
            if (plugin != null)
            {
                pluginConfigPath = ConfigurationLoader.GetConfigPath(plugin, plugin.ConfigFileName);
                string? cfgDir = string.IsNullOrEmpty(pluginConfigPath) ? null : Path.GetDirectoryName(pluginConfigPath);
                if (!string.IsNullOrWhiteSpace(cfgDir))
                    dirs.Add(cfgDir!);
            }
        }
        catch
        {
            // 路径解析失败时回退 ApiKeyService.ConfigDirectory
        }

        if (!string.IsNullOrWhiteSpace(ApiKeyService.ConfigDirectory))
            dirs.Add(ApiKeyService.ConfigDirectory);

        // 注意：不额外扫描 %AppData%\SCP Secret Laboratory\SLDataAPI 等共享回退目录——
        // 同一台机器上的其他服务器实例可能共用该目录；仅当本实例实际使用它（ApiKeyService.ConfigDirectory 解析到它）时才会被纳入。

        var protectedAudit = new List<string>();
        if (!string.IsNullOrWhiteSpace(ControlLogService.FilePath))
            protectedAudit.Add(ControlLogService.FilePath);

        string termAuditPath = TerminalService.CurrentSettings.AuditLogPath;
        if (string.IsNullOrWhiteSpace(termAuditPath))
        {
            var cfg = Plugin.Instance?.Config;
            termAuditPath = TerminalPolicy.ResolveAuditLogPath(cfg?.TerminalAuditLog, ApiKeyService.ConfigDirectory);
        }
        if (!string.IsNullOrWhiteSpace(termAuditPath))
            protectedAudit.Add(termAuditPath);

        string dangerAuditPath = DangerAuditService.FilePath;
        if (string.IsNullOrWhiteSpace(dangerAuditPath))
        {
            var cfg = Plugin.Instance?.Config;
            dangerAuditPath = DangerAuditStore.ResolveLogPath(cfg?.DangerAuditLog, ApiKeyService.ConfigDirectory);
        }
        if (!string.IsNullOrWhiteSpace(dangerAuditPath))
            protectedAudit.Add(dangerAuditPath);

        foreach (string reg in AuditFileGuard.GetRegisteredPaths())
            protectedAudit.Add(reg);

        var protectedUserDataDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(SLDataAPI.Voice.VoiceRecorder.EffectiveDir))
            protectedUserDataDirs.Add(SLDataAPI.Voice.VoiceRecorder.EffectiveDir);
        if (!string.IsNullOrWhiteSpace(SLDataAPI.Replay.ReplayRecorder.EffectiveDir))
            protectedUserDataDirs.Add(SLDataAPI.Replay.ReplayRecorder.EffectiveDir);

        // 录音与回放目录属于用户数据，出厂重置原样保留；danger-plugin-staging 属于插件数据，正常随配置目录清空
        return FactoryResetPlan.ScanDirectories(
            dirs,
            protectedAudit,
            pluginConfigPath,
            protectedUserDataDirs);
    }
}
