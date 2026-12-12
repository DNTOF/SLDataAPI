// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security;
#if NETFRAMEWORK
using System.Security.AccessControl;
using System.Security.Principal;
#endif

namespace SLDataAPI.Services;

/// <summary>单次文件系统权限收紧的结果状态。</summary>
public enum PathHardenStatus
{
    Hardened = 0,
    SkippedEmptyPath = 1,
    SkippedNotFound = 2,
    SkippedUnsafeDirectory = 3,
    SkippedNotSensitiveFile = 4,
    SkippedSymlink = 5,
    Failed = 6,
}

/// <summary>单次文件系统权限收紧的执行结果（绝不向外抛异常）。</summary>
public readonly struct PathHardenResult
{
    public PathHardenStatus Status { get; }
    public string NormalizedPath { get; }
    public string? ErrorType { get; }
    public int? NativeErrorCode { get; }

    public bool Succeeded => Status == PathHardenStatus.Hardened;

    public PathHardenResult(
        PathHardenStatus status,
        string normalizedPath,
        string? errorType = null,
        int? nativeErrorCode = null)
    {
        Status = status;
        NormalizedPath = normalizedPath ?? "";
        ErrorType = errorType;
        NativeErrorCode = nativeErrorCode;
    }
}

/// <summary>批量权限收紧摘要（供启动/热重载与单元测试统计）。</summary>
public sealed class PathHardenBatchSummary
{
    public int DirectoriesHardened { get; }
    public int DirectoriesSkipped { get; }
    public int DirectoriesFailed { get; }
    public int FilesHardened { get; }
    public int FilesSkipped { get; }
    public int FilesFailed { get; }

    public PathHardenBatchSummary(
        int directoriesHardened,
        int directoriesSkipped,
        int directoriesFailed,
        int filesHardened,
        int filesSkipped,
        int filesFailed)
    {
        DirectoriesHardened = directoriesHardened;
        DirectoriesSkipped = directoriesSkipped;
        DirectoriesFailed = directoriesFailed;
        FilesHardened = filesHardened;
        FilesSkipped = filesSkipped;
        FilesFailed = filesFailed;
    }
}

/// <summary>Windows NTFS ACL 规则目标主体类型（纯逻辑描述，跨平台可测）。</summary>
public enum WindowsAclPrincipalKind
{
    CurrentUser = 0,
    LocalSystem = 1,
    BuiltinAdministrators = 2,
}

/// <summary>Windows NTFS ACL 继承标志（纯逻辑描述，跨平台可测）。</summary>
[Flags]
public enum WindowsAclInheritance
{
    None = 0,
    ContainerInherit = 1,
    ObjectInherit = 2,
}

/// <summary>单条计划写入的 Windows NTFS ACL 允许规则（纯逻辑，跨平台可测）。</summary>
public sealed class WindowsAclRuleSpec
{
    public WindowsAclPrincipalKind Principal { get; }
    public string Sid { get; }
    public string Rights { get; }
    public WindowsAclInheritance Inheritance { get; }
    public string Propagation { get; }
    public bool IsAllow { get; }

    public WindowsAclRuleSpec(
        WindowsAclPrincipalKind principal,
        string sid,
        string rights,
        WindowsAclInheritance inheritance,
        string propagation,
        bool isAllow)
    {
        Principal = principal;
        Sid = sid;
        Rights = rights;
        Inheritance = inheritance;
        Propagation = propagation;
        IsAllow = isAllow;
    }
}

/// <summary>
/// Windows NTFS ACL 收紧计划（纯逻辑，跨平台可测）：
/// 禁用继承且不保留继承项、清空其它主体规则，仅授予当前进程用户、SYSTEM 与 BUILTIN\Administrators 完全控制。
/// </summary>
public sealed class WindowsAclPlan
{
    public bool IsDirectory { get; }
    public bool DisableInheritance { get; }
    public bool PreserveInheritedRules { get; }
    public bool RemoveExistingRules { get; }
    public IReadOnlyList<WindowsAclRuleSpec> Rules { get; }

    public WindowsAclPlan(
        bool isDirectory,
        bool disableInheritance,
        bool preserveInheritedRules,
        bool removeExistingRules,
        IReadOnlyList<WindowsAclRuleSpec> rules)
    {
        IsDirectory = isDirectory;
        DisableInheritance = disableInheritance;
        PreserveInheritedRules = preserveInheritedRules;
        RemoveExistingRules = removeExistingRules;
        Rules = rules;
    }
}

/// <summary>
/// 路径安全守卫上下文（可注入环境变量与平台语义，便于在 Linux 单测中同时覆盖 Windows 与 Unix 路径边界）。
/// </summary>
public sealed class PathSafetyContext
{
    public bool IsWindowsSemantics { get; }
    public IReadOnlyList<string> ForbiddenExactOrAncestorDirs { get; }
    public IReadOnlyList<string> ForbiddenSystemSubtreeRoots { get; }

    public PathSafetyContext(
        bool isWindowsSemantics,
        IEnumerable<string?>? forbiddenExactOrAncestorDirs,
        IEnumerable<string?>? forbiddenSystemSubtreeRoots)
    {
        IsWindowsSemantics = isWindowsSemantics;
        ForbiddenExactOrAncestorDirs = NormalizeList(forbiddenExactOrAncestorDirs, isWindowsSemantics);
        ForbiddenSystemSubtreeRoots = NormalizeList(forbiddenSystemSubtreeRoots, isWindowsSemantics);
    }

    /// <summary>构造基于当前宿主环境的默认安全上下文。</summary>
    public static PathSafetyContext CreateDefault()
    {
        bool isWindows = PathPermissionHardener.IsWindowsPlatform();
        var forbiddenDirs = new List<string?>();
        var systemSubtrees = new List<string?>();

        string? appData = TryGetSpecialFolder(Environment.SpecialFolder.ApplicationData);
        string? localAppData = TryGetSpecialFolder(Environment.SpecialFolder.LocalApplicationData);
        string? commonAppData = TryGetSpecialFolder(Environment.SpecialFolder.CommonApplicationData);
        string? userProfile = TryGetSpecialFolder(Environment.SpecialFolder.UserProfile);
        string? personal = TryGetSpecialFolder(Environment.SpecialFolder.Personal);
        string? desktop = TryGetSpecialFolder(Environment.SpecialFolder.DesktopDirectory);
        string? programFiles = TryGetSpecialFolder(Environment.SpecialFolder.ProgramFiles);
        string? programFilesX86 = TryGetSpecialFolder(Environment.SpecialFolder.ProgramFilesX86);
        string? windowsDir = TryGetSpecialFolder(Environment.SpecialFolder.Windows);
        string? systemDir = TryGetSpecialFolder(Environment.SpecialFolder.System);

        forbiddenDirs.Add(appData);
        forbiddenDirs.Add(localAppData);
        forbiddenDirs.Add(commonAppData);
        forbiddenDirs.Add(userProfile);
        forbiddenDirs.Add(personal);
        forbiddenDirs.Add(desktop);
        forbiddenDirs.Add(programFiles);
        forbiddenDirs.Add(programFilesX86);
        forbiddenDirs.Add(windowsDir);
        forbiddenDirs.Add(systemDir);

        try { forbiddenDirs.Add(Path.GetTempPath()); } catch { /* 忽略 */ }
        try { forbiddenDirs.Add(AppDomain.CurrentDomain.BaseDirectory); } catch { /* 忽略 */ }
        try { forbiddenDirs.Add(Environment.CurrentDirectory); } catch { /* 忽略 */ }

        if (!string.IsNullOrWhiteSpace(appData))
        {
            string scpRoot = CombineSafe(appData!, "SCP Secret Laboratory", isWindows);
            string labApiRoot = CombineSafe(scpRoot, "LabAPI", isWindows);
            forbiddenDirs.Add(scpRoot);
            forbiddenDirs.Add(labApiRoot);
            forbiddenDirs.Add(CombineSafe(labApiRoot, "configs", isWindows));
            forbiddenDirs.Add(CombineSafe(CombineSafe(labApiRoot, "configs", isWindows), "global", isWindows));
            forbiddenDirs.Add(CombineSafe(labApiRoot, "plugins", isWindows));
            forbiddenDirs.Add(CombineSafe(CombineSafe(labApiRoot, "plugins", isWindows), "global", isWindows));
            forbiddenDirs.Add(CombineSafe(labApiRoot, "dependencies", isWindows));
            forbiddenDirs.Add(CombineSafe(CombineSafe(labApiRoot, "dependencies", isWindows), "global", isWindows));
            forbiddenDirs.Add(CombineSafe(scpRoot, "EXILED", isWindows));
        }

        if (isWindows)
        {
            systemSubtrees.Add(windowsDir);
            systemSubtrees.Add(systemDir);
        }
        else
        {
            forbiddenDirs.Add("/");
            forbiddenDirs.Add("/tmp");
            forbiddenDirs.Add("/var");
            forbiddenDirs.Add("/var/tmp");
            forbiddenDirs.Add("/home");
            forbiddenDirs.Add("/root");
            forbiddenDirs.Add("/opt");
            forbiddenDirs.Add("/srv");
            forbiddenDirs.Add("/mnt");
            forbiddenDirs.Add("/media");
            forbiddenDirs.Add("/run");

            systemSubtrees.Add("/etc");
            systemSubtrees.Add("/usr");
            systemSubtrees.Add("/bin");
            systemSubtrees.Add("/sbin");
            systemSubtrees.Add("/lib");
            systemSubtrees.Add("/lib64");
            systemSubtrees.Add("/proc");
            systemSubtrees.Add("/sys");
            systemSubtrees.Add("/dev");
            systemSubtrees.Add("/boot");
        }

        return new PathSafetyContext(isWindows, forbiddenDirs, systemSubtrees);
    }

    private static string? TryGetSpecialFolder(Environment.SpecialFolder folder)
    {
        try
        {
            string value = Environment.GetFolderPath(folder);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    private static string CombineSafe(string left, string right, bool isWindows)
    {
        char sep = isWindows ? '\\' : '/';
        return left.TrimEnd('/', '\\') + sep + right;
    }

    private static IReadOnlyList<string> NormalizeList(IEnumerable<string?>? rawPaths, bool isWindowsSemantics)
    {
        var list = new List<string>();
        if (rawPaths == null)
            return list;

        var seen = new HashSet<string>(isWindowsSemantics ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string? raw in rawPaths)
        {
            if (PathPermissionHardener.TryNormalizePathForSafety(raw, isWindowsSemantics, out string normalized, out _, out _) &&
                seen.Add(normalized))
            {
                list.Add(normalized);
            }
        }
        return list;
    }
}

/// <summary>
/// 操作系统级文件系统权限收紧辅助（纯 BCL，无 Unity / LabAPI / Newtonsoft 依赖，可供单元测试直接链接）。
///
/// 安全策略：
///   - 专用目录（仅限 SLDataAPI 专用目录及其内部专属子目录）：
///       * Windows NTFS：禁用继承（不保留继承项）、移除其它主体规则，仅授予当前进程用户、SYSTEM 与 BUILTIN\Administrators
///         FullControl（InheritanceFlags.ContainerInherit | ObjectInherit，PropagationFlags.None）；
///       * Linux/Unix：经 libc <c>chmod</c> 设为 <c>0700</c>（不派生 Shell）。
///   - 敏感文件（仅限匹配 SLDataAPI 敏感命名规则的文件，含原子替换前的 <c>.tmp</c>）：
///       * Windows NTFS：禁用继承（不保留继承项）、移除其它主体规则，仅授予当前进程用户、SYSTEM 与 BUILTIN\Administrators
///         FullControl（InheritanceFlags.None，PropagationFlags.None）；
///       * Linux/Unix：经 libc <c>chmod</c> 设为 <c>0600</c>。
///   - 严格路径安全守卫：绝不修改共享父目录、系统目录、游戏目录或任何非 SLDataAPI 专属文件；
///     绝不跟随符号链接 / NTFS 重解析点；所有异常均安全兜底并限频输出单条 WARN，绝不中断插件启动或文件 IO。
/// </summary>
public static class PathPermissionHardener
{
    /// <summary>SLDataAPI 专用目录标识段名称（大小写不敏感）。</summary>
    public const string DedicatedFolderName = "SLDataAPI";

    /// <summary>Windows NT AUTHORITY\SYSTEM 已知 SID。</summary>
    public const string LocalSystemSid = "S-1-5-18";

    /// <summary>Windows BUILTIN\Administrators 已知 SID。</summary>
    public const string BuiltinAdministratorsSid = "S-1-5-32-544";

    /// <summary>Unix 专用目录权限：0700 (rwx------)。</summary>
    public const uint UnixDirectoryMode = 0x1C0;

    /// <summary>Unix 敏感文件权限：0600 (rw-------)。</summary>
    public const uint UnixSensitiveFileMode = 0x180;

    private static readonly TimeSpan DefaultWarnThrottleWindow = TimeSpan.FromMinutes(10);
    private const int MaxThrottleKeys = 512;

    private static readonly HashSet<string> ForbiddenLeafDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SCP Secret Laboratory",
        "SCP Secret Laboratory Dedicated Server",
        "SCPSL_Data",
        "Managed",
        "LabAPI",
        "EXILED",
        "plugins",
        "dependencies",
        "global",
        "configs",
        "AppData",
        "Roaming",
        "Local",
        ".config",
        ".local",
        "tmp",
        "temp",
        "etc",
        "var",
        "usr",
        "bin",
        "sbin",
        "lib",
        "lib64",
        "home",
        "root",
        "Windows",
        "System32",
        "Users",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
    };

    private static readonly HashSet<string> ForbiddenNestedSharedSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SCP Secret Laboratory",
        "SCP Secret Laboratory Dedicated Server",
        "SCPSL_Data",
        "Managed",
        "LabAPI",
        "EXILED",
        "plugins",
    };

    private static readonly string[] ExactOrDotSensitiveNames =
    {
        "apikey.config",
        "ip-bans.json",
    };

    private static readonly string[] PrefixWithSuffixSensitiveNames =
    {
        "apikey_once_",
        "sld_tls.",
    };

    private static readonly string[] DelimitedSensitiveStems =
    {
        "control_log",
        "terminal-audit",
        "danger-audit",
        "danger-upload-index",
    };

    private static readonly object ThrottleGate = new object();
    private static readonly Dictionary<string, DateTime> WarnThrottleTimestamps = new Dictionary<string, DateTime>(StringComparer.Ordinal);
    private static readonly Lazy<PathSafetyContext> DefaultContextLazy = new Lazy<PathSafetyContext>(PathSafetyContext.CreateDefault);

    /// <summary>默认告警输出回调（由 Plugin.EnableCore 挂接至 LabAPI Logger.Warn；不得附加重复 [SLDataAPI] 前缀）。</summary>
    public static Action<string>? WarnLogger { get; set; }

    /// <summary>供单元测试注入时钟（生产环境使用 DateTime.UtcNow）。</summary>
    internal static Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

    /// <summary>供单元测试重置告警限频状态。</summary>
    internal static void ResetWarnThrottle()
    {
        lock (ThrottleGate)
            WarnThrottleTimestamps.Clear();
    }

    /// <summary>
    /// 健壮判断当前进程是否运行在 Windows 平台（兼容 .NET Framework 4.8、Unity Mono 与 .NET 8）。
    /// </summary>
    public static bool IsWindowsPlatform()
    {
#if !NETFRAMEWORK
        return OperatingSystem.IsWindows();
#else
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return true;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return false;
        }
        catch
        {
            // 部分旧版 Mono 缺少 RuntimeInformation 时回退至 Environment.OSVersion.Platform
        }

        int p = (int)Environment.OSVersion.Platform;
        if (p == 4 || p == 6 || p == 128) // Unix / MacOSX / legacy Mono Unix
            return false;
        return Environment.OSVersion.Platform == PlatformID.Win32NT;
#endif
    }

    // ────────────── 纯逻辑：Windows ACL 规划（跨平台可单测） ──────────────

    /// <summary>
    /// 构造 Windows NTFS ACL 收紧计划（纯逻辑，不依赖 Windows 运行时）：
    /// 禁用继承且不保留继承规则、清空既有规则，仅授予当前进程用户、SYSTEM 与 BUILTIN\Administrators 完全控制。
    /// 若 <paramref name="currentUserSid"/> 为空则返回 null（未知当前用户 SID 时绝不清空既有 ACL，避免自我锁死）。
    /// </summary>
    public static WindowsAclPlan? BuildWindowsAclPlan(bool isDirectory, string? currentUserSid)
    {
        if (string.IsNullOrWhiteSpace(currentUserSid))
            return null;

        string userSid = currentUserSid!.Trim();
        WindowsAclInheritance inheritance = isDirectory
            ? (WindowsAclInheritance.ContainerInherit | WindowsAclInheritance.ObjectInherit)
            : WindowsAclInheritance.None;

        var rules = new List<WindowsAclRuleSpec>(3);
        var seenSids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (seenSids.Add(userSid))
        {
            WindowsAclPrincipalKind kind =
                string.Equals(userSid, LocalSystemSid, StringComparison.OrdinalIgnoreCase)
                    ? WindowsAclPrincipalKind.LocalSystem
                    : string.Equals(userSid, BuiltinAdministratorsSid, StringComparison.OrdinalIgnoreCase)
                        ? WindowsAclPrincipalKind.BuiltinAdministrators
                        : WindowsAclPrincipalKind.CurrentUser;
            rules.Add(new WindowsAclRuleSpec(kind, userSid, "FullControl", inheritance, "None", isAllow: true));
        }

        if (seenSids.Add(LocalSystemSid))
        {
            rules.Add(new WindowsAclRuleSpec(
                WindowsAclPrincipalKind.LocalSystem,
                LocalSystemSid,
                "FullControl",
                inheritance,
                "None",
                isAllow: true));
        }

        if (seenSids.Add(BuiltinAdministratorsSid))
        {
            rules.Add(new WindowsAclRuleSpec(
                WindowsAclPrincipalKind.BuiltinAdministrators,
                BuiltinAdministratorsSid,
                "FullControl",
                inheritance,
                "None",
                isAllow: true));
        }

        return new WindowsAclPlan(
            isDirectory: isDirectory,
            disableInheritance: true,
            preserveInheritedRules: false,
            removeExistingRules: true,
            rules: rules);
    }

    // ────────────── 纯逻辑：路径与文件名安全守卫（跨平台可单测） ──────────────

    /// <summary>
    /// 判断文件名（或路径的末段）是否属于 SLDataAPI 敏感文件：
    /// <c>apikey.config*</c>、<c>apikey_once_*</c>、<c>ip-bans.json*</c>、<c>sld_tls.*</c>、
    /// <c>control_log*</c>、<c>terminal-audit*</c>、<c>danger-audit*</c>、<c>danger-upload-index*</c>
    /// （含 <c>.tmp</c> / <c>.bak</c> / <c>.bad-*</c> / 轮转变体）。
    /// </summary>
    public static bool IsSensitiveFileName(string? fileNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath))
            return false;

        string raw = fileNameOrPath!.Trim();
        if (raw.IndexOf('\0') >= 0)
            return false;
        if (raw.EndsWith("/", StringComparison.Ordinal) || raw.EndsWith("\\", StringComparison.Ordinal))
            return false;

        int slash = Math.Max(raw.LastIndexOf('/'), raw.LastIndexOf('\\'));
        string name = slash >= 0 ? raw.Substring(slash + 1) : raw;
        if (name.Length == 0 || name == "." || name == "..")
            return false;

        for (int i = 0; i < ExactOrDotSensitiveNames.Length; i++)
        {
            string exact = ExactOrDotSensitiveNames[i];
            if (string.Equals(name, exact, StringComparison.OrdinalIgnoreCase))
                return true;
            if (name.Length > exact.Length + 1 &&
                name[exact.Length] == '.' &&
                name.StartsWith(exact, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        for (int i = 0; i < PrefixWithSuffixSensitiveNames.Length; i++)
        {
            string prefix = PrefixWithSuffixSensitiveNames[i];
            if (name.Length > prefix.Length &&
                name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        for (int i = 0; i < DelimitedSensitiveStems.Length; i++)
        {
            string stem = DelimitedSensitiveStems[i];
            if (string.Equals(name, stem, StringComparison.OrdinalIgnoreCase))
                return true;
            if (name.Length > stem.Length + 1 &&
                name.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
            {
                char sep = name[stem.Length];
                if (sep == '.' || sep == '_' || sep == '-')
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 判断目录路径是否满足 SLDataAPI 专用目录安全守卫：
    /// 必须为绝对路径、非根目录、非共享/系统/用户/游戏目录及其祖先、末段非共享保留目录名，
    /// 且本身名为 <c>SLDataAPI</c> 或严格位于合法的 <c>SLDataAPI</c> 专用目录之内。
    /// </summary>
    public static bool IsSafeDedicatedDirectory(string? dirPath, PathSafetyContext? context = null) =>
        TryValidateDedicatedDirectory(dirPath, context ?? DefaultContextLazy.Value, out _, out _, out _);

    /// <summary>
    /// 判断文件路径是否满足 SLDataAPI 敏感文件安全守卫：
    /// 必须为绝对路径、非系统只读子树内、非根目录直属文件，且文件名命中 <see cref="IsSensitiveFileName"/>。
    /// </summary>
    public static bool IsSafeSensitiveFile(string? filePath, PathSafetyContext? context = null) =>
        TryValidateSensitiveFile(filePath, context ?? DefaultContextLazy.Value, out _, out _, out _);

    // ────────────── 文件系统执行入口（尽最大努力，绝不抛出） ──────────────

    /// <summary>尽力收紧单个 SLDataAPI 专用目录权限（仅返回是否实际完成收紧）。</summary>
    public static bool TryHardenDirectory(string? dirPath, Action<string>? warnLog = null) =>
        HardenDirectory(dirPath, context: null, warnLog: warnLog).Succeeded;

    /// <summary>尽力收紧单个 SLDataAPI 敏感文件权限（仅返回是否实际完成收紧）。</summary>
    public static bool TryHardenSensitiveFile(string? filePath, Action<string>? warnLog = null) =>
        HardenSensitiveFile(filePath, context: null, warnLog: warnLog).Succeeded;

    /// <summary>尽力收紧某文件所属父目录（仅当父目录通过 SLDataAPI 专用目录安全守卫时才操作；误配到共享目录时静默跳过）。</summary>
    public static PathHardenResult HardenDedicatedParentDirectoryOf(
        string? filePath,
        PathSafetyContext? context = null,
        Action<string>? warnLog = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return new PathHardenResult(PathHardenStatus.SkippedEmptyPath, "");

        string? parent;
        try
        {
            parent = Path.GetDirectoryName(filePath!.Trim());
        }
        catch
        {
            return new PathHardenResult(PathHardenStatus.SkippedUnsafeDirectory, "");
        }

        if (string.IsNullOrWhiteSpace(parent))
            return new PathHardenResult(PathHardenStatus.SkippedUnsafeDirectory, "");

        return HardenDirectory(parent, context, warnLog);
    }

    /// <summary>
    /// 尽力收紧单个 SLDataAPI 专用目录权限，返回详细状态结果。
    /// 不存在的目录、非专用目录、共享/系统/游戏目录与符号链接均安全跳过，绝不抛出异常。
    /// </summary>
    public static PathHardenResult HardenDirectory(
        string? dirPath,
        PathSafetyContext? context = null,
        Action<string>? warnLog = null)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return new PathHardenResult(PathHardenStatus.SkippedEmptyPath, "");

        PathSafetyContext ctx = context ?? DefaultContextLazy.Value;
        if (!TryValidateDedicatedDirectory(dirPath, ctx, out string normalized, out int dedicatedRootIdx, out string[] segments))
            return new PathHardenResult(PathHardenStatus.SkippedUnsafeDirectory, normalized);

        string fsPath;
        try
        {
            fsPath = Path.GetFullPath(normalized);
        }
        catch (Exception ex)
        {
            EmitThrottledWarn("dir", normalized, ex.GetType().Name, isPlatformWide: false,
                $"收紧目录权限失败（已跳过，不影响运行）：{normalized}（{ex.GetType().Name}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalized, ex.GetType().Name);
        }

        if (HasSymlinkAtOrUnderDedicatedRoot(fsPath, ctx.IsWindowsSemantics, dedicatedRootIdx, segments))
        {
            EmitThrottledWarn("symlink-dir", normalized, "Symlink", isPlatformWide: false,
                $"检测到符号链接或重解析点，已跳过目录权限收紧：{normalized}", warnLog);
            return new PathHardenResult(PathHardenStatus.SkippedSymlink, normalized);
        }

        if (!Directory.Exists(fsPath))
            return new PathHardenResult(PathHardenStatus.SkippedNotFound, normalized);

        return ApplyPermissionsCore(fsPath, normalized, isDirectory: true, warnLog);
    }

    /// <summary>
    /// 尽力收紧单个 SLDataAPI 敏感文件权限，返回详细状态结果。
    /// 不存在的文件、非敏感文件名、系统子树内文件与符号链接均安全跳过，绝不抛出异常。
    /// </summary>
    public static PathHardenResult HardenSensitiveFile(
        string? filePath,
        PathSafetyContext? context = null,
        Action<string>? warnLog = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return new PathHardenResult(PathHardenStatus.SkippedEmptyPath, "");

        PathSafetyContext ctx = context ?? DefaultContextLazy.Value;
        if (!TryValidateSensitiveFile(filePath, ctx, out string normalized, out int dedicatedRootIdx, out string[] segments))
            return new PathHardenResult(PathHardenStatus.SkippedNotSensitiveFile, normalized);

        string fsPath;
        try
        {
            fsPath = Path.GetFullPath(normalized);
        }
        catch (Exception ex)
        {
            EmitThrottledWarn("file", normalized, ex.GetType().Name, isPlatformWide: false,
                $"收紧敏感文件权限失败（已跳过，不影响运行）：{normalized}（{ex.GetType().Name}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalized, ex.GetType().Name);
        }

        if (HasSymlinkAtOrUnderDedicatedRoot(fsPath, ctx.IsWindowsSemantics, dedicatedRootIdx, segments))
        {
            EmitThrottledWarn("symlink-file", normalized, "Symlink", isPlatformWide: false,
                $"检测到符号链接或重解析点，已跳过敏感文件权限收紧：{normalized}", warnLog);
            return new PathHardenResult(PathHardenStatus.SkippedSymlink, normalized);
        }

        if (!File.Exists(fsPath))
            return new PathHardenResult(PathHardenStatus.SkippedNotFound, normalized);

        return ApplyPermissionsCore(fsPath, normalized, isDirectory: false, warnLog);
    }

    /// <summary>
    /// 启动 / 配置热重载批量权限收紧：
    ///   1) 对所有候选目录逐一校验后收紧（仅 SLDataAPI 专用目录生效，共享/系统/自定义外部目录自动跳过）；
    ///   2) 对所有显式传入的敏感文件先尽力收紧其专用父目录（若安全）再收紧文件自身；
    ///   3) 可选扫描各已通过校验的专用目录直接子文件，补齐遗留的 <c>apikey_once_*</c>、<c>sld_tls.*.bad-*</c> 等敏感文件。
    /// </summary>
    public static PathHardenBatchSummary HardenAll(
        IEnumerable<string?>? directories,
        IEnumerable<string?>? sensitiveFiles,
        bool scanDedicatedDirectoriesForSensitiveFiles = true,
        PathSafetyContext? context = null,
        Action<string>? warnLog = null)
    {
        PathSafetyContext ctx = context ?? DefaultContextLazy.Value;
        StringComparer cmp = ctx.IsWindowsSemantics ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        var processedDirs = new HashSet<string>(cmp);
        var discoveredFiles = new List<string>();
        int dirsHardened = 0, dirsSkipped = 0, dirsFailed = 0;

        void ProcessDir(string? rawDir)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
                return;

            string key = TryNormalizePathForSafety(rawDir, ctx.IsWindowsSemantics, out string norm, out _, out _)
                ? norm
                : rawDir!.Trim();
            if (!processedDirs.Add(key))
                return;

            PathHardenResult res = HardenDirectory(rawDir, ctx, warnLog);
            if (res.Status == PathHardenStatus.Hardened)
            {
                dirsHardened++;
                if (scanDedicatedDirectoriesForSensitiveFiles)
                    CollectDirectSensitiveFiles(res.NormalizedPath, discoveredFiles);
            }
            else if (res.Status == PathHardenStatus.Failed)
            {
                dirsFailed++;
                // 即便平台不支持收紧目录权限（如 FAT32/受限容器），仍可扫描该安全目录内的敏感文件按需收紧
                if (scanDedicatedDirectoriesForSensitiveFiles && Directory.Exists(res.NormalizedPath))
                    CollectDirectSensitiveFiles(res.NormalizedPath, discoveredFiles);
            }
            else
            {
                dirsSkipped++;
            }
        }

        if (directories != null)
        {
            foreach (string? dir in directories)
                ProcessDir(dir);
        }

        var processedFiles = new HashSet<string>(cmp);
        int filesHardened = 0, filesSkipped = 0, filesFailed = 0;

        void ProcessFile(string? rawFile, bool alsoTryDedicatedParent)
        {
            if (string.IsNullOrWhiteSpace(rawFile))
                return;

            if (alsoTryDedicatedParent)
            {
                try
                {
                    string? parent = Path.GetDirectoryName(rawFile!.Trim());
                    if (!string.IsNullOrWhiteSpace(parent))
                        ProcessDir(parent);
                }
                catch
                {
                    // 忽略异常路径
                }
            }

            string key = TryNormalizePathForSafety(rawFile, ctx.IsWindowsSemantics, out string norm, out _, out _)
                ? norm
                : rawFile!.Trim();
            if (!processedFiles.Add(key))
                return;

            PathHardenResult res = HardenSensitiveFile(rawFile, ctx, warnLog);
            if (res.Status == PathHardenStatus.Hardened)
                filesHardened++;
            else if (res.Status == PathHardenStatus.Failed)
                filesFailed++;
            else
                filesSkipped++;
        }

        if (sensitiveFiles != null)
        {
            foreach (string? file in sensitiveFiles)
                ProcessFile(file, alsoTryDedicatedParent: true);
        }

        for (int i = 0; i < discoveredFiles.Count; i++)
            ProcessFile(discoveredFiles[i], alsoTryDedicatedParent: false);

        return new PathHardenBatchSummary(
            dirsHardened, dirsSkipped, dirsFailed,
            filesHardened, filesSkipped, filesFailed);
    }

    private static void CollectDirectSensitiveFiles(string directoryPath, List<string> target)
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(directoryPath))
            {
                if (IsSensitiveFileName(Path.GetFileName(f)))
                    target.Add(f);
            }
        }
        catch
        {
            // 扫描失败忽略，不影响主流程
        }
    }

    // ────────────── 路径安全内部实现 ──────────────

    private static bool TryValidateDedicatedDirectory(
        string? dirPath,
        PathSafetyContext ctx,
        out string normalized,
        out int dedicatedRootSegmentIndex,
        out string[] segments)
    {
        normalized = "";
        dedicatedRootSegmentIndex = -1;
        segments = Array.Empty<string>();

        if (!TryNormalizePathForSafety(dirPath, ctx.IsWindowsSemantics, out normalized, out string root, out segments))
            return false;

        if (segments.Length == 0)
            return false;

        if (IsInOrAncestorOfAny(normalized, ctx.ForbiddenSystemSubtreeRoots, ctx.IsWindowsSemantics))
            return false;

        if (IsSameOrAncestorOfAny(normalized, ctx.ForbiddenExactOrAncestorDirs, ctx.IsWindowsSemantics))
            return false;

        string leaf = segments[segments.Length - 1];
        if (ForbiddenLeafDirectoryNames.Contains(leaf))
            return false;

        // 必须存在一个合法的 "SLDataAPI" 专用根段（且该段本身也不得等于或包含任何禁止共享/系统/用户目录）
        for (int i = 0; i < segments.Length; i++)
        {
            if (!string.Equals(segments[i], DedicatedFolderName, StringComparison.OrdinalIgnoreCase))
                continue;

            string prefixPath = BuildPathFromSegments(root, segments, i + 1, ctx.IsWindowsSemantics);
            if (IsInOrAncestorOfAny(prefixPath, ctx.ForbiddenSystemSubtreeRoots, ctx.IsWindowsSemantics))
                continue;
            if (IsSameOrAncestorOfAny(prefixPath, ctx.ForbiddenExactOrAncestorDirs, ctx.IsWindowsSemantics))
                continue;

            // 若位于 SLDataAPI 内部，后续路径段也不得包含共享游戏/框架目录名
            bool hasForbiddenNested = false;
            for (int j = i + 1; j < segments.Length; j++)
            {
                if (ForbiddenNestedSharedSegments.Contains(segments[j]))
                {
                    hasForbiddenNested = true;
                    break;
                }
            }
            if (hasForbiddenNested)
                continue;

            dedicatedRootSegmentIndex = i;
            return true;
        }

        return false;
    }

    private static bool TryValidateSensitiveFile(
        string? filePath,
        PathSafetyContext ctx,
        out string normalized,
        out int dedicatedRootSegmentIndex,
        out string[] segments)
    {
        normalized = "";
        dedicatedRootSegmentIndex = -1;
        segments = Array.Empty<string>();

        if (!TryNormalizePathForSafety(filePath, ctx.IsWindowsSemantics, out normalized, out string root, out segments))
            return false;

        // 绝不修改根目录直属文件（如 /apikey.config 或 C:\apikey.config）
        if (segments.Length < 2)
            return false;

        if (IsInOrAncestorOfAny(normalized, ctx.ForbiddenSystemSubtreeRoots, ctx.IsWindowsSemantics))
            return false;

        string fileName = segments[segments.Length - 1];
        if (!IsSensitiveFileName(fileName))
            return false;

        // 顺带记录合法 SLDataAPI 专用根段位置，供符号链接检查覆盖 SLDataAPI 边界下的每一级目录
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (!string.Equals(segments[i], DedicatedFolderName, StringComparison.OrdinalIgnoreCase))
                continue;

            string prefixPath = BuildPathFromSegments(root, segments, i + 1, ctx.IsWindowsSemantics);
            if (IsInOrAncestorOfAny(prefixPath, ctx.ForbiddenSystemSubtreeRoots, ctx.IsWindowsSemantics))
                continue;
            if (IsSameOrAncestorOfAny(prefixPath, ctx.ForbiddenExactOrAncestorDirs, ctx.IsWindowsSemantics))
                continue;

            dedicatedRootSegmentIndex = i;
            break;
        }

        return true;
    }

    internal static bool TryNormalizePathForSafety(
        string? rawPath,
        bool windowsSemantics,
        out string normalized,
        out string root,
        out string[] segments)
    {
        normalized = "";
        root = "";
        segments = Array.Empty<string>();

        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string trimmed = rawPath!.Trim();
        if (trimmed.IndexOf('\0') >= 0)
            return false;

        string remainder;
        if (windowsSemantics)
        {
            if (trimmed.Length >= 3 &&
                IsAsciiLetter(trimmed[0]) &&
                trimmed[1] == ':' &&
                (trimmed[2] == '\\' || trimmed[2] == '/'))
            {
                root = char.ToUpperInvariant(trimmed[0]) + ":\\";
                remainder = trimmed.Substring(3);
            }
            else if (trimmed.Length == 2 && IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
            {
                // 纯盘符 "C:" 视为根，后续会被 segments.Length == 0 拒绝
                root = char.ToUpperInvariant(trimmed[0]) + ":\\";
                remainder = "";
            }
            else if ((trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                      trimmed.StartsWith("//", StringComparison.Ordinal)) &&
                     trimmed.Length > 2)
            {
                string uncBody = trimmed.Substring(2);
                string[] uncParts = uncBody.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (uncParts.Length < 2)
                    return false;
                root = "\\\\" + uncParts[0] + "\\" + uncParts[1];
                remainder = uncParts.Length > 2
                    ? string.Join("\\", uncParts, 2, uncParts.Length - 2)
                    : "";
            }
            else
            {
                // 拒绝相对路径或盘符相对路径（如 "C:foo"）
                return false;
            }
        }
        else
        {
            if (!trimmed.StartsWith("/", StringComparison.Ordinal))
                return false;
            root = "/";
            remainder = trimmed.Substring(1);
        }

        char[] splitChars = windowsSemantics ? new[] { '\\', '/' } : new[] { '/' };
        string[] rawParts = remainder.Split(splitChars, StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(rawParts.Length);
        for (int i = 0; i < rawParts.Length; i++)
        {
            string part = rawParts[i];
            if (part == ".")
                continue;
            if (part == "..")
            {
                if (stack.Count > 0)
                    stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(part);
        }

        segments = stack.ToArray();
        normalized = BuildPathFromSegments(root, segments, segments.Length, windowsSemantics);
        return normalized.Length > 0;
    }

    private static string BuildPathFromSegments(string root, string[] segments, int count, bool windowsSemantics)
    {
        if (count <= 0)
            return root;

        char sep = windowsSemantics ? '\\' : '/';
        if (root.EndsWith("/", StringComparison.Ordinal) || root.EndsWith("\\", StringComparison.Ordinal))
            return root + string.Join(sep.ToString(), segments, 0, count);

        return root + sep + string.Join(sep.ToString(), segments, 0, count);
    }

    private static bool IsAsciiLetter(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static bool IsInOrAncestorOfAny(string candidate, IReadOnlyList<string> roots, bool windowsSemantics)
    {
        for (int i = 0; i < roots.Count; i++)
        {
            string r = roots[i];
            if (IsSameOrAncestor(r, candidate, windowsSemantics) ||
                IsSameOrAncestor(candidate, r, windowsSemantics))
                return true;
        }
        return false;
    }

    private static bool IsSameOrAncestorOfAny(string candidate, IReadOnlyList<string> targets, bool windowsSemantics)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            if (IsSameOrAncestor(candidate, targets[i], windowsSemantics))
                return true;
        }
        return false;
    }

    private static bool IsSameOrAncestor(string ancestor, string descendant, bool windowsSemantics)
    {
        if (string.IsNullOrEmpty(ancestor) || string.IsNullOrEmpty(descendant))
            return false;

        StringComparison cmp = windowsSemantics ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(ancestor, descendant, cmp))
            return true;

        char last = ancestor[ancestor.Length - 1];
        if (last == '/' || last == '\\')
            return descendant.StartsWith(ancestor, cmp);

        return descendant.Length > ancestor.Length &&
               descendant.StartsWith(ancestor, cmp) &&
               (descendant[ancestor.Length] == '/' || descendant[ancestor.Length] == '\\');
    }

    // ────────────── 符号链接 / 重解析点检查（绝不跟随） ──────────────

    /// <summary>检测单个路径本身是否为符号链接或 NTFS 重解析点（绝不跟随目标）。</summary>
    public static bool IsSymbolicLinkOrReparsePoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string target = path!.Trim();
        if (!IsWindowsPlatform())
        {
            try
            {
                byte[] probe = new byte[1];
                IntPtr len = NativeReadLink(target, probe, (UIntPtr)probe.Length);
                if (len.ToInt64() >= 0)
                    return true;
            }
            catch (DllNotFoundException)
            {
                // 非标准 libc 环境，回退至 File.GetAttributes
            }
            catch (EntryPointNotFoundException)
            {
                // 回退至 File.GetAttributes
            }
            catch
            {
                // 忽略并继续走属性检查
            }
        }

        try
        {
            FileAttributes attrs = File.GetAttributes(target);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasSymlinkAtOrUnderDedicatedRoot(
        string fsPath,
        bool windowsSemantics,
        int dedicatedRootSegmentIndex,
        string[] segments)
    {
        if (IsSymbolicLinkOrReparsePoint(fsPath))
            return true;

        if (dedicatedRootSegmentIndex < 0 || dedicatedRootSegmentIndex >= segments.Length)
            return false;

        if (!TryNormalizePathForSafety(fsPath, windowsSemantics, out _, out string root, out string[] fsSegments))
            return false;

        // 仅检查从 SLDataAPI 专用根段到目标自身的各级路径，避免误拒系统级符号链接（如 /tmp -> /private/tmp）
        int start = Math.Min(dedicatedRootSegmentIndex, fsSegments.Length - 1);
        for (int i = start; i < fsSegments.Length; i++)
        {
            string stepPath = BuildPathFromSegments(root, fsSegments, i + 1, windowsSemantics);
            if (IsSymbolicLinkOrReparsePoint(stepPath))
                return true;
        }

        return false;
    }

    // ────────────── OS 级权限应用（Windows NTFS ACL / Unix libc chmod） ──────────────

    private static PathHardenResult ApplyPermissionsCore(
        string fsPath,
        string normalizedPath,
        bool isDirectory,
        Action<string>? warnLog)
    {
        if (IsWindowsPlatform())
            return ApplyWindowsAclSafe(fsPath, normalizedPath, isDirectory, warnLog);

        return ApplyUnixChmodSafe(fsPath, normalizedPath, isDirectory, warnLog);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PathHardenResult ApplyWindowsAclSafe(
        string fsPath,
        string normalizedPath,
        bool isDirectory,
        Action<string>? warnLog)
    {
#if NETFRAMEWORK
        string kind = isDirectory ? "dir" : "file";
        string label = isDirectory ? "目录" : "敏感文件";
        try
        {
            using WindowsIdentity? identity = WindowsIdentity.GetCurrent();
            SecurityIdentifier? currentUser = identity?.User;
            if (currentUser == null)
            {
                EmitThrottledWarn(kind, normalizedPath, "NoCurrentIdentity", isPlatformWide: true,
                    $"无法获取当前进程 Windows 用户标识，已跳过{label}权限收紧：{normalizedPath}", warnLog);
                return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, "NoCurrentIdentity");
            }

            WindowsAclPlan? plan = BuildWindowsAclPlan(isDirectory, currentUser.Value);
            if (plan == null)
                return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, "InvalidAclPlan");

            if (isDirectory)
            {
                DirectorySecurity security = Directory.GetAccessControl(fsPath, AccessControlSections.Access);
                ApplyWindowsPlanToSecurity(security, plan, currentUser);
                Directory.SetAccessControl(fsPath, security);
            }
            else
            {
                FileSecurity security = File.GetAccessControl(fsPath, AccessControlSections.Access);
                ApplyWindowsPlanToSecurity(security, plan, currentUser);
                File.SetAccessControl(fsPath, security);
            }

            return new PathHardenResult(PathHardenStatus.Hardened, normalizedPath);
        }
        catch (Exception ex) when (IsRecoverablePermissionException(ex))
        {
            bool platformWide = ex is PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException;
            EmitThrottledWarn(kind, normalizedPath, ex.GetType().Name, platformWide,
                $"收紧{label}权限失败（已跳过，不影响运行）：{normalizedPath}（{ex.GetType().Name}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, ex.GetType().Name);
        }
        catch (Exception ex)
        {
            EmitThrottledWarn(kind, normalizedPath, ex.GetType().Name, isPlatformWide: false,
                $"收紧{label}权限失败（已跳过，不影响运行）：{normalizedPath}（{ex.GetType().Name}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, ex.GetType().Name);
        }
#else
        // 单元测试项目以 net8.0 运行在 Linux；若有人在 Windows 上以 net8.0 运行测试则跳过 NTFS ACL 原生调用
        return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, nameof(PlatformNotSupportedException));
#endif
    }

#if NETFRAMEWORK
    private static void ApplyWindowsPlanToSecurity(
        FileSystemSecurity security,
        WindowsAclPlan plan,
        SecurityIdentifier currentUser)
    {
        security.SetAccessRuleProtection(
            isProtected: plan.DisableInheritance,
            preserveInheritance: plan.PreserveInheritedRules);

        if (plan.RemoveExistingRules)
        {
            AuthorizationRuleCollection existing = security.GetAccessRules(
                includeExplicit: true,
                includeInherited: true,
                typeof(SecurityIdentifier));
            var purged = new HashSet<IdentityReference>();
            foreach (AuthorizationRule rule in existing)
            {
                if (rule is FileSystemAccessRule fsRule)
                {
                    if (fsRule.IdentityReference != null && purged.Add(fsRule.IdentityReference))
                    {
                        try { security.PurgeAccessRules(fsRule.IdentityReference); }
                        catch { /* 无法整组清除时下方逐条移除 */ }
                    }
                    try { security.RemoveAccessRuleSpecific(fsRule); }
                    catch { /* 个别内置项可能无法移除 */ }
                }
            }
        }

        for (int i = 0; i < plan.Rules.Count; i++)
        {
            WindowsAclRuleSpec spec = plan.Rules[i];
            SecurityIdentifier sid = spec.Principal switch
            {
                WindowsAclPrincipalKind.LocalSystem => new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                WindowsAclPrincipalKind.BuiltinAdministrators => new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                _ => currentUser,
            };

            InheritanceFlags inheritance = InheritanceFlags.None;
            if ((spec.Inheritance & WindowsAclInheritance.ContainerInherit) != 0)
                inheritance |= InheritanceFlags.ContainerInherit;
            if ((spec.Inheritance & WindowsAclInheritance.ObjectInherit) != 0)
                inheritance |= InheritanceFlags.ObjectInherit;

            var rule = new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow);
            security.AddAccessRule(rule);
        }
    }
#endif

    private static PathHardenResult ApplyUnixChmodSafe(
        string fsPath,
        string normalizedPath,
        bool isDirectory,
        Action<string>? warnLog)
    {
        string kind = isDirectory ? "dir" : "file";
        string label = isDirectory ? "目录" : "敏感文件";
        uint mode = isDirectory ? UnixDirectoryMode : UnixSensitiveFileMode;

        try
        {
            int rc = NativeChmod(fsPath, mode);
            if (rc == 0)
                return new PathHardenResult(PathHardenStatus.Hardened, normalizedPath);

            int errno = Marshal.GetLastWin32Error();
            bool platformWide = IsPlatformWideUnixErrno(errno);
            EmitThrottledWarn(kind, normalizedPath, "errno=" + errno, platformWide,
                $"收紧{label}权限失败（已跳过，不影响运行）：{normalizedPath}（errno={errno}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, "UnixChmodFailed", errno);
        }
        catch (Exception ex) when (IsRecoverablePermissionException(ex))
        {
            bool platformWide = ex is PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException;
            EmitThrottledWarn(kind, normalizedPath, ex.GetType().Name, platformWide,
                $"收紧{label}权限失败（已跳过，不影响运行）：{normalizedPath}（{ex.GetType().Name}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, ex.GetType().Name);
        }
        catch (Exception ex)
        {
            EmitThrottledWarn(kind, normalizedPath, ex.GetType().Name, isPlatformWide: false,
                $"收紧{label}权限失败（已跳过，不影响运行）：{normalizedPath}（{ex.GetType().Name}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, ex.GetType().Name);
        }
    }

    private static bool IsRecoverablePermissionException(Exception ex)
    {
        if (ex is UnauthorizedAccessException
            or PlatformNotSupportedException
            or IOException
            or DllNotFoundException
            or EntryPointNotFoundException
            or SecurityException
            or NotSupportedException)
            return true;

#if NETFRAMEWORK
        if (ex is IdentityNotMappedException or PrivilegeNotHeldException)
            return true;
#endif
        return false;
    }

    private static bool IsPlatformWideUnixErrno(int errno) =>
        // EROFS(30) / ENOSYS(38) / ENOTSUP(45 on BSD/macOS) / EOPNOTSUPP(95 on Linux)
        errno == 30 || errno == 38 || errno == 45 || errno == 95;

    private static void EmitThrottledWarn(
        string kind,
        string normalizedPath,
        string errorTag,
        bool isPlatformWide,
        string message,
        Action<string>? overrideLogger)
    {
        Action<string>? logger = overrideLogger ?? WarnLogger;
        if (logger == null)
            return;

        string key = isPlatformWide
            ? "platform|" + errorTag
            : kind + "|" + normalizedPath + "|" + errorTag;

        DateTime now = UtcNowProvider();
        lock (ThrottleGate)
        {
            if (WarnThrottleTimestamps.TryGetValue(key, out DateTime lastUtc) &&
                now - lastUtc < DefaultWarnThrottleWindow)
            {
                return;
            }

            if (WarnThrottleTimestamps.Count >= MaxThrottleKeys)
            {
                var expired = new List<string>();
                foreach (var kv in WarnThrottleTimestamps)
                {
                    if (now - kv.Value >= DefaultWarnThrottleWindow)
                        expired.Add(kv.Key);
                }
                for (int i = 0; i < expired.Count; i++)
                    WarnThrottleTimestamps.Remove(expired[i]);

                if (WarnThrottleTimestamps.Count >= MaxThrottleKeys)
                    WarnThrottleTimestamps.Clear();
            }

            WarnThrottleTimestamps[key] = now;
        }

        try { logger(message); }
        catch { /* 日志回调异常绝不向外传播 */ }
    }

    // ────────────── Unix libc P/Invoke（不派生 Shell） ──────────────

    [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
    private static extern int NativeChmod(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        uint mode);

    [DllImport("libc", EntryPoint = "readlink", SetLastError = true)]
    private static extern IntPtr NativeReadLink(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        byte[] buf,
        UIntPtr bufsiz);
}
