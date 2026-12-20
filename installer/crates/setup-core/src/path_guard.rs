// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::fs;
use std::path::{Component, Path, PathBuf};

use crate::catalog;
use crate::error::{Error, Result};

pub fn is_safe_scope_name(scope: &str) -> bool {
    if scope.is_empty() || scope.len() > 32 {
        return false;
    }
    if scope.eq_ignore_ascii_case("global") {
        return true;
    }
    if !scope.chars().all(|c| c.is_ascii_digit()) {
        return false;
    }
    !(scope.starts_with('0') && scope.len() > 1)
}

pub fn normalize_scope(scope: &str) -> Result<String> {
    if !is_safe_scope_name(scope) {
        return Err(Error::new("作用域只能是 global 或纯数字端口，例如 7777。"));
    }
    if scope.eq_ignore_ascii_case("global") {
        Ok("global".to_string())
    } else {
        Ok(scope.to_string())
    }
}

pub fn full_path(path: &Path) -> Result<PathBuf> {
    if path.as_os_str().is_empty() {
        return Err(Error::new("路径为空。"));
    }
    if path.to_string_lossy().contains('\0') {
        return Err(Error::new("路径包含非法字符。"));
    }
    dunce_canonicalize_or_absolute(path)
}

fn dunce_canonicalize_or_absolute(path: &Path) -> Result<PathBuf> {
    if path.exists() {
        fs::canonicalize(path).map_err(|e| Error::new(format!("路径无法规范化：{e}")))
    } else if path.is_absolute() {
        Ok(normalize_lexically(path))
    } else {
        let cwd = std::env::current_dir()?;
        Ok(normalize_lexically(&cwd.join(path)))
    }
}

fn normalize_lexically(path: &Path) -> PathBuf {
    let mut out = PathBuf::new();
    for comp in path.components() {
        match comp {
            Component::Prefix(p) => out.push(p.as_os_str()),
            Component::RootDir => out.push(comp.as_os_str()),
            Component::CurDir => {}
            Component::ParentDir => {
                out.pop();
            }
            Component::Normal(s) => out.push(s),
        }
    }
    out
}

pub fn is_under_root(root: &Path, candidate: &Path) -> bool {
    let root = trim_slash(root);
    let candidate = trim_slash(candidate);
    if path_eq(&root, &candidate) {
        return true;
    }
    let mut prefix = root.clone();
    prefix.push(std::path::MAIN_SEPARATOR.to_string());
    starts_with_path(&candidate, &prefix)
}

pub fn ensure_under_root(root: &Path, candidate: &Path, label: &str) -> Result<()> {
    if !is_under_root(root, candidate) {
        return Err(Error::new(format!("{label} 超出允许的 LabAPI 目录。")));
    }
    Ok(())
}

pub fn is_reparse_point(path: &Path) -> bool {
    match fs::symlink_metadata(path) {
        Ok(meta) => meta.file_type().is_symlink() || is_windows_reparse(&meta),
        Err(_) => false,
    }
}

#[cfg(windows)]
fn is_windows_reparse(meta: &fs::Metadata) -> bool {
    use std::os::windows::fs::MetadataExt;
    const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x400;
    meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
}

#[cfg(not(windows))]
fn is_windows_reparse(_meta: &fs::Metadata) -> bool {
    false
}

pub fn ensure_no_reparse_points(root: &Path, target: &Path) -> Result<()> {
    let root = full_path(root)?;
    let target = if target.exists() {
        full_path(target)?
    } else {
        normalize_lexically(target)
    };
    ensure_under_root(&root, &target, "目标路径")?;
    if root.exists() && is_reparse_point(&root) {
        return Err(Error::new("LabAPI 根目录是符号链接或重解析点，已拒绝写入。"));
    }
    let relative = target.strip_prefix(&root).unwrap_or(target.as_path());
    let mut current = root;
    for part in relative.components() {
        match part {
            Component::Normal(name) => {
                current.push(name);
                if current.exists() && is_reparse_point(&current) {
                    return Err(Error::new("路径上存在符号链接或重解析点，已拒绝写入。"));
                }
            }
            Component::CurDir => {}
            _ => return Err(Error::new("目标路径包含非法段。")),
        }
    }
    Ok(())
}

pub fn ensure_safe_file_name(name: &str) -> Result<()> {
    if !catalog::is_safe_asset_file_name(name) {
        return Err(Error::new("目标文件名不合法。"));
    }
    Ok(())
}

pub fn combine_under(root: &Path, parts: &[&str]) -> Result<PathBuf> {
    let mut current = full_path(root)?;
    for part in parts {
        if part.is_empty() || part.contains('\0') {
            return Err(Error::new("路径段为空或非法。"));
        }
        if part.contains("..") || part.contains('/') || part.contains('\\') || Path::new(part).is_absolute()
        {
            return Err(Error::new("路径段包含穿越字符。"));
        }
        current.push(part);
        ensure_under_root(root, &current, "拼接路径")?;
    }
    Ok(current)
}

fn trim_slash(path: &Path) -> PathBuf {
    let text = path.to_string_lossy();
    let trimmed = text.trim_end_matches(['/', '\\']);
    PathBuf::from(trimmed)
}

fn path_eq(a: &Path, b: &Path) -> bool {
    if cfg!(windows) {
        a.to_string_lossy().eq_ignore_ascii_case(&b.to_string_lossy())
    } else {
        a == b
    }
}

fn starts_with_path(path: &Path, prefix: &Path) -> bool {
    if cfg!(windows) {
        path.to_string_lossy()
            .to_ascii_lowercase()
            .starts_with(&prefix.to_string_lossy().to_ascii_lowercase())
    } else {
        path.starts_with(prefix)
    }
}
