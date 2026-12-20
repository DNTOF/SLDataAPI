// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

namespace SLDataAPI.Installer;

public enum ComponentKind
{
    Core = 0,
    Module = 1,
    Companion = 2,
}

public enum InstallDestination
{
    PluginDir = 0,
    ModulesDir = 1,
}

public sealed class ComponentInfo
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required ComponentKind Kind { get; init; }
    public required string FileName { get; init; }
    public required string AssetPrefix { get; init; }
    public required string GitHubRepo { get; init; }
    public required InstallDestination Destination { get; init; }
    public bool Required { get; init; }
}

/// <summary>
/// 与当前仓库及独立插件约定一致的安装组件清单。
/// 核心与伴随插件写入 plugins/&lt;scope&gt;/；仓内模块写入 plugins/&lt;scope&gt;/modules/。
/// </summary>
public static class ComponentCatalog
{
    public const string CoreRepo = "DNTOF/SLDataAPI";
    public const string CoreFileName = "SLDataAPI.dll";

    public static readonly IReadOnlyList<ComponentInfo> All = new[]
    {
        new ComponentInfo
        {
            Id = "core",
            DisplayName = "SLDataAPI 核心",
            Kind = ComponentKind.Core,
            FileName = CoreFileName,
            AssetPrefix = "SLDataAPI",
            GitHubRepo = CoreRepo,
            Destination = InstallDestination.PluginDir,
            Required = true,
        },
        Module("danger", "DangerZone 危险区", "SLDataAPI.Module.DangerZone"),
        Module("replay", "Replay 回合回放", "SLDataAPI.Module.Replay"),
        Module("map", "Map 地图", "SLDataAPI.Module.Map"),
        Module("displaykit", "DisplayKit 屏幕 UI", "SLDataAPI.Module.DisplayKit"),
        Module("reports", "Reports 举报", "SLDataAPI.Module.Reports"),
        Module("slplayer", "SlPlayer", "SLDataAPI.Module.SlPlayer"),
        Module("webdav", "WebDav 上传", "SLDataAPI.Module.WebDav"),
        Companion("echo", "EchoExpress 语音/录音", "EchoExpress.dll", "EchoExpress", "DNTOF/EchoExpress"),
        Companion("hitinf", "HitINF 命中统计", "HitINF.dll", "HitINF", "DNTOF/HitINF"),
    };

    public static ComponentInfo Core => All[0];

    public static ComponentInfo? Find(string id) =>
        All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<ComponentInfo> ResolveSelection(IEnumerable<string>? ids, bool includeCore = true)
    {
        var selected = new List<ComponentInfo>();
        if (includeCore)
            selected.Add(Core);

        if (ids == null)
            return selected;

        foreach (string raw in ids)
        {
            string id = (raw ?? "").Trim();
            if (id.Length == 0)
                continue;
            if (string.Equals(id, "core", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, "all", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(id, "all", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var c in All)
                    {
                        if (!selected.Any(s => s.Id == c.Id))
                            selected.Add(c);
                    }
                }
                continue;
            }

            var found = Find(id) ?? throw new InstallerException($"未知组件：{id}");
            if (!selected.Any(s => s.Id == found.Id))
                selected.Add(found);
        }

        return selected;
    }

    public static bool IsSafeAssetFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255)
            return false;
        if (name.Contains('/') || name.Contains('\\') || name.Contains(':') || name.Contains(".."))
            return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        foreach (char c in name)
        {
            if (char.IsControl(c))
                return false;
        }
        return string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);
    }

    public static bool LooksLikePeDll(ReadOnlySpan<byte> data) =>
        data.Length >= 64 && data[0] == (byte)'M' && data[1] == (byte)'Z';

    private static ComponentInfo Module(string id, string display, string assembly) => new()
    {
        Id = id,
        DisplayName = display,
        Kind = ComponentKind.Module,
        FileName = assembly + ".dll",
        AssetPrefix = assembly,
        GitHubRepo = CoreRepo,
        Destination = InstallDestination.ModulesDir,
    };

    private static ComponentInfo Companion(string id, string display, string file, string prefix, string repo) => new()
    {
        Id = id,
        DisplayName = display,
        Kind = ComponentKind.Companion,
        FileName = file,
        AssetPrefix = prefix,
        GitHubRepo = repo,
        Destination = InstallDestination.PluginDir,
    };
}
