// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using LabApi.Loader;
using SLDataAPI.Integrations;
using SLDataAPI.Services;

namespace SLDataAPI.Module.SlPlayer;

/// <summary>
/// /control/plugins/slplayer 端点的业务实现 —— 直接调用 SLPlayer_GUI（DNT_OF 的 player_gui 项目）
/// 的 MusicController，而不是通过控制台命令拼字符串，WebUI 上就能按钮化控制音乐播放。
///
/// 设计原则（与 DntofDetector 一致）：
/// - 不对 SLPlayer.dll 建立编译期引用（可选依赖），全部反射按属性/方法名调用；
///   SLPlayer 未加载 / 版本属性名变动时返回明确错误而不是崩服。
///   SLPlayer 目前是 EXILED 插件，经 ExiledInterop 反射桥定位实例；
///   若其将来迁移为 LabAPI 原生插件，LabAPI 注册表查找同样能命中。
/// - 所有播放操作必须在 Unity 主线程执行（触碰 AudioPlayer），由调用方包在
///   MainThreadExecutor.RunOnMainThread 里。
/// - fetch（拉取云端 YAML 歌单）走服务器命令通道 .m fetch —— 复用命令输出捕获，
///   且 YAML 解析逻辑集中在 SLPlayer 侧，不在这里重复实现。
/// </summary>
public static class SlPlayerController
{
    private static object? FindPlugin() =>
        ExiledInterop.FindPlugin("SLPlayer")
        ?? PluginLoader.Plugins.Keys.FirstOrDefault(p => p != null && string.Equals(p.Name, "SLPlayer", StringComparison.OrdinalIgnoreCase)) as object;

    /// <summary>获取 SLPlayer 插件的 MusicController 实例；未加载/未就绪时抛异常。</summary>
    public static object GetController()
    {
        object? plugin = FindPlugin();
        if (plugin == null)
            throw new InvalidOperationException(Localization.T("SLPlayer 插件未加载", "SLPlayer plugin is not loaded"));
        object? controller = plugin.GetType().GetProperty("Controller")?.GetValue(plugin);
        if (controller == null)
            throw new InvalidOperationException(Localization.T("SLPlayer 控制器未就绪（插件可能仍在初始化）",
                "SLPlayer controller is not ready (the plugin may still be initializing)"));
        return controller;
    }

    private static object EnsureController(object? controller) =>
        controller ?? throw new InvalidOperationException(Localization.T("SLPlayer 控制器未就绪（插件可能仍在初始化）",
            "SLPlayer controller is not ready (the plugin may still be initializing)"));

    /// <summary>反射调用实例方法；返回方法返回值（无返回值时为 null），并解包 TargetInvocationException。</summary>
    private static object? Call(object target, string method, Type[] argTypes, object[] args)
    {
        object safeTarget = EnsureController(target);
        MethodInfo? mi = safeTarget.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.Instance, null, argTypes, null);
        if (mi == null)
            throw new InvalidOperationException(Localization.F("SLPlayer 缺少方法 {0}（版本不兼容？）",
                "SLPlayer is missing method {0} (incompatible version?)", method));
        try
        {
            return mi.Invoke(safeTarget, args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException != null)
        {
            throw new InvalidOperationException(tie.InnerException.Message, tie.InnerException);
        }
    }

    /// <summary>按名称读属性（找不到抛异常，供状态构建用），并解包 TargetInvocationException。</summary>
    private static object? GetProp(object target, string name)
    {
        object safeTarget = EnsureController(target);
        PropertyInfo? pi = safeTarget.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (pi == null)
            throw new InvalidOperationException(Localization.F("SLPlayer 缺少属性 {0}（版本不兼容？）",
                "SLPlayer is missing property {0} (incompatible version?)", name));
        try
        {
            return pi.GetValue(safeTarget);
        }
        catch (TargetInvocationException tie) when (tie.InnerException != null)
        {
            throw new InvalidOperationException(tie.InnerException.Message, tie.InnerException);
        }
    }

    // ------------------------------------------------------------------
    // action: status —— 完整播放状态（含播放列表，一次请求拉全）
    // ------------------------------------------------------------------
    public static object Status(object controller)
    {
        var playlist = GetProp(controller, "Playlist") as IList;
        int idx = GetProp(controller, "CurrentIndex") is int i ? i : -1;
        bool shuffle = GetProp(controller, "IsShuffle") is true;
        float vol = GetProp(controller, "CurrentVolume") is float v && !float.IsNaN(v) && !float.IsInfinity(v) ? v : 0f;
        int volPct = Math.Max(0, Math.Min(100, (int)Math.Round(vol * 100f)));
        string source = GetProp(controller, "SourceMode")?.ToString() ?? "Local";
        string? remoteUrl = GetProp(controller, "RemoteSourceUrl") as string;
        var timer = GetProp(controller, "PlaybackTimer") as Stopwatch;

        object? song = idx >= 0 && playlist != null && idx < playlist.Count ? playlist[idx] : null;
        string? display = song?.GetType().GetProperty("DisplayName")?.GetValue(song) as string;
        TimeSpan duration = song?.GetType().GetProperty("Duration")?.GetValue(song) is TimeSpan d ? d : TimeSpan.Zero;
        TimeSpan elapsed = timer?.Elapsed ?? TimeSpan.Zero;

        var list = BuildPlaylist(playlist, idx);

        return new
        {
            playing = song != null,
            index = idx,
            song = display,
            elapsed_seconds = (int)elapsed.TotalSeconds,
            duration_seconds = (int)duration.TotalSeconds,
            volume = volPct,
            shuffle,
            source = source == "Remote" ? "remote" : "local",
            remote_url = remoteUrl,
            playlist_count = list.Count,
            playlist = list
        };
    }

    // ------------------------------------------------------------------
    // action: list —— 仅播放列表
    // ------------------------------------------------------------------
    public static System.Collections.Generic.List<object> ListSongs(object controller)
    {
        var playlist = GetProp(controller, "Playlist") as IList;
        int idx = GetProp(controller, "CurrentIndex") is int i ? i : -1;
        return BuildPlaylist(playlist, idx);
    }

    private static System.Collections.Generic.List<object> BuildPlaylist(IList? playlist, int currentIndex)
    {
        var list = new System.Collections.Generic.List<object>();
        if (playlist == null)
            return list;

        for (int n = 0; n < playlist.Count; n++)
        {
            object? s = playlist[n];
            list.Add(new
            {
                index = n,
                display = s?.GetType().GetProperty("DisplayName")?.GetValue(s) as string ?? "?",
                duration_seconds = s?.GetType().GetProperty("Duration")?.GetValue(s) is TimeSpan dd ? (int)dd.TotalSeconds : 0,
                current = n == currentIndex
            });
        }
        return list;
    }

    // ------------------------------------------------------------------
    // 播放控制动作（返回提示文本）
    // ------------------------------------------------------------------
    public static string Play(object controller, int index)
    {
        object? result = Call(controller, "PlayIndex", new[] { typeof(int) }, new object[] { index });
        return result as string ?? Localization.T("已触发播放", "Playback started");
    }

    public static string PlayNext(object controller)
    {
        object? result = Call(controller, "PlayNext", Type.EmptyTypes, Array.Empty<object>());
        return result as string ?? Localization.T("已切换下一首", "Skipped to next track");
    }

    public static string Stop(object controller)
    {
        Call(controller, "Stop", Type.EmptyTypes, Array.Empty<object>());
        return Localization.T("音乐已停止播放", "Music stopped");
    }

    public static string SetVolume(object controller, int volumePercent)
    {
        object? result = Call(controller, "SetVolume", new[] { typeof(float) }, new object[] { volumePercent / 100f });
        return result as string ?? Localization.F("音量已设置为 {0}%", "Volume set to {0}%", volumePercent);
    }

    public static string SetShuffle(object controller, string mode)
    {
        object safeController = EnsureController(controller);
        PropertyInfo? pi = safeController.GetType().GetProperty("IsShuffle", BindingFlags.Public | BindingFlags.Instance);
        if (pi == null)
            throw new InvalidOperationException(Localization.T("SLPlayer 缺少 IsShuffle 属性（版本不兼容？）",
                "SLPlayer is missing the IsShuffle property (incompatible version?)"));

        string norm = (mode ?? "toggle").Trim().ToLowerInvariant();
        if (norm.Length == 0) norm = "toggle";

        bool cur;
        try { cur = pi.GetValue(safeController) is true; }
        catch (TargetInvocationException tie) when (tie.InnerException != null)
        {
            throw new InvalidOperationException(tie.InnerException.Message, tie.InnerException);
        }

        bool next = norm switch
        {
            "on" => true,
            "off" => false,
            "toggle" => !cur,
            _ => throw new ArgumentException(Localization.F("无效 shuffle 参数: {0}（支持 on / off / toggle）",
                "Invalid shuffle parameter: {0} (supported: on / off / toggle)", mode)),
        };
        try { pi.SetValue(safeController, next); }
        catch (TargetInvocationException tie) when (tie.InnerException != null)
        {
            throw new InvalidOperationException(tie.InnerException.Message, tie.InnerException);
        }
        return next
            ? Localization.T("已切换为随机模式", "Shuffle enabled")
            : Localization.T("已切换为顺序模式", "Shuffle disabled");
    }

    public static string Reload(object controller)
    {
        object? result = Call(controller, "ScanFiles", Type.EmptyTypes, Array.Empty<object>());
        int count = result is int n ? n : 0;
        return Localization.F("扫描完成，共加载 {0} 首本地歌曲",
            "Scan complete; {0} local songs loaded", count);
    }
}
