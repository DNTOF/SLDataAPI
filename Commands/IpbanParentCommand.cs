// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;
using System.Text;
using CommandSystem;
using SLDataAPI.Auth;

namespace SLDataAPI.Commands;

/// <summary>sldataapi ipban …（鉴权暴力破解自动封禁 IP 管理；仅限服务器本地控制台）</summary>
public sealed class IpbanParentCommand : ParentCommand
{
    public IpbanParentCommand() => LoadGeneratedCommands();

    public override string Command => "ipban";
    public override string[] Aliases => new[] { "ipbans", "banip" };
    public override string Description => "鉴权自动封禁 IP 管理（list / unban / clear），仅限服务器本地控制台";

    public override void LoadGeneratedCommands()
    {
        RegisterCommand(new IpbanListCommand());
        RegisterCommand(new IpbanUnbanCommand());
        RegisterCommand(new IpbanClearCommand());
    }

    protected override bool ExecuteParent(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (IpbanCommandGuard.Reject(sender, out response))
            return false;
        response = "用法:\n" +
                   "  sldataapi ipban list\n" +
                   "  sldataapi ipban unban <ip>\n" +
                   "  sldataapi ipban clear";
        return false;
    }
}

internal static class IpbanCommandGuard
{
    public static bool Reject(ICommandSender sender, out string response)
    {
        if (ApikeyConsoleGuardLogic.Reject(sender is ServerConsoleSender, out string guardErr))
        {
            response = guardErr.Replace("sldataapi apikey", "sldataapi ipban");
            return true;
        }
        response = "";
        return false;
    }
}

public sealed class IpbanListCommand : ICommand
{
    public string Command => "list";
    public string[] Aliases => new[] { "ls" };
    public string Description => "列出所有因鉴权暴力破解被封禁的 IP";

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (IpbanCommandGuard.Reject(sender, out response))
            return false;

        var list = IpBanService.ListBans();
        if (list.Count == 0)
        {
            response = "当前没有被封禁的 IP。";
            return true;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"当前共封禁 {list.Count} 个 IP：");
        foreach (var b in list)
        {
            string utc = b.BannedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
            sb.AppendLine($"- ip={b.Ip}  banned_at={utc}  hits={b.HitCount}");
        }
        response = sb.ToString();
        return true;
    }
}

public sealed class IpbanUnbanCommand : ICommand, IUsageProvider
{
    public string Command => "unban";
    public string[] Aliases => new[] { "remove", "rm", "del" };
    public string Description => "解封指定 IP 并清空其失败计数与锁定状态";
    public string[] Usage => new[] { "<ip>" };

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (IpbanCommandGuard.Reject(sender, out response))
            return false;

        if (arguments.Count < 1 || string.IsNullOrWhiteSpace(arguments.Array![arguments.Offset]))
        {
            response = "用法: sldataapi ipban unban <ip>";
            return false;
        }

        string rawIp = arguments.Array![arguments.Offset]!.Trim();
        if (IpBanPolicy.IsLoopback(rawIp))
        {
            IpBanService.Unban(rawIp, out _);
            response = $"地址 {rawIp} 为环回地址，受环回保护永不会被自动封禁（已顺带清理其临时锁定状态）。";
            return true;
        }

        if (!IpBanPolicy.TryNormalizeBanKey(rawIp, out _))
        {
            response = $"IP 地址或 IPv6 /64 前缀格式无效: {rawIp}";
            return false;
        }

        bool removed = IpBanService.Unban(rawIp, out string? normalized);
        string displayIp = normalized ?? rawIp;
        if (!removed)
        {
            response = $"IP {displayIp} 当前不在封禁列表中（已清理其失败计数与临时锁定状态）。";
            return true;
        }

        Log.Info($"本地控制台已解封 IP: {displayIp}");
        response = $"已解封 IP: {displayIp}（失败计数与临时锁定状态已清空）。";
        return true;
    }
}

public sealed class IpbanClearCommand : ICommand
{
    public string Command => "clear";
    public string[] Aliases => new[] { "clear-all", "flush" };
    public string Description => "清空全部被封禁的 IP 及失败/锁定状态";

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (IpbanCommandGuard.Reject(sender, out response))
            return false;

        int removed = IpBanService.ClearAll();
        Log.Info($"本地控制台已清空 IP 封禁列表（共解封 {removed} 个 IP）。");
        response = removed == 0
            ? "封禁列表本为空（已清理所有失败计数与临时锁定状态）。"
            : $"已解封全部 {removed} 个 IP，并清空所有失败计数与临时锁定状态。";
        return true;
    }
}
