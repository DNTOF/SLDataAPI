// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Text;
using System.Threading;

namespace SLDataAPI.Services;

/// <summary>Shell 类型分类（决定单次 exec 参数格式与交互会话启动参数）。</summary>
public enum TerminalShellKind
{
    Cmd,
    PowerShell,
    Posix,
}

/// <summary>解析后的 Shell 可执行文件与参数规格。</summary>
public sealed class TerminalShellSpec
{
    public string FileName { get; }
    public string InteractiveArguments { get; }
    public TerminalShellKind Kind { get; }

    public TerminalShellSpec(string fileName, string interactiveArguments, TerminalShellKind kind)
    {
        FileName = fileName;
        InteractiveArguments = interactiveArguments;
        Kind = kind;
    }
}

/// <summary>规整与钳制后的远程终端配置快照（纯数据，无游戏依赖）。</summary>
public sealed class TerminalSettings
{
    public const int DefaultExecTimeoutSeconds = 30;
    public const int MaxExecTimeoutSecondsLimit = 3600;

    public const int DefaultIdleTimeoutSeconds = 300;
    public const int MaxIdleTimeoutSecondsLimit = 86400;

    public const int DefaultMaxSessionSeconds = 1800;
    public const int MaxSessionSecondsLimit = 86400;

    public const int DefaultMaxSessions = 2;
    public const int MaxSessionsLimit = 32;

    public const int DefaultMaxOutputBytes = 1048576;
    public const int MaxOutputBytesLimit = 16 * 1024 * 1024;

    public const string DefaultAuditLogFileName = "terminal-audit.log";

    public bool Enabled { get; }
    public string Shell { get; }
    public string WorkingDirectory { get; }
    public int ExecTimeoutSeconds { get; }
    public int IdleTimeoutSeconds { get; }
    public int MaxSessionSeconds { get; }
    public int MaxSessions { get; }
    public int MaxOutputBytes { get; }
    public string AuditLogPath { get; }

    public TerminalSettings(
        bool enabled,
        string? shell,
        string? workingDirectory,
        int execTimeoutSeconds,
        int idleTimeoutSeconds,
        int maxSessionSeconds,
        int maxSessions,
        int maxOutputBytes,
        string? auditLog,
        string? defaultConfigDir = null)
    {
        Enabled = enabled;
        Shell = (shell ?? "").Trim();
        WorkingDirectory = (workingDirectory ?? "").Trim();
        ExecTimeoutSeconds = ClampPositiveOrDefault(execTimeoutSeconds, DefaultExecTimeoutSeconds, MaxExecTimeoutSecondsLimit);
        IdleTimeoutSeconds = ClampPositiveOrDefault(idleTimeoutSeconds, DefaultIdleTimeoutSeconds, MaxIdleTimeoutSecondsLimit);
        MaxSessionSeconds = ClampPositiveOrDefault(maxSessionSeconds, DefaultMaxSessionSeconds, MaxSessionSecondsLimit);
        MaxSessions = ClampPositiveOrDefault(maxSessions, DefaultMaxSessions, MaxSessionsLimit);
        MaxOutputBytes = ClampPositiveOrDefault(maxOutputBytes, DefaultMaxOutputBytes, MaxOutputBytesLimit);
        AuditLogPath = TerminalPolicy.ResolveAuditLogPath(auditLog, defaultConfigDir);
    }

    private static int ClampPositiveOrDefault(int value, int defaultValue, int maxLimit)
    {
        if (value <= 0) return defaultValue;
        return value > maxLimit ? maxLimit : value;
    }
}

/// <summary>
/// 远程终端纯逻辑策略集：配置钳制、单次超时上限、Shell 解析与参数编码、输出字节截断、并发会话闸门、空闲与最长寿命判定。
/// 无任何 Unity / LabAPI 依赖，可在 Windows 与 Linux CI 直接单测。
/// </summary>
public static class TerminalPolicy
{
    public const string ReasonProcessExited = "process_exited";
    public const string ReasonIdleTimeout = "idle_timeout";
    public const string ReasonMaxSessionTimeout = "max_session_timeout";
    public const string ReasonClientClosed = "client_closed";
    public const string ReasonServerShutdown = "server_shutdown";

    public static bool IsWindowsPlatform()
    {
        PlatformID p = Environment.OSVersion.Platform;
        return p != PlatformID.Unix && p != PlatformID.MacOSX;
    }

    /// <summary>
    /// 解析审计日志绝对路径：空值默认落到 <c>&lt;configDir&gt;/terminal-audit.log</c>；相对路径按 <c>configDir</c> 解析。
    /// </summary>
    public static string ResolveAuditLogPath(string? configuredPath, string? configDir)
    {
        string baseDir = string.IsNullOrWhiteSpace(configDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory",
                "SLDataAPI")
            : configDir!.Trim();

        if (string.IsNullOrWhiteSpace(configuredPath))
            return Path.Combine(baseDir, TerminalSettings.DefaultAuditLogFileName);

        string trimmed = configuredPath!.Trim();
        if (Path.IsPathRooted(trimmed))
            return Path.GetFullPath(trimmed);

        return Path.GetFullPath(Path.Combine(baseDir, trimmed));
    }

    /// <summary>
    /// 校验并计算单次命令执行的有效超时（秒）：未传则取配置上限；传入 ≤ 0 判为参数非法；传入超配置上限则钳制到配置上限。
    /// </summary>
    public static bool TryResolveExecTimeout(
        int? requestedSeconds,
        int configMaxSeconds,
        out int effectiveSeconds,
        out string errorMessage)
    {
        int cap = configMaxSeconds <= 0
            ? TerminalSettings.DefaultExecTimeoutSeconds
            : Math.Min(configMaxSeconds, TerminalSettings.MaxExecTimeoutSecondsLimit);

        if (!requestedSeconds.HasValue)
        {
            effectiveSeconds = cap;
            errorMessage = "";
            return true;
        }

        if (requestedSeconds.Value <= 0)
        {
            effectiveSeconds = cap;
            errorMessage = Localization.T(
                "timeout_seconds 必须大于 0",
                "timeout_seconds must be greater than 0");
            return false;
        }

        effectiveSeconds = Math.Min(requestedSeconds.Value, cap);
        errorMessage = "";
        return true;
    }

    /// <summary>
    /// 解析配置的 Shell（空串按 OS 默认：Windows 用 <c>cmd.exe /Q</c>；Linux 优先 <c>/bin/bash</c> 否则 <c>/bin/sh</c>）。
    /// 不把用户输入拼接进多层 Shell，仅确定 Shell 可执行程序与固定交互参数。
    /// </summary>
    public static TerminalShellSpec ResolveShell(
        string? configuredShell,
        bool isWindows,
        Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        string raw = (configuredShell ?? "").Trim();

        if (raw.Length == 0)
        {
            if (isWindows)
                return new TerminalShellSpec("cmd.exe", "/Q", TerminalShellKind.Cmd);

            string posixDefault = fileExists("/bin/bash") ? "/bin/bash" : "/bin/sh";
            return new TerminalShellSpec(posixDefault, "", TerminalShellKind.Posix);
        }

        SplitCommandAndArgs(raw, fileExists, out string exe, out string extraArgs);
        TerminalShellKind kind = ClassifyShell(exe, isWindows);

        string interactiveArgs = extraArgs;
        if (string.IsNullOrWhiteSpace(interactiveArgs))
        {
            interactiveArgs = kind switch
            {
                TerminalShellKind.Cmd => "/Q",
                TerminalShellKind.PowerShell => "-NoLogo -NoProfile",
                _ => "",
            };
        }

        return new TerminalShellSpec(exe, interactiveArgs, kind);
    }

    /// <summary>
    /// 为单次命令执行构造 <c>ProcessStartInfo.Arguments</c>（用于 net48 或 cmd.exe）：
    /// - <c>cmd.exe</c>：使用官方 <c>/d /s /c "&lt;command&gt;"</c> 规则（外层成对双引号整体剥离，内部原样透传给 cmd 解析器）；
    /// - <c>powershell</c> / <c>pwsh</c>：<c>-NoLogo -NoProfile -NonInteractive -Command &lt;CRT 转义参数&gt;</c>；
    /// - POSIX Shell：<c>-c &lt;单引号安全封装&gt;</c>（net8.0 下由调用方直接走 ArgumentList）。
    /// </summary>
    public static string BuildExecArguments(TerminalShellSpec spec, string command)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        command ??= "";

        switch (spec.Kind)
        {
            case TerminalShellKind.Cmd:
                return "/d /s /c \"" + command + "\"";

            case TerminalShellKind.PowerShell:
                return "-NoLogo -NoProfile -NonInteractive -Command " + QuoteWindowsArgv(command);

            default:
                return "-c " + QuotePosixSingleQuoted(command);
        }
    }

    /// <summary>Windows CommandLineToArgvW 兼容的单参数转义。</summary>
    public static string QuoteWindowsArgv(string arg)
    {
        if (arg == null || arg.Length == 0)
            return "\"\"";

        var sb = new StringBuilder(arg.Length + 8);
        sb.Append('"');
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }
        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Mono / POSIX g_shell_parse_argv 兼容的单引号字面量封装。</summary>
    public static string QuotePosixSingleQuoted(string arg)
    {
        if (string.IsNullOrEmpty(arg))
            return "''";
        return "'" + arg.Replace("'", "'\\''") + "'";
    }

    private static TerminalShellKind ClassifyShell(string executable, bool isWindows)
    {
        string name = "";
        try
        {
            int slash = Math.Max(executable.LastIndexOf('/'), executable.LastIndexOf('\\'));
            name = slash >= 0 ? executable.Substring(slash + 1) : executable;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
        }
        catch
        {
            name = executable;
        }

        string lower = name.Trim().ToLowerInvariant();
        if (lower == "cmd")
            return TerminalShellKind.Cmd;
        if (lower == "powershell" || lower == "pwsh")
            return TerminalShellKind.PowerShell;
        if (lower == "sh" || lower == "bash" || lower == "zsh" || lower == "dash" || lower == "ash" || lower == "ksh")
            return TerminalShellKind.Posix;

        return isWindows ? TerminalShellKind.Cmd : TerminalShellKind.Posix;
    }

    private static void SplitCommandAndArgs(string raw, Func<string, bool> fileExists, out string exe, out string args)
    {
        if (raw.StartsWith("\"", StringComparison.Ordinal))
        {
            int close = raw.IndexOf('"', 1);
            if (close > 1)
            {
                exe = raw.Substring(1, close - 1);
                args = raw.Substring(close + 1).Trim();
                return;
            }
        }

        // 若整个字符串本身就是磁盘上存在的可执行路径（例如含空格的 C:\Program Files\PowerShell\7\pwsh.exe），不按空格切分
        try
        {
            if (fileExists(raw))
            {
                exe = raw;
                args = "";
                return;
            }
        }
        catch { /* 忽略非法路径字符检查异常，继续按首个空白切分 */ }

        int ws = -1;
        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsWhiteSpace(raw[i]))
            {
                ws = i;
                break;
            }
        }

        if (ws < 0)
        {
            exe = raw;
            args = "";
            return;
        }

        exe = raw.Substring(0, ws);
        args = raw.Substring(ws + 1).Trim();
    }
}

/// <summary>
/// 按 UTF-8 字节上限截断输出的线程安全累加器（供 exec 合并计量 stdout+stderr，或供单个 WS 会话累计计量输出）。
/// 截断时严格对齐 UTF-16 代理项对边界，绝不切碎多字节 Unicode 字符。
/// </summary>
public sealed class TerminalOutputLimiter
{
    private readonly object _gate = new object();
    private readonly int _maxBytes;
    private int _usedBytes;
    private bool _truncated;

    public TerminalOutputLimiter(int maxBytes)
    {
        _maxBytes = maxBytes > 0 ? maxBytes : TerminalSettings.DefaultMaxOutputBytes;
    }

    public int MaxBytes => _maxBytes;
    public int UsedBytes { get { lock (_gate) return _usedBytes; } }
    public bool Truncated { get { lock (_gate) return _truncated; } }

    /// <summary>
    /// 尝试消费一段文本输出：返回本次允许保留的前缀字符串（超出上限后返回空串），以及本次是否触发或已处于截断状态。
    /// </summary>
    public string Accept(string? chunk, out bool truncatedNow)
    {
        if (string.IsNullOrEmpty(chunk))
        {
            lock (_gate)
            {
                truncatedNow = _truncated;
                return "";
            }
        }

        lock (_gate)
        {
            if (_truncated || _usedBytes >= _maxBytes)
            {
                _truncated = true;
                truncatedNow = true;
                return "";
            }

            int remaining = _maxBytes - _usedBytes;
            int fullBytes = Encoding.UTF8.GetByteCount(chunk!);
            if (fullBytes <= remaining)
            {
                _usedBytes += fullBytes;
                truncatedNow = false;
                return chunk!;
            }

            string prefix = TakeUtf8Prefix(chunk!, remaining, out int takenBytes);
            _usedBytes += takenBytes;
            _truncated = true;
            truncatedNow = true;
            return prefix;
        }
    }

    private static string TakeUtf8Prefix(string text, int maxUtf8Bytes, out int takenBytes)
    {
        takenBytes = 0;
        if (maxUtf8Bytes <= 0 || string.IsNullOrEmpty(text))
            return "";

        int charEnd = 0;
        int i = 0;
        while (i < text.Length)
        {
            int charLen = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                charLen = 2;

            int bytes = Encoding.UTF8.GetByteCount(text.ToCharArray(i, charLen));
            if (takenBytes + bytes > maxUtf8Bytes)
                break;

            takenBytes += bytes;
            i += charLen;
            charEnd = i;
        }

        return charEnd == 0 ? "" : text.Substring(0, charEnd);
    }
}

/// <summary>
/// 并发交互终端会话数闸门（纯逻辑，线程安全，支持幂等释放）。
/// </summary>
public sealed class TerminalSessionLimiter
{
    private int _active;

    public int ActiveCount => Volatile.Read(ref _active);

    public bool TryAcquire(int maxSessions, out IDisposable? lease)
    {
        int cap = maxSessions > 0 ? maxSessions : TerminalSettings.DefaultMaxSessions;
        while (true)
        {
            int cur = Volatile.Read(ref _active);
            if (cur >= cap)
            {
                lease = null;
                return false;
            }
            if (Interlocked.CompareExchange(ref _active, cur + 1, cur) == cur)
            {
                lease = new Lease(this);
                return true;
            }
        }
    }

    private void ReleaseOnce()
    {
        Interlocked.Decrement(ref _active);
    }

    private sealed class Lease : IDisposable
    {
        private TerminalSessionLimiter? _owner;

        public Lease(TerminalSessionLimiter owner) => _owner = owner;

        public void Dispose()
        {
            var o = Interlocked.Exchange(ref _owner, null);
            o?.ReleaseOnce();
        }
    }
}

/// <summary>
/// 单个交互终端会话的空闲超时与最大生命周期追踪器（纯逻辑，时钟可注入，便于零延迟单测）。
/// 注意：只有会话启动与实际终端输入（<see cref="RecordInput"/>）才刷新空闲计时；WebSocket 心跳 ping 不延长空闲寿命。
/// </summary>
public sealed class TerminalSessionClock
{
    private readonly object _gate = new object();
    private readonly DateTime _startedUtc;
    private readonly TimeSpan _idleTimeout;
    private readonly TimeSpan _maxLifetime;
    private DateTime _lastInputUtc;

    public TerminalSessionClock(DateTime startedUtc, TimeSpan idleTimeout, TimeSpan maxLifetime)
    {
        _startedUtc = startedUtc;
        _lastInputUtc = startedUtc;
        _idleTimeout = idleTimeout > TimeSpan.Zero
            ? idleTimeout
            : TimeSpan.FromSeconds(TerminalSettings.DefaultIdleTimeoutSeconds);
        _maxLifetime = maxLifetime > TimeSpan.Zero
            ? maxLifetime
            : TimeSpan.FromSeconds(TerminalSettings.DefaultMaxSessionSeconds);
    }

    public DateTime StartedUtc => _startedUtc;
    public DateTime LastInputUtc { get { lock (_gate) return _lastInputUtc; } }

    public void RecordInput(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (nowUtc > _lastInputUtc)
                _lastInputUtc = nowUtc;
        }
    }

    public long ElapsedMilliseconds(DateTime nowUtc) =>
        Math.Max(0L, (long)(nowUtc - _startedUtc).TotalMilliseconds);

    /// <summary>
    /// 检查当前时刻会话是否已触发最大生命周期到期或空闲超时。
    /// 返回 true 时 <paramref name="reason"/> 为 <c>max_session_timeout</c> 或 <c>idle_timeout</c>。
    /// </summary>
    public bool IsExpired(DateTime nowUtc, out string reason)
    {
        lock (_gate)
        {
            if (nowUtc - _startedUtc >= _maxLifetime)
            {
                reason = TerminalPolicy.ReasonMaxSessionTimeout;
                return true;
            }

            if (nowUtc - _lastInputUtc >= _idleTimeout)
            {
                reason = TerminalPolicy.ReasonIdleTimeout;
                return true;
            }
        }

        reason = "";
        return false;
    }
}
