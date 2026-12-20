// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

namespace SLDataAPI.Installer;

public sealed class LabApiLayout
{
    public required string LabApiRoot { get; init; }
    public required string Scope { get; init; }
    public required string PluginsDir { get; init; }
    public required string ModulesDir { get; init; }
    public required string ConfigsDir { get; init; }
    public required string PluginConfigDir { get; init; }
    public required string DependenciesDir { get; init; }
    public required bool LooksLikeLabApi { get; init; }
    public string? DetectNote { get; init; }
}

public static class LabApiLocator
{
    public static IReadOnlyList<string> PlatformDefaultRoots()
    {
        var roots = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                string full = Path.GetFullPath(path);
                if (!roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    roots.Add(full);
            }
            catch
            {
                // 忽略无法规范化的候选
            }
        }

        if (OperatingSystem.IsWindows())
        {
            string? appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
                Add(Path.Combine(appData, "SCP Secret Laboratory", "LabAPI"));
        }
        else
        {
            string? home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
                home = Environment.GetEnvironmentVariable("HOME");
            if (!string.IsNullOrWhiteSpace(home))
            {
                Add(Path.Combine(home, ".config", "SCP Secret Laboratory", "LabAPI"));
                Add(Path.Combine(home, ".local", "share", "SCP Secret Laboratory", "LabAPI"));
            }
        }

        return roots;
    }

    public static LabApiLayout Resolve(string? labApiOrChild, string? scopeOverride)
    {
        string? root = null;
        string? inferredScope = null;

        if (!string.IsNullOrWhiteSpace(labApiOrChild))
        {
            (root, inferredScope) = LocateLabApi(labApiOrChild!);
            if (root == null)
                throw new InstallerException("指定目录不是可识别的 LabAPI 结构。");
        }
        else
        {
            foreach (string candidate in PlatformDefaultRoots())
            {
                if (Directory.Exists(candidate) && LooksLikeLabApi(candidate))
                {
                    root = PathGuard.GetFullPath(candidate);
                    break;
                }
            }
        }

        if (root == null)
            throw new InstallerException("未找到 LabAPI 目录。请用 --labapi 指定 LabAPI 根目录。");

        if (PathGuard.IsReparsePoint(root))
            throw new InstallerException("LabAPI 根目录是符号链接或重解析点。");

        string scope = !string.IsNullOrWhiteSpace(scopeOverride)
            ? PathGuard.NormalizeScope(scopeOverride!)
            : PathGuard.NormalizeScope(inferredScope ?? ChooseScope(root));

        string pluginsDir = PathGuard.CombineUnder(root, "plugins", scope);
        string modulesDir = PathGuard.CombineUnder(root, "plugins", scope, "modules");
        string configsDir = PathGuard.CombineUnder(root, "configs", scope);
        string pluginConfigDir = PathGuard.CombineUnder(root, "configs", scope, "SLDataAPI");
        string depsDir = PathGuard.CombineUnder(root, "dependencies", "global");

        return new LabApiLayout
        {
            LabApiRoot = root,
            Scope = scope,
            PluginsDir = pluginsDir,
            ModulesDir = modulesDir,
            ConfigsDir = configsDir,
            PluginConfigDir = pluginConfigDir,
            DependenciesDir = depsDir,
            LooksLikeLabApi = LooksLikeLabApi(root),
            DetectNote = $"LabAPI={root}; scope={scope}",
        };
    }

    public static bool LooksLikeLabApi(string dir)
    {
        if (!Directory.Exists(dir))
            return false;
        string name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.Equals(name, "LabAPI", StringComparison.OrdinalIgnoreCase))
            return true;
        return Directory.Exists(Path.Combine(dir, "plugins")) || Directory.Exists(Path.Combine(dir, "configs"));
    }

    public static string ChooseScope(string labApiRoot)
    {
        string plugins = Path.Combine(labApiRoot, "plugins");
        foreach (string scope in ListPortScopes(plugins))
        {
            if (ScopeHasCore(Path.Combine(plugins, scope)))
                return scope;
        }

        string configs = Path.Combine(labApiRoot, "configs");
        foreach (string scope in ListPortScopes(configs))
        {
            if (Directory.Exists(Path.Combine(configs, scope, "SLDataAPI")))
                return scope;
        }

        return "global";
    }

    private static (string? Root, string? Scope) LocateLabApi(string input)
    {
        string start = PathGuard.GetFullPath(input);
        if (File.Exists(start))
            start = Path.GetDirectoryName(start) ?? start;
        if (!Directory.Exists(start))
            return (null, null);

        var chain = new List<string>();
        string? cur = start;
        while (!string.IsNullOrEmpty(cur))
        {
            chain.Add(cur);
            string? parent = Path.GetDirectoryName(cur);
            if (parent == null || string.Equals(parent, cur, PathGuard.PathComparison))
                break;
            cur = parent;
        }

        for (int idx = 0; idx < chain.Count; idx++)
        {
            string dir = chain[idx];
            if (LooksLikeLabApi(dir))
            {
                string? scope = null;
                if (idx >= 2)
                {
                    string container = Path.GetFileName(chain[idx - 1]);
                    if (container.Equals("configs", StringComparison.OrdinalIgnoreCase) ||
                        container.Equals("plugins", StringComparison.OrdinalIgnoreCase))
                    {
                        string maybe = Path.GetFileName(chain[idx - 2]);
                        if (PathGuard.IsSafeScopeName(maybe))
                            scope = maybe;
                    }
                }
                return (PathGuard.GetFullPath(dir), scope);
            }

            if (idx == 0)
            {
                string nested = Path.Combine(dir, "LabAPI");
                if (Directory.Exists(nested) && LooksLikeLabApi(nested))
                    return (PathGuard.GetFullPath(nested), null);
                string scp = Path.Combine(dir, "SCP Secret Laboratory", "LabAPI");
                if (Directory.Exists(scp) && LooksLikeLabApi(scp))
                    return (PathGuard.GetFullPath(scp), null);
            }
        }

        return (null, null);
    }

    private static List<string> ListPortScopes(string baseDir)
    {
        var names = new List<string>();
        if (!Directory.Exists(baseDir) || PathGuard.IsReparsePoint(baseDir))
            return names;
        try
        {
            foreach (string dir in Directory.GetDirectories(baseDir))
            {
                if (PathGuard.IsReparsePoint(dir))
                    continue;
                string name = Path.GetFileName(dir);
                if (PathGuard.IsSafeScopeName(name) && !name.Equals("global", StringComparison.OrdinalIgnoreCase))
                    names.Add(name);
            }
        }
        catch
        {
            return names;
        }

        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private static bool ScopeHasCore(string pluginsScopeDir)
    {
        foreach (string dir in new[] { pluginsScopeDir, Path.Combine(pluginsScopeDir, "modules") })
        {
            if (!Directory.Exists(dir) || PathGuard.IsReparsePoint(dir))
                continue;
            try
            {
                foreach (string file in Directory.GetFiles(dir, "SLDataAPI*.dll"))
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith("SLDataAPI.Module.", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (name.Equals("SLDataAPI.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("SLDataAPI-", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("SLDataAPI_", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch
            {
                // 忽略不可读目录
            }
        }
        return false;
    }
}
