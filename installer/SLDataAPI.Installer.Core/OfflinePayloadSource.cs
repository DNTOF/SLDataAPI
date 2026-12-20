// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.IO.Compression;
using System.Reflection;
using System.Text.Json;

namespace SLDataAPI.Installer;

public sealed class OfflinePayloadSource : IPayloadSource
{
    private readonly Dictionary<string, OfflineEntry> _entries;
    private readonly Dictionary<string, byte[]> _files;

    public InstallerEdition Edition => InstallerEdition.Offline;

    private OfflinePayloadSource(Dictionary<string, OfflineEntry> entries, Dictionary<string, byte[]> files)
    {
        _entries = entries;
        _files = files;
    }

    public static OfflinePayloadSource Load(string? payloadDir, Assembly? hostAssembly)
    {
        if (!string.IsNullOrWhiteSpace(payloadDir))
            return LoadFromDirectory(payloadDir!);

        if (hostAssembly != null)
        {
            using Stream? embedded = hostAssembly.GetManifestResourceStream("payload.zip");
            if (embedded != null)
                return LoadFromZip(embedded);
        }

        string exeDir = AppContext.BaseDirectory;
        string beside = Path.Combine(exeDir, "payload");
        if (Directory.Exists(beside))
            return LoadFromDirectory(beside);

        string zipBeside = Path.Combine(exeDir, "payload.zip");
        if (File.Exists(zipBeside))
        {
            using var fs = File.OpenRead(zipBeside);
            return LoadFromZip(fs);
        }

        throw new InstallerException("离线安装器未找到内置载荷。请使用带 payload 的离线包，或改用在线安装器。");
    }

    public Task<VerifiedPayload> GetAsync(ComponentInfo component, bool prefer15, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_entries.TryGetValue(component.Id, out OfflineEntry? entry))
            throw new InstallerException($"离线载荷缺少组件：{component.DisplayName}");

        if (!_files.TryGetValue(entry.File, out byte[]? bytes))
            throw new InstallerException($"离线载荷文件缺失：{entry.File}");

        if (!ComponentCatalog.LooksLikePeDll(bytes))
            throw new InstallerException($"离线载荷不是有效的 DLL：{component.FileName}");

        Checksum.RequireMatch(bytes, entry.Sha256, component.FileName);
        return Task.FromResult(new VerifiedPayload
        {
            Component = component,
            SourceName = entry.File,
            Bytes = bytes,
            Sha256 = Checksum.Sha256Hex(bytes),
        });
    }

    private static OfflinePayloadSource LoadFromDirectory(string payloadDir)
    {
        string root = PathGuard.GetFullPath(payloadDir);
        if (!Directory.Exists(root))
            throw new InstallerException("离线载荷目录不存在。");
        if (PathGuard.IsReparsePoint(root))
            throw new InstallerException("离线载荷目录是符号链接，已拒绝。");

        string manifestPath = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifestPath) || PathGuard.IsReparsePoint(manifestPath))
            throw new InstallerException("离线载荷缺少 manifest.json。");

        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            if (PathGuard.IsReparsePoint(file))
                throw new InstallerException("离线载荷中存在符号链接，已拒绝。");
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                continue;
            if (rel.Contains("..", StringComparison.Ordinal))
                throw new InstallerException("离线载荷路径非法。");
            files[rel] = File.ReadAllBytes(file);
        }

        return FromManifest(File.ReadAllText(manifestPath), files);
    }

    private static OfflinePayloadSource LoadFromZip(Stream zipStream)
    {
        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        string? manifest = null;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(name) || name.EndsWith('/'))
                continue;
            if (name.Contains("..", StringComparison.Ordinal) || name.StartsWith('/') || name.Contains(':'))
                throw new InstallerException("离线载荷压缩包包含非法路径。");
            using Stream s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                manifest = System.Text.Encoding.UTF8.GetString(bytes);
            else
                files[name] = bytes;
        }

        if (manifest == null)
            throw new InstallerException("离线载荷压缩包缺少 manifest.json。");
        return FromManifest(manifest, files);
    }

    private static OfflinePayloadSource FromManifest(string json, Dictionary<string, byte[]> files)
    {
        ManifestDoc? doc;
        try
        {
            doc = JsonSerializer.Deserialize<ManifestDoc>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception ex)
        {
            throw new InstallerException("离线载荷清单无法解析。", ex);
        }

        if (doc?.Files == null || doc.Files.Count == 0)
            throw new InstallerException("离线载荷清单为空。");

        var entries = new Dictionary<string, OfflineEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFile item in doc.Files)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.File) || string.IsNullOrWhiteSpace(item.Sha256))
                throw new InstallerException("离线载荷清单条目不完整。");
            string rel = item.File.Replace('\\', '/');
            if (rel.Contains("..", StringComparison.Ordinal) || rel.StartsWith('/') || rel.Contains(':'))
                throw new InstallerException("离线载荷清单包含非法路径。");
            if (!Checksum.TryParseSha256(item.Sha256, out string hex))
                throw new InstallerException($"离线载荷清单 SHA-256 无效：{item.Id}");
            if (!files.ContainsKey(rel))
                throw new InstallerException($"离线载荷缺少文件：{rel}");
            entries[item.Id] = new OfflineEntry(rel, hex);
        }

        if (!entries.ContainsKey("core"))
            throw new InstallerException("离线载荷必须包含核心 SLDataAPI.dll。");

        return new OfflinePayloadSource(entries, files);
    }

    private sealed record OfflineEntry(string File, string Sha256);

    private sealed class ManifestDoc
    {
        public List<ManifestFile>? Files { get; set; }
    }

    private sealed class ManifestFile
    {
        public string? Id { get; set; }
        public string? File { get; set; }
        public string? Sha256 { get; set; }
    }
}
