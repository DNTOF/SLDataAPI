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
///       * Windows NTFS：直接经 Win32 advapi32.dll（不依赖 System.Security.AccessControl、不派生子进程）
///         写入受保护 DACL（<c>D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;&lt;userSid&gt;)</c>），
///         禁用继承并移除其它主体规则，仅授予 SYSTEM、BUILTIN\Administrators 与当前进程用户完全控制；
///       * Linux/Unix：经 libc <c>chmod</c> 设为 <c>0700</c>（不派生 Shell）。
///   - 敏感文件（仅限匹配 SLDataAPI 敏感命名规则的文件，含原子替换前的 <c>.tmp</c>）：
///       * Windows NTFS：直接经 Win32 advapi32.dll 写入受保护 DACL
///         （<c>D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;&lt;userSid&gt;)</c>，无继承标志）；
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
    private const int MaxWindowsSidLength = 184;
    private const int MinWindowsSidSegmentsAfterPrefix = 2;
    private const int MaxWindowsSidSegmentsAfterPrefix = 16;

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
    private static volatile string? _cachedWindowsUserSid;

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

    // ────────────── 纯逻辑：Windows SDDL 构造与 SID 校验（跨平台可单测） ──────────────

    /// <summary>
    /// 校验 Windows 字符串 SID 格式（防止非法字符或 SDDL 注入）：
    /// 必须以 <c>S-1-</c> 开头，仅包含 ASCII 数字与连字符 <c>-</c>，
    /// 具备 1 个标识符颁发机构与 1..15 个子颁发机构段，且长度不超过 184 字符。
    /// </summary>
    public static bool IsValidWindowsSid(string? sid)
    {
        if (string.IsNullOrEmpty(sid))
            return false;

        string s = sid!;
        if (s.Length < 7 || s.Length > MaxWindowsSidLength)
            return false;

        if (!s.StartsWith("S-1-", StringComparison.Ordinal))
            return false;

        int segmentCount = 0;
        int currentSegmentLen = 0;
        for (int i = 4; i < s.Length; i++)
        {
            char c = s[i];
            if (c >= '0' && c <= '9')
            {
                currentSegmentLen++;
            }
            else if (c == '-')
            {
                if (currentSegmentLen == 0)
                    return false;
                segmentCount++;
                if (segmentCount >= MaxWindowsSidSegmentsAfterPrefix)
                    return false;
                currentSegmentLen = 0;
            }
            else
            {
                return false;
            }
        }

        if (currentSegmentLen == 0)
            return false;

        segmentCount++;
        return segmentCount >= MinWindowsSidSegmentsAfterPrefix &&
               segmentCount <= MaxWindowsSidSegmentsAfterPrefix;
    }

    /// <summary>
    /// 构造 Windows NTFS 受保护 DACL 的 SDDL 字符串（纯逻辑，不依赖 Windows 运行时）：
    ///   - 目录：<c>D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;&lt;userSid&gt;)</c>；
    ///   - 文件：<c>D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;&lt;userSid&gt;)</c>。
    /// 若当前用户 SID 已是 <c>S-1-5-18</c>（SYSTEM）或 <c>S-1-5-32-544</c>（BUILTIN\Administrators），
    /// 则跳过重复的 &lt;userSid&gt; ACE；若 <paramref name="currentUserSid"/> 为空或格式非法则返回 null（避免自我锁死或 SDDL 注入）。
    /// </summary>
    public static string? BuildWindowsDaclSddl(bool isDirectory, string? currentUserSid)
    {
        if (!IsValidWindowsSid(currentUserSid))
            return null;

        string userSid = currentUserSid!;
        string inheritFlags = isDirectory ? "OICI" : "";
        bool coveredByBuiltins =
            string.Equals(userSid, LocalSystemSid, StringComparison.Ordinal) ||
            string.Equals(userSid, BuiltinAdministratorsSid, StringComparison.Ordinal);

        if (coveredByBuiltins)
            return $"D:P(A;{inheritFlags};FA;;;SY)(A;{inheritFlags};FA;;;BA)";

        return $"D:P(A;{inheritFlags};FA;;;SY)(A;{inheritFlags};FA;;;BA)(A;{inheritFlags};FA;;;{userSid})";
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
    /// 在写入任何敏感内容之前，先以收紧权限创建空文件：
    ///   - 拒绝跟随符号链接或重解析点（若目标已存在且为符号链接直接抛 <see cref="IOException"/>）；
    ///   - Linux/Unix（.NET 8+）：通过 <c>UnixCreateMode = 0600</c> 直接以 <c>0600</c> 权限原子建空文件；
    ///   - Linux/Unix（.NET Framework / Unity Mono）：优先经 libc <c>creat(path, 0600)</c> 直接以 <c>0600</c> 创建，
    ///     若不可用则回退为先建 0 字节空文件再立即 <c>chmod 0600</c>；
    ///   - Windows：创建 0 字节空文件后立即写入受保护 NTFS DACL；
    /// 确保敏感字节落盘前权限已收紧，消除先写明文后 <c>chmod</c> 的权限暴露窗口。
    /// </summary>
    public static void CreateHardenedEmptySensitiveFile(string filePath, Action<string>? warnLog = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("文件路径不能为空", nameof(filePath));

        string target = filePath.Trim();
        if (IsSymbolicLinkOrReparsePoint(target))
            throw new IOException("拒绝在符号链接或重解析点上创建敏感文件");

        if (File.Exists(target))
            File.Delete(target);

#if !NETFRAMEWORK
        if (!OperatingSystem.IsWindows())
        {
            using (new FileStream(target, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                // 仅以 0600 创建 0 字节空文件
            }
        }
        else
        {
            using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                // 创建 0 字节空文件，随后立即写入受保护 DACL
            }
        }
#else
        if (!IsWindowsPlatform())
        {
            bool createdViaLibc = false;
            try
            {
                int fd = NativeCreat(target, UnixSensitiveFileMode);
                if (fd >= 0)
                {
                    try { NativeClose(fd); } catch { /* 忽略关闭异常 */ }
                    createdViaLibc = true;
                }
            }
            catch (DllNotFoundException)
            {
                // 非标准 libc 环境，回退至建空文件后 chmod
            }
            catch (EntryPointNotFoundException)
            {
                // 回退至建空文件后 chmod
            }

            if (!createdViaLibc)
            {
                using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    // 创建 0 字节空文件，随后立即收紧权限
                }
            }
        }
        else
        {
            using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                // 创建 0 字节空文件，随后立即写入受保护 DACL
            }
        }
#endif

        // 在写入任何敏感字节前强制收紧权限（Windows 写 DACL；Unix 双重兜底 0600）
        TryHardenSensitiveFile(target, warnLog);
    }

    /// <summary>
    /// 纯逻辑/可测试编排：按「创建空临时文件 → 写前收紧权限 → 写入敏感载荷 → 替换目标文件 → 替换后复核收紧」
    /// 的严格顺序执行敏感文件原子写入；写载荷失败时清理临时文件且不触碰原目标。
    /// </summary>
    public static void WriteSensitiveFileAtomicallyCore(
        string targetPath,
        byte[] data,
        Action<string> createEmptyTemp,
        Action<string> hardenBeforeWrite,
        Action<string, byte[]> writePayload,
        Action<string, string> replaceTarget,
        Action<string> hardenAfterReplace,
        Action<string>? cleanupTempOnFailure = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("目标文件路径不能为空", nameof(targetPath));
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        if (createEmptyTemp == null) throw new ArgumentNullException(nameof(createEmptyTemp));
        if (hardenBeforeWrite == null) throw new ArgumentNullException(nameof(hardenBeforeWrite));
        if (writePayload == null) throw new ArgumentNullException(nameof(writePayload));
        if (replaceTarget == null) throw new ArgumentNullException(nameof(replaceTarget));
        if (hardenAfterReplace == null) throw new ArgumentNullException(nameof(hardenAfterReplace));

        string tmpPath = targetPath + ".tmp";
        try
        {
            createEmptyTemp(tmpPath);
            hardenBeforeWrite(tmpPath);
            writePayload(tmpPath, data);
            replaceTarget(tmpPath, targetPath);
            hardenAfterReplace(targetPath);
        }
        catch
        {
            if (cleanupTempOnFailure != null)
            {
                try { cleanupTempOnFailure(tmpPath); } catch { /* 清理失败不覆盖原始异常 */ }
            }
            throw;
        }
    }

    /// <summary>
    /// 以收紧权限原子写入敏感文件（如 <c>sld_tls.pwd</c>、<c>sld_tls.pfx</c>、<c>apikey.config</c>、<c>ip-bans.json</c>）：
    /// 先以 <c>0600</c> / 受保护 DACL 创建空 <c>.tmp</c> 文件，确认权限收紧后再写入敏感字节并原子替换目标。
    /// </summary>
    public static void WriteSensitiveFileAtomically(
        string targetPath,
        byte[] data,
        Action<string>? warnLog = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("目标文件路径不能为空", nameof(targetPath));
        if (data == null)
            throw new ArgumentNullException(nameof(data));

        string target = targetPath.Trim();
        if (IsSymbolicLinkOrReparsePoint(target))
            throw new IOException("拒绝覆盖符号链接或重解析点目标文件");

        WriteSensitiveFileAtomicallyCore(
            target,
            data,
            createEmptyTemp: tmp => CreateHardenedEmptySensitiveFile(tmp, warnLog),
            hardenBeforeWrite: tmp =>
            {
                if (IsSymbolicLinkOrReparsePoint(tmp))
                    throw new IOException("临时文件变为符号链接或重解析点，已中止写入");
            },
            writePayload: (tmp, payload) =>
            {
                // 使用 FileMode.Open 保留已创建并收紧权限的 inode/DACL，绝不重建文件
                using var fs = new FileStream(tmp, FileMode.Open, FileAccess.Write, FileShare.None);
                fs.SetLength(0);
                if (payload.Length > 0)
                    fs.Write(payload, 0, payload.Length);
                fs.Flush(flushToDisk: true);
            },
            replaceTarget: (tmp, dst) =>
            {
                if (File.Exists(dst))
                    File.Delete(dst);
                File.Move(tmp, dst);
            },
            hardenAfterReplace: dst => TryHardenSensitiveFile(dst, warnLog),
            cleanupTempOnFailure: tmp =>
            {
                if (!IsSymbolicLinkOrReparsePoint(tmp) && File.Exists(tmp))
                    File.Delete(tmp);
            });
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
        string kind = isDirectory ? "dir" : "file";
        string label = isDirectory ? "目录" : "敏感文件";
        try
        {
            string? currentUserSid = TryResolveCurrentWindowsUserSid(out int sidErr);
            if (currentUserSid == null)
            {
                string errorTag = sidErr != 0 ? "win32=" + sidErr : "NoCurrentIdentity";
                string msg = sidErr != 0
                    ? $"无法获取当前进程 Windows 用户标识，已跳过{label}权限收紧：{normalizedPath}（Win32Error={sidErr}）"
                    : $"无法获取当前进程 Windows 用户标识，已跳过{label}权限收紧：{normalizedPath}";
                EmitThrottledWarn(kind, normalizedPath, errorTag, isPlatformWide: true, msg, warnLog);
                return new PathHardenResult(
                    PathHardenStatus.Failed,
                    normalizedPath,
                    "NoCurrentIdentity",
                    sidErr != 0 ? sidErr : (int?)null);
            }

            string? sddl = BuildWindowsDaclSddl(isDirectory, currentUserSid);
            if (sddl == null)
            {
                EmitThrottledWarn(kind, normalizedPath, "InvalidSddl", isPlatformWide: true,
                    $"构造 Windows 安全描述符失败，已跳过{label}权限收紧：{normalizedPath}", warnLog);
                return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, "InvalidSddl");
            }

            int win32Err = ApplyWindowsSddlDacl(fsPath, sddl);
            if (win32Err == 0)
                return new PathHardenResult(PathHardenStatus.Hardened, normalizedPath);

            bool platformWide = IsPlatformWideWin32Error(win32Err);
            EmitThrottledWarn(kind, normalizedPath, "win32=" + win32Err, platformWide,
                $"收紧{label}权限失败（已跳过，不影响运行）：{normalizedPath}（Win32Error={win32Err}）", warnLog);
            return new PathHardenResult(PathHardenStatus.Failed, normalizedPath, "WindowsAclFailed", win32Err);
        }
        catch (Exception ex) when (IsRecoverablePermissionException(ex))
        {
            bool platformWide = ex is PlatformNotSupportedException
                or DllNotFoundException
                or EntryPointNotFoundException
                or NotImplementedException;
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? TryResolveCurrentWindowsUserSid(out int win32Error)
    {
        win32Error = 0;
        string? cached = _cachedWindowsUserSid;
        if (cached != null)
            return cached;

        string? nativeSid = TryResolveCurrentWindowsUserSidNative(out win32Error);
        if (IsValidWindowsSid(nativeSid))
        {
            _cachedWindowsUserSid = nativeSid;
            return nativeSid;
        }

        string? fallbackSid = TryResolveCurrentWindowsUserSidFallback();
        if (IsValidWindowsSid(fallbackSid))
        {
            win32Error = 0;
            _cachedWindowsUserSid = fallbackSid;
            return fallbackSid;
        }

        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? TryResolveCurrentWindowsUserSidNative(out int win32Error)
    {
        win32Error = 0;
        IntPtr hToken = IntPtr.Zero;
        IntPtr tokenBuffer = IntPtr.Zero;
        IntPtr pSidString = IntPtr.Zero;

        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out IntPtr openedToken) || openedToken == IntPtr.Zero)
            {
                win32Error = Marshal.GetLastWin32Error();
                return null;
            }
            hToken = openedToken;

            bool probeOk = GetTokenInformation(hToken, TokenInformationClassUser, IntPtr.Zero, 0, out uint requiredLength);
            if (!probeOk)
            {
                int probeErr = Marshal.GetLastWin32Error();
                if (probeErr != ErrorInsufficientBuffer || requiredLength < (uint)IntPtr.Size || requiredLength > 65536)
                {
                    win32Error = probeErr;
                    return null;
                }
            }
            else if (requiredLength < (uint)IntPtr.Size || requiredLength > 65536)
            {
                win32Error = ErrorInvalidData;
                return null;
            }

            tokenBuffer = Marshal.AllocHGlobal((int)requiredLength);
            if (!GetTokenInformation(hToken, TokenInformationClassUser, tokenBuffer, requiredLength, out _))
            {
                win32Error = Marshal.GetLastWin32Error();
                return null;
            }

            // TOKEN_USER 首字段为 SID_AND_ATTRIBUTES.Sid（PSID 指针，位于偏移 0）
            IntPtr pSid = Marshal.ReadIntPtr(tokenBuffer);
            if (pSid == IntPtr.Zero)
            {
                win32Error = ErrorInvalidData;
                return null;
            }

            if (!ConvertSidToStringSidW(pSid, out IntPtr allocatedSidString) || allocatedSidString == IntPtr.Zero)
            {
                win32Error = Marshal.GetLastWin32Error();
                return null;
            }
            pSidString = allocatedSidString;

            string? sid = Marshal.PtrToStringUni(pSidString);
            if (string.IsNullOrEmpty(sid))
            {
                win32Error = ErrorInvalidData;
                return null;
            }

            return sid;
        }
        finally
        {
            if (pSidString != IntPtr.Zero)
                LocalFree(pSidString);
            if (tokenBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(tokenBuffer);
            if (hToken != IntPtr.Zero)
                CloseHandle(hToken);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? TryResolveCurrentWindowsUserSidFallback()
    {
#if NETFRAMEWORK
        try
        {
            using WindowsIdentity? identity = WindowsIdentity.GetCurrent();
            return identity?.User?.Value;
        }
        catch
        {
            return null;
        }
#else
        return null;
#endif
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ApplyWindowsSddlDacl(string fullPath, string sddl)
    {
        IntPtr pSd = IntPtr.Zero;
        try
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
                    sddl,
                    SddlRevision1,
                    out IntPtr allocatedSd,
                    IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                return err != 0 ? err : ErrorInvalidSecurityDescr;
            }

            pSd = allocatedSd;
            if (pSd == IntPtr.Zero)
                return ErrorInvalidSecurityDescr;

            if (!GetSecurityDescriptorDacl(pSd, out bool daclPresent, out IntPtr pDacl, out _))
            {
                int err = Marshal.GetLastWin32Error();
                return err != 0 ? err : ErrorInvalidSecurityDescr;
            }

            if (!daclPresent || pDacl == IntPtr.Zero)
                return ErrorInvalidSecurityDescr;

            uint rc = SetNamedSecurityInfoW(
                fullPath,
                SeFileObject,
                DaclSecurityInformation | ProtectedDaclSecurityInformation,
                IntPtr.Zero,
                IntPtr.Zero,
                pDacl,
                IntPtr.Zero);

            return unchecked((int)rc);
        }
        finally
        {
            if (pSd != IntPtr.Zero)
                LocalFree(pSd);
        }
    }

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
        return ex is UnauthorizedAccessException
            or PlatformNotSupportedException
            or IOException
            or DllNotFoundException
            or EntryPointNotFoundException
            or SecurityException
            or NotSupportedException
            or NotImplementedException;
    }

    private static bool IsPlatformWideWin32Error(int win32Error) =>
        // ERROR_INVALID_FUNCTION(1) / ERROR_WRITE_PROTECT(19) / ERROR_NOT_SUPPORTED(50) / ERROR_CALL_NOT_IMPLEMENTED(120)
        win32Error == ErrorInvalidFunction ||
        win32Error == ErrorWriteProtect ||
        win32Error == ErrorNotSupported ||
        win32Error == ErrorCallNotImplemented;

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

    // ────────────── Windows advapi32 / kernel32 P/Invoke（不依赖 System.Security.AccessControl，不派生子进程） ──────────────

    private const uint TokenQuery = 0x0008u;
    private const int TokenInformationClassUser = 1; // TokenUser
    private const uint SddlRevision1 = 1u;
    private const int SeFileObject = 1; // SE_FILE_OBJECT
    private const uint DaclSecurityInformation = 0x00000004u;
    private const uint ProtectedDaclSecurityInformation = 0x80000000u;

    private const int ErrorInvalidFunction = 1;
    private const int ErrorInvalidData = 13;
    private const int ErrorWriteProtect = 19;
    private const int ErrorNotSupported = 50;
    private const int ErrorCallNotImplemented = 120;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorInvalidSecurityDescr = 1338;

    [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcess", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", EntryPoint = "LocalFree", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("advapi32.dll", EntryPoint = "OpenProcessToken", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        IntPtr processHandle,
        uint desiredAccess,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", EntryPoint = "ConvertSidToStringSidW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(
        IntPtr sid,
        out IntPtr stringSid);

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        [MarshalAs(UnmanagedType.LPWStr)] string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        IntPtr securityDescriptorSize);

    [DllImport("advapi32.dll", EntryPoint = "GetSecurityDescriptorDacl", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorDacl(
        IntPtr pSecurityDescriptor,
        [MarshalAs(UnmanagedType.Bool)] out bool lpbDaclPresent,
        out IntPtr pDacl,
        [MarshalAs(UnmanagedType.Bool)] out bool lpbDaclDefaulted);

    [DllImport("advapi32.dll", EntryPoint = "SetNamedSecurityInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint SetNamedSecurityInfoW(
        [MarshalAs(UnmanagedType.LPWStr)] string pObjectName,
        int objectType,
        uint securityInfo,
        IntPtr psidOwner,
        IntPtr psidGroup,
        IntPtr pDacl,
        IntPtr pSacl);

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

#if NETFRAMEWORK
    [DllImport("libc", EntryPoint = "creat", SetLastError = true)]
    private static extern int NativeCreat(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        uint mode);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int NativeClose(int fd);
#endif
}
