// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::io::{self, stdout};
use std::sync::mpsc::{self, Receiver};
use std::thread;
use std::time::{Duration, Instant};

use crossterm::event::{self, Event, KeyCode, KeyEventKind};
use crossterm::execute;
use crossterm::style::{Color as TermColor, SetBackgroundColor, SetForegroundColor};
use crossterm::terminal::{
    disable_raw_mode, enable_raw_mode, Clear, ClearType, EnterAlternateScreen, LeaveAlternateScreen,
};
use ratatui::backend::CrosstermBackend;
use ratatui::layout::{Constraint, Direction, Layout, Rect};
use ratatui::style::{Color, Modifier, Style};
use ratatui::text::{Line, Span};
use ratatui::widgets::{Block, Borders, Gauge, Paragraph};
use ratatui::Terminal;
use setup_core::catalog::{self, Edition};
use setup_core::cli::{self, CliOptions};
use setup_core::i18n::Lang;
use setup_core::install::{self, InstallProgress, InstallRequest};
use setup_core::wizard::{Step, WizardState};

enum InstallMsg {
    Progress(InstallProgress),
    Done(Result<setup_core::install::InstallResult, String>),
}

pub fn run(edition: Edition, options: CliOptions, embedded: Option<&'static [u8]>) -> Result<(), String> {
    enable_raw_mode().map_err(|e| e.to_string())?;
    let mut stdout = stdout();
    execute!(
        stdout,
        EnterAlternateScreen,
        SetBackgroundColor(TermColor::Black),
        SetForegroundColor(TermColor::White),
        Clear(ClearType::All)
    )
    .map_err(|e| e.to_string())?;
    let backend = CrosstermBackend::new(stdout);
    let mut terminal = Terminal::new(backend).map_err(|e| e.to_string())?;
    let result = run_loop(&mut terminal, edition, options, embedded);
    disable_raw_mode().ok();
    execute!(terminal.backend_mut(), LeaveAlternateScreen).ok();
    result
}

fn run_loop(
    terminal: &mut Terminal<CrosstermBackend<io::Stdout>>,
    edition: Edition,
    options: CliOptions,
    embedded: Option<&'static [u8]>,
) -> Result<(), String> {
    let mut state = WizardState::new(edition);
    state.lang = options.lang;
    if let Some(path) = &options.labapi {
        state.apply_cli_labapi(path);
    }
    if let Some(scope) = &options.scope {
        state.scope = scope.clone();
    }
    state.selected = options.components.clone();
    let mut rx: Option<Receiver<InstallMsg>> = None;
    let mut cursor = 0usize;
    let mut anim = 0.0f32;
    let mut last = Instant::now();
    let mut reveal = 0usize;
    let mut pending_done: Option<setup_core::install::InstallResult> = None;
    let mut install_started = Instant::now();
    let mut shown_progress = 0.0f32;
    let mut progress_files: Vec<String> = Vec::new();

    loop {
        let dt = last.elapsed().as_secs_f32();
        last = Instant::now();
        anim = (anim + dt * 1.8).min(1.0);

        let mut finished = false;
        if let Some(channel) = &rx {
            while let Ok(msg) = channel.try_recv() {
                match msg {
                    InstallMsg::Progress(p) => {
                        state.progress_label = p.label.clone();
                        state.progress_ratio = if p.total == 0 {
                            0.0
                        } else {
                            p.current as f32 / p.total as f32
                        };
                        if !progress_files.iter().any(|name| name == &p.label) {
                            progress_files.push(p.label);
                        }
                    }
                    InstallMsg::Done(Ok(result)) => {
                        pending_done = Some(result);
                        state.progress_ratio = 1.0;
                        finished = true;
                    }
                    InstallMsg::Done(Err(err)) => {
                        state.error = Some(err);
                        state.step = Step::Review;
                        finished = true;
                    }
                }
            }
        }
        if finished {
            rx = None;
        }
        if state.step == Step::Install {
            let target = if pending_done.is_some() {
                1.0
            } else {
                state.progress_ratio.max(0.06)
            };
            shown_progress += (target - shown_progress) * 0.08;
        }
        if let Some(result) = pending_done.take() {
            if install_started.elapsed() >= Duration::from_millis(2000) && shown_progress >= 0.98 {
                state.result = Some(result);
                state.step = Step::Done;
                reveal = 0;
                anim = 0.0;
            } else {
                pending_done = Some(result);
            }
        }
        if state.step == Step::Done {
            if let Some(result) = &state.result {
                if reveal < result.checklist.len() && anim > 0.08 {
                    reveal += 1;
                    anim = 0.0;
                }
            }
        }

        terminal
            .draw(|frame| {
                draw(
                    frame,
                    &state,
                    cursor,
                    anim,
                    reveal,
                    shown_progress,
                    &progress_files,
                )
            })
            .map_err(|e| e.to_string())?;

        if event::poll(Duration::from_millis(40)).map_err(|e| e.to_string())? {
            if let Event::Key(key) = event::read().map_err(|e| e.to_string())? {
                if key.kind != KeyEventKind::Press {
                    continue;
                }
                match key.code {
                    KeyCode::Char('q') | KeyCode::Esc if state.step != Step::Install => break,
                    KeyCode::Char('l') => state.toggle_lang(),
                    KeyCode::Left
                        if state.step != Step::Install && state.step != Step::Done =>
                    {
                        state.retreat();
                        anim = 0.0;
                    }
                    KeyCode::Backspace
                        if state.step != Step::Locate
                            && state.step != Step::Scope
                            && state.step != Step::Install
                            && state.step != Step::Done =>
                    {
                        state.retreat();
                        anim = 0.0;
                    }
                    KeyCode::Up => cursor = cursor.saturating_sub(1),
                    KeyCode::Down => cursor = cursor.saturating_add(1),
                    KeyCode::Char('f') | KeyCode::Char('F') if state.step == Step::Components => {
                        state.force = !state.force;
                    }
                    KeyCode::Char(' ') if state.step == Step::Components => {
                        if let Some(component) = catalog::ALL.get(cursor + 1) {
                            state.toggle_component(component.id);
                        }
                    }
                    KeyCode::Char(c) if state.step == Step::Locate => {
                        state.labapi_input.push(c);
                    }
                    KeyCode::Char(c) if state.step == Step::Scope => {
                        state.scope.push(c);
                    }
                    KeyCode::Backspace if state.step == Step::Locate => {
                        state.labapi_input.pop();
                    }
                    KeyCode::Backspace if state.step == Step::Scope => {
                        state.scope.pop();
                    }
                    KeyCode::Enter => match state.step {
                        Step::Review => {
                            start_install(&mut state, &options, embedded, &mut rx);
                            install_started = Instant::now();
                            shown_progress = 0.0;
                            progress_files.clear();
                            anim = 0.0;
                        }
                        Step::Done => break,
                        Step::Install => {}
                        Step::Locate => {
                            if let Err(e) = state.confirm_locate() {
                                state.error = Some(e.to_string());
                            } else {
                                state.error = None;
                                state.advance();
                                anim = 0.0;
                            }
                        }
                        _ => {
                            state.advance();
                            anim = 0.0;
                        }
                    },
                    _ => {}
                }
            }
        }
    }
    Ok(())
}

fn start_install(
    state: &mut WizardState,
    options: &CliOptions,
    embedded: Option<&'static [u8]>,
    rx: &mut Option<Receiver<InstallMsg>>,
) {
    let edition = state.edition;
    let options = options.clone();
    let lang = state.lang;
    let force = state.force;
    let prefer15 = state.prefer15;
    let layout = match state.layout() {
        Ok(v) => v,
        Err(e) => {
            state.error = Some(e.to_string());
            return;
        }
    };
    let components = match state.components() {
        Ok(v) => v,
        Err(e) => {
            state.error = Some(e.to_string());
            return;
        }
    };
    let (tx, channel) = mpsc::channel();
    *rx = Some(channel);
    state.step = Step::Install;
    state.progress_label = "SLDataAPI.dll".into();
    thread::spawn(move || {
        let mut source = match cli::create_source(edition, &options, embedded) {
            Ok(s) => s,
            Err(e) => {
                let _ = tx.send(InstallMsg::Done(Err(e.to_string())));
                return;
            }
        };
        if edition == Edition::Online {
            let mut missing = Vec::new();
            for component in &components {
                if let Err(err) = source.get(component, prefer15) {
                    missing.push(err.message().to_string());
                }
            }
            for dependency in catalog::DEPENDENCIES {
                let dest = layout.dependencies_dir.join(dependency.file_name);
                if dest.is_file() && !force {
                    continue;
                }
                if let Err(err) = source.get_dependency(dependency) {
                    missing.push(err.message().to_string());
                }
            }
            if !missing.is_empty() {
                let _ = tx.send(InstallMsg::Done(Err(missing.join("\n"))));
                return;
            }
        }
        let tx_progress = tx.clone();
        let result = install::install(
            source.as_mut(),
            &InstallRequest {
                layout,
                components,
                prefer15,
                force_overwrite: force,
                overwrite_config: options.overwrite_config,
                lang,
            },
            |p| {
                let _ = tx_progress.send(InstallMsg::Progress(p));
            },
        );
        let _ = tx.send(InstallMsg::Done(result.map_err(|e| e.to_string())));
    });
}

fn draw(
    frame: &mut ratatui::Frame,
    state: &WizardState,
    cursor: usize,
    anim: f32,
    reveal: usize,
    shown_progress: f32,
    progress_files: &[String],
) {
    let area = frame.area();
    frame.render_widget(
        Block::default().style(Style::default().bg(Color::Black).fg(Color::White)),
        area,
    );
    let chunks = Layout::default()
        .direction(Direction::Vertical)
        .constraints([
            Constraint::Length(5),
            Constraint::Min(10),
            Constraint::Length(3),
        ])
        .split(area);

    draw_header(frame, chunks[0], state);
    draw_body(frame, chunks[1], state, cursor, anim, reveal, shown_progress, progress_files);
    draw_footer(frame, chunks[2], state, shown_progress);
}

fn draw_header(frame: &mut ratatui::Frame, area: Rect, state: &WizardState) {
    let edition = match state.edition {
        Edition::Offline => state.lang.t("离线安装", "OFFLINE SETUP"),
        Edition::Online => state.lang.t("在线安装", "ONLINE SETUP"),
    };
    let steps = state.visible_steps();
    let current = state.visible_index();
    let mut rail = Vec::new();
    for (i, step) in steps.iter().enumerate() {
        if i > 0 {
            rail.push(Span::raw("   "));
        }
        let label = match step {
            setup_core::wizard::Step::Welcome => state.lang.t("开始", "START"),
            setup_core::wizard::Step::Locate => state.lang.t("定位", "LOCATE"),
            setup_core::wizard::Step::Scope => state.lang.t("作用域", "SCOPE"),
            setup_core::wizard::Step::Components => state.lang.t("组件", "COMPONENTS"),
            setup_core::wizard::Step::Review => state.lang.t("确认", "REVIEW"),
            setup_core::wizard::Step::Install => state.lang.t("安装", "INSTALL"),
            setup_core::wizard::Step::Done => state.lang.t("完成", "DONE"),
        };
        let style = if i == current {
            Style::default().fg(Color::White).add_modifier(Modifier::BOLD)
        } else {
            Style::default().fg(Color::Gray)
        };
        rail.push(Span::styled(format!("{:02} {label}", i + 1), style));
    }
    let lines = vec![
        Line::from(vec![
            Span::styled(
                "  SLDATAAPI",
                Style::default().fg(Color::White).add_modifier(Modifier::BOLD),
            ),
            Span::raw("    "),
            Span::styled(edition, Style::default().fg(Color::Gray)),
        ]),
        Line::from(""),
        {
            let mut line = vec![Span::raw("  ")];
            line.extend(rail);
            Line::from(line)
        },
    ];
    frame.render_widget(
        Paragraph::new(lines).block(
            Block::default()
                .borders(Borders::BOTTOM)
                .border_style(Style::default().fg(Color::DarkGray))
                .style(Style::default().bg(Color::Black).fg(Color::White)),
        ),
        area,
    );
}

fn draw_body(
    frame: &mut ratatui::Frame,
    area: Rect,
    state: &WizardState,
    cursor: usize,
    anim: f32,
    reveal: usize,
    shown_progress: f32,
    progress_files: &[String],
) {
    let pad_x = 4 + ((1.0 - anim) * 3.0) as usize;
    let pad = " ".repeat(pad_x);
    let mut lines = Vec::new();
    lines.push(Line::from(""));
    if let Some(err) = &state.error {
        lines.push(Line::from(Span::styled(
            format!("{pad}{err}"),
            Style::default().fg(Color::White),
        )));
        lines.push(Line::from(""));
    }
    match state.step {
        Step::Welcome => {
            lines.push(Line::from(Span::styled(
                format!("{pad}{}", state.lang.t("初始安装", "INITIAL SETUP")),
                Style::default().fg(Color::White).add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(Span::styled(
                format!(
                    "{pad}{}",
                    state.lang.t(
                        "把当前构建写入 LabAPI，并准备初始配置。",
                        "Write the current build into LabAPI and prepare the initial config."
                    )
                ),
                Style::default().fg(Color::Gray),
            )));
            lines.push(Line::from(""));
            let mut texts: Vec<&str> = Vec::new();
            if !state.skip_locate {
                texts.push(state.lang.t("定位 LabAPI 目录", "LOCATE THE LABAPI DIRECTORY"));
            }
            texts.extend([
                state.lang.t("选择作用域", "CHOOSE SCOPE"),
                state.lang.t("选择模块与伴随插件", "SELECT MODULES AND COMPANIONS"),
                state.lang.t("校验后写入文件和依赖", "VERIFY, THEN WRITE FILES AND DEPENDENCIES"),
                state.lang.t("重启后检查", "CHECK AFTER RESTART"),
            ]);
            for (index, text) in texts.iter().enumerate() {
                lines.push(Line::from(format!("{pad}{:02}   {text}", index + 1)));
                lines.push(Line::from(""));
            }
        }
        Step::Locate => {
            lines.push(Line::from(Span::styled(
                format!("{pad}{}", state.lang.t("定位目录", "LOCATE")),
                Style::default().add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(Span::styled(
                format!(
                    "{pad}{}",
                    state.lang.t(
                        "没有在默认位置找到 LabAPI。请填写绝对路径，相对路径不会继续。",
                        "LabAPI was not found in the default location. Enter an absolute path. Relative paths will not continue."
                    )
                ),
                Style::default().fg(Color::Gray),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(format!("{pad}> {}", state.labapi_input)));
        }
        Step::Scope => {
            lines.push(Line::from(Span::styled(
                format!("{pad}{}", state.lang.t("服务器作用域", "SERVER SCOPE")),
                Style::default().add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(Span::styled(
                format!(
                    "{pad}{}",
                    state.lang.t("使用 global，或填写端口，例如 7777。", "Use global, or enter a port such as 7777.")
                ),
                Style::default().fg(Color::Gray),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(format!("{pad}> {}", state.scope)));
        }
        Step::Components => {
            lines.push(Line::from(Span::styled(
                format!("{pad}{}", state.lang.t("模块与伴随插件", "COMPONENTS")),
                Style::default().add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(Span::styled(
                format!(
                    "{pad}{}",
                    state.lang.t(
                        "空格选择，上下键查看说明，回车继续。核心始终安装。",
                        "Space toggles, Up/Down shows the note, Enter continues. The core is always installed."
                    )
                ),
                Style::default().fg(Color::Gray),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(Span::styled(
                format!(
                    "{pad}{}",
                    if state.lang == Lang::Zh {
                        catalog::ALL[0].detail_zh
                    } else {
                        catalog::ALL[0].detail_en
                    }
                ),
                Style::default().fg(Color::White),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(Span::styled(
                format!(
                    "{pad}{}",
                    state.lang.t(
                        "已有同名插件时，默认不覆盖，安装会停下。已有依赖默认保留。要替换请在确认前留意覆盖选项：终端里按 F 切换覆盖。",
                        "If a plugin file already exists, the install stops unless overwrite is on. Existing dependencies are kept. Press F to toggle overwrite."
                    )
                ),
                Style::default().fg(Color::Gray),
            )));
            lines.push(Line::from(format!(
                "{pad}{}",
                if state.force {
                    state.lang.t("覆盖：开", "OVERWRITE: ON")
                } else {
                    state.lang.t("覆盖：关", "OVERWRITE: OFF")
                }
            )));
            lines.push(Line::from(""));
            for (i, component) in catalog::ALL.iter().skip(1).enumerate() {
                let on = state.selected.iter().any(|s| s == component.id);
                let mark = if on { "[■]" } else { "[ ]" };
                let name = if state.lang == Lang::Zh {
                    component.display_zh
                } else {
                    component.display_en
                };
                let style = if i == cursor {
                    Style::default().fg(Color::Black).bg(Color::White)
                } else {
                    Style::default().fg(Color::White).bg(Color::Black)
                };
                lines.push(Line::from(Span::styled(
                    format!("{pad}{mark}  {name}    {}", component.file_name),
                    style,
                )));
            }
            lines.push(Line::from(""));
            if let Some(component) = catalog::ALL.get(cursor + 1) {
                let detail = if state.lang == Lang::Zh {
                    component.detail_zh
                } else {
                    component.detail_en
                };
                lines.push(Line::from(Span::styled(
                    format!("{pad}{detail}"),
                    Style::default().fg(Color::White),
                )));
            }
        }
        Step::Review => {
            lines.push(Line::from(Span::styled(
                format!("{pad}{}", state.lang.t("确认安装", "REVIEW")),
                Style::default().add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(format!("{pad}LABAPI")));
            lines.push(Line::from(format!("{pad}{}", state.labapi_input)));
            lines.push(Line::from(""));
            lines.push(Line::from(format!("{pad}{}", state.lang.t("作用域", "SCOPE"))));
            lines.push(Line::from(format!("{pad}{}", state.scope)));
            lines.push(Line::from(""));
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("回车开始安装。口令不会显示。", "Enter to install. The token is never shown.")
            )));
        }
        Step::Install => {
            lines.push(Line::from(Span::styled(
                format!("{pad}{}", state.lang.t("正在安装", "INSTALLING")),
                Style::default().add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            lines.push(Line::from(format!("{pad}{:>3.0}%", shown_progress * 100.0)));
            lines.push(Line::from(""));
            let width = 42usize;
            let filled = ((shown_progress.max(0.04)) * width as f32).round() as usize;
            let bar = format!(
                "{}{}",
                "█".repeat(filled.min(width)),
                "░".repeat(width.saturating_sub(filled.min(width)))
            );
            lines.push(Line::from(format!("{pad}{bar}")));
            lines.push(Line::from(""));
            let file = if state.progress_label.is_empty() {
                "SLDataAPI.dll"
            } else {
                state.progress_label.as_str()
            };
            lines.push(Line::from(Span::styled(
                format!("{pad}{file}"),
                Style::default().add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            for name in progress_files.iter().rev().take(6) {
                lines.push(Line::from(Span::styled(
                    format!("{pad}{name}"),
                    Style::default().fg(Color::Gray),
                )));
            }
        }
        Step::Done => {
            lines.push(Line::from(Span::styled(
                format!("{pad}{}", state.lang.t("安装完成", "COMPLETE")),
                Style::default().add_modifier(Modifier::BOLD),
            )));
            lines.push(Line::from(""));
            if let Some(result) = &state.result {
                for line in result.checklist.iter().take(reveal.max(1)) {
                    lines.push(Line::from(format!("{pad}{line}")));
                    lines.push(Line::from(""));
                }
            }
        }
    }

    frame.render_widget(
        Paragraph::new(lines).style(Style::default().fg(Color::White).bg(Color::Black)),
        area,
    );
}

fn draw_footer(frame: &mut ratatui::Frame, area: Rect, state: &WizardState, shown_progress: f32) {
    if state.step == Step::Install {
        frame.render_widget(
            Gauge::default()
                .block(
                    Block::default()
                        .borders(Borders::TOP)
                        .border_style(Style::default().fg(Color::DarkGray)),
                )
                .gauge_style(Style::default().fg(Color::White).bg(Color::DarkGray))
                .ratio(shown_progress.clamp(0.0, 1.0) as f64)
                .label(format!("{:.0}%", shown_progress * 100.0)),
            area,
        );
    } else {
        frame.render_widget(
            Paragraph::new(state.lang.t(
                "  ENTER 继续     ← 返回     L 语言     Q 退出",
                "  ENTER CONTINUE     LEFT BACK     L LANGUAGE     Q QUIT",
            ))
            .style(Style::default().fg(Color::Gray).bg(Color::Black))
            .block(
                Block::default()
                    .borders(Borders::TOP)
                    .border_style(Style::default().fg(Color::DarkGray)),
            ),
            area,
        );
    }
}
