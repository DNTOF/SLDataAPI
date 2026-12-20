// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LabApi.Loader;
using SLDataAPI.Data;
using SLDataAPI.Services;

namespace SLDataAPI.Integrations;

/// <summary>
/// 反射探测 DNT_OF 系列插件（SLPlayer / OmegaWarhead）是否已加载，
/// 并在已加载时提取其运行时状态。
///
/// 设计原则：
/// - 不对 SLPlayer.dll / OmegaWarhead.dll 建立编译期引用（它们是可选依赖）。
///   全部通过反射按插件名 + 属性名查找，任意一方缺失/未加载都只是探测不到，
///   不会导致 SLDataAPI 编译失败或运行时崩溃。
/// - SLPlayer / OmegaWarhead 目前是 EXILED 插件：通过 ExiledInterop 反射桥
///   在 EXILED 与之共存的部署下找到实例；若它们将来迁移为 LabAPI 原生插件，
///   这里的 LabAPI 注册表查找同样能命中（探测逻辑只依赖属性名，与框架无关）。
/// - 必须在主线程调用（在 DataCollector.UpdateData 的 MEC 协程里调用），
///   因为要读取 Player.Position / Player.Nickname 等触及游戏对象的属性。
///   不要在 HttpServer 的请求处理线程里调用这个类。
/// - 每一步反射都做 null 判空 + 外层 try-catch，对方以后重构了属性名，
///   这里只会静默探测失败，不会报错崩服。
/// </summary>
public static class DntofDetector
{
    public const string SlPlayerRegistryId = "dntof.sl_player";
    public const string OmegaRegistryId = "dntof.omega_warhead";

    public static DntofInfo Collect()
    {
        var info = new DntofInfo();

        try { info.sl_player = CollectSlPlayer(); }
        catch (Exception ex) { Log.Debug($"[SLDataAPI] SLPlayer 探测异常（忽略）: {ex.Message}"); }

        try { info.omega_warhead = CollectOmegaWarhead(); }
        catch (Exception ex) { Log.Debug($"[SLDataAPI] OmegaWarhead 探测异常（忽略）: {ex.Message}"); }

        // Migrate into PluginEndpointRegistry wrappers while keeping legacy dntof_plugins fields.
        SyncRegistryWrappers(info);

        return info;
    }

    private static void SyncRegistryWrappers(DntofInfo info)
    {
        try
        {
            if (info.sl_player != null && info.sl_player.present)
            {
                var snap = info.sl_player;
                PluginEndpointRegistry.UpsertInternal(
                    SlPlayerRegistryId,
                    "SLPlayer",
                    "",
                    new[] { "dntof.sl_player", "media.now_playing" },
                    () => Newtonsoft.Json.JsonConvert.SerializeObject(snap));
            }
            else
            {
                PluginEndpointRegistry.RemoveInternal(SlPlayerRegistryId);
            }

            if (info.omega_warhead != null && info.omega_warhead.present)
            {
                var snap = info.omega_warhead;
                PluginEndpointRegistry.UpsertInternal(
                    OmegaRegistryId,
                    "OmegaWarhead",
                    "",
                    new[] { "dntof.omega_warhead", "warhead.omega" },
                    () => Newtonsoft.Json.JsonConvert.SerializeObject(snap));
            }
            else
            {
                PluginEndpointRegistry.RemoveInternal(OmegaRegistryId);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] Registry wrapper sync failed: {ex.Message}");
        }
    }

    /// <summary>按名称查找目标插件：先 EXILED（反射桥），再 LabAPI 注册表。</summary>
    private static object? FindPlugin(string name) =>
        ExiledInterop.FindPlugin(name)
        ?? PluginLoader.Plugins.Keys.FirstOrDefault(p => p.Name == name) as object;

    // ===================== SLPlayer =====================

    private static SlPlayerInfo? CollectSlPlayer()
    {
        object? plugin = FindPlugin("SLPlayer");
        if (plugin == null) return null;

        var result = new SlPlayerInfo { present = true };

        object? controller = SafeGetProp(plugin, "Controller");
        if (controller == null) return result;

        object? sourceModeObj = SafeGetProp(controller, "SourceMode");
        string sourceMode = sourceModeObj?.ToString() ?? "";
        if (sourceMode == "Remote")
        {
            result.source_mode = "remote";
            result.remote_url = SanitizeRemoteSourceUrl(SafeGetProp(controller, "RemoteSourceUrl") as string);
        }
        else
        {
            result.source_mode = "local";
        }

        object? currentPlayer = SafeGetProp(controller, "CurrentPlayer");
        int currentIndex = SafeGetProp(controller, "CurrentIndex") is int idx ? idx : -1;
        IList? playlist = SafeGetProp(controller, "Playlist") as IList;

        if (currentPlayer != null && currentIndex >= 0 && playlist != null && currentIndex < playlist.Count)
        {
            object? song = playlist[currentIndex];
            result.now_playing = SafeGetProp(song, "DisplayName") as string;
        }

        return result;
    }

    // ===================== OmegaWarhead =====================

    private static OmegaWarheadInfo? CollectOmegaWarhead()
    {
        object? plugin = FindPlugin("OmegaWarhead");
        if (plugin == null) return null;

        var result = new OmegaWarheadInfo { present = true };

        // ---- 硬币（放射性元素）拾取者 ----
        object? elementHolders = SafeGetProp(plugin, "ElementHolders");
        if (elementHolders is IEnumerable holderEnum)
        {
            foreach (object? kv in holderEnum)
            {
                if (kv == null) continue;
                try
                {
                    object? keyPlayer = SafeGetProp(kv, "Key");
                    object? valCount = SafeGetProp(kv, "Value");
                    if (keyPlayer == null) continue;

                    string? nickname = SafeGetProp(keyPlayer, "Nickname") as string;
                    object? positionObj = SafeGetProp(keyPlayer, "Position");

                    result.coin_holders.Add(new CoinHolderInfo
                    {
                        nickname = nickname ?? Localization.B(3),
                        count = valCount is int c ? c : 0,
                        position = FormatPosition(positionObj) ?? ""
                    });
                }
                catch { /* 单条目反射失败不中断其余拾取者与倒计时探测 */ }
            }
        }

        // ---- 控制器持有人 + 倒计时 ----
        object? sessionManager = SafeGetProp(plugin, "SessionManager");
        object? activeSession = SafeGetProp(sessionManager, "ActiveSession");

        if (activeSession != null)
        {
            object? operatorPlayer = SafeGetProp(activeSession, "Operator");
            object? stateObj = SafeGetProp(activeSession, "State");
            object? remainingObj = SafeGetProp(activeSession, "RemainingTime");

            result.controller_holder = SafeGetProp(operatorPlayer, "Nickname") as string;
            result.phase = TranslatePhase(stateObj?.ToString());
            result.countdown = ParseCountdownSeconds(remainingObj);
        }
        else if (result.coin_holders.Count > 0)
        {
            result.phase = "collecting";
        }
        else
        {
            result.phase = "none";
        }

        return result;
    }

    /// <summary>剥离远程媒体 URL 中的凭据（userinfo）与查询参数/片段，防止密钥或签名令牌泄露给数据口客户端。</summary>
    internal static string? SanitizeRemoteSourceUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return rawUrl;

        string trimmed = rawUrl!.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
            return null;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return null;

        string port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        return uri.Scheme + "://" + uri.Host + port + uri.AbsolutePath;
    }

    private static object? SafeGetProp(object? target, string propertyName)
    {
        if (target == null) return null;
        try
        {
            var prop = target.GetType().GetProperty(propertyName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (prop == null || !prop.CanRead || prop.GetIndexParameters().Length != 0)
                return null;
            return prop.GetValue(target);
        }
        catch
        {
            return null;
        }
    }

    private static int? ParseCountdownSeconds(object? remainingObj) => remainingObj switch
    {
        float f when !float.IsNaN(f) && !float.IsInfinity(f) => (int)f,
        double d when !double.IsNaN(d) && !double.IsInfinity(d) => (int)d,
        int i => i,
        _ => null,
    };

    private static string? FormatPosition(object? positionObj)
    {
        if (positionObj == null) return null;
        try
        {
            Type t = positionObj.GetType();
            float x = Convert.ToSingle(t.GetField("x")?.GetValue(positionObj) ?? 0f);
            float y = Convert.ToSingle(t.GetField("y")?.GetValue(positionObj) ?? 0f);
            float z = Convert.ToSingle(t.GetField("z")?.GetValue(positionObj) ?? 0f);
            return $"({x:F1}, {y:F1}, {z:F1})";
        }
        catch
        {
            return null;
        }
    }

    private static string TranslatePhase(string? state) => state switch
    {
        "Idle" => "idle_holding",
        "Confirming" => "confirming",
        "Locked" => "locked",
        "Counting" => "counting",
        "Detonation" => "detonation",
        _ => "none"
    };
}
