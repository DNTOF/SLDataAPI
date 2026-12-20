// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0

use std::env;
use std::fs;
use std::io::Read;
use std::path::PathBuf;

fn main() {
    embed_windows_icon();
    embed_payload();
}

fn embed_windows_icon() {
    if env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows") {
        return;
    }
    let manifest = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let icon = manifest.join("../../assets/icons/setup.ico");
    println!("cargo:rerun-if-changed={}", icon.display());
    let mut res = winresource::WindowsResource::new();
    res.set_icon(icon.to_str().expect("icon path"));
    res.compile().expect("embed setup.ico");
}

fn embed_payload() {
    let manifest = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let zip = manifest.join("../../payload/payload.zip");
    let manifest_json = manifest.join("../../payload/manifest.json");
    println!("cargo:rerun-if-changed={}", zip.display());
    println!("cargo:rerun-if-changed={}", manifest_json.display());
    println!("cargo:rerun-if-env-changed=SLDATAAPI_ALLOW_CI_STUB");
    if !zip.is_file() {
        panic!(
            "离线安装器缺少完整 payload.zip。请先运行 python3 installer/prepare_payload.py，且不得使用旧正式发布核心。"
        );
    }
    refuse_stub_payload(&manifest_json);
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
        if data.len() <= 256 && env::var("SLDATAAPI_ALLOW_CI_STUB").ok().as_deref() != Some("1") {
            panic!("离线载荷中的 SLDataAPI.dll 是占位文件，正式安装包必须使用真实插件 DLL。");
        }
    }
    let out = PathBuf::from(env::var("OUT_DIR").unwrap()).join("payload.zip");
    fs::copy(&zip, &out).expect("copy payload.zip");
    println!("cargo:rustc-cfg=embedded_payload");
}

fn refuse_stub_payload(manifest_json: &PathBuf) {
    if env::var("SLDATAAPI_ALLOW_CI_STUB").ok().as_deref() == Some("1") {
        return;
    }
    if !manifest_json.is_file() {
        panic!("离线载荷缺少 manifest.json，正式安装包已拒绝生成。");
    }
    let text = fs::read_to_string(manifest_json).expect("read manifest.json");
    if text.contains("\"ci_stub\": true") || text.contains("\"stub\": true") {
        panic!("当前 payload 是 CI 占位载荷，不能用来生成正式离线安装包。");
    }
}
