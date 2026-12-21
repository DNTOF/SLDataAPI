// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use sha2::{Digest, Sha256};

use crate::error::{Error, Result};

pub fn sha256_hex(data: &[u8]) -> String {
    hex::encode(Sha256::digest(data))
}

pub fn sha256_file(path: &std::path::Path) -> Result<String> {
    let data = std::fs::read(path)?;
    Ok(sha256_hex(&data))
}

pub fn parse_sha256(text: &str) -> Option<String> {
    let trimmed = text.trim().trim_start_matches('\u{feff}');
    let trimmed = trimmed
        .strip_prefix("sha256:")
        .or_else(|| trimmed.strip_prefix("SHA256:"))
        .unwrap_or(trimmed)
        .trim();
    let token = trimmed.split_whitespace().next().unwrap_or("");
    if token.len() != 64 || !token.bytes().all(|b| b.is_ascii_hexdigit()) {
        return None;
    }
    Some(token.to_ascii_lowercase())
}

pub fn equals_hex(left: &str, right: &str) -> bool {
    match (parse_sha256(left), parse_sha256(right)) {
        (Some(a), Some(b)) => {
            let ab = a.as_bytes();
            let bb = b.as_bytes();
            if ab.len() != bb.len() {
                return false;
            }
            let mut diff = 0u8;
            for i in 0..ab.len() {
                diff |= ab[i] ^ bb[i];
            }
            diff == 0
        }
        _ => false,
    }
}

pub fn require_match(data: &[u8], expected: &str, label: &str) -> Result<String> {
    let actual = sha256_hex(data);
    if !equals_hex(&actual, expected) {
        return Err(Error::new(format!(
            "SHA-256 校验失败，已拒绝安装：{label}"
        )));
    }
    Ok(actual)
}
