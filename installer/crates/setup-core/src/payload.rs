// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::collections::HashMap;
use std::fs;
use std::io::Read;
use std::path::Path;

use serde::Deserialize;

use crate::catalog::{self, Component, Dependency};
use crate::checksum;
use crate::error::{Error, Result};
use crate::path_guard;

#[derive(Debug, Clone)]
pub struct VerifiedPayload {
    pub source_name: String,
    pub bytes: Vec<u8>,
    pub sha256: String,
}

pub trait PayloadSource {
    fn get(&mut self, component: &Component) -> Result<VerifiedPayload>;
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
            "离线安装器未找到内置载荷。请先准备并嵌入 payload。",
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
    fn get(&mut self, component: &Component) -> Result<VerifiedPayload> {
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
