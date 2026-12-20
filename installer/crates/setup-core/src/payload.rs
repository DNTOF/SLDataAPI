// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::collections::HashMap;
use std::fs;
use std::io::Read;
use std::path::{Path, PathBuf};

use serde::Deserialize;

use crate::catalog::{self, Component, ComponentKind, Dependency};
use crate::checksum;
use crate::error::{Error, Result};
use crate::http::{self, SafeHttp};
use crate::path_guard;

#[derive(Debug, Clone)]
pub struct VerifiedPayload {
    pub source_name: String,
    pub bytes: Vec<u8>,
    pub sha256: String,
}

pub trait PayloadSource {
    fn get(&mut self, component: &Component, prefer15: bool) -> Result<VerifiedPayload>;
    fn get_dependency(&mut self, dependency: &Dependency) -> Result<VerifiedPayload>;
}

pub struct OfflinePayloadSource {
    entries: HashMap<String, OfflineEntry>,
    files: HashMap<String, Vec<u8>>,
}

struct OfflineEntry {
    file: String,
    sha256: String,
}

#[derive(Deserialize)]
struct ManifestDoc {
    files: Vec<ManifestFile>,
}

#[derive(Deserialize)]
struct ManifestFile {
    id: String,
    file: String,
    sha256: String,
}

impl OfflinePayloadSource {
    pub fn load(payload_dir: Option<&Path>, embedded_zip: Option<&[u8]>) -> Result<Self> {
        if let Some(dir) = payload_dir {
            return Self::from_directory(dir);
        }
        if let Some(zip) = embedded_zip {
            return Self::from_zip_bytes(zip);
        }
        if let Ok(exe) = std::env::current_exe() {
            if let Some(dir) = exe.parent() {
                let beside = dir.join("payload");
                if beside.is_dir() {
                    return Self::from_directory(&beside);
                }
                let zip_beside = dir.join("payload.zip");
                if zip_beside.is_file() {
                    return Self::from_zip_bytes(&fs::read(zip_beside)?);
                }
            }
        }
        Err(Error::new(
            "离线安装器未找到内置载荷。请先准备并嵌入 payload，或改用在线安装器。",
        ))
    }

    fn from_directory(payload_dir: &Path) -> Result<Self> {
        let root = path_guard::full_path(payload_dir)?;
        if !root.is_dir() {
            return Err(Error::new("离线载荷目录不存在。"));
        }
        if path_guard::is_reparse_point(&root) {
            return Err(Error::new("离线载荷目录是符号链接，已拒绝。"));
        }
        let manifest_path = root.join("manifest.json");
        if !manifest_path.is_file() || path_guard::is_reparse_point(&manifest_path) {
            return Err(Error::new("离线载荷缺少 manifest.json。"));
        }
        let mut files = HashMap::new();
        collect_files(&root, &root, &mut files)?;
        Self::from_manifest(&fs::read_to_string(manifest_path)?, files)
    }

    fn from_zip_bytes(bytes: &[u8]) -> Result<Self> {
        let cursor = std::io::Cursor::new(bytes);
        let mut zip = zip::ZipArchive::new(cursor).map_err(|e| Error::new(format!("无法打开载荷压缩包：{e}")))?;
        let mut files = HashMap::new();
        let mut manifest = None;
        for i in 0..zip.len() {
            let mut entry = zip
                .by_index(i)
                .map_err(|e| Error::new(format!("无法读取载荷压缩包：{e}")))?;
            let name = entry.name().replace('\\', "/");
            if name.is_empty() || name.ends_with('/') {
                continue;
            }
            if name.contains("..") || name.starts_with('/') || name.contains(':') {
                return Err(Error::new("离线载荷压缩包包含非法路径。"));
            }
            let mut data = Vec::new();
            entry
                .read_to_end(&mut data)
                .map_err(|e| Error::new(format!("无法读取载荷文件：{e}")))?;
            if name.eq_ignore_ascii_case("manifest.json") {
                manifest = Some(String::from_utf8(data).map_err(|_| Error::new("载荷清单不是有效 UTF-8。"))?);
            } else {
                files.insert(name, data);
            }
        }
        let manifest = manifest.ok_or_else(|| Error::new("离线载荷压缩包缺少 manifest.json。"))?;
        Self::from_manifest(&manifest, files)
    }

    fn from_manifest(json: &str, files: HashMap<String, Vec<u8>>) -> Result<Self> {
        let doc: ManifestDoc = serde_json::from_str(json)?;
        if doc.files.is_empty() {
            return Err(Error::new("离线载荷清单为空。"));
        }
        let mut entries = HashMap::new();
        for item in doc.files {
            let rel = item.file.replace('\\', "/");
            if rel.contains("..") || rel.starts_with('/') || rel.contains(':') {
                return Err(Error::new("离线载荷清单包含非法路径。"));
            }
            let hex = checksum::parse_sha256(&item.sha256)
                .ok_or_else(|| Error::new(format!("离线载荷清单 SHA-256 无效：{}", item.id)))?;
            if !files.contains_key(&rel) {
                return Err(Error::new(format!("离线载荷缺少文件：{rel}")));
            }
            entries.insert(
                item.id.to_ascii_lowercase(),
                OfflineEntry {
                    file: rel,
                    sha256: hex,
                },
            );
        }
        for component in catalog::ALL {
            if !entries.contains_key(component.id) {
                return Err(Error::new(format!(
                    "离线载荷缺少组件：{}（{}）",
                    component.display_zh, component.file_name
                )));
            }
        }
        for dependency in catalog::DEPENDENCIES {
            if !entries.contains_key(dependency.id) {
                return Err(Error::new(format!(
                    "离线载荷缺少依赖：{}（{}）",
                    dependency.display_zh, dependency.file_name
                )));
            }
        }
        Ok(Self { entries, files })
    }
}

impl PayloadSource for OfflinePayloadSource {
    fn get(&mut self, component: &Component, _prefer15: bool) -> Result<VerifiedPayload> {
        let entry = self
            .entries
            .get(&component.id.to_ascii_lowercase())
            .ok_or_else(|| Error::new(format!("离线载荷缺少组件：{}", component.display_zh)))?;
        let bytes = self
            .files
            .get(&entry.file)
            .cloned()
            .ok_or_else(|| Error::new(format!("离线载荷文件缺失：{}", entry.file)))?;
        if !catalog::looks_like_pe_dll(&bytes) {
            return Err(Error::new(format!("离线载荷不是有效的 DLL：{}", component.file_name)));
        }
        let sha = checksum::require_match(&bytes, &entry.sha256, component.file_name)?;
        Ok(VerifiedPayload {
            source_name: entry.file.clone(),
            bytes,
            sha256: sha,
        })
    }

    fn get_dependency(&mut self, dependency: &Dependency) -> Result<VerifiedPayload> {
        let entry = self
            .entries
            .get(&dependency.id.to_ascii_lowercase())
            .ok_or_else(|| Error::new(format!("离线载荷缺少依赖：{}", dependency.display_zh)))?;
        let bytes = self
            .files
            .get(&entry.file)
            .cloned()
            .ok_or_else(|| Error::new(format!("离线载荷文件缺失：{}", entry.file)))?;
        if !catalog::looks_like_pe_dll(&bytes) {
            return Err(Error::new(format!("离线载荷不是有效的 DLL：{}", dependency.file_name)));
        }
        let sha = checksum::require_match(&bytes, &entry.sha256, dependency.file_name)?;
        Ok(VerifiedPayload {
            source_name: entry.file.clone(),
            bytes,
            sha256: sha,
        })
    }
}

fn collect_files(root: &Path, dir: &Path, files: &mut HashMap<String, Vec<u8>>) -> Result<()> {
    for entry in fs::read_dir(dir)? {
        let entry = entry?;
        let path = entry.path();
        if path_guard::is_reparse_point(&path) {
            return Err(Error::new("离线载荷中存在符号链接，已拒绝。"));
        }
        if path.is_dir() {
            collect_files(root, &path, files)?;
            continue;
        }
        let rel = path
            .strip_prefix(root)
            .unwrap_or(&path)
            .to_string_lossy()
            .replace('\\', "/");
        if rel.eq_ignore_ascii_case("manifest.json") {
            continue;
        }
        files.insert(rel, fs::read(path)?);
    }
    Ok(())
}

pub struct OnlinePayloadSource {
    http: SafeHttp,
    tag: Option<String>,
    api_base: String,
    releases: HashMap<String, GithubRelease>,
    local: Option<OfflinePayloadSource>,
}

#[derive(Debug, Deserialize, Clone)]
struct GithubRelease {
    tag_name: String,
    #[serde(default)]
    assets: Vec<GithubAsset>,
}

#[derive(Debug, Deserialize, Clone)]
struct GithubAsset {
    name: String,
    browser_download_url: String,
    digest: Option<String>,
}

impl OnlinePayloadSource {
    pub fn new(http: SafeHttp, tag: Option<String>, api_base: Option<String>, local_payload: Option<&Path>) -> Result<Self> {
        let local = if let Some(dir) = local_payload {
            Some(OfflinePayloadSource::from_directory(dir)?)
        } else {
            None
        };
        Ok(Self {
            http,
            tag,
            api_base: api_base.unwrap_or_else(|| {
                http::test_api_base().unwrap_or_else(|| "https://api.github.com".to_string())
            }),
            releases: HashMap::new(),
            local,
        })
    }
}

impl PayloadSource for OnlinePayloadSource {
    fn get(&mut self, component: &Component, prefer15: bool) -> Result<VerifiedPayload> {
        if let Some(local) = self.local.as_mut() {
            if let Ok(payload) = local.get(component, prefer15) {
                return Ok(payload);
            }
        }
        match self.fetch_remote(component, prefer15) {
            Ok(payload) => Ok(payload),
            Err(remote_err) => Err(Error::new(format!(
                "{} 的公开下载源缺失：仓库 {} 没有可校验的当前构建 {}。{}",
                component.display_zh,
                component.repo,
                component.file_name,
                remote_err.message()
            ))),
        }
    }

    fn get_dependency(&mut self, dependency: &Dependency) -> Result<VerifiedPayload> {
        if let Some(local) = self.local.as_mut() {
            if let Ok(payload) = local.get_dependency(dependency) {
                return Ok(payload);
            }
        }
        match self.fetch_dependency(dependency) {
            Ok(payload) => Ok(payload),
            Err(remote_err) => Err(Error::new(format!(
                "{} 的公开下载源缺失：没有可校验的 {}。{}",
                dependency.display_zh,
                dependency.file_name,
                remote_err.message()
            ))),
        }
    }
}

impl OnlinePayloadSource {
    fn fetch_remote(&mut self, component: &Component, prefer15: bool) -> Result<VerifiedPayload> {
        let release = self.get_release(component.repo)?;
        let asset = select_asset(&release.assets, component, prefer15).ok_or_else(|| {
            Error::new(format!(
                "发布 {}@{} 中未找到 {} 的 DLL。",
                component.repo, release.tag_name, component.display_zh
            ))
        })?;
        if !catalog::is_safe_asset_file_name(&asset.name) {
            return Err(Error::new("远端资产文件名不合法。"));
        }
        let bytes = self.http.download(&asset.browser_download_url, http::MAX_ASSET_BYTES)?;
        if !catalog::looks_like_pe_dll(&bytes) {
            return Err(Error::new(format!("下载的 {} 不是有效的 DLL。", component.file_name)));
        }
        if component.kind == ComponentKind::Core && is_legacy_published_core(&bytes) {
            return Err(Error::new(
                "发布页上的核心 DLL 不是当前精简构建，已拒绝安装。",
            ));
        }
        let expected = self.resolve_expected_sha256(&release, asset)?;
        let sha = checksum::require_match(&bytes, &expected, component.file_name)?;
        if http::test_api_base().is_none() {
            if let Some(wanted) = expected_current_sha256(component.id) {
                if sha != wanted {
                    return Err(Error::new(format!(
                        "发布页上的 {} 不是当前构建，已拒绝安装。",
                        component.file_name
                    )));
                }
            }
        }
        Ok(VerifiedPayload {
            source_name: asset.name.clone(),
            bytes,
            sha256: sha,
        })
    }

    fn fetch_dependency(&mut self, dependency: &Dependency) -> Result<VerifiedPayload> {
        if let Some(base) = http::test_api_base() {
            let url = format!("{}/files/{}", base.trim_end_matches('/'), dependency.file_name);
            let bytes = self.http.download(&url, http::MAX_ASSET_BYTES)?;
            if !catalog::looks_like_pe_dll(&bytes) {
                return Err(Error::new(format!("下载的 {} 不是有效的 DLL。", dependency.file_name)));
            }
            let sidecar = format!("{url}.sha256");
            let text = String::from_utf8(self.http.download(&sidecar, http::MAX_CHECKSUM_BYTES)?)
                .map_err(|_| Error::new("校验文件不是有效 UTF-8。"))?;
            let expected = checksum::parse_sha256(&text)
                .ok_or_else(|| Error::new(format!("缺少 {} 的 SHA-256，已拒绝安装。", dependency.file_name)))?;
            let sha = checksum::require_match(&bytes, &expected, dependency.file_name)?;
            return Ok(VerifiedPayload {
                source_name: dependency.file_name.to_string(),
                bytes,
                sha256: sha,
            });
        }
        match dependency.id {
            "harmony" => self.fetch_harmony(),
            "newtonsoft" => self.fetch_newtonsoft(),
            _ => Err(Error::new(format!("未知依赖：{}", dependency.file_name))),
        }
    }

    fn fetch_harmony(&mut self) -> Result<VerifiedPayload> {
        const TAG: &str = "v2.4.3";
        const ASSET: &str = "Harmony-Thin.2.4.3.0.zip";
        const ZIP_SHA256: &str = "4ab9e3b66586db1ca365c84eaba672b1ae2ae8aa8ff060d9aee939a0a1441f2f";
        const DLL_SHA256: &str = "c2a8340bb738ee91125763c208d84995ee291dc22465b90a70e20d83ded71e15";
        let url = format!(
            "{}/repos/pardeike/Harmony/releases/tags/{TAG}",
            self.api_base.trim_end_matches('/')
        );
        let json = self.http.download(&url, http::MAX_JSON_BYTES)?;
        let release: GithubRelease = serde_json::from_slice(&json)?;
        let asset = release
            .assets
            .iter()
            .find(|item| item.name == ASSET)
            .ok_or_else(|| Error::new(format!("Harmony 发布 {TAG} 没有 {ASSET}。")))?;
        if !catalog::is_safe_asset_file_name(&asset.name) {
            return Err(Error::new("远端资产文件名不合法。"));
        }
        let zip_bytes = self.http.download(&asset.browser_download_url, http::MAX_ASSET_BYTES)?;
        let zip_sha = checksum::sha256_hex(&zip_bytes);
        if zip_sha != ZIP_SHA256 {
            return Err(Error::new("Harmony 压缩包 SHA-256 不匹配，已拒绝安装。"));
        }
        if let Some(digest) = &asset.digest {
            if let Some(hex) = checksum::parse_sha256(digest) {
                if hex != ZIP_SHA256 {
                    return Err(Error::new("Harmony 发布摘要与固定校验值不一致，已拒绝安装。"));
                }
            }
        }
        let bytes = extract_zip_entry(&zip_bytes, "net472/0Harmony.dll")?;
        if !catalog::looks_like_pe_dll(&bytes) {
            return Err(Error::new("下载的 0Harmony.dll 不是有效的 DLL。"));
        }
        let sha = checksum::require_match(&bytes, DLL_SHA256, "0Harmony.dll")?;
        Ok(VerifiedPayload {
            source_name: ASSET.to_string(),
            bytes,
            sha256: sha,
        })
    }

    fn fetch_newtonsoft(&mut self) -> Result<VerifiedPayload> {
        const URL: &str =
            "https://api.nuget.org/v3-flatcontainer/newtonsoft.json/13.0.3/newtonsoft.json.13.0.3.nupkg";
        const NUPKG_SHA256: &str = "872fc189e638ab1056555b03aaa38f68bcb54286e221aa646eb1129babf63c77";
        const DLL_SHA256: &str = "e1e27af7b07eeedf5ce71a9255f0422816a6fc5849a483c6714e1b472044fa9d";
        let package = self.http.download(URL, http::MAX_ASSET_BYTES)?;
        if checksum::sha256_hex(&package) != NUPKG_SHA256 {
            return Err(Error::new("Newtonsoft.Json 软件包 SHA-256 不匹配，已拒绝安装。"));
        }
        let bytes = extract_zip_entry(&package, "lib/net45/Newtonsoft.Json.dll")?;
        if !catalog::looks_like_pe_dll(&bytes) {
            return Err(Error::new("下载的 Newtonsoft.Json.dll 不是有效的 DLL。"));
        }
        let sha = checksum::require_match(&bytes, DLL_SHA256, "Newtonsoft.Json.dll")?;
        Ok(VerifiedPayload {
            source_name: "newtonsoft.json.13.0.3.nupkg".into(),
            bytes,
            sha256: sha,
        })
    }

    fn get_release(&mut self, repo: &str) -> Result<GithubRelease> {
        if let Some(cached) = self.releases.get(repo) {
            return Ok(cached.clone());
        }
        if !is_valid_repo(repo) {
            return Err(Error::new("仓库标识不合法。"));
        }
        let release = if let Some(tag) = &self.tag {
            let url = format!(
                "{}/repos/{repo}/releases/tags/{tag}",
                self.api_base.trim_end_matches('/')
            );
            let json = self.http.download(&url, http::MAX_JSON_BYTES)?;
            serde_json::from_slice::<GithubRelease>(&json)?
        } else {
            self.find_release_with_assets(repo)?
        };
        if release.tag_name.trim().is_empty() {
            return Err(Error::new(format!("仓库 {repo} 没有可用发布。")));
        }
        self.releases.insert(repo.to_string(), release.clone());
        Ok(release)
    }

    fn resolve_expected_sha256(&self, release: &GithubRelease, asset: &GithubAsset) -> Result<String> {
        let sidecar = release.assets.iter().find(|a| {
            catalog::is_safe_asset_file_name(&a.name)
                && (a.name.eq_ignore_ascii_case(&format!("{}.sha256", asset.name))
                    || a.name.eq_ignore_ascii_case(&format!("{}.sha256.txt", asset.name)))
        });
        if let Some(sidecar) = sidecar {
            let bytes = self.http.download(&sidecar.browser_download_url, http::MAX_CHECKSUM_BYTES)?;
            let text = String::from_utf8(bytes).map_err(|_| Error::new("校验文件不是有效 UTF-8。"))?;
            return checksum::parse_sha256(&text)
                .ok_or_else(|| Error::new(format!("校验文件无效：{}", sidecar.name)));
        }
        if let Some(digest) = &asset.digest {
            if let Some(hex) = checksum::parse_sha256(digest) {
                return Ok(hex);
            }
        }
        Err(Error::new(format!("缺少 {} 的 SHA-256，已拒绝安装。", asset.name)))
    }
}

fn select_asset<'a>(assets: &'a [GithubAsset], component: &Component, prefer15: bool) -> Option<&'a GithubAsset> {
    let mut best: Option<(&GithubAsset, i32)> = None;
    for asset in assets {
        if !catalog::is_safe_asset_file_name(&asset.name) {
            continue;
        }
        let lower = asset.name.to_ascii_lowercase();
        if !lower.ends_with(".dll") {
            continue;
        }
        let score = score_asset(&lower, component, prefer15);
        if score < 0 {
            continue;
        }
        if best.map(|(_, s)| score > s).unwrap_or(true) {
            best = Some((asset, score));
        }
    }
    best.map(|(a, _)| a)
}

fn score_asset(lower: &str, component: &Component, _prefer15: bool) -> i32 {
    if component.kind == ComponentKind::Core {
        if lower.starts_with("sldataapi.module.") {
            return -1;
        }
        let is_core = lower == "sldataapi.dll" || lower.starts_with("sldataapi-") || lower.starts_with("sldataapi_");
        if !is_core {
            return -1;
        }
    } else {
        let prefix = component.asset_prefix.to_ascii_lowercase();
        if !lower.starts_with(&prefix) {
            return -1;
        }
        let rest = &lower[prefix.len()..];
        if !(rest.starts_with('.') || rest.starts_with('-') || rest.starts_with('_')) {
            return -1;
        }
    }
    let mut score = 10;
    if component.kind == ComponentKind::Core && lower == "sldataapi.dll" {
        score += 20;
    }
    if lower == component.file_name.to_ascii_lowercase() {
        score += 15;
    }
    score
}

impl OnlinePayloadSource {
    fn find_release_with_assets(&self, repo: &str) -> Result<GithubRelease> {
        let url = format!(
            "{}/repos/{repo}/releases?per_page=20",
            self.api_base.trim_end_matches('/')
        );
        let json = match self.http.download(&url, http::MAX_JSON_BYTES) {
            Ok(bytes) => bytes,
            Err(_) => {
                let latest = format!(
                    "{}/repos/{repo}/releases/latest",
                    self.api_base.trim_end_matches('/')
                );
                let json = self.http.download(&latest, http::MAX_JSON_BYTES)?;
                return Ok(serde_json::from_slice(&json)?);
            }
        };
        let releases: Vec<GithubRelease> = serde_json::from_slice(&json).unwrap_or_default();
        if let Some(release) = releases.into_iter().find(|item| !item.assets.is_empty()) {
            return Ok(release);
        }
        Err(Error::new(format!(
            "仓库 {repo} 没有带 DLL 资产的公开发布。"
        )))
    }
}

fn extract_zip_entry(bytes: &[u8], wanted: &str) -> Result<Vec<u8>> {
    let cursor = std::io::Cursor::new(bytes);
    let mut zip = zip::ZipArchive::new(cursor).map_err(|e| Error::new(format!("无法打开依赖压缩包：{e}")))?;
    for i in 0..zip.len() {
        let mut entry = zip
            .by_index(i)
            .map_err(|e| Error::new(format!("无法读取依赖压缩包：{e}")))?;
        let name = entry.name().replace('\\', "/");
        if name.contains("..") || name.starts_with('/') || name.contains(':') {
            return Err(Error::new("依赖压缩包包含非法路径。"));
        }
        if name == wanted {
            let mut data = Vec::new();
            entry
                .read_to_end(&mut data)
                .map_err(|e| Error::new(format!("无法读取依赖文件：{e}")))?;
            return Ok(data);
        }
    }
    Err(Error::new(format!("依赖压缩包缺少 {wanted}。")))
}

fn expected_current_sha256(id: &str) -> Option<&'static str> {
    let table = option_env!("SLDATAAPI_CURRENT_SHA256")?;
    for entry in table.split(';') {
        let mut parts = entry.split('=');
        if parts.next() == Some(id) {
            return parts.next();
        }
    }
    None
}

fn is_legacy_published_core(bytes: &[u8]) -> bool {
    const LEGACY_SHA256: &str = "4beb15fbc4a2eff70e28c0b664b09ad9d33026fc157d414a20ce924c12513c49";
    const PREVIEW_15_SHA256: &str = "819b15beab2c5babbfd9a3791d43e27b9a26a6d2c278f934e0a686eda1b3b005";
    bytes.len() == 973312
        || bytes.len() == 1_310_208
        || checksum::sha256_hex(bytes) == LEGACY_SHA256
        || checksum::sha256_hex(bytes) == PREVIEW_15_SHA256
}

fn is_valid_repo(repo: &str) -> bool {
    let mut parts = repo.split('/');
    match (parts.next(), parts.next(), parts.next()) {
        (Some(owner), Some(name), None) => valid_repo_part(owner) && valid_repo_part(name),
        _ => false,
    }
}

fn valid_repo_part(part: &str) -> bool {
    !part.is_empty()
        && part != "."
        && part != ".."
        && part
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b'.'))
}

pub fn default_payload_search() -> Option<PathBuf> {
    std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|d| d.join("payload")))
        .filter(|p| p.is_dir())
}
