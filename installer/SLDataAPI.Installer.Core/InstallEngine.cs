// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

namespace SLDataAPI.Installer;

public sealed class InstallRequest
{
    public required LabApiLayout Layout { get; init; }
    public required IReadOnlyList<ComponentInfo> Components { get; init; }
    public bool Prefer15 { get; init; } = true;
    public bool ForceOverwrite { get; init; }
    public bool OverwriteConfig { get; init; }
}

public sealed class InstallResult
{
    public required LabApiLayout Layout { get; init; }
    public required IReadOnlyList<string> InstalledFiles { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public required ConfigBootstrapResult Config { get; init; }
    public required IReadOnlyList<string> Checklist { get; init; }
}

public static class InstallEngine
{
    public static async Task<InstallResult> InstallAsync(
        IPayloadSource source,
        InstallRequest request,
        CancellationToken cancellationToken = default)
    {
        LabApiLayout layout = request.Layout;
        EnsureLayoutSafe(layout);

        var installed = new List<string>();
        var warnings = new List<string>();

        Directory.CreateDirectory(layout.PluginsDir);
        PathGuard.EnsureNoReparsePoints(layout.LabApiRoot, layout.PluginsDir);

        bool needModules = request.Components.Any(c => c.Destination == InstallDestination.ModulesDir);
        if (needModules)
        {
            Directory.CreateDirectory(layout.ModulesDir);
            PathGuard.EnsureNoReparsePoints(layout.LabApiRoot, layout.ModulesDir);
        }

        foreach (ComponentInfo component in request.Components)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VerifiedPayload payload = await source.GetAsync(component, request.Prefer15, cancellationToken).ConfigureAwait(false);
            string destDir = component.Destination == InstallDestination.ModulesDir ? layout.ModulesDir : layout.PluginsDir;
            string destPath = Path.Combine(destDir, component.FileName);
            PathGuard.EnsureSafeFileName(component.FileName);
            PathGuard.EnsureUnderRoot(layout.LabApiRoot, PathGuard.GetFullPath(destPath), component.FileName);
            WritePluginFile(layout, destPath, payload.Bytes, request.ForceOverwrite);
            installed.Add(destPath);
        }

        CheckDependencies(layout, warnings);

        ConfigBootstrapResult config = ConfigBootstrap.Prepare(layout, request.OverwriteConfig);
        IReadOnlyList<string> checklist = BuildChecklist(layout, request.Components, config, warnings);

        return new InstallResult
        {
            Layout = layout,
            InstalledFiles = installed,
            Warnings = warnings,
            Config = config,
            Checklist = checklist,
        };
    }

    public static IReadOnlyList<string> BuildChecklist(
        LabApiLayout layout,
        IReadOnlyList<ComponentInfo> components,
        ConfigBootstrapResult config,
        IReadOnlyList<string> warnings)
    {
        var lines = new List<string>
        {
            "安装已完成。请重启 SCP:SL 专用服务器后再检查：",
            "1. 启动日志中出现 SLDataAPI，且没有插件加载失败。",
            $"2. 配置目录：{layout.PluginConfigDir}",
            $"3. 插件目录：{layout.PluginsDir}",
        };

        if (config.WroteTokenFile)
            lines.Add($"4. 数据口令已写入配置，并另存到本机文件（安装器不会在屏幕上显示口令）：{config.TokenFilePath} 。阅读后请删除该文件。");
        else if (config.ConfigAlreadyExisted)
            lines.Add("4. 已保留现有 config.yml。若 verify_token 仍是出厂默认值，数据口会保持关闭，请改成强随机值后重启。");
        else
            lines.Add("4. 请确认 config.yml 中的 verify_token 已是强随机值。");

        lines.Add("5. 防火墙放行 http_port（默认 8081）。");
        lines.Add("6. 若要远程控制：在服务器本地控制台执行 sldataapi apikey create <id> admin，并把 control_enabled 设为 true 后重启。");
        lines.Add("7. 危险区、录音、举报默认保持关闭，确认需要后再打开。");

        if (components.Any(c => c.Id == "echo"))
            lines.Add("8. 已安装 EchoExpress。请在其配置中设置 access_token，默认不允许匿名访问。语音端口默认 8082。");
        if (components.Any(c => c.Id == "hitinf"))
            lines.Add("9. 已安装 HitINF。确认 LabAPI 依赖目录中有 0Harmony.dll。");

        foreach (string warning in warnings)
            lines.Add("注意：" + warning);

        return lines;
    }

    private static void EnsureLayoutSafe(LabApiLayout layout)
    {
        PathGuard.EnsureNoReparsePoints(layout.LabApiRoot, layout.LabApiRoot);
        PathGuard.EnsureUnderRoot(layout.LabApiRoot, layout.PluginsDir, "插件目录");
        PathGuard.EnsureUnderRoot(layout.LabApiRoot, layout.ModulesDir, "模块目录");
        PathGuard.EnsureUnderRoot(layout.LabApiRoot, layout.PluginConfigDir, "配置目录");
    }

    private static void WritePluginFile(LabApiLayout layout, string destPath, byte[] bytes, bool forceOverwrite)
    {
        PathGuard.EnsureNoReparsePoints(layout.LabApiRoot, destPath);
        if (File.Exists(destPath))
        {
            if (PathGuard.IsReparsePoint(destPath))
                throw new InstallerException("目标插件文件是符号链接，已拒绝覆盖。");
            if (!forceOverwrite)
                throw new InstallerException($"目标已存在：{Path.GetFileName(destPath)}。如需覆盖请加 --force。");

            string bak = destPath + ".bak";
            PathGuard.EnsureNoReparsePoints(layout.LabApiRoot, bak);
            File.Copy(destPath, bak, overwrite: true);
        }

        ConfigBootstrap.WriteRestrictedFile(layout.LabApiRoot, destPath, bytes);
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(destPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        catch
        {
            // DLL 权限收紧失败不阻断
        }

        string actual = Checksum.Sha256File(destPath);
        string expected = Checksum.Sha256Hex(bytes);
        if (!Checksum.EqualsHex(actual, expected))
            throw new InstallerException("写入后的文件校验失败。");
    }

    private static void CheckDependencies(LabApiLayout layout, List<string> warnings)
    {
        string harmony = Path.Combine(layout.DependenciesDir, "0Harmony.dll");
        string newtonsoft = Path.Combine(layout.DependenciesDir, "Newtonsoft.Json.dll");
        if (!File.Exists(harmony))
            warnings.Add($"未找到依赖 0Harmony.dll，预期位置：{harmony}。缺少时插件可能无法加载。");
        if (!File.Exists(newtonsoft))
            warnings.Add($"未找到依赖 Newtonsoft.Json.dll，预期位置：{newtonsoft}。缺少时插件可能无法加载。");
    }
}
