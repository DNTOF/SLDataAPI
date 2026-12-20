// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0

use std::env;
use std::fs;
use std::path::PathBuf;

fn main() {
    let manifest = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let payload_manifest = manifest.join("../../payload/manifest.json");
    println!("cargo:rerun-if-changed={}", payload_manifest.display());
    let Ok(text) = fs::read_to_string(&payload_manifest) else {
        return;
    };
    let Ok(doc) = serde_json::from_str::<serde_json::Value>(&text) else {
        return;
    };
    let mut entries = Vec::new();
    if let Some(files) = doc.get("files").and_then(|v| v.as_array()) {
        for file in files {
            let id = file.get("id").and_then(|v| v.as_str()).unwrap_or("");
            let sha = file.get("sha256").and_then(|v| v.as_str()).unwrap_or("");
            if !id.is_empty() && sha.len() == 64 {
                entries.push(format!("{id}={sha}"));
            }
        }
    }
    if !entries.is_empty() {
        println!("cargo:rustc-env=SLDATAAPI_CURRENT_SHA256={}", entries.join(";"));
    }
}
