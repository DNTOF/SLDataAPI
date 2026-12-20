// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0

use std::env;
use std::fs;
use std::path::PathBuf;

fn main() {
    let manifest = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let zip = manifest.join("../../payload/payload.zip");
    println!("cargo:rerun-if-changed={}", zip.display());
    let out = PathBuf::from(env::var("OUT_DIR").unwrap()).join("payload.zip");
    if zip.is_file() {
        fs::copy(&zip, &out).expect("copy payload.zip");
        println!("cargo:rustc-cfg=embedded_payload");
    }
}
