// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::fs;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex};

use setup_core::catalog;
use setup_core::checksum;
use setup_core::config;
use setup_core::i18n::Lang;
use setup_core::install::{self, InstallRequest};
use setup_core::locate;
use setup_core::path_guard;
use setup_core::payload::OfflinePayloadSource;

fn fake_dll(marker: u8) -> Vec<u8> {
    let mut bytes = vec![0u8; 128];
    bytes[0] = b'M';
    bytes[1] = b'Z';
    bytes[2] = marker;
    bytes
}

fn create_labapi(root: &Path, scope: &str) -> PathBuf {
    let labapi = root.join(format!("LabAPI-{scope}"));
    for rel in [
        format!("plugins/{scope}"),
        "plugins/global".into(),
        format!("configs/{scope}"),
        "configs/global".into(),
        "dependencies/global".into(),
    ] {
        fs::create_dir_all(labapi.join(rel)).unwrap();
    }
    labapi
}

fn complete_stub_files() -> Vec<(&'static str, &'static str, Vec<u8>)> {
    vec![
        ("core", "SLDataAPI.dll", fake_dll(1)),
        ("danger", "modules/SLDataAPI.Module.DangerZone.dll", fake_dll(2)),
        ("replay", "modules/SLDataAPI.Module.Replay.dll", fake_dll(3)),
        ("map", "modules/SLDataAPI.Module.Map.dll", fake_dll(4)),
        ("displaykit", "modules/SLDataAPI.Module.DisplayKit.dll", fake_dll(5)),
        ("reports", "modules/SLDataAPI.Module.Reports.dll", fake_dll(6)),
        ("slplayer", "modules/SLDataAPI.Module.SlPlayer.dll", fake_dll(7)),
        ("webdav", "modules/SLDataAPI.Module.WebDav.dll", fake_dll(8)),
        ("echo", "EchoExpress.dll", fake_dll(9)),
        ("hitinf", "HitINF.dll", fake_dll(10)),
        ("harmony", "dependencies/0Harmony.dll", fake_dll(11)),
        ("newtonsoft", "dependencies/Newtonsoft.Json.dll", fake_dll(12)),
    ]
}

fn write_payload(dir: &Path, files: &[(&str, &str, Vec<u8>)]) {
    fs::create_dir_all(dir).unwrap();
    let mut merged = complete_stub_files();
    for (id, rel, bytes) in files {
        if let Some(slot) = merged.iter_mut().find(|item| item.0 == *id) {
            *slot = (*id, *rel, bytes.clone());
        }
    }
    let mut manifest = Vec::new();
    for (id, rel, bytes) in &merged {
        let path = dir.join(rel);
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent).unwrap();
        }
        fs::write(&path, bytes).unwrap();
        manifest.push(serde_json::json!({
            "id": id,
            "file": rel,
            "sha256": checksum::sha256_hex(bytes),
        }));
    }
    fs::write(
        dir.join("manifest.json"),
        serde_json::to_vec(&serde_json::json!({ "files": manifest })).unwrap(),
    )
    .unwrap();
}

#[test]
fn path_guards_reject_escape() {
    assert!(path_guard::is_safe_scope_name("global"));
    assert!(path_guard::is_safe_scope_name("7777"));
    assert!(!path_guard::is_safe_scope_name(".."));
    assert!(!path_guard::is_safe_scope_name("7777/../x"));
    assert!(!catalog::is_safe_asset_file_name("../SLDataAPI.dll"));
}

#[test]
fn offline_installs_core_module_and_hides_token() {
    let tmp = tempfile::tempdir().unwrap();
    let labapi = create_labapi(tmp.path(), "7777");
    let payload = tmp.path().join("payload");
    write_payload(
        &payload,
        &[
            ("core", "SLDataAPI.dll", fake_dll(1)),
            ("danger", "modules/SLDataAPI.Module.DangerZone.dll", fake_dll(2)),
            ("echo", "EchoExpress.dll", fake_dll(3)),
        ],
    );
    let layout = locate::resolve(Some(&labapi), Some("7777")).unwrap();
    let mut source = OfflinePayloadSource::load(Some(&payload), None).unwrap();
    let components = catalog::resolve_selection(&["danger".into(), "echo".into()]).unwrap();
    let result = install::install(
        &mut source,
        &InstallRequest {
            layout,
            components,
            force_overwrite: false,
            overwrite_config: false,
            lang: Lang::Zh,
        },
        |_| {},
    )
    .unwrap();
    assert!(labapi.join("plugins/7777/SLDataAPI.dll").is_file());
    assert!(labapi
        .join("plugins/7777/modules/SLDataAPI.Module.DangerZone.dll")
        .is_file());
    assert!(labapi.join("plugins/7777/EchoExpress.dll").is_file());
    assert!(labapi.join("dependencies/global/0Harmony.dll").is_file());
    assert!(labapi.join("dependencies/global/Newtonsoft.Json.dll").is_file());
    let yaml = fs::read_to_string(&result.config.config_path).unwrap();
    assert!(yaml.contains("verify_token:"));
    assert!(!yaml.contains("your_secret_token"));
    assert!(yaml.contains("danger_zone_enabled: false"));
    let token = fs::read_to_string(&result.config.token_file_path).unwrap();
    let token = token.trim();
    assert!(config::is_acceptable_verify_token(token));
    let checklist = result.checklist.join("\n");
    assert!(!checklist.contains(token));
    assert!(checklist.contains("重启"));
}

#[test]
fn modules_install_beside_core_when_existing_layout_uses_plugin_dir() {
    let tmp = tempfile::tempdir().unwrap();
    let labapi = create_labapi(tmp.path(), "7777");
    fs::write(
        labapi.join("plugins/7777/SLDataAPI.Module.DangerZone.dll"),
        fake_dll(9),
    )
    .unwrap();
    let payload = tmp.path().join("payload");
    write_payload(
        &payload,
        &[
            ("core", "SLDataAPI.dll", fake_dll(1)),
            ("map", "modules/SLDataAPI.Module.Map.dll", fake_dll(4)),
        ],
    );
    let layout = locate::resolve(Some(&labapi), Some("7777")).unwrap();
    let mut source = OfflinePayloadSource::load(Some(&payload), None).unwrap();
    install::install(
        &mut source,
        &InstallRequest {
            layout,
            components: catalog::resolve_selection(&["map".into()]).unwrap(),
            force_overwrite: false,
            overwrite_config: false,
            lang: Lang::Zh,
        },
        |_| {},
    )
    .unwrap();
    assert!(labapi.join("plugins/7777/SLDataAPI.Module.Map.dll").is_file());
    assert!(!labapi.join("plugins/7777/modules/SLDataAPI.Module.Map.dll").is_file());
}

#[test]
fn offline_checksum_mismatch_does_not_write() {
    let tmp = tempfile::tempdir().unwrap();
    let labapi = create_labapi(tmp.path(), "global");
    let payload = tmp.path().join("payload");
    write_payload(&payload, &[("core", "SLDataAPI.dll", fake_dll(1))]);
    fs::write(payload.join("SLDataAPI.dll"), fake_dll(99)).unwrap();
    let layout = locate::resolve(Some(&labapi), Some("global")).unwrap();
    let mut source = OfflinePayloadSource::load(Some(&payload), None).unwrap();
    let err = install::install(
        &mut source,
        &InstallRequest {
            layout,
            components: catalog::resolve_selection(&[]).unwrap(),
            force_overwrite: false,
            overwrite_config: false,
            lang: Lang::Zh,
        },
        |_| {},
    )
    .unwrap_err();
    assert!(err.message().contains("SHA-256"));
    assert!(!labapi.join("plugins/global/SLDataAPI.dll").is_file());
}

#[test]
fn symlink_plugin_dir_is_rejected() {
    if cfg!(windows) {
        return;
    }
    let tmp = tempfile::tempdir().unwrap();
    let labapi = tmp.path().join("LabAPI-link");
    fs::create_dir_all(labapi.join("configs/global")).unwrap();
    fs::create_dir_all(labapi.join("plugins")).unwrap();
    let outside = tmp.path().join("outside");
    fs::create_dir_all(&outside).unwrap();
    std::os::unix::fs::symlink(&outside, labapi.join("plugins/global")).unwrap();
    let payload = tmp.path().join("payload");
    write_payload(&payload, &[("core", "SLDataAPI.dll", fake_dll(1))]);
    let layout = locate::resolve(Some(&labapi), Some("global")).unwrap();
    let mut source = OfflinePayloadSource::load(Some(&payload), None).unwrap();
    let err = install::install(
        &mut source,
        &InstallRequest {
            layout,
            components: catalog::resolve_selection(&[]).unwrap(),
            force_overwrite: false,
            overwrite_config: false,
            lang: Lang::Zh,
        },
        |_| {},
    );
    assert!(err.is_err());
    assert!(fs::read_dir(&outside).unwrap().next().is_none());
}

#[test]
fn relative_labapi_path_is_rejected() {
    let err = locate::resolve(Some(Path::new("LabAPI")), Some("global")).unwrap_err();
    assert!(err.message().contains("绝对路径"));
}

#[test]
fn existing_dependency_is_kept_unless_overwrite() {
    let tmp = tempfile::tempdir().unwrap();
    let labapi = create_labapi(tmp.path(), "global");
    let existing = fake_dll(77);
    fs::write(labapi.join("dependencies/global/0Harmony.dll"), &existing).unwrap();
    let payload = tmp.path().join("payload");
    write_payload(&payload, &[("core", "SLDataAPI.dll", fake_dll(1))]);
    let layout = locate::resolve(Some(&labapi), Some("global")).unwrap();
    let mut source = OfflinePayloadSource::load(Some(&payload), None).unwrap();
    install::install(
        &mut source,
        &InstallRequest {
            layout,
            components: catalog::resolve_selection(&[]).unwrap(),
            force_overwrite: false,
            overwrite_config: false,
            lang: Lang::Zh,
        },
        |_| {},
    )
    .unwrap();
    assert_eq!(
        fs::read(labapi.join("dependencies/global/0Harmony.dll")).unwrap(),
        existing
    );
    assert_eq!(
        fs::read(labapi.join("dependencies/global/Newtonsoft.Json.dll")).unwrap(),
        fake_dll(12)
    );
}

#[allow(dead_code)]
fn _keep_mutex() {
    let _ = Arc::new(Mutex::new(()));
}
