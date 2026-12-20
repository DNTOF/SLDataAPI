// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::sync::mpsc::{self, Receiver};
use std::thread;
use std::time::Duration;

use eframe::egui::{
    self, Align2, Color32, FontData, FontDefinitions, FontFamily, FontId, Frame, Pos2, Rect, RichText,
    Sense, Stroke, Vec2,
};
use setup_core::catalog::{self, Component, Edition};
use setup_core::cli::{self, CliOptions};
use setup_core::i18n::Lang;
use setup_core::install::{self, InstallProgress, InstallRequest};
use setup_core::wizard::{Step, WizardState};

const BLACK: Color32 = Color32::from_rgb(0, 0, 0);
const WHITE: Color32 = Color32::from_rgb(255, 255, 255);
const MUTED: Color32 = Color32::from_rgb(168, 168, 168);
const HAIRLINE: Color32 = Color32::from_rgb(58, 58, 58);
const SOFT: Color32 = Color32::from_rgb(10, 10, 10);

pub fn run(edition: Edition, options: CliOptions, embedded: Option<&'static [u8]>) -> Result<(), String> {
    let native = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([1280.0, 800.0])
            .with_min_inner_size([1080.0, 700.0])
            .with_decorations(false)
            .with_maximized(true)
            .with_title(match edition {
                Edition::Offline => "SLDataAPI Setup Offline",
                Edition::Online => "SLDataAPI Setup Online",
            }),
        ..Default::default()
    };
    eframe::run_native(
        "SLDataAPI Setup",
        native,
        Box::new(move |cc| {
            install_fonts(&cc.egui_ctx);
            apply_theme(&cc.egui_ctx);
            Ok(Box::new(SetupApp::new(edition, options, embedded)))
        }),
    )
    .map_err(|e| e.to_string())
}

fn display_family() -> FontFamily {
    FontFamily::Name("display".into())
}

fn install_fonts(ctx: &egui::Context) {
    let mut fonts = FontDefinitions::default();
    fonts.font_data.insert(
        "display".into(),
        FontData::from_static(include_bytes!("../../../assets/fonts/BarlowCondensed-SemiBold.ttf")),
    );
    fonts.font_data.insert(
        "body".into(),
        FontData::from_static(include_bytes!("../../../assets/fonts/NotoSans-Regular.ttf")),
    );
    if let Some(bytes) = load_cjk_font() {
        fonts
            .font_data
            .insert("cjk".into(), FontData::from_owned(bytes));
    }
    fonts
        .families
        .entry(FontFamily::Proportional)
        .or_default()
        .splice(0..0, ["body".into(), "cjk".into()]);
    fonts.families.insert(
        display_family(),
        vec!["display".into(), "cjk".into(), "body".into()],
    );
    fonts
        .families
        .entry(FontFamily::Monospace)
        .or_default()
        .insert(0, "cjk".into());
    ctx.set_fonts(fonts);
}

fn load_cjk_font() -> Option<Vec<u8>> {
    let candidates = [
        "/usr/share/fonts/truetype/wqy/wqy-microhei.ttc",
        "C:\\Windows\\Fonts\\msyh.ttc",
        "C:\\Windows\\Fonts\\msyh.ttf",
        "C:\\Windows\\Fonts\\simhei.ttf",
        "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
    ];
    candidates.iter().find_map(|p| std::fs::read(p).ok())
}

fn apply_theme(ctx: &egui::Context) {
    let mut visuals = egui::Visuals::dark();
    visuals.override_text_color = Some(WHITE);
    visuals.panel_fill = BLACK;
    visuals.window_fill = BLACK;
    visuals.extreme_bg_color = BLACK;
    visuals.faint_bg_color = SOFT;
    visuals.widgets.noninteractive.bg_fill = BLACK;
    visuals.widgets.inactive.bg_fill = BLACK;
    visuals.widgets.hovered.bg_fill = Color32::from_rgb(22, 22, 22);
    visuals.widgets.active.bg_fill = Color32::from_rgb(28, 28, 28);
    visuals.widgets.inactive.fg_stroke = Stroke::new(1.0_f32, WHITE);
    visuals.widgets.hovered.fg_stroke = Stroke::new(1.0_f32, WHITE);
    visuals.widgets.inactive.bg_stroke = Stroke::new(1.0_f32, WHITE);
    visuals.selection.bg_fill = Color32::from_rgb(40, 40, 40);
    visuals.window_stroke = Stroke::new(1.0_f32, HAIRLINE);
    ctx.set_visuals(visuals);
}

fn track(text: &str) -> String {
    let mut out = String::new();
    for (i, ch) in text.chars().enumerate() {
        if i > 0 {
            out.push('\u{2009}');
        }
        out.push(ch);
    }
    out
}

fn heading(text: &str, size: f32) -> RichText {
    RichText::new(text)
        .family(display_family())
        .size(size)
        .color(WHITE)
}

fn body(text: impl Into<String>, size: f32, color: Color32) -> RichText {
    RichText::new(text.into()).size(size).color(color)
}

enum InstallMsg {
    Progress(InstallProgress),
    Done(Result<setup_core::install::InstallResult, String>),
}

struct SetupApp {
    state: WizardState,
    options: CliOptions,
    embedded: Option<&'static [u8]>,
    rx: Option<Receiver<InstallMsg>>,
    step_started: f64,
    pending_done: Option<setup_core::install::InstallResult>,
    install_started: f64,
    progress_files: Vec<String>,
    shown_progress: f32,
}

impl SetupApp {
    fn new(edition: Edition, options: CliOptions, embedded: Option<&'static [u8]>) -> Self {
        let mut state = WizardState::new(edition);
        state.lang = options.lang;
        if let Some(path) = &options.labapi {
            state.apply_cli_labapi(path);
        }
        if let Some(scope) = &options.scope {
            state.scope = scope.clone();
        }
        state.selected = options.components.clone();
        state.force = options.force;
        Self {
            state,
            options,
            embedded,
            rx: None,
            step_started: 0.0,
            pending_done: None,
            install_started: 0.0,
            progress_files: Vec::new(),
            shown_progress: 0.0,
        }
    }

    fn t(&self, zh: &'static str, en: &'static str) -> &'static str {
        self.state.lang.t(zh, en)
    }

    fn start_install(&mut self) {
        let edition = self.state.edition;
        let options = self.options.clone();
        let embedded = self.embedded;
        let lang = self.state.lang;
        let force = self.state.force;
        let prefer15 = self.state.prefer15;
        let overwrite = options.overwrite_config;
        let layout = match self.state.layout() {
            Ok(v) => v,
            Err(e) => {
                self.state.error = Some(e.to_string());
                return;
            }
        };
        let components = match self.state.components() {
            Ok(v) => v,
            Err(e) => {
                self.state.error = Some(e.to_string());
                return;
            }
        };
        let (tx, rx) = mpsc::channel();
        self.rx = Some(rx);
        self.state.step = Step::Install;
        self.state.error = None;
        self.state.progress_ratio = 0.0;
        self.state.progress_label = "SLDataAPI.dll".into();
        self.progress_files.clear();
        self.shown_progress = 0.0;
        self.install_started = 0.0;
        self.pending_done = None;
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
                    overwrite_config: overwrite,
                    lang,
                },
                |p| {
                    let _ = tx_progress.send(InstallMsg::Progress(p));
                },
            );
            let _ = tx.send(InstallMsg::Done(result.map_err(|e| e.to_string())));
        });
    }

    fn paint_background(&self, ctx: &egui::Context) {
        let rect = ctx.screen_rect();
        let painter = ctx.layer_painter(egui::LayerId::background());
        painter.rect_filled(rect, 0.0, BLACK);
    }
}

fn ghost_button(ui: &mut egui::Ui, label: &str, min: Vec2) -> egui::Response {
    let (rect, response) = ui.allocate_exact_size(min, Sense::click());
    let hovered = response.hovered();
    let fill = if hovered { WHITE } else { Color32::TRANSPARENT };
    let fg = if hovered { BLACK } else { WHITE };
    ui.painter().rect_filled(rect, 22.0, fill);
    ui.painter()
        .rect_stroke(rect, 22.0, Stroke::new(1.0_f32, WHITE));
    ui.painter().text(
        rect.center(),
        Align2::CENTER_CENTER,
        track(&label.to_uppercase()),
        FontId::new(15.0, display_family()),
        fg,
    );
    if hovered {
        ui.ctx().set_cursor_icon(egui::CursorIcon::PointingHand);
    }
    response
}

fn text_field(ui: &mut egui::Ui, value: &mut String, hint: &str) {
    let width = ui.available_width().min(720.0);
    Frame::none()
        .fill(BLACK)
        .stroke(Stroke::new(1.0_f32, WHITE))
        .inner_margin(egui::Margin::symmetric(16.0, 12.0))
        .show(ui, |ui| {
            ui.add(
                egui::TextEdit::singleline(value)
                    .desired_width(width)
                    .hint_text(hint)
                    .frame(false)
                    .text_color(WHITE)
                    .font(FontId::new(20.0, FontFamily::Proportional)),
            );
        });
}

fn check_row(ui: &mut egui::Ui, selected: bool, title: &str, file: &str) -> bool {
    let width = ui.available_width();
    let (rect, response) = ui.allocate_exact_size(Vec2::new(width, 58.0), Sense::click());
    let hovered = response.hovered();
    if hovered {
        ui.painter().rect_filled(rect, 0.0, Color32::from_rgb(16, 16, 16));
        ui.ctx().set_cursor_icon(egui::CursorIcon::PointingHand);
    }
    let box_rect = Rect::from_min_size(rect.left_top() + Vec2::new(0.0, 18.0), Vec2::splat(18.0));
    if selected {
        ui.painter().rect_filled(box_rect, 0.0, WHITE);
    } else {
        ui.painter()
            .rect_stroke(box_rect, 0.0, Stroke::new(1.0_f32, WHITE));
    }
    ui.painter().text(
        Pos2::new(rect.left() + 34.0, rect.top() + 16.0),
        Align2::LEFT_TOP,
        title,
        FontId::new(18.0, FontFamily::Proportional),
        WHITE,
    );
    ui.painter().text(
        Pos2::new(rect.left() + 34.0, rect.top() + 36.0),
        Align2::LEFT_TOP,
        file,
        FontId::new(13.0, FontFamily::Proportional),
        MUTED,
    );
    response.clicked()
}

impl eframe::App for SetupApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        let now = ctx.input(|i| i.time);
        if self.step_started == 0.0 {
            self.step_started = now;
        }
        if self.state.step == Step::Install && self.install_started == 0.0 {
            self.install_started = now;
        }
        let mut finished = false;
        if let Some(rx) = &self.rx {
            while let Ok(msg) = rx.try_recv() {
                match msg {
                    InstallMsg::Progress(p) => {
                        self.state.progress_label = p.label.clone();
                        self.state.progress_ratio = if p.total == 0 {
                            0.0
                        } else {
                            p.current as f32 / p.total as f32
                        };
                        if !self.progress_files.iter().any(|name| name == &p.label) {
                            self.progress_files.push(p.label);
                        }
                    }
                    InstallMsg::Done(Ok(result)) => {
                        self.pending_done = Some(result);
                        self.state.progress_ratio = 1.0;
                        finished = true;
                    }
                    InstallMsg::Done(Err(err)) => {
                        self.state.error = Some(err);
                        self.state.step = Step::Review;
                        self.step_started = now;
                        finished = true;
                    }
                }
            }
        }
        if finished {
            self.rx = None;
        }
        if self.state.step == Step::Install {
            let target = if self.pending_done.is_some() {
                1.0
            } else {
                self.state.progress_ratio.max(0.06)
            };
            self.shown_progress += (target - self.shown_progress) * 0.045;
            if (target - self.shown_progress).abs() < 0.01 {
                self.shown_progress = target;
            }
        }
        if let Some(result) = self.pending_done.take() {
            let elapsed = now - self.install_started;
            if elapsed >= 2.0 && self.shown_progress >= 0.98 {
                self.state.result = Some(result);
                self.state.step = Step::Done;
                self.step_started = now;
            } else {
                self.pending_done = Some(result);
            }
        }

        let raw = ((now - self.step_started) / 0.78).clamp(0.0, 1.0) as f32;
        let fade = 1.0 - (1.0 - raw) * (1.0 - raw);
        let slide = (1.0 - fade) * 36.0;
        ctx.request_repaint();
        ctx.request_repaint_after(Duration::from_millis(16));
        self.paint_background(ctx);

        egui::TopBottomPanel::top("top")
            .frame(Frame::none().fill(Color32::TRANSPARENT).inner_margin(egui::Margin::symmetric(48.0, 22.0)))
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.label(heading(&track("SLDATAAPI"), 22.0));
                    ui.add_space(18.0);
                    ui.label(body(
                        match self.state.edition {
                            Edition::Offline => self.t("离线安装", "OFFLINE SETUP"),
                            Edition::Online => self.t("在线安装", "ONLINE SETUP"),
                        },
                        13.0,
                        MUTED,
                    ));
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if ghost_button(ui, "×", Vec2::new(42.0, 36.0)).clicked() {
                            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                        }
                        ui.add_space(10.0);
                        let lang_label = if self.state.lang == Lang::Zh { "EN" } else { "中文" };
                        if ghost_button(ui, lang_label, Vec2::new(72.0, 36.0)).clicked() {
                            self.state.toggle_lang();
                        }
                    });
                });
                let title_bar = ui.interact(ui.max_rect(), ui.id().with("drag"), Sense::drag());
                if title_bar.dragged() {
                    ctx.send_viewport_cmd(egui::ViewportCommand::StartDrag);
                }
                ui.add_space(18.0);
                ui.horizontal(|ui| {
                    let steps = self.state.visible_steps();
                    let current = self.state.visible_index();
                    for (i, step) in steps.iter().enumerate() {
                        let label = step_label(*step, self.state.lang);
                        let active = current == i;
                        let text = if self.state.lang == Lang::En {
                            track(&format!("{:02}  {label}", i + 1))
                        } else {
                            format!("{:02}  {label}", i + 1)
                        };
                        ui.label(
                            RichText::new(text)
                                .family(display_family())
                                .size(16.0)
                                .color(if active { WHITE } else { MUTED }),
                        );
                        if i + 1 != steps.len() {
                            ui.add_space(18.0);
                        }
                    }
                });
                ui.add_space(12.0);
                let y = ui.cursor().top();
                ui.painter().line_segment(
                    [Pos2::new(ui.max_rect().left(), y), Pos2::new(ui.max_rect().right(), y)],
                    Stroke::new(1.0_f32, HAIRLINE),
                );
            });

        egui::TopBottomPanel::bottom("nav")
            .frame(Frame::none().fill(Color32::TRANSPARENT).inner_margin(egui::Margin::symmetric(48.0, 22.0)))
            .show(ctx, |ui| {
                let y = ui.cursor().top();
                ui.painter().line_segment(
                    [Pos2::new(ui.max_rect().left(), y), Pos2::new(ui.max_rect().right(), y)],
                    Stroke::new(1.0_f32, HAIRLINE),
                );
                ui.add_space(16.0);
                ui.horizontal(|ui| {
                    if self.state.step != Step::Welcome
                        && self.state.step != Step::Install
                        && self.state.step != Step::Done
                    {
                        if ghost_button(ui, self.t("上一步", "BACK"), Vec2::new(140.0, 44.0)).clicked() {
                            self.state.retreat();
                            self.step_started = ctx.input(|i| i.time);
                        }
                    }
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        match self.state.step {
                            Step::Review => {
                                if ghost_button(ui, self.t("开始安装", "INSTALL"), Vec2::new(168.0, 44.0)).clicked()
                                {
                                    self.start_install();
                                    self.step_started = ctx.input(|i| i.time);
                                }
                            }
                            Step::Done => {
                                if ghost_button(ui, self.t("关闭", "CLOSE"), Vec2::new(140.0, 44.0)).clicked() {
                                    ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                                }
                            }
                            Step::Install => {}
                            _ => {
                                if ghost_button(ui, self.t("下一步", "NEXT"), Vec2::new(140.0, 44.0)).clicked() {
                                    if self.state.step == Step::Locate {
                                        if let Err(e) = self.state.confirm_locate() {
                                            self.state.error = Some(e.to_string());
                                            return;
                                        }
                                    }
                                    self.state.error = None;
                                    self.state.advance();
                                    self.step_started = ctx.input(|i| i.time);
                                }
                            }
                        }
                    });
                });
            });

        egui::CentralPanel::default()
            .frame(Frame::none().fill(Color32::TRANSPARENT).inner_margin(egui::Margin::symmetric(48.0, 28.0)))
            .show(ctx, |ui| {
                ui.add_space(slide);
                ui.ctx().tessellation_options_mut(|options| {
                    options.feathering = true;
                });
                ui.set_opacity(fade.max(0.08));
                if let Some(err) = &self.state.error {
                    ui.label(body(err, 15.0, WHITE));
                    ui.add_space(16.0);
                }
                match self.state.step {
                    Step::Welcome => {
                        ui.label(heading(
                            self.t("初始安装", "INITIAL SETUP"),
                            if self.state.lang == Lang::En { 72.0 } else { 56.0 },
                        ));
                        ui.add_space(14.0);
                        ui.label(body(
                            self.t(
                                "把当前构建的核心、模块和伴随插件写入 LabAPI，并准备初始配置。",
                                "Write the current core, modules, and companion plugins into LabAPI, then prepare the initial config.",
                            ),
                            18.0,
                            MUTED,
                        ));
                        ui.add_space(42.0);
                        let mut steps: Vec<&str> = Vec::new();
                        if !self.state.skip_locate {
                            steps.push(self.t("定位 LabAPI 目录", "LOCATE THE LABAPI DIRECTORY"));
                        }
                        steps.extend([
                            self.t("选择 GLOBAL 或端口作用域", "CHOOSE GLOBAL OR A PORT SCOPE"),
                            self.t("选择模块与伴随插件", "SELECT MODULES AND COMPANIONS"),
                            self.t("校验后写入文件和依赖", "VERIFY, THEN WRITE FILES AND DEPENDENCIES"),
                            self.t("重启后按清单检查", "CHECK THE LIST AFTER RESTART"),
                        ]);
                        for (index, label) in steps.iter().enumerate() {
                            ui.horizontal(|ui| {
                                ui.label(heading(&format!("{:02}", index + 1), 22.0));
                                ui.add_space(22.0);
                                ui.label(body(*label, 18.0, WHITE));
                            });
                            ui.add_space(16.0);
                        }
                    }
                    Step::Locate => {
                        ui.columns(2, |cols| {
                            cols[0].label(heading(self.t("定位目录", "LOCATE"), 48.0));
                            cols[0].add_space(12.0);
                            cols[0].label(body(
                                self.t(
                                    "没有在默认位置找到 LabAPI。请填写绝对路径，相对路径不会继续。",
                                    "LabAPI was not found in the default location. Enter an absolute path. Relative paths will not continue.",
                                ),
                                17.0,
                                MUTED,
                            ));
                            cols[0].add_space(36.0);
                            text_field(&mut cols[0], &mut self.state.labapi_input, ".../LabAPI");
                            cols[1].add_space(8.0);
                            info_block(
                                &mut cols[1],
                                self.t("写入位置", "WRITE TARGETS"),
                                &[
                                    self.t("plugins/<scope>/SLDataAPI.dll", "plugins/<scope>/SLDataAPI.dll"),
                                    self.t("plugins/<scope>/modules/", "plugins/<scope>/modules/"),
                                    self.t("configs/<scope>/SLDataAPI/config.yml", "configs/<scope>/SLDataAPI/config.yml"),
                                    self.t("dependencies/global/0Harmony.dll", "dependencies/global/0Harmony.dll"),
                                    self.t("dependencies/global/Newtonsoft.Json.dll", "dependencies/global/Newtonsoft.Json.dll"),
                                ],
                            );
                        });
                    }
                    Step::Scope => {
                        ui.columns(2, |cols| {
                            cols[0].label(heading(self.t("服务器作用域", "SERVER SCOPE"), 48.0));
                            cols[0].add_space(12.0);
                            cols[0].label(body(
                                self.t("使用 global，或填写端口，例如 7777。", "Use global, or enter a port such as 7777."),
                                17.0,
                                MUTED,
                            ));
                            cols[0].add_space(36.0);
                            text_field(&mut cols[0], &mut self.state.scope, "global / 7777");
                            cols[1].add_space(8.0);
                            info_block(
                                &mut cols[1],
                                self.t("当前作用域", "CURRENT SCOPE"),
                                &[
                                    self.t("global 对所有端口生效", "global applies to every port"),
                                    self.t("端口目录只作用于该服务器", "A port folder applies to that server only"),
                                    self.t("非法名称和路径穿越会被拒绝", "Unsafe names and path traversal are rejected"),
                                ],
                            );
                        });
                    }
                    Step::Components => {
                        ui.label(heading(self.t("模块与伴随插件", "COMPONENTS"), 48.0));
                        ui.add_space(10.0);
                        ui.label(body(
                            self.t(
                                "核心始终安装，不用勾选。下面每一项都是额外能力：看说明后再决定要不要。不勾选的模块和伴随插件不会写入。",
                                "The core is always installed and does not need a checkbox. Each item below is an extra feature. Read the note, then decide. Unchecked modules and companion plugins are not written.",
                            ),
                            16.0,
                            MUTED,
                        ));
                        ui.add_space(8.0);
                        ui.label(body(component_detail(&catalog::ALL[0], self.state.lang), 15.0, WHITE));
                        ui.add_space(8.0);
                        ui.label(body(
                            self.t(
                                "如果目标位置已经有同名插件，默认不会覆盖，安装会停下来。勾选“覆盖已存在的 DLL”后，才会在核对 SHA-256 之后替换插件。依赖文件若已存在，默认保留原文件；只有勾选覆盖时才会替换依赖。",
                                "If a plugin file already exists, the installer stops and does not overwrite it. Check “Overwrite existing DLLs” to replace plugins after the SHA-256 check. Existing dependency files are kept unless overwrite is selected.",
                            ),
                            15.0,
                            MUTED,
                        ));
                        ui.add_space(16.0);
                        egui::ScrollArea::vertical().show(ui, |ui| {
                            for component in catalog::ALL.iter().skip(1) {
                                let selected = self.state.selected.iter().any(|s| s == component.id);
                                let title = component_title(component, self.state.lang);
                                let detail = component_detail(component, self.state.lang);
                                if component_card(ui, selected, title, component.file_name, detail) {
                                    self.state.toggle_component(component.id);
                                }
                                ui.add_space(10.0);
                            }
                            ui.add_space(8.0);
                            let force = self.state.force;
                            if check_row(
                                ui,
                                force,
                                self.t("覆盖已存在的 DLL", "Overwrite existing DLLs"),
                                self.t(
                                    "不勾选：已有插件会让安装停下，已有依赖保持不动。勾选后才会替换。",
                                    "Unchecked: an existing plugin stops the install, and existing dependencies stay. Check this to replace them.",
                                ),
                            ) {
                                self.state.force = !self.state.force;
                            }
                        });
                    }
                    Step::Review => {
                        ui.label(heading(self.t("确认安装", "REVIEW"), 48.0));
                        ui.add_space(28.0);
                        ui.columns(2, |cols| {
                            review_line(&mut cols[0], "LABAPI", &self.state.labapi_input);
                            review_line(&mut cols[0], self.t("作用域", "SCOPE"), &self.state.scope);
                            let files: Vec<&str> = self
                                .state
                                .components()
                                .unwrap_or_default()
                                .iter()
                                .map(|c| c.file_name)
                                .collect();
                            cols[1].label(body(self.t("将写入的文件", "FILES TO WRITE"), 13.0, MUTED));
                            cols[1].add_space(8.0);
                            for file in files {
                                cols[1].label(body(file, 16.0, WHITE));
                                cols[1].add_space(6.0);
                            }
                            cols[1].add_space(8.0);
                            cols[1].label(body(self.t("依赖目录", "DEPENDENCIES"), 13.0, MUTED));
                            cols[1].add_space(6.0);
                            for dependency in catalog::DEPENDENCIES {
                                cols[1].label(body(dependency.file_name, 16.0, WHITE));
                                cols[1].add_space(6.0);
                            }
                        });
                        ui.add_space(12.0);
                        ui.label(body(
                            self.t(
                                "安装器会先核对 SHA-256，再写入插件和初始配置。口令不会显示在屏幕上。",
                                "The installer verifies SHA-256 before writing plugins and the initial config. The token is never shown on screen.",
                            ),
                            16.0,
                            MUTED,
                        ));
                    }
                    Step::Install => {
                        ui.label(heading(self.t("正在安装", "INSTALLING"), 48.0));
                        ui.add_space(10.0);
                        ui.label(body(
                            self.t("正在校验并写入文件", "Verifying and writing files"),
                            16.0,
                            MUTED,
                        ));
                        ui.add_space(36.0);
                        let percent = (self.shown_progress * 100.0).round() as i32;
                        ui.label(heading(&format!("{percent:02}%"), 64.0));
                        ui.add_space(18.0);
                        let width = ui.available_width();
                        let (rect, _) = ui.allocate_exact_size(Vec2::new(width, 10.0), Sense::hover());
                        ui.painter().rect_filled(rect, 0.0, Color32::from_rgb(42, 42, 42));
                        let mut filled = rect;
                        filled.set_width((rect.width() * self.shown_progress).max(10.0));
                        ui.painter().rect_filled(filled, 0.0, WHITE);
                        let glow_x = filled.right();
                        ui.painter().rect_filled(
                            Rect::from_center_size(Pos2::new(glow_x, rect.center().y), Vec2::new(18.0, 10.0)),
                            0.0,
                            WHITE,
                        );
                        ui.add_space(22.0);
                        let file = if self.state.progress_label.is_empty() {
                            "SLDataAPI.dll"
                        } else {
                            self.state.progress_label.as_str()
                        };
                        ui.label(heading(file, 28.0));
                        ui.add_space(18.0);
                        for name in self.progress_files.iter().rev().take(6) {
                            ui.label(body(name, 14.0, MUTED));
                            ui.add_space(4.0);
                        }
                    }
                    Step::Done => {
                        ui.label(heading(self.t("安装完成", "COMPLETE"), 48.0));
                        ui.add_space(12.0);
                        ui.label(body(
                            self.t("请重启专用服务器，然后按清单检查。", "Restart the dedicated server, then check the list."),
                            16.0,
                            MUTED,
                        ));
                        ui.add_space(24.0);
                        if let Some(result) = &self.state.result {
                            egui::ScrollArea::vertical().show(ui, |ui| {
                                for line in &result.checklist {
                                    ui.label(body(line, 15.0, WHITE));
                                    ui.add_space(8.0);
                                }
                            });
                        }
                    }
                }
            });
    }
}

fn component_title(component: &Component, lang: Lang) -> &'static str {
    if lang == Lang::Zh {
        component.display_zh
    } else {
        component.display_en
    }
}

fn component_detail(component: &Component, lang: Lang) -> &'static str {
    if lang == Lang::Zh {
        component.detail_zh
    } else {
        component.detail_en
    }
}

fn step_label(step: Step, lang: Lang) -> &'static str {
    match step {
        Step::Welcome => lang.t("开始", "START"),
        Step::Locate => lang.t("定位", "LOCATE"),
        Step::Scope => lang.t("作用域", "SCOPE"),
        Step::Components => lang.t("组件", "COMPONENTS"),
        Step::Review => lang.t("确认", "REVIEW"),
        Step::Install => lang.t("安装", "INSTALL"),
        Step::Done => lang.t("完成", "DONE"),
    }
}

fn component_card(ui: &mut egui::Ui, selected: bool, title: &str, file: &str, detail: &str) -> bool {
    let width = ui.available_width();
    let galley = ui.painter().layout(
        detail.to_string(),
        FontId::new(14.0, FontFamily::Proportional),
        MUTED,
        (width - 48.0).max(240.0),
    );
    let height = 62.0 + galley.size().y;
    let (rect, response) = ui.allocate_exact_size(Vec2::new(width, height), Sense::click());
    let hovered = response.hovered();
    if hovered {
        ui.painter().rect_filled(rect, 0.0, Color32::from_rgb(16, 16, 16));
        ui.ctx().set_cursor_icon(egui::CursorIcon::PointingHand);
    }
    let box_rect = Rect::from_min_size(rect.left_top() + Vec2::new(0.0, 16.0), Vec2::splat(18.0));
    if selected {
        ui.painter().rect_filled(box_rect, 0.0, WHITE);
    } else {
        ui.painter()
            .rect_stroke(box_rect, 0.0, Stroke::new(1.0_f32, WHITE));
    }
    ui.painter().text(
        Pos2::new(rect.left() + 34.0, rect.top() + 12.0),
        Align2::LEFT_TOP,
        title,
        FontId::new(18.0, FontFamily::Proportional),
        WHITE,
    );
    ui.painter().text(
        Pos2::new(rect.left() + 34.0, rect.top() + 34.0),
        Align2::LEFT_TOP,
        file,
        FontId::new(13.0, FontFamily::Proportional),
        MUTED,
    );
    ui.painter().galley(
        Pos2::new(rect.left() + 34.0, rect.top() + 54.0),
        galley,
        MUTED,
    );
    response.clicked()
}

fn review_line(ui: &mut egui::Ui, label: &str, value: &str) {
    ui.label(body(label, 13.0, MUTED));
    ui.add_space(4.0);
    ui.label(body(value, 20.0, WHITE));
    ui.add_space(18.0);
}

fn info_block(ui: &mut egui::Ui, title: &str, lines: &[&str]) {
    ui.label(body(title, 13.0, MUTED));
    ui.add_space(14.0);
    for line in lines {
        ui.label(body(*line, 16.0, WHITE));
        ui.add_space(10.0);
    }
}
