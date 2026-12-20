// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::sync::mpsc::{self, Receiver};
use std::thread;
use std::time::Duration;

use eframe::egui::{
    self, Color32, FontData, FontDefinitions, FontFamily, Frame, RichText, Stroke, Vec2,
};
use setup_core::catalog::{self, Edition};
use setup_core::cli::{self, CliOptions};
use setup_core::i18n::Lang;
use setup_core::install::{self, InstallProgress, InstallRequest};
use setup_core::wizard::{Step, WizardState};

const BLACK: Color32 = Color32::from_rgb(0, 0, 0);
const WHITE: Color32 = Color32::from_rgb(255, 255, 255);
const MUTED: Color32 = Color32::from_rgb(176, 176, 176);
const LINE: Color32 = Color32::from_rgb(64, 64, 64);

pub fn run(edition: Edition, options: CliOptions, embedded: Option<&'static [u8]>) -> Result<(), String> {
    let native = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([1040.0, 680.0])
            .with_min_inner_size([900.0, 600.0])
            .with_decorations(false)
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

fn install_fonts(ctx: &egui::Context) {
    let mut fonts = FontDefinitions::default();
    if let Some(bytes) = load_cjk_font() {
        fonts
            .font_data
            .insert("cjk".into(), FontData::from_owned(bytes));
        fonts
            .families
            .entry(FontFamily::Proportional)
            .or_default()
            .insert(0, "cjk".into());
        fonts
            .families
            .entry(FontFamily::Monospace)
            .or_default()
            .insert(0, "cjk".into());
    }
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

fn now_hint(ctx: &egui::Context) -> f64 {
    ctx.input(|i| i.time)
}

fn apply_theme(ctx: &egui::Context) {
    let mut visuals = egui::Visuals::dark();
    visuals.override_text_color = Some(WHITE);
    visuals.panel_fill = BLACK;
    visuals.window_fill = BLACK;
    visuals.extreme_bg_color = BLACK;
    visuals.faint_bg_color = Color32::from_rgb(12, 12, 12);
    visuals.widgets.noninteractive.bg_fill = BLACK;
    visuals.widgets.inactive.bg_fill = Color32::from_rgb(18, 18, 18);
    visuals.widgets.hovered.bg_fill = Color32::from_rgb(28, 28, 28);
    visuals.widgets.active.bg_fill = Color32::from_rgb(36, 36, 36);
    visuals.widgets.inactive.fg_stroke = Stroke::new(1.0_f32, WHITE);
    visuals.widgets.hovered.fg_stroke = Stroke::new(1.0_f32, WHITE);
    visuals.selection.bg_fill = Color32::from_rgb(40, 40, 40);
    visuals.window_stroke = Stroke::new(1.0_f32, LINE);
    ctx.set_visuals(visuals);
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
}

impl SetupApp {
    fn new(edition: Edition, options: CliOptions, embedded: Option<&'static [u8]>) -> Self {
        let mut state = WizardState::new(edition);
        state.lang = options.lang;
        if let Some(path) = &options.labapi {
            state.labapi_input = path.display().to_string();
        }
        if let Some(scope) = &options.scope {
            state.scope = scope.clone();
        }
        state.selected = options.components.clone();
        state.prefer15 = options.prefer15;
        state.force = options.force;
        Self {
            state,
            options,
            embedded,
            rx: None,
            step_started: 0.0,
            pending_done: None,
            install_started: 0.0,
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
}

impl eframe::App for SetupApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        if self.step_started == 0.0 {
            self.step_started = ctx.input(|i| i.time);
        }
        if self.state.step == Step::Install && self.install_started == 0.0 {
            self.install_started = ctx.input(|i| i.time);
        }
        let mut finished = false;
        if let Some(rx) = &self.rx {
            while let Ok(msg) = rx.try_recv() {
                match msg {
                    InstallMsg::Progress(p) => {
                        self.state.progress_label = p.label;
                        self.state.progress_ratio = if p.total == 0 {
                            0.0
                        } else {
                            p.current as f32 / p.total as f32
                        };
                    }
                    InstallMsg::Done(Ok(result)) => {
                        self.pending_done = Some(result);
                        self.state.progress_ratio = 1.0;
                        finished = true;
                    }
                    InstallMsg::Done(Err(err)) => {
                        self.state.error = Some(err);
                        self.state.step = Step::Review;
                        finished = true;
                    }
                }
            }
            ctx.request_repaint_after(Duration::from_millis(16));
        }
        if finished {
            self.rx = None;
        }
        if let Some(result) = self.pending_done.take() {
            let elapsed = now_hint(ctx) - self.install_started;
            if elapsed >= 0.7 {
                self.state.result = Some(result);
                self.state.step = Step::Done;
                self.step_started = ctx.input(|i| i.time);
            } else {
                self.pending_done = Some(result);
                ctx.request_repaint();
            }
        }

        let now = ctx.input(|i| i.time);
        let fade = ((now - self.step_started) / 0.22).clamp(0.0, 1.0) as f32;
        let slide = (1.0 - fade) * 10.0;
        if fade < 1.0 {
            ctx.request_repaint();
        }

        egui::TopBottomPanel::top("top")
            .frame(Frame::none().fill(BLACK).inner_margin(egui::Margin::symmetric(28.0, 18.0)))
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.label(RichText::new("SLDataAPI").size(22.0).color(WHITE));
                    ui.add_space(12.0);
                    ui.label(
                        RichText::new(match self.state.edition {
                            Edition::Offline => self.t("离线安装", "Offline setup"),
                            Edition::Online => self.t("在线安装", "Online setup"),
                        })
                        .size(14.0)
                        .color(MUTED),
                    );
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if ui
                            .add(egui::Button::new(RichText::new("×").color(WHITE)).fill(BLACK).stroke(Stroke::new(1.0_f32, LINE)))
                            .clicked()
                        {
                            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                        }
                        if ui
                            .add(egui::Button::new(RichText::new(if self.state.lang == Lang::Zh {
                                "EN"
                            } else {
                                "中文"
                            }).color(WHITE)).fill(BLACK).stroke(Stroke::new(1.0_f32, LINE)))
                            .clicked()
                        {
                            self.state.toggle_lang();
                        }
                    });
                });
                let title_bar = ui.interact(ui.max_rect(), ui.id().with("drag"), egui::Sense::drag());
                if title_bar.dragged() {
                    ctx.send_viewport_cmd(egui::ViewportCommand::StartDrag);
                }
                ui.add_space(10.0);
                ui.separator();
            });

        egui::SidePanel::left("steps")
            .exact_width(200.0)
            .frame(Frame::none().fill(BLACK).inner_margin(egui::Margin::symmetric(24.0, 20.0)))
            .show(ctx, |ui| {
                let labels = [
                    self.t("开始", "Start"),
                    self.t("定位", "Locate"),
                    self.t("作用域", "Scope"),
                    self.t("组件", "Components"),
                    self.t("确认", "Review"),
                    self.t("安装", "Install"),
                    self.t("完成", "Done"),
                ];
                for (i, label) in labels.iter().enumerate() {
                    let active = self.state.step.index() == i;
                    ui.label(
                        RichText::new(format!("{:02}  {label}", i + 1))
                            .color(if active { WHITE } else { MUTED })
                            .size(if active { 15.0 } else { 13.0 }),
                    );
                    ui.add_space(10.0);
                }
            });

        egui::TopBottomPanel::bottom("nav")
            .frame(Frame::none().fill(BLACK).inner_margin(egui::Margin::symmetric(28.0, 16.0)))
            .show(ctx, |ui| {
                ui.separator();
                ui.add_space(10.0);
                ui.horizontal(|ui| {
                    if self.state.step != Step::Welcome
                        && self.state.step != Step::Install
                        && self.state.step != Step::Done
                    {
                        if ui.button(self.t("上一步", "Back")).clicked() {
                            self.state.step = self.state.step.prev();
                            self.step_started = ctx.input(|i| i.time);
                        }
                    }
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        match self.state.step {
                            Step::Review => {
                                if ui.button(self.t("开始安装", "Install")).clicked() {
                                    self.start_install();
                                    self.step_started = ctx.input(|i| i.time);
                                }
                            }
                            Step::Done => {
                                if ui.button(self.t("关闭", "Close")).clicked() {
                                    ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                                }
                            }
                            Step::Install => {}
                            _ => {
                                if ui.button(self.t("下一步", "Next")).clicked() {
                                    if self.state.step == Step::Locate {
                                        if let Err(e) = self.state.layout() {
                                            self.state.error = Some(e.to_string());
                                            return;
                                        }
                                    }
                                    self.state.error = None;
                                    self.state.step = self.state.step.next();
                                    self.step_started = ctx.input(|i| i.time);
                                }
                            }
                        }
                    });
                });
            });

        egui::CentralPanel::default()
            .frame(Frame::none().fill(BLACK).inner_margin(egui::Margin::symmetric(28.0, 16.0)))
            .show(ctx, |ui| {
                ui.add_space(slide);
                ui.set_opacity(fade);
                if let Some(err) = &self.state.error {
                    ui.label(RichText::new(err).color(WHITE));
                    ui.add_space(8.0);
                    ui.separator();
                    ui.add_space(8.0);
                }
                match self.state.step {
                    Step::Welcome => {
                        ui.label(RichText::new(self.t("初始安装", "Initial setup")).size(28.0));
                        ui.add_space(12.0);
                        ui.label(
                            RichText::new(self.t(
                                "定位 LabAPI，选择作用域与组件，然后写入插件和初始配置。",
                                "Locate LabAPI, choose scope and components, then write plugins and initial config.",
                            ))
                            .color(MUTED),
                        );
                    }
                    Step::Locate => {
                        ui.label(RichText::new(self.t("LabAPI 目录", "LabAPI directory")).size(22.0));
                        ui.add_space(12.0);
                        ui.add(
                            egui::TextEdit::singleline(&mut self.state.labapi_input)
                                .desired_width(f32::INFINITY)
                                .hint_text(".../LabAPI"),
                        );
                    }
                    Step::Scope => {
                        ui.label(RichText::new(self.t("服务器作用域", "Server scope")).size(22.0));
                        ui.add_space(12.0);
                        ui.label(RichText::new(self.t("global 或端口，例如 7777", "global or a port such as 7777")).color(MUTED));
                        ui.add_space(8.0);
                        ui.text_edit_singleline(&mut self.state.scope);
                    }
                    Step::Components => {
                        ui.label(RichText::new(self.t("模块与伴随插件", "Modules and companions")).size(22.0));
                        ui.add_space(8.0);
                        ui.label(RichText::new(self.t("核心始终安装。", "The core is always installed.")).color(MUTED));
                        ui.add_space(12.0);
                        for component in catalog::ALL.iter().skip(1) {
                            let mut on = self.state.selected.iter().any(|s| s == component.id);
                            let label = if self.state.lang == Lang::Zh {
                                component.display_zh
                            } else {
                                component.display_en
                            };
                            if ui.checkbox(&mut on, label).changed() {
                                self.state.toggle_component(component.id);
                            }
                        }
                        ui.add_space(12.0);
                        let prefer_label = self.t("按 SCP:SL 15.0 选择资源", "Prefer SCP:SL 15.0 assets");
                        let force_label = self.t("覆盖已存在的 DLL", "Overwrite existing DLLs");
                        ui.checkbox(&mut self.state.prefer15, prefer_label);
                        ui.checkbox(&mut self.state.force, force_label);
                    }
                    Step::Review => {
                        ui.label(RichText::new(self.t("确认安装", "Review")).size(22.0));
                        ui.add_space(12.0);
                        ui.label(format!("LabAPI  {}", self.state.labapi_input));
                        ui.label(format!("{}  {}", self.t("作用域", "Scope"), self.state.scope));
                        let names: Vec<&str> = self
                            .state
                            .components()
                            .unwrap_or_default()
                            .iter()
                            .map(|c| {
                                if self.state.lang == Lang::Zh {
                                    c.display_zh
                                } else {
                                    c.display_en
                                }
                            })
                            .collect();
                        ui.label(format!("{}  {}", self.t("组件", "Components"), names.join(" · ")));
                    }
                    Step::Install => {
                        ui.label(RichText::new(self.t("正在安装", "Installing")).size(22.0));
                        ui.add_space(16.0);
                        let target = self.state.progress_ratio;
                        let shown = ui.ctx().animate_value_with_time(egui::Id::new("progress"), target, 0.25);
                        let width = ui.available_width();
                        let (rect, _) = ui.allocate_exact_size(Vec2::new(width, 2.0), egui::Sense::hover());
                        ui.painter().rect_filled(rect, 0.0, LINE);
                        let mut filled = rect;
                        filled.set_width(rect.width() * shown);
                        ui.painter().rect_filled(filled, 0.0, WHITE);
                        ui.add_space(12.0);
                        ui.label(RichText::new(&self.state.progress_label).color(MUTED));
                        ui.ctx().request_repaint();
                    }
                    Step::Done => {
                        ui.label(RichText::new(self.t("安装完成", "Install complete")).size(22.0));
                        ui.add_space(12.0);
                        if let Some(result) = &self.state.result {
                            for line in &result.checklist {
                                ui.label(RichText::new(line).color(WHITE));
                                ui.add_space(4.0);
                            }
                        }
                    }
                }
            });
    }
}
