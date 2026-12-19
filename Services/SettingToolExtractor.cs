// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SLDataAPI.Services;

/// <summary>Setting 配置工具运行平台分类。</summary>
public enum SettingToolPlatform
{
    Unknown = 0,
    Windows = 1,
    Linux = 2,
}

/// <summary>Setting 配置工具释放执行结果状态。</summary>
public enum SettingToolExtractStatus
{
    Extracted = 0,
    Updated = 1,
    SkippedUpToDate = 2,
    SkippedUnsupportedPlatform = 3,
    Failed = 4,
}

/// <summary>平台对应的目标文件名与嵌入资源描述。</summary>
public readonly struct SettingToolTarget
{
    public SettingToolPlatform Platform { get; }
    public string FileName { get; }
    public string ResourceName { get; }
    public bool RequiresExecutableBit { get; }

    public SettingToolTarget(
        SettingToolPlatform platform,
        string fileName,
        string resourceName,
        bool requiresExecutableBit)
    {
        Platform = platform;
        FileName = fileName ?? "";
        ResourceName = resourceName ?? "";
        RequiresExecutableBit = requiresExecutableBit;
    }
}

/// <summary>单次 Setting 配置工具自动释放结果（绝不向外抛出未捕获异常）。</summary>
public sealed class SettingToolExtractResult
{
    public SettingToolExtractStatus Status { get; }
    public SettingToolPlatform Platform { get; }
    public string TargetPath { get; }
    public string ResourceName { get; }
    public string Sha256 { get; }
    public long BytesWritten { get; }
    public bool ExecutablePermissionApplied { get; }
    public string Message { get; }
    public Exception? Exception { get; }

    public bool Succeeded => Status != SettingToolExtractStatus.Failed;

    public SettingToolExtractResult(
        SettingToolExtractStatus status,
        SettingToolPlatform platform,
        string targetPath,
        string resourceName,
        string sha256,
        long bytesWritten,
        bool executablePermissionApplied,
        string message,
        Exception? exception = null)
    {
        Status = status;
        Platform = platform;
        TargetPath = targetPath ?? "";
        ResourceName = resourceName ?? "";
        Sha256 = sha256 ?? "";
        BytesWritten = bytesWritten;
        ExecutablePermissionApplied = executablePermissionApplied;
        Message = message ?? "";
        Exception = exception;
    }
}

/// <summary>
/// 自动将内嵌的平台对应 Setting 配置工具释放到插件配置目录（纯 BCL，无 Unity / LabAPI / Newtonsoft 依赖）。
/// 特性：
///   - 按运行平台自动选择 Windows（Setting.exe）或 Linux（Setting）产物；其他平台安全跳过；
///   - 基于解压后 SHA-256 校验实现幂等：已存在且哈希一致时不重复覆写；
///   - 缺失或哈希不一致时经同目录临时文件原子写入并替换目标文件；
///   - Linux 下优先经 libc <c>chmod</c> 设置 0755，不可用时回退 <c>/bin/chmod</c>；
///   - 任意异常均被捕获并以 WARN 日志反馈，绝不阻断插件启动。
/// </summary>
public static class SettingToolExtractor
{
    public const string WindowsFileName = "Setting.exe";
    public const string LinuxFileName = "Setting";
    public const string WindowsResourceName = "SLDataAPI.Resources.Setting.exe.gz";
    public const string LinuxResourceName = "SLDataAPI.Resources.Setting.gz";

    /// <summary>Unix 可执行权限：0755 (rwxr-xr-x)。</summary>
    public const uint LinuxExecutableMode = 0x1EDu;

    private const int ChmodFallbackTimeoutMs = 5000;

    /// <summary>识别当前运行平台（兼容 .NET Framework 4.8、Unity Mono 与 .NET 8）。</summary>
    public static SettingToolPlatform DetectCurrentPlatform()
    {
#if !NETFRAMEWORK
        if (OperatingSystem.IsWindows())
            return SettingToolPlatform.Windows;
        if (OperatingSystem.IsLinux())
            return SettingToolPlatform.Linux;
        return SettingToolPlatform.Unknown;
#else
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return SettingToolPlatform.Windows;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                return SettingToolPlatform.Linux;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return SettingToolPlatform.Unknown;
        }
        catch
        {
            // 部分旧版 Mono 缺少 RuntimeInformation 时回退至 Environment.OSVersion.Platform
        }

        PlatformID pid = Environment.OSVersion.Platform;
        int raw = (int)pid;
        if (pid == PlatformID.Win32NT ||
            pid == PlatformID.Win32Windows ||
            pid == PlatformID.Win32S ||
            pid == PlatformID.WinCE)
        {
            return SettingToolPlatform.Windows;
        }

        if (raw == 6) // PlatformID.MacOSX
            return SettingToolPlatform.Unknown;

        if (raw == 4 || raw == 128) // Unix / legacy Mono Unix
            return Directory.Exists("/System/Library/CoreServices")
                ? SettingToolPlatform.Unknown
                : SettingToolPlatform.Linux;

        return SettingToolPlatform.Unknown;
#endif
    }

    /// <summary>根据平台解析目标文件名、嵌入资源逻辑名以及是否需要可执行权限。</summary>
    public static bool TryResolveTarget(SettingToolPlatform platform, out SettingToolTarget target)
    {
        switch (platform)
        {
            case SettingToolPlatform.Windows:
                target = new SettingToolTarget(
                    SettingToolPlatform.Windows,
                    WindowsFileName,
                    WindowsResourceName,
                    requiresExecutableBit: false);
                return true;

            case SettingToolPlatform.Linux:
                target = new SettingToolTarget(
                    SettingToolPlatform.Linux,
                    LinuxFileName,
                    LinuxResourceName,
                    requiresExecutableBit: true);
                return true;

            default:
                target = default;
                return false;
        }
    }

    /// <summary>计算字节数组的 SHA-256（小写 64 位十六进制）。</summary>
    public static string ComputeSha256Hex(byte[] data)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));

        using SHA256 sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(data);
        return ToLowerHex(hash);
    }

    /// <summary>计算文件的 SHA-256（小写 64 位十六进制）。</summary>
    public static string ComputeFileSha256Hex(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("文件路径不能为空", nameof(filePath));

        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using SHA256 sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(stream);
        return ToLowerHex(hash);
    }

    /// <summary>
    /// 确保当前平台对应的 Setting 配置工具已释放到 <paramref name="configDir"/> 且内容为最新版本。
    /// 本方法绝不向外抛出异常；失败时仅记录告警并返回 <see cref="SettingToolExtractStatus.Failed"/>。
    /// </summary>
    public static SettingToolExtractResult EnsureExtracted(
        string? configDir,
        Action<string>? warnLog = null,
        Action<string>? infoLog = null,
        Action<string>? debugLog = null,
        SettingToolPlatform? platformOverride = null,
        Assembly? resourceAssembly = null)
    {
        SettingToolPlatform platform = SettingToolPlatform.Unknown;
        string targetPath = "";
        string resourceName = "";

        try
        {
            platform = platformOverride ?? DetectCurrentPlatform();
            if (!TryResolveTarget(platform, out SettingToolTarget target))
            {
                string skipMsg = $"当前平台 ({platform}) 暂不自动释放 Setting 配置工具，已跳过。";
                SafeLog(debugLog ?? infoLog, skipMsg);
                return new SettingToolExtractResult(
                    SettingToolExtractStatus.SkippedUnsupportedPlatform,
                    platform,
                    targetPath: "",
                    resourceName: "",
                    sha256: "",
                    bytesWritten: 0,
                    executablePermissionApplied: false,
                    message: skipMsg);
            }

            resourceName = target.ResourceName;

            if (string.IsNullOrWhiteSpace(configDir))
            {
                string msg = "自动释放 Setting 配置工具失败：配置目录为空，已跳过（不影响插件启动）。";
                SafeLog(warnLog, msg);
                return new SettingToolExtractResult(
                    SettingToolExtractStatus.Failed,
                    platform,
                    targetPath: "",
                    resourceName: resourceName,
                    sha256: "",
                    bytesWritten: 0,
                    executablePermissionApplied: false,
                    message: msg);
            }

            string normalizedDir = Path.GetFullPath(configDir!.Trim());
            if (File.Exists(normalizedDir))
            {
                string msg = $"自动释放 Setting 配置工具失败：配置目录路径已被同名文件占用 ({normalizedDir})，已跳过（不影响插件启动）。";
                SafeLog(warnLog, msg);
                return new SettingToolExtractResult(
                    SettingToolExtractStatus.Failed,
                    platform,
                    targetPath: Path.Combine(normalizedDir, target.FileName),
                    resourceName: resourceName,
                    sha256: "",
                    bytesWritten: 0,
                    executablePermissionApplied: false,
                    message: msg);
            }

            Directory.CreateDirectory(normalizedDir);
            targetPath = Path.Combine(normalizedDir, target.FileName);

            if (Directory.Exists(targetPath))
            {
                string msg = $"自动释放 Setting 配置工具失败：目标路径已被同名目录占用 ({targetPath})，已跳过（不影响插件启动）。";
                SafeLog(warnLog, msg);
                return new SettingToolExtractResult(
                    SettingToolExtractStatus.Failed,
                    platform,
                    targetPath: targetPath,
                    resourceName: resourceName,
                    sha256: "",
                    bytesWritten: 0,
                    executablePermissionApplied: false,
                    message: msg);
            }

            Assembly asm = resourceAssembly ?? typeof(SettingToolExtractor).Assembly;
            byte[] expectedBytes;
            using (Stream? compressedStream = asm.GetManifestResourceStream(resourceName))
            {
                if (compressedStream == null)
                {
                    string msg = $"自动释放 Setting 配置工具失败：未找到内嵌资源 {resourceName}，已跳过（不影响插件启动）。";
                    SafeLog(warnLog, msg);
                    return new SettingToolExtractResult(
                        SettingToolExtractStatus.Failed,
                        platform,
                        targetPath: targetPath,
                        resourceName: resourceName,
                        sha256: "",
                        bytesWritten: 0,
                        executablePermissionApplied: false,
                        message: msg);
                }

                using var gzip = new GZipStream(compressedStream, CompressionMode.Decompress);
                using var ms = new MemoryStream();
                gzip.CopyTo(ms);
                expectedBytes = ms.ToArray();
            }

            if (expectedBytes.Length == 0)
            {
                string msg = $"自动释放 Setting 配置工具失败：内嵌资源 {resourceName} 解压结果为空，已跳过（不影响插件启动）。";
                SafeLog(warnLog, msg);
                return new SettingToolExtractResult(
                    SettingToolExtractStatus.Failed,
                    platform,
                    targetPath: targetPath,
                    resourceName: resourceName,
                    sha256: "",
                    bytesWritten: 0,
                    executablePermissionApplied: false,
                    message: msg);
            }

            string expectedHash = ComputeSha256Hex(expectedBytes);
            bool needChmod = target.RequiresExecutableBit && DetectCurrentPlatform() == SettingToolPlatform.Linux;

            bool existedBefore = File.Exists(targetPath);
            if (existedBefore)
            {
                string existingHash = ComputeFileSha256Hex(targetPath);
                if (string.Equals(existingHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    bool execApplied = false;
                    if (needChmod)
                        execApplied = TryEnsureLinuxExecutablePermission(targetPath, warnLog);

                    string upToDateMsg = $"Setting 配置工具已是最新，跳过写入: {targetPath} (sha256={expectedHash})";
                    SafeLog(debugLog, upToDateMsg);
                    return new SettingToolExtractResult(
                        SettingToolExtractStatus.SkippedUpToDate,
                        platform,
                        targetPath: targetPath,
                        resourceName: resourceName,
                        sha256: expectedHash,
                        bytesWritten: 0,
                        executablePermissionApplied: execApplied,
                        message: upToDateMsg);
                }
            }

            string tempPath = Path.Combine(normalizedDir, $".{target.FileName}.{Guid.NewGuid():N}.tmp");
            bool finalExecApplied = false;

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(expectedBytes, 0, expectedBytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                if (needChmod)
                    TryEnsureLinuxExecutablePermission(tempPath, warnLog);

                ReplaceFileAtomically(tempPath, targetPath);

                if (needChmod)
                    finalExecApplied = TryEnsureLinuxExecutablePermission(targetPath, warnLog);
            }
            finally
            {
                TryDeleteTempFile(tempPath);
            }

            SettingToolExtractStatus status = existedBefore
                ? SettingToolExtractStatus.Updated
                : SettingToolExtractStatus.Extracted;

            string doneMsg = existedBefore
                ? $"已更新 Setting 配置工具: {targetPath} ({expectedBytes.Length} 字节, sha256={expectedHash})"
                : $"已自动释放 Setting 配置工具: {targetPath} ({expectedBytes.Length} 字节, sha256={expectedHash})";
            SafeLog(infoLog, doneMsg);

            return new SettingToolExtractResult(
                status,
                platform,
                targetPath: targetPath,
                resourceName: resourceName,
                sha256: expectedHash,
                bytesWritten: expectedBytes.LongLength,
                executablePermissionApplied: finalExecApplied,
                message: doneMsg);
        }
        catch (Exception ex)
        {
            string errMsg = $"自动释放 Setting 配置工具失败（已跳过，不影响插件启动）: {targetPath} ({ex.GetType().Name}: {ex.Message})";
            SafeLog(warnLog, errMsg);
            return new SettingToolExtractResult(
                SettingToolExtractStatus.Failed,
                platform,
                targetPath: targetPath,
                resourceName: resourceName,
                sha256: "",
                bytesWritten: 0,
                executablePermissionApplied: false,
                message: errMsg,
                exception: ex);
        }
    }

    private static void ReplaceFileAtomically(string tempPath, string targetPath)
    {
#if !NETFRAMEWORK
        File.Move(tempPath, targetPath, overwrite: true);
#else
        if (File.Exists(targetPath))
        {
            try
            {
                File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }
            catch (PlatformNotSupportedException)
            {
                File.Delete(targetPath);
                File.Move(tempPath, targetPath);
                return;
            }
        }

        File.Move(tempPath, targetPath);
#endif
    }

    /// <summary>
    /// 在 Linux 平台为目标文件设置 0755 可执行权限：
    /// 优先直接调用 libc <c>chmod</c>，不可用或失败时回退调用 <c>/bin/chmod</c>（或 PATH 中的 <c>chmod</c>）。
    /// </summary>
    internal static bool TryEnsureLinuxExecutablePermission(string path, Action<string>? warnLog = null)
    {
        try
        {
            int rc = NativeChmod(path, LinuxExecutableMode);
            if (rc == 0)
                return true;

            int errno = Marshal.GetLastWin32Error();
            if (TryChmodViaProcess(path, out string? fallbackErr))
                return true;

            SafeLog(warnLog, $"设置 Setting 可执行权限 (0755) 失败: {path} (libc errno={errno}; {fallbackErr})");
            return false;
        }
        catch (Exception ex) when (
            ex is DllNotFoundException ||
            ex is EntryPointNotFoundException ||
            ex is PlatformNotSupportedException)
        {
            if (TryChmodViaProcess(path, out string? fallbackErr))
                return true;

            SafeLog(warnLog, $"设置 Setting 可执行权限 (0755) 失败: {path} ({ex.GetType().Name}; {fallbackErr})");
            return false;
        }
        catch (Exception ex)
        {
            SafeLog(warnLog, $"设置 Setting 可执行权限 (0755) 异常: {path} ({ex.GetType().Name}: {ex.Message})");
            return false;
        }
    }

    private static bool TryChmodViaProcess(string path, out string? error)
    {
        error = null;
        try
        {
            string chmodExe = File.Exists("/bin/chmod") ? "/bin/chmod" : "chmod";
            var psi = new ProcessStartInfo
            {
                FileName = chmodExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

#if !NETFRAMEWORK
            psi.ArgumentList.Add("0755");
            psi.ArgumentList.Add(path);
#else
            psi.Arguments = "0755 \"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
#endif

            using Process? proc = Process.Start(psi);
            if (proc == null)
            {
                error = "chmod 进程启动返回 null";
                return false;
            }

            bool exited = proc.WaitForExit(ChmodFallbackTimeoutMs);
            if (!exited)
            {
                try { proc.Kill(); } catch { /* 忽略超时终止异常 */ }
                error = "chmod 进程执行超时";
                return false;
            }

            if (proc.ExitCode == 0)
                return true;

            string stderr = "";
            try { stderr = proc.StandardError.ReadToEnd().Trim(); } catch { /* 忽略读取错误 */ }
            error = $"chmod exit={proc.ExitCode}" + (string.IsNullOrEmpty(stderr) ? "" : $", stderr={stderr}");
            return false;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch
        {
            // 临时文件清理失败不覆盖主结果或抛出异常
        }
    }

    private static void SafeLog(Action<string>? logger, string message)
    {
        if (logger == null)
            return;
        try
        {
            logger(message);
        }
        catch
        {
            // 日志回调异常绝不向外传播
        }
    }

    private static string ToLowerHex(byte[] bytes)
    {
        const string HexChars = "0123456789abcdef";
        char[] chars = new char[bytes.Length * 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            chars[i * 2] = HexChars[b >> 4];
            chars[i * 2 + 1] = HexChars[b & 0x0F];
        }
        return new string(chars);
    }

    [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
    private static extern int NativeChmod(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        uint mode);
}
