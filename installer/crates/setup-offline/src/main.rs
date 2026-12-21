// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

#![cfg_attr(windows, windows_subsystem = "windows")]

use setup_core::catalog::Edition;
use setup_core::cli::{self, CliOptions};

#[cfg(embedded_payload)]
const EMBEDDED: Option<&[u8]> = Some(include_bytes!(concat!(env!("OUT_DIR"), "/payload.zip")));
#[cfg(not(embedded_payload))]
const EMBEDDED: Option<&[u8]> = None;

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let options = match CliOptions::parse(&args) {
        Ok(v) => v,
        Err(e) => {
            eprintln!("{}", e.message());
            std::process::exit(2);
        }
    };
    if options.help || options.yes || cli::prefer_tui(options.ui) {
        setup_core::win_console::prepare_for_terminal();
    }
    if options.help {
        cli::print_help(Edition::Offline);
        return;
    }
    if options.yes {
        match cli::run_unattended(Edition::Offline, &options, EMBEDDED) {
            Ok(result) => {
                for line in result.checklist {
                    println!("{line}");
                }
            }
            Err(e) => {
                eprintln!("{}", e.message());
                std::process::exit(2);
            }
        }
        return;
    }
    let ui_result = if cli::prefer_tui(options.ui) {
        setup_tui::run(Edition::Offline, options, EMBEDDED)
    } else {
        setup_gui::run(Edition::Offline, options.clone(), EMBEDDED).or_else(|_| {
            setup_core::win_console::prepare_for_terminal();
            setup_tui::run(Edition::Offline, options, EMBEDDED)
        })
    };
    if let Err(e) = ui_result {
        eprintln!("{e}");
        std::process::exit(1);
    }
}
