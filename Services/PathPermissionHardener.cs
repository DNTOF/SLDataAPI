// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if NETFRAMEWORK
using System.Security.Principal;
#endif

namespace SLDataAPI.Services;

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

public readonly struct PathHardenResult(
    PathHardenStatus status,
    string normalizedPath,
    string? errorType = null,
    int? nativeErrorCode = null)
{
    public PathHardenStatus Status { get; } = status;
    public string NormalizedPath { get; } = normalizedPath ?? "";
    public string? ErrorType { get; } = errorType;
    public int? NativeErrorCode { get; } = nativeErrorCode;
    public bool Succeeded => Status == PathHardenStatus.Hardened;
}

public sealed class PathHardenBatchSummary(
    int directoriesHardened,
    int directoriesSkipped,
    int directoriesFailed,
    int filesHardened,
    int filesSkipped,
    int filesFailed)
{
    public int DirectoriesHardened { get; } = directoriesHardened;
    public int DirectoriesSkipped { get; } = directoriesSkipped;
    public int DirectoriesFailed { get; } = directoriesFailed;
    public int FilesHardened { get; } = filesHardened;
    public int FilesSkipped { get; } = filesSkipped;
    public int FilesFailed { get; } = filesFailed;
}

public sealed class PathSafetyContext(
    bool isWindowsSemantics,
    IEnumerable<string?>? forbiddenExactOrAncestorDirs,
    IEnumerable<string?>? forbiddenSystemSubtreeRoots)
{
    private static readonly Environment.SpecialFolder[] SpecialFolders =
    {
        Environment.SpecialFolder.ApplicationData,
        Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolder.CommonApplicationData,
        Environment.SpecialFolder.UserProfile,
        Environment.SpecialFolder.Personal,
        Environment.SpecialFolder.DesktopDirectory,
        Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.Windows,
        Environment.SpecialFolder.System,
    };

    private static readonly string[] ScpSubDirs =
        "LabAPI|LabAPI/configs|LabAPI/configs/global|LabAPI/plugins|LabAPI/plugins/global|LabAPI/dependencies|LabAPI/dependencies/global|EXILED".Split('|');

    private static readonly string[] UnixForbiddenDirs =
        "/|/tmp|/var|/var/tmp|/home|/root|/opt|/srv|/mnt|/media|/run".Split('|');

    private static readonly string[] UnixSystemSubtrees =
        "/etc|/usr|/bin|/sbin|/lib|/lib64|/proc|/sys|/dev|/boot".Split('|');

    public bool IsWindowsSemantics { get; } = isWindowsSemantics;
    public IReadOnlyList<string> ForbiddenExactOrAncestorDirs { get; } = NormalizeList(forbiddenExactOrAncestorDirs, isWindowsSemantics);
    public IReadOnlyList<string> ForbiddenSystemSubtreeRoots { get; } = NormalizeList(forbiddenSystemSubtreeRoots, isWindowsSemantics);

    public static PathSafetyContext CreateDefault()
    {
        bool win = PathPermissionHardener.IsWindowsPlatform();
        var forbidden = new List<string?>();
        var sys = new List<string?>();

        foreach (var f in SpecialFolders)
        {
            string? v = null;
            try { v = Environment.GetFolderPath(f); } catch { }
            if (string.IsNullOrWhiteSpace(v)) continue;
            forbidden.Add(v);
            if (win && (f == Environment.SpecialFolder.Windows || f == Environment.SpecialFolder.System))
                sys.Add(v);
            else if (f == Environment.SpecialFolder.ApplicationData)
            {
                string scp = v!.TrimEnd('/', '\\') + "/SCP Secret Laboratory";
                forbidden.Add(scp);
                for (int i = 0; i < ScpSubDirs.Length; i++)
                    forbidden.Add(scp + "/" + ScpSubDirs[i]);
            }
        }

        try { forbidden.Add(Path.GetTempPath()); } catch { }
        try { forbidden.Add(AppDomain.CurrentDomain.BaseDirectory); } catch { }
        try { forbidden.Add(Environment.CurrentDirectory); } catch { }

        if (!win)
        {
            forbidden.AddRange(UnixForbiddenDirs);
            sys.AddRange(UnixSystemSubtrees);
        }

        return new PathSafetyContext(win, forbidden, sys);
    }

    private static IReadOnlyList<string> NormalizeList(IEnumerable<string?>? rawPaths, bool win)
    {
        var list = new List<string>();
        if (rawPaths == null) return list;
        var seen = new HashSet<string>(win ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string? raw in rawPaths)
        {
            if (PathPermissionHardener.TryNormalizePathForSafety(raw, win, out string norm, out _, out _) && seen.Add(norm))
                list.Add(norm);
        }
        return list;
    }
}

/// <summary>
/// Pure-BCL OS filesystem permission hardener (Windows protected NTFS DACL via advapi32,
/// Unix 0700/0600 via libc chmod). Refuses shared/system/game dirs, non-sensitive files, and symlinks.
/// </summary>
public static class PathPermissionHardener
{
    public const string DedicatedFolderName = "SLDataAPI";
    public const string LocalSystemSid = "S-1-5-18";
    public const string BuiltinAdministratorsSid = "S-1-5-32-544";
    public const uint UnixDirectoryMode = 0x1C0;
    public const uint UnixSensitiveFileMode = 0x180;

    private static readonly TimeSpan WarnThrottleWindow = TimeSpan.FromMinutes(10);
    private const int MaxThrottleKeys = 512;

    private static readonly char[] WinSeps = { '\\', '/' };
    private static readonly char[] UnixSeps = { '/' };

    private static readonly HashSet<string> ForbiddenLeafDirectoryNames = new HashSet<string>(
        "SCP Secret Laboratory|SCP Secret Laboratory Dedicated Server|SCPSL_Data|Managed|LabAPI|EXILED|plugins|dependencies|global|configs|AppData|Roaming|Local|.config|.local|tmp|temp|etc|var|usr|bin|sbin|lib|lib64|home|root|Windows|System32|Users|Program Files|Program Files (x86)|ProgramData".Split('|'),
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ForbiddenNestedSharedSegments = new HashSet<string>(
        "SCP Secret Laboratory|SCP Secret Laboratory Dedicated Server|SCPSL_Data|Managed|LabAPI|EXILED|plugins".Split('|'),
        StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ExactOrDotSensitiveNames = "apikey.config|ip-bans.json".Split('|');
    private static readonly string[] PrefixWithSuffixSensitiveNames = "apikey_once_|sld_tls.".Split('|');
    private static readonly string[] DelimitedSensitiveStems = "control_log|terminal-audit|danger-audit|danger-upload-index".Split('|');

    private static readonly object ThrottleGate = new object();
    private static readonly Dictionary<string, DateTime> WarnThrottleTimestamps = new Dictionary<string, DateTime>(StringComparer.Ordinal);
    private static PathSafetyContext? _defaultContext;
    private static volatile string? _cachedWindowsUserSid;

    private static PathSafetyContext DefaultContext => _defaultContext ??= PathSafetyContext.CreateDefault();
    private static DateTime GetUtcNow() => DateTime.UtcNow;

    public static Action<string>? WarnLogger { get; set; }
    internal static Func<DateTime> UtcNowProvider { get; set; } = GetUtcNow;

    internal static void ResetWarnThrottle()
    {
        lock (ThrottleGate) WarnThrottleTimestamps.Clear();
    }

    public static bool IsWindowsPlatform()
    {
#if !NETFRAMEWORK
        return OperatingSystem.IsWindows();
#else
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return true;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return false;
        }
        catch { }
        return Environment.OSVersion.Platform == PlatformID.Win32NT;
#endif
    }

    // Strict SID validation prevents malformed inputs and SDDL injection.
    public static bool IsValidWindowsSid(string? sid)
    {
        if (sid == null || sid.Length < 7 || sid.Length > 184 || !sid.StartsWith("S-1-", StringComparison.Ordinal))
            return false;

        int segs = 0, cur = 0;
        for (int i = 4; i < sid.Length; i++)
        {
            char c = sid[i];
            if (c >= '0' && c <= '9') cur++;
            else if (c == '-')
            {
                if (cur == 0 || ++segs >= 16) return false;
                cur = 0;
            }
            else return false;
        }
        return cur > 0 && ++segs >= 2 && segs <= 16;
    }

    // Protected DACL: disable inheritance, grant FA only to SY, BA, and current user SID (deduped if SY/BA).
    public static string? BuildWindowsDaclSddl(bool isDirectory, string? currentUserSid)
    {
        if (!IsValidWindowsSid(currentUserSid)) return null;
        string f = isDirectory ? "OICI" : "";
        string b = $"D:P(A;{f};FA;;;SY)(A;{f};FA;;;BA)";
        return currentUserSid == LocalSystemSid || currentUserSid == BuiltinAdministratorsSid
            ? b
            : $"{b}(A;{f};FA;;;{currentUserSid})";
    }

    public static bool IsSensitiveFileName(string? fileNameOrPath)
    {
        if (fileNameOrPath == null || string.IsNullOrWhiteSpace(fileNameOrPath)) return false;
        string raw = fileNameOrPath.Trim();
        if (raw.IndexOf('\0') >= 0 || raw.EndsWith("/", StringComparison.Ordinal) || raw.EndsWith("\\", StringComparison.Ordinal))
            return false;

        int slash = Math.Max(raw.LastIndexOf('/'), raw.LastIndexOf('\\'));
        string name = slash >= 0 ? raw.Substring(slash + 1) : raw;
        if (name.Length == 0 || name == "." || name == "..") return false;

        foreach (string s in ExactOrDotSensitiveNames)
            if (name.Equals(s, StringComparison.OrdinalIgnoreCase) ||
                (name.Length > s.Length + 1 && name[s.Length] == '.' && name.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
                return true;

        foreach (string p in PrefixWithSuffixSensitiveNames)
            if (name.Length > p.Length && name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                return true;

        foreach (string stem in DelimitedSensitiveStems)
            if (name.Equals(stem, StringComparison.OrdinalIgnoreCase) ||
                (name.Length > stem.Length + 1 && name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) &&
                 (name[stem.Length] == '.' || name[stem.Length] == '_' || name[stem.Length] == '-')))
                return true;

        return false;
    }

    public static bool IsSafeDedicatedDirectory(string? dirPath, PathSafetyContext? context = null) =>
        TryValidatePath(dirPath, true, context ?? DefaultContext, out _, out _, out _);

    public static bool IsSafeSensitiveFile(string? filePath, PathSafetyContext? context = null) =>
        TryValidatePath(filePath, false, context ?? DefaultContext, out _, out _, out _);

    public static bool TryHardenDirectory(string? dirPath, Action<string>? warnLog = null) =>
        HardenPathCore(dirPath, true, null, warnLog).Succeeded;

    public static bool TryHardenSensitiveFile(string? filePath, Action<string>? warnLog = null) =>
        HardenPathCore(filePath, false, null, warnLog).Succeeded;

    public static PathHardenResult HardenDedicatedParentDirectoryOf(
        string? filePath, PathSafetyContext? context = null, Action<string>? warnLog = null)
    {
        if (filePath == null || string.IsNullOrWhiteSpace(filePath))
            return new PathHardenResult(PathHardenStatus.SkippedEmptyPath, "");
        string? parent;
        try { parent = Path.GetDirectoryName(filePath.Trim()); }
        catch { return new PathHardenResult(PathHardenStatus.SkippedUnsafeDirectory, ""); }
        return parent == null || string.IsNullOrWhiteSpace(parent)
            ? new PathHardenResult(PathHardenStatus.SkippedUnsafeDirectory, "")
            : HardenPathCore(parent, true, context, warnLog);
    }

    public static PathHardenResult HardenDirectory(
        string? dirPath, PathSafetyContext? context = null, Action<string>? warnLog = null) =>
        HardenPathCore(dirPath, true, context, warnLog);

    public static PathHardenResult HardenSensitiveFile(
        string? filePath, PathSafetyContext? context = null, Action<string>? warnLog = null) =>
        HardenPathCore(filePath, false, context, warnLog);

    private static PathHardenResult HardenPathCore(
        string? rawPath, bool isDir, PathSafetyContext? context, Action<string>? warnLog)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return new PathHardenResult(PathHardenStatus.SkippedEmptyPath, "");

        PathSafetyContext ctx = context ?? DefaultContext;
        if (!TryValidatePath(rawPath, isDir, ctx, out string norm, out int rootIdx, out string[] segs))
            return new PathHardenResult(isDir ? PathHardenStatus.SkippedUnsafeDirectory : PathHardenStatus.SkippedNotSensitiveFile, norm);

        string kind = isDir ? "dir" : "file";
        string label = isDir ? "目录" : "敏感文件";
        string fsPath;
        try { fsPath = Path.GetFullPath(norm); }
        catch (Exception ex) { return FailEx(kind, label, norm, ex, warnLog); }

        if (HasSymlinkAtOrUnderDedicatedRoot(fsPath, ctx.IsWindowsSemantics, rootIdx, segs))
        {
            EmitThrottledWarn("symlink-" + kind, norm, "Symlink", false,
                $"检测到符号链接或重解析点，已跳过{label}权限收紧：{norm}", warnLog);
            return new PathHardenResult(PathHardenStatus.SkippedSymlink, norm);
        }

        if (!(isDir ? Directory.Exists(fsPath) : File.Exists(fsPath)))
            return new PathHardenResult(PathHardenStatus.SkippedNotFound, norm);

        if (IsWindowsPlatform())
            return ApplyWindowsAclSafe(fsPath, norm, isDir, kind, label, warnLog);

        try
        {
            if (NativeChmod(fsPath, isDir ? UnixDirectoryMode : UnixSensitiveFileMode) == 0)
                return new PathHardenResult(PathHardenStatus.Hardened, norm);
            int errno = Marshal.GetLastWin32Error();
            return Fail(kind, norm, "errno=" + errno, errno is 30 or 38 or 45 or 95,
                $"收紧{label}权限失败（已跳过，不影响运行）：{norm}（errno={errno}）",
                "UnixChmodFailed", errno, warnLog);
        }
        catch (Exception ex) { return FailEx(kind, label, norm, ex, warnLog); }
    }

    // Creates an empty sensitive file with restricted permissions before any secret bytes are written.
    public static void CreateHardenedEmptySensitiveFile(string filePath, Action<string>? warnLog = null)
    {
        if (filePath == null || string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("文件路径不能为空", nameof(filePath));

        string target = filePath.Trim();
        if (IsSymbolicLinkOrReparsePoint(target))
            throw new IOException("拒绝在符号链接或重解析点上创建敏感文件");

        if (File.Exists(target)) File.Delete(target);

        bool created = false;
#if !NETFRAMEWORK
        if (!OperatingSystem.IsWindows())
        {
            using (new FileStream(target, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            })) { }
            created = true;
        }
#else
        if (!IsWindowsPlatform())
        {
            try
            {
                int fd = NativeCreat(target, UnixSensitiveFileMode);
                if (fd >= 0) { try { NativeClose(fd); } catch { } created = true; }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        }
#endif
        if (!created)
            using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }

        TryHardenSensitiveFile(target, warnLog);
    }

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
        if (data == null) throw new ArgumentNullException(nameof(data));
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
                try { cleanupTempOnFailure(tmpPath); } catch { }
            throw;
        }
    }

    public static void WriteSensitiveFileAtomically(string targetPath, byte[] data, Action<string>? warnLog = null)
    {
        if (targetPath == null || string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("目标文件路径不能为空", nameof(targetPath));
        if (data == null) throw new ArgumentNullException(nameof(data));

        string target = targetPath.Trim();
        if (IsSymbolicLinkOrReparsePoint(target))
            throw new IOException("拒绝覆盖符号链接或重解析点目标文件");

        string tmp = target + ".tmp";
        try
        {
            CreateHardenedEmptySensitiveFile(tmp, warnLog);
            if (IsSymbolicLinkOrReparsePoint(tmp))
                throw new IOException("临时文件变为符号链接或重解析点，已中止写入");
            // Open existing inode/DACL rather than recreating the file.
            using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                fs.SetLength(0);
                if (data.Length > 0) fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            if (File.Exists(target))
            {
                try { File.Replace(tmp, target, destinationBackupFileName: null); }
                catch (PlatformNotSupportedException)
                {
                    File.Delete(target);
                    File.Move(tmp, target);
                }
            }
            else
            {
                File.Move(tmp, target);
            }
            TryHardenSensitiveFile(target, warnLog);
        }
        catch
        {
            try
            {
                if (!IsSymbolicLinkOrReparsePoint(tmp) && File.Exists(tmp)) File.Delete(tmp);
            }
            catch { }
            throw;
        }
    }

    public static PathHardenBatchSummary HardenAll(
        IEnumerable<string?>? directories,
        IEnumerable<string?>? sensitiveFiles,
        bool scanDedicatedDirectoriesForSensitiveFiles = true,
        PathSafetyContext? context = null,
        Action<string>? warnLog = null)
    {
        PathSafetyContext ctx = context ?? DefaultContext;
        var cmp = ctx.IsWindowsSemantics ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seenDirs = new HashSet<string>(cmp);
        var seenFiles = new HashSet<string>(cmp);
        var discovered = new List<string>();
        int dH = 0, dS = 0, dF = 0, fH = 0, fS = 0, fF = 0;

        if (directories != null)
            foreach (string? d in directories)
                ProcessDir(d, ctx, warnLog, seenDirs, discovered, scanDedicatedDirectoriesForSensitiveFiles, ref dH, ref dS, ref dF);

        if (sensitiveFiles != null)
            foreach (string? f in sensitiveFiles)
                ProcessFile(f, true, ctx, warnLog, seenDirs, seenFiles, discovered, scanDedicatedDirectoriesForSensitiveFiles,
                    ref dH, ref dS, ref dF, ref fH, ref fS, ref fF);

        for (int i = 0; i < discovered.Count; i++)
            ProcessFile(discovered[i], false, ctx, warnLog, seenDirs, seenFiles, discovered, scanDedicatedDirectoriesForSensitiveFiles,
                ref dH, ref dS, ref dF, ref fH, ref fS, ref fF);

        return new PathHardenBatchSummary(dH, dS, dF, fH, fS, fF);
    }

    private static void ProcessDir(
        string? rawDir, PathSafetyContext ctx, Action<string>? warnLog,
        HashSet<string> seenDirs, List<string> discovered, bool scan,
        ref int dH, ref int dS, ref int dF)
    {
        if (rawDir == null || string.IsNullOrWhiteSpace(rawDir)) return;
        string key = TryNormalizePathForSafety(rawDir, ctx.IsWindowsSemantics, out string norm, out _, out _) ? norm : rawDir.Trim();
        if (!seenDirs.Add(key)) return;

        PathHardenResult res = HardenPathCore(rawDir, true, ctx, warnLog);
        bool shouldScan = false;
        if (res.Status == PathHardenStatus.Hardened) { dH++; shouldScan = scan; }
        else if (res.Status == PathHardenStatus.Failed) { dF++; shouldScan = scan && Directory.Exists(res.NormalizedPath); }
        else dS++;

        if (!shouldScan) return;
        try
        {
            foreach (string f in Directory.EnumerateFiles(res.NormalizedPath))
                if (IsSensitiveFileName(Path.GetFileName(f))) discovered.Add(f);
        }
        catch { }
    }

    private static void ProcessFile(
        string? rawFile, bool tryParent, PathSafetyContext ctx, Action<string>? warnLog,
        HashSet<string> seenDirs, HashSet<string> seenFiles, List<string> discovered, bool scan,
        ref int dH, ref int dS, ref int dF, ref int fH, ref int fS, ref int fF)
    {
        if (rawFile == null || string.IsNullOrWhiteSpace(rawFile)) return;
        if (tryParent)
        {
            try
            {
                string? p = Path.GetDirectoryName(rawFile.Trim());
                if (p != null && !string.IsNullOrWhiteSpace(p))
                    ProcessDir(p, ctx, warnLog, seenDirs, discovered, scan, ref dH, ref dS, ref dF);
            }
            catch { }
        }

        string key = TryNormalizePathForSafety(rawFile, ctx.IsWindowsSemantics, out string norm, out _, out _) ? norm : rawFile.Trim();
        if (!seenFiles.Add(key)) return;

        PathHardenStatus st = HardenPathCore(rawFile, false, ctx, warnLog).Status;
        if (st == PathHardenStatus.Hardened) fH++;
        else if (st == PathHardenStatus.Failed) fF++;
        else fS++;
    }

    private static bool TryValidatePath(
        string? rawPath, bool isDir, PathSafetyContext ctx,
        out string normalized, out int dedicatedRootIdx, out string[] segments)
    {
        dedicatedRootIdx = -1;
        bool win = ctx.IsWindowsSemantics;
        if (!TryNormalizePathForSafety(rawPath, win, out normalized, out string root, out segments))
            return false;
        if (segments.Length < (isDir ? 1 : 2) || MatchesAnyPath(normalized, ctx.ForbiddenSystemSubtreeRoots, win, true))
            return false;

        string leaf = segments[segments.Length - 1];
        if (isDir)
        {
            if (MatchesAnyPath(normalized, ctx.ForbiddenExactOrAncestorDirs, win, false) || ForbiddenLeafDirectoryNames.Contains(leaf))
                return false;
            dedicatedRootIdx = TryFindDedicatedRootIndex(root, segments, segments.Length, ctx, true);
            return dedicatedRootIdx >= 0;
        }

        if (!IsSensitiveFileName(leaf)) return false;
        dedicatedRootIdx = TryFindDedicatedRootIndex(root, segments, segments.Length - 1, ctx, false);
        return true;
    }

    private static int TryFindDedicatedRootIndex(
        string root, string[] segments, int searchLimit, PathSafetyContext ctx, bool checkNestedShared)
    {
        bool win = ctx.IsWindowsSemantics;
        for (int i = 0; i < searchLimit; i++)
        {
            if (!segments[i].Equals(DedicatedFolderName, StringComparison.OrdinalIgnoreCase)) continue;
            string prefix = BuildPathFromSegments(root, segments, i + 1, win);
            if (MatchesAnyPath(prefix, ctx.ForbiddenSystemSubtreeRoots, win, true) ||
                MatchesAnyPath(prefix, ctx.ForbiddenExactOrAncestorDirs, win, false))
                continue;

            bool nested = false;
            if (checkNestedShared)
                for (int j = i + 1; j < segments.Length; j++)
                    if (ForbiddenNestedSharedSegments.Contains(segments[j])) { nested = true; break; }
            if (!nested) return i;
        }
        return -1;
    }

    internal static bool TryNormalizePathForSafety(
        string? rawPath, bool windowsSemantics, out string normalized, out string root, out string[] segments)
    {
        normalized = "";
        root = "";
        segments = Array.Empty<string>();
        if (rawPath == null || string.IsNullOrWhiteSpace(rawPath)) return false;

        string trimmed = rawPath.Trim();
        if (trimmed.IndexOf('\0') >= 0) return false;

        string remainder;
        if (windowsSemantics)
        {
            char c0 = trimmed[0];
            bool isDrive = trimmed.Length >= 2 && ((c0 >= 'a' && c0 <= 'z') || (c0 >= 'A' && c0 <= 'Z')) && trimmed[1] == ':';
            if (isDrive && (trimmed.Length == 2 || trimmed[2] == '\\' || trimmed[2] == '/'))
            {
                root = char.ToUpperInvariant(c0) + ":\\";
                remainder = trimmed.Length == 2 ? "" : trimmed.Substring(3);
            }
            else if (trimmed.Length > 2 && (trimmed.StartsWith("\\\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal)))
            {
                string[] unc = trimmed.Substring(2).Split(WinSeps, StringSplitOptions.RemoveEmptyEntries);
                if (unc.Length < 2) return false;
                root = "\\\\" + unc[0] + "\\" + unc[1];
                remainder = unc.Length > 2 ? string.Join("\\", unc, 2, unc.Length - 2) : "";
            }
            else return false;
        }
        else
        {
            if (!trimmed.StartsWith("/", StringComparison.Ordinal)) return false;
            root = "/";
            remainder = trimmed.Substring(1);
        }

        string[] rawParts = remainder.Split(windowsSemantics ? WinSeps : UnixSeps, StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(rawParts.Length);
        foreach (string part in rawParts)
        {
            if (part == ".") continue;
            if (part == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            stack.Add(part);
        }

        segments = stack.ToArray();
        normalized = BuildPathFromSegments(root, segments, segments.Length, windowsSemantics);
        return normalized.Length > 0;
    }

    private static string BuildPathFromSegments(string root, string[] segments, int count, bool win)
    {
        if (count <= 0) return root;
        string sep = win ? "\\" : "/";
        string joined = string.Join(sep, segments, 0, count);
        return root.EndsWith("/", StringComparison.Ordinal) || root.EndsWith("\\", StringComparison.Ordinal)
            ? root + joined
            : root + sep + joined;
    }

    private static bool MatchesAnyPath(string candidate, IReadOnlyList<string> list, bool win, bool bidirectional)
    {
        for (int i = 0; i < list.Count; i++)
            if (IsSameOrAncestor(candidate, list[i], win) || (bidirectional && IsSameOrAncestor(list[i], candidate, win)))
                return true;
        return false;
    }

    private static bool IsSameOrAncestor(string ancestor, string descendant, bool win)
    {
        if (string.IsNullOrEmpty(ancestor) || string.IsNullOrEmpty(descendant)) return false;
        var cmp = win ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (ancestor.Equals(descendant, cmp)) return true;
        char last = ancestor[ancestor.Length - 1];
        if (last == '/' || last == '\\') return descendant.StartsWith(ancestor, cmp);
        return descendant.Length > ancestor.Length && descendant.StartsWith(ancestor, cmp) &&
               (descendant[ancestor.Length] == '/' || descendant[ancestor.Length] == '\\');
    }

    // Detects symlink / NTFS reparse point without following the target.
    public static bool IsSymbolicLinkOrReparsePoint(string? path)
    {
        if (path == null || string.IsNullOrWhiteSpace(path)) return false;
        string target = path.Trim();
        if (!IsWindowsPlatform())
        {
            try
            {
                if (NativeReadLink(target, new byte[1], (UIntPtr)1).ToInt64() >= 0) return true;
            }
            catch { }
        }
        try { return (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    // Checks from SLDataAPI root segment down to target, avoiding false positives on OS symlinks (e.g. /tmp).
    // For sensitive files outside a dedicated SLDataAPI folder, still checks direct parent directory symlink.
    private static bool HasSymlinkAtOrUnderDedicatedRoot(string fsPath, bool win, int rootIdx, string[] segs)
    {
        if (IsSymbolicLinkOrReparsePoint(fsPath)) return true;
        if (!TryNormalizePathForSafety(fsPath, win, out _, out string root, out string[] fsSegs))
            return false;
        if (rootIdx < 0 || rootIdx >= segs.Length)
        {
            if (fsSegs.Length >= 2)
            {
                string directParent = BuildPathFromSegments(root, fsSegs, fsSegs.Length - 1, win);
                if (IsSymbolicLinkOrReparsePoint(directParent))
                    return true;
            }
            return false;
        }
        for (int i = Math.Min(rootIdx, fsSegs.Length - 1); i < fsSegs.Length; i++)
            if (IsSymbolicLinkOrReparsePoint(BuildPathFromSegments(root, fsSegs, i + 1, win)))
                return true;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PathHardenResult ApplyWindowsAclSafe(
        string fsPath, string norm, bool isDir, string kind, string label, Action<string>? warnLog)
    {
        IntPtr pSd = IntPtr.Zero;
        try
        {
            string? userSid = TryResolveCurrentWindowsUserSid(out int sidErr);
            if (userSid == null)
                return Fail(kind, norm, sidErr != 0 ? "win32=" + sidErr : "NoCurrentIdentity", true,
                    sidErr != 0
                        ? $"无法获取当前进程 Windows 用户标识，已跳过{label}权限收紧：{norm}（Win32Error={sidErr}）"
                        : $"无法获取当前进程 Windows 用户标识，已跳过{label}权限收紧：{norm}",
                    "NoCurrentIdentity", sidErr != 0 ? sidErr : (int?)null, warnLog);

            string? sddl = BuildWindowsDaclSddl(isDir, userSid);
            if (sddl == null)
                return Fail(kind, norm, "InvalidSddl", true,
                    $"构造 Windows 安全描述符失败，已跳过{label}权限收紧：{norm}", "InvalidSddl", null, warnLog);

            int err;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1u, out pSd, IntPtr.Zero) || pSd == IntPtr.Zero)
                err = (err = Marshal.GetLastWin32Error()) != 0 ? err : 1338; // ERROR_INVALID_SECURITY_DESCR
            else if (!GetSecurityDescriptorDacl(pSd, out bool daclPresent, out IntPtr pDacl, out _))
                err = (err = Marshal.GetLastWin32Error()) != 0 ? err : 1338;
            else if (!daclPresent || pDacl == IntPtr.Zero)
                err = 1338;
            else
                err = unchecked((int)SetNamedSecurityInfoW(
                    fsPath, 1 /* SE_FILE_OBJECT */, 0x80000004u /* DACL | PROTECTED_DACL */,
                    IntPtr.Zero, IntPtr.Zero, pDacl, IntPtr.Zero));

            if (err == 0) return new PathHardenResult(PathHardenStatus.Hardened, norm);
            return Fail(kind, norm, "win32=" + err, err is 1 or 19 or 50 or 120,
                $"收紧{label}权限失败（已跳过，不影响运行）：{norm}（Win32Error={err}）",
                "WindowsAclFailed", err, warnLog);
        }
        catch (Exception ex) { return FailEx(kind, label, norm, ex, warnLog); }
        finally { if (pSd != IntPtr.Zero) LocalFree(pSd); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? TryResolveCurrentWindowsUserSid(out int win32Error)
    {
        win32Error = 0;
        string? cached = _cachedWindowsUserSid;
        if (cached != null) return cached;

        IntPtr hToken = IntPtr.Zero, buf = IntPtr.Zero, pSidStr = IntPtr.Zero;
        string? nativeSid = null;
        try
        {
            if (OpenProcessToken(GetCurrentProcess(), 0x0008u /* TOKEN_QUERY */, out hToken) && hToken != IntPtr.Zero)
            {
                bool probeOk = GetTokenInformation(hToken, 1 /* TokenUser */, IntPtr.Zero, 0, out uint len);
                int probeErr = probeOk ? 0 : Marshal.GetLastWin32Error();
                if ((probeOk || probeErr == 122 /* ERROR_INSUFFICIENT_BUFFER */) && len >= (uint)IntPtr.Size && len <= 65536)
                {
                    buf = Marshal.AllocHGlobal((int)len);
                    if (GetTokenInformation(hToken, 1, buf, len, out _))
                    {
                        IntPtr pSid = Marshal.ReadIntPtr(buf);
                        if (pSid != IntPtr.Zero && ConvertSidToStringSidW(pSid, out pSidStr) && pSidStr != IntPtr.Zero)
                            nativeSid = Marshal.PtrToStringUni(pSidStr);
                        else win32Error = pSid == IntPtr.Zero ? 13 /* ERROR_INVALID_DATA */ : Marshal.GetLastWin32Error();
                    }
                    else win32Error = Marshal.GetLastWin32Error();
                }
                else win32Error = probeOk ? 13 : probeErr;
            }
            else win32Error = Marshal.GetLastWin32Error();
        }
        finally
        {
            if (pSidStr != IntPtr.Zero) LocalFree(pSidStr);
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            if (hToken != IntPtr.Zero) CloseHandle(hToken);
        }

        if (IsValidWindowsSid(nativeSid)) return _cachedWindowsUserSid = nativeSid;
        string? fb = TryResolveCurrentWindowsUserSidFallback();
        if (IsValidWindowsSid(fb)) { win32Error = 0; return _cachedWindowsUserSid = fb; }
        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? TryResolveCurrentWindowsUserSidFallback()
    {
#if NETFRAMEWORK
        try { using var id = WindowsIdentity.GetCurrent(); return id?.User?.Value; }
        catch { return null; }
#else
        return null;
#endif
    }

    private static PathHardenResult Fail(
        string kind, string norm, string errorTag, bool platformWide,
        string msg, string errorType, int? nativeErr, Action<string>? warnLog)
    {
        EmitThrottledWarn(kind, norm, errorTag, platformWide, msg, warnLog);
        return new PathHardenResult(PathHardenStatus.Failed, norm, errorType, nativeErr);
    }

    private static PathHardenResult FailEx(
        string kind, string label, string norm, Exception ex, Action<string>? warnLog)
    {
        string type = ex.GetType().Name;
        bool platformWide = ex is PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException or NotImplementedException;
        return Fail(kind, norm, type, platformWide,
            $"收紧{label}权限失败（已跳过，不影响运行）：{norm}（{type}）", type, null, warnLog);
    }

    private static void EmitThrottledWarn(
        string kind, string norm, string errorTag, bool platformWide, string message, Action<string>? overrideLogger)
    {
        Action<string>? logger = overrideLogger ?? WarnLogger;
        if (logger == null) return;

        string key = platformWide ? "platform|" + errorTag : kind + "|" + norm + "|" + errorTag;
        DateTime now = UtcNowProvider();
        lock (ThrottleGate)
        {
            if (WarnThrottleTimestamps.TryGetValue(key, out DateTime last) && now - last < WarnThrottleWindow) return;
            if (WarnThrottleTimestamps.Count >= MaxThrottleKeys)
            {
                var expired = new List<string>();
                foreach (var kv in WarnThrottleTimestamps)
                    if (now - kv.Value >= WarnThrottleWindow) expired.Add(kv.Key);
                for (int i = 0; i < expired.Count; i++) WarnThrottleTimestamps.Remove(expired[i]);
                if (WarnThrottleTimestamps.Count >= MaxThrottleKeys) WarnThrottleTimestamps.Clear();
            }
            WarnThrottleTimestamps[key] = now;
        }
        try { logger(message); } catch { }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, uint tokenInformationLength, out uint returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr stringSid);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        [MarshalAs(UnmanagedType.LPWStr)] string stringSecurityDescriptor,
        uint stringSDRevision, out IntPtr securityDescriptor, IntPtr securityDescriptorSize);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorDacl(
        IntPtr pSecurityDescriptor, [MarshalAs(UnmanagedType.Bool)] out bool lpbDaclPresent,
        out IntPtr pDacl, [MarshalAs(UnmanagedType.Bool)] out bool lpbDaclDefaulted);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint SetNamedSecurityInfoW(
        [MarshalAs(UnmanagedType.LPWStr)] string pObjectName,
        int objectType, uint securityInfo, IntPtr psidOwner, IntPtr psidGroup, IntPtr pDacl, IntPtr pSacl);

    [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
    private static extern int NativeChmod([MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, uint mode);

    [DllImport("libc", EntryPoint = "readlink", SetLastError = true)]
    private static extern IntPtr NativeReadLink([MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, byte[] buf, UIntPtr bufsiz);

#if NETFRAMEWORK
    [DllImport("libc", EntryPoint = "creat", SetLastError = true)]
    private static extern int NativeCreat([MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, uint mode);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int NativeClose(int fd);
#endif
}
