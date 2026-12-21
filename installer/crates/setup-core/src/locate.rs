// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::fs;
use std::path::{Path, PathBuf};

use crate::error::{Error, Result};
use crate::path_guard::{self, is_reparse_point};

#[derive(Debug, Clone)]
pub struct LabApiLayout {
    pub labapi_root: PathBuf,
    pub scope: String,
    pub plugins_dir: PathBuf,
    pub modules_dir: PathBuf,
    pub configs_dir: PathBuf,
    pub plugin_config_dir: PathBuf,
    pub dependencies_dir: PathBuf,
}

pub fn platform_default_roots() -> Vec<PathBuf> {
    let mut roots = Vec::new();
    if cfg!(windows) {
        if let Some(appdata) = std::env::var_os("APPDATA") {
            roots.push(PathBuf::from(appdata).join("SCP Secret Laboratory").join("LabAPI"));
        }
    } else if let Some(home) = std::env::var_os("HOME") {
        let home = PathBuf::from(home);
        roots.push(home.join(".config").join("SCP Secret Laboratory").join("LabAPI"));
        roots.push(
            home.join(".local")
                .join("share")
                .join("SCP Secret Laboratory")
                .join("LabAPI"),
        );
    }
    roots
}

pub fn detect_platform_labapi() -> Option<PathBuf> {
    platform_default_roots()
        .into_iter()
        .find(|p| p.is_dir() && looks_like_labapi(p))
        .and_then(|p| path_guard::full_path(&p).ok())
}

pub fn require_absolute_path(path: &Path) -> Result<()> {
    if path.as_os_str().is_empty() {
        return Err(Error::new("请填写 LabAPI 的绝对路径。"));
    }
    if !path.is_absolute() {
        return Err(Error::new(
            "请填写绝对路径，例如 Windows 上的 C:\\Users\\用户名\\AppData\\Roaming\\SCP Secret Laboratory\\LabAPI。相对路径不会被接受。",
        ));
    }
    Ok(())
}

pub fn looks_like_labapi(dir: &Path) -> bool {
    if !dir.is_dir() {
        return false;
    }
    if dir
        .file_name()
        .and_then(|n| n.to_str())
        .map(|n| n.eq_ignore_ascii_case("LabAPI"))
        .unwrap_or(false)
    {
        return true;
    }
    dir.join("plugins").is_dir() || dir.join("configs").is_dir()
}

pub fn resolve(labapi_or_child: Option<&Path>, scope_override: Option<&str>) -> Result<LabApiLayout> {
    let mut root = None;
    let mut inferred = None;
    if let Some(input) = labapi_or_child {
        require_absolute_path(input)?;
        let located = locate_labapi(input).ok_or_else(|| Error::new("指定目录不是可识别的 LabAPI 结构。"))?;
        root = Some(located.0);
        inferred = located.1;
    } else {
        for candidate in platform_default_roots() {
            if candidate.is_dir() && looks_like_labapi(&candidate) {
                root = Some(path_guard::full_path(&candidate)?);
                break;
            }
        }
    }
    let root = root.ok_or_else(|| Error::new("未找到 LabAPI 目录。请指定 LabAPI 根目录。"))?;
    if is_reparse_point(&root) {
        return Err(Error::new("LabAPI 根目录是符号链接或重解析点。"));
    }
    let scope = if let Some(scope) = scope_override {
        path_guard::normalize_scope(scope)?
    } else {
        path_guard::normalize_scope(inferred.as_deref().unwrap_or(&choose_scope(&root)))?
    };

    Ok(LabApiLayout {
        plugins_dir: path_guard::combine_under(&root, &["plugins", &scope])?,
        modules_dir: path_guard::combine_under(&root, &["plugins", &scope, "modules"])?,
        configs_dir: path_guard::combine_under(&root, &["configs", &scope])?,
        plugin_config_dir: path_guard::combine_under(&root, &["configs", &scope, "SLDataAPI"])?,
        dependencies_dir: path_guard::combine_under(&root, &["dependencies", "global"])?,
        labapi_root: root,
        scope,
    })
}

/// 模块加载器同时扫描插件目录及其 modules/ 子目录。
/// 若现有模块 DLL 已直接放在 plugins/<scope>/，则继续写到该目录；否则写入 modules/。
pub fn resolve_module_install_dir(layout: &LabApiLayout) -> PathBuf {
    if dir_has_module_dll(&layout.plugins_dir) {
        layout.plugins_dir.clone()
    } else {
        layout.modules_dir.clone()
    }
}

fn dir_has_module_dll(dir: &Path) -> bool {
    let Ok(entries) = fs::read_dir(dir) else {
        return false;
    };
    entries.filter_map(|e| e.ok()).any(|e| {
        e.file_name()
            .to_str()
            .map(|n| {
                let lower = n.to_ascii_lowercase();
                lower.starts_with("sldataapi.module.") && lower.ends_with(".dll")
            })
            .unwrap_or(false)
    })
}

pub fn choose_scope(root: &Path) -> String {
    let plugins = root.join("plugins");
    for scope in list_port_scopes(&plugins) {
        if scope_has_core(&plugins.join(&scope)) {
            return scope;
        }
    }
    let configs = root.join("configs");
    for scope in list_port_scopes(&configs) {
        if configs.join(&scope).join("SLDataAPI").is_dir() {
            return scope;
        }
    }
    "global".to_string()
}

fn locate_labapi(input: &Path) -> Option<(PathBuf, Option<String>)> {
    let mut start = path_guard::full_path(input).ok()?;
    if start.is_file() {
        start = start.parent()?.to_path_buf();
    }
    if !start.is_dir() {
        return None;
    }
    let mut chain = Vec::new();
    let mut cur = start.clone();
    loop {
        chain.push(cur.clone());
        match cur.parent() {
            Some(parent) if parent != cur => cur = parent.to_path_buf(),
            _ => break,
        }
    }
    for (idx, dir) in chain.iter().enumerate() {
        if looks_like_labapi(dir) {
            let mut scope = None;
            if idx >= 2 {
                let container = chain[idx - 1].file_name().and_then(|n| n.to_str()).unwrap_or("");
                if container.eq_ignore_ascii_case("configs") || container.eq_ignore_ascii_case("plugins")
                {
                    if let Some(name) = chain[idx - 2].file_name().and_then(|n| n.to_str()) {
                        if path_guard::is_safe_scope_name(name) {
                            scope = Some(name.to_string());
                        }
                    }
                }
            }
            return Some((path_guard::full_path(dir).ok()?, scope));
        }
        if idx == 0 {
            let nested = dir.join("LabAPI");
            if nested.is_dir() && looks_like_labapi(&nested) {
                return Some((path_guard::full_path(&nested).ok()?, None));
            }
            let scp = dir.join("SCP Secret Laboratory").join("LabAPI");
            if scp.is_dir() && looks_like_labapi(&scp) {
                return Some((path_guard::full_path(&scp).ok()?, None));
            }
        }
    }
    None
}

fn list_port_scopes(base: &Path) -> Vec<String> {
    let mut names = Vec::new();
    if !base.is_dir() || is_reparse_point(base) {
        return names;
    }
    if let Ok(entries) = fs::read_dir(base) {
        for entry in entries.filter_map(|e| e.ok()) {
            let path = entry.path();
            if !path.is_dir() || is_reparse_point(&path) {
                continue;
            }
            if let Some(name) = path.file_name().and_then(|n| n.to_str()) {
                if path_guard::is_safe_scope_name(name) && !name.eq_ignore_ascii_case("global") {
                    names.push(name.to_string());
                }
            }
        }
    }
    names.sort();
    names
}

fn scope_has_core(plugins_scope: &Path) -> bool {
    for dir in [plugins_scope.to_path_buf(), plugins_scope.join("modules")] {
        if !dir.is_dir() || is_reparse_point(&dir) {
            continue;
        }
        if let Ok(entries) = fs::read_dir(&dir) {
            for entry in entries.filter_map(|e| e.ok()) {
                if let Some(name) = entry.file_name().to_str() {
                    let lower = name.to_ascii_lowercase();
                    if lower.starts_with("sldataapi.module.") {
                        continue;
                    }
                    if lower == "sldataapi.dll"
                        || lower.starts_with("sldataapi-")
                        || lower.starts_with("sldataapi_")
                    {
                        return true;
                    }
                }
            }
        }
    }
    false
}
