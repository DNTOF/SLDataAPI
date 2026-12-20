#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

//! Native desktop GUI entry point for SLDataAPI Config Studio.
//!
//! Authored by DNTOF.

mod app;
mod fonts;
mod icon;
mod theme;

use std::path::PathBuf;
use std::process::ExitCode;

use eframe::egui;
use studio_core::StudioWorkspace;

#[derive(Debug, Default, PartialEq, Eq)]
struct CliArgs {
    help: bool,
    check: bool,
    demo: bool,
    dir: Option<PathBuf>,
    lang: Option<studio_core::i18n::UiLang>,
}

fn parse_cli_args<I, S>(args: I) -> Result<CliArgs, String>
where
    I: IntoIterator<Item = S>,
    S: Into<String>,
{
    let mut parsed = CliArgs::default();
    let mut iter = args.into_iter().map(Into::into);

    while let Some(arg) = iter.next() {
        match arg.as_str() {
            "-h" | "--help" => {
                parsed.help = true;
            }
            "--check" => {
                parsed.check = true;
            }
            "--demo" => {
                parsed.demo = true;
            }
            "--lang" => {
                let value = iter
                    .next()
                    .ok_or_else(|| "参数 --lang 缺少语言代码".to_string())?;
                parsed.lang = Some(
                    studio_core::i18n::parse_lang_code(&value)
                        .ok_or_else(|| "参数 --lang 无效（应为 zh 或 en）".to_string())?,
                );
            }
            "--dir" => {
                let value = iter
                    .next()
                    .ok_or_else(|| "参数 --dir 缺少目录路径".to_string())?;
                if value.trim().is_empty() {
                    return Err("参数 --dir 不能为空".to_string());
                }
                parsed.dir = Some(PathBuf::from(value));
            }
            other => {
                if let Some(value) = other.strip_prefix("--dir=") {
                    if value.trim().is_empty() {
                        return Err("参数 --dir 不能为空".to_string());
                    }
                    parsed.dir = Some(PathBuf::from(value));
                } else {
                    return Err(format!("未知参数：{other}"));
                }
            }
        }
    }

    Ok(parsed)
}

fn print_usage() {
    println!(
        "SLDataAPI Config Studio (GUI) — 作者：DNTOF\n\
用法：\n\
  sldataapi-studio-gui [选项]\n\n\
选项：\n\
  -h, --help         打印用法并退出\n\
      --check        无头加载工作区，打印探测结果、配置键数与模块数后退出\n\
      --dir <PATH>   指定 LabAPI 目录\n\
      --demo         强制启用演示模式（不写入磁盘）
      --lang <zh|en> 指定界面语言（默认按配置 language 或系统语言）"
    );
}

fn run_check(cli: &CliArgs) -> ExitCode {
    match StudioWorkspace::load(cli.dir.as_deref(), cli.demo) {
        Ok(ws) => {
            let total_keys = ws.schema.total_field_count();
            let total_modules = ws.schema.modules.len();
            let installed_modules = ws
                .module_states
                .values()
                .filter(|state| state.installed)
                .count();

            println!("SLDataAPI Config Studio — 自检通过");
            println!("探测版本: {}", ws.env.game_version);
            println!("本地目录发现: {}", if ws.env.local_found { "是" } else { "否" });
            if ws.env.local_found {
                println!("{}", ws.env.scope_label());
                if let Some(pd) = &ws.env.plugins_dir {
                    println!("主插件目录: {}", pd.display());
                }
            }
            println!("演示模式: {}", if ws.env.demo_mode { "是" } else { "否" });
            if let Some(root) = &ws.env.labapi_root {
                println!("LabAPI 根目录: {}", root.display());
            }
            if let Some(configs) = &ws.env.configs_dir {
                println!("配置目录: {}", configs.display());
            }
            println!("探测说明: {}", ws.env.detect_note);
            println!("总配置键数: {total_keys}");
            println!("模块总数: {total_modules}（当前启用: {installed_modules}）");
            ExitCode::SUCCESS
        }
        Err(err) => {
            eprintln!("自检失败：{err}");
            ExitCode::FAILURE
        }
    }
}

fn main() -> ExitCode {
    let cli = match parse_cli_args(std::env::args().skip(1)) {
        Ok(args) => args,
        Err(err) => {
            eprintln!("参数错误：{err}");
            print_usage();
            return ExitCode::FAILURE;
        }
    };

    if cli.help {
        print_usage();
        return ExitCode::SUCCESS;
    }

    if cli.check {
        return run_check(&cli);
    }

    let native_options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_title("SLDataAPI Config Studio")
            .with_inner_size([1360.0, 860.0])
            .with_min_inner_size([960.0, 600.0])
            .with_icon(icon::window_icon()),
        renderer: eframe::Renderer::Glow,
        ..Default::default()
    };

    let initial_dir = cli.dir.clone();
    let force_demo = cli.demo;
    let cli_lang = cli.lang;

    let result = eframe::run_native(
        "SLDataAPI Config Studio",
        native_options,
        Box::new(move |cc| {
            let font_path = fonts::install_cjk_fonts(&cc.egui_ctx);
            theme::apply_theme(&cc.egui_ctx, theme::ThemeMode::Light);

            let workspace = StudioWorkspace::load(initial_dir.as_deref(), force_demo)
                .map_err(|err| format!("加载工作区失败：{err}"))?;

            Ok(Box::new(app::StudioApp::new(
                workspace,
                initial_dir,
                force_demo,
                font_path,
                cli_lang,
            )))
        }),
    );

    match result {
        Ok(()) => ExitCode::SUCCESS,
        Err(err) => {
            eprintln!("GUI 启动失败：{err}");
            ExitCode::FAILURE
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_supported_cli_flags() {
        let help = parse_cli_args(["--help"]).unwrap();
        assert!(help.help);

        let short_help = parse_cli_args(["-h"]).unwrap();
        assert!(short_help.help);

        let combo = parse_cli_args(["--check", "--demo", "--dir", "/tmp/labapi"]).unwrap();
        assert!(combo.check);
        assert!(combo.demo);
        assert_eq!(combo.dir, Some(PathBuf::from("/tmp/labapi")));

        let eq = parse_cli_args(["--dir=/tmp/other"]).unwrap();
        assert_eq!(eq.dir, Some(PathBuf::from("/tmp/other")));
    }

    #[test]
    fn rejects_invalid_cli_flags() {
        assert!(parse_cli_args(["--unknown"]).is_err());
        assert!(parse_cli_args(["--dir"]).is_err());
        assert!(parse_cli_args(["--dir="]).is_err());
    }
}
