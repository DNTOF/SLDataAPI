// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use crate::error::{Error, Result};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Edition {
    Offline,
    Online,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ComponentKind {
    Core,
    Module,
    Companion,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Destination {
    PluginDir,
    ModulesDir,
}

#[derive(Debug, Clone, Copy)]
pub struct Component {
    pub id: &'static str,
    pub display_zh: &'static str,
    pub display_en: &'static str,
    pub kind: ComponentKind,
    pub file_name: &'static str,
    pub asset_prefix: &'static str,
    pub repo: &'static str,
    pub destination: Destination,
}

pub const CORE_REPO: &str = "DNTOF/SLDataAPI";

pub const ALL: &[Component] = &[
    Component {
        id: "core",
        display_zh: "SLDataAPI 核心",
        display_en: "SLDataAPI core",
        kind: ComponentKind::Core,
        file_name: "SLDataAPI.dll",
        asset_prefix: "SLDataAPI",
        repo: CORE_REPO,
        destination: Destination::PluginDir,
    },
    module("danger", "DangerZone 危险区", "DangerZone", "SLDataAPI.Module.DangerZone"),
    module("replay", "Replay 回合回放", "Replay", "SLDataAPI.Module.Replay"),
    module("map", "Map 地图", "Map", "SLDataAPI.Module.Map"),
    module("displaykit", "DisplayKit 屏幕 UI", "DisplayKit", "SLDataAPI.Module.DisplayKit"),
    module("reports", "Reports 举报", "Reports", "SLDataAPI.Module.Reports"),
    module("slplayer", "SlPlayer", "SlPlayer", "SLDataAPI.Module.SlPlayer"),
    module("webdav", "WebDav 上传", "WebDav", "SLDataAPI.Module.WebDav"),
    companion("echo", "EchoExpress 语音/录音", "EchoExpress", "EchoExpress.dll", "EchoExpress", "DNTOF/EchoExpress"),
    companion("hitinf", "HitINF 命中统计", "HitINF", "HitINF.dll", "HitINF", "DNTOF/HitINF"),
];

const fn module(
    id: &'static str,
    zh: &'static str,
    en: &'static str,
    assembly: &'static str,
) -> Component {
    Component {
        id,
        display_zh: zh,
        display_en: en,
        kind: ComponentKind::Module,
        file_name: assembly_dll(assembly),
        asset_prefix: assembly,
        repo: CORE_REPO,
        destination: Destination::ModulesDir,
    }
}

const fn companion(
    id: &'static str,
    zh: &'static str,
    en: &'static str,
    file: &'static str,
    prefix: &'static str,
    repo: &'static str,
) -> Component {
    Component {
        id,
        display_zh: zh,
        display_en: en,
        kind: ComponentKind::Companion,
        file_name: file,
        asset_prefix: prefix,
        repo,
        destination: Destination::PluginDir,
    }
}

const fn assembly_dll(assembly: &'static str) -> &'static str {
    match assembly.as_bytes() {
        b"SLDataAPI.Module.DangerZone" => "SLDataAPI.Module.DangerZone.dll",
        b"SLDataAPI.Module.Replay" => "SLDataAPI.Module.Replay.dll",
        b"SLDataAPI.Module.Map" => "SLDataAPI.Module.Map.dll",
        b"SLDataAPI.Module.DisplayKit" => "SLDataAPI.Module.DisplayKit.dll",
        b"SLDataAPI.Module.Reports" => "SLDataAPI.Module.Reports.dll",
        b"SLDataAPI.Module.SlPlayer" => "SLDataAPI.Module.SlPlayer.dll",
        b"SLDataAPI.Module.WebDav" => "SLDataAPI.Module.WebDav.dll",
        _ => "unknown.dll",
    }
}

pub fn find(id: &str) -> Option<&'static Component> {
    ALL.iter().find(|c| c.id.eq_ignore_ascii_case(id))
}

pub fn resolve_selection(ids: &[String]) -> Result<Vec<&'static Component>> {
    let mut selected: Vec<&'static Component> = vec![&ALL[0]];
    for raw in ids {
        let id = raw.trim();
        if id.is_empty() || id.eq_ignore_ascii_case("core") {
            continue;
        }
        if id.eq_ignore_ascii_case("all") {
            return Ok(ALL.iter().collect());
        }
        let found = find(id).ok_or_else(|| Error::new(format!("未知组件：{id}")))?;
        if !selected.iter().any(|c| c.id == found.id) {
            selected.push(found);
        }
    }
    Ok(selected)
}

pub fn is_safe_asset_file_name(name: &str) -> bool {
    if name.is_empty() || name.len() > 255 {
        return false;
    }
    if name.contains('/') || name.contains('\\') || name.contains(':') || name.contains("..") {
        return false;
    }
    if name.chars().any(|c| c.is_control()) {
        return false;
    }
    std::path::Path::new(name)
        .file_name()
        .and_then(|n| n.to_str())
        == Some(name)
}

pub fn looks_like_pe_dll(data: &[u8]) -> bool {
    data.len() >= 64 && data[0] == b'M' && data[1] == b'Z'
}
