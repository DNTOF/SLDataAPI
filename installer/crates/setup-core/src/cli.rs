// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::path::PathBuf;

use crate::catalog::{self, Edition};
use crate::error::{Error, Result};
use crate::i18n::Lang;
use crate::install::{self, InstallRequest};
use crate::locate;
use crate::payload::{OfflinePayloadSource, PayloadSource};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum UiMode {
    Auto,
    Gui,
    Tui,
}

#[derive(Debug, Clone)]
pub struct CliOptions {
    pub help: bool,
    pub yes: bool,
    pub force: bool,
    pub overwrite_config: bool,
    pub labapi: Option<PathBuf>,
    pub scope: Option<String>,
    pub payload: Option<PathBuf>,
    pub components: Vec<String>,
    pub ui: UiMode,
    pub lang: Lang,
}

impl CliOptions {
    pub fn parse(args: &[String]) -> Result<Self> {
        let mut help = false;
        let mut yes = false;
        let mut force = false;
        let mut overwrite = false;
        let mut labapi = None;
        let mut scope = None;
        let mut payload = None;
        let mut components = Vec::new();
        let mut ui = UiMode::Auto;
        let mut lang = Lang::Zh;
        let mut i = 0;
        while i < args.len() {
            let a = args[i].as_str();
            let need = |i: &mut usize| -> Result<String> {
                *i += 1;
                args.get(*i)
                    .cloned()
                    .ok_or_else(|| Error::new(format!("参数缺少值：{a}")))
            };
            match a {
                "--help" | "-h" => help = true,
                "--yes" | "-y" => yes = true,
                "--force" => force = true,
                "--overwrite-config" => overwrite = true,
                "--all" => components.push("all".into()),
                "--labapi" => {
                    let path = PathBuf::from(need(&mut i)?);
                    locate::require_absolute_path(&path)?;
                    labapi = Some(path);
                }
                "--scope" => scope = Some(need(&mut i)?),
                "--payload" => payload = Some(PathBuf::from(need(&mut i)?)),
                "--modules" | "--companions" => {
                    components.extend(
                        need(&mut i)?
                            .split(',')
                            .map(|s| s.trim().to_string())
                            .filter(|s| !s.is_empty()),
                    );
                }
                "--ui" => {
                    ui = match need(&mut i)?.as_str() {
                        "gui" => UiMode::Gui,
                        "tui" => UiMode::Tui,
                        _ => UiMode::Auto,
                    };
                }
                "--lang" => lang = Lang::parse(&need(&mut i)?),
                other => return Err(Error::new(format!("未知参数：{other}"))),
            }
            i += 1;
        }
        Ok(Self {
            help,
            yes,
            force,
            overwrite_config: overwrite,
            labapi,
            scope,
            payload,
            components,
            ui,
            lang,
        })
    }
}

pub fn print_help(_edition: Edition) {
    println!("SLDataAPI-Setup-Offline — 使用安装包内载荷完成初始安装");
    println!("  --labapi <dir>  --scope <global|port>  --modules <ids>  --companions <ids>");
    println!("  --all  --force  --overwrite-config  --yes  --ui gui|tui|auto  --lang zh|en");
    println!("  --labapi 必须是绝对路径。");
    println!("  --payload <dir>");
}

pub fn create_source(
    _edition: Edition,
    options: &CliOptions,
    embedded_zip: Option<&[u8]>,
) -> Result<Box<dyn PayloadSource>> {
    Ok(Box::new(OfflinePayloadSource::load(
        options.payload.as_deref(),
        embedded_zip,
    )?))
}

pub fn run_unattended(
    edition: Edition,
    options: &CliOptions,
    embedded_zip: Option<&[u8]>,
) -> Result<install::InstallResult> {
    let layout = locate::resolve(options.labapi.as_deref(), options.scope.as_deref())?;
    let components = catalog::resolve_selection(&options.components)?;
    let mut source = create_source(edition, options, embedded_zip)?;
    install::install(
        source.as_mut(),
        &InstallRequest {
            layout,
            components,
            force_overwrite: options.force,
            overwrite_config: options.overwrite_config,
            lang: options.lang,
        },
        |_| {},
    )
}

pub fn prefer_tui(ui: UiMode) -> bool {
    match ui {
        UiMode::Tui => true,
        UiMode::Gui => false,
        UiMode::Auto => {
            if std::env::var_os("SLDATAAPI_SETUP_FORCE_TUI").is_some() {
                return true;
            }
            if std::env::var_os("SSH_CONNECTION").is_some() || std::env::var_os("SSH_TTY").is_some() {
                return true;
            }
            if cfg!(not(windows))
                && std::env::var_os("DISPLAY").is_none()
                && std::env::var_os("WAYLAND_DISPLAY").is_none()
            {
                return true;
            }
            false
        }
    }
}
