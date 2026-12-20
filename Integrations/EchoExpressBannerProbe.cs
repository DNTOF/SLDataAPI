// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Reflection;
using SLDataAPI.Services;

namespace SLDataAPI.Integrations;

/// <summary>
/// 启动横幅用的 EchoExpress 实况探测（零编译期依赖）。
/// 探测顺序：已注册桥接 status → 公开 API 快照 → 插件 Config（覆盖 SLDataAPI 先于 EchoExpress Enable 的加载顺序）。
/// 任一环节失败都视为未加载，绝不回退到 SLDataAPI 残留的 voice_* / voice_record_* 键。
/// </summary>
public static class EchoExpressBannerProbe
{
    public const string PluginId = "echoexpress";
    public const string PluginName = "EchoExpress";

    /// <summary>仅供单元测试：注入探测结果。</summary>
    internal static Func<EchoExpressLiveState?>? OverrideForTests { get; set; }

    public static EchoExpressLiveState Capture()
    {
        try
        {
            EchoExpressLiveState? injected = OverrideForTests?.Invoke();
            if (injected != null)
                return injected;

            if (TryFromRegistry(out EchoExpressLiveState fromRegistry))
                return fromRegistry;
            if (TryFromPublicApi(out EchoExpressLiveState fromApi))
                return fromApi;
            if (TryFromPluginConfig(out EchoExpressLiveState fromConfig))
                return fromConfig;
        }
        catch
        {
            // 横幅探测失败按未加载处理
        }

        return EchoExpressBannerState.Unloaded();
    }

    internal static void ResetForTests() => OverrideForTests = null;

    private static bool TryFromRegistry(out EchoExpressLiveState state)
    {
        state = EchoExpressBannerState.Unloaded();
        if (!PluginEndpointRegistry.TryInvokeStatusJson(PluginId, out string json))
            return false;
        return EchoExpressBannerState.TryParseStatusJson(json, out state);
    }

    private static bool TryFromPublicApi(out EchoExpressLiveState state)
    {
        state = EchoExpressBannerState.Unloaded();
        Type? apiType = FindType("EchoExpress.Api.EchoExpressApi");
        if (apiType == null)
            return false;

        object? available = ReadStatic(apiType, "IsAvailable");
        if (available is not true)
            return false;

        object? snapshot = InvokeStatic(apiType, "GetStatusSnapshot");
        if (snapshot == null)
            return false;

        bool voiceRunning = ReadBool(snapshot, "IsVoiceRunning");
        int boundPort = ReadInt(snapshot, "BoundPort", 0);
        bool recordEnabled = ReadBool(snapshot, "IsRecordingEnabled");
        int maxRounds = EchoExpressBannerState.DefaultRecordMaxRounds;
        int configPort = boundPort;

        if (TryReadPluginConfig(out object? cfg) && cfg != null)
        {
            maxRounds = ReadInt(cfg, "VoiceRecordMaxRounds", maxRounds);
            if (configPort <= 0)
                configPort = ReadInt(cfg, "VoicePort", EchoExpressBannerState.DefaultVoicePort);
        }

        state = EchoExpressBannerState.FromRuntime(
            voiceRunning,
            configPort > 0 ? configPort : EchoExpressBannerState.DefaultVoicePort,
            recordEnabled,
            maxRounds);
        return true;
    }

    private static bool TryFromPluginConfig(out EchoExpressLiveState state)
    {
        state = EchoExpressBannerState.Unloaded();
        if (!TryReadPluginConfig(out object? cfg) || cfg == null)
            return false;

        state = EchoExpressBannerState.FromRuntime(
            ReadBool(cfg, "VoiceEnabled"),
            ReadInt(cfg, "VoicePort", EchoExpressBannerState.DefaultVoicePort),
            ReadBool(cfg, "VoiceRecordEnabled"),
            ReadInt(cfg, "VoiceRecordMaxRounds", EchoExpressBannerState.DefaultRecordMaxRounds));
        return true;
    }

    private static bool TryReadPluginConfig(out object? config)
    {
        config = null;
        object? plugin = FindEchoExpressPlugin();
        if (plugin == null)
            return false;

        config = ReadInstance(plugin, "Config");
        return config != null;
    }

    private static object? FindEchoExpressPlugin()
    {
        Type? pluginType = FindType("EchoExpress.Plugin");
        object? instance = pluginType == null ? null : ReadStatic(pluginType, "Instance");
        if (instance != null)
            return instance;

        return FindLabApiPlugin(PluginName);
    }

    private static object? FindLabApiPlugin(string name)
    {
        Type? loader = FindType("LabApi.Loader.PluginLoader");
        if (loader == null)
            return null;

        object? plugins = ReadStatic(loader, "Plugins");
        if (plugins is not IDictionary dict)
            return null;

        foreach (DictionaryEntry entry in dict)
        {
            object? key = entry.Key;
            if (key == null)
                continue;
            string? pluginName = ReadInstance(key, "Name") as string;
            if (string.Equals(pluginName, name, StringComparison.OrdinalIgnoreCase))
                return key;
        }

        return null;
    }

    private static Type? FindType(string fullName)
    {
        Assembly[] assemblies;
        try { assemblies = AppDomain.CurrentDomain.GetAssemblies(); }
        catch { return null; }

        for (int i = 0; i < assemblies.Length; i++)
        {
            try
            {
                Type? found = assemblies[i].GetType(fullName, throwOnError: false);
                if (found != null)
                    return found;
            }
            catch
            {
                // 单个程序集反射失败不影响其余探测
            }
        }

        return null;
    }

    private static object? ReadStatic(Type type, string name)
    {
        try
        {
            PropertyInfo? prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (prop != null)
                return prop.GetValue(null, null);
            FieldInfo? field = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
            return field?.GetValue(null);
        }
        catch
        {
            return null;
        }
    }

    private static object? InvokeStatic(Type type, string name)
    {
        try
        {
            MethodInfo? method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, binder: null, types: Type.EmptyTypes, modifiers: null);
            return method?.Invoke(null, null);
        }
        catch
        {
            return null;
        }
    }

    private static object? ReadInstance(object target, string name)
    {
        try
        {
            Type type = target.GetType();
            PropertyInfo? prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop != null)
                return prop.GetValue(target, null);
            FieldInfo? field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            return field?.GetValue(target);
        }
        catch
        {
            return null;
        }
    }

    private static bool ReadBool(object target, string name) => ReadInstance(target, name) is true;

    private static int ReadInt(object target, string name, int fallback)
    {
        object? value = ReadInstance(target, name);
        if (value == null)
            return fallback;
        try { return Convert.ToInt32(value); }
        catch { return fallback; }
    }
}
