// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SLDataAPI.Services;

namespace SLDataAPI.Integrations;

/// <summary>
/// EXILED 运行时互操作桥（纯反射，零编译期依赖）。
/// 本插件已迁移为 LabAPI 原生插件，无法再引用 Exiled.Loader；
/// 但 EXILED 9 本身跑在 LabAPI 之上，若服务器同时安装了 EXILED
/// （Exiled.Loader 程序集已加载），即可在运行时反射读取其插件注册表，
/// 使 SLPlayer / OmegaWarhead 等 EXILED 插件的探测与控制继续可用。
/// 未安装 EXILED 时所有方法安全降级（返回空/失败），不抛异常、不报错。
/// </summary>
public static class ExiledInterop
{
    private static readonly object ResolveGate = new object();
    private static bool _resolvedFound;
    private static int _lastScannedAssemblyCount = -1;

    private static MemberInfo? _pluginsMember;      // Exiled.Loader.Loader.Plugins（属性或字段）
    private static MethodInfo? _reloadMethod;       // Exiled.Loader.Loader.ReloadPlugins()
    private static PropertyInfo? _serializerProp;   // Exiled.Loader.Loader.Serializer
    private static MemberInfo? _pathsPluginsMember; // Exiled.API.Features.Paths.Plugins（属性或字段）
    private static int _lastPathsAssemblyCount = -1;

    /// <summary>清空反射缓存（用于程序集变化或测试隔离）。</summary>
    public static void InvalidateCache()
    {
        lock (ResolveGate)
        {
            _resolvedFound = false;
            _lastScannedAssemblyCount = -1;
            _pluginsMember = null;
            _reloadMethod = null;
            _serializerProp = null;
            _pathsPluginsMember = null;
            _lastPathsAssemblyCount = -1;
        }
    }

    private static void Resolve()
    {
        Assembly[] assemblies;
        try { assemblies = AppDomain.CurrentDomain.GetAssemblies(); }
        catch { return; }

        lock (ResolveGate)
        {
            if (_resolvedFound) return;
            if (_lastScannedAssemblyCount == assemblies.Length) return;
            _lastScannedAssemblyCount = assemblies.Length;

            try
            {
                Assembly? asm = null;
                for (int i = 0; i < assemblies.Length; i++)
                {
                    if (string.Equals(SafeAssemblyName(assemblies[i]), "Exiled.Loader", StringComparison.Ordinal))
                    {
                        asm = assemblies[i];
                        break;
                    }
                }
                if (asm == null) return;

                var loader = asm.GetType("Exiled.Loader.Loader", throwOnError: false);
                if (loader == null) return;

                const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
                MemberInfo? pluginsMember = (MemberInfo?)loader.GetProperty("Plugins", flags)
                                            ?? loader.GetField("Plugins", flags);
                MethodInfo? reloadMethod = loader.GetMethod("ReloadPlugins", flags, binder: null, Type.EmptyTypes, modifiers: null);
                PropertyInfo? serializerProp = loader.GetProperty("Serializer", flags);

                _pluginsMember = pluginsMember;
                _reloadMethod = reloadMethod;
                _serializerProp = serializerProp;
                if (pluginsMember != null)
                    _resolvedFound = true;
            }
            catch
            {
                // 任何解析失败都视为 EXILED 不可用
            }
        }
    }

    private static string? SafeAssemblyName(Assembly asm)
    {
        try { return asm.GetName().Name; }
        catch { return null; }
    }

    /// <summary>当前进程内是否加载了可用的 EXILED Loader。</summary>
    public static bool IsAvailable
    {
        get
        {
            Resolve();
            lock (ResolveGate) return _pluginsMember != null;
        }
    }

    /// <summary>EXILED 已加载的插件实例集合（可能为空；不可用时返回空集合）。</summary>
    public static IReadOnlyList<object> GetPlugins()
    {
        var list = new List<object>();
        Resolve();
        MemberInfo? member;
        lock (ResolveGate) member = _pluginsMember;
        if (member == null) return list;
        try
        {
            object? value = member is PropertyInfo pi
                ? pi.GetValue(null)
                : ((FieldInfo?)member)?.GetValue(null);
            if (value is IEnumerable enumerable)
            {
                foreach (object item in enumerable)
                    if (item != null)
                        list.Add(item);
            }
        }
        catch
        {
            // 读取失败视为无 EXILED 插件
        }
        return list;
    }

    /// <summary>按名称查找 EXILED 插件实例（大小写不敏感；找不到或 EXILED 不可用时返回 null）。</summary>
    public static object? FindPlugin(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try
        {
            return GetPlugins().FirstOrDefault(p =>
                string.Equals(GetString(p, "Name"), name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static object? GetProp(object? instance, string name)
    {
        if (instance == null) return null;
        try
        {
            var prop = instance.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop == null || !prop.CanRead || prop.GetIndexParameters().Length != 0)
                return null;
            return prop.GetValue(instance);
        }
        catch { return null; }
    }

    private static string? GetString(object? instance, string name) => GetProp(instance, name)?.ToString();

    /// <summary>读取 EXILED 插件的公开信息（Name/Author/Version/Prefix/Priority 的字符串形式）。</summary>
    public static (string Name, string Author, string Version, string Prefix, string Priority, string ConfigPath)? GetInfo(object? plugin)
    {
        if (plugin == null) return null;
        string name = GetString(plugin, "Name") ?? "";
        if (name.Length == 0) return null;
        return (
            name,
            GetString(plugin, "Author") ?? "",
            GetString(plugin, "Version") ?? "",
            GetString(plugin, "Prefix") ?? "",
            GetString(plugin, "Priority") ?? "",
            GetString(plugin, "ConfigPath") ?? ""
        );
    }

    /// <summary>读取 EXILED 插件配置里的 is_enabled（不可用/无配置时返回 null）。</summary>
    public static bool? GetIsEnabled(object? plugin)
    {
        if (plugin == null) return null;
        try
        {
            var config = GetProp(plugin, "Config");
            if (config == null) return null;
            var prop = config.GetType().GetProperty("IsEnabled", BindingFlags.Public | BindingFlags.Instance);
            if (prop == null || !prop.CanRead || prop.GetIndexParameters().Length != 0)
                return null;
            var value = prop.GetValue(config);
            return value is bool b ? b : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 修改 EXILED 插件配置中的 is_enabled 并写回其配置文件（沿用 EXILED 自己的序列化器保证格式兼容），
    /// 随后调用方应再调用 <see cref="ReloadPlugins"/> 使其立即生效。
    /// 返回失败原因（成功返回 null）。
    /// </summary>
    public static string? SetPluginEnabled(object? plugin, bool enabled)
    {
        if (plugin == null)
            return Localization.B(4);

        Resolve();
        PropertyInfo? serializerProp;
        lock (ResolveGate) serializerProp = _serializerProp;

        object? serializer;
        try { serializer = serializerProp?.GetValue(null); }
        catch (Exception ex) { return ex.Message; }

        return SetPluginEnabledWithSerializer(plugin, enabled, serializer);
    }

    internal static string? SetPluginEnabledWithSerializer(object? plugin, bool enabled, object? serializer)
    {
        if (plugin == null)
            return Localization.B(4);

        object? config = GetProp(plugin, "Config");
        if (config == null)
            return Localization.B(4);

        var isEnabled = config.GetType().GetProperty("IsEnabled", BindingFlags.Public | BindingFlags.Instance);
        if (isEnabled == null || !isEnabled.CanWrite || isEnabled.PropertyType != typeof(bool) || isEnabled.GetIndexParameters().Length != 0)
            return Localization.B(5);

        string? configPath = GetString(plugin, "ConfigPath");
        if (string.IsNullOrWhiteSpace(configPath))
            return Localization.B(6);

        if (serializer == null)
            return Localization.B(7);

        bool hasPrevious = false;
        bool previousValue = false;
        if (isEnabled.CanRead)
        {
            try
            {
                if (isEnabled.GetValue(config) is bool cur)
                {
                    previousValue = cur;
                    hasPrevious = true;
                }
            }
            catch { }
        }

        try
        {
            isEnabled.SetValue(config, enabled);

            // 兼容 Serialize(object) 与 Serialize<T>(T) 两种签名（要求返回 string 且参数类型兼容）
            var methods = serializer.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "Serialize" && m.ReturnType == typeof(string)).ToList();
            object? serialized = null;
            var plain = methods.FirstOrDefault(m =>
                !m.IsGenericMethodDefinition &&
                m.GetParameters().Length == 1 &&
                m.GetParameters()[0].ParameterType.IsAssignableFrom(config.GetType()));
            if (plain != null)
            {
                serialized = plain.Invoke(serializer, new[] { config });
            }
            else
            {
                var generic = methods.FirstOrDefault(m =>
                    m.IsGenericMethodDefinition &&
                    m.GetGenericArguments().Length == 1 &&
                    m.GetParameters().Length == 1);
                if (generic != null)
                    serialized = generic.MakeGenericMethod(config.GetType()).Invoke(serializer, new[] { config });
            }
            if (serialized is not string yaml)
            {
                if (hasPrevious)
                    try { isEnabled.SetValue(config, previousValue); } catch { }
                return Localization.B(8);
            }

            if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(configPath))
            {
                if (hasPrevious)
                    try { isEnabled.SetValue(config, previousValue); } catch { }
                return Localization.SymlinkForbidden;
            }

            string? cfgDir = Path.GetDirectoryName(configPath);
            string tmpPath = Path.Combine(
                string.IsNullOrEmpty(cfgDir) ? "." : cfgDir!,
                "." + Path.GetFileName(configPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(yaml);
                using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                if (PathPermissionHardener.IsSymbolicLinkOrReparsePoint(configPath))
                    throw new IOException(Localization.SymlinkForbidden);
                if (File.Exists(configPath))
                    File.Replace(tmpPath, configPath, null);
                else
                    File.Move(tmpPath, configPath);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
            return null;
        }
        catch (Exception ex)
        {
            if (hasPrevious)
                try { isEnabled.SetValue(config, previousValue); } catch { }
            return ex is TargetInvocationException tie && tie.InnerException != null
                ? tie.InnerException.Message
                : ex.Message;
        }
    }

    /// <summary>调用 EXILED 的 ReloadPlugins()（不可用或失败返回 false）。</summary>
    public static bool ReloadPlugins()
    {
        Resolve();
        MethodInfo? reload;
        lock (ResolveGate) reload = _reloadMethod;
        if (reload == null) return false;
        try { reload.Invoke(null, null); return true; }
        catch { return false; }
    }

    /// <summary>
    /// 通过反射读取 EXILED 插件目录（<c>Exiled.API.Features.Paths</c> 的静态属性/字段 <c>Plugins</c>）。
    /// 服务器未加载 EXILED 时返回 <c>null</c>，绝不抛异常。
    /// </summary>
    public static string? GetPluginsDirectory()
    {
        try
        {
            MemberInfo? member;
            lock (ResolveGate) member = _pathsPluginsMember;
            if (member == null)
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                lock (ResolveGate)
                {
                    if (_pathsPluginsMember == null && _lastPathsAssemblyCount != assemblies.Length)
                    {
                        _lastPathsAssemblyCount = assemblies.Length;
                        Assembly? asm = null;
                        for (int i = 0; i < assemblies.Length; i++)
                        {
                            if (string.Equals(SafeAssemblyName(assemblies[i]), "Exiled.API", StringComparison.Ordinal))
                            {
                                asm = assemblies[i];
                                break;
                            }
                        }
                        var pathsType = asm?.GetType("Exiled.API.Features.Paths", throwOnError: false);
                        if (pathsType != null)
                        {
                            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
                            _pathsPluginsMember = (MemberInfo?)pathsType.GetProperty("Plugins", flags)
                                                  ?? pathsType.GetField("Plugins", flags);
                        }
                    }
                    member = _pathsPluginsMember;
                }
            }
            if (member == null)
                return null;

            object? val = member is PropertyInfo pi
                ? pi.GetValue(null)
                : ((FieldInfo)member).GetValue(null);
            if (val is string dir && !string.IsNullOrWhiteSpace(dir))
                return dir.Trim();
            return null;
        }
        catch
        {
            return null;
        }
    }
}
