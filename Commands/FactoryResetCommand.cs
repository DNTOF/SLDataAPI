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
/// sldataapi reset（兼容别名 factory-reset）：仅限服务器本地控制台（ServerConsoleSender），
/// 双步确认后清空 SLDataAPI 配置与数据（含 root Key、ip-bans.json、TLS 证书与插件 config.yml），
/// 保留控制、终端与危险区审计日志以及录音、回放与已安装游戏插件，然后自动重启游戏服务器。
/// 不提供任何 HTTP / WS 端点。
/// </summary>
public sealed class FactoryResetCommand : ICommand, IUsageProvider
{
    private static readonly FactoryResetConfirmationGate ConfirmationGate = new FactoryResetConfirmationGate();

    public string Command => "reset";
    public string[] Aliases => new[] { "factory-reset", "factoryreset" };
    public string Description => "清空 SLDataAPI 数据与配置（保留审计日志、录音与回放）并重启服务器，仅限本地控制台确认";
    public string[] Usage => new[] { "[<code>]" };

    internal static void ClearPendingConfirmation() => ConfirmationGate.Clear();

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (ApikeyConsoleGuardLogic.Reject(sender is ServerConsoleSender, out string guardErr))
        {
            response = guardErr.Replace("sldataapi apikey", "sldataapi reset");
            return false;
        }

        string[] argList = new string[arguments.Count];
        for (int i = 0; i < arguments.Count; i++)
            argList[i] = arguments.Array![arguments.Offset + i] ?? "";

        FactoryResetParsedArgs parsed = FactoryResetPlan.ParseCommandArgs(argList);
        switch (parsed.Action)
        {
            case FactoryResetCommandAction.Begin:
                return BeginReset(out response);

            case FactoryResetCommandAction.ConfirmShort:
                return ConfirmReset(parsed.Code, requireKeyword: false, keyword: null, out response);

            case FactoryResetCommandAction.ConfirmLegacy:
                return ConfirmReset(parsed.Code, requireKeyword: true, keyword: parsed.Keyword, out response);

            default:
                response = "用法:\n  sldataapi reset\n  sldataapi reset <code>\n（兼容旧版：sldataapi factory-reset [<code> | confirm <code> ERASE]）";
                return false;
        }
    }

    private static bool BeginReset(out string response)
    {
        FactoryResetPlanResult plan = BuildCurrentPlan();
        FactoryResetChallenge challenge = ConfirmationGate.IssueChallenge();

        var sb = new StringBuilder();
        sb.AppendLine("========== SLDataAPI 重置预检（尚未删除任何文件） ==========");
        sb.AppendLine($"将删除的文件（共 {plan.DeleteFiles.Count} 个）：");
        if (plan.DeleteFiles.Count == 0)
            sb.AppendLine("  (无)");
        else
        {
            foreach (string f in plan.DeleteFiles)
                sb.AppendLine("  [DEL]  " + f);
        }

        sb.AppendLine($"将保留的审计日志（共 {plan.KeepFiles.Count} 个，录音/回放/已安装插件一并保留）：");
        if (plan.KeepFiles.Count == 0)
            sb.AppendLine("  (无)");
        else
        {
            foreach (string f in plan.KeepFiles)
                sb.AppendLine("  [KEEP] " + f);
        }

        sb.AppendLine();
        sb.AppendLine("确认后将立即清空上述文件（含 apikey.config 与 root Key、ip-bans.json、TLS 证书与密码、插件 config.yml），并自动重启服务器。");
        sb.AppendLine($"输入 sldataapi reset {challenge.Code} 确认重置（120 秒内有效）");
        response = sb.ToString();
        return true;
    }

    private static bool ConfirmReset(string code, bool requireKeyword, string? keyword, out string response)
    {
        bool ok = requireKeyword
            ? ConfirmationGate.TryConsume(code, keyword, out string errCode, out string errMsg)
            : ConfirmationGate.TryConsume(code, out errCode, out errMsg);
        if (!ok)
        {
            response = $"重置已拒绝 [{errCode}]: {errMsg}";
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

        // 先停止后台写状态的服务并清空内存封禁状态，避免文件删除后又立即被后台任务写回
        try { WsTerminalService.ShutdownAll(); } catch { /* ignore */ }
        try { TerminalService.Shutdown(); } catch { /* ignore */ }
        try { DangerUploadCleanupService.Stop(); } catch { /* ignore */ }
        try { DangerAuditService.Shutdown(); } catch { /* ignore */ }
        try { WsControlService.ShutdownAll(); } catch { /* ignore */ }
        try { ControlController.ClearFileUploads(); } catch { /* ignore */ }
        try { ControlController.ClearPluginStaged(); } catch { /* ignore */ }
        try { UpdateChecker.Stop(); } catch { /* ignore */ }
        try { LogUsageService.Stop(); } catch { /* ignore */ }
        try { RecordingUsageService.Stop(); } catch { /* ignore */ }
        try { IpBanService.ResetForFactoryReset(); } catch { /* ignore */ }

        FactoryResetPlan.ExecutePlan(plan, out List<string> deleted, out List<string> failed);

        Log.Warn($"本地控制台已执行重置：已删除 {deleted.Count} 个文件，失败 {failed.Count} 个，保留 {plan.KeepFiles.Count} 个审计文件；即将重启服务器。");

        var sb = new StringBuilder();
        sb.AppendLine($"SLDataAPI 重置已完成：已删除 {deleted.Count} 个文件，保留 {plan.KeepFiles.Count} 个审计日志。");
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
            Log.Error($"重置触发服务器重启失败: {ex}");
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

        // 仅保留三类审计日志（控制 / 终端 / 危险区），绝不把 AuditFileGuard 中的 ip-bans.json / SLDataAPI.dll 等混入 KeepFiles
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

        var protectedUserDataDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(SLDataAPI.Voice.VoiceRecorder.EffectiveDir))
            protectedUserDataDirs.Add(SLDataAPI.Voice.VoiceRecorder.EffectiveDir);
        if (!string.IsNullOrWhiteSpace(SLDataAPI.Replay.ReplayRecorder.EffectiveDir))
            protectedUserDataDirs.Add(SLDataAPI.Replay.ReplayRecorder.EffectiveDir);

        var extraDelete = new List<string>();
        if (!string.IsNullOrWhiteSpace(IpBanService.FilePath))
        {
            extraDelete.Add(IpBanService.FilePath);
            extraDelete.Add(IpBanService.FilePath + ".tmp");
        }

        // 录音与回放目录属于用户数据，出厂重置原样保留；danger-plugin-staging 与 ip-bans.json 属于插件状态，随重置清空
        return FactoryResetPlan.ScanDirectories(
            dirs,
            protectedAudit,
            pluginConfigPath,
            protectedUserDataDirs,
            extraDelete);
    }
}
