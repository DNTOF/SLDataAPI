// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using CommandSystem;
using SLDataAPI.Services;

namespace SLDataAPI.Commands;

/// <summary>
/// sldataapi setting [fetch|force]：从 GitHub Releases 后台拉取或更新当前平台的 Setting 配置助手（仅本地控制台）。
/// </summary>
public sealed class SettingCommand : ICommand, IUsageProvider
{
    public string Command => "setting";
    public string[] Aliases => new[] { "config-tool" };
    public string Description => "从 GitHub Releases 后台拉取或更新当前平台的 Setting 配置助手（仅本地控制台）";
    public string[] Usage => new[] { "[fetch|force]" };

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (CertCommandGuard.Reject(sender, out response))
            return false;

        bool isForce = false;
        if (arguments.Count == 1)
        {
            string action = (arguments.Array![arguments.Offset] ?? "").Trim();
            if (string.Equals(action, "force", StringComparison.OrdinalIgnoreCase))
            {
                isForce = true;
            }
            else if (!string.Equals(action, "fetch", StringComparison.OrdinalIgnoreCase))
            {
                response = "用法: sldataapi setting [fetch|force]";
                return false;
            }
        }
        else if (arguments.Count > 1)
        {
            response = "用法: sldataapi setting [fetch|force]";
            return false;
        }

        string? configDir = Plugin.Instance?.ConfigDir;
        if (string.IsNullOrWhiteSpace(configDir))
        {
            response = "当前配置目录尚未就绪，无法启动 Setting 配置助手拉取任务。";
            return false;
        }

        bool started = SettingToolFetcher.StartBackgroundFetch(
            configDir,
            warnLog: msg => Log.Warn(msg),
            infoLog: msg => Log.Info(msg),
            debugLog: msg => Log.Debug(msg),
            force: isForce);

        if (!started)
        {
            response = "Setting 配置助手拉取任务正在后台执行中，请勿重复触发，稍后查看控制台日志。";
            return false;
        }

        response = isForce
            ? $"已在后台启动 Setting 配置助手强制拉取任务（目标目录: {configDir}），请稍后查看控制台日志。"
            : $"已在后台启动 Setting 配置助手拉取/检查任务（目标目录: {configDir}），请稍后查看控制台日志。";
        return true;
    }
}
