// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SLDataAPI.Services;

/// <summary>单次命令执行（/control/danger/terminal/exec）的结构化结果。</summary>
public sealed class TerminalExecResult
{
    public string Stdout { get; }
    public string Stderr { get; }
    public int ExitCode { get; }
    public bool TimedOut { get; }
    public bool Truncated { get; }
    public long DurationMs { get; }

    public TerminalExecResult(
        string stdout,
        string stderr,
        int exitCode,
        bool timedOut,
        bool truncated,
        long durationMs)
    {
        Stdout = stdout ?? "";
        Stderr = stderr ?? "";
        ExitCode = exitCode;
        TimedOut = timedOut;
        Truncated = truncated;
        DurationMs = Math.Max(0L, durationMs);
    }
}

/// <summary>
/// 远程终端子进程执行器（无 Unity / LabAPI / Newtonsoft 依赖，可在 net48 主工程与 net8.0 测试工程共用）。
///
/// 安全约束：
///   - <c>UseShellExecute = false</c>、<c>CreateNoWindow = true</c>；
///   - 不做多层 Shell 字符串拼接，按目标 Shell 类型仅传入单层固定参数或重定向标准输入；
///   - <c>settings.Enabled == false</c> 时硬拒绝，绝不调用 <c>Process.Start</c>；
///   - 超时、断开或插件卸载时终止整棵子进程树。
/// </summary>
public static class TerminalRunner
{
    private static readonly ConcurrentDictionary<int, Process> ActiveExecProcesses =
        new ConcurrentDictionary<int, Process>();

    /// <summary>全局共享的远程终端并发闸门（单次 exec 与交互式 WS 会话共同受 terminal_max_sessions 约束）。</summary>
    public static TerminalSessionLimiter SessionLimiter { get; } = new TerminalSessionLimiter();

    private static int _nextTrackingKey;
    private static long _totalProcessesSpawned;

    /// <summary>进程累计启动计数（供测试验证禁用态绝不派生子进程）。</summary>
    public static long TotalProcessesSpawned => Interlocked.Read(ref _totalProcessesSpawned);

    public static void ResetSpawnCounterForTests() => Interlocked.Exchange(ref _totalProcessesSpawned, 0L);

    /// <summary>解析并校验子进程工作目录（留空则回退当前工作目录）。</summary>
    public static bool TryResolveWorkingDirectory(
        string? configuredWorkingDirectory,
        out string workingDirectory,
        out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(configuredWorkingDirectory))
        {
            string cur = "";
            try { cur = Environment.CurrentDirectory; } catch { /* 忽略 */ }
            if (string.IsNullOrEmpty(cur) || !Directory.Exists(cur))
                cur = AppDomain.CurrentDomain.BaseDirectory;
            workingDirectory = cur;
            errorMessage = "";
            return true;
        }

        try
        {
            string full = Path.GetFullPath(configuredWorkingDirectory!.Trim());
            if (!Directory.Exists(full))
            {
                workingDirectory = "";
                errorMessage = Localization.T(
                    "终端工作目录不存在（请检查 terminal_working_directory）",
                    "Terminal working directory does not exist (check terminal_working_directory)");
                return false;
            }
            workingDirectory = full;
            errorMessage = "";
            return true;
        }
        catch (Exception ex)
        {
            workingDirectory = "";
            errorMessage = Localization.F(
                "终端工作目录非法: {0}",
                "Invalid terminal working directory: {0}",
                ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 执行单条系统命令并等待结束或超时。受并发上限（<c>settings.MaxSessions</c>）约束，槽位在 <c>finally</c> 中确保释放；
    /// 超时时强制终止整棵子进程树并返回已收集的输出。
    /// </summary>
    public static bool TryExecute(
        TerminalSettings settings,
        string command,
        int effectiveTimeoutSeconds,
        out TerminalExecResult? result,
        out string errorMessage,
        out string errorCode,
        TerminalSessionLimiter? limiter = null)
    {
        result = null;
        if (settings == null || !settings.Enabled)
        {
            errorMessage = Localization.DangerZoneDisabled;
            errorCode = Localization.CodeDangerZoneDisabled;
            return false;
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            errorMessage = Localization.T("缺少 command 字段", "Missing command field");
            errorCode = Localization.CodeInvalidArgument;
            return false;
        }

        if (command.IndexOf('\0') >= 0)
        {
            errorMessage = Localization.T("command 不得包含空字节", "command must not contain null bytes");
            errorCode = Localization.CodeInvalidArgument;
            return false;
        }

        if (!TryResolveWorkingDirectory(settings.WorkingDirectory, out string workDir, out errorMessage))
        {
            errorCode = Localization.CodeInvalidArgument;
            return false;
        }

        TerminalSessionLimiter activeLimiter = limiter ?? SessionLimiter;
        if (!activeLimiter.TryAcquire(settings.MaxSessions, out IDisposable? lease) || lease == null)
        {
            errorMessage = Localization.F(
                "远程终端并发数已达上限（上限 {0}）",
                "Remote terminal concurrency limit reached (max {0})",
                settings.MaxSessions);
            errorCode = Localization.CodeTooManyRequests;
            return false;
        }

        try
        {
            TerminalShellSpec shellSpec = TerminalPolicy.ResolveShell(settings.Shell, TerminalPolicy.IsWindowsPlatform());
            ProcessStartInfo psi = CreateExecStartInfo(shellSpec, command, workDir, ResolveStreamEncoding(settings));

            var process = new Process { StartInfo = psi };
            int trackingKey = Interlocked.Increment(ref _nextTrackingKey);
            var sw = Stopwatch.StartNew();

            try
            {
                if (!process.Start())
                {
                    errorMessage = Localization.T("终端子进程启动失败", "Failed to start terminal child process");
                    errorCode = Localization.CodeOperationFailed;
                    process.Dispose();
                    return false;
                }
            }
            catch (Exception ex)
            {
                process.Dispose();
                errorMessage = Localization.F("终端子进程启动失败: {0}", "Failed to start terminal child process: {0}", ex.Message);
                errorCode = Localization.CodeOperationFailed;
                return false;
            }

            Interlocked.Increment(ref _totalProcessesSpawned);
            ActiveExecProcesses[trackingKey] = process;

            try
            {
                // 单次命令不接受交互输入：立即关闭 stdin，防止需要交互读入的命令阻塞到超时
                try { process.StandardInput.Close(); } catch { /* 忽略 */ }

                var limiterOut = new TerminalOutputLimiter(settings.MaxOutputBytes);
                var stdoutBuilder = new StringBuilder();
                var stderrBuilder = new StringBuilder();

                Task stdoutTask = Task.Run(() => PumpReaderToBuilder(process.StandardOutput, limiterOut, stdoutBuilder));
                Task stderrTask = Task.Run(() => PumpReaderToBuilder(process.StandardError, limiterOut, stderrBuilder));

                int timeoutMs = Math.Max(1, effectiveTimeoutSeconds) * 1000;
                bool exited = WaitForProcessExit(process, timeoutMs);
                bool timedOut = false;

                if (!exited)
                {
                    timedOut = true;
                    KillProcessTree(process);
                    // 给管道泵短暂收尾窗口；若仍有孙进程残留句柄则主动关闭流解除阻塞
                    if (!Task.WaitAll(new[] { stdoutTask, stderrTask }, 400))
                    {
                        try { process.StandardOutput.Close(); } catch { /* 忽略 */ }
                        try { process.StandardError.Close(); } catch { /* 忽略 */ }
                        try { Task.WaitAll(new[] { stdoutTask, stderrTask }, 200); } catch { /* 忽略 */ }
                    }
                }
                else
                {
                    // 进程已自然退出：等待管道读完缓冲字节（设上限防止后台守护子进程继承管道不关）
                    if (!Task.WaitAll(new[] { stdoutTask, stderrTask }, 1500))
                    {
                        try { process.StandardOutput.Close(); } catch { /* 忽略 */ }
                        try { process.StandardError.Close(); } catch { /* 忽略 */ }
                        try { Task.WaitAll(new[] { stdoutTask, stderrTask }, 200); } catch { /* 忽略 */ }
                    }
                }

                sw.Stop();
                int exitCode = -1;
                if (!timedOut)
                {
                    try { exitCode = process.ExitCode; } catch { exitCode = -1; }
                }

                result = new TerminalExecResult(
                    stdoutBuilder.ToString(),
                    stderrBuilder.ToString(),
                    exitCode,
                    timedOut,
                    limiterOut.Truncated,
                    sw.ElapsedMilliseconds);

                errorMessage = "";
                errorCode = "";
                return true;
            }
            finally
            {
                ActiveExecProcesses.TryRemove(trackingKey, out _);
                try { process.Dispose(); } catch { /* 忽略 */ }
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>插件停用时终止所有仍在运行的单次 exec 子进程树。</summary>
    public static void KillAllActiveExecs()
    {
        foreach (var kv in ActiveExecProcesses)
        {
            if (ActiveExecProcesses.TryRemove(kv.Key, out var proc))
            {
                KillProcessTree(proc);
            }
        }
    }

    /// <summary>
    /// 按 <c>terminal_encoding</c> 解析终端标准流编码（auto = Windows 系统 OEM 代码页，其它平台 UTF-8；
    /// 无法识别时回退 UTF-8，告警由 <c>TerminalService</c> 在配置加载时输出）。
    /// </summary>
    internal static Encoding ResolveStreamEncoding(TerminalSettings settings) =>
        TerminalEncoding.Resolve(settings?.EncodingSetting, TerminalPolicy.IsWindowsPlatform(), out _, out _);

    internal static ProcessStartInfo CreateExecStartInfo(TerminalShellSpec spec, string command, string workingDirectory, Encoding? streamEncoding = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = spec.FileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (streamEncoding != null)
        {
            psi.StandardOutputEncoding = streamEncoding;
            psi.StandardErrorEncoding = streamEncoding;
        }

#if NET5_0_OR_GREATER
        if (spec.Kind == TerminalShellKind.Cmd)
        {
            psi.Arguments = TerminalPolicy.BuildExecArguments(spec, command);
        }
        else if (spec.Kind == TerminalShellKind.PowerShell)
        {
            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(command);
        }
        else
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
        }
#else
        psi.Arguments = TerminalPolicy.BuildExecArguments(spec, command);
#endif
        return psi;
    }

    internal static ProcessStartInfo CreateInteractiveStartInfo(TerminalShellSpec spec, string workingDirectory, Encoding? streamEncoding = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = spec.FileName,
            Arguments = spec.InteractiveArguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (streamEncoding != null)
        {
            psi.StandardOutputEncoding = streamEncoding;
            psi.StandardErrorEncoding = streamEncoding;
        }

        return psi;
    }

    internal static void IncrementSpawnCounter() => Interlocked.Increment(ref _totalProcessesSpawned);

    private static void PumpReaderToBuilder(StreamReader reader, TerminalOutputLimiter limiter, StringBuilder target)
    {
        char[] buf = new char[4096];
        try
        {
            while (true)
            {
                int n = reader.Read(buf, 0, buf.Length);
                if (n <= 0)
                    break;

                if (!limiter.Truncated)
                {
                    string chunk = new string(buf, 0, n);
                    string accepted = limiter.Accept(chunk, out _);
                    if (accepted.Length > 0)
                        target.Append(accepted);
                }
                // 超出上限后继续排空管道但不追加内存，避免子进程写满管道缓冲后死锁
            }
        }
        catch
        {
            // 流被关闭或进程已终止
        }
    }

    private static bool WaitForProcessExit(Process process, int timeoutMs)
    {
        try
        {
            return process.WaitForExit(timeoutMs);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>终止指定进程及其整棵后代进程树（兼容 net48 与 net8.0，覆盖 Windows 与 Linux）。</summary>
    public static void KillProcessTree(Process? process)
    {
        if (process == null)
            return;

        int pid;
        try
        {
            if (process.HasExited)
                return;
            pid = process.Id;
        }
        catch
        {
            return;
        }

#if NET5_0_OR_GREATER
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch
        {
            try { process.Kill(); } catch { /* 忽略 */ }
        }
#else
        if (TerminalPolicy.IsWindowsPlatform())
        {
            TryRunTaskkillWindows(pid);
            try { if (!process.HasExited) process.Kill(); } catch { /* 忽略 */ }
        }
        else
        {
            TryKillUnixProcessTree(pid);
            try { if (!process.HasExited) process.Kill(); } catch { /* 忽略 */ }
        }
#endif
    }

#if !NET5_0_OR_GREATER
    private static void TryRunTaskkillWindows(int pid)
    {
        try
        {
            string sysDir = Environment.SystemDirectory;
            string taskkill = !string.IsNullOrWhiteSpace(sysDir)
                ? Path.Combine(sysDir, "taskkill.exe")
                : "taskkill.exe";
            var psi = new ProcessStartInfo
            {
                FileName = taskkill,
                Arguments = "/PID " + pid.ToString(CultureInfo.InvariantCulture) + " /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var killer = Process.Start(psi))
            {
                killer?.WaitForExit(2000);
            }
        }
        catch
        {
            // 回退由调用方 process.Kill() 兜底
        }
    }

    private static void TryKillUnixProcessTree(int rootPid)
    {
        try
        {
            var childrenByParent = ReadLinuxProcParentMap();
            var toKill = new List<int>();
            CollectDescendants(rootPid, childrenByParent, toKill, new HashSet<int>());

            // 先杀叶子后代，再杀父进程，避免父进程死后子进程脱离树
            for (int i = toKill.Count - 1; i >= 0; i--)
            {
                int childPid = toKill[i];
                try
                {
                    using (var p = Process.GetProcessById(childPid))
                        p.Kill();
                }
                catch { /* 已退出忽略 */ }
            }
        }
        catch
        {
            // /proc 不可用时继续尝试 kill 命令兜底
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/bin/kill",
                Arguments = "-KILL " + rootPid.ToString(CultureInfo.InvariantCulture),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var killer = Process.Start(psi))
            {
                killer?.WaitForExit(1000);
            }
        }
        catch
        {
            // 回退由调用方 process.Kill() 兜底
        }
    }

    private static Dictionary<int, List<int>> ReadLinuxProcParentMap()
    {
        var map = new Dictionary<int, List<int>>();
        if (!Directory.Exists("/proc"))
            return map;

        foreach (string dir in Directory.GetDirectories("/proc"))
        {
            string name = Path.GetFileName(dir);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
                continue;

            string statPath = Path.Combine(dir, "stat");
            try
            {
                string stat = File.ReadAllText(statPath);
                int closeParen = stat.LastIndexOf(')');
                if (closeParen < 0 || closeParen + 2 >= stat.Length)
                    continue;

                // /proc/<pid>/stat 在 ") " 之后依次为 state (0) 与 ppid (1)
                string[] fields = stat.Substring(closeParen + 2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 2)
                    continue;
                if (!int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ppid))
                    continue;

                if (!map.TryGetValue(ppid, out var list))
                {
                    list = new List<int>();
                    map[ppid] = list;
                }
                list.Add(pid);
            }
            catch
            {
                // 进程可能瞬间已退出
            }
        }

        return map;
    }

    private static void CollectDescendants(
        int pid,
        Dictionary<int, List<int>> childrenByParent,
        List<int> ordered,
        HashSet<int> visited)
    {
        if (!visited.Add(pid))
            return;
        if (!childrenByParent.TryGetValue(pid, out var kids))
            return;

        foreach (int k in kids)
        {
            if (visited.Contains(k))
                continue;
            ordered.Add(k);
            CollectDescendants(k, childrenByParent, ordered, visited);
        }
    }
#endif
}

/// <summary>
/// 交互式重定向 Shell 子进程包装器（供 /control/danger/terminal/ws 会话使用，无游戏依赖）。
/// </summary>
public sealed class TerminalInteractiveProcess : IDisposable
{
    private readonly Process _process;
    private readonly TerminalOutputLimiter _limiter;
    private readonly object _stdinLock = new object();
    private readonly StreamWriter _stdin;
    private readonly Action<string, string, bool> _onOutput;
    private readonly Action<int> _onProcessExited;
    private readonly Action? _onOutputLimitExceeded;
    private int _disposed;

    public string ShellExecutable { get; }

    private TerminalInteractiveProcess(
        Process process,
        string shellExecutable,
        TerminalOutputLimiter limiter,
        Action<string, string, bool> onOutput,
        Action<int> onProcessExited,
        Action? onOutputLimitExceeded,
        Encoding inputEncoding)
    {
        _process = process;
        // 输入与输出使用同一编码（中文系统 cmd.exe 读取 OEM 代码页），避免中文命令被当作乱码；无 BOM 前导
        _stdin = new StreamWriter(process.StandardInput.BaseStream, inputEncoding) { AutoFlush = true };
        ShellExecutable = shellExecutable;
        _limiter = limiter;
        _onOutput = onOutput;
        _onProcessExited = onProcessExited;
        _onOutputLimitExceeded = onOutputLimitExceeded;
    }

    public bool OutputTruncated => _limiter.Truncated;

    public static bool TryStart(
        TerminalSettings settings,
        Action<string, string, bool> onOutput,
        Action<int> onProcessExited,
        out TerminalInteractiveProcess? instance,
        out string errorMessage,
        out string errorCode,
        Action? onOutputLimitExceeded = null)
    {
        instance = null;
        if (settings == null || !settings.Enabled)
        {
            errorMessage = Localization.DangerZoneDisabled;
            errorCode = Localization.CodeDangerZoneDisabled;
            return false;
        }

        if (!TerminalRunner.TryResolveWorkingDirectory(settings.WorkingDirectory, out string workDir, out errorMessage))
        {
            errorCode = Localization.CodeInvalidArgument;
            return false;
        }

        TerminalShellSpec spec = TerminalPolicy.ResolveShell(settings.Shell, TerminalPolicy.IsWindowsPlatform());
        Encoding streamEncoding = TerminalRunner.ResolveStreamEncoding(settings);
        ProcessStartInfo psi = TerminalRunner.CreateInteractiveStartInfo(spec, workDir, streamEncoding);
        var process = new Process { StartInfo = psi };

        try
        {
            if (!process.Start())
            {
                process.Dispose();
                errorMessage = Localization.T("交互终端子进程启动失败", "Failed to start interactive terminal child process");
                errorCode = Localization.CodeOperationFailed;
                return false;
            }
        }
        catch (Exception ex)
        {
            process.Dispose();
            errorMessage = Localization.F("交互终端子进程启动失败: {0}", "Failed to start interactive terminal child process: {0}", ex.Message);
            errorCode = Localization.CodeOperationFailed;
            return false;
        }

        TerminalRunner.IncrementSpawnCounter();

        var limiter = new TerminalOutputLimiter(settings.MaxOutputBytes);
        var wrapper = new TerminalInteractiveProcess(
            process,
            Path.GetFileName(spec.FileName),
            limiter,
            onOutput,
            onProcessExited,
            onOutputLimitExceeded,
            streamEncoding);
        wrapper.StartPumps();

        instance = wrapper;
        errorMessage = "";
        errorCode = "";
        return true;
    }

    private void StartPumps()
    {
        Task stdoutTask = Task.Run(() => PumpStream(_process.StandardOutput, "stdout"));
        Task stderrTask = Task.Run(() => PumpStream(_process.StandardError, "stderr"));

        Task.Run(() =>
        {
            try { _process.WaitForExit(); } catch { /* 忽略 */ }
            if (!Task.WaitAll(new[] { stdoutTask, stderrTask }, 400))
            {
                try { _process.StandardOutput.Close(); } catch { /* 忽略 */ }
                try { _process.StandardError.Close(); } catch { /* 忽略 */ }
                try { Task.WaitAll(new[] { stdoutTask, stderrTask }, 150); } catch { /* 忽略 */ }
            }

            int code = -1;
            try { code = _process.ExitCode; } catch { code = -1; }
            _onProcessExited(code);
        });
    }

    private void PumpStream(StreamReader reader, string streamName)
    {
        char[] buf = new char[4096];
        try
        {
            while (Volatile.Read(ref _disposed) == 0)
            {
                int n = reader.Read(buf, 0, buf.Length);
                if (n <= 0)
                    break;

                string raw = new string(buf, 0, n);
                string accepted = _limiter.Accept(raw, out bool truncatedNow, out bool reachedLimitFirstTime);
                if (reachedLimitFirstTime)
                {
                    // 先发送最终（截断后的）输出帧，随后立即关闭会话并终止整棵子进程树
                    _onOutput(streamName, accepted, true);
                    try { _onOutputLimitExceeded?.Invoke(); } catch { /* 忽略 */ }
                    TerminateTree();
                    break;
                }

                if (truncatedNow)
                {
                    // 另一路标准流已触发 output_limit，停止继续读取
                    break;
                }

                if (accepted.Length > 0)
                {
                    _onOutput(streamName, accepted, false);
                }
            }
        }
        catch
        {
            // 流关闭或进程结束
        }
    }

    public bool TryWriteInput(string data)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrEmpty(data))
            return false;

        lock (_stdinLock)
        {
            try
            {
                if (_process.HasExited)
                    return false;
                _stdin.Write(data);
                _stdin.Flush();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void CloseStandardInput()
    {
        lock (_stdinLock)
        {
            try { _process.StandardInput.Close(); } catch { /* 忽略 */ }
        }
    }

    public void TerminateTree()
    {
        TerminalRunner.KillProcessTree(_process);
        try { _process.StandardInput.Close(); } catch { /* 忽略 */ }
        try { _process.StandardOutput.Close(); } catch { /* 忽略 */ }
        try { _process.StandardError.Close(); } catch { /* 忽略 */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        TerminateTree();
        try { _process.Dispose(); } catch { /* 忽略 */ }
    }
}
