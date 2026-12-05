// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using CommandSystem;
using SLDataAPI.Auth;

namespace SLDataAPI.Commands;

/// <summary>
/// sldataapi apikey create-root [note]：仅限服务器本地控制台，创建唯一且永久锁定的 root API Key。
/// 明文经与 create 相同的一次性文件机制交付，绝不写入命令 response 或日志。
/// </summary>
public sealed class ApikeyCreateRootCommand : ICommand, IUsageProvider
{
    public string Command => "create-root";
    public string[] Aliases => Array.Empty<string>();
    public string Description => "创建唯一 root API Key（永久锁定，仅限本地控制台，明文写入一次性文件）";
    public string[] Usage => new[] { "[note]" };

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (ApikeyCommandGuard.Reject(sender, out response))
            return false;

        string note = arguments.Count >= 1
            ? string.Join(" ", arguments.Array!, arguments.Offset, arguments.Count)
            : "";

        if (!ApiKeyService.TryCreateRoot(note, out string plaintext, out string error, out string errorCode))
        {
            response = string.IsNullOrEmpty(errorCode)
                ? "创建失败: " + error
                : $"创建失败 [{errorCode}]: {error}";
            return false;
        }

        string configDir = ApiKeyService.ConfigDirectory;
        bool wrote = ApiKeyCreateDelivery.TryWriteOnceFile(
            configDir, RootKeyPolicy.RootKeyId, plaintext, out string filePath, out string writeError);

        if (Plugin.Instance?.Config.ApikeyCopyToClipboard == true)
            ApiKeyClipboard.TryCopyInBackground(plaintext);
        Log.Debug("[SLDataAPI] 已尽力收紧一次性 root Key 文件权限（失败不影响创建）");

        if (!wrote)
        {
            response = (string.IsNullOrEmpty(writeError)
                ? "已创建 root Key，但一次性文件写入失败。"
                : writeError) + " root Key 已永久锁定，如需重置请执行 sldataapi factory-reset。";
            Log.Info("[SLDataAPI] 已创建 root API Key id=root template=root（一次性文件写入失败）");
            return false;
        }

        response = ApiKeyCreateDelivery.FormatConsoleResponse(filePath);
        ApiKeyCreateDelivery.ScheduleAutoDelete(filePath, result =>
        {
            if (result.Deleted)
                Log.Info($"[SLDataAPI] 已自动删除一次性 API Key 文件：{result.FilePath}");
            else
                Log.Info($"[SLDataAPI] 自动删除一次性 API Key 文件失败：{result.FilePath}" +
                         (string.IsNullOrEmpty(result.Error) ? "" : $" ({result.Error})"));
        });
        Log.Info("[SLDataAPI] 已创建唯一 root API Key id=root template=root（明文已写入一次性文件，5 分钟后自动删除；永久锁定，不可吊销）");
        return true;
    }
}
