//! Native desktop UI implementation for SLDataAPI Config Studio.
//!
//! Authored by DNTOF.

use std::collections::{HashMap, HashSet};
use std::path::PathBuf;
use std::sync::mpsc::{self, Receiver};
use std::thread;

use eframe::egui::{self, Align, Color32, Layout, Margin, RichText, Rounding, Stroke, Vec2};
use studio_core::{
    fetch_module_asset, format_unified_diff, is_file_enabled, is_section_enabled,
    ConfigSectionSchema, DiffKind, EndpointGrant, FetchReport, FieldSchema, FieldType, FieldValue,
    ModuleRuntimeState, ResolvedEndpointView, StudioResult, StudioWorkspace, APIKEY_FILE_ID,
    APIKEY_REL_PATH,
};
use studio_core::i18n::{self, UiLang};

use crate::theme::{self, Palette, ThemeMode};

const FILE_IDS: [&str; 4] = ["sldata", APIKEY_FILE_ID, "echo", "hitinf"];

const ENDPOINT_CATEGORIES: [&str; 8] = [
    "全部",
    "监听与数据",
    "控制面 ACL",
    "危险区",
    "回放",
    "语音服务",
    "命中统计",
    "模块扩展",
];

#[derive(Debug, Clone, PartialEq, Eq)]
enum NavTarget {
    Section { file_id: String, section_idx: usize },
    Endpoints,
    Modules,
    Backups,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum InspectorMode {
    Diff,
    FullYaml,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum StatusKind {
    Info,
    Success,
    Error,
}

enum UiAction {
    Reload { dir: Option<PathBuf>, demo: bool },
    SaveAll,
    Navigate(NavTarget),
    ClearSearch,
    SetValue {
        file_id: String,
        key: String,
        value: FieldValue,
    },
    ResetKey {
        file_id: String,
        key: String,
    },
    SetEndpointCatalog {
        key: String,
        enabled: bool,
    },
    SetDutyGrant {
        key: String,
        grant: EndpointGrant,
    },
    ResetEndpointItem {
        acl_key: Option<String>,
        config_toggle: Option<(String, String)>,
    },
    ToggleRevealSecret(String),
    ToggleModuleDemo(String),
    FetchModule(String),
    RefreshBackups,
    PreviewBackup(String),
    RestoreBackup {
        snapshot_id: String,
        file_id: String,
    },
    SetInspectorFile(String),
    SetInspectorMode(InspectorMode),
    CopyInspectorText(String),
}

/// Main `eframe::App` state wrapping the shared `StudioWorkspace`.
pub struct StudioApp {
    workspace: StudioWorkspace,
    theme: ThemeMode,
    dir_input: String,
    force_demo: bool,
    search_query: String,
    endpoint_category: String,
    endpoint_search: String,
    nav: NavTarget,
    inspector_open: bool,
    inspector_mode: InspectorMode,
    inspector_file_id: String,
    logs_open: bool,
    revealed_secrets: HashSet<String>,
    new_list_inputs: HashMap<String, String>,
    selected_backup_id: Option<String>,
    backup_preview_cache: Option<(String, String)>,
    status_banner: Option<(StatusKind, String)>,
    fetching_module: Option<String>,
    fetch_rx: Option<Receiver<(String, StudioResult<FetchReport>)>>,
    lang: UiLang,
}

impl StudioApp {
    pub fn new(
        workspace: StudioWorkspace,
        initial_dir: Option<PathBuf>,
        force_demo: bool,
        loaded_font: Option<PathBuf>,
        lang_override: Option<UiLang>,
    ) -> Self {
        let lang = lang_override.unwrap_or_else(|| studio_core::i18n::initial_lang(&workspace));
        let dir_input = initial_dir
            .as_ref()
            .map(|p| p.display().to_string())
            .or_else(|| {
                workspace
                    .env
                    .labapi_root
                    .as_ref()
                    .map(|p| p.display().to_string())
            })
            .unwrap_or_default();

        let status_banner = if let Some(font_path) = loaded_font {
            let name = font_path
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or("system-cjk");
            Some((
                StatusKind::Info,
                format!("{}（已加载中文字体：{name}）", workspace.env.detect_note),
            ))
        } else {
            Some((
                StatusKind::Info,
                format!(
                    "{}（未找到系统 CJK 字体，部分中文可能无法正常显示）",
                    workspace.env.detect_note
                ),
            ))
        };

        Self {
            workspace,
            theme: ThemeMode::Light,
            dir_input,
            force_demo,
            search_query: String::new(),
            endpoint_category: "全部".to_string(),
            endpoint_search: String::new(),
            nav: NavTarget::Section {
                file_id: "sldata".to_string(),
                section_idx: 0,
            },
            inspector_open: true,
            inspector_mode: InspectorMode::Diff,
            inspector_file_id: "sldata".to_string(),
            logs_open: true,
            revealed_secrets: HashSet::new(),
            new_list_inputs: HashMap::new(),
            selected_backup_id: None,
            backup_preview_cache: None,
            status_banner,
            fetching_module: None,
            fetch_rx: None,
            lang,
        }
    }

    /// Translates interface text for the current language.
    fn t(&self, text: &str) -> String {
        studio_core::i18n::loc(self.lang, text).into_owned()
    }

    fn inspector_file_path<'a>(&'a self, file_id: &'a str) -> &'a str {
        if file_id == APIKEY_FILE_ID {
            APIKEY_REL_PATH
        } else {
            self.workspace
                .schema
                .file_by_id(file_id)
                .map(|f| f.path.as_str())
                .unwrap_or(file_id)
        }
    }

    fn parse_dir_input(&self) -> Option<PathBuf> {
        let trimmed = self.dir_input.trim();
        if trimmed.is_empty() {
            None
        } else {
            Some(PathBuf::from(trimmed))
        }
    }

    fn poll_background_fetch(&mut self) {
        let result = match &self.fetch_rx {
            Some(rx) => match rx.try_recv() {
                Ok(msg) => Some(msg),
                Err(mpsc::TryRecvError::Empty) => None,
                Err(mpsc::TryRecvError::Disconnected) => Some((
                    self.fetching_module.clone().unwrap_or_default(),
                    Err(studio_core::StudioError::Network(
                        "后台拉取线程意外结束".to_string(),
                    )),
                )),
            },
            None => None,
        };

        if let Some((module_id, fetch_res)) = result {
            self.fetching_module = None;
            self.fetch_rx = None;

            match fetch_res {
                Ok(report) => {
                    let message = report.message.clone();
                    let state = self
                        .workspace
                        .module_states
                        .entry(module_id.clone())
                        .or_insert_with(|| ModuleRuntimeState {
                            id: module_id.clone(),
                            installed: true,
                            detected_file: None,
                            version_hint: None,
                            last_sha256: None,
                            status_message: String::new(),
                        });
                    state.installed = true;
                    if let Some(target_path) = report.target_path {
                        state.detected_file = Some(target_path);
                    }
                    state.version_hint = Some(report.release_tag);
                    state.last_sha256 = Some(report.sha256);
                    state.status_message = message.clone();
                    self.workspace.logs.push(format!("[拉取] {message}"));
                    self.status_banner = Some((StatusKind::Success, message));
                }
                Err(err) => {
                    let msg = format!("拉取模块 {module_id} 失败：{err}");
                    if let Some(state) = self.workspace.module_states.get_mut(&module_id) {
                        state.status_message = msg.clone();
                    }
                    self.workspace.logs.push(format!("[错误] {msg}"));
                    self.status_banner = Some((StatusKind::Error, msg));
                }
            }
        }
    }

    fn apply_actions(&mut self, ctx: &egui::Context, actions: Vec<UiAction>) {
        for action in actions {
            match action {
                UiAction::Reload { dir, demo } => {
                    match StudioWorkspace::load(dir.as_deref(), demo) {
                        Ok(ws) => {
                            let note = ws.env.detect_note.clone();
                            self.force_demo = demo;
                            self.workspace = ws;
                            self.selected_backup_id = None;
                            self.backup_preview_cache = None;
                            self.status_banner = Some((StatusKind::Info, note));
                        }
                        Err(err) => {
                            self.status_banner = Some((
                                StatusKind::Error,
                                format!("重新加载工作区失败：{err}"),
                            ));
                        }
                    }
                }
                UiAction::SaveAll => match self.workspace.save_all_with_backup() {
                    Ok(report) => {
                        let msg = if report.demo_mode {
                            format!(
                                "演示快照已保存：更新 {} 个文件，生成 {} 份内存备份，跳过 {} 个未安装模块文件。",
                                report.saved_files.len(),
                                report.created_backups.len(),
                                report.skipped_files.len()
                            )
                        } else {
                            format!(
                                "已写入磁盘并完成备份：更新 {} 个文件，生成 {} 份 .bak 备份，跳过 {} 个未安装模块文件。",
                                report.saved_files.len(),
                                report.created_backups.len(),
                                report.skipped_files.len()
                            )
                        };
                        self.backup_preview_cache = None;
                        self.status_banner = Some((StatusKind::Success, msg));
                    }
                    Err(err) => {
                        self.status_banner =
                            Some((StatusKind::Error, format!("保存失败：{err}")));
                    }
                },
                UiAction::Navigate(target) => {
                    match target {
                        NavTarget::Section { ref file_id, .. } => {
                            self.inspector_file_id = file_id.clone();
                            self.search_query.clear();
                        }
                        NavTarget::Endpoints => {
                            self.inspector_file_id = APIKEY_FILE_ID.to_string();
                            self.search_query.clear();
                        }
                        NavTarget::Backups => {
                            self.refresh_backup_selection();
                        }
                        NavTarget::Modules => {}
                    }
                    self.nav = target;
                }
                UiAction::ClearSearch => {
                    self.search_query.clear();
                }
                UiAction::SetValue {
                    file_id,
                    key,
                    value,
                } => {
                    if let Err(err) = self.workspace.set_value(&file_id, &key, value) {
                        self.status_banner =
                            Some((StatusKind::Error, format!("修改失败：{err}")));
                    }
                }
                UiAction::ResetKey { file_id, key } => {
                    if let Err(err) = self.workspace.reset_key(&file_id, &key) {
                        self.status_banner =
                            Some((StatusKind::Error, format!("还原失败：{err}")));
                    } else {
                        self.status_banner = Some((
                            StatusKind::Info,
                            format!("已还原 {file_id}.{key} 到基线值。"),
                        ));
                    }
                }
                UiAction::SetEndpointCatalog { key, enabled } => {
                    if let Err(err) = self.workspace.set_endpoint_catalog(&key, enabled) {
                        self.status_banner =
                            Some((StatusKind::Error, format!("更新端点开关失败：{err}")));
                    }
                }
                UiAction::SetDutyGrant { key, grant } => {
                    if let Err(err) = self.workspace.set_duty_grant(&key, grant) {
                        self.status_banner =
                            Some((StatusKind::Error, format!("更新值班模板权限失败：{err}")));
                    }
                }
                UiAction::ResetEndpointItem {
                    acl_key,
                    config_toggle,
                } => {
                    let mut first_err = None;
                    if let Some(ref k) = acl_key {
                        if let Err(err) = self.workspace.reset_endpoint_catalog(k) {
                            first_err = Some(err);
                        }
                        if first_err.is_none() {
                            if let Err(err) = self.workspace.reset_duty_grant(k) {
                                first_err = Some(err);
                            }
                        }
                    }
                    if first_err.is_none() {
                        if let Some((ref f, ref k)) = config_toggle {
                            if let Err(err) = self.workspace.reset_key(f, k) {
                                first_err = Some(err);
                            }
                        }
                    }
                    if let Some(err) = first_err {
                        self.status_banner =
                            Some((StatusKind::Error, format!("还原端点失败：{err}")));
                    } else {
                        self.status_banner = Some((
                            StatusKind::Info,
                            "已还原该端点配置至基线值。".to_string(),
                        ));
                    }
                }
                UiAction::ToggleRevealSecret(full_id) => {
                    if !self.revealed_secrets.remove(&full_id) {
                        self.revealed_secrets.insert(full_id);
                    }
                }
                UiAction::ToggleModuleDemo(module_id) => {
                    match self.workspace.toggle_module_installed(&module_id) {
                        Ok(enabled) => {
                            let label = if enabled { "已安装" } else { "未安装" };
                            self.status_banner = Some((
                                StatusKind::Info,
                                format!("演示模式：模块 {module_id} 当前状态为「{label}」。"),
                            ));
                        }
                        Err(err) => {
                            self.status_banner =
                                Some((StatusKind::Error, format!("切换模块失败：{err}")));
                        }
                    }
                }
                UiAction::FetchModule(module_id) => {
                    if self.fetching_module.is_some() {
                        continue;
                    }
                    if self.workspace.env.demo_mode {
                        match self.workspace.fetch_and_verify_module(&module_id) {
                            Ok(msg) => {
                                self.status_banner = Some((StatusKind::Success, msg));
                            }
                            Err(err) => {
                                self.status_banner = Some((
                                    StatusKind::Error,
                                    format!("模拟拉取失败：{err}"),
                                ));
                            }
                        }
                    } else if let Some(module) = self.workspace.schema.module_by_id(&module_id) {
                        let module_cloned = module.clone();
                        let env_cloned = self.workspace.env.clone();
                        let ctx_clone = ctx.clone();
                        let mod_id_clone = module_id.clone();
                        let (tx, rx) = mpsc::channel();
                        self.fetching_module = Some(module_id.clone());
                        self.fetch_rx = Some(rx);
                        self.status_banner = Some((
                            StatusKind::Info,
                            format!("正在后台拉取并校验 {}...", module_cloned.name),
                        ));

                        thread::spawn(move || {
                            let res = fetch_module_asset(&env_cloned, &module_cloned);
                            let _ = tx.send((mod_id_clone, res));
                            ctx_clone.request_repaint();
                        });
                    }
                }
                UiAction::RefreshBackups => {
                    self.backup_preview_cache = None;
                    self.refresh_backup_selection();
                    self.status_banner = Some((StatusKind::Info, "已刷新备份快照列表。".into()));
                }
                UiAction::PreviewBackup(snapshot_id) => {
                    self.load_backup_preview(&snapshot_id);
                }
                UiAction::RestoreBackup {
                    snapshot_id,
                    file_id,
                } => match self.workspace.restore_backup(&snapshot_id) {
                    Ok(()) => {
                        self.inspector_file_id = file_id.clone();
                        self.inspector_mode = InspectorMode::Diff;
                        self.inspector_open = true;
                        self.status_banner = Some((
                            StatusKind::Success,
                            format!("已恢复快照到工作区（{file_id}），右侧已切换为基线 Diff 对比。"),
                        ));
                    }
                    Err(err) => {
                        self.status_banner =
                            Some((StatusKind::Error, format!("恢复快照失败：{err}")));
                    }
                },
                UiAction::SetInspectorFile(file_id) => {
                    self.inspector_file_id = file_id;
                }
                UiAction::SetInspectorMode(mode) => {
                    self.inspector_mode = mode;
                }
                UiAction::CopyInspectorText(text) => {
                    ctx.copy_text(text);
                    self.status_banner =
                        Some((StatusKind::Success, "已复制当前检查器视图内容到剪贴板。".into()));
                }
            }
        }
    }

    fn refresh_backup_selection(&mut self) {
        let list = self.workspace.list_all_backups();
        if let Some(selected) = &self.selected_backup_id {
            if !list.iter().any(|b| &b.id == selected) {
                self.selected_backup_id = list.first().map(|b| b.id.clone());
                self.backup_preview_cache = None;
            }
        } else {
            self.selected_backup_id = list.first().map(|b| b.id.clone());
        }

        if let Some(id) = self.selected_backup_id.clone() {
            if self
                .backup_preview_cache
                .as_ref()
                .is_none_or(|(cached_id, _)| cached_id != &id)
            {
                self.load_backup_preview(&id);
            }
        }
    }

    fn load_backup_preview(&mut self, snapshot_id: &str) {
        self.selected_backup_id = Some(snapshot_id.to_string());
        match self.workspace.preview_backup(snapshot_id) {
            Ok(content) => {
                self.backup_preview_cache = Some((snapshot_id.to_string(), content));
            }
            Err(err) => {
                self.backup_preview_cache = Some((
                    snapshot_id.to_string(),
                    format!("# 读取备份内容失败：{err}\n"),
                ));
            }
        }
    }

    fn section_modified_count(&self, file_id: &str, section: &ConfigSectionSchema) -> usize {
        section
            .fields
            .iter()
            .filter(|f| self.workspace.is_key_modified(file_id, &f.key))
            .count()
    }

    fn render_top_bar(&mut self, ctx: &egui::Context, p: &Palette, actions: &mut Vec<UiAction>) {
        let modified_total = self.workspace.modified_count();
        let demo_mode = self.workspace.env.demo_mode;
        let game_version = self.workspace.env.game_version.clone();

        egui::TopBottomPanel::top("top_bar")
            .frame(
                egui::Frame::none()
                    .fill(p.card_bg)
                    .stroke(Stroke::new(1.0_f32, p.border))
                    .inner_margin(Margin::symmetric(12.0, 8.0)),
            )
            .show(ctx, |ui| {
                ui.horizontal_wrapped(|ui| {
                    ui.spacing_mut().item_spacing = Vec2::new(8.0, 6.0);

                    ui.label(
                        RichText::new("SLDataAPI Config Studio")
                            .strong()
                            .size(14.5)
                            .color(p.text),
                    );

                    ui.separator();

                    // Directory path input.
                    let dir_hint = self.t("LabAPI 目录（留空自动探测）");
                    let dir_edit = egui::TextEdit::singleline(&mut self.dir_input)
                        .hint_text(&dir_hint)
                        .desired_width(220.0);
                    let dir_resp = ui.add(dir_edit);
                    if dir_resp.lost_focus() && ui.input(|i| i.key_pressed(egui::Key::Enter)) {
                        actions.push(UiAction::Reload {
                            dir: self.parse_dir_input(),
                            demo: self.force_demo,
                        });
                    }

                    if ui.button(&self.t("重新探测")).clicked() {
                        actions.push(UiAction::Reload {
                            dir: self.parse_dir_input(),
                            demo: self.force_demo,
                        });
                    }

                    let mut demo_toggle = self.force_demo;
                    if ui.checkbox(&mut demo_toggle, &self.t("演示模式")).changed() {
                        self.force_demo = demo_toggle;
                        actions.push(UiAction::Reload {
                            dir: self.parse_dir_input(),
                            demo: demo_toggle,
                        });
                    }

                    // Read-only detected game version badge (never manually switchable).
                    theme::pill_badge(
                        ui,
                        &self.t(&format!("已探测: {game_version}")),
                        p.accent,
                        p.accent_soft,
                        p.accent,
                    );

                    // Locked server scope (port directory first, global fallback). Read-only.
                    if !self.workspace.env.demo_mode {
                        let scope_label = self.workspace.env.scope_label();
theme::pill_badge(ui, &scope_label, p.muted_text, p.sidebar_bg, p.border);
                    }

                    // Unsaved modification counter.
                    let (mod_fg, mod_bg, mod_border) = if modified_total > 0 {
                        (p.warn, p.warn_soft, p.warn)
                    } else {
                        (p.muted_text, p.sidebar_bg, p.border)
                    };
                    theme::pill_badge(
                        ui,
                        &self.t(&format!("未保存: {modified_total}")),
                        mod_fg,
                        mod_bg,
                        mod_border,
                    );

                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        let save_label = if demo_mode {
                            &self.t("保存快照（演示）")
                        } else {
                            &self.t("写入磁盘并自动备份")
                        };
                        let save_btn = egui::Button::new(
                            RichText::new(save_label)
                                .strong()
                                .color(p.on_accent),
                        )
                        .fill(p.accent)
                        .stroke(Stroke::new(1.0_f32, p.accent));
                        if ui.add(save_btn).clicked() {
                            actions.push(UiAction::SaveAll);
                        }

                        if ui.button("中 / EN").clicked() {
                            self.lang = self.lang.toggled();
                        }

                        if ui.button(&self.t(self.theme.switch_button_label())).clicked() {
                            self.theme.toggle();
                            theme::apply_theme(ctx, self.theme);
                        }

                        let insp_label = if self.inspector_open {
                            &self.t("隐藏检查器")
                        } else {
                            &self.t("显示检查器")
                        };
                        if ui.button(insp_label).clicked() {
                            self.inspector_open = !self.inspector_open;
                        }
                    });
                });

                // Status strip below controls.
                if let Some((kind, ref msg)) = self.status_banner {
                    ui.add_space(4.0);
                    let (fg, bg) = match kind {
                        StatusKind::Info => (p.muted_text, p.sidebar_bg),
                        StatusKind::Success => (p.success, p.success_soft),
                        StatusKind::Error => (p.danger, p.danger_soft),
                    };
                    egui::Frame::none()
                        .fill(bg)
                        .stroke(Stroke::new(1.0_f32, p.border))
                        .rounding(Rounding::same(4.0))
                        .inner_margin(Margin::symmetric(8.0, 4.0))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.label(RichText::new(self.t(msg)).size(12.0).color(fg));
                        });
                }
            });
    }

    fn render_sidebar(&mut self, ctx: &egui::Context, p: &Palette, actions: &mut Vec<UiAction>) {
        egui::SidePanel::left("nav_panel")
            .resizable(false)
            .exact_width(250.0)
            .frame(
                egui::Frame::none()
                    .fill(p.sidebar_bg)
                    .stroke(Stroke::new(1.0_f32, p.border))
                    .inner_margin(Margin::symmetric(10.0, 10.0)),
            )
            .show(ctx, |ui| {
                // Live search box.
                let query_empty = self.search_query.is_empty();
                ui.horizontal(|ui| {
                    let search_hint = self.t("搜索中文名 / YAML 键 / 说明...");
                    let edit = egui::TextEdit::singleline(&mut self.search_query)
                        .hint_text(&search_hint)
                        .desired_width(if query_empty {
                            ui.available_width()
                        } else {
                            ui.available_width() - 28.0
                        });
                    ui.add(edit);
                    if !query_empty && ui.small_button("×").clicked() {
                        actions.push(UiAction::ClearSearch);
                    }
                });
                ui.add_space(8.0);

                let installed_map = self.workspace.installed_module_map();

                egui::ScrollArea::vertical()
                    .id_salt("sidebar_scroll")
                    .auto_shrink([false, false])
                    .show(ui, |ui| {
                        // 1. Core configuration (first 4 SLDataAPI sections where module is None).
                        sidebar_group_header(ui, p, &self.t("核心配置"));
                        if let Some(sldata) = self.workspace.schema.file_by_id("sldata") {
                            for (idx, sec) in sldata.sections.iter().enumerate() {
                                if sec.module.is_some() {
                                    continue;
                                }
                                let active = self.search_query.trim().is_empty()
                                    && self.nav
                                        == NavTarget::Section {
                                            file_id: "sldata".to_string(),
                                            section_idx: idx,
                                        };
                                let mod_count = self.section_modified_count("sldata", sec);
                                if sidebar_nav_row(
                                    ui,
                                    p,
                                    active,
                                    i18n::section_title(self.lang, "sldata", &sec.title).as_ref(),
                                    None,
                                    None,
                                    mod_count,
                                ) {
                                    actions.push(UiAction::Navigate(NavTarget::Section {
                                        file_id: "sldata".to_string(),
                                        section_idx: idx,
                                    }));
                                }
                            }
                        }

                        ui.add_space(10.0);

                        // 2. In-repo submodules & legacy compat sections.
                        sidebar_group_header(ui, p, &self.t("仓内模块"));
                        if let Some(sldata) = self.workspace.schema.file_by_id("sldata") {
                            for (idx, sec) in sldata.sections.iter().enumerate() {
                                let Some(mod_id) = sec.module.as_deref() else {
                                    continue;
                                };
                                let installed = installed_map.get(mod_id).copied().unwrap_or(false);
                                let dot_color = if installed { p.success } else { p.muted_text };
                                let (label, badge) = match mod_id {
                                    "danger" => (self.t("DangerZone 危险区"), Some(self.t("须配核心"))),
                                    "replay" => (self.t("Replay 回合回放"), None),
                                    "displaykit" => (self.t("DisplayKit 屏幕显示"), None),
                                    "webdav" => (self.t("WebDav 网盘上传"), None),
                                    "echo" => (self.t("旧兼容 · 语音 (EchoExpress)"), None),
                                    "hitinf" => (self.t("旧兼容 · 命中 (HitINF)"), None),
                                    _ => (sec.title.clone(), None),
                                };
                                let active = self.search_query.trim().is_empty()
                                    && self.nav
                                        == NavTarget::Section {
                                            file_id: "sldata".to_string(),
                                            section_idx: idx,
                                        };
                                let mod_count = self.section_modified_count("sldata", sec);
                                if sidebar_nav_row(
                                    ui,
                                    p,
                                    active,
                                    &label,
                                    badge.as_deref(),
                                    Some(dot_color),
                                    mod_count,
                                ) {
                                    actions.push(UiAction::Navigate(NavTarget::Section {
                                        file_id: "sldata".to_string(),
                                        section_idx: idx,
                                    }));
                                }
                            }
                        }

                        ui.add_space(10.0);

                        // 3. Independent companion plugins (EchoExpress & HitINF).
                        sidebar_group_header(ui, p, &self.t("独立项目"));
                        for (file_id, display_name) in
                            [("echo", "EchoExpress"), ("hitinf", "HitINF")]
                        {
                            let Some(file) = self.workspace.schema.file_by_id(file_id) else {
                                continue;
                            };
                            let file_installed = is_file_enabled(file, &installed_map);
                            let dot_color = if file_installed {
                                p.success
                            } else {
                                p.muted_text
                            };
                            let file_mod_count = self.workspace.file_modified_count(file_id);

                            ui.horizontal(|ui| {
                                ui.add_space(4.0);
                                theme::status_dot(ui, dot_color);
                                ui.label(
                                    RichText::new(display_name)
                                        .strong()
                                        .size(12.5)
                                        .color(p.text),
                                );
                                if file_mod_count > 0 {
                                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                        theme::pill_badge(
                                            ui,
                                            &file_mod_count.to_string(),
                                            p.accent,
                                            p.accent_soft,
                                            p.accent,
                                        );
                                    });
                                }
                            });

                            for (idx, sec) in file.sections.iter().enumerate() {
                                let localized_title =
                                    i18n::section_title(self.lang, file_id, &sec.title).into_owned();
                                let short_title = localized_title
                                    .split(if self.lang == UiLang::En { " - " } else { "·" })
                                    .nth(1)
                                    .map(str::trim)
                                    .unwrap_or(&localized_title)
                                    .to_string();
                                let active = self.search_query.trim().is_empty()
                                    && self.nav
                                        == NavTarget::Section {
                                            file_id: file_id.to_string(),
                                            section_idx: idx,
                                        };
                                let mod_count = self.section_modified_count(file_id, sec);
                                ui.horizontal(|ui| {
                                    ui.add_space(10.0);
                                    if sidebar_nav_row(
                                        ui,
                                        p,
                                        active,
                                        &short_title,
                                        None,
                                        None,
                                        mod_count,
                                    ) {
                                        actions.push(UiAction::Navigate(NavTarget::Section {
                                            file_id: file_id.to_string(),
                                            section_idx: idx,
                                        }));
                                    }
                                });
                            }
                            ui.add_space(4.0);
                        }

                        ui.add_space(8.0);

                        // 4. Tools section.
                        sidebar_group_header(ui, p, &self.t("工具"));
                        let endpoints_active =
                            self.search_query.trim().is_empty() && self.nav == NavTarget::Endpoints;
                        let endpoints_mod_count = self.workspace.apikey_modified_count();
                        if sidebar_nav_row(
                            ui,
                            p,
                            endpoints_active,
                            &self.t("端点配置"),
                            None,
                            None,
                            endpoints_mod_count,
                        ) {
                            actions.push(UiAction::Navigate(NavTarget::Endpoints));
                        }

                        let modules_label =
                            &self.t(&format!("模块管理与拉取 ({})", self.workspace.schema.modules.len()));
                        let modules_active =
                            self.search_query.trim().is_empty() && self.nav == NavTarget::Modules;
                        if sidebar_nav_row(ui, p, modules_active, &modules_label, None, None, 0) {
                            actions.push(UiAction::Navigate(NavTarget::Modules));
                        }

                        let backup_count = self.workspace.backups.len();
                        let backups_active =
                            self.search_query.trim().is_empty() && self.nav == NavTarget::Backups;
                        let backups_label = if backup_count > 0 {
                            &self.t(&format!("备份与回滚 ({backup_count})"))
                        } else {
                            &self.t("备份与回滚").to_string()
                        };
                        if sidebar_nav_row(ui, p, backups_active, &backups_label, None, None, 0) {
                            actions.push(UiAction::Navigate(NavTarget::Backups));
                        }
                    });
            });
    }

    fn render_inspector(&mut self, ctx: &egui::Context, p: &Palette, actions: &mut Vec<UiAction>) {
        if !self.inspector_open {
            return;
        }

        egui::SidePanel::right("inspector_panel")
            .resizable(true)
            .default_width(360.0)
            .min_width(280.0)
            .frame(
                egui::Frame::none()
                    .fill(p.sidebar_bg)
                    .stroke(Stroke::new(1.0_f32, p.border))
                    .inner_margin(Margin::symmetric(10.0, 10.0)),
            )
            .show(ctx, |ui| {
                // Header mode switch + copy button.
                ui.horizontal(|ui| {
                    let diff_btn = egui::SelectableLabel::new(
                        self.inspector_mode == InspectorMode::Diff,
                        "YAML Diff",
                    );
                    if ui.add(diff_btn).clicked() {
                        actions.push(UiAction::SetInspectorMode(InspectorMode::Diff));
                    }

                    let full_btn = egui::SelectableLabel::new(
                        self.inspector_mode == InspectorMode::FullYaml,
                        &self.t("完整 YAML"),
                    );
                    if ui.add(full_btn).clicked() {
                        actions.push(UiAction::SetInspectorMode(InspectorMode::FullYaml));
                    }

                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ui.button(&self.t("复制当前视图")).clicked() {
                            let text = match self.inspector_mode {
                                InspectorMode::Diff => {
                                    let file_path = self.inspector_file_path(&self.inspector_file_id);
                                    let base = self
                                        .workspace
                                        .render_baseline_yaml(&self.inspector_file_id);
                                    let curr = self.workspace.render_yaml(&self.inspector_file_id);
                                    let diff_text = format_unified_diff(file_path, &base, &curr);
                                    if diff_text.is_empty() {
                                        self.t("# 当前无未保存变更\n")
                                    } else {
                                        diff_text
                                    }
                                }
                                InspectorMode::FullYaml => {
                                    self.workspace.render_yaml(&self.inspector_file_id)
                                }
                            };
                            actions.push(UiAction::CopyInspectorText(text));
                        }
                    });
                });

                ui.add_space(6.0);

                // File selector tabs.
                ui.horizontal_wrapped(|ui| {
                    for file_id in FILE_IDS {
                        let file_path = self.inspector_file_path(file_id);
                        let count = self.workspace.file_modified_count(file_id);
                        let label = if count > 0 {
                            format!("{file_path} ({count})")
                        } else {
                            file_path.to_string()
                        };
                        let selected = self.inspector_file_id == file_id;
                        if ui.selectable_label(selected, label).clicked() {
                            actions.push(UiAction::SetInspectorFile(file_id.to_string()));
                        }
                    }
                });

                ui.add_space(6.0);

                // Reserve bottom height for collapsible logs drawer.
                let logs_height = if self.logs_open { 176.0 } else { 30.0 };
                let preview_height = (ui.available_height() - logs_height - 10.0).max(120.0);

                egui::Frame::none()
                    .fill(p.code_bg)
                    .stroke(Stroke::new(1.0_f32, p.border))
                    .rounding(Rounding::same(6.0))
                    .inner_margin(Margin::same(8.0))
                    .show(ui, |ui| {
                        ui.set_min_size(Vec2::new(ui.available_width(), preview_height));
                        egui::ScrollArea::both()
                            .id_salt(("inspector_code", &self.inspector_file_id, self.inspector_mode as u8))
                            .max_height(preview_height)
                            .auto_shrink([false, false])
                            .show(ui, |ui| {
                                match self.inspector_mode {
                                    InspectorMode::Diff => {
                                        let diff_lines =
                                            self.workspace.diff_lines(&self.inspector_file_id);
                                        if diff_lines.is_empty() {
                                            ui.label(
                                                RichText::new(&self.t("无未保存变更（当前配置与基线一致）"))
                                                    .color(p.muted_text),
                                            );
                                        } else {
                                            ui.spacing_mut().item_spacing.y = 1.0;
                                            for line in diff_lines {
                                                let (bg, fg) = match line.kind {
                                                    DiffKind::Added => (p.diff_add_bg, p.diff_add_fg),
                                                    DiffKind::Removed => {
                                                        (p.diff_del_bg, p.diff_del_fg)
                                                    }
                                                    DiffKind::Context => (Color32::TRANSPARENT, p.muted_text),
                                                };
                                                let formatted =
                                                    format!("{}{}", line.prefix(), line.text);
                                                egui::Frame::none()
                                                    .fill(bg)
                                                    .inner_margin(Margin::symmetric(4.0, 1.0))
                                                    .show(ui, |ui| {
                                                        ui.set_min_width(ui.available_width());
                                                        ui.label(
                                                            RichText::new(formatted)
                                                                .monospace()
                                                                .size(12.0)
                                                                .color(fg),
                                                        );
                                                    });
                                            }
                                        }
                                    }
                                    InspectorMode::FullYaml => {
                                        let yaml = self.workspace.render_yaml(&self.inspector_file_id);
                                        ui.label(
                                            RichText::new(yaml)
                                                .monospace()
                                                .size(12.0)
                                                .color(p.text),
                                        );
                                    }
                                }
                            });
                    });

                ui.add_space(8.0);

                // Bottom collapsible logs drawer.
                let log_toggle_label = if self.logs_open {
                    &self.t(&format!("▼ 运行与备份日志 ({})", self.workspace.logs.len()))
                } else {
                    &self.t(&format!("▶ 运行与备份日志 ({})", self.workspace.logs.len()))
                };
                if ui
                    .button(RichText::new(log_toggle_label).size(12.5))
                    .clicked()
                {
                    self.logs_open = !self.logs_open;
                }

                if self.logs_open {
                    ui.add_space(4.0);
                    egui::Frame::none()
                        .fill(p.card_bg)
                        .stroke(Stroke::new(1.0_f32, p.border))
                        .rounding(Rounding::same(6.0))
                        .inner_margin(Margin::same(6.0))
                        .show(ui, |ui| {
                            egui::ScrollArea::vertical()
                                .id_salt("logs_scroll")
                                .max_height(132.0)
                                .stick_to_bottom(true)
                                .auto_shrink([false, false])
                                .show(ui, |ui| {
                                    for entry in &self.workspace.logs {
                                        ui.label(
                                            RichText::new(self.t(entry))
                                                .monospace()
                                                .size(11.5)
                                                .color(p.muted_text),
                                        );
                                    }
                                });
                        });
                }
            });
    }

    fn render_center(&mut self, ctx: &egui::Context, p: &Palette, actions: &mut Vec<UiAction>) {
        egui::CentralPanel::default()
            .frame(
                egui::Frame::none()
                    .fill(p.bg)
                    .inner_margin(Margin::symmetric(16.0, 12.0)),
            )
            .show(ctx, |ui| {
                egui::ScrollArea::vertical()
                    .id_salt(("center_scroll", self.search_query.trim().is_empty()))
                    .auto_shrink([false, false])
                    .show(ui, |ui| {
                        let query = self.search_query.trim().to_string();
                        if !query.is_empty() {
                            self.render_search_results(ui, p, &query, actions);
                            return;
                        }

                        match self.nav.clone() {
                            NavTarget::Section {
                                file_id,
                                section_idx,
                            } => {
                                self.render_section_view(ui, p, &file_id, section_idx, actions);
                            }
                            NavTarget::Endpoints => {
                                self.render_endpoints_view(ui, p, actions);
                            }
                            NavTarget::Modules => {
                                self.render_modules_view(ui, p, actions);
                            }
                            NavTarget::Backups => {
                                self.render_backups_view(ui, p, actions);
                            }
                        }
                    });
            });
    }

    fn render_search_results(
        &mut self,
        ui: &mut egui::Ui,
        p: &Palette,
        query: &str,
        actions: &mut Vec<UiAction>,
    ) {
        let q_lower = query.to_ascii_lowercase();
        let mut matches: Vec<(String, String, usize, String, FieldSchema)> = Vec::new();

        for file in &self.workspace.schema.files {
            for (sec_idx, section) in file.sections.iter().enumerate() {
                for field in &section.fields {
                    let hit = field.label.to_ascii_lowercase().contains(&q_lower)
                        || field.key.to_ascii_lowercase().contains(&q_lower)
                        || field.desc.to_ascii_lowercase().contains(&q_lower)
                        || i18n::field_label(UiLang::En, &file.id, &field.key, &field.label)
                            .to_ascii_lowercase()
                            .contains(&q_lower)
                        || i18n::field_desc(UiLang::En, &file.id, &field.key, &field.desc)
                            .to_ascii_lowercase()
                            .contains(&q_lower);
                    if hit {
                        matches.push((
                            file.id.clone(),
                            file.path.clone(),
                            sec_idx,
                            section.title.clone(),
                            field.clone(),
                        ));
                    }
                }
            }
        }

        ui.horizontal(|ui| {
            ui.heading(&self.t(&format!("搜索结果：\"{query}\"（{} 项）", matches.len())));
            ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                if ui.button(&self.t("清除搜索")).clicked() {
                    actions.push(UiAction::ClearSearch);
                }
            });
        });
        ui.add_space(6.0);

        if matches.is_empty() {
            theme::card_frame(p).show(ui, |ui| {
                ui.label(
                    RichText::new(&self.t("没有找到匹配的配置项，请尝试其他中文关键词或 YAML 键名。"))
                        .color(p.muted_text),
                );
            });
            return;
        }

        for (file_id, file_path, sec_idx, sec_title, field) in matches {
            ui.horizontal(|ui| {
                ui.label(
                    RichText::new(format!(
                        "{file_path}  ·  {}",
                        i18n::section_title(self.lang, &file_id, sec_title.as_str())
                    ))
                        .size(12.0)
                        .color(p.muted_text),
                );
                if ui.small_button(&self.t("定位分组")).clicked() {
                    actions.push(UiAction::Navigate(NavTarget::Section {
                        file_id: file_id.clone(),
                        section_idx: sec_idx,
                    }));
                }
            });
            self.render_field_card(ui, p, &file_id, &field, actions);
            ui.add_space(6.0);
        }
    }

    fn render_section_view(
        &mut self,
        ui: &mut egui::Ui,
        p: &Palette,
        file_id: &str,
        section_idx: usize,
        actions: &mut Vec<UiAction>,
    ) {
        let Some(file) = self.workspace.schema.file_by_id(file_id).cloned() else {
            ui.label(&self.t("未找到对应的配置文件 schema。"));
            return;
        };
        let Some(section) = file.sections.get(section_idx).cloned() else {
            ui.label(&self.t("未找到对应的配置分组。"));
            return;
        };

        ui.horizontal_wrapped(|ui| {
            ui.heading(i18n::section_title(self.lang, file_id, &section.title).as_ref());
            theme::pill_badge(ui, &file.path, p.muted_text, p.sidebar_bg, p.border);
        });

        if let Some(note) = &section.note {
            ui.add_space(4.0);
            egui::Frame::none()
                .fill(p.accent_soft)
                .stroke(Stroke::new(1.0_f32, p.border))
                .rounding(Rounding::same(6.0))
                .inner_margin(Margin::symmetric(10.0, 7.0))
                .show(ui, |ui| {
                    ui.set_width(ui.available_width());
                    ui.label(RichText::new(i18n::meta_text(self.lang, note).as_ref()).size(12.5).color(p.accent));
                });
        }

        // Uninstalled module warning banner.
        let installed_map = self.workspace.installed_module_map();
        let active_module_id = section.module.as_deref().or(file.module.as_deref());
        let section_enabled =
            is_file_enabled(&file, &installed_map) && is_section_enabled(&section, &installed_map);
        if !section_enabled {
            if let Some(mod_id) = active_module_id {
                let mod_name = self
                    .workspace
                    .schema
                    .module_by_id(mod_id)
                    .map(|m| m.name.as_str())
                    .unwrap_or(mod_id);
                ui.add_space(6.0);
                egui::Frame::none()
                    .fill(p.warn_soft)
                    .stroke(Stroke::new(1.0_f32, p.warn))
                    .rounding(Rounding::same(6.0))
                    .inner_margin(Margin::symmetric(10.0, 8.0))
                    .show(ui, |ui| {
                        ui.horizontal_wrapped(|ui| {
                            ui.label(
                                RichText::new(&self.t(&format!(
                                    "当前未检测到模块「{mod_name}」，本分组配置键在保存时将自动跳过写入。",
                                    mod_name = mod_name
                                )))
                                .color(p.warn),
                            );
                            if ui.button(&self.t("前往模块管理")).clicked() {
                                actions.push(UiAction::Navigate(NavTarget::Modules));
                            }
                        });
                    });
            }
        }

        ui.add_space(8.0);

        // Special view: DisplayKit has 0 YAML keys and renders 8 built-in constants.
        if section.module.as_deref() == Some("displaykit") {
            self.render_displaykit_constants_table(ui, p);
            return;
        }

        for field in &section.fields {
            self.render_field_card(ui, p, file_id, field, actions);
            ui.add_space(8.0);
        }
    }

    fn render_displaykit_constants_table(&self, ui: &mut egui::Ui, p: &Palette) {
        theme::card_frame(p).show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.label(
                RichText::new(&self.t("DisplayKit 内置常量（只读参考，共 8 项）"))
                    .strong()
                    .size(14.5)
                    .color(p.text),
            );
            ui.add_space(6.0);

            egui::Grid::new("displaykit_constants_grid")
                .num_columns(3)
                .striped(true)
                .spacing([18.0, 8.0])
                .show(ui, |ui| {
                    ui.label(RichText::new(&self.t("常量名")).strong().color(p.accent));
                    ui.label(RichText::new(&self.t("默认值")).strong().color(p.accent));
                    ui.label(RichText::new(&self.t("通俗说明")).strong().color(p.accent));
                    ui.end_row();

                    for item in &self.workspace.schema.displaykit_constants {
                        ui.label(RichText::new(item.name()).monospace().color(p.text));
                        ui.label(RichText::new(item.value()).monospace().strong().color(p.text));
                        ui.label(RichText::new(i18n::meta_text(self.lang, item.desc()).as_ref()).color(p.muted_text));
                        ui.end_row();
                    }
                });
        });
    }

    fn render_field_card(
        &mut self,
        ui: &mut egui::Ui,
        p: &Palette,
        file_id: &str,
        field: &FieldSchema,
        actions: &mut Vec<UiAction>,
    ) {
        let modified = self.workspace.is_key_modified(file_id, &field.key);
        let current_value = self
            .workspace
            .get_value(file_id, &field.key)
            .cloned()
            .unwrap_or_else(|| field.default_value());

        let resp = theme::card_frame(p).show(ui, |ui| {
            ui.set_width(ui.available_width());

            // Card header: label, YAML key, attribute badges, reset button.
            ui.horizontal_wrapped(|ui| {
                ui.label(RichText::new(i18n::field_label(self.lang, file_id, &field.key, &field.label).as_ref()).strong().size(14.0).color(p.text));
                theme::pill_badge(ui, &field.key, p.muted_text, p.sidebar_bg, p.border);

                if field.restart {
                    theme::pill_badge(ui, &self.t("需重启"), p.warn, p.warn_soft, p.warn);
                }
                if field.danger {
                    theme::pill_badge(ui, &self.t("危险"), p.danger, p.danger_soft, p.danger);
                }
                if field.only15 {
                    theme::pill_badge(ui, &self.t("仅15.0"), p.accent, p.accent_soft, p.accent);
                }
                if field.deprecated {
                    theme::pill_badge(ui, &self.t("旧配置项"), p.muted_text, p.sidebar_bg, p.border);
                }

                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    let reset_text = if modified {
                        RichText::new(&self.t("还原")).color(p.accent).strong()
                    } else {
                        RichText::new(&self.t("还原")).color(p.muted_text)
                    };
                    let btn = egui::Button::new(reset_text);
                    if ui.add_enabled(modified, btn).clicked() {
                        actions.push(UiAction::ResetKey {
                            file_id: file_id.to_string(),
                            key: field.key.clone(),
                        });
                    }
                });
            });

            if !field.desc.is_empty() {
                ui.add_space(2.0);
                ui.label(RichText::new(i18n::field_desc(self.lang, file_id, &field.key, &field.desc).as_ref()).size(12.5).color(p.muted_text));
            }
            if let Some(note) = &field.note {
                ui.label(RichText::new(i18n::meta_text(self.lang, note).as_ref()).size(12.0).color(p.warn));
            }

            ui.add_space(6.0);

            // Type-specific native control.
            let full_id = format!("{file_id}.{}", field.key);
            ui.push_id(&full_id, |ui| {
                match field.field_type {
                    FieldType::Bool => {
                        let mut val = current_value.as_bool().unwrap_or(false);
                        let label = if val { &self.t("已启用 (true)") } else { &self.t("已关闭 (false)") };
                        if ui.checkbox(&mut val, label).changed() {
                            actions.push(UiAction::SetValue {
                                file_id: file_id.to_string(),
                                key: field.key.clone(),
                                value: FieldValue::Bool(val),
                            });
                        }
                    }
                    FieldType::Int => {
                        let mut val = current_value.as_int().unwrap_or(0);
                        let min_bound = field.min.unwrap_or(-1_000_000_000);
                        let max_bound = field.max.unwrap_or(100_000_000_000);
                        let safe_max = max_bound.max(min_bound);
                        let mut changed = false;

                        ui.horizontal_wrapped(|ui| {
                            if ui.small_button("−").clicked() {
                                val = val.saturating_sub(1);
                                changed = true;
                            }
                            let drag = egui::DragValue::new(&mut val)
                                .speed(1.0)
                                .range(min_bound..=safe_max);
                            if ui.add_sized([130.0, 24.0], drag).changed() {
                                changed = true;
                            }
                            if ui.small_button("+").clicked() {
                                val = val.saturating_add(1);
                                changed = true;
                            }

                            if let (Some(mn), Some(mx)) = (field.min, field.max) {
                                ui.label(
                                    RichText::new(&self.t(&format!("范围：{mn} ~ {mx}")))
                                        .size(12.0)
                                        .color(p.muted_text),
                                );
                            } else if let Some(mn) = field.min {
                                ui.label(
                                    RichText::new(&self.t(&format!("最小：{mn}")))
                                        .size(12.0)
                                        .color(p.muted_text),
                                );
                            } else if let Some(mx) = field.max {
                                ui.label(
                                    RichText::new(&self.t(&format!("最大：{mx}")))
                                        .size(12.0)
                                        .color(p.muted_text),
                                );
                            }

                            if field.bytes {
                                ui.label(
                                    RichText::new(&self.t(&format!("（{}）", format_bytes(val.max(0) as u64))))
                                        .size(12.0)
                                        .color(p.accent),
                                );
                            }
                        });

                        if changed {
                            if let Some(mn) = field.min {
                                val = val.max(mn);
                            }
                            if let Some(mx) = field.max {
                                val = val.min(mx);
                            }
                            actions.push(UiAction::SetValue {
                                file_id: file_id.to_string(),
                                key: field.key.clone(),
                                value: FieldValue::Int(val),
                            });
                        }
                    }
                    FieldType::Float => {
                        let mut val = current_value.as_float().unwrap_or(0.0);
                        let min_bound = field.min_float.unwrap_or(-1_000_000.0);
                        let max_bound = field.max_float.unwrap_or(1_000_000.0);
                        let safe_max = max_bound.max(min_bound);
                        let mut changed = false;

                        ui.horizontal_wrapped(|ui| {
                            if ui.small_button("−").clicked() {
                                val = ((val - 0.1) * 1000.0).round() / 1000.0;
                                changed = true;
                            }
                            let drag = egui::DragValue::new(&mut val)
                                .speed(0.1)
                                .max_decimals(2)
                                .range(min_bound..=safe_max);
                            if ui.add_sized([130.0, 24.0], drag).changed() {
                                val = (val * 1000.0).round() / 1000.0;
                                changed = true;
                            }
                            if ui.small_button("+").clicked() {
                                val = ((val + 0.1) * 1000.0).round() / 1000.0;
                                changed = true;
                            }

                            if let (Some(mn), Some(mx)) = (field.min_float, field.max_float) {
                                ui.label(
                                    RichText::new(&self.t(&format!("范围：{mn} ~ {mx}")))
                                        .size(12.0)
                                        .color(p.muted_text),
                                );
                            } else if let Some(mn) = field.min_float {
                                ui.label(
                                    RichText::new(&self.t(&format!("最小：{mn}")))
                                        .size(12.0)
                                        .color(p.muted_text),
                                );
                            } else if let Some(mx) = field.max_float {
                                ui.label(
                                    RichText::new(&self.t(&format!("最大：{mx}")))
                                        .size(12.0)
                                        .color(p.muted_text),
                                );
                            }
                        });

                        if changed && val.is_finite() {
                            if let Some(mn) = field.min_float {
                                val = val.max(mn);
                            }
                            if let Some(mx) = field.max_float {
                                val = val.min(mx);
                            }
                            actions.push(UiAction::SetValue {
                                file_id: file_id.to_string(),
                                key: field.key.clone(),
                                value: FieldValue::Float(val),
                            });
                        }
                    }
                    FieldType::Enum => {
                        let mut val = current_value.as_str().unwrap_or("").to_string();
                        egui::ComboBox::from_id_salt(("enum_combo", &full_id))
                            .selected_text(&val)
                            .width(220.0)
                            .show_ui(ui, |ui| {
                                for opt in &field.options {
                                    if ui.selectable_value(&mut val, opt.clone(), opt).changed() {
                                        actions.push(UiAction::SetValue {
                                            file_id: file_id.to_string(),
                                            key: field.key.clone(),
                                            value: FieldValue::String(val.clone()),
                                        });
                                    }
                                }
                            });
                    }
                    FieldType::String => {
                        let mut val = current_value.as_str().unwrap_or("").to_string();
                        let mut edit = egui::TextEdit::singleline(&mut val)
                            .desired_width(ui.available_width().min(480.0));
                        if let Some(ph) = &field.placeholder {
                            edit = edit.hint_text(
                                i18n::field_placeholder(self.lang, file_id, &field.key, ph).as_ref(),
                            );
                        }
                        if ui.add(edit).changed() {
                            actions.push(UiAction::SetValue {
                                file_id: file_id.to_string(),
                                key: field.key.clone(),
                                value: FieldValue::String(val),
                            });
                        }
                    }
                    FieldType::Secret => {
                        let revealed = self.revealed_secrets.contains(&full_id);
                        let mut val = current_value.as_str().unwrap_or("").to_string();
                        ui.horizontal(|ui| {
                            let width = (ui.available_width() - 68.0).clamp(140.0, 420.0);
                            let mut edit = egui::TextEdit::singleline(&mut val)
                                .password(!revealed)
                                .desired_width(width);
                            if let Some(ph) = &field.placeholder {
                                edit = edit.hint_text(
                                i18n::field_placeholder(self.lang, file_id, &field.key, ph).as_ref(),
                            );
                            }
                            if ui.add(edit).changed() {
                                actions.push(UiAction::SetValue {
                                    file_id: file_id.to_string(),
                                    key: field.key.clone(),
                                    value: FieldValue::String(val),
                                });
                            }
                            let toggle_label = if revealed { &self.t("隐藏") } else { &self.t("显示") };
                            if ui.button(toggle_label).clicked() {
                                actions.push(UiAction::ToggleRevealSecret(full_id.clone()));
                            }
                        });
                    }
                    FieldType::List => {
                        let mut items = current_value
                            .as_list()
                            .map(|s| s.to_vec())
                            .unwrap_or_default();
                        let mut list_changed = false;
                        let mut remove_idx = None;

                        if items.is_empty() {
                            ui.label(
                                RichText::new(&self.t("当前为空列表 []"))
                                    .size(12.0)
                                    .color(p.muted_text),
                            );
                        }

                        for (idx, item) in items.iter_mut().enumerate() {
                            ui.horizontal(|ui| {
                                let width = (ui.available_width() - 68.0).clamp(140.0, 420.0);
                                let edit = egui::TextEdit::singleline(item).desired_width(width);
                                if ui.add(edit).changed() {
                                    list_changed = true;
                                }
                                if ui.button(&self.t("删除")).clicked() {
                                    remove_idx = Some(idx);
                                }
                            });
                        }

                        if let Some(idx) = remove_idx {
                            items.remove(idx);
                            list_changed = true;
                        }

                        ui.add_space(4.0);
                        let hint_owned = match field.placeholder.as_deref() {
                            Some(ph) => studio_core::i18n::field_placeholder(
                                self.lang,
                                file_id,
                                &field.key,
                                ph,
                            )
                            .into_owned(),
                            None => self.t("输入新条目后回车或点击新增"),
                        };
                        let add_label = self.t("新增条目");
                        let draft = self
                            .new_list_inputs
                            .entry(full_id.clone())
                            .or_default();
                        ui.horizontal(|ui| {
                            let hint = hint_owned.as_str();
                            let width = (ui.available_width() - 88.0).clamp(140.0, 400.0);
                            let input_resp = ui.add(
                                egui::TextEdit::singleline(draft)
                                    .hint_text(hint.replace('\n', " / "))
                                    .desired_width(width),
                            );
                            let enter_pressed = input_resp.lost_focus()
                                && ui.input(|i| i.key_pressed(egui::Key::Enter));
                            if (ui.button(&add_label).clicked() || enter_pressed)
                                && !draft.trim().is_empty()
                            {
                                items.push(draft.trim().to_string());
                                draft.clear();
                                list_changed = true;
                            }
                        });

                        if list_changed {
                            actions.push(UiAction::SetValue {
                                file_id: file_id.to_string(),
                                key: field.key.clone(),
                                value: FieldValue::List(items),
                            });
                        }
                    }
                }
            });
        });

        // Paint crisp 2px left accent stripe when modified.
        if modified {
            let rect = resp.response.rect;
            let stripe = egui::Rect::from_min_max(
                egui::pos2(rect.left() + 0.5, rect.top() + 3.0),
                egui::pos2(rect.left() + 2.5, rect.bottom() - 3.0),
            );
            ui.painter().rect_filled(stripe, Rounding::same(1.0), p.accent);
        }
    }

    fn render_endpoints_view(
        &mut self,
        ui: &mut egui::Ui,
        p: &Palette,
        actions: &mut Vec<UiAction>,
    ) {
        let views = self.workspace.endpoint_views();
        let total = views.len();
        let active_count = views.iter().filter(|v| v.effective_enabled).count();
        let apikey_mods = self.workspace.apikey_modified_count();

        ui.horizontal_wrapped(|ui| {
            ui.heading(&self.t("端点配置"));
            theme::pill_badge(
                ui,
                &self.t(&format!("已生效 {active_count}/{total}")),
                if active_count > 0 { p.success } else { p.muted_text },
                if active_count > 0 {
                    p.success_soft
                } else {
                    p.sidebar_bg
                },
                if active_count > 0 { p.success } else { p.border },
            );
            theme::pill_badge(ui, APIKEY_REL_PATH, p.muted_text, p.sidebar_bg, p.border);
            if apikey_mods > 0 {
                theme::pill_badge(
                    ui,
                    &self.t(&format!("未保存 {apikey_mods} 项")),
                    p.warn,
                    p.warn_soft,
                    p.warn,
                );
            }
        });
        ui.label(
            RichText::new(
                &self.t("查看所有真实接口的实时完整地址，直接调整监听参数与 apikey.config 的全局开关和值班模板权限。"),
            )
            .size(12.5)
            .color(p.muted_text),
        );

        ui.add_space(8.0);

        // Top compact overview bar for quick listener settings.
        let echo_enabled = self
            .workspace
            .module_states
            .get("echo")
            .is_some_and(|s| s.installed);

        theme::card_frame(p).show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.horizontal_wrapped(|ui| {
                ui.spacing_mut().item_spacing = Vec2::new(10.0, 6.0);

                ui.label(RichText::new(&self.t("SLDataAPI 网页端口")).size(12.5).color(p.muted_text));
                let mut http_port = self
                    .workspace
                    .get_value("sldata", "http_port")
                    .and_then(FieldValue::as_int)
                    .unwrap_or(8081);
                if ui
                    .add_sized(
                        [76.0, 22.0],
                        egui::DragValue::new(&mut http_port)
                            .speed(1.0)
                            .range(1..=65535),
                    )
                    .changed()
                {
                    actions.push(UiAction::SetValue {
                        file_id: "sldata".to_string(),
                        key: "http_port".to_string(),
                        value: FieldValue::Int(http_port),
                    });
                }

                ui.label(RichText::new(&self.t("加密连接模式")).size(12.5).color(p.muted_text));
                let mut tls_mode = self
                    .workspace
                    .get_value("sldata", "tls_mode")
                    .and_then(FieldValue::as_str)
                    .unwrap_or("optional")
                    .to_string();
                egui::ComboBox::from_id_salt("endpoint_quick_tls_mode")
                    .selected_text(&tls_mode)
                    .width(96.0)
                    .show_ui(ui, |ui| {
                        for opt in ["off", "optional", "required"] {
                            if ui
                                .selectable_value(&mut tls_mode, opt.to_string(), opt)
                                .changed()
                            {
                                actions.push(UiAction::SetValue {
                                    file_id: "sldata".to_string(),
                                    key: "tls_mode".to_string(),
                                    value: FieldValue::String(tls_mode.clone()),
                                });
                            }
                        }
                    });

                ui.label(RichText::new(&self.t("控制连接方式")).size(12.5).color(p.muted_text));
                let mut transport = self
                    .workspace
                    .get_value("sldata", "control_transport")
                    .and_then(FieldValue::as_str)
                    .unwrap_or("http")
                    .to_string();
                egui::ComboBox::from_id_salt("endpoint_quick_control_transport")
                    .selected_text(&transport)
                    .width(72.0)
                    .show_ui(ui, |ui| {
                        for opt in ["http", "ws"] {
                            if ui
                                .selectable_value(&mut transport, opt.to_string(), opt)
                                .changed()
                            {
                                actions.push(UiAction::SetValue {
                                    file_id: "sldata".to_string(),
                                    key: "control_transport".to_string(),
                                    value: FieldValue::String(transport.clone()),
                                });
                            }
                        }
                    });

                let mut control_enabled = self
                    .workspace
                    .get_value("sldata", "control_enabled")
                    .and_then(FieldValue::as_bool)
                    .unwrap_or(false);
                if ui.checkbox(&mut control_enabled, &self.t("开启网页控制")).changed() {
                    actions.push(UiAction::SetValue {
                        file_id: "sldata".to_string(),
                        key: "control_enabled".to_string(),
                        value: FieldValue::Bool(control_enabled),
                    });
                }
            });

            if echo_enabled {
                ui.add_space(6.0);
                ui.horizontal_wrapped(|ui| {
                    ui.spacing_mut().item_spacing = Vec2::new(10.0, 6.0);

                    ui.label(RichText::new(&self.t("语音监听地址")).size(12.5).color(p.muted_text));
                    let mut bind_addr = self
                        .workspace
                        .get_value("echo", "bind_address")
                        .and_then(FieldValue::as_str)
                        .unwrap_or("0.0.0.0")
                        .to_string();
                    if ui
                        .add(egui::TextEdit::singleline(&mut bind_addr).desired_width(136.0))
                        .changed()
                    {
                        actions.push(UiAction::SetValue {
                            file_id: "echo".to_string(),
                            key: "bind_address".to_string(),
                            value: FieldValue::String(bind_addr),
                        });
                    }

                    ui.label(RichText::new(&self.t("语音端口")).size(12.5).color(p.muted_text));
                    let mut voice_port = self
                        .workspace
                        .get_value("echo", "voice_port")
                        .and_then(FieldValue::as_int)
                        .unwrap_or(8082);
                    if ui
                        .add_sized(
                            [76.0, 22.0],
                            egui::DragValue::new(&mut voice_port)
                                .speed(1.0)
                                .range(1..=65535),
                        )
                        .changed()
                    {
                        actions.push(UiAction::SetValue {
                            file_id: "echo".to_string(),
                            key: "voice_port".to_string(),
                            value: FieldValue::Int(voice_port),
                        });
                    }
                });
            }
        });

        ui.add_space(8.0);

        // Filter bar: category tabs + keyword search input.
        ui.horizontal_wrapped(|ui| {
            ui.spacing_mut().item_spacing = Vec2::new(4.0, 4.0);
            for cat in ENDPOINT_CATEGORIES {
                let selected = self.endpoint_category == cat;
                if ui.selectable_label(selected, i18n::category(self.lang, cat).as_ref()).clicked() {
                    self.endpoint_category = cat.to_string();
                }
            }
        });

        ui.add_space(4.0);
        ui.horizontal(|ui| {
            let empty = self.endpoint_search.is_empty();
            let width = if empty {
                ui.available_width().min(420.0)
            } else {
                (ui.available_width() - 32.0).clamp(120.0, 392.0)
            };
            let endpoint_hint = self.t("筛选端点（按路径 / 中文名 / 模块 / 权限说明）...");
            ui.add(
                egui::TextEdit::singleline(&mut self.endpoint_search)
                    .hint_text(&endpoint_hint)
                    .desired_width(width),
            );
            if !empty && ui.small_button("×").clicked() {
                self.endpoint_search.clear();
            }
        });

        let query = self.endpoint_search.trim().to_ascii_lowercase();
        let filtered: Vec<ResolvedEndpointView> = views
            .into_iter()
            .filter(|v| {
                if self.endpoint_category != "全部" && v.category != self.endpoint_category {
                    return false;
                }
                if query.is_empty() {
                    return true;
                }
                v.label.to_ascii_lowercase().contains(&query)
                    || v.path.to_ascii_lowercase().contains(&query)
                    || v.resolved_url.to_ascii_lowercase().contains(&query)
                    || v.desc.to_ascii_lowercase().contains(&query)
                    || v.category.to_ascii_lowercase().contains(&query)
                    || v.module_id.to_ascii_lowercase().contains(&query)
                    || v.method.to_ascii_lowercase().contains(&query)
                    || v.auth_note.to_ascii_lowercase().contains(&query)
                    || v.acl_key
                        .as_deref()
                        .is_some_and(|k| k.to_ascii_lowercase().contains(&query))
            })
            .collect();

        ui.add_space(8.0);

        if filtered.is_empty() {
            theme::card_frame(p).show(ui, |ui| {
                ui.set_width(ui.available_width());
                ui.label(
                    RichText::new(&self.t("当前筛选条件下没有匹配的端点，请切换分类或清空搜索词。"))
                        .color(p.muted_text),
                );
            });
            return;
        }

        for view in &filtered {
            self.render_endpoint_card(ui, p, view, actions);
            ui.add_space(8.0);
        }
    }

    fn render_endpoint_card(
        &self,
        ui: &mut egui::Ui,
        p: &Palette,
        view: &ResolvedEndpointView,
        actions: &mut Vec<UiAction>,
    ) {
        let independent_toggle: Option<(String, String)> = view
            .config_toggle
            .as_ref()
            .filter(|(f, k)| !(view.acl_key.is_some() && f == "sldata" && k == "control_enabled"))
            .cloned();

        let acl_modified = view
            .acl_key
            .as_deref()
            .is_some_and(|k| self.workspace.is_endpoint_acl_modified(k));
        let toggle_modified = independent_toggle
            .as_ref()
            .is_some_and(|(f, k)| self.workspace.is_key_modified(f, k));
        let modified = acl_modified || toggle_modified;
        let editable = view.acl_key.is_some() || independent_toggle.is_some();

        let (method_fg, method_bg, method_border) = match view.method.as_str() {
            "GET" => (p.accent, p.accent_soft, p.accent),
            "WS" => (p.success, p.success_soft, p.success),
            "POST" | "GET/POST" => (p.warn, p.warn_soft, p.warn),
            _ => (p.muted_text, p.sidebar_bg, p.border),
        };

        let dot_color = if view.effective_enabled {
            p.success
        } else if view.danger && view.module_installed {
            p.danger
        } else {
            p.muted_text
        };

        let module_label = match view.module_id.as_str() {
            "core" => &self.t("核心"),
            "danger" => "DangerZone",
            "replay" => "Replay",
            "displaykit" => "DisplayKit",
            "webdav" => "WebDav",
            "map" => "Map",
            "slplayer" => "SlPlayer",
            "reports" => "Reports",
            "echo" => "EchoExpress",
            "hitinf" => "HitINF",
            other => other,
        };

        let resp = ui.push_id(&view.id, |ui| {
            theme::card_frame(p).show(ui, |ui| {
                ui.set_width(ui.available_width());

                // Header row: method badge, label, status dot/label, auth badge, module badge, reset.
                ui.horizontal_wrapped(|ui| {
                    theme::pill_badge(ui, &view.method, method_fg, method_bg, method_border);
                    theme::status_dot(ui, dot_color);
                    ui.label(RichText::new(i18n::route_label(self.lang, &view.id, &view.label).as_ref()).strong().size(14.0).color(p.text));
                    theme::pill_badge(
                        ui,
                        &self.t(&view.status_label),
                        if view.effective_enabled {
                            p.success
                        } else {
                            p.muted_text
                        },
                        if view.effective_enabled {
                            p.success_soft
                        } else {
                            p.sidebar_bg
                        },
                        if view.effective_enabled {
                            p.success
                        } else {
                            p.border
                        },
                    );
                    let (auth_fg, auth_bg, auth_border) = if view.danger {
                        (p.danger, p.danger_soft, p.danger)
                    } else {
                        (p.muted_text, p.sidebar_bg, p.border)
                    };
                    theme::pill_badge(ui, i18n::auth_note(self.lang, &view.auth_note).as_ref(), auth_fg, auth_bg, auth_border);
                    theme::pill_badge(ui, module_label, p.muted_text, p.sidebar_bg, p.border);

                    if editable && modified {
                        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                            if ui
                                .button(RichText::new(&self.t("还原")).color(p.accent).strong())
                                .clicked()
                            {
                                actions.push(UiAction::ResetEndpointItem {
                                    acl_key: view.acl_key.clone(),
                                    config_toggle: independent_toggle.clone(),
                                });
                            }
                        });
                    }
                });

                ui.add_space(3.0);

                // Monospace path and live resolved URL.
                ui.horizontal_wrapped(|ui| {
                    ui.label(
                        RichText::new(&view.path)
                            .monospace()
                            .size(12.0)
                            .color(p.text),
                    );
                    let url_is_live = view.resolved_url.starts_with("http://")
                        || view.resolved_url.starts_with("https://")
                        || view.resolved_url.starts_with("ws://")
                        || view.resolved_url.starts_with("wss://");
                    ui.label(
                        RichText::new(&view.resolved_url)
                            .monospace()
                            .size(12.0)
                            .color(if url_is_live { p.accent } else { p.muted_text }),
                    );
                });

                ui.add_space(2.0);
                ui.label(RichText::new(i18n::route_desc(self.lang, &view.id, &view.desc).as_ref()).size(12.5).color(p.muted_text));
                ui.label(
                    RichText::new(&self.t(&format!("状态说明：{}", view.status_reason)))
                        .size(11.5)
                        .color(p.muted_text),
                );

                // Controls section.
                if view.acl_key.is_some() || independent_toggle.is_some() {
                    ui.add_space(6.0);
                    ui.horizontal_wrapped(|ui| {
                        ui.spacing_mut().item_spacing = Vec2::new(10.0, 6.0);

                        if let Some(ref acl_key) = view.acl_key {
                            let mut catalog_on = view.catalog_enabled.unwrap_or(false);
                            if ui
                                .checkbox(&mut catalog_on, &self.t("全局开关（endpoint_catalog）"))
                                .changed()
                            {
                                actions.push(UiAction::SetEndpointCatalog {
                                    key: acl_key.clone(),
                                    enabled: catalog_on,
                                });
                            }

                            if let Some(grant) = view.duty_grant {
                                ui.separator();
                                ui.label(
                                    RichText::new(&self.t("值班模板权限（duty）:"))
                                        .size(12.0)
                                        .color(p.muted_text),
                                );
                                let curr_mode = grant.mode_label();
                                let modes: [(&str, &str, EndpointGrant); 3] = [
                                    ("禁止", &self.t("禁止"), EndpointGrant::Allow(false)),
                                    (
                                        "只读",
                                        &self.t("只读"),
                                        EndpointGrant::ReadWrite {
                                            read: true,
                                            write: false,
                                        },
                                    ),
                                    ("允许", &self.t("允许"), EndpointGrant::Allow(true)),
                                ];
                                for (zh_label, label, target_grant) in modes {
                                    let selected = curr_mode == zh_label;
                                    if ui.selectable_label(selected, label).clicked() && !selected {
                                        actions.push(UiAction::SetDutyGrant {
                                            key: acl_key.clone(),
                                            grant: target_grant,
                                        });
                                    }
                                }
                                if curr_mode == "仅写" {
                                    theme::pill_badge(
                                        ui,
                                        &self.t("当前：仅写"),
                                        p.warn,
                                        p.warn_soft,
                                        p.warn,
                                    );
                                }
                            }
                        }

                        if let Some((ref file_id, ref key)) = independent_toggle {
                            let mut val = view.config_enabled.unwrap_or(false);
                            let toggle_label = self
                                .workspace
                                .schema
                                .find_field(file_id, key)
                                .map(|f| self.t(&format!("{}（{}）", studio_core::i18n::field_label(self.lang, file_id, &f.key, &f.label), key)))
                                .unwrap_or_else(|| format!("{file_id}.{key}"));
                            if ui.checkbox(&mut val, toggle_label).changed() {
                                actions.push(UiAction::SetValue {
                                    file_id: file_id.clone(),
                                    key: key.clone(),
                                    value: FieldValue::Bool(val),
                                });
                            }
                        }
                    });
                }
            })
        });

        // Paint crisp 2px left accent stripe when modified.
        if modified {
            let rect = resp.inner.response.rect;
            let stripe = egui::Rect::from_min_max(
                egui::pos2(rect.left() + 0.5, rect.top() + 3.0),
                egui::pos2(rect.left() + 2.5, rect.bottom() - 3.0),
            );
            ui.painter().rect_filled(stripe, Rounding::same(1.0), p.accent);
        }
    }

    fn render_modules_view(&self, ui: &mut egui::Ui, p: &Palette, actions: &mut Vec<UiAction>) {
        let total = self.workspace.schema.modules.len();
        let installed_count = self
            .workspace
            .module_states
            .values()
            .filter(|s| s.installed)
            .count();

        ui.horizontal_wrapped(|ui| {
            ui.heading(&self.t(&format!("模块管理与拉取（已安装 {installed_count}/{total}）")));
            if self.workspace.env.demo_mode {
                theme::pill_badge(ui, &self.t("演示模式"), p.accent, p.accent_soft, p.accent);
            }
        });
        ui.label(
            RichText::new(if self.workspace.env.demo_mode {
                self.t("当前处于演示模式：可切换模拟安装态观察 YAML 过滤效果，并执行内存 SHA-256 模拟拉取校验。")
            } else {
                self.t("本地真实模式：优先扫描 SLDataAPI 所在的服务器端口目录（如 plugins/7777 及其 modules 子目录），找不到时再回退扫描 plugins/global，支持从 GitHub Releases 拉取并校验 SHA-256。")
            })
            .size(12.5)
            .color(p.muted_text),
        );
        ui.add_space(10.0);

        for module in &self.workspace.schema.modules {
            let state = self.workspace.module_states.get(&module.id);
            let installed = state.is_some_and(|s| s.installed);
            let is_fetching = self.fetching_module.as_deref() == Some(module.id.as_str());

            theme::card_frame(p).show(ui, |ui| {
                ui.set_width(ui.available_width());

                ui.horizontal_wrapped(|ui| {
                    theme::status_dot(ui, if installed { p.success } else { p.muted_text });
                    ui.label(
                        RichText::new(&module.name)
                            .strong()
                            .size(14.5)
                            .color(p.text),
                    );
                    let kind_label = if module.is_submodule() {
                        &self.t("仓内子模块")
                    } else {
                        &self.t("独立插件")
                    };
                    theme::pill_badge(ui, kind_label, p.muted_text, p.sidebar_bg, p.border);
                    if installed {
                        theme::pill_badge(ui, &self.t("已安装"), p.success, p.success_soft, p.success);
                    } else {
                        theme::pill_badge(ui, &self.t("未安装"), p.muted_text, p.sidebar_bg, p.border);
                    }
                    theme::pill_badge(ui, &module.license, p.muted_text, p.sidebar_bg, p.border);
                });

                ui.add_space(4.0);
                ui.label(RichText::new(i18n::module_desc(self.lang, &module.id, &module.desc).as_ref()).size(13.0).color(p.text));

                if let Some(binding) = &module.binding {
                    ui.add_space(6.0);
                    egui::Frame::none()
                        .fill(p.danger_soft)
                        .stroke(Stroke::new(1.0_f32, p.danger))
                        .rounding(Rounding::same(4.0))
                        .inner_margin(Margin::symmetric(8.0, 5.0))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.label(
                                RichText::new(&self.t(&format!("强绑定警示：{}", i18n::meta_text(self.lang, binding))))
                                    .size(12.0)
                                    .color(p.danger),
                            );
                        });
                }

                ui.add_space(6.0);
                if let Some(st) = state {
                    let dll_text = st
                        .detected_file
                        .as_ref()
                        .map(|path| path.display().to_string())
                        .unwrap_or_else(|| self.t("未检测到本地 DLL"));
                    ui.label(
                        RichText::new(&self.t(&format!("DLL 路径：{dll_text}")))
                            .monospace()
                            .size(12.0)
                            .color(p.muted_text),
                    );
                    if let Some(sha) = &st.last_sha256 {
                        ui.label(
                            RichText::new(&self.t(&format!("最近 SHA-256：{sha}")))
                                .monospace()
                                .size(11.5)
                                .color(p.accent),
                        );
                    }
                    ui.label(
                        RichText::new(&self.t(&format!("状态：{}", st.status_message)))
                            .size(12.0)
                            .color(p.muted_text),
                    );
                }

                ui.add_space(8.0);
                ui.horizontal_wrapped(|ui| {
                    if self.workspace.env.demo_mode {
                        let toggle_label = if installed {
                            &self.t("切换安装态（设为未安装）")
                        } else {
                            &self.t("切换安装态（设为已安装）")
                        };
                        if ui.button(toggle_label).clicked() {
                            actions.push(UiAction::ToggleModuleDemo(module.id.clone()));
                        }
                    }

                    let fetch_label = if is_fetching {
                        &self.t("正在拉取并校验...")
                    } else {
                        &self.t("拉取并校验 SHA-256")
                    };
                    let fetch_enabled = self.fetching_module.is_none();
                    if ui
                        .add_enabled(fetch_enabled, egui::Button::new(fetch_label))
                        .clicked()
                    {
                        actions.push(UiAction::FetchModule(module.id.clone()));
                    }

                    ui.label(
                        RichText::new(&self.t(&format!("仓库：{}", module.repo)))
                            .monospace()
                            .size(11.5)
                            .color(p.muted_text),
                    );
                });
            });

            ui.add_space(8.0);
        }
    }

    fn render_backups_view(&mut self, ui: &mut egui::Ui, p: &Palette, actions: &mut Vec<UiAction>) {
        let snapshots = self.workspace.list_all_backups();

        ui.horizontal(|ui| {
            ui.heading(&self.t(&format!("备份与回滚（{} 份快照）", snapshots.len())));
            ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                if ui.button(&self.t("刷新列表")).clicked() {
                    actions.push(UiAction::RefreshBackups);
                }
            });
        });
        ui.label(
            RichText::new(&self.t("点击快照可预览内容；点击「恢复到工作区」将回滚到当前工作区并在右侧 Diff 视图中与基线对比。"))
                .size(12.5)
                .color(p.muted_text),
        );
        ui.add_space(8.0);

        if snapshots.is_empty() {
            theme::card_frame(p).show(ui, |ui| {
                ui.set_width(ui.available_width());
                ui.label(
                    RichText::new(&self.t("暂无 .bak 快照。修改配置并点击右上角保存后会自动生成备份快照。"))
                        .color(p.muted_text),
                );
            });
            return;
        }

        for snap in &snapshots {
            let selected = self.selected_backup_id.as_deref() == Some(snap.id.as_str());
            let frame = if selected {
                egui::Frame::none()
                    .fill(p.accent_soft)
                    .stroke(Stroke::new(1.0_f32, p.accent))
                    .rounding(Rounding::same(6.0))
                    .inner_margin(Margin::symmetric(12.0, 9.0))
            } else {
                theme::card_frame(p)
            };

            frame.show(ui, |ui| {
                ui.set_width(ui.available_width());
                ui.horizontal_wrapped(|ui| {
                    ui.label(
                        RichText::new(&snap.file_name)
                            .monospace()
                            .strong()
                            .color(p.text),
                    );
                    let snap_kind = if snap.is_demo { self.t("演示快照") } else { self.t("磁盘 .bak") };
                    theme::pill_badge(
                        ui,
                        &snap_kind,
                        if snap.is_demo { p.accent } else { p.success },
                        if snap.is_demo {
                            p.accent_soft
                        } else {
                            p.success_soft
                        },
                        if snap.is_demo { p.accent } else { p.success },
                    );
                    ui.label(
                        RichText::new(&self.t(&format!(
                            "目标：{}  ·  时间：{}  ·  大小：{}",
                            snap.file_id,
                            snap.timestamp_label,
                            format_bytes(snap.size_bytes)
                        )),
                        ).size(12.0)
                        .color(p.muted_text),
                    );

                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ui.button(&self.t("恢复到工作区")).clicked() {
                            actions.push(UiAction::RestoreBackup {
                                snapshot_id: snap.id.clone(),
                                file_id: snap.file_id.clone(),
                            });
                        }
                        if ui.button(&self.t("预览")).clicked() {
                            actions.push(UiAction::PreviewBackup(snap.id.clone()));
                        }
                    });
                });
            });
            ui.add_space(6.0);
        }

        // Snapshot preview panel.
        if let Some((ref id, ref content)) = self.backup_preview_cache {
            ui.add_space(8.0);
            ui.label(
                RichText::new(&self.t(&format!("快照预览：{id}")))
                    .strong()
                    .size(13.0)
                    .color(p.text),
            );
            ui.add_space(4.0);
            egui::Frame::none()
                .fill(p.code_bg)
                .stroke(Stroke::new(1.0_f32, p.border))
                .rounding(Rounding::same(6.0))
                .inner_margin(Margin::same(10.0))
                .show(ui, |ui| {
                    ui.set_width(ui.available_width());
                    egui::ScrollArea::both()
                        .id_salt(("backup_preview_scroll", id))
                        .max_height(280.0)
                        .auto_shrink([false, false])
                        .show(ui, |ui| {
                            ui.label(
                                RichText::new(content)
                                    .monospace()
                                    .size(12.0)
                                    .color(p.text),
                            );
                        });
                });
        }
    }
}

impl eframe::App for StudioApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.poll_background_fetch();
        let p = theme::palette(self.theme);
        let mut actions = Vec::new();

        self.render_top_bar(ctx, &p, &mut actions);
        self.render_sidebar(ctx, &p, &mut actions);
        self.render_inspector(ctx, &p, &mut actions);
        self.render_center(ctx, &p, &mut actions);

        if !actions.is_empty() {
            self.apply_actions(ctx, actions);
        }
    }
}

fn sidebar_group_header(ui: &mut egui::Ui, p: &Palette, title: &str) {
    ui.label(
        RichText::new(title)
            .size(11.5)
            .strong()
            .color(p.muted_text),
    );
    ui.add_space(2.0);
}

fn sidebar_nav_row(
    ui: &mut egui::Ui,
    p: &Palette,
    active: bool,
    label: &str,
    badge: Option<&str>,
    dot: Option<Color32>,
    mod_count: usize,
) -> bool {
    let fill = if active {
        p.accent_soft
    } else {
        Color32::TRANSPARENT
    };
    let stroke = if active {
        Stroke::new(1.0_f32, p.accent)
    } else {
        Stroke::NONE
    };
    let text_color = if active { p.accent } else { p.text };

    let frame_resp = egui::Frame::none()
        .fill(fill)
        .stroke(stroke)
        .rounding(Rounding::same(4.0))
        .inner_margin(Margin::symmetric(6.0, 4.0))
        .show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.horizontal(|ui| {
                if let Some(color) = dot {
                    theme::status_dot(ui, color);
                }
                if badge.is_some() || mod_count > 0 {
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if mod_count > 0 {
                            ui.label(
                                RichText::new(mod_count.to_string())
                                    .size(11.5)
                                    .strong()
                                    .color(p.accent),
                            );
                        }
                        if let Some(b) = badge {
                            theme::pill_badge(ui, b, p.danger, p.danger_soft, p.danger);
                        }
                        ui.with_layout(Layout::left_to_right(Align::Center), |ui| {
                            ui.add(
                                egui::Label::new(
                                    RichText::new(label).size(12.5).color(text_color),
                                )
                                .truncate()
                                .selectable(false),
                            );
                        });
                    });
                } else {
                    ui.add(
                        egui::Label::new(RichText::new(label).size(12.5).color(text_color))
                            .truncate()
                            .selectable(false),
                    );
                }
            });
        });

    let sense_resp = ui.interact(
        frame_resp.response.rect,
        ui.id().with(("nav_item", label)),
        egui::Sense::click(),
    );
    if sense_resp.hovered() {
        ui.ctx().set_cursor_icon(egui::CursorIcon::PointingHand);
    }
    sense_resp.clicked()
}

fn format_bytes(bytes: u64) -> String {
    const KIB: f64 = 1024.0;
    const MIB: f64 = KIB * 1024.0;
    const GIB: f64 = MIB * 1024.0;
    let b = bytes as f64;
    if b >= GIB {
        format!("{:.2} GiB", b / GIB)
    } else if b >= MIB {
        format!("{:.2} MiB", b / MIB)
    } else if b >= KIB {
        format!("{:.1} KiB", b / KIB)
    } else {
        format!("{bytes} B")
    }
}
