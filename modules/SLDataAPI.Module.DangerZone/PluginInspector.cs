// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>危险区插件检查结果（仅解析元数据与字节特征，绝不加载或执行 DLL）。</summary>
public sealed class PluginInspectResult
{
    public string UploadId { get; set; } = "";
    public string? FileName { get; set; }
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string AssemblyName { get; set; } = "";
    public string Version { get; set; } = "";
    public string? PublicKeyToken { get; set; }
    public string StrongName { get; set; } = PluginInspector.StrongNameUnsigned;
    public string Framework { get; set; } = PluginInspector.FrameworkUnknown;
    public string? Target { get; set; }
    public string? TargetDir { get; set; }
    public string? TargetPath { get; set; }
    public bool Exists { get; set; }
    public bool OverwriteRequired { get; set; }
    public string? ExistingSha256 { get; set; }
    public bool ExiledInstalled { get; set; }
    public bool SelfOverwrite { get; set; }
    public bool Installable { get; set; }
    public IReadOnlyList<string> Blockers { get; set; } = Array.Empty<string>();
    public bool RestartNeeded { get; set; } = true;

    public JObject ToJObject() => new JObject
    {
        ["upload_id"] = UploadId,
        ["file_name"] = FileName == null ? JValue.CreateNull() : new JValue(FileName),
        ["size_bytes"] = SizeBytes,
        ["sha256"] = Sha256,
        ["assembly_name"] = AssemblyName,
        ["version"] = Version,
        ["public_key_token"] = PublicKeyToken == null ? JValue.CreateNull() : new JValue(PublicKeyToken),
        ["strong_name"] = StrongName,
        ["framework"] = Framework,
        ["target"] = Target == null ? JValue.CreateNull() : new JValue(Target),
        ["target_dir"] = TargetDir == null ? JValue.CreateNull() : new JValue(TargetDir),
        ["target_path"] = TargetPath == null ? JValue.CreateNull() : new JValue(TargetPath),
        ["exists"] = Exists,
        ["overwrite_required"] = OverwriteRequired,
        ["existing_sha256"] = ExistingSha256 == null ? JValue.CreateNull() : new JValue(ExistingSha256),
        ["exiled_installed"] = ExiledInstalled,
        ["self_overwrite"] = SelfOverwrite,
        ["installable"] = Installable,
        ["blockers"] = new JArray(Blockers),
        ["restart_needed"] = RestartNeeded,
    };
}

/// <summary>危险区插件安装成功后的结构化摘要（用于构造响应与显式审计记录）。</summary>
public sealed class PluginInstallOutcome
{
    public string UploadId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Framework { get; set; } = PluginInspector.FrameworkUnknown;
    public string Target { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public bool Overwrite { get; set; }
    public bool Replaced { get; set; }
    public string? ReplacedSha256 { get; set; }
    public bool RestartRequested { get; set; }
    public bool RestartScheduled { get; set; }
    public int? RestartInSeconds { get; set; }
    public string Note { get; set; } = "";

    public JObject ToResponseData() => new JObject
    {
        ["installed"] = true,
        ["name"] = Name,
        ["version"] = Version,
        ["framework"] = Framework,
        ["target"] = Target,
        ["target_path"] = TargetPath,
        ["sha256"] = Sha256,
        ["size_bytes"] = SizeBytes,
        ["replaced"] = Replaced,
        ["replaced_sha256"] = ReplacedSha256 == null ? JValue.CreateNull() : new JValue(ReplacedSha256),
        ["restart_needed"] = true,
        ["restart_scheduled"] = RestartScheduled,
        ["restart_in_seconds"] = RestartInSeconds.HasValue ? new JValue(RestartInSeconds.Value) : JValue.CreateNull(),
        ["note"] = Note,
    };
}

/// <summary>危险区插件操作统一结果封装（纯逻辑，无 Unity / LabAPI 依赖）。</summary>
public sealed class PluginOperationResult
{
    public int Status { get; }
    public bool Success { get; }
    public string Message { get; }
    public string? Code { get; }
    public object? Data { get; }
    public PluginInspectResult? Inspect { get; }
    public PluginInstallOutcome? Install { get; }

    private PluginOperationResult(
        int status,
        bool success,
        string message,
        string? code,
        object? data,
        PluginInspectResult? inspect = null,
        PluginInstallOutcome? install = null)
    {
        Status = status;
        Success = success;
        Message = message;
        Code = code;
        Data = data;
        Inspect = inspect;
        Install = install;
    }

    public static PluginOperationResult Ok(
        object? data,
        string message = "ok",
        PluginInspectResult? inspect = null,
        PluginInstallOutcome? install = null) =>
        new PluginOperationResult(200, true, message, null, data, inspect, install);

    public static PluginOperationResult Fail(
        int status,
        string message,
        string code,
        object? data = null,
        PluginInspectResult? inspect = null) =>
        new PluginOperationResult(status, false, ErrorMessageSanitizer.SanitizeForClient(message), code, data, inspect, null);

    public static PluginOperationResult FromDangerFileResult(DangerFileResult res) =>
        new PluginOperationResult(res.Status, res.Success, res.Message, res.Code, res.Data);
}

/// <summary>
/// 危险区插件上传、框架启发式探测、合法性检查、原子安装与暂存清理的纯逻辑实现
/// （无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 策略：
///   - 任何合法 .NET DLL 均可由 root 安装（不强制签名；<c>strong_name</c> 仅作信息展示，永不阻断）；
///   - 暂存路径固定为 <c>&lt;configDir&gt;/danger-plugin-staging/&lt;upload_id&gt;.dll</c>，客户端永不提供路径；
///   - 检查阶段仅使用 <see cref="AssemblyName.GetAssemblyName(string)"/> 与字节扫描，绝不加载或执行 DLL；
///   - 禁止覆盖 SLDataAPI 自身（按程序集名或目标文件名均拦）；
///   - 安装后需重启服务器生效，绝不自动重启；请求重启时必须精确提供 <c>confirm: "RESTART"</c>。
/// </summary>
public static class PluginInspector
{
    public const string StagingDirName = "danger-plugin-staging";
    public const string FrameworkLabApi = "labapi";
    public const string FrameworkExiled = "exiled";
    public const string FrameworkUnknown = "unknown";

    public const string StrongNameVerified = "verified";
    public const string StrongNameInvalid = "invalid";
    public const string StrongNameUnsigned = "unsigned";
    public const string StrongNameUnavailable = "unavailable";

    public const string SelfAssemblyName = "SLDataAPI";
    public const string SelfFileName = "SLDataAPI.dll";
    public const string SelfModulePrefix = "SLDataAPI.Module.";
    public const string RestartConfirmKeyword = "RESTART";
    public const int RestartDelaySeconds = 5;
    public const string WsEventRestartScheduled = "server.restart_scheduled";
    public const string AuditEndpointInstall = "plugin_install";
    public const string AuditEndpointRestart = "plugin_restart";
    public const string TempInstallSuffix = ".sldtmp";

    private const int MaxAssemblyNameLength = 128;
    private static readonly byte[] ExiledMarker = Encoding.ASCII.GetBytes("Exiled.API");
    private static readonly byte[] LabApiMarker = Encoding.ASCII.GetBytes("LabApi");

    /// <summary>解析暂存目录：<c>&lt;configDir&gt;/danger-plugin-staging</c>（不主动创建目录）。</summary>
    public static string ResolveStagingDir(string? configDir)
    {
        string baseDir = string.IsNullOrWhiteSpace(configDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory",
                "SLDataAPI")
            : configDir!.Trim();

        return Path.GetFullPath(Path.Combine(baseDir, StagingDirName));
    }

    /// <summary>校验 upload_id 并解析暂存 DLL 路径：<c>&lt;staging&gt;/&lt;upload_id&gt;.dll</c>。</summary>
    public static bool TryResolveStagedPath(string? stagingDir, string? uploadId, out string stagedPath)
    {
        stagedPath = "";
        if (string.IsNullOrWhiteSpace(stagingDir) || !DangerUpload.IsValidUploadId(uploadId))
            return false;

        try
        {
            string fullStaging = TrimTrailingSeparators(Path.GetFullPath(stagingDir!.Trim()));
            string candidate = Path.GetFullPath(Path.Combine(fullStaging, uploadId! + ".dll"));
            string? parent = Path.GetDirectoryName(candidate);
            StringComparison cmp = Path.DirectorySeparatorChar == '\\'
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (string.IsNullOrEmpty(parent) ||
                !string.Equals(TrimTrailingSeparators(parent!), fullStaging, cmp))
            {
                return false;
            }
            stagedPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 纯字节启发式探测插件框架（ASCII、区分大小写）：
    /// 含 <c>Exiled.API</c> → <c>exiled</c>；否则含 <c>LabApi</c> → <c>labapi</c>；否则 <c>unknown</c>。
    /// </summary>
    public static string DetectFramework(byte[]? fileBytes)
    {
        if (fileBytes == null || fileBytes.Length == 0)
            return FrameworkUnknown;

        if (ContainsAsciiBytes(fileBytes, fileBytes.Length, ExiledMarker))
            return FrameworkExiled;
        if (ContainsAsciiBytes(fileBytes, fileBytes.Length, LabApiMarker))
            return FrameworkLabApi;
        return FrameworkUnknown;
    }

    /// <summary>流式扫描磁盘文件字节探测插件框架（64 KiB 滑窗 + 重叠尾，避免大文件整读进内存）。</summary>
    public static string DetectFrameworkFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return FrameworkUnknown;

        int overlap = Math.Max(ExiledMarker.Length, LabApiMarker.Length) - 1;
        const int chunkSize = 65536;
        byte[] buffer = new byte[overlap + chunkSize];
        int carry = 0;
        bool sawLabApi = false;

        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            while (true)
            {
                int read = fs.Read(buffer, carry, chunkSize);
                if (read <= 0)
                    break;

                int total = carry + read;
                if (ContainsAsciiBytes(buffer, total, ExiledMarker))
                    return FrameworkExiled;
                if (!sawLabApi && ContainsAsciiBytes(buffer, total, LabApiMarker))
                    sawLabApi = true;

                carry = Math.Min(overlap, total);
                if (carry > 0)
                    Buffer.BlockCopy(buffer, total - carry, buffer, 0, carry);
            }
        }

        return sawLabApi ? FrameworkLabApi : FrameworkUnknown;
    }

    /// <summary>校验并规整可选请求字段 <c>target</c>（空 = 无覆盖；仅接受 <c>labapi</c> / <c>exiled</c>）。</summary>
    public static bool TryNormalizeTargetOverride(string? rawTarget, out string? normalizedTarget)
    {
        normalizedTarget = null;
        if (string.IsNullOrWhiteSpace(rawTarget))
            return true;

        string t = rawTarget!.Trim().ToLowerInvariant();
        if (t == FrameworkLabApi || t == FrameworkExiled)
        {
            normalizedTarget = t;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 校验程序集名称并生成安全目标文件名 <c>&lt;assembly_name&gt;.dll</c>：
    /// 仅允许 ASCII <c>[A-Za-z0-9._-]</c>，禁止空串、首尾点号、连续 <c>..</c> 及超长名称。
    /// </summary>
    public static bool TryBuildTargetFileName(string? assemblyName, out string? fileName)
    {
        fileName = null;
        if (string.IsNullOrEmpty(assemblyName))
            return false;

        string name = assemblyName!;
        if (name.Length > MaxAssemblyNameLength)
            return false;

        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool ok = (c >= 'A' && c <= 'Z') ||
                      (c >= 'a' && c <= 'z') ||
                      (c >= '0' && c <= '9') ||
                      c == '.' || c == '_' || c == '-';
            if (!ok)
                return false;
        }

        if (name[0] == '.' || name[name.Length - 1] == '.' || name.IndexOf("..", StringComparison.Ordinal) >= 0)
            return false;

        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string stem = name.Substring(0, name.Length - 4);
            if (stem.Length == 0 || stem[stem.Length - 1] == '.')
                return false;
            fileName = stem + ".dll";
            return true;
        }

        fileName = name + ".dll";
        return true;
    }

    /// <summary>
    /// 判断是否试图覆盖 SLDataAPI 自身或其官方仓内模块：程序集名等于 <c>SLDataAPI</c> 或以 <c>SLDataAPI.Module.</c> 开头，
    /// 目标文件名等于 <c>SLDataAPI.dll</c> 或匹配 <c>SLDataAPI.Module.*.dll</c>，或目标路径指向当前插件自身路径。
    /// </summary>
    public static bool IsSelfOverwrite(
        string? assemblyName,
        string? targetFileName,
        string? targetPath = null,
        string? selfPluginPath = null)
    {
        if (!string.IsNullOrEmpty(assemblyName))
        {
            string asmTrim = assemblyName!.Trim();
            if (string.Equals(asmTrim, SelfAssemblyName, StringComparison.OrdinalIgnoreCase) ||
                asmTrim.StartsWith(SelfModulePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrEmpty(targetFileName))
        {
            string fileTrim = targetFileName!.Trim();
            if (string.Equals(fileTrim, SelfFileName, StringComparison.OrdinalIgnoreCase) ||
                fileTrim.StartsWith(SelfModulePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            string trimmedTarget = targetPath!.Trim();
            string leaf = Path.GetFileName(trimmedTarget);
            if (string.Equals(leaf, SelfFileName, StringComparison.OrdinalIgnoreCase) ||
                leaf.StartsWith(SelfModulePrefix, StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrWhiteSpace(selfPluginPath))
            {
                try
                {
                    string fullTarget = Path.GetFullPath(trimmedTarget);
                    string fullSelf = Path.GetFullPath(selfPluginPath!.Trim());
                    StringComparison cmp = Path.DirectorySeparatorChar == '\\'
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal;
                    if (string.Equals(fullTarget, fullSelf, cmp))
                        return true;
                }
                catch
                {
                    // 忽略路径解析失败
                }
            }
        }

        return false;
    }

    /// <summary>重启确认规则：必须与 <c>"RESTART"</c> 逐字符精确一致（区分大小写，不自动裁剪空白）。</summary>
    public static bool IsRestartConfirmed(string? confirm) =>
        string.Equals(confirm, RestartConfirmKeyword, StringComparison.Ordinal);

    /// <summary>
    /// 评估安装阻断项列表（按固定优先级输出）：
    /// <c>plugin_self_overwrite_forbidden</c> → <c>plugin_invalid_name</c> → <c>plugin_framework_unknown</c>
    /// → <c>exiled_not_installed</c> → <c>plugin_target_unavailable</c>。
    /// </summary>
    public static IReadOnlyList<string> EvaluateBlockers(
        string? assemblyName,
        string? targetFileName,
        bool validName,
        string? resolvedTarget,
        bool exiledInstalled,
        bool targetDirAvailable,
        string? targetPath = null,
        string? selfPluginPath = null)
    {
        var blockers = new List<string>(4);

        if (IsSelfOverwrite(assemblyName, targetFileName, targetPath, selfPluginPath))
            blockers.Add(Localization.CodePluginSelfOverwriteForbidden);

        if (!validName)
            blockers.Add(Localization.CodePluginInvalidName);

        if (string.IsNullOrEmpty(resolvedTarget))
        {
            blockers.Add(Localization.CodePluginFrameworkUnknown);
        }
        else if (string.Equals(resolvedTarget, FrameworkExiled, StringComparison.Ordinal))
        {
            if (!exiledInstalled)
                blockers.Add(Localization.CodeExiledNotInstalled);
            else if (!targetDirAvailable)
                blockers.Add(Localization.CodePluginTargetUnavailable);
        }
        else if (string.Equals(resolvedTarget, FrameworkLabApi, StringComparison.Ordinal))
        {
            if (!targetDirAvailable)
                blockers.Add(Localization.CodePluginTargetUnavailable);
        }

        return blockers;
    }

    /// <summary>将阻断项列表中的首要阻断码映射为 HTTP 状态码、稳定错误码与本地化提示。</summary>
    public static (int Status, string Code, string Message) MapBlockerError(IReadOnlyList<string> blockers)
    {
        string primary = blockers != null && blockers.Count > 0
            ? blockers[0]
            : Localization.CodeOperationFailed;

        return primary switch
        {
            Localization.CodePluginSelfOverwriteForbidden => (
                403,
                Localization.CodePluginSelfOverwriteForbidden,
                Localization.T("禁止覆盖 SLDataAPI 自身", "Overwriting SLDataAPI itself is forbidden")),
            Localization.CodeExiledNotInstalled => (
                409,
                Localization.CodeExiledNotInstalled,
                Localization.T("服务器未安装 EXILED，无法安装 EXILED 插件", "EXILED is not installed on this server; cannot install an EXILED plugin")),
            Localization.CodePluginFrameworkUnknown => (
                422,
                Localization.CodePluginFrameworkUnknown,
                Localization.T("无法识别插件框架，请显式指定 target（labapi 或 exiled）", "Unable to detect plugin framework; explicitly specify target (labapi or exiled)")),
            Localization.CodePluginInvalidName => (
                422,
                Localization.CodePluginInvalidName,
                Localization.T("程序集名称非法（仅允许 [A-Za-z0-9._-]）", "Invalid assembly name (only [A-Za-z0-9._-] are allowed)")),
            Localization.CodePluginTargetUnavailable => (
                503,
                Localization.CodePluginTargetUnavailable,
                Localization.T("目标插件目录不可用", "Target plugin directory is unavailable")),
            _ => (
                422,
                primary,
                Localization.T("插件未满足安装条件", "Plugin does not meet installation requirements")),
        };
    }

    /// <summary>
    /// 分块上传插件到暂存区（<c>&lt;staging&gt;/&lt;upload_id&gt;.dll</c>），复用 <see cref="DangerFileService.WriteChunkUpload"/>，
    /// 额外强制总大小上限 <c>danger_plugin_max_bytes</c>（超限时保留已有 part 并返回 413 <c>plugin_too_large</c>）。
    /// </summary>
    public static PluginOperationResult UploadChunk(
        string stagingDir,
        string? uploadId,
        long offset,
        string? dataBase64,
        bool final,
        string? sha256,
        DangerLimits? limits = null)
    {
        if (!TryResolveStagedPath(stagingDir, uploadId, out string stagedPath))
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("upload_id 非法（需匹配 [A-Za-z0-9_-]{8,64}）", "Invalid upload_id (must match [A-Za-z0-9_-]{8,64})"),
                Localization.CodeBadRequest);
        }

        if (offset < 0)
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("offset 不能小于 0", "offset cannot be negative"),
                Localization.CodeBadRequest);
        }

        if (final && !DangerUpload.IsValidSha256Hex(sha256))
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("final=true 时必须提供 64 位十六进制 sha256", "sha256 (64 hex characters) is required when final=true"),
                Localization.CodeBadRequest);
        }

        if (dataBase64 == null)
        {
            if (!final)
            {
                return PluginOperationResult.Fail(
                    400,
                    Localization.T("缺少 data_base64 字段", "Missing data_base64 field"),
                    Localization.CodeBadRequest);
            }
            dataBase64 = "";
        }

        DangerLimits effectiveLimits = limits ?? DangerLimits.Default;
        long estimated = DangerLimits.EstimateBase64DecodedBytes(dataBase64);
        if (estimated > effectiveLimits.MaxChunkBytes)
        {
            return PluginOperationResult.Fail(
                413,
                Localization.DangerChunkTooLarge(effectiveLimits.MaxChunkBytes),
                Localization.CodeDangerChunkTooLarge,
                new { code = Localization.CodeDangerChunkTooLarge, limit_bytes = effectiveLimits.MaxChunkBytes });
        }

        long pluginCap = effectiveLimits.PluginMaxBytes;
        if (offset > pluginCap || estimated > pluginCap - offset)
        {
            return PluginOperationResult.Fail(
                413,
                PluginTooLargeMessage(pluginCap),
                Localization.CodePluginTooLarge,
                new { code = Localization.CodePluginTooLarge, limit_bytes = pluginCap });
        }

        byte[] decoded;
        try
        {
            decoded = dataBase64.Length == 0 ? Array.Empty<byte>() : Convert.FromBase64String(dataBase64);
        }
        catch (FormatException)
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("data_base64 不是合法的 base64 编码", "data_base64 is not valid base64"),
                Localization.CodeBadRequest);
        }

        if (decoded.Length > effectiveLimits.MaxChunkBytes)
        {
            return PluginOperationResult.Fail(
                413,
                Localization.DangerChunkTooLarge(effectiveLimits.MaxChunkBytes),
                Localization.CodeDangerChunkTooLarge,
                new { code = Localization.CodeDangerChunkTooLarge, limit_bytes = effectiveLimits.MaxChunkBytes });
        }

        if (offset > pluginCap || (long)decoded.Length > pluginCap - offset)
        {
            return PluginOperationResult.Fail(
                413,
                PluginTooLargeMessage(pluginCap),
                Localization.CodePluginTooLarge,
                new { code = Localization.CodePluginTooLarge, limit_bytes = pluginCap });
        }

        DangerFileResult res = DangerFileService.WriteChunkUpload(
            stagedPath,
            uploadId,
            offset,
            dataBase64,
            final,
            sha256,
            overwrite: true,
            limits: effectiveLimits);

        if (Directory.Exists(stagingDir))
            PathPermissionHardener.TryHardenDirectory(stagingDir);

        return PluginOperationResult.FromDangerFileResult(res);
    }

    /// <summary>查询插件上传与暂存状态：复用 <see cref="DangerFileService.UploadStatus"/> 并补充 <c>staged</c>（已完成 .dll 是否存在）。</summary>
    public static PluginOperationResult UploadStatus(string stagingDir, string? uploadId)
    {
        if (!TryResolveStagedPath(stagingDir, uploadId, out string stagedPath))
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("upload_id 非法（需匹配 [A-Za-z0-9_-]{8,64}）", "Invalid upload_id (must match [A-Za-z0-9_-]{8,64})"),
                Localization.CodeBadRequest);
        }

        DangerFileResult res = DangerFileService.UploadStatus(stagedPath, uploadId);
        if (!res.Success || res.Data == null)
            return PluginOperationResult.FromDangerFileResult(res);

        JObject data = JObject.FromObject(res.Data);
        data["staged"] = File.Exists(stagedPath);
        return PluginOperationResult.Ok(data);
    }

    /// <summary>取消插件上传并清理暂存：复用 <see cref="DangerFileService.UploadAbort"/>，同时删除已完成的暂存 <c>.dll</c>。</summary>
    public static PluginOperationResult UploadAbort(string stagingDir, string? uploadId)
    {
        if (!TryResolveStagedPath(stagingDir, uploadId, out string stagedPath))
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("upload_id 非法（需匹配 [A-Za-z0-9_-]{8,64}）", "Invalid upload_id (must match [A-Za-z0-9_-]{8,64})"),
                Localization.CodeBadRequest);
        }

        DangerFileResult res = DangerFileService.UploadAbort(stagedPath, uploadId);
        if (!res.Success || res.Data == null)
            return PluginOperationResult.FromDangerFileResult(res);

        JObject data = JObject.FromObject(res.Data);
        bool partDeleted = data["deleted"]?.Value<bool>() ?? false;
        bool stagedDeleted = false;
        try
        {
            if (File.Exists(stagedPath))
            {
                File.Delete(stagedPath);
                stagedDeleted = true;
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return PluginOperationResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }

        data["deleted"] = partDeleted || stagedDeleted;
        return PluginOperationResult.Ok(data);
    }

    /// <summary>
    /// 干跑检查暂存插件 DLL（仅解析元数据、强名称验签与字节启发式，绝不加载或执行 DLL）。
    /// </summary>
    public static PluginOperationResult InspectStaged(
        string stagingDir,
        string? uploadId,
        string? targetOverride,
        string? labApiPluginsDir,
        string? exiledPluginsDir,
        string? selfPluginPath = null,
        Func<string, StrongNameVerifyStatus>? verifyStrongName = null)
    {
        if (!TryResolveStagedPath(stagingDir, uploadId, out string stagedPath))
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("upload_id 非法（需匹配 [A-Za-z0-9_-]{8,64}）", "Invalid upload_id (must match [A-Za-z0-9_-]{8,64})"),
                Localization.CodeBadRequest);
        }

        if (!TryNormalizeTargetOverride(targetOverride, out string? normalizedOverride))
        {
            return PluginOperationResult.Fail(
                400,
                Localization.T("无效 target 参数（仅支持 labapi / exiled）", "Invalid target parameter (supported: labapi / exiled)"),
                Localization.CodeInvalidArgument);
        }

        if (!File.Exists(stagedPath))
        {
            return PluginOperationResult.Fail(
                404,
                Localization.F("未找到已完成的暂存插件文件（upload_id={0}）", "Completed staged plugin file not found (upload_id={0})", uploadId!),
                Localization.CodePluginNotStaged,
                new { code = Localization.CodePluginNotStaged, upload_id = uploadId });
        }

        AssemblyName asmName;
        try
        {
            asmName = AssemblyName.GetAssemblyName(stagedPath);
        }
        catch (Exception)
        {
            return PluginOperationResult.Fail(
                422,
                Localization.T("暂存文件不是合法的 .NET 程序集", "Staged file is not a valid .NET assembly"),
                Localization.CodePluginInvalidAssembly,
                new { code = Localization.CodePluginInvalidAssembly, upload_id = uploadId });
        }

        long sizeBytes;
        string sha256;
        string framework;
        try
        {
            sizeBytes = new FileInfo(stagedPath).Length;
            sha256 = DangerUpload.ComputeSha256Hex(stagedPath);
            framework = DetectFrameworkFromFile(stagedPath);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return PluginOperationResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }

        string assemblyName = asmName.Name ?? "";
        string version = asmName.Version?.ToString() ?? "";
        byte[]? pkt = asmName.GetPublicKeyToken();
        string? publicKeyToken = (pkt != null && pkt.Length > 0) ? FormatLowerHex(pkt) : null;

        string strongName;
        if (publicKeyToken == null)
        {
            strongName = StrongNameUnsigned;
        }
        else
        {
            Func<string, StrongNameVerifyStatus> verifier = verifyStrongName ?? StrongNameVerifier.VerifyFile;
            strongName = verifier(stagedPath) switch
            {
                StrongNameVerifyStatus.Verified => StrongNameVerified,
                StrongNameVerifyStatus.Invalid => StrongNameInvalid,
                _ => StrongNameUnavailable,
            };
        }

        string? resolvedTarget = normalizedOverride
            ?? (framework == FrameworkLabApi || framework == FrameworkExiled ? framework : null);

        bool exiledInstalled = !string.IsNullOrWhiteSpace(exiledPluginsDir);
        string? targetDir = null;
        bool targetDirAvailable = false;

        if (resolvedTarget == FrameworkLabApi)
        {
            if (!string.IsNullOrWhiteSpace(labApiPluginsDir) && Directory.Exists(labApiPluginsDir))
            {
                targetDir = TrimTrailingSeparators(Path.GetFullPath(labApiPluginsDir!.Trim()));
                targetDirAvailable = true;
            }
        }
        else if (resolvedTarget == FrameworkExiled)
        {
            if (exiledInstalled)
            {
                try
                {
                    targetDir = TrimTrailingSeparators(Path.GetFullPath(exiledPluginsDir!.Trim()));
                    targetDirAvailable = true;
                }
                catch
                {
                    targetDir = null;
                    targetDirAvailable = false;
                }
            }
        }

        bool validName = TryBuildTargetFileName(assemblyName, out string? fileName);
        string? targetPath = null;
        if (validName && fileName != null && targetDir != null)
        {
            try
            {
                string candidate = Path.GetFullPath(Path.Combine(targetDir, fileName));
                string? parent = Path.GetDirectoryName(candidate);
                StringComparison cmp = Path.DirectorySeparatorChar == '\\'
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                if (!string.IsNullOrEmpty(parent) &&
                    string.Equals(TrimTrailingSeparators(parent!), targetDir, cmp))
                {
                    targetPath = candidate;
                }
            }
            catch
            {
                targetPath = null;
            }
        }

        bool exists = targetPath != null && File.Exists(targetPath);
        string? existingSha256 = exists ? TryComputeSha256Hex(targetPath!) : null;
        bool selfOverwrite = IsSelfOverwrite(assemblyName, fileName, targetPath, selfPluginPath);

        IReadOnlyList<string> blockers = EvaluateBlockers(
            assemblyName,
            fileName,
            validName,
            resolvedTarget,
            exiledInstalled,
            targetDirAvailable,
            targetPath,
            selfPluginPath);

        var result = new PluginInspectResult
        {
            UploadId = uploadId!,
            FileName = fileName,
            SizeBytes = sizeBytes,
            Sha256 = sha256,
            AssemblyName = assemblyName,
            Version = version,
            PublicKeyToken = publicKeyToken,
            StrongName = strongName,
            Framework = framework,
            Target = resolvedTarget,
            TargetDir = targetDir,
            TargetPath = targetPath,
            Exists = exists,
            OverwriteRequired = exists,
            ExistingSha256 = existingSha256,
            ExiledInstalled = exiledInstalled,
            SelfOverwrite = selfOverwrite,
            Installable = blockers.Count == 0,
            Blockers = blockers,
            RestartNeeded = true,
        };

        return PluginOperationResult.Ok(result.ToJObject(), "ok", inspect: result);
    }

    /// <summary>
    /// 原子安装暂存插件 DLL：重跑检查 → 阻断校验 → expected_sha256 校验 → 覆盖冲突校验 →
    /// 重启确认校验 → 复制到 <c>&lt;target_path&gt;.sldtmp</c> 后原子替换/移动 → 删除暂存 DLL。
    /// 不执行服务器重启（由调用方依据 <see cref="PluginInstallOutcome.RestartScheduled"/> 安排）。
    /// </summary>
    public static PluginOperationResult InstallStaged(
        string stagingDir,
        string? uploadId,
        string? targetOverride,
        bool overwrite,
        string? expectedSha256,
        bool restart,
        string? confirm,
        string? labApiPluginsDir,
        string? exiledPluginsDir,
        string? selfPluginPath = null,
        Func<string, StrongNameVerifyStatus>? verifyStrongName = null)
    {
        PluginOperationResult inspectOp = InspectStaged(
            stagingDir,
            uploadId,
            targetOverride,
            labApiPluginsDir,
            exiledPluginsDir,
            selfPluginPath,
            verifyStrongName);

        if (!inspectOp.Success || inspectOp.Inspect == null)
            return inspectOp;

        PluginInspectResult inspect = inspectOp.Inspect;

        if (!inspect.Installable || inspect.Blockers.Count > 0)
        {
            var (status, code, msg) = MapBlockerError(inspect.Blockers);
            var errData = new JObject
            {
                ["code"] = code,
                ["inspect"] = inspect.ToJObject(),
            };
            return PluginOperationResult.Fail(status, msg, code, errData, inspect);
        }

        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            string expectedNorm = expectedSha256!.Trim().ToLowerInvariant();
            if (!string.Equals(expectedNorm, inspect.Sha256, StringComparison.Ordinal))
            {
                return PluginOperationResult.Fail(
                    409,
                    Localization.T("暂存插件的 sha256 与 expected_sha256 不一致", "Staged plugin sha256 does not match expected_sha256"),
                    Localization.CodePluginSha256Mismatch,
                    new
                    {
                        code = Localization.CodePluginSha256Mismatch,
                        expected = expectedNorm,
                        actual = inspect.Sha256,
                    },
                    inspect);
            }
        }

        if (inspect.Exists && !overwrite)
        {
            var conflictData = new JObject
            {
                ["code"] = Localization.CodeConflict,
                ["inspect"] = inspect.ToJObject(),
            };
            return PluginOperationResult.Fail(
                409,
                Localization.F("目标插件文件已存在（未设置 overwrite: true）: {0}", "Target plugin file already exists (overwrite is false): {0}", inspect.TargetPath!),
                Localization.CodeConflict,
                conflictData,
                inspect);
        }

        if (restart && !IsRestartConfirmed(confirm))
        {
            return PluginOperationResult.Fail(
                400,
                RestartConfirmationRequiredMessage(),
                Localization.CodeRestartConfirmationRequired,
                new { code = Localization.CodeRestartConfirmationRequired },
                inspect);
        }

        if (!TryResolveStagedPath(stagingDir, uploadId, out string stagedPath) ||
            string.IsNullOrWhiteSpace(inspect.TargetPath) ||
            string.IsNullOrWhiteSpace(inspect.TargetDir))
        {
            return PluginOperationResult.Fail(
                503,
                Localization.T("目标插件目录不可用", "Target plugin directory is unavailable"),
                Localization.CodePluginTargetUnavailable,
                new JObject
                {
                    ["code"] = Localization.CodePluginTargetUnavailable,
                    ["inspect"] = inspect.ToJObject(),
                },
                inspect);
        }

        string targetPath = inspect.TargetPath!;
        string targetDir = inspect.TargetDir!;
        string tmpPath = targetPath + TempInstallSuffix;

        try
        {
            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(stagedPath) ||
                PathPermissionHardener.IsSymbolicLinkOrReparsePoint(targetDir) ||
                PathPermissionHardener.IsSymbolicLinkOrReparsePoint(targetPath) ||
                PathPermissionHardener.IsSymbolicLinkOrReparsePoint(tmpPath))
            {
                return PluginOperationResult.Fail(
                    403,
                    Localization.T("拒绝向符号链接或重解析点执行插件安装", "Refusing to install plugin across a symbolic link or reparse point"),
                    Localization.CodeForbidden,
                    new JObject { ["code"] = Localization.CodeForbidden },
                    inspect);
            }

            if (!Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);

            bool existedBefore = File.Exists(targetPath);
            if (existedBefore && !overwrite)
            {
                var conflictData = new JObject
                {
                    ["code"] = Localization.CodeConflict,
                    ["inspect"] = inspect.ToJObject(),
                };
                return PluginOperationResult.Fail(
                    409,
                    Localization.F("目标插件文件已存在（未设置 overwrite: true）: {0}", "Target plugin file already exists (overwrite is false): {0}", targetPath),
                    Localization.CodeConflict,
                    conflictData,
                    inspect);
            }

            string? replacedSha256 = existedBefore ? (inspect.ExistingSha256 ?? TryComputeSha256Hex(targetPath)) : null;

            File.Copy(stagedPath, tmpPath, overwrite: true);

            bool replaced;
            if (existedBefore && File.Exists(targetPath))
            {
                File.Replace(tmpPath, targetPath, destinationBackupFileName: null);
                replaced = true;
            }
            else
            {
                try
                {
                    File.Move(tmpPath, targetPath);
                    replaced = false;
                }
                catch (IOException) when (File.Exists(targetPath))
                {
                    if (!overwrite)
                    {
                        TrySafeDelete(tmpPath);
                        var conflictData = new JObject
                        {
                            ["code"] = Localization.CodeConflict,
                            ["inspect"] = inspect.ToJObject(),
                        };
                        return PluginOperationResult.Fail(
                            409,
                            Localization.F("目标插件文件已存在（未设置 overwrite: true）: {0}", "Target plugin file already exists (overwrite is false): {0}", targetPath),
                            Localization.CodeConflict,
                            conflictData,
                            inspect);
                    }
                    replacedSha256 ??= TryComputeSha256Hex(targetPath);
                    File.Replace(tmpPath, targetPath, destinationBackupFileName: null);
                    replaced = true;
                }
            }

            // 安装成功后删除暂存 DLL（尽力而为）
            TrySafeDelete(stagedPath);

            bool restartScheduled = restart;
            int? restartInSeconds = restartScheduled ? RestartDelaySeconds : (int?)null;
            string note = restartScheduled
                ? Localization.F(
                    "插件 DLL 已写入目标目录，已计划在 {0} 秒后重启服务器使插件生效",
                    "Plugin DLL written to target directory; server restart scheduled in {0} seconds for the plugin to take effect",
                    RestartDelaySeconds)
                : Localization.T(
                    "插件 DLL 已写入目标目录，重启游戏服务器后生效（服务器不会自动重启，可手动重启或调用 /control/danger/plugins/restart）",
                    "Plugin DLL written to target directory; takes effect after a server restart (the server will not restart automatically; restart manually or call /control/danger/plugins/restart)");

            var outcome = new PluginInstallOutcome
            {
                UploadId = inspect.UploadId,
                Name = inspect.AssemblyName,
                Version = inspect.Version,
                Framework = inspect.Framework,
                Target = inspect.Target!,
                TargetPath = targetPath,
                Sha256 = inspect.Sha256,
                SizeBytes = inspect.SizeBytes,
                Overwrite = overwrite,
                Replaced = replaced,
                ReplacedSha256 = replaced ? replacedSha256 : null,
                RestartRequested = restart,
                RestartScheduled = restartScheduled,
                RestartInSeconds = restartInSeconds,
                Note = note,
            };

            string okMsg = Localization.F(
                "已安装插件 {0}（目标：{1}）",
                "Installed plugin {0} (target: {1})",
                outcome.Name,
                outcome.Target);

            return PluginOperationResult.Ok(outcome.ToResponseData(), okMsg, inspect: inspect, install: outcome);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            TrySafeDelete(tmpPath);
            return PluginOperationResult.Fail(500, ex.Message, Localization.CodeInternalError);
        }
    }

    /// <summary>
    /// 有界清扫插件暂存目录：仅扫描 <paramref name="stagingDir"/> 直接子文件（绝不递归子目录），
    /// 仅删除扩展名为 <c>.dll</c> 或 <c>.sldpart</c> 且 <c>LastWriteTimeUtc &lt; nowUtc - maxAge</c> 的过期文件。
    /// </summary>
    public static DangerUploadSweepResult SweepStagingDirectory(
        string? stagingDir,
        TimeSpan maxAge,
        DateTime nowUtc,
        DangerUploadIndex? uploadIndex = null)
    {
        var deleted = new List<DeletedUploadPart>();
        var dropped = new List<string>();
        var failed = new List<string>();
        var kept = new List<string>();

        if (string.IsNullOrWhiteSpace(stagingDir))
            return new DangerUploadSweepResult(deleted, dropped, failed, kept);

        string fullStaging;
        try
        {
            fullStaging = TrimTrailingSeparators(Path.GetFullPath(stagingDir!.Trim()));
        }
        catch
        {
            return new DangerUploadSweepResult(deleted, dropped, failed, kept);
        }

        if (!Directory.Exists(fullStaging))
            return new DangerUploadSweepResult(deleted, dropped, failed, kept);

        DateTime now = nowUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)
            : nowUtc.ToUniversalTime();
        TimeSpan effectiveAge = maxAge < TimeSpan.Zero ? TimeSpan.Zero : maxAge;
        DateTime cutoff = now - effectiveAge;

        StringComparison cmp = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string[] files;
        try
        {
            files = Directory.GetFiles(fullStaging, "*", SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return new DangerUploadSweepResult(deleted, dropped, failed, kept);
        }

        Array.Sort(files, Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (string rawFile in files)
        {
            string fullFile;
            try
            {
                fullFile = Path.GetFullPath(rawFile);
            }
            catch
            {
                continue;
            }

            string? parent = Path.GetDirectoryName(fullFile);
            if (string.IsNullOrEmpty(parent) || !string.Equals(TrimTrailingSeparators(parent!), fullStaging, cmp))
                continue;

            bool isDll = fullFile.EndsWith(".dll", cmp);
            bool isPart = fullFile.EndsWith(DangerUpload.PartSuffix, cmp);
            if (!isDll && !isPart)
                continue;

            DateTime lastWriteUtc;
            long bytes;
            try
            {
                var fi = new FileInfo(fullFile);
                if (!fi.Exists)
                    continue;
                lastWriteUtc = fi.LastWriteTimeUtc;
                bytes = fi.Length;
            }
            catch
            {
                if (File.Exists(fullFile))
                    failed.Add(fullFile);
                continue;
            }

            if (lastWriteUtc >= cutoff)
            {
                kept.Add(fullFile);
                continue;
            }

            try
            {
                File.Delete(fullFile);
                if (isPart)
                    uploadIndex?.Unregister(fullFile);
                double ageHours = Math.Max(0.0, (now - lastWriteUtc).TotalHours);
                deleted.Add(new DeletedUploadPart(fullFile, ageHours, bytes));
            }
            catch (FileNotFoundException)
            {
                if (isPart)
                    uploadIndex?.Unregister(fullFile);
            }
            catch (DirectoryNotFoundException)
            {
                if (isPart)
                    uploadIndex?.Unregister(fullFile);
            }
            catch
            {
                failed.Add(fullFile);
            }
        }

        return new DangerUploadSweepResult(deleted, dropped, failed, kept);
    }

    /// <summary>构造显式 <c>plugin_install</c> 审计记录 JSON 体（不含任何文件字节）。</summary>
    public static string BuildInstallAuditBody(PluginInstallOutcome outcome)
    {
        if (outcome == null) throw new ArgumentNullException(nameof(outcome));
        var obj = new JObject
        {
            ["name"] = outcome.Name,
            ["version"] = outcome.Version,
            ["framework"] = outcome.Framework,
            ["target_path"] = outcome.TargetPath,
            ["sha256"] = outcome.Sha256,
            ["size_bytes"] = outcome.SizeBytes,
            ["overwrite"] = outcome.Overwrite,
            ["replaced"] = outcome.Replaced,
            ["replaced_sha256"] = outcome.ReplacedSha256 == null ? JValue.CreateNull() : new JValue(outcome.ReplacedSha256),
            ["restart_requested"] = outcome.RestartRequested,
            ["upload_id"] = outcome.UploadId,
        };
        return obj.ToString(Formatting.None);
    }

    /// <summary>构造显式 <c>plugin_restart</c> 审计记录 JSON 体。</summary>
    public static string BuildRestartAuditBody(string reason, int inSeconds, string? byKeyId, string? uploadId = null, string? name = null)
    {
        var obj = new JObject
        {
            ["reason"] = reason ?? "",
            ["in_seconds"] = inSeconds,
            ["by_key_id"] = TerminalRedactor.SanitizeKeyId(byKeyId),
        };
        if (!string.IsNullOrEmpty(uploadId))
            obj["upload_id"] = uploadId;
        if (!string.IsNullOrEmpty(name))
            obj["name"] = name;
        return obj.ToString(Formatting.None);
    }

    /// <summary>构造 WS <c>server.restart_scheduled</c> 事件载荷。</summary>
    public static JObject BuildRestartScheduledEventData(string reason, int inSeconds, string? byKeyId) => new JObject
    {
        ["reason"] = reason ?? "",
        ["in_seconds"] = inSeconds,
        ["by_key_id"] = TerminalRedactor.SanitizeKeyId(byKeyId),
    };

    public static string RestartConfirmationRequiredMessage() =>
        Localization.T(
            "重启服务器必须提供 confirm=\"RESTART\"",
            "confirm=\"RESTART\" is required to restart the server");

    public static string PluginTooLargeMessage(long limitBytes) =>
        Localization.F(
            "插件文件过大（超过上限 {0} 字节；已保留临时分块文件，可调用 upload_abort 清理）",
            "Plugin file is too large (limit {0} bytes; partial upload file kept; call upload_abort to clean up)",
            limitBytes);

    private static bool ContainsAsciiBytes(byte[] haystack, int haystackLen, byte[] needle)
    {
        int nLen = needle.Length;
        if (nLen == 0 || haystackLen < nLen)
            return false;

        byte first = needle[0];
        int maxStart = haystackLen - nLen;
        for (int i = 0; i <= maxStart; i++)
        {
            if (haystack[i] != first)
                continue;
            int j = 1;
            while (j < nLen && haystack[i + j] == needle[j])
                j++;
            if (j == nLen)
                return true;
        }
        return false;
    }

    private static string FormatLowerHex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        for (int i = 0; i < bytes.Length; i++)
            sb.Append(bytes[i].ToString("x2"));
        return sb.ToString();
    }

    private static string? TryComputeSha256Hex(string filePath)
    {
        try
        {
            return DangerUpload.ComputeSha256Hex(filePath);
        }
        catch
        {
            return null;
        }
    }

    private static void TrySafeDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 忽略
        }
    }

    private static string TrimTrailingSeparators(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (string.Equals(path, root, StringComparison.Ordinal))
            return path;
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
