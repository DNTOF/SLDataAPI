// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>
/// GitHub Releases 更新检查（启动 + 可选 72h 静默周期，同一通道）。
/// install=true 时自动下载并替换插件 DLL（LabAPI 从文件字节加载插件、不锁定文件，
/// 覆盖后下次重启服务器生效）；install=false 时仅日志提示。
/// 稳定版策略：自动更新只接受稳定版——GitHub 的 prerelease/draft 标记（权威）
/// 与 tag 语义识别（beta/alpha/rc/preview/dev 等）双保险，预发布版本一律跳过。
/// 失败（无网络、限流、校验不过）一律安全降级，不影响插件正常运行。
/// 周期检查默认跟随 auto_update_check；距上次检查不足间隔则跳过（状态文件），避免重启刷 API。
/// 无更新：Debug；有新版本或检查失败：Warn。不占游戏主线程。
/// </summary>
public static class UpdateChecker
{
    private const string ReleasesApiUrl = "https://api.github.com/repos/DNTOF/SLDataAPI/releases/latest";
    private const int MaxDllBytes = UpdateCheckLogic.MaxDllBytes;   // 5MB 上限，防恶意超大文件
    private static readonly TimeSpan MaxSleep = TimeSpan.FromHours(6);

    private static readonly HttpClient Http = new HttpClient(
        new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
        disposeHandler: true)
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static readonly string AsmName =
        typeof(UpdateChecker).Assembly.GetName().Name ?? "SLDataAPI";

    private static readonly object Gate = new();
    private static CancellationTokenSource? _cts;
    private static int _inFlight;

    static UpdateChecker()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("SLDataAPI-Updater");
    }

    /// <summary>
    /// 启动检查调度：若距上次检查已过间隔（或无状态）则立即异步检查，
    /// intervalHours&gt;0 时再按间隔静默复查。不阻塞调用线程。
    /// </summary>
    public static void Start(Version currentVersion, bool install, int intervalHours, string? stateDir)
    {
        Stop();
        var cts = new CancellationTokenSource();
        lock (Gate) { _cts = cts; }
        string statePath = UpdateCheckLogic.StatePath(stateDir);
        TimeSpan interval = UpdateCheckLogic.IntervalFromHours(intervalHours);
        _ = Task.Run(() => LoopAsync(currentVersion, install, interval, statePath, cts.Token));
    }

    /// <summary>取消周期循环；不等待在途 HTTP（停服不挡主线程）。</summary>
    public static void Stop()
    {
        CancellationTokenSource? cts;
        lock (Gate)
        {
            cts = _cts;
            _cts = null;
        }
        try { cts?.Cancel(); } catch { /* ignore */ }
        try { cts?.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>一次性异步检查（忽略间隔）。周期调度请用 Start。</summary>
    public static void CheckAsync(Version currentVersion, bool install)
    {
        _ = Task.Run(() => RunCheckAsync(currentVersion, install, persistPath: "", CancellationToken.None));
    }

    private static async Task LoopAsync(
        Version currentVersion, bool install, TimeSpan interval, string statePath, CancellationToken ct)
    {
        bool periodic = interval > TimeSpan.Zero;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (UpdateCheckLogic.IsDueFromFile(statePath, DateTime.UtcNow, interval))
                    await RunCheckAsync(currentVersion, install, statePath, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warn($"[SLDataAPI] 更新检查失败（不影响正常运行）: {ex.Message}");
                UpdateCheckLogic.TrySaveLastCheckUtc(statePath, DateTime.UtcNow);
            }

            if (!periodic)
                break;

            TimeSpan wait = UpdateCheckLogic.DelayUntilDue(
                UpdateCheckLogic.LoadLastCheckUtc(statePath), DateTime.UtcNow, interval);
            if (wait > MaxSleep)
                wait = MaxSleep;
            if (wait < TimeSpan.FromSeconds(5))
                wait = TimeSpan.FromSeconds(5);
            try { await Task.Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static async Task RunCheckAsync(Version currentVersion, bool install, string persistPath, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
            return;
        try
        {
            await RunCheckCoreAsync(currentVersion, install, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 插件停用取消
        }
        catch (Exception ex)
        {
            Log.Warn($"[SLDataAPI] 更新检查失败（不影响正常运行）: {ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(persistPath))
                UpdateCheckLogic.TrySaveLastCheckUtc(persistPath, DateTime.UtcNow);
            Interlocked.Exchange(ref _inFlight, 0);
        }
    }

    private static async Task RunCheckCoreAsync(Version currentVersion, bool install, CancellationToken ct)
    {
        byte[]? rawBody = await UpdateCheckLogic.DownloadDllBoundedAsync(
            Http, ReleasesApiUrl, UpdateCheckLogic.MaxReleaseJsonBytes, Log.Warn, ct).ConfigureAwait(false);
        if (rawBody == null)
            return;

        string body = System.Text.Encoding.UTF8.GetString(rawBody);
        string? informational = typeof(UpdateChecker).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        bool currentIsPre = UpdateCheckLogic.IsPreReleaseInformationalVersion(informational);
        bool currentIsPatch = UpdateCheckLogic.IsPatchInformationalVersion(informational);
        var outcome = UpdateCheckLogic.EvaluateLatestRelease(body, currentVersion, out var remote, out string detail,
            currentIsPre, currentIsPatch);
        switch (outcome)
        {
            case UpdateCheckOutcome.Failed:
                Log.Warn($"[SLDataAPI] 更新检查失败（不影响正常运行）: {detail}");
                return;
            case UpdateCheckOutcome.PreReleaseSkipped:
                Log.Debug($"[SLDataAPI] 最新 Release 为预发布版本（{detail}），按稳定版策略跳过自动更新。");
                return;
            case UpdateCheckOutcome.UpToDate:
                Log.Debug("[SLDataAPI] 已是最新版本。");
                return;
            case UpdateCheckOutcome.UpdateAvailable:
                Log.Warn($"[SLDataAPI] 检测到新版本 v{remote}（当前 v{currentVersion}）。");
                if (!install)
                {
                    Log.Warn("[SLDataAPI] AutoUpdateInstall=false：仅提示，请前往 https://github.com/DNTOF/SLDataAPI/releases/latest 手动更新。");
                    return;
                }
                JObject obj = JObject.Parse(body);
                await InstallAsync(remote!, obj, ct).ConfigureAwait(false);
                return;
            default:
                Log.Warn($"[SLDataAPI] 更新检查失败（不影响正常运行）: 未知结果");
                return;
        }
    }

    private static async Task InstallAsync(Version remote, JObject release, CancellationToken ct)
    {
        string dllFile = AsmName + ".dll";
        JObject? asset = UpdateCheckLogic.FindAsset(release, dllFile);
        string? url = UpdateCheckLogic.FindAssetDownloadUrl(release, dllFile);
        if (asset == null || string.IsNullOrEmpty(url))
        {
            Log.Warn($"[SLDataAPI] Release 中未找到 {dllFile} 资产，放弃自动更新。");
            return;
        }

        if (!UpdateCheckLogic.TryExtractAssetSha256(asset, out string expectedSha256))
        {
            Log.Warn($"[SLDataAPI] Release 资产 {dllFile} 缺失或包含非法的 SHA-256 digest 字段，放弃自动更新。");
            return;
        }

        // X-02：流式下载并限长（强制 HTTPS + 白名单主机 + 逐跳重定向校验）
        byte[]? data = await UpdateCheckLogic.DownloadDllBoundedAsync(Http, url!, MaxDllBytes, Log.Warn, ct)
            .ConfigureAwait(false);
        if (data == null)
            return;

        // 目标目录取自身 DLL 所在位置（LabAPI 的 FilePath；程序集是字节加载的，
        // Assembly.Location 为空字符串，不能用）
        string? selfPath = Plugin.Instance?.FilePath;
        if (string.IsNullOrWhiteSpace(selfPath) || !File.Exists(selfPath))
        {
            Log.Warn("[SLDataAPI] 找不到自身 DLL 路径（LabAPI FilePath），放弃自动更新。");
            return;
        }

        string pluginsDir = Path.GetDirectoryName(selfPath);
        if (string.IsNullOrEmpty(pluginsDir) || !Directory.Exists(pluginsDir))
        {
            Log.Warn("[SLDataAPI] 插件目录不可用，放弃自动更新。");
            return;
        }

        string target = Path.Combine(pluginsDir, dllFile);
        byte[]? curToken = typeof(UpdateChecker).Assembly.GetName().GetPublicKeyToken();

        // 安全校验 + 原子替换（复用共享实现：SHA-256 + 合法程序集 + 名称一致 + 正式令牌 + StrongName 真验签）
        PluginDllInstallStatus status = UpdateCheckLogic.VerifyAndInstallPluginDll(
            data,
            selfPath!,
            target,
            AsmName,
            curToken,
            Log.Warn,
            expectedSha256);

        if (status == PluginDllInstallStatus.Installed)
        {
            Log.Warn(
                $"[SLDataAPI] 已自动更新到 v{remote}：{dllFile} 已替换，重启游戏服务器后生效。" +
                $"旧版备份为 {dllFile}.bak。");
        }
    }
}
