// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using SLDataAPI.Control;
using SLDataAPI.Services;

namespace SLDataAPI.Module.DangerZone;

/// <summary>
/// 文件管理端点处理器（/control/files/{list|read|write|stat|read_chunk|write_chunk}），
/// 与 FileRoot 沙箱（含 symlink/junction 拒绝）、ACL（/control/files/ 前缀）及审计联动。
/// </summary>
internal static class FileManagementControlHandlers
{
    private static readonly FileUploadSessions FileUploads = new(FileService.MaxWriteBytesLimit);

    /// <summary>插件停用或模块卸载时清空未完成的分块上传（内存态）。</summary>
    public static void ClearFileUploads() => FileUploads.Clear();

    public static (int, string) FilesAction(string body, string kind)
    {
        var req = ControlController.ParseJsonPublic<FilesRequest>(body);
        string root = Plugin.Instance?.Config.FileRoot ?? "";
        if (!FileService.IsEnabled(root))
            return (404, ControlController.FormatJson(false, Localization.FileRootNotConfigured, code: Localization.CodeServiceUnavailable));

        try
        {
            object data = kind switch
            {
                "list" => FileService.List(root, req?.path ?? ""),
                "read" => FileService.Read(root, req?.path ?? ""),
                "write" => FileService.Write(root, req?.path ?? "", req?.content ?? ""),
                _ => throw new InvalidOperationException(Localization.T("未知文件操作", "Unknown file operation"))
            };
            return (200, ControlController.FormatJson(true, "ok", data));
        }
        catch (ProtectedAuditFileException ex)
        {
            return (403, ControlController.FormatJson(false, ex.Message, code: Localization.CodeForbidden));
        }
        catch (Exception ex)
        {
            return (400, ControlController.FormatJson(false, ex.Message));
        }
    }

    public static (int, string) FilesChunkAction(string body, string kind, string? actor)
    {
        if (Plugin.Instance?.Config.FileRootWs != true)
            return (404, ControlController.FormatJson(false, Localization.T("功能未开启（config: file_root_ws: false）",
                    "Feature is disabled (config: file_root_ws: false)"), code: Localization.CodeNotFound));

        string root = Plugin.Instance?.Config.FileRoot ?? "";
        if (!FileService.IsEnabled(root))
            return (404, ControlController.FormatJson(false, Localization.FileRootNotConfigured, code: Localization.CodeServiceUnavailable));

        JObject req;
        try { req = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body); }
        catch
        {
            return (400, ControlController.FormatJson(false, Localization.T("请求体不是合法 JSON 对象", "Request body is not a valid JSON object"),
                code: Localization.CodeInvalidArgument));
        }
        string relPath = req["path"]?.ToString() ?? "";
        string who = actor ?? "";

        try
        {
            switch (kind)
            {
                case "stat":
                    return (200, ControlController.FormatJson(true, "ok", FileService.Stat(root, relPath)));

                case "read_chunk":
                {
                    long offset = req["offset"]?.Value<long?>() ?? 0;
                    int length = req["length"]?.Value<int?>() ?? FileService.DefaultChunkBytes;
                    return (200, ControlController.FormatJson(true, "ok", FileService.ReadChunk(root, relPath, offset, length)));
                }

                case "write_chunk":
                {
                    string action = (req["action"]?.ToString() ?? "append").Trim().ToLowerInvariant();
                    string uploadId = req["upload_id"]?.ToString() ?? "";

                    if (action == "abort")
                    {
                        bool removed = FileUploads.Abort(uploadId, who);
                        return (200, ControlController.FormatJson(true, removed
                            ? Localization.T("已取消上传", "Upload cancelled")
                            : Localization.T("会话不存在或已过期", "Session does not exist or has expired"),
                        new Dictionary<string, object?> { ["upload_id"] = uploadId, ["aborted"] = removed }));
                    }
                    if (action != "append")
                        return (400, ControlController.FormatJson(false, Localization.F("未知 action: {0}（支持 append / abort）",
                        "Unknown action: {0} (supported: append / abort)", action), code: Localization.CodeInvalidArgument));

                    long offset = req["offset"]?.Value<long?>() ?? 0;
                    bool final = req["final"]?.Value<bool?>() ?? false;
                    string? sha = req["sha256"]?.ToString();
                    byte[] chunk;
                    try { chunk = Convert.FromBase64String(req["data"]?.ToString() ?? ""); }
                    catch
                    {
                        return (400, ControlController.FormatJson(false, Localization.T("data 不是合法 base64", "data is not valid base64"),
                            code: Localization.CodeInvalidArgument));
                    }

                    if (string.IsNullOrEmpty(uploadId))
                    {
                        if (offset != 0)
                            return (400, ControlController.FormatJson(false, Localization.T("新上传必须从 offset 0 开始（或携带 upload_id 续传）",
                                "A new upload must start at offset 0 (or include upload_id to resume)"),
                                code: Localization.CodeInvalidArgument));
                        FileService.PreflightWrite(root, relPath); // 开会话前就跑完全部写入防线，越界/受保护路径立即拒绝
                        uploadId = FileUploads.Begin(who, relPath);
                    }

                    long received = FileUploads.Append(uploadId, who, relPath, offset, chunk);
                    if (!final)
                        return (200, ControlController.FormatJson(true, "ok", new Dictionary<string, object?> { ["upload_id"] = uploadId, ["received"] = received, ["committed"] = false }));

                    byte[] all = FileUploads.Complete(uploadId, who, relPath, sha);
                    object written = FileService.WriteBytes(root, relPath, all);
                    return (200, ControlController.FormatJson(true, Localization.T("已写入", "Written"),
                        new Dictionary<string, object?> { ["upload_id"] = uploadId, ["received"] = received, ["committed"] = true, ["file"] = written }));
                }

                default:
                    return (400, ControlController.FormatJson(false, Localization.T("未知文件操作", "Unknown file operation"), code: Localization.CodeInvalidArgument));
            }
        }
        catch (ProtectedAuditFileException ex)
        {
            return (403, ControlController.FormatJson(false, ex.Message, code: Localization.CodeForbidden));
        }
        catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException ||
                                   ex is UnauthorizedAccessException || ex is FormatException || ex is OverflowException)
        {
            return (400, ControlController.FormatJson(false, ex.Message));
        }
    }
}

/// <summary>POST /control/files/list|read|write —— 文件管理。</summary>
internal sealed class FilesRequest
{
    /// <summary>相对 FileRoot 的路径；空 = 根目录。list/read/write 通用。</summary>
    public string path { get; set; } = "";

    /// <summary>write 用：要写入的内容。</summary>
    public string content { get; set; } = "";
}
