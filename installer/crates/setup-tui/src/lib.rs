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
use ratatui::layout::{Constraint, Direction, Layout};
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
        state.labapi_input = path.display().to_string();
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

    loop {
        let dt = last.elapsed().as_secs_f32();
        last = Instant::now();
        anim = (anim + dt * 1.6).min(1.0);

        let mut finished = false;
        if let Some(channel) = &rx {
            while let Ok(msg) = channel.try_recv() {
                match msg {
                    InstallMsg::Progress(p) => {
                        state.progress_label = p.label;
                        state.progress_ratio = if p.total == 0 {
                            0.0
                        } else {
                            p.current as f32 / p.total as f32
                        };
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
        if let Some(result) = pending_done.take() {
            if install_started.elapsed() >= Duration::from_millis(700) {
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
                if reveal < result.checklist.len() && anim > 0.12 {
                    reveal += 1;
                    anim = 0.0;
                }
            }
        }

        terminal
            .draw(|frame| draw(frame, &state, cursor, anim, reveal))
            .map_err(|e| e.to_string())?;

        if event::poll(Duration::from_millis(50)).map_err(|e| e.to_string())? {
            if let Event::Key(key) = event::read().map_err(|e| e.to_string())? {
                if key.kind != KeyEventKind::Press {
                    continue;
                }
                match key.code {
                    KeyCode::Char('q') | KeyCode::Esc if state.step != Step::Install => break,
                    KeyCode::Char('l') => state.toggle_lang(),
                    KeyCode::Left | KeyCode::Backspace
                        if state.step != Step::Install && state.step != Step::Done =>
                    {
                        state.step = state.step.prev();
                        anim = 0.0;
                    }
                    KeyCode::Up => cursor = cursor.saturating_sub(1),
                    KeyCode::Down => cursor = cursor.saturating_add(1),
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
                            anim = 0.0;
                        }
                        Step::Done => break,
                        Step::Install => {}
                        Step::Locate => {
                            if let Err(e) = state.layout() {
                                state.error = Some(e.to_string());
                            } else {
                                state.error = None;
                                state.step = state.step.next();
                                anim = 0.0;
                            }
                        }
                        _ => {
                            state.step = state.step.next();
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
    thread::spawn(move || {
        let mut source = match cli::create_source(edition, &options, embedded) {
            Ok(s) => s,
            Err(e) => {
                let _ = tx.send(InstallMsg::Done(Err(e.to_string())));
                return;
            }
        };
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

fn draw(frame: &mut ratatui::Frame, state: &WizardState, cursor: usize, anim: f32, reveal: usize) {
    let area = frame.area();
    frame.render_widget(
        Block::default().style(Style::default().bg(Color::Black).fg(Color::White)),
        area,
    );
    let chunks = Layout::default()
        .direction(Direction::Vertical)
        .constraints([
            Constraint::Length(3),
            Constraint::Min(8),
            Constraint::Length(3),
        ])
        .split(area);

    let title = match state.edition {
        Edition::Offline => state.lang.t("SLDataAPI  离线安装", "SLDataAPI  Offline setup"),
        Edition::Online => state.lang.t("SLDataAPI  在线安装", "SLDataAPI  Online setup"),
    };
    frame.render_widget(
        Paragraph::new(title)
            .style(Style::default().fg(Color::White).bg(Color::Black).add_modifier(Modifier::BOLD))
            .block(
                Block::default()
                    .borders(Borders::BOTTOM)
                    .border_style(Style::default().fg(Color::DarkGray).bg(Color::Black))
                    .style(Style::default().bg(Color::Black)),
            ),
        chunks[0],
    );

    let mut lines = Vec::new();
    let indent = ((1.0 - anim) * 2.0) as usize;
    let pad = " ".repeat(indent);
    if let Some(err) = &state.error {
        lines.push(Line::from(Span::styled(
            format!("{pad}{err}"),
            Style::default().fg(Color::White).bg(Color::Black),
        )));
        lines.push(Line::from(""));
    }
    match state.step {
        Step::Welcome => {
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("初始安装", "Initial setup")
            )));
            lines.push(Line::from(format!(
                "{pad}{}",
                state
                    .lang
                    .t("定位 LabAPI，选择作用域与组件。", "Locate LabAPI, then choose scope and components.")
            )));
        }
        Step::Locate => {
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("LabAPI 目录", "LabAPI directory")
            )));
            lines.push(Line::from(format!("{pad}> {}", state.labapi_input)));
        }
        Step::Scope => {
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("作用域：global 或端口", "Scope: global or port")
            )));
            lines.push(Line::from(format!("{pad}> {}", state.scope)));
        }
        Step::Components => {
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("空格选择，回车继续", "Space to toggle, Enter to continue")
            )));
            for (i, component) in catalog::ALL.iter().skip(1).enumerate() {
                let on = state.selected.iter().any(|s| s == component.id);
                let mark = if on { "[x]" } else { "[ ]" };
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
                lines.push(Line::from(Span::styled(format!("{pad}{mark} {name}"), style)));
            }
        }
        Step::Review => {
            lines.push(Line::from(format!("{pad}LabAPI  {}", state.labapi_input)));
            lines.push(Line::from(format!(
                "{pad}{}  {}",
                state.lang.t("作用域", "Scope"),
                state.scope
            )));
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("回车开始安装", "Enter to install")
            )));
        }
        Step::Install => {
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("正在安装", "Installing")
            )));
            lines.push(Line::from(format!("{pad}{}", state.progress_label)));
        }
        Step::Done => {
            lines.push(Line::from(format!(
                "{pad}{}",
                state.lang.t("安装完成", "Install complete")
            )));
            if let Some(result) = &state.result {
                for line in result.checklist.iter().take(reveal.max(1)) {
                    lines.push(Line::from(format!("{pad}{line}")));
                }
            }
        }
    }

    frame.render_widget(
        Paragraph::new(lines).style(Style::default().fg(Color::White).bg(Color::Black)),
        chunks[1],
    );

    if state.step == Step::Install {
        frame.render_widget(
            Gauge::default()
                .block(Block::default().borders(Borders::NONE))
                .gauge_style(Style::default().fg(Color::White).bg(Color::DarkGray))
                .ratio(state.progress_ratio.clamp(0.0, 1.0) as f64)
                .label(""),
            chunks[2],
        );
    } else {
        frame.render_widget(
            Paragraph::new(state.lang.t(
                "Enter 继续   ← 返回   L 语言   Q 退出",
                "Enter continue   Left back   L language   Q quit",
            ))
            .style(Style::default().fg(Color::DarkGray).bg(Color::Black)),
            chunks[2],
        );
    }
}
