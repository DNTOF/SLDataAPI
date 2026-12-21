//! Native terminal TUI entry point for SLDataAPI Config Studio.
//!
//! Authored by DNTOF.

mod app;
mod ui;

use std::io::{self, IsTerminal};
use std::path::PathBuf;
use std::process::ExitCode;
use std::time::Duration;

use crossterm::event::{
    self, DisableMouseCapture, EnableMouseCapture, Event, KeyEventKind,
};
use crossterm::execute;
use crossterm::terminal::{
    disable_raw_mode, enable_raw_mode, EnterAlternateScreen, LeaveAlternateScreen,
};
use ratatui::backend::CrosstermBackend;
use ratatui::Terminal;
use studio_core::StudioWorkspace;

use crate::app::App;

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
                let lang = studio_core::i18n::parse_lang_code(&value)
                    .ok_or_else(|| "参数 --lang 无效（应为 zh 或 en）".to_string())?;
                parsed.lang = Some(lang);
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
        "SLDataAPI Config Studio (TUI) — 作者：DNTOF\n\
用法：\n\
  sldataapi-studio-tui [选项]\n\n\
选项：\n\
  -h, --help         打印用法与快捷键说明并退出\n\
      --check        无头加载工作区，打印探测版本、总配置键数与模块数后退出\n\
      --dir <PATH>   指定 LabAPI 目录（也支持 --dir=<PATH>）\n\
      --demo         强制启用演示模式（不写入磁盘）\n\n\
快捷键（只读自动探测游戏版本）：\n\
  ↑/↓ 或 k/j         移动列表选中项或滚动右侧预览\n\
  PgUp / PgDn        快速翻页或滚动\n\
  Tab / ←→ / h/l     在 左导航 / 中配置 / 右预览 窗格间切换\n\
  Enter / Space      翻转 Bool、循环 Enum 或弹出编辑框；模块管理中 Enter 拉取校验、Space 切换演示安装态；备份中 Enter 恢复\n\
  R                  还原当前选中的配置项至基线值\n\
  I                  在模块管理或绑定模块的分组上切换演示安装态\n\
  M                  拉取并校验当前选中模块（核心分组下拉取全部模块）\n\
  S / W / Ctrl+S     保存全部启用配置并自动生成 .bak 备份（演示模式写入内存快照）\n\
  D                  在右侧预览窗格切换 Diff / 完整 YAML\n\
  /                  过滤配置项（按中文名 / 键名 / 说明）；Enter 确认，Esc 清空\n\
  Q / Ctrl+C         干净退出"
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

            println!("SLDataAPI Config Studio (TUI) — 自检通过");
            println!("探测版本: {}", ws.env.game_version);
            println!(
                "本地目录发现: {}",
                if ws.env.local_found { "是" } else { "否" }
            );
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

fn restore_terminal() {
    let _ = disable_raw_mode();
    let mut stdout = io::stdout();
    let _ = execute!(stdout, LeaveAlternateScreen, DisableMouseCapture);
    let _ = execute!(stdout, crossterm::cursor::Show);
}

struct TerminalGuard {
    terminal: Terminal<CrosstermBackend<io::Stdout>>,
}

impl TerminalGuard {
    fn enter() -> io::Result<Self> {
        enable_raw_mode()?;
        let mut stdout = io::stdout();
        if let Err(err) = execute!(stdout, EnterAlternateScreen, EnableMouseCapture) {
            let _ = disable_raw_mode();
            return Err(err);
        }
        let backend = CrosstermBackend::new(stdout);
        match Terminal::new(backend) {
            Ok(mut terminal) => {
                let _ = terminal.clear();
                Ok(Self { terminal })
            }
            Err(err) => {
                restore_terminal();
                Err(err)
            }
        }
    }
}

impl Drop for TerminalGuard {
    fn drop(&mut self) {
        let _ = self.terminal.show_cursor();
        restore_terminal();
    }
}

fn run_tui(app: &mut App) -> io::Result<()> {
    let default_hook = std::panic::take_hook();
    std::panic::set_hook(Box::new(move |info| {
        restore_terminal();
        default_hook(info);
    }));

    let mut guard = TerminalGuard::enter()?;

    loop {
        guard.terminal.draw(|frame| ui::render(frame, app))?;

        if app.should_quit {
            break;
        }

        if event::poll(Duration::from_millis(120))? {
            match event::read()? {
                Event::Key(key) if key.kind == KeyEventKind::Press => {
                    app.handle_key(key);
                }
                Event::Mouse(mouse) => {
                    app.handle_mouse(mouse);
                }
                Event::Resize(_, _) => {
                    // Next loop iteration redraws with the updated frame size.
                }
                _ => {}
            }
        }
    }

    Ok(())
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

    if !io::stdin().is_terminal() || !io::stdout().is_terminal() {
        eprintln!(
            "错误：当前标准输入/输出不是交互式终端（TTY）。\n\
请在真实终端中运行 sldataapi-studio-tui，或使用 --check 执行无头自检。"
        );
        return ExitCode::FAILURE;
    }

    let workspace = match StudioWorkspace::load(cli.dir.as_deref(), cli.demo) {
        Ok(ws) => ws,
        Err(err) => {
            eprintln!("工作区初始化失败：{err}");
            return ExitCode::FAILURE;
        }
    };

    let mut app = App::with_lang(workspace, cli.lang);
    if let Err(err) = run_tui(&mut app) {
        restore_terminal();
        eprintln!("终端界面运行异常：{err}");
        return ExitCode::FAILURE;
    }

    ExitCode::SUCCESS
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_cli_flags_and_variants() {
        let help = parse_cli_args(["-h"]).unwrap();
        assert!(help.help);

        let check_demo = parse_cli_args(["--check", "--demo", "--dir", "/tmp/lab"]).unwrap();
        assert!(check_demo.check);
        assert!(check_demo.demo);
        assert_eq!(check_demo.dir, Some(PathBuf::from("/tmp/lab")));

        let eq_dir = parse_cli_args(["--dir=/opt/LabAPI", "--help"]).unwrap();
        assert!(eq_dir.help);
        assert_eq!(eq_dir.dir, Some(PathBuf::from("/opt/LabAPI")));

        assert!(parse_cli_args(["--dir"]).is_err());
        assert!(parse_cli_args(["--dir="]).is_err());
        assert!(parse_cli_args(["--unknown"]).is_err());
    }

    #[test]
    fn check_mode_loads_expected_schema_counts() {
        let ws = StudioWorkspace::load(None, true).expect("demo workspace");
        assert_eq!(ws.schema.total_field_count(), 113);
        assert_eq!(ws.schema.modules.len(), 9);
        assert!(ws.env.demo_mode);
    }
}
