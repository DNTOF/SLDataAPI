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
    pub detail_zh: &'static str,
    pub detail_en: &'static str,
    pub kind: ComponentKind,
    pub file_name: &'static str,
    pub asset_prefix: &'static str,
    pub repo: &'static str,
    pub destination: Destination,
}

#[derive(Debug, Clone, Copy)]
pub struct Dependency {
    pub id: &'static str,
    pub display_zh: &'static str,
    pub display_en: &'static str,
    pub file_name: &'static str,
}

pub const CORE_REPO: &str = "DNTOF/SLDataAPI";

pub const ALL: &[Component] = &[
    Component {
        id: "core",
        display_zh: "SLDataAPI 核心",
        display_en: "SLDataAPI core",
        detail_zh: "核心始终安装。它负责查看人数、回合和玩家，并在打开控制后接受远程管理。没有核心，下面的模块都无法工作。",
        detail_en: "The core is always installed. It reports player count, round state, and players, and accepts remote control after you enable it. The modules below need the core.",
        kind: ComponentKind::Core,
        file_name: "SLDataAPI.dll",
        asset_prefix: "SLDataAPI",
        repo: CORE_REPO,
        destination: Destination::PluginDir,
    },
    module(
        "danger",
        "DangerZone 危险区",
        "DangerZone",
        "SLDataAPI.Module.DangerZone",
        "给管理员做高风险操作：远程改服务器文件、开远程终端、读取录音和回放、远程装卸插件。这些能力默认关闭。只查人数、看回合的话，通常不用装。",
        "High-risk admin actions: remote files, a remote terminal, reading recordings and replays, and installing plugins. These stay off by default. A typical status-only setup does not need this.",
    ),
    module(
        "replay",
        "Replay 回合回放",
        "Replay",
        "SLDataAPI.Module.Replay",
        "记录每一局里玩家怎么走动，方便事后回看。安装器写出的初始配置会先关掉录制，装上模块也不会自动开始录。回看还要另外打开危险区。只看当前对局的话，可以不装。",
        "Records how players moved during a round so you can review it later. The initial config leaves recording off, so installing the module does not start recording. Review also needs the danger zone. Skip it if you only watch the current round.",
    ),
    module(
        "map",
        "Map 地图",
        "Map",
        "SLDataAPI.Module.Map",
        "采集当前地图的房间布局，并支持导出地图、查看种子、控制部分设施。要做网页地图或远程看地图时再装。只查人数可以不装。",
        "Captures the current room layout, and can export the map, show the seed, and control some facility objects. Install it for a web map or remote map view. Skip it if you only query player count.",
    ),
    module(
        "displaykit",
        "DisplayKit 屏幕 UI",
        "DisplayKit",
        "SLDataAPI.Module.DisplayKit",
        "让管理员通过接口在玩家屏幕上显示文字或画面。这用到 SCP:SL 15.0 的屏幕显示能力。不需要在游戏里弹出自定义提示的话，可以不装。",
        "Lets an admin show text or panels on a player's screen through the API. This uses the SCP:SL 15.0 on-screen display. Skip it if you do not need custom in-game prompts.",
    ),
    module(
        "reports",
        "Reports 举报",
        "Reports",
        "SLDataAPI.Module.Reports",
        "让玩家在游戏里提交举报，管理员再通过接口查看和处理。初始配置默认关闭。服务器不需要游戏内举报的话，可以不装。",
        "Lets players submit reports in game, and lets an admin read and handle them through the API. The initial config leaves this off. Skip it if the server does not need in-game reports.",
    ),
    module(
        "slplayer",
        "SlPlayer",
        "SlPlayer",
        "SLDataAPI.Module.SlPlayer",
        "用来远程控制服务器上的 SLPlayer 音乐播放。服务器没装 SLPlayer、也不打算远程点歌的话，不用装。",
        "Remotely controls SLPlayer music on the server. Skip it if SLPlayer is not installed and you will not queue music remotely.",
    ),
    module(
        "webdav",
        "WebDav 上传",
        "WebDav",
        "SLDataAPI.Module.WebDav",
        "把录音等文件自动上传到你自己的网盘。需要先在配置里打开并填写地址。不往外上传文件的话，可以不装。",
        "Uploads recordings and similar files to your own WebDAV storage. Turn it on in config and set the address first. Skip it if you will not upload files.",
    ),
    companion(
        "echo",
        "EchoExpress 语音/录音",
        "EchoExpress",
        "EchoExpress.dll",
        "EchoExpress",
        "DNTOF/EchoExpress",
        "独立的语音插件，把游戏语音转到单独端口，也可以按局录音。装上后还要在它自己的配置里设置访问口令。不需要语音转发或录音的话，可以不装。",
        "A separate voice plugin that forwards game voice on its own port and can record each round. After install, set its access token in its own config. Skip it if you do not need voice forwarding or recording.",
    ),
    companion(
        "hitinf",
        "HitINF 命中统计",
        "HitINF",
        "HitINF.dll",
        "HitINF",
        "DNTOF/HitINF",
        "独立插件，把枪击命中细分到头部、胸口、四肢等部位并做统计。它需要依赖目录里的 0Harmony.dll。不关心命中部位统计的话，可以不装。",
        "A separate plugin that splits gun hits into head, chest, limbs, and other body areas and keeps stats. It needs 0Harmony.dll in the dependencies folder. Skip it if you do not need hit-location stats.",
    ),
];

pub const DEPENDENCIES: &[Dependency] = &[
    Dependency {
        id: "harmony",
        display_zh: "Harmony 依赖",
        display_en: "Harmony dependency",
        file_name: "0Harmony.dll",
    },
    Dependency {
        id: "newtonsoft",
        display_zh: "Newtonsoft.Json 依赖",
        display_en: "Newtonsoft.Json dependency",
        file_name: "Newtonsoft.Json.dll",
    },
];

const fn module(
    id: &'static str,
    zh: &'static str,
    en: &'static str,
    assembly: &'static str,
    detail_zh: &'static str,
    detail_en: &'static str,
) -> Component {
    Component {
        id,
        display_zh: zh,
        display_en: en,
        detail_zh,
        detail_en,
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
    detail_zh: &'static str,
    detail_en: &'static str,
) -> Component {
    Component {
        id,
        display_zh: zh,
        display_en: en,
        detail_zh,
        detail_en,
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
