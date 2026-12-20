// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SLDataAPI.Installer;

public sealed class OnlinePayloadSource : IPayloadSource, IDisposable
{
    private readonly SafeHttp _http;
    private readonly string? _tag;
    private readonly string _apiBase;
    private readonly Dictionary<string, GithubRelease> _releases = new(StringComparer.OrdinalIgnoreCase);

    public InstallerEdition Edition => InstallerEdition.Online;

    public OnlinePayloadSource(SafeHttp http, string? tag = null, string? apiBase = null)
    {
        _http = http;
        _tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        _apiBase = string.IsNullOrWhiteSpace(apiBase)
            ? "https://api.github.com"
            : apiBase!.TrimEnd('/');
    }

    public void Dispose() => _http.Dispose();

    public async Task<VerifiedPayload> GetAsync(ComponentInfo component, bool prefer15, CancellationToken cancellationToken)
    {
        GithubRelease release = await GetReleaseAsync(component.GitHubRepo, cancellationToken).ConfigureAwait(false);
        GithubAsset asset = SelectAsset(release.Assets, component, prefer15)
            ?? throw new InstallerException($"发布 {component.GitHubRepo}@{release.TagName} 中未找到 {component.DisplayName} 的 DLL。");

        if (!ComponentCatalog.IsSafeAssetFileName(asset.Name))
            throw new InstallerException("远端资产文件名不合法。");

        byte[] bytes = await _http.DownloadAsync(asset.BrowserDownloadUrl, SafeHttp.MaxAssetBytes, cancellationToken)
            .ConfigureAwait(false);
        if (!ComponentCatalog.LooksLikePeDll(bytes))
            throw new InstallerException($"下载的 {component.FileName} 不是有效的 DLL。");

        string expected = await ResolveExpectedSha256Async(release, asset, cancellationToken).ConfigureAwait(false);
        Checksum.RequireMatch(bytes, expected, component.FileName);

        return new VerifiedPayload
        {
            Component = component,
            SourceName = asset.Name,
            Bytes = bytes,
            Sha256 = Checksum.Sha256Hex(bytes),
        };
    }

    private async Task<GithubRelease> GetReleaseAsync(string repo, CancellationToken cancellationToken)
    {
        if (_releases.TryGetValue(repo, out GithubRelease? cached))
            return cached;
        if (!IsValidRepo(repo))
            throw new InstallerException("仓库标识不合法。");

        string url = _tag == null
            ? $"{_apiBase}/repos/{repo}/releases/latest"
            : $"{_apiBase}/repos/{repo}/releases/tags/{Uri.EscapeDataString(_tag)}";

        byte[] json = await _http.DownloadAsync(url, SafeHttp.MaxJsonBytes, cancellationToken).ConfigureAwait(false);
        GithubRelease release;
        try
        {
            release = JsonSerializer.Deserialize<GithubRelease>(json, JsonOptions)
                ?? throw new InstallerException("发布信息为空。");
        }
        catch (InstallerException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InstallerException("无法解析发布信息。", ex);
        }

        if (string.IsNullOrWhiteSpace(release.TagName))
            throw new InstallerException($"仓库 {repo} 没有可用发布。");
        release.Assets ??= new List<GithubAsset>();
        _releases[repo] = release;
        return release;
    }

    private async Task<string> ResolveExpectedSha256Async(GithubRelease release, GithubAsset asset, CancellationToken cancellationToken)
    {
        GithubAsset? sidecar = release.Assets.FirstOrDefault(a =>
            ComponentCatalog.IsSafeAssetFileName(a.Name) &&
            (a.Name.Equals(asset.Name + ".sha256", StringComparison.OrdinalIgnoreCase) ||
             a.Name.Equals(asset.Name + ".sha256.txt", StringComparison.OrdinalIgnoreCase)));

        if (sidecar != null)
        {
            byte[] shaBytes = await _http.DownloadAsync(sidecar.BrowserDownloadUrl, SafeHttp.MaxChecksumBytes, cancellationToken)
                .ConfigureAwait(false);
            string text = Encoding.UTF8.GetString(shaBytes);
            if (!Checksum.TryParseSha256(text, out string hex))
                throw new InstallerException($"校验文件无效：{sidecar.Name}");
            return hex;
        }

        if (Checksum.TryParseSha256(asset.Digest, out string digest))
            return digest;

        throw new InstallerException($"缺少 {asset.Name} 的 SHA-256，已拒绝安装。");
    }

    internal static GithubAsset? SelectAsset(IReadOnlyList<GithubAsset> assets, ComponentInfo component, bool prefer15)
    {
        GithubAsset? best = null;
        int bestScore = int.MinValue;
        foreach (GithubAsset asset in assets)
        {
            if (!ComponentCatalog.IsSafeAssetFileName(asset.Name))
                continue;
            string lower = asset.Name.ToLowerInvariant();
            if (!lower.EndsWith(".dll", StringComparison.Ordinal))
                continue;
            if (lower.EndsWith(".sha256", StringComparison.Ordinal))
                continue;

            int score = ScoreAsset(lower, component, prefer15);
            if (score < 0)
                continue;
            if (score > bestScore)
            {
                bestScore = score;
                best = asset;
            }
        }
        return best;
    }

    private static int ScoreAsset(string lower, ComponentInfo component, bool prefer15)
    {
        if (component.Kind == ComponentKind.Core)
        {
            if (lower.StartsWith("sldataapi.module.", StringComparison.Ordinal))
                return -1;
            bool isCoreName = lower == "sldataapi.dll" || lower.StartsWith("sldataapi-", StringComparison.Ordinal) || lower.StartsWith("sldataapi_", StringComparison.Ordinal);
            if (!isCoreName)
                return -1;
        }
        else
        {
            string prefix = component.AssetPrefix.ToLowerInvariant();
            if (!lower.StartsWith(prefix, StringComparison.Ordinal))
                return -1;
            string rest = lower.Substring(prefix.Length);
            if (!(rest.StartsWith('.') || rest.StartsWith('-') || rest.StartsWith('_')))
                return -1;
        }

        int score = 10;
        bool has15 = lower.Contains("15.0") || lower.Contains("sl15") || lower.Contains("-15.") || lower.Contains("_15");
        bool has14 = lower.Contains("14.") || lower.Contains("14x") || lower.Contains("sl14");
        if (prefer15)
        {
            if (has15 && !has14) score += 50;
            else if (has14 && !has15) score -= 40;
        }
        else
        {
            if (has14 && !has15) score += 50;
            else if (has15 && !has14) score -= 40;
        }

        if (component.Kind == ComponentKind.Core && lower == "sldataapi.dll")
            score += 20;
        if (lower == component.FileName.ToLowerInvariant())
            score += 15;
        return score;
    }

    private static bool IsValidRepo(string repo)
    {
        string[] parts = repo.Split('/');
        if (parts.Length != 2)
            return false;
        return parts.All(p => p.Length > 0 && p != "." && p != ".." && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    internal sealed class GithubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = "";
        [JsonPropertyName("assets")]
        public List<GithubAsset> Assets { get; set; } = new();
    }

    internal sealed class GithubAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = "";
        [JsonPropertyName("digest")]
        public string? Digest { get; set; }
        [JsonPropertyName("size")]
        public long Size { get; set; }
    }
}
