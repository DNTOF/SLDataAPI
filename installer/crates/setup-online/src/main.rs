// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

#![cfg_attr(windows, windows_subsystem = "windows")]

use setup_core::catalog::Edition;
use setup_core::cli::{self, CliOptions};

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
        cli::print_help(Edition::Online);
        return;
    }
    if options.yes {
        match cli::run_unattended(Edition::Online, &options, None) {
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
        setup_tui::run(Edition::Online, options, None)
    } else {
        setup_gui::run(Edition::Online, options.clone(), None)
            .or_else(|_| {
                setup_core::win_console::prepare_for_terminal();
                setup_tui::run(Edition::Online, options, None)
            })
    };
    if let Err(e) = ui_result {
        eprintln!("{e}");
        std::process::exit(1);
    }
}
