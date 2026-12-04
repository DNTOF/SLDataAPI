// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;

namespace SLDataAPI.Services;

/// <summary>
/// 进程权限检测结果快照（纯数据，无 Unity / LabAPI / Newtonsoft 依赖）。
/// </summary>
public sealed class TerminalPrivilegeStatus
{
    public bool IsPrivileged { get; }
    public string Detail { get; }

    public TerminalPrivilegeStatus(bool isPrivileged, string? detail = null)
    {
        IsPrivileged = isPrivileged;
        Detail = string.IsNullOrWhiteSpace(detail)
            ? (isPrivileged ? "privileged" : "unprivileged")
            : detail!.Trim();
    }

    public static TerminalPrivilegeStatus Privileged(string detail) =>
        new TerminalPrivilegeStatus(true, detail);

    public static TerminalPrivilegeStatus Unprivileged(string detail) =>
        new TerminalPrivilegeStatus(false, detail);
}

/// <summary>
/// Windows 当前进程令牌与主体角色快照（纯数据，供跨平台单元测试直接注入验证）。
/// </summary>
public readonly struct WindowsPrivilegeSnapshot
{
    public bool IsTokenElevated { get; }
    public bool IsAdministratorRole { get; }
    public bool IsSystem { get; }
    public string? UserSid { get; }

    public WindowsPrivilegeSnapshot(
        bool isTokenElevated,
        bool isAdministratorRole,
        bool isSystem,
        string? userSid)
    {
        IsTokenElevated = isTokenElevated;
        IsAdministratorRole = isAdministratorRole;
        IsSystem = isSystem;
        UserSid = userSid;
    }
}

/// <summary>
/// 远程终端宿主进程权限检测器（纯逻辑友好抽象，支持注入自定义探测委托以便无特权单测）。
///
/// 硬性安全原则（无任何配置覆盖开关，绝不尝试主动降权）：
///   - Linux / Unix：有效用户 ID（euid）== 0 判为高权限；优先经 libc <c>geteuid</c> P/Invoke 读取，
///     失败时回退短超时执行 <c>/usr/bin/id -u</c>（或 <c>id -u</c>）；若仍失败则 fail-closed 视为高权限；
///   - Windows：进程令牌已提升（<c>GetTokenInformation(TokenElevation)</c>）、有效主体属于
///     <c>BUILTIN\Administrators</c>、或运行身份为 <c>SYSTEM</c> / <c>LocalService</c> / <c>NetworkService</c>
///     （SID <c>S-1-5-18</c> / <c>S-1-5-19</c> / <c>S-1-5-20</c> 或 <c>IsSystem</c>），任一命中即判为高权限；
///     任何探测异常一律 fail-closed 视为高权限；
///   - 操作系统进程运行期权限不会动态降低，生产默认实例在首次求值后缓存结果。
/// </summary>
public sealed class TerminalPrivilegeDetector
{
    private const uint TokenQueryAccess = 0x0008;
    private const int TokenElevationInfoClass = 20;
    private const int IdFallbackTimeoutMs = 1500;

    /// <summary>生产环境默认检测器（首次使用时检测当前进程 OS 权限并缓存，绝不尝试降权）。</summary>
    public static TerminalPrivilegeDetector Default { get; } =
        new TerminalPrivilegeDetector(DetectCurrentProcessOs, cacheResult: true);

    /// <summary>测试辅助：固定返回普通（非特权）用户状态。</summary>
    public static TerminalPrivilegeDetector AlwaysUnprivileged { get; } =
        new TerminalPrivilegeDetector(() => TerminalPrivilegeStatus.Unprivileged("test_unprivileged"), cacheResult: true);

    /// <summary>测试辅助：固定返回高权限（管理员 / root）状态。</summary>
    public static TerminalPrivilegeDetector AlwaysPrivileged { get; } =
        new TerminalPrivilegeDetector(() => TerminalPrivilegeStatus.Privileged("test_privileged"), cacheResult: true);

    private readonly Func<TerminalPrivilegeStatus> _probe;
    private readonly bool _cacheResult;
    private readonly object _cacheLock = new object();
    private volatile TerminalPrivilegeStatus? _cached;

    public TerminalPrivilegeDetector(Func<TerminalPrivilegeStatus> probe, bool cacheResult = true)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _cacheResult = cacheResult;
    }

    public TerminalPrivilegeDetector(Func<bool> isPrivilegedProbe, bool cacheResult = true)
    {
        if (isPrivilegedProbe == null)
            throw new ArgumentNullException(nameof(isPrivilegedProbe));

        _probe = () => isPrivilegedProbe()
            ? TerminalPrivilegeStatus.Privileged("probe_privileged")
            : TerminalPrivilegeStatus.Unprivileged("probe_unprivileged");
        _cacheResult = cacheResult;
    }

    /// <summary>执行权限判定（探测抛异常或返回空引用时一律 fail-closed 返回高权限）。</summary>
    public TerminalPrivilegeStatus Evaluate()
    {
        if (!_cacheResult)
            return InvokeProbeFailClosed();

        var existing = _cached;
        if (existing != null)
            return existing;

        lock (_cacheLock)
        {
            if (_cached == null)
                _cached = InvokeProbeFailClosed();
            return _cached;
        }
    }

    public bool IsPrivileged() => Evaluate().IsPrivileged;

    public bool IsPrivileged(out string detail)
    {
        TerminalPrivilegeStatus status = Evaluate();
        detail = status.Detail;
        return status.IsPrivileged;
    }

    private TerminalPrivilegeStatus InvokeProbeFailClosed()
    {
        try
        {
            TerminalPrivilegeStatus? status = _probe();
            if (status == null)
                return TerminalPrivilegeStatus.Privileged("probe_null_fail_closed");
            return status;
        }
        catch (Exception ex)
        {
            return TerminalPrivilegeStatus.Privileged("probe_exception_fail_closed:" + ex.GetType().Name);
        }
    }

    /// <summary>
    /// Linux / Unix 纯逻辑判定（可注入 <c>geteuid</c> 与 <c>id -u</c> 回退委托以便跨平台单测）：
    /// euid == 0 为特权；P/Invoke 失败时回退 <c>id -u</c>；两者均失败则 fail-closed 判为特权。
    /// </summary>
    public static TerminalPrivilegeStatus EvaluateUnix(
        Func<uint> getEuid,
        Func<(bool ok, string stdout)>? runIdFallback = null)
    {
        if (getEuid != null)
        {
            try
            {
                uint euid = getEuid();
                return euid == 0
                    ? TerminalPrivilegeStatus.Privileged("unix_euid_0")
                    : TerminalPrivilegeStatus.Unprivileged("unix_euid_" + euid.ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
                // P/Invoke 不可用或异常：继续走 id -u 短超时回退
            }
        }

        if (runIdFallback != null)
        {
            try
            {
                var (ok, stdout) = runIdFallback();
                if (ok &&
                    !string.IsNullOrWhiteSpace(stdout) &&
                    uint.TryParse(stdout.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint fallbackUid))
                {
                    return fallbackUid == 0
                        ? TerminalPrivilegeStatus.Privileged("unix_id_uid_0")
                        : TerminalPrivilegeStatus.Unprivileged("unix_id_uid_" + fallbackUid.ToString(CultureInfo.InvariantCulture));
                }
            }
            catch
            {
                // 回退同样失败：下方统一 fail-closed
            }
        }

        return TerminalPrivilegeStatus.Privileged("unix_probe_failed_fail_closed");
    }

    /// <summary>
    /// Windows 纯逻辑判定（可注入快照获取委托以便在 Linux CI 与普通用户环境下单测全部特权分支）：
    /// TokenElevation、BUILTIN\Administrators、IsSystem 或服务账户 SID 任一命中即判为特权；异常或缺失 SID 一律 fail-closed。
    /// </summary>
    public static TerminalPrivilegeStatus EvaluateWindows(Func<WindowsPrivilegeSnapshot> getSnapshot)
    {
        if (getSnapshot == null)
            return TerminalPrivilegeStatus.Privileged("windows_probe_null_fail_closed");

        try
        {
            WindowsPrivilegeSnapshot snap = getSnapshot();
            if (snap.IsTokenElevated)
                return TerminalPrivilegeStatus.Privileged("windows_token_elevated");

            if (snap.IsAdministratorRole)
                return TerminalPrivilegeStatus.Privileged("windows_builtin_administrator");

            if (snap.IsSystem || IsPrivilegedWindowsSid(snap.UserSid))
                return TerminalPrivilegeStatus.Privileged("windows_system_or_service_sid");

            if (string.IsNullOrWhiteSpace(snap.UserSid))
                return TerminalPrivilegeStatus.Privileged("windows_missing_sid_fail_closed");

            return TerminalPrivilegeStatus.Unprivileged("windows_unprivileged_user");
        }
        catch (Exception ex)
        {
            return TerminalPrivilegeStatus.Privileged("windows_probe_failed_fail_closed:" + ex.GetType().Name);
        }
    }

    /// <summary>
    /// SID 是否为 Windows 系统/内置服务特权账户（SYSTEM: S-1-5-18、LocalService: S-1-5-19、NetworkService: S-1-5-20、BUILTIN\Administrators: S-1-5-32-544）。
    /// </summary>
    public static bool IsPrivilegedWindowsSid(string? sid)
    {
        if (string.IsNullOrWhiteSpace(sid))
            return false;

        string s = sid!.Trim();
        return s.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("S-1-5-19", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("S-1-5-20", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("S-1-5-32-544", StringComparison.OrdinalIgnoreCase);
    }

    private static TerminalPrivilegeStatus DetectCurrentProcessOs()
    {
#if NET5_0_OR_GREATER
        if (OperatingSystem.IsWindows())
            return EvaluateWindows(ReadWindowsSnapshot);
        return EvaluateUnix(LibcGetEuid, RunUnixIdFallback);
#else
        if (TerminalPolicy.IsWindowsPlatform())
            return EvaluateWindows(ReadWindowsSnapshot);
        return EvaluateUnix(LibcGetEuid, RunUnixIdFallback);
#endif
    }

#if NET5_0_OR_GREATER
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
    private static WindowsPrivilegeSnapshot ReadWindowsSnapshot()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQueryAccess, out IntPtr processToken) || processToken == IntPtr.Zero)
            throw new InvalidOperationException("OpenProcessToken failed with Win32 error " + Marshal.GetLastWin32Error());

        bool isTokenElevated;
        try
        {
            if (!GetTokenInformation(processToken, TokenElevationInfoClass, out uint tokenIsElevated, sizeof(uint), out _))
                throw new InvalidOperationException("GetTokenInformation(TokenElevation) failed with Win32 error " + Marshal.GetLastWin32Error());

            isTokenElevated = tokenIsElevated != 0;
        }
        finally
        {
            CloseHandle(processToken);
        }

        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
        {
            if (identity == null)
                throw new InvalidOperationException("WindowsIdentity.GetCurrent returned null");

            bool isSystem = identity.IsSystem;
            string? userSid = identity.User?.Value;
            var principal = new WindowsPrincipal(identity);
            bool isAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);

            return new WindowsPrivilegeSnapshot(
                isTokenElevated: isTokenElevated,
                isAdministratorRole: isAdmin,
                isSystem: isSystem,
                userSid: userSid);
        }
    }

    private static (bool ok, string stdout) RunUnixIdFallback()
    {
        string idBinary = File.Exists("/usr/bin/id")
            ? "/usr/bin/id"
            : (File.Exists("/bin/id") ? "/bin/id" : "id");

        var psi = new ProcessStartInfo
        {
            FileName = idBinary,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
#if NET5_0_OR_GREATER
        psi.ArgumentList.Add("-u");
#else
        psi.Arguments = "-u";
#endif

        using (var proc = new Process { StartInfo = psi })
        {
            if (!proc.Start())
                return (false, "");

            try { proc.StandardInput.Close(); } catch { /* 忽略 */ }

            Task<string> readOut = Task.Run(() =>
            {
                try { return proc.StandardOutput.ReadToEnd(); }
                catch { return ""; }
            });

            bool exited;
            try { exited = proc.WaitForExit(IdFallbackTimeoutMs); }
            catch { exited = false; }

            if (!exited)
            {
                try { proc.Kill(); } catch { /* 忽略 */ }
                return (false, "");
            }

            try { readOut.Wait(300); } catch { /* 忽略 */ }
            int exitCode;
            try { exitCode = proc.ExitCode; } catch { return (false, ""); }
            if (exitCode != 0)
                return (false, "");

            string output = readOut.Status == TaskStatus.RanToCompletion ? (readOut.Result ?? "") : "";
            return (true, output);
        }
    }

    [DllImport("libc", EntryPoint = "geteuid", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint LibcGetEuid();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        out uint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);
}
