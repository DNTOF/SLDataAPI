// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0

use std::env;
use std::fs;
use std::io::Read;
use std::path::PathBuf;

fn main() {
    let manifest = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let zip = manifest.join("../../payload/payload.zip");
    println!("cargo:rerun-if-changed={}", zip.display());
    if !zip.is_file() {
        panic!(
            "离线安装器缺少完整 payload.zip。请先运行 python3 installer/prepare_payload.py，且不得使用旧正式发布核心。"
        );
    }
    let file = fs::File::open(&zip).expect("open payload.zip");
    let mut archive = zip::ZipArchive::new(file).expect("read payload.zip");
    let mut names = Vec::new();
    for i in 0..archive.len() {
        let entry = archive.by_index(i).expect("payload entry");
        names.push(entry.name().replace('\\', "/"));
    }
    let required = [
        "SLDataAPI.dll",
        "modules/SLDataAPI.Module.DangerZone.dll",
        "modules/SLDataAPI.Module.Replay.dll",
        "modules/SLDataAPI.Module.Map.dll",
        "modules/SLDataAPI.Module.DisplayKit.dll",
        "modules/SLDataAPI.Module.Reports.dll",
        "modules/SLDataAPI.Module.SlPlayer.dll",
        "modules/SLDataAPI.Module.WebDav.dll",
        "EchoExpress.dll",
        "HitINF.dll",
        "dependencies/0Harmony.dll",
        "dependencies/Newtonsoft.Json.dll",
        "manifest.json",
    ];
    for name in required {
        if !names.iter().any(|n| n == name) {
            panic!("离线载荷缺少 {name}，已拒绝生成不完整的离线安装器。");
        }
    }
    if let Ok(mut core) = archive.by_name("SLDataAPI.dll") {
        let mut data = Vec::new();
        core.read_to_end(&mut data).expect("read core");
        if data.len() == 973312 {
            panic!("离线载荷中的 SLDataAPI.dll 是旧正式发布核心，已拒绝打包。");
        }
    }
    let out = PathBuf::from(env::var("OUT_DIR").unwrap()).join("payload.zip");
    fs::copy(&zip, &out).expect("copy payload.zip");
    println!("cargo:rustc-cfg=embedded_payload");
}
