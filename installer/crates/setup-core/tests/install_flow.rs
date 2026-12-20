// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::fs;
use std::io::{Read, Write};
use std::net::TcpListener;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex};
use std::thread;

use setup_core::catalog;
use setup_core::checksum;
use setup_core::config;
use setup_core::http::SafeHttp;
use setup_core::i18n::Lang;
use setup_core::install::{self, InstallRequest};
use setup_core::locate;
use setup_core::path_guard;
use setup_core::payload::{OfflinePayloadSource, OnlinePayloadSource, PayloadSource};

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
    let http = SafeHttp::new(false);
    assert!(http.validate_url("https://evil.example/a.dll").is_err());
    assert!(http
        .validate_url("http://github.com/DNTOF/SLDataAPI/releases/download/v1/a.dll")
        .is_err());
    assert!(http
        .validate_url("https://github.com/DNTOF/SLDataAPI/releases/download/v1/SLDataAPI.dll")
        .is_ok());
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
            prefer15: true,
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
            prefer15: true,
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
            prefer15: true,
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

struct Loopback {
    base: String,
    _handle: thread::JoinHandle<()>,
}

fn start_loopback(core: Vec<u8>, danger: Vec<u8>, mismatch: bool, omit_digest: bool) -> Loopback {
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let addr = listener.local_addr().unwrap();
    let base = format!("http://127.0.0.1:{}", addr.port());
    let core_hash = if mismatch {
        "0".repeat(64)
    } else {
        checksum::sha256_hex(&core)
    };
    let danger_hash = checksum::sha256_hex(&danger);
    let harmony = fake_dll(51);
    let newtonsoft = fake_dll(52);
    let harmony_hash = checksum::sha256_hex(&harmony);
    let newtonsoft_hash = checksum::sha256_hex(&newtonsoft);
    let base_clone = base.clone();
    let handle = thread::spawn(move || {
        for stream in listener.incoming().take(48) {
            let mut stream = stream.unwrap();
            let mut buf = [0u8; 2048];
            let n = stream.read(&mut buf).unwrap_or(0);
            let req = String::from_utf8_lossy(&buf[..n]);
            let path = req.split_whitespace().nth(1).unwrap_or("/");
            let (status, ctype, body) = if path == "/repos/DNTOF/SLDataAPI/releases/latest" {
                let digest = if omit_digest {
                    String::new()
                } else {
                    format!(",\"digest\":\"sha256:{core_hash}\"")
                };
                let json = format!(
                    "{{\"tag_name\":\"test-release\",\"assets\":[{{\"name\":\"SLDataAPI.dll\",\"browser_download_url\":\"{base_clone}/files/SLDataAPI.dll\",\"size\":{}{digest}}},{{\"name\":\"SLDataAPI.Module.DangerZone.dll\",\"browser_download_url\":\"{base_clone}/files/SLDataAPI.Module.DangerZone.dll\",\"size\":{},\"digest\":\"sha256:{danger_hash}\"}}]}}",
                    core.len(),
                    danger.len()
                );
                ("200 OK", "application/json", json.into_bytes())
            } else if path == "/files/SLDataAPI.dll" {
                ("200 OK", "application/octet-stream", core.clone())
            } else if path == "/files/SLDataAPI.Module.DangerZone.dll" {
                ("200 OK", "application/octet-stream", danger.clone())
            } else if path == "/files/0Harmony.dll" {
                ("200 OK", "application/octet-stream", harmony.clone())
            } else if path == "/files/0Harmony.dll.sha256" {
                ("200 OK", "text/plain", harmony_hash.clone().into_bytes())
            } else if path == "/files/Newtonsoft.Json.dll" {
                ("200 OK", "application/octet-stream", newtonsoft.clone())
            } else if path == "/files/Newtonsoft.Json.dll.sha256" {
                ("200 OK", "text/plain", newtonsoft_hash.clone().into_bytes())
            } else {
                ("404 Not Found", "text/plain", b"missing".to_vec())
            };
            let header = format!(
                "HTTP/1.1 {status}\r\nContent-Type: {ctype}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                body.len()
            );
            let _ = stream.write_all(header.as_bytes());
            let _ = stream.write_all(&body);
        }
    });
    Loopback {
        base,
        _handle: handle,
    }
}

#[test]
fn online_verifies_then_installs() {
    let tmp = tempfile::tempdir().unwrap();
    let labapi = create_labapi(tmp.path(), "7777");
    let core = fake_dll(21);
    let danger = fake_dll(22);
    let server = start_loopback(core.clone(), danger.clone(), false, false);
    std::env::set_var("SLDATAAPI_SETUP_TEST_API_BASE", &server.base);
    let http = SafeHttp::new(true);
    let mut source = OnlinePayloadSource::new(http, None, Some(server.base.clone()), None).unwrap();
    let layout = locate::resolve(Some(&labapi), Some("7777")).unwrap();
    install::install(
        &mut source,
        &InstallRequest {
            layout,
            components: catalog::resolve_selection(&["danger".into()]).unwrap(),
            prefer15: true,
            force_overwrite: false,
            overwrite_config: false,
            lang: Lang::Zh,
        },
        |_| {},
    )
    .unwrap();
    assert_eq!(
        fs::read(labapi.join("plugins/7777/SLDataAPI.dll")).unwrap(),
        core
    );
    assert!(labapi.join("dependencies/global/0Harmony.dll").is_file());
    assert!(labapi.join("dependencies/global/Newtonsoft.Json.dll").is_file());
    std::env::remove_var("SLDATAAPI_SETUP_TEST_API_BASE");
}

#[test]
fn online_checksum_mismatch_refuses_write() {
    let tmp = tempfile::tempdir().unwrap();
    let labapi = create_labapi(tmp.path(), "global");
    let server = start_loopback(fake_dll(31), fake_dll(32), true, false);
    let http = SafeHttp::new(true);
    let mut source = OnlinePayloadSource::new(http, None, Some(server.base.clone()), None).unwrap();
    let layout = locate::resolve(Some(&labapi), Some("global")).unwrap();
    let err = install::install(
        &mut source,
        &InstallRequest {
            layout,
            components: catalog::resolve_selection(&[]).unwrap(),
            prefer15: true,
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
fn online_missing_checksum_refuses_write() {
    let tmp = tempfile::tempdir().unwrap();
    let labapi = create_labapi(tmp.path(), "global");
    let server = start_loopback(fake_dll(41), fake_dll(42), false, true);
    let http = SafeHttp::new(true);
    let mut source = OnlinePayloadSource::new(http, None, Some(server.base.clone()), None).unwrap();
    let layout = locate::resolve(Some(&labapi), Some("global")).unwrap();
    let err = install::install(
        &mut source,
        &InstallRequest {
            layout,
            components: catalog::resolve_selection(&[]).unwrap(),
            prefer15: true,
            force_overwrite: false,
            overwrite_config: false,
            lang: Lang::Zh,
        },
        |_| {},
    )
    .unwrap_err();
    assert!(err.message().contains("SHA-256"));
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
            prefer15: true,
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
            prefer15: true,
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

#[test]
#[ignore]
fn online_fetches_pinned_dependencies() {
    let http = SafeHttp::new(false);
    let mut source = OnlinePayloadSource::new(http, None, None, None).unwrap();
    let harmony = source.get_dependency(&catalog::DEPENDENCIES[0]).unwrap();
    let newtonsoft = source.get_dependency(&catalog::DEPENDENCIES[1]).unwrap();
    assert_eq!(
        harmony.sha256,
        "c2a8340bb738ee91125763c208d84995ee291dc22465b90a70e20d83ded71e15"
    );
    assert_eq!(
        newtonsoft.sha256,
        "e1e27af7b07eeedf5ce71a9255f0422816a6fc5849a483c6714e1b472044fa9d"
    );
}

#[allow(dead_code)]
fn _keep_mutex() {
    let _ = Arc::new(Mutex::new(()));
}
