// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::fs;
use std::path::{Path, PathBuf};

use crate::error::{Error, Result};
use crate::locate::LabApiLayout;
use crate::path_guard;

pub const TOKEN_FILE_NAME: &str = "verify_token.once";
pub const CONFIG_FILE_NAME: &str = "config.yml";

#[derive(Debug, Clone)]
pub struct ConfigBootstrapResult {
    pub wrote_config: bool,
    pub wrote_token_file: bool,
    pub config_path: PathBuf,
    pub token_file_path: PathBuf,
    pub config_already_existed: bool,
}

pub fn prepare(layout: &LabApiLayout, overwrite_existing: bool) -> Result<ConfigBootstrapResult> {
    fs::create_dir_all(&layout.plugin_config_dir)?;
    path_guard::ensure_no_reparse_points(&layout.labapi_root, &layout.plugin_config_dir)?;
    let config_path = path_guard::combine_under(
        &layout.labapi_root,
        &["configs", &layout.scope, "SLDataAPI", CONFIG_FILE_NAME],
    )?;
    let token_path = path_guard::combine_under(
        &layout.labapi_root,
        &["configs", &layout.scope, "SLDataAPI", TOKEN_FILE_NAME],
    )?;
    let existed = config_path.is_file();
    if existed && path_guard::is_reparse_point(&config_path) {
        return Err(Error::new("现有 config.yml 是符号链接，已拒绝改写。"));
    }
    if existed && !overwrite_existing {
        return Ok(ConfigBootstrapResult {
            wrote_config: false,
            wrote_token_file: false,
            config_path,
            token_file_path: token_path,
            config_already_existed: true,
        });
    }
    let token = generate_verify_token()?;
    let yaml = build_initial_yaml(&token);
    write_restricted_file(&layout.labapi_root, &config_path, yaml.as_bytes())?;
    write_restricted_file(
        &layout.labapi_root,
        &token_path,
        format!("{token}\n").as_bytes(),
    )?;
    Ok(ConfigBootstrapResult {
        wrote_config: true,
        wrote_token_file: true,
        config_path,
        token_file_path: token_path,
        config_already_existed: existed,
    })
}

pub fn generate_verify_token() -> Result<String> {
    const UPPER: &[u8] = b"ABCDEFGHJKLMNPQRSTUVWXYZ";
    const LOWER: &[u8] = b"abcdefghijkmnopqrstuvwxyz";
    const DIGITS: &[u8] = b"23456789";
    const SPECIAL: &[u8] = b"!@#$%^&*-_=+";
    let all: Vec<u8> = [UPPER, LOWER, DIGITS, SPECIAL].concat();
    let mut chars = vec![0u8; 24];
    chars[0] = UPPER[rand_index(UPPER.len())?];
    chars[1] = LOWER[rand_index(LOWER.len())?];
    chars[2] = DIGITS[rand_index(DIGITS.len())?];
    chars[3] = SPECIAL[rand_index(SPECIAL.len())?];
    for slot in chars.iter_mut().skip(4) {
        *slot = all[rand_index(all.len())?];
    }
    for i in (1..chars.len()).rev() {
        let j = rand_index(i + 1)?;
        chars.swap(i, j);
    }
    Ok(String::from_utf8(chars).unwrap_or_default())
}

pub fn is_acceptable_verify_token(token: &str) -> bool {
    let trimmed = token.trim();
    if trimmed.len() < 8 || trimmed == "your_secret_token" {
        return false;
    }
    let mut upper = false;
    let mut lower = false;
    let mut digit = false;
    let mut special = false;
    for c in trimmed.chars() {
        if c.is_ascii_uppercase() {
            upper = true;
        } else if c.is_ascii_lowercase() {
            lower = true;
        } else if c.is_ascii_digit() {
            digit = true;
        } else {
            special = true;
        }
    }
    upper && lower && digit && special
}

fn rand_index(len: usize) -> Result<usize> {
    let mut buf = [0u8; 8];
    getrandom::getrandom(&mut buf).map_err(|e| Error::new(format!("无法生成随机口令：{e}")))?;
    Ok((u64::from_le_bytes(buf) as usize) % len)
}

fn build_initial_yaml(token: &str) -> String {
    format!(
        "# SLDataAPI 初始配置。由安装器生成。\n\
         # 危险区、控制面、语音默认关闭。请在本机阅读 verify_token.once 后删除该文件。\n\
         debug: false\n\
         developer_mode: false\n\
         language: \"zh-CN\"\n\
         verify_token: \"{}\"\n\
         http_port: 8081\n\
         tls_mode: optional\n\
         control_enabled: false\n\
         control_transport: http\n\
         voice_enabled: false\n\
         voice_port: 8082\n\
         voice_record_enabled: false\n\
         round_replay: false\n\
         report_enabled: false\n\
         danger_zone_enabled: false\n\
         danger_files_enabled: false\n\
         danger_terminal_enabled: false\n\
         danger_recordings_enabled: false\n\
         danger_plugins_enabled: false\n\
         danger_replays_enabled: false\n",
        escape_yaml(token)
    )
}

fn escape_yaml(value: &str) -> String {
    value.replace('\\', "\\\\").replace('"', "\\\"")
}

pub fn write_restricted_file(labapi_root: &Path, path: &Path, bytes: &[u8]) -> Result<()> {
    path_guard::ensure_no_reparse_points(labapi_root, path)?;
    if let Some(dir) = path.parent() {
        fs::create_dir_all(dir)?;
        path_guard::ensure_no_reparse_points(labapi_root, dir)?;
    }
    let tmp = path.with_extension(format!(
        "{}.tmp",
        path.extension().and_then(|s| s.to_str()).unwrap_or("dat")
    ));
    path_guard::ensure_no_reparse_points(labapi_root, &tmp)?;
    fs::write(&tmp, bytes)?;
    restrict_file(&tmp);
    if path.exists() {
        if path_guard::is_reparse_point(path) {
            let _ = fs::remove_file(&tmp);
            return Err(Error::new("目标文件是符号链接，已拒绝覆盖。"));
        }
        fs::rename(&tmp, path)?;
    } else {
        fs::rename(&tmp, path)?;
    }
    restrict_file(path);
    Ok(())
}

fn restrict_file(path: &Path) {
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        let _ = fs::set_permissions(path, fs::Permissions::from_mode(0o600));
    }
    let _ = path;
}
