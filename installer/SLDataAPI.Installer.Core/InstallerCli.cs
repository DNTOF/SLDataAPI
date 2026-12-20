// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Reflection;

namespace SLDataAPI.Installer;

public static class InstallerCli
{
    public static async Task<int> RunAsync(InstallerEdition edition, string[] args)
    {
        try
        {
            var options = CliOptions.Parse(args);
            if (options.Help)
            {
                PrintHelp(edition);
                return 0;
            }

            if (edition == InstallerEdition.Offline && options.Tag != null)
                throw new InstallerException("离线安装器不接受 --tag。");
            if (edition == InstallerEdition.Online && options.PayloadDir != null)
                throw new InstallerException("在线安装器不使用本地 payload 目录。");

            LabApiLayout layout;
            IReadOnlyList<ComponentInfo> components;
            bool prefer15 = options.Prefer15;
            bool force = options.Force;
            bool overwriteConfig = options.OverwriteConfig;

            if (options.Yes)
            {
                layout = LabApiLocator.Resolve(options.LabApi, options.Scope);
                components = ComponentCatalog.ResolveSelection(options.Components);
            }
            else
            {
                (layout, components, prefer15, force) = RunWizard(edition, options);
            }

            Console.WriteLine(edition == InstallerEdition.Offline
                ? "SLDataAPI 离线安装器"
                : "SLDataAPI 在线安装器");
            Console.WriteLine($"LabAPI: {layout.LabApiRoot}");
            Console.WriteLine($"作用域: {layout.Scope}");
            Console.WriteLine($"插件目录: {layout.PluginsDir}");
            Console.WriteLine($"配置目录: {layout.PluginConfigDir}");
            Console.WriteLine("将安装: " + string.Join(", ", components.Select(c => c.DisplayName)));

            IPayloadSource source = CreateSource(edition, options);
            using var http = source as IDisposable;
            InstallResult result = await InstallEngine.InstallAsync(source, new InstallRequest
            {
                Layout = layout,
                Components = components,
                Prefer15 = prefer15,
                ForceOverwrite = force,
                OverwriteConfig = overwriteConfig,
            }).ConfigureAwait(false);

            Console.WriteLine("已写入:");
            foreach (string file in result.InstalledFiles)
                Console.WriteLine("  " + file);
            foreach (string line in result.Checklist)
                Console.WriteLine(line);
            return 0;
        }
        catch (InstallerException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("安装失败：" + ex.GetType().Name);
            return 1;
        }
    }

    private static IPayloadSource CreateSource(InstallerEdition edition, CliOptions options)
    {
        if (edition == InstallerEdition.Offline)
            return OfflinePayloadSource.Load(options.PayloadDir, Assembly.GetEntryAssembly());

        bool loopback = SafeHttp.TryEnableLoopbackFromEnvironment(out string? apiBase, out _);
        var http = new SafeHttp(allowLoopbackHttp: loopback);
        return new OnlinePayloadSource(http, options.Tag, loopback ? apiBase : null);
    }

    private static (LabApiLayout Layout, IReadOnlyList<ComponentInfo> Components, bool Prefer15, bool Force) RunWizard(
        InstallerEdition edition,
        CliOptions options)
    {
        Console.WriteLine(edition == InstallerEdition.Offline
            ? "SLDataAPI 离线安装向导（使用安装包内载荷，不下载插件文件）"
            : "SLDataAPI 在线安装向导（下载并校验 SHA-256 后再安装）");

        string? labapi = options.LabApi;
        if (string.IsNullOrWhiteSpace(labapi))
        {
            var defaults = LabApiLocator.PlatformDefaultRoots();
            string? found = defaults.FirstOrDefault(d => Directory.Exists(d) && LabApiLocator.LooksLikeLabApi(d));
            Console.WriteLine(found == null
                ? "未自动找到 LabAPI 目录。"
                : "检测到 LabAPI: " + found);
            Console.Write("请输入 LabAPI 根目录" + (found == null ? "" : "（直接回车使用检测结果）") + ": ");
            string? typed = Console.ReadLine();
            labapi = string.IsNullOrWhiteSpace(typed) ? found : typed.Trim();
        }

        LabApiLayout preview = LabApiLocator.Resolve(labapi, options.Scope);
        Console.Write($"服务器作用域（global 或端口，当前 {preview.Scope}）: ");
        string? scopeTyped = Console.ReadLine();
        string? scope = string.IsNullOrWhiteSpace(scopeTyped) ? preview.Scope : scopeTyped.Trim();
        LabApiLayout layout = LabApiLocator.Resolve(labapi, scope);

        Console.WriteLine("可选仓内模块：danger replay map displaykit reports slplayer webdav");
        Console.Write("要安装的模块（逗号分隔，直接回车表示只装核心）: ");
        string? modules = Console.ReadLine();
        Console.WriteLine("可选伴随插件：echo hitinf");
        Console.Write("要安装的伴随插件（逗号分隔，直接回车跳过）: ");
        string? companions = Console.ReadLine();

        var ids = new List<string>();
        AddCsv(ids, modules);
        AddCsv(ids, companions);
        var components = ComponentCatalog.ResolveSelection(ids);

        Console.Write("按 SCP:SL 15.0 选择资源？[Y/n]: ");
        string? ver = Console.ReadLine();
        bool prefer15 = string.IsNullOrWhiteSpace(ver) || ver.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);

        Console.Write("若目标 DLL 已存在，是否覆盖？[y/N]: ");
        string? forceTyped = Console.ReadLine();
        bool force = !string.IsNullOrWhiteSpace(forceTyped) && forceTyped.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);

        Console.Write("确认开始安装？[y/N]: ");
        string? confirm = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(confirm) || !confirm.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase))
            throw new InstallerException("已取消安装。");

        return (layout, components, prefer15, force);
    }

    private static void AddCsv(List<string> ids, string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            return;
        foreach (string part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            ids.Add(part);
    }

    private static void PrintHelp(InstallerEdition edition)
    {
        Console.WriteLine(edition == InstallerEdition.Offline
            ? "SLDataAPI-Setup-Offline — 使用安装包内载荷完成初始安装"
            : "SLDataAPI-Setup-Online — 下载并校验资源后完成初始安装");
        Console.WriteLine("用法:");
        Console.WriteLine("  --labapi <dir>     LabAPI 根目录，或其下的 plugins/configs 子目录");
        Console.WriteLine("  --scope <global|port>");
        Console.WriteLine("  --modules <id,id>  仓内模块：danger,replay,map,displaykit,reports,slplayer,webdav");
        Console.WriteLine("  --companions <id>  伴随插件：echo,hitinf");
        Console.WriteLine("  --all              安装全部模块与伴随插件");
        Console.WriteLine("  --game 15|14       选择 15.0 或 14.x 资源，默认 15");
        Console.WriteLine("  --force            覆盖已存在的插件 DLL（先备份为 .bak）");
        Console.WriteLine("  --overwrite-config 覆盖已有 config.yml");
        Console.WriteLine("  --yes              非交互安装");
        if (edition == InstallerEdition.Offline)
            Console.WriteLine("  --payload <dir>    离线载荷目录（含 manifest.json）");
        else
            Console.WriteLine("  --tag <release>    指定发布标签；默认使用 latest 正式版");
        Console.WriteLine("  --help");
    }

    private sealed class CliOptions
    {
        public bool Help { get; init; }
        public bool Yes { get; init; }
        public bool Force { get; init; }
        public bool OverwriteConfig { get; init; }
        public bool Prefer15 { get; init; } = true;
        public string? LabApi { get; init; }
        public string? Scope { get; init; }
        public string? PayloadDir { get; init; }
        public string? Tag { get; init; }
        public List<string> Components { get; init; } = new();

        public static CliOptions Parse(string[] args)
        {
            bool help = false, yes = false, force = false, overwrite = false, prefer15 = true, all = false;
            string? labapi = null, scope = null, payload = null, tag = null;
            var components = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Need()
                {
                    if (i + 1 >= args.Length)
                        throw new InstallerException("参数缺少值：" + a);
                    return args[++i];
                }

                switch (a)
                {
                    case "--help":
                    case "-h":
                        help = true;
                        break;
                    case "--yes":
                    case "-y":
                        yes = true;
                        break;
                    case "--force":
                        force = true;
                        break;
                    case "--overwrite-config":
                        overwrite = true;
                        break;
                    case "--all":
                        all = true;
                        break;
                    case "--labapi":
                        labapi = Need();
                        break;
                    case "--scope":
                        scope = Need();
                        break;
                    case "--payload":
                        payload = Need();
                        break;
                    case "--tag":
                        tag = Need();
                        break;
                    case "--modules":
                        components.AddRange(Need().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                        break;
                    case "--companions":
                        components.AddRange(Need().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                        break;
                    case "--game":
                        string g = Need();
                        prefer15 = !g.StartsWith("14", StringComparison.OrdinalIgnoreCase);
                        break;
                    default:
                        throw new InstallerException("未知参数：" + a);
                }
            }

            if (all)
                components.Add("all");

            return new CliOptions
            {
                Help = help,
                Yes = yes,
                Force = force,
                OverwriteConfig = overwrite,
                Prefer15 = prefer15,
                LabApi = labapi,
                Scope = scope,
                PayloadDir = payload,
                Tag = tag,
                Components = components,
            };
        }
    }
}
