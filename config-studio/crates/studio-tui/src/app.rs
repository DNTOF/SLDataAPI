//! Application state, navigation tree, input handling, and modal editor logic.
//!
//! Authored by DNTOF.

use crossterm::event::{KeyCode, KeyEvent, KeyModifiers, MouseButton, MouseEvent, MouseEventKind};
use ratatui::layout::Rect;
use studio_core::{
    BackupSnapshot, FieldSchema, FieldType, FieldValue, ModuleSchema, ResolvedEndpointView,
    StudioWorkspace, APIKEY_FILE_ID,
};

/// Active pane focus in the three-pane workspace layout.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum FocusPane {
    Nav,
    Content,
    Preview,
}

impl FocusPane {
    pub fn next(self) -> Self {
        match self {
            FocusPane::Nav => FocusPane::Content,
            FocusPane::Content => FocusPane::Preview,
            FocusPane::Preview => FocusPane::Nav,
        }
    }

    pub fn prev(self) -> Self {
        match self {
            FocusPane::Nav => FocusPane::Preview,
            FocusPane::Content => FocusPane::Nav,
            FocusPane::Preview => FocusPane::Content,
        }
    }
}

/// Content mode shown in the upper-right preview pane.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PreviewMode {
    Diff,
    FullYaml,
}

/// Target view represented by a selectable item in the left navigation pane.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum NavTarget {
    ConfigSection {
        file_id: String,
        section_indices: Vec<usize>,
        module_id: Option<String>,
        is_displaykit: bool,
    },
    Endpoints,
    Modules,
    Backups,
}

/// Selectable navigation item metadata.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct NavItem {
    pub label: String,
    pub short_hint: Option<String>,
    pub target: NavTarget,
}

/// Row entry rendered in the left navigation list.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum NavEntry {
    Header(String),
    Item(NavItem),
}

/// Lightweight pointer to a configuration field inside the active schema.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FieldRef {
    pub file_id: String,
    pub section_title: String,
    pub key: String,
}

/// Centered modal editor for `Int`, `Float`, `String`, `Secret`, and `List` fields.
#[derive(Debug, Clone, PartialEq)]
pub struct EditModal {
    pub file_id: String,
    pub key: String,
    pub label: String,
    pub field_type: FieldType,
    pub input: String,
    /// Cursor position expressed as a UTF-8 character index (0..=chars.count()).
    pub cursor: usize,
    pub min: Option<i64>,
    pub max: Option<i64>,
    pub min_float: Option<f64>,
    pub max_float: Option<f64>,
    pub hint: String,
    pub error: Option<String>,
}

impl EditModal {
    pub fn from_field(file_id: &str, field: &FieldSchema, current_value: &FieldValue) -> Self {
        let input = match (field.field_type, current_value) {
            (FieldType::List, FieldValue::List(items)) => items.join(", "),
            (FieldType::Int, FieldValue::Int(v)) => v.to_string(),
            (FieldType::Float, FieldValue::Float(_)) => current_value.to_display_string(),
            (_, FieldValue::String(s)) => s.clone(),
            _ => current_value.to_display_string(),
        };
        let cursor = input.chars().count();
        let hint = build_modal_hint(field);
        Self {
            file_id: file_id.to_string(),
            key: field.key.clone(),
            label: field.label.clone(),
            field_type: field.field_type,
            input,
            cursor,
            min: field.min,
            max: field.max,
            min_float: field.min_float,
            max_float: field.max_float,
            hint,
            error: None,
        }
    }

    pub fn char_len(&self) -> usize {
        self.input.chars().count()
    }

    fn byte_index_at(&self, char_idx: usize) -> usize {
        if char_idx == 0 {
            return 0;
        }
        self.input
            .char_indices()
            .nth(char_idx)
            .map(|(idx, _)| idx)
            .unwrap_or(self.input.len())
    }

    pub fn insert_char(&mut self, c: char) {
        let byte_idx = self.byte_index_at(self.cursor);
        self.input.insert(byte_idx, c);
        self.cursor = self.cursor.saturating_add(1);
        self.error = None;
    }

    pub fn backspace(&mut self) {
        if self.cursor == 0 {
            return;
        }
        let target_char = self.cursor - 1;
        let start = self.byte_index_at(target_char);
        let end = self.byte_index_at(self.cursor);
        self.input.replace_range(start..end, "");
        self.cursor = target_char;
        self.error = None;
    }

    pub fn delete_forward(&mut self) {
        if self.cursor >= self.char_len() {
            return;
        }
        let start = self.byte_index_at(self.cursor);
        let end = self.byte_index_at(self.cursor + 1);
        self.input.replace_range(start..end, "");
        self.error = None;
    }

    pub fn move_left(&mut self) {
        self.cursor = self.cursor.saturating_sub(1);
    }

    pub fn move_right(&mut self) {
        let len = self.char_len();
        if self.cursor < len {
            self.cursor += 1;
        }
    }

    pub fn move_home(&mut self) {
        self.cursor = 0;
    }

    pub fn move_end(&mut self) {
        self.cursor = self.char_len();
    }

    pub fn parse_value(&self) -> Result<FieldValue, String> {
        match self.field_type {
            FieldType::Int => {
                let trimmed = self.input.trim();
                let parsed = trimmed
                    .parse::<i64>()
                    .map_err(|_| "请输入有效的整数".to_string())?;
                if let Some(min) = self.min {
                    if parsed < min {
                        return Err(format!("数值不能小于最小值 {min}"));
                    }
                }
                if let Some(max) = self.max {
                    if parsed > max {
                        return Err(format!("数值不能大于最大值 {max}"));
                    }
                }
                Ok(FieldValue::Int(parsed))
            }
            FieldType::Float => {
                let trimmed = self.input.trim();
                let parsed = trimmed
                    .parse::<f64>()
                    .ok()
                    .filter(|v| v.is_finite())
                    .ok_or_else(|| "请输入有效的小数或数字".to_string())?;
                if let Some(min) = self.min_float {
                    if parsed < min {
                        return Err(format!("数值不能小于最小值 {min}"));
                    }
                }
                if let Some(max) = self.max_float {
                    if parsed > max {
                        return Err(format!("数值不能大于最大值 {max}"));
                    }
                }
                Ok(FieldValue::Float(parsed))
            }
            FieldType::String | FieldType::Secret => Ok(FieldValue::String(self.input.clone())),
            FieldType::List => {
                let items: Vec<String> = self
                    .input
                    .split(',')
                    .map(str::trim)
                    .filter(|s| !s.is_empty())
                    .map(ToString::to_string)
                    .collect();
                Ok(FieldValue::List(items))
            }
            FieldType::Bool | FieldType::Enum => Err("当前字段类型不使用文本弹窗编辑".to_string()),
        }
    }
}

fn build_modal_hint(field: &FieldSchema) -> String {
    match field.field_type {
        FieldType::Int => match (field.min, field.max) {
            (Some(min), Some(max)) => format!("请输入整数（范围：{min} ..= {max}）"),
            (Some(min), None) => format!("请输入整数（最小：{min}）"),
            (None, Some(max)) => format!("请输入整数（最大：{max}）"),
            (None, None) => "请输入整数".to_string(),
        },
        FieldType::Float => match (field.min_float, field.max_float) {
            (Some(min), Some(max)) => format!("请输入数字（范围：{min} ..= {max}）"),
            (Some(min), None) => format!("请输入数字（最小：{min}）"),
            (None, Some(max)) => format!("请输入数字（最大：{max}）"),
            (None, None) => "请输入数字".to_string(),
        },
        FieldType::List => "多个条目请使用英文逗号（,）分隔；留空表示空列表".to_string(),
        FieldType::Secret => "敏感配置项（写入 YAML 时保留明文）".to_string(),
        FieldType::String => field
            .placeholder
            .as_deref()
            .map(|p| format!("提示：{}", p.replace('\n', " / ")))
            .unwrap_or_else(|| "请输入文本值（留空表示空字符串）".to_string()),
        FieldType::Bool | FieldType::Enum => String::new(),
    }
}

/// Screen regions recorded during rendering for mouse click and wheel hit-testing.
#[derive(Debug, Clone, Copy, Default)]
pub struct LayoutRects {
    pub nav: Rect,
    pub content_list: Rect,
    pub preview: Rect,
}

impl LayoutRects {
    fn contains(rect: Rect, column: u16, row: u16) -> bool {
        column >= rect.x
            && column < rect.x.saturating_add(rect.width)
            && row >= rect.y
            && row < rect.y.saturating_add(rect.height)
    }
}

/// Root TUI application controller wrapping `StudioWorkspace`.
pub struct App {
    pub workspace: StudioWorkspace,
    pub nav_entries: Vec<NavEntry>,
    pub nav_selectable_indices: Vec<usize>,
    pub nav_selected: usize,
    pub nav_scroll: usize,
    pub focus: FocusPane,
    pub field_selected: usize,
    pub field_scroll: usize,
    pub displaykit_selected: usize,
    pub endpoint_selected: usize,
    pub endpoint_scroll: usize,
    pub module_selected: usize,
    pub backup_selected: usize,
    pub preview_mode: PreviewMode,
    pub preview_scroll: usize,
    pub filter_active: bool,
    pub filter_query: String,
    pub edit_modal: Option<EditModal>,
    pub layout_rects: LayoutRects,
    pub should_quit: bool,
    backup_cache: Vec<BackupSnapshot>,
    backup_preview_cache: Option<(String, String)>,
    pub lang: studio_core::i18n::UiLang,
}

impl App {
    pub fn new(workspace: StudioWorkspace) -> Self {
        Self::with_lang(workspace, None)
    }

    pub fn with_lang(
        workspace: StudioWorkspace,
        lang_override: Option<studio_core::i18n::UiLang>,
    ) -> Self {
        let lang = lang_override.unwrap_or_else(|| studio_core::i18n::initial_lang(&workspace));
        let nav_entries = build_nav_entries(&workspace);
        let nav_selectable_indices: Vec<usize> = nav_entries
            .iter()
            .enumerate()
            .filter_map(|(idx, entry)| matches!(entry, NavEntry::Item(_)).then_some(idx))
            .collect();

        let backup_cache = workspace.list_all_backups();
        let mut app = Self {
            workspace,
            nav_entries,
            nav_selectable_indices,
            nav_selected: 0,
            nav_scroll: 0,
            focus: FocusPane::Content,
            field_selected: 0,
            field_scroll: 0,
            displaykit_selected: 0,
            endpoint_selected: 0,
            endpoint_scroll: 0,
            module_selected: 0,
            backup_selected: 0,
            preview_mode: PreviewMode::Diff,
            preview_scroll: 0,
            filter_active: false,
            filter_query: String::new(),
            edit_modal: None,
            layout_rects: LayoutRects::default(),
            should_quit: false,
            backup_cache,
            backup_preview_cache: None,
            lang,
        };
        app.refresh_backup_preview_cache();
        app
    }

    /// Translates interface text for the current language.
    pub fn t(&self, text: &str) -> String {
        studio_core::i18n::loc(self.lang, text).into_owned()
    }

    pub fn current_nav_item(&self) -> &NavItem {
        let entry_idx = self
            .nav_selectable_indices
            .get(self.nav_selected)
            .copied()
            .unwrap_or(0);
        match self.nav_entries.get(entry_idx) {
            Some(NavEntry::Item(item)) => item,
            _ => panic!("nav_selectable_indices must point to NavEntry::Item"),
        }
    }

    pub fn current_nav_entry_index(&self) -> usize {
        self.nav_selectable_indices
            .get(self.nav_selected)
            .copied()
            .unwrap_or(0)
    }

    /// Returns whether the module associated with `module_id` is currently installed.
    pub fn is_module_installed(&self, module_id: &str) -> bool {
        self.workspace
            .module_states
            .get(module_id)
            .map(|s| s.installed)
            .unwrap_or(false)
    }

    /// Returns the list of visible configuration fields for the current navigation item,
    /// filtered case-insensitively by `filter_query` against Chinese label, key, and description.
    pub fn visible_fields(&self) -> Vec<FieldRef> {
        let NavTarget::ConfigSection {
            file_id,
            section_indices,
            is_displaykit,
            ..
        } = &self.current_nav_item().target
        else {
            return Vec::new();
        };

        if *is_displaykit {
            return Vec::new();
        }

        let Some(file_schema) = self.workspace.schema.file_by_id(file_id) else {
            return Vec::new();
        };

        let query = self.filter_query.trim().to_ascii_lowercase();
        let mut refs = Vec::new();

        for &sec_idx in section_indices {
            let Some(section) = file_schema.sections.get(sec_idx) else {
                continue;
            };
            for field in &section.fields {
                if !query.is_empty() {
                    let matched = field.label.to_ascii_lowercase().contains(&query)
                        || field.key.to_ascii_lowercase().contains(&query)
                        || field.desc.to_ascii_lowercase().contains(&query);
                    if !matched {
                        continue;
                    }
                }
                refs.push(FieldRef {
                    file_id: file_id.clone(),
                    section_title: section.title.clone(),
                    key: field.key.clone(),
                });
            }
        }

        refs
    }

    /// Returns the currently selected field reference and schema definition, if any.
    pub fn selected_field(&self) -> Option<(FieldRef, &FieldSchema)> {
        let fields = self.visible_fields();
        let idx = self.field_selected.min(fields.len().saturating_sub(1));
        let field_ref = fields.get(idx)?.clone();
        let schema = self
            .workspace
            .schema
            .find_field(&field_ref.file_id, &field_ref.key)?;
        Some((field_ref, schema))
    }

    /// Returns the effective current value for a field.
    pub fn field_value<'a>(&'a self, file_id: &str, field: &'a FieldSchema) -> &'a FieldValue {
        self.workspace
            .get_value(file_id, &field.key)
            .unwrap_or(&field.value)
    }

    /// Returns the list of visible endpoints filtered case-insensitively by `filter_query`.
    pub fn visible_endpoints(&self) -> Vec<ResolvedEndpointView> {
        let views = self.workspace.endpoint_views();
        let query = self.filter_query.trim().to_ascii_lowercase();
        if query.is_empty() {
            return views;
        }
        views
            .into_iter()
            .filter(|v| {
                v.module_id.to_ascii_lowercase().contains(&query)
                    || v.category.to_ascii_lowercase().contains(&query)
                    || v.path.to_ascii_lowercase().contains(&query)
                    || v.label.to_ascii_lowercase().contains(&query)
                    || v.resolved_url.to_ascii_lowercase().contains(&query)
                    || v.method.to_ascii_lowercase().contains(&query)
                    || v.desc.to_ascii_lowercase().contains(&query)
                    || v.acl_key
                        .as_deref()
                        .is_some_and(|k| k.to_ascii_lowercase().contains(&query))
            })
            .collect()
    }

    /// Returns the currently selected endpoint view, if any.
    pub fn selected_endpoint(&self) -> Option<ResolvedEndpointView> {
        let eps = self.visible_endpoints();
        if eps.is_empty() {
            return None;
        }
        let idx = self.endpoint_selected.min(eps.len() - 1);
        eps.into_iter().nth(idx)
    }

    /// Returns whether an endpoint item has unsaved modifications in ACL or its own config toggle.
    pub fn is_endpoint_modified(&self, view: &ResolvedEndpointView) -> bool {
        let acl_mod = view
            .acl_key
            .as_deref()
            .is_some_and(|k| self.workspace.is_endpoint_acl_modified(k));
        let cfg_mod = view.config_toggle.as_ref().is_some_and(|(f, k)| {
            !(view.acl_key.is_some() && f == "sldata" && k == "control_enabled")
                && self.workspace.is_key_modified(f, k)
        });
        acl_mod || cfg_mod
    }

    /// Returns the currently selected module schema when in the Modules view.
    pub fn selected_module(&self) -> Option<&ModuleSchema> {
        let mods = &self.workspace.schema.modules;
        if mods.is_empty() {
            return None;
        }
        let idx = self.module_selected.min(mods.len() - 1);
        mods.get(idx)
    }

    /// Returns the cached list of backup snapshots (newest first).
    pub fn backups(&self) -> &[BackupSnapshot] {
        &self.backup_cache
    }

    /// Returns the currently selected backup snapshot, if any.
    pub fn selected_backup(&self) -> Option<&BackupSnapshot> {
        if self.backup_cache.is_empty() {
            return None;
        }
        let idx = self.backup_selected.min(self.backup_cache.len() - 1);
        self.backup_cache.get(idx)
    }

    /// Returns the cached YAML preview snippet for the currently selected backup snapshot.
    pub fn selected_backup_preview(&self) -> Option<&str> {
        let selected = self.selected_backup()?;
        let (cached_id, text) = self.backup_preview_cache.as_ref()?;
        (cached_id == &selected.id).then_some(text.as_str())
    }

    /// Determines which config file id the right preview pane should display.
    pub fn active_preview_file_id(&self) -> String {
        match &self.current_nav_item().target {
            NavTarget::ConfigSection { file_id, .. } => file_id.clone(),
            NavTarget::Endpoints => APIKEY_FILE_ID.to_string(),
            NavTarget::Modules => match self.selected_module().map(|m| m.id.as_str()) {
                Some("echo") => "echo".to_string(),
                Some("hitinf") => "hitinf".to_string(),
                _ => "sldata".to_string(),
            },
            NavTarget::Backups => self
                .selected_backup()
                .map(|b| b.file_id.clone())
                .unwrap_or_else(|| "sldata".to_string()),
        }
    }

    /// Counts modified active keys owned by a given navigation item.
    pub fn nav_modified_count(&self, item: &NavItem) -> usize {
        if matches!(item.target, NavTarget::Endpoints) {
            return self.workspace.apikey_modified_count();
        }
        let NavTarget::ConfigSection {
            file_id,
            section_indices,
            module_id,
            is_displaykit,
        } = &item.target
        else {
            return 0;
        };
        if *is_displaykit {
            return 0;
        }
        if let Some(mod_id) = module_id.as_deref() {
            if !self.is_module_installed(mod_id) {
                return 0;
            }
        }
        let Some(file_schema) = self.workspace.schema.file_by_id(file_id) else {
            return 0;
        };
        let mut count = 0;
        for &sec_idx in section_indices {
            let Some(section) = file_schema.sections.get(sec_idx) else {
                continue;
            };
            if let Some(sec_mod) = section.module.as_deref() {
                if !self.is_module_installed(sec_mod) {
                    continue;
                }
            }
            for field in &section.fields {
                if let Some(field_mod) = field.module.as_deref() {
                    if !self.is_module_installed(field_mod) {
                        continue;
                    }
                }
                if self.workspace.is_key_modified(file_id, &field.key) {
                    count += 1;
                }
            }
        }
        count
    }

    /// Refreshes the cached backup snapshot list and preview snippet.
    pub fn refresh_backups(&mut self) {
        self.backup_cache = self.workspace.list_all_backups();
        if self.backup_cache.is_empty() {
            self.backup_selected = 0;
        } else if self.backup_selected >= self.backup_cache.len() {
            self.backup_selected = self.backup_cache.len() - 1;
        }
        self.refresh_backup_preview_cache();
    }

    fn refresh_backup_preview_cache(&mut self) {
        let Some(selected_id) = self.selected_backup().map(|b| b.id.clone()) else {
            self.backup_preview_cache = None;
            return;
        };
        if self
            .backup_preview_cache
            .as_ref()
            .is_some_and(|(id, _)| id == &selected_id)
        {
            return;
        }
        match self.workspace.preview_backup(&selected_id) {
            Ok(text) => {
                self.backup_preview_cache = Some((selected_id, text));
            }
            Err(err) => {
                self.backup_preview_cache = Some((selected_id, format!("# 无法读取备份：{err}")));
            }
        }
    }

    /// Appends a user-facing operation line to `workspace.logs`.
    pub fn append_log(&mut self, message: impl Into<String>) {
        self.workspace.logs.push(format!("[操作] {}", message.into()));
    }

    /// Primary keyboard dispatcher.
    ///
    /// Priority strictly enforces: Ctrl+C -> EditModal -> Filter input -> Normal global shortcuts.
    pub fn handle_key(&mut self, key: KeyEvent) {
        if key.modifiers.contains(KeyModifiers::CONTROL)
            && matches!(key.code, KeyCode::Char('c') | KeyCode::Char('C'))
        {
            self.should_quit = true;
            return;
        }

        // Priority 1: centered edit modal captures all input; global shortcuts never run.
        if self.edit_modal.is_some() {
            self.handle_modal_key(key);
            return;
        }

        // Priority 2: filter input bar captures all input.
        if self.filter_active {
            self.handle_filter_key(key);
            return;
        }

        // Priority 3: normal workspace shortcuts (no V / manual version switch binding).
        if key.modifiers.contains(KeyModifiers::CONTROL)
            && matches!(key.code, KeyCode::Char('s') | KeyCode::Char('S'))
        {
            self.save_workspace();
            return;
        }

        match key.code {
            KeyCode::Char('q') | KeyCode::Char('Q') => {
                self.should_quit = true;
            }
            KeyCode::Char('L') => {
                self.lang = match self.lang {
                    studio_core::i18n::UiLang::Zh => studio_core::i18n::UiLang::En,
                    studio_core::i18n::UiLang::En => studio_core::i18n::UiLang::Zh,
                };
            }
            KeyCode::Esc => {
                if !self.filter_query.is_empty() {
                    self.filter_query.clear();
                    self.field_selected = 0;
                    self.field_scroll = 0;
                    self.endpoint_selected = 0;
                    self.endpoint_scroll = 0;
                    self.append_log("已清空过滤条件。");
                }
            }
            KeyCode::Tab | KeyCode::Right | KeyCode::Char('l') => {
                self.focus = self.focus.next();
            }
            KeyCode::BackTab | KeyCode::Left | KeyCode::Char('h') => {
                self.focus = self.focus.prev();
            }
            KeyCode::Up | KeyCode::Char('k') => self.move_up(1),
            KeyCode::Down | KeyCode::Char('j') => self.move_down(1),
            KeyCode::PageUp => self.move_up(8),
            KeyCode::PageDown => self.move_down(8),
            KeyCode::Home => self.move_home(),
            KeyCode::End => self.move_end(),
            KeyCode::Char('/') => {
                self.filter_active = true;
                if matches!(
                    self.current_nav_item().target,
                    NavTarget::ConfigSection { .. } | NavTarget::Endpoints
                ) {
                    self.focus = FocusPane::Content;
                }
            }
            KeyCode::Char('d') | KeyCode::Char('D') => {
                self.preview_mode = match self.preview_mode {
                    PreviewMode::Diff => PreviewMode::FullYaml,
                    PreviewMode::FullYaml => PreviewMode::Diff,
                };
                self.preview_scroll = 0;
                let mode_label = match self.preview_mode {
                    PreviewMode::Diff => "Diff",
                    PreviewMode::FullYaml => "完整 YAML",
                };
                self.append_log(format!("右侧预览已切换为 {mode_label} 模式。"));
            }
            KeyCode::Char('s') | KeyCode::Char('S') | KeyCode::Char('w') | KeyCode::Char('W') => {
                self.save_workspace();
            }
            KeyCode::Char('r') | KeyCode::Char('R') => {
                self.reset_selected_item();
            }
            KeyCode::Char('i') | KeyCode::Char('I') => {
                self.toggle_context_module();
            }
            KeyCode::Char('m') | KeyCode::Char('M') => {
                self.fetch_context_module_or_all();
            }
            KeyCode::Enter => self.handle_activate(true),
            KeyCode::Char(' ') => self.handle_activate(false),
            _ => {}
        }
    }

    fn handle_modal_key(&mut self, key: KeyEvent) {
        match key.code {
            KeyCode::Esc => {
                self.edit_modal = None;
            }
            KeyCode::Enter => {
                let commit = self.edit_modal.as_ref().map(|modal| {
                    (
                        modal.file_id.clone(),
                        modal.key.clone(),
                        modal.label.clone(),
                        modal.parse_value(),
                    )
                });
                if let Some((file_id, field_key, label, parsed)) = commit {
                    match parsed {
                        Ok(value) => match self.workspace.set_value(&file_id, &field_key, value.clone()) {
                            Ok(()) => {
                                // Close modal immediately and never re-open on Enter.
                                self.edit_modal = None;
                                self.append_log(format!(
                                    "已修改 {label} ({file_id}.{field_key}) = {}",
                                    value.to_display_string()
                                ));
                            }
                            Err(err) => {
                                if let Some(modal) = self.edit_modal.as_mut() {
                                    modal.error = Some(err.to_string());
                                }
                            }
                        },
                        Err(msg) => {
                            if let Some(modal) = self.edit_modal.as_mut() {
                                modal.error = Some(msg);
                            }
                        }
                    }
                }
            }
            KeyCode::Backspace => {
                if let Some(modal) = self.edit_modal.as_mut() {
                    modal.backspace();
                }
            }
            KeyCode::Delete => {
                if let Some(modal) = self.edit_modal.as_mut() {
                    modal.delete_forward();
                }
            }
            KeyCode::Left => {
                if let Some(modal) = self.edit_modal.as_mut() {
                    modal.move_left();
                }
            }
            KeyCode::Right => {
                if let Some(modal) = self.edit_modal.as_mut() {
                    modal.move_right();
                }
            }
            KeyCode::Home => {
                if let Some(modal) = self.edit_modal.as_mut() {
                    modal.move_home();
                }
            }
            KeyCode::End => {
                if let Some(modal) = self.edit_modal.as_mut() {
                    modal.move_end();
                }
            }
            KeyCode::Char(c) => {
                if !key
                    .modifiers
                    .intersects(KeyModifiers::CONTROL | KeyModifiers::ALT)
                {
                    if let Some(modal) = self.edit_modal.as_mut() {
                        modal.insert_char(c);
                    }
                }
            }
            _ => {}
        }
    }

    fn handle_filter_key(&mut self, key: KeyEvent) {
        match key.code {
            KeyCode::Enter => {
                self.filter_active = false;
            }
            KeyCode::Esc => {
                self.filter_query.clear();
                self.filter_active = false;
                self.field_selected = 0;
                self.field_scroll = 0;
                self.endpoint_selected = 0;
                self.endpoint_scroll = 0;
            }
            KeyCode::Backspace => {
                self.filter_query.pop();
                self.field_selected = 0;
                self.field_scroll = 0;
                self.endpoint_selected = 0;
                self.endpoint_scroll = 0;
            }
            KeyCode::Char(c) => {
                if !key
                    .modifiers
                    .intersects(KeyModifiers::CONTROL | KeyModifiers::ALT)
                {
                    self.filter_query.push(c);
                    self.field_selected = 0;
                    self.field_scroll = 0;
                    self.endpoint_selected = 0;
                    self.endpoint_scroll = 0;
                }
            }
            _ => {}
        }
    }

    /// Handles mouse click and scroll events within recorded pane rectangles.
    pub fn handle_mouse(&mut self, mouse: MouseEvent) {
        if self.edit_modal.is_some() {
            return;
        }
        let col = mouse.column;
        let row = mouse.row;

        match mouse.kind {
            MouseEventKind::Down(MouseButton::Left) => {
                if LayoutRects::contains(self.layout_rects.nav, col, row) {
                    self.focus = FocusPane::Nav;
                    let inner_y = row.saturating_sub(self.layout_rects.nav.y.saturating_add(1)) as usize;
                    let target_entry = self.nav_scroll.saturating_add(inner_y);
                    if let Some(sel_idx) = self
                        .nav_selectable_indices
                        .iter()
                        .position(|&entry_idx| entry_idx == target_entry)
                    {
                        self.select_nav(sel_idx);
                    }
                } else if LayoutRects::contains(self.layout_rects.content_list, col, row) {
                    self.focus = FocusPane::Content;
                    let inner_y = row
                        .saturating_sub(self.layout_rects.content_list.y.saturating_add(1))
                        as usize;
                    match self.current_nav_item().target.clone() {
                        NavTarget::ConfigSection { is_displaykit, .. } => {
                            if is_displaykit {
                                // Table has 1 header row.
                                if inner_y > 0 {
                                    let idx = inner_y - 1;
                                    let max = self
                                        .workspace
                                        .schema
                                        .displaykit_constants
                                        .len()
                                        .saturating_sub(1);
                                    self.displaykit_selected = idx.min(max);
                                }
                            } else {
                                let len = self.visible_fields().len();
                                let idx = self.field_scroll.saturating_add(inner_y);
                                if idx < len {
                                    self.field_selected = idx;
                                }
                            }
                        }
                        NavTarget::Endpoints => {
                            let len = self.visible_endpoints().len();
                            let idx = self.endpoint_scroll.saturating_add(inner_y);
                            if idx < len {
                                self.endpoint_selected = idx;
                            }
                        }
                        NavTarget::Modules => {
                            let len = self.workspace.schema.modules.len();
                            if inner_y < len {
                                self.module_selected = inner_y;
                                self.preview_scroll = 0;
                            }
                        }
                        NavTarget::Backups => {
                            let len = self.backup_cache.len();
                            if inner_y < len {
                                self.backup_selected = inner_y;
                                self.preview_scroll = 0;
                                self.refresh_backup_preview_cache();
                            }
                        }
                    }
                } else if LayoutRects::contains(self.layout_rects.preview, col, row) {
                    self.focus = FocusPane::Preview;
                }
            }
            MouseEventKind::ScrollUp => {
                if LayoutRects::contains(self.layout_rects.nav, col, row) {
                    let prev = self.focus;
                    self.focus = FocusPane::Nav;
                    self.move_up(1);
                    self.focus = prev;
                } else if LayoutRects::contains(self.layout_rects.content_list, col, row) {
                    let prev = self.focus;
                    self.focus = FocusPane::Content;
                    self.move_up(1);
                    self.focus = prev;
                } else if LayoutRects::contains(self.layout_rects.preview, col, row) {
                    self.preview_scroll = self.preview_scroll.saturating_sub(3);
                }
            }
            MouseEventKind::ScrollDown => {
                if LayoutRects::contains(self.layout_rects.nav, col, row) {
                    let prev = self.focus;
                    self.focus = FocusPane::Nav;
                    self.move_down(1);
                    self.focus = prev;
                } else if LayoutRects::contains(self.layout_rects.content_list, col, row) {
                    let prev = self.focus;
                    self.focus = FocusPane::Content;
                    self.move_down(1);
                    self.focus = prev;
                } else if LayoutRects::contains(self.layout_rects.preview, col, row) {
                    self.preview_scroll = self.preview_scroll.saturating_add(3);
                }
            }
            _ => {}
        }
    }

    fn select_nav(&mut self, idx: usize) {
        if self.nav_selectable_indices.is_empty() {
            return;
        }
        let clamped = idx.min(self.nav_selectable_indices.len() - 1);
        if clamped != self.nav_selected {
            self.nav_selected = clamped;
            self.field_selected = 0;
            self.field_scroll = 0;
            self.displaykit_selected = 0;
            self.endpoint_selected = 0;
            self.endpoint_scroll = 0;
            self.preview_scroll = 0;
            if matches!(self.current_nav_item().target, NavTarget::Backups) {
                self.refresh_backups();
            }
        }
    }

    fn move_up(&mut self, step: usize) {
        match self.focus {
            FocusPane::Nav => {
                let target = self.nav_selected.saturating_sub(step);
                self.select_nav(target);
            }
            FocusPane::Content => match self.current_nav_item().target {
                NavTarget::ConfigSection { is_displaykit, .. } => {
                    if is_displaykit {
                        self.displaykit_selected = self.displaykit_selected.saturating_sub(step);
                    } else {
                        self.field_selected = self.field_selected.saturating_sub(step);
                    }
                }
                NavTarget::Endpoints => {
                    self.endpoint_selected = self.endpoint_selected.saturating_sub(step);
                }
                NavTarget::Modules => {
                    let prev = self.module_selected;
                    self.module_selected = self.module_selected.saturating_sub(step);
                    if self.module_selected != prev {
                        self.preview_scroll = 0;
                    }
                }
                NavTarget::Backups => {
                    let prev = self.backup_selected;
                    self.backup_selected = self.backup_selected.saturating_sub(step);
                    if self.backup_selected != prev {
                        self.preview_scroll = 0;
                        self.refresh_backup_preview_cache();
                    }
                }
            },
            FocusPane::Preview => {
                self.preview_scroll = self.preview_scroll.saturating_sub(step);
            }
        }
    }

    fn move_down(&mut self, step: usize) {
        match self.focus {
            FocusPane::Nav => {
                let max = self.nav_selectable_indices.len().saturating_sub(1);
                let target = self.nav_selected.saturating_add(step).min(max);
                self.select_nav(target);
            }
            FocusPane::Content => match self.current_nav_item().target {
                NavTarget::ConfigSection { is_displaykit, .. } => {
                    if is_displaykit {
                        let max = self
                            .workspace
                            .schema
                            .displaykit_constants
                            .len()
                            .saturating_sub(1);
                        self.displaykit_selected = self.displaykit_selected.saturating_add(step).min(max);
                    } else {
                        let max = self.visible_fields().len().saturating_sub(1);
                        self.field_selected = self.field_selected.saturating_add(step).min(max);
                    }
                }
                NavTarget::Endpoints => {
                    let max = self.visible_endpoints().len().saturating_sub(1);
                    self.endpoint_selected = self.endpoint_selected.saturating_add(step).min(max);
                }
                NavTarget::Modules => {
                    let max = self.workspace.schema.modules.len().saturating_sub(1);
                    let prev = self.module_selected;
                    self.module_selected = self.module_selected.saturating_add(step).min(max);
                    if self.module_selected != prev {
                        self.preview_scroll = 0;
                    }
                }
                NavTarget::Backups => {
                    let max = self.backup_cache.len().saturating_sub(1);
                    let prev = self.backup_selected;
                    self.backup_selected = self.backup_selected.saturating_add(step).min(max);
                    if self.backup_selected != prev {
                        self.preview_scroll = 0;
                        self.refresh_backup_preview_cache();
                    }
                }
            },
            FocusPane::Preview => {
                self.preview_scroll = self.preview_scroll.saturating_add(step);
            }
        }
    }

    fn move_home(&mut self) {
        match self.focus {
            FocusPane::Nav => self.select_nav(0),
            FocusPane::Content => match self.current_nav_item().target {
                NavTarget::ConfigSection { is_displaykit, .. } => {
                    if is_displaykit {
                        self.displaykit_selected = 0;
                    } else {
                        self.field_selected = 0;
                    }
                }
                NavTarget::Endpoints => {
                    self.endpoint_selected = 0;
                }
                NavTarget::Modules => {
                    self.module_selected = 0;
                    self.preview_scroll = 0;
                }
                NavTarget::Backups => {
                    self.backup_selected = 0;
                    self.preview_scroll = 0;
                    self.refresh_backup_preview_cache();
                }
            },
            FocusPane::Preview => {
                self.preview_scroll = 0;
            }
        }
    }

    fn move_end(&mut self) {
        match self.focus {
            FocusPane::Nav => {
                let last = self.nav_selectable_indices.len().saturating_sub(1);
                self.select_nav(last);
            }
            FocusPane::Content => match self.current_nav_item().target {
                NavTarget::ConfigSection { is_displaykit, .. } => {
                    if is_displaykit {
                        self.displaykit_selected = self
                            .workspace
                            .schema
                            .displaykit_constants
                            .len()
                            .saturating_sub(1);
                    } else {
                        self.field_selected = self.visible_fields().len().saturating_sub(1);
                    }
                }
                NavTarget::Endpoints => {
                    self.endpoint_selected = self.visible_endpoints().len().saturating_sub(1);
                }
                NavTarget::Modules => {
                    self.module_selected = self.workspace.schema.modules.len().saturating_sub(1);
                    self.preview_scroll = 0;
                }
                NavTarget::Backups => {
                    self.backup_selected = self.backup_cache.len().saturating_sub(1);
                    self.preview_scroll = 0;
                    self.refresh_backup_preview_cache();
                }
            },
            FocusPane::Preview => {
                self.preview_scroll = self.preview_scroll.saturating_add(1000);
            }
        }
    }

    fn handle_activate(&mut self, is_enter: bool) {
        match self.focus {
            FocusPane::Nav => {
                self.focus = FocusPane::Content;
            }
            FocusPane::Content => match self.current_nav_item().target.clone() {
                NavTarget::ConfigSection { is_displaykit, .. } => {
                    if is_displaykit {
                        self.append_log("DisplayKit 无 YAML 配置项，仅展示 8 项内置只读常量。");
                    } else {
                        self.activate_selected_field();
                    }
                }
                NavTarget::Endpoints => {
                    self.activate_selected_endpoint(is_enter);
                }
                NavTarget::Modules => {
                    if is_enter {
                        self.fetch_selected_module();
                    } else {
                        self.toggle_selected_module();
                    }
                }
                NavTarget::Backups => {
                    if is_enter {
                        self.restore_selected_backup();
                    }
                }
            },
            FocusPane::Preview => {}
        }
    }

    fn activate_selected_field(&mut self) {
        let Some((field_ref, field)) = self.selected_field() else {
            return;
        };
        let file_id = field_ref.file_id;
        let key = field_ref.key;
        let label = field.label.clone();
        let field_type = field.field_type;
        let current = self.field_value(&file_id, field).clone();

        match field_type {
            FieldType::Bool => {
                let next = !current.as_bool().unwrap_or(false);
                if let Err(err) = self
                    .workspace
                    .set_value(&file_id, &key, FieldValue::Bool(next))
                {
                    self.append_log(format!("切换失败：{err}"));
                } else {
                    self.append_log(format!("已切换 {label} ({file_id}.{key}) = {next}"));
                }
            }
            FieldType::Enum => {
                if field.options.is_empty() {
                    return;
                }
                let curr_str = current.as_str().unwrap_or("");
                let next_idx = field
                    .options
                    .iter()
                    .position(|o| o == curr_str)
                    .map(|i| (i + 1) % field.options.len())
                    .unwrap_or(0);
                let next_val = field.options[next_idx].clone();
                if let Err(err) = self
                    .workspace
                    .set_value(&file_id, &key, FieldValue::String(next_val.clone()))
                {
                    self.append_log(format!("切换枚举失败：{err}"));
                } else {
                    self.append_log(format!("已切换 {label} ({file_id}.{key}) = {next_val}"));
                }
            }
            FieldType::Int
            | FieldType::Float
            | FieldType::String
            | FieldType::Secret
            | FieldType::List => {
                let modal = EditModal::from_field(&file_id, field, &current);
                self.edit_modal = Some(modal);
            }
        }
    }

    fn activate_selected_endpoint(&mut self, is_enter: bool) {
        let Some(ep) = self.selected_endpoint() else {
            return;
        };
        if is_enter {
            if let Some(ref acl_key) = ep.acl_key {
                let next = !ep.catalog_enabled.unwrap_or(false);
                if let Err(err) = self.workspace.set_endpoint_catalog(acl_key, next) {
                    self.append_log(format!("切换端点开关失败：{err}"));
                } else {
                    self.append_log(format!(
                        "已切换端点 {} 全局开关为 {}",
                        ep.path,
                        if next { "开启" } else { "关闭" }
                    ));
                }
            } else if let Some((ref file_id, ref key)) = ep.config_toggle {
                let next = !ep.config_enabled.unwrap_or(false);
                if let Err(err) = self
                    .workspace
                    .set_value(file_id, key, FieldValue::Bool(next))
                {
                    self.append_log(format!("切换开关失败：{err}"));
                } else {
                    self.append_log(format!("已切换 {file_id}.{key} = {next}"));
                }
            } else {
                self.append_log("当前端点为只读或常驻端点，无独立开关。");
            }
        } else if let Some(ref acl_key) = ep.acl_key {
            if let Some(curr_grant) = ep.duty_grant {
                let next_grant = curr_grant.cycle_next();
                if let Err(err) = self.workspace.set_duty_grant(acl_key, next_grant) {
                    self.append_log(format!("切换值班模板权限失败：{err}"));
                } else {
                    self.append_log(format!(
                        "已切换端点 {} 值班模板权限为「{}」",
                        ep.path,
                        next_grant.mode_label()
                    ));
                }
            }
        } else {
            self.append_log("当前端点未绑定值班模板（duty）权限。");
        }
    }

    fn reset_selected_item(&mut self) {
        if matches!(self.current_nav_item().target, NavTarget::Endpoints) {
            self.reset_selected_endpoint();
        } else {
            self.reset_selected_field();
        }
    }

    fn reset_selected_endpoint(&mut self) {
        let Some(ep) = self.selected_endpoint() else {
            return;
        };
        let mut changed_any = false;
        if let Some(ref acl_key) = ep.acl_key {
            if let Err(err) = self.workspace.reset_endpoint_catalog(acl_key) {
                self.append_log(format!("还原端点开关失败：{err}"));
                return;
            }
            if let Err(err) = self.workspace.reset_duty_grant(acl_key) {
                self.append_log(format!("还原值班模板权限失败：{err}"));
                return;
            }
            changed_any = true;
        }
        if let Some((ref file_id, ref key)) = ep.config_toggle {
            let is_redundant_control =
                ep.acl_key.is_some() && file_id == "sldata" && key == "control_enabled";
            if !is_redundant_control {
                if let Err(err) = self.workspace.reset_key(file_id, key) {
                    self.append_log(format!("还原开关失败：{err}"));
                    return;
                }
                changed_any = true;
            }
        }
        if changed_any {
            self.append_log(format!("已还原端点 {} ({}) 至基线值。", ep.label, ep.path));
        } else {
            self.append_log("当前端点为只读或常驻端点，无需还原。");
        }
    }

    fn reset_selected_field(&mut self) {
        let Some((field_ref, field)) = self.selected_field() else {
            return;
        };
        let label = field.label.clone();
        match self.workspace.reset_key(&field_ref.file_id, &field_ref.key) {
            Ok(()) => {
                self.append_log(format!(
                    "已还原 {label} ({}.{}) 至基线值。",
                    field_ref.file_id, field_ref.key
                ));
            }
            Err(err) => {
                self.append_log(format!("还原失败：{err}"));
            }
        }
    }

    fn save_workspace(&mut self) {
        match self.workspace.save_all_with_backup() {
            Ok(_report) => {
                self.refresh_backups();
            }
            Err(err) => {
                self.append_log(format!("保存失败：{err}"));
            }
        }
    }

    fn toggle_selected_module(&mut self) {
        let Some(module_id) = self.selected_module().map(|m| m.id.clone()) else {
            return;
        };
        if let Err(err) = self.workspace.toggle_module_installed(&module_id) {
            self.append_log(format!("切换安装态失败：{err}"));
        }
    }

    fn toggle_context_module(&mut self) {
        let target_mod = match &self.current_nav_item().target {
            NavTarget::Modules => self.selected_module().map(|m| m.id.clone()),
            NavTarget::ConfigSection { module_id, .. } => module_id.clone(),
            NavTarget::Endpoints => self
                .selected_endpoint()
                .map(|ep| ep.module_id)
                .filter(|id| id != "core"),
            NavTarget::Backups => None,
        };
        let Some(module_id) = target_mod else {
            self.append_log("当前分组未绑定独立模块，请先切换到模块分组或「模块管理与拉取 (9)」。");
            return;
        };
        if let Err(err) = self.workspace.toggle_module_installed(&module_id) {
            self.append_log(format!("切换安装态失败：{err}"));
        }
    }

    fn fetch_selected_module(&mut self) {
        let Some(module_id) = self.selected_module().map(|m| m.id.clone()) else {
            return;
        };
        if let Err(err) = self.workspace.fetch_and_verify_module(&module_id) {
            self.append_log(format!("拉取校验失败：{err}"));
        }
    }

    fn fetch_context_module_or_all(&mut self) {
        match &self.current_nav_item().target {
            NavTarget::Modules => self.fetch_selected_module(),
            NavTarget::ConfigSection {
                module_id: Some(mod_id),
                ..
            } => {
                let id = mod_id.clone();
                if let Err(err) = self.workspace.fetch_and_verify_module(&id) {
                    self.append_log(format!("拉取模块 {id} 失败：{err}"));
                }
            }
            _ => {
                let ids: Vec<String> = self
                    .workspace
                    .schema
                    .modules
                    .iter()
                    .map(|m| m.id.clone())
                    .collect();
                for id in ids {
                    if let Err(err) = self.workspace.fetch_and_verify_module(&id) {
                        self.append_log(format!("拉取模块 {id} 失败：{err}"));
                    }
                }
            }
        }
    }

    fn restore_selected_backup(&mut self) {
        let Some(snapshot_id) = self.selected_backup().map(|b| b.id.clone()) else {
            self.append_log("当前没有可恢复的备份快照。");
            return;
        };
        if let Err(err) = self.workspace.restore_backup(&snapshot_id) {
            self.append_log(format!("恢复备份失败：{err}"));
        }
    }
}

fn build_nav_entries(workspace: &StudioWorkspace) -> Vec<NavEntry> {
    let mut entries = Vec::new();

    entries.push(NavEntry::Header("核心分组".to_string()));
    if let Some(sldata) = workspace.schema.file_by_id("sldata") {
        // 4 core sections (indices 0..4)
        for idx in 0..4.min(sldata.sections.len()) {
            let title = sldata.sections[idx].title.clone();
            entries.push(NavEntry::Item(NavItem {
                label: title,
                short_hint: None,
                target: NavTarget::ConfigSection {
                    file_id: "sldata".to_string(),
                    section_indices: vec![idx],
                    module_id: None,
                    is_displaykit: false,
                },
            }));
        }

        entries.push(NavEntry::Header("仓内模块".to_string()));
        let submodule_labels: &[(usize, &str, Option<&str>, bool, &str)] = &[
            (4, "DangerZone（须配核心）", Some("danger"), false, "须配核心"),
            (5, "Replay · 走位回放", Some("replay"), false, ""),
            (6, "DisplayKit · 屏幕显示", Some("displaykit"), true, "0键"),
            (7, "WebDav · 录音上传", Some("webdav"), false, ""),
            (8, "语音旧配置 (Echo)", Some("echo"), false, "旧"),
            (9, "命中旧配置 (HitINF)", Some("hitinf"), false, "旧"),
        ];
        for &(sec_idx, label, mod_id, is_dk, hint) in submodule_labels {
            if sec_idx < sldata.sections.len() {
                entries.push(NavEntry::Item(NavItem {
                    label: label.to_string(),
                    short_hint: (!hint.is_empty()).then(|| hint.to_string()),
                    target: NavTarget::ConfigSection {
                        file_id: "sldata".to_string(),
                        section_indices: vec![sec_idx],
                        module_id: mod_id.map(ToString::to_string),
                        is_displaykit: is_dk,
                    },
                }));
            }
        }
    }

    entries.push(NavEntry::Header("独立项目".to_string()));
    if let Some(echo) = workspace.schema.file_by_id("echo") {
        let all_indices: Vec<usize> = (0..echo.sections.len()).collect();
        entries.push(NavEntry::Item(NavItem {
            label: "EchoExpress".to_string(),
            short_hint: None,
            target: NavTarget::ConfigSection {
                file_id: "echo".to_string(),
                section_indices: all_indices,
                module_id: Some("echo".to_string()),
                is_displaykit: false,
            },
        }));
    }
    if let Some(hitinf) = workspace.schema.file_by_id("hitinf") {
        let all_indices: Vec<usize> = (0..hitinf.sections.len()).collect();
        entries.push(NavEntry::Item(NavItem {
            label: "HitINF".to_string(),
            short_hint: None,
            target: NavTarget::ConfigSection {
                file_id: "hitinf".to_string(),
                section_indices: all_indices,
                module_id: Some("hitinf".to_string()),
                is_displaykit: false,
            },
        }));
    }

    entries.push(NavEntry::Header("管理与维护".to_string()));
    entries.push(NavEntry::Item(NavItem {
        label: "端点配置".to_string(),
        short_hint: None,
        target: NavTarget::Endpoints,
    }));
    entries.push(NavEntry::Item(NavItem {
        label: format!("模块管理与拉取 ({})", workspace.schema.modules.len()),
        short_hint: None,
        target: NavTarget::Modules,
    }));
    entries.push(NavEntry::Item(NavItem {
        label: "备份与回滚".to_string(),
        short_hint: None,
        target: NavTarget::Backups,
    }));

    entries
}

#[cfg(test)]
mod tests {
    use super::*;

    fn press(code: KeyCode) -> KeyEvent {
        KeyEvent::new(code, KeyModifiers::NONE)
    }

    fn ctrl(code: KeyCode) -> KeyEvent {
        KeyEvent::new(code, KeyModifiers::CONTROL)
    }

    fn demo_app() -> App {
        let ws = StudioWorkspace::load(None, true).expect("demo workspace");
        App::new(ws)
    }

    fn select_nav_where<F>(app: &mut App, predicate: F)
    where
        F: Fn(&NavItem) -> bool,
    {
        for idx in 0..app.nav_selectable_indices.len() {
            app.select_nav(idx);
            if predicate(app.current_nav_item()) {
                return;
            }
        }
        panic!("navigation item not found");
    }

    fn select_field_key(app: &mut App, key: &str) {
        let fields = app.visible_fields();
        let pos = fields
            .iter()
            .position(|f| f.key == key)
            .expect("field key should exist in visible fields");
        app.field_selected = pos;
    }

    #[test]
    fn nav_structure_contains_core_submodules_independent_and_tools() {
        let app = demo_app();
        // 4 core + 6 submodule/legacy + 2 independent + 3 management = 15 selectable items
        assert_eq!(app.nav_selectable_indices.len(), 15);
        assert!(app
            .nav_entries
            .iter()
            .any(|e| matches!(e, NavEntry::Item(i) if i.label.contains("DangerZone") && i.label.contains("须配核心"))));
        assert!(app
            .nav_entries
            .iter()
            .any(|e| matches!(e, NavEntry::Item(i) if i.label == "端点配置")));
        assert!(app
            .nav_entries
            .iter()
            .any(|e| matches!(e, NavEntry::Item(i) if i.label == "模块管理与拉取 (9)")));
        assert!(app
            .nav_entries
            .iter()
            .any(|e| matches!(e, NavEntry::Item(i) if i.label == "备份与回滚")));
    }

    #[test]
    fn bool_flip_enum_cycle_and_reset_key() {
        let mut app = demo_app();
        app.focus = FocusPane::Content;

        // First item in section 0 is `debug` (bool, default false).
        select_field_key(&mut app, "debug");
        app.handle_key(press(KeyCode::Enter));
        assert_eq!(
            app.workspace.get_value("sldata", "debug"),
            Some(&FieldValue::Bool(true))
        );
        assert_eq!(app.workspace.modified_count(), 1);

        // Space also toggles bool.
        app.handle_key(press(KeyCode::Char(' ')));
        assert_eq!(
            app.workspace.get_value("sldata", "debug"),
            Some(&FieldValue::Bool(false))
        );
        assert_eq!(app.workspace.modified_count(), 0);

        // `language` is enum (zh-CN, en).
        select_field_key(&mut app, "language");
        app.handle_key(press(KeyCode::Enter));
        assert_eq!(
            app.workspace.get_value("sldata", "language"),
            Some(&FieldValue::String("en".into()))
        );
        app.handle_key(press(KeyCode::Char('r')));
        assert_eq!(
            app.workspace.get_value("sldata", "language"),
            Some(&FieldValue::String("zh-CN".into()))
        );
    }

    #[test]
    fn modal_edit_int_commits_closes_and_does_not_reopen() {
        let mut app = demo_app();
        select_nav_where(&mut app, |item| item.label.contains("网络端口"));
        select_field_key(&mut app, "http_port");

        // Open edit modal.
        app.handle_key(press(KeyCode::Enter));
        assert!(app.edit_modal.is_some());

        // Clear existing value "8081" and enter out-of-range value "70000".
        for _ in 0..4 {
            app.handle_key(press(KeyCode::Backspace));
        }
        for ch in "70000".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        app.handle_key(press(KeyCode::Enter));
        // Should stay open with error message.
        assert!(app.edit_modal.is_some());
        assert!(app.edit_modal.as_ref().unwrap().error.is_some());

        // Fix value to "9081" and confirm.
        for _ in 0..5 {
            app.handle_key(press(KeyCode::Backspace));
        }
        for ch in "9081".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        app.handle_key(press(KeyCode::Enter));
        // Must close immediately and not re-open!
        assert!(app.edit_modal.is_none());
        assert_eq!(
            app.workspace.get_value("sldata", "http_port"),
            Some(&FieldValue::Int(9081))
        );
        assert!(!app.should_quit);
    }

    #[test]
    fn modal_blocks_global_shortcuts_and_supports_esc_and_list() {
        let mut app = demo_app();
        select_nav_where(&mut app, |item| item.label.contains("密码验证"));
        select_field_key(&mut app, "trusted_proxies");

        // Open list modal.
        app.handle_key(press(KeyCode::Enter));
        assert!(app.edit_modal.is_some());

        // Global keys typed inside modal must NOT quit, toggle diff, save, or start filter.
        for ch in ['q', 'd', 's', '/'] {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        assert!(!app.should_quit);
        assert_eq!(app.preview_mode, PreviewMode::Diff);
        assert!(!app.filter_active);

        // Esc cancels without committing.
        app.handle_key(press(KeyCode::Esc));
        assert!(app.edit_modal.is_none());
        assert_eq!(
            app.workspace.get_value("sldata", "trusted_proxies"),
            Some(&FieldValue::List(vec![]))
        );

        // Re-open and enter comma-separated list.
        app.handle_key(press(KeyCode::Enter));
        for ch in "127.0.0.1, 10.0.0.0/8 , ".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        app.handle_key(press(KeyCode::Enter));
        assert!(app.edit_modal.is_none());
        assert_eq!(
            app.workspace.get_value("sldata", "trusted_proxies"),
            Some(&FieldValue::List(vec![
                "127.0.0.1".into(),
                "10.0.0.0/8".into()
            ]))
        );
    }

    #[test]
    fn modal_handles_cjk_cursor_safely() {
        let mut app = demo_app();
        select_field_key(&mut app, "log_directory");
        app.handle_key(press(KeyCode::Enter));
        for ch in "日志目录".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        app.handle_key(press(KeyCode::Left));
        app.handle_key(press(KeyCode::Backspace));
        app.handle_key(press(KeyCode::Enter));
        assert!(app.edit_modal.is_none());
        assert_eq!(
            app.workspace.get_value("sldata", "log_directory"),
            Some(&FieldValue::String("日志录".into()))
        );
    }

    #[test]
    fn filter_mode_matches_chinese_key_and_desc() {
        let mut app = demo_app();
        app.handle_key(press(KeyCode::Char('/')));
        assert!(app.filter_active);

        for ch in "language".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        assert_eq!(app.visible_fields().len(), 1);
        assert_eq!(app.visible_fields()[0].key, "language");

        // Enter confirms filter and exits input mode.
        app.handle_key(press(KeyCode::Enter));
        assert!(!app.filter_active);
        assert_eq!(app.visible_fields().len(), 1);

        // Esc in normal mode clears active filter.
        app.handle_key(press(KeyCode::Esc));
        assert!(app.filter_query.is_empty());
        assert_eq!(app.visible_fields().len(), 13);

        // Filter by Chinese description word.
        app.handle_key(press(KeyCode::Char('/')));
        for ch in "调试".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        assert!(app.visible_fields().iter().any(|f| f.key == "debug"));
        app.handle_key(press(KeyCode::Esc));
        assert!(!app.filter_active);
        assert!(app.filter_query.is_empty());
    }

    #[test]
    fn diff_toggle_resets_scroll_and_v_is_noop() {
        let mut app = demo_app();
        let initial_version = app.workspace.env.game_version.clone();
        app.preview_scroll = 12;
        app.handle_key(press(KeyCode::Char('d')));
        assert_eq!(app.preview_mode, PreviewMode::FullYaml);
        assert_eq!(app.preview_scroll, 0);

        app.handle_key(press(KeyCode::Char('D')));
        assert_eq!(app.preview_mode, PreviewMode::Diff);

        // Pressing v / V must never alter game_version.
        app.handle_key(press(KeyCode::Char('v')));
        app.handle_key(press(KeyCode::Char('V')));
        assert_eq!(app.workspace.env.game_version, initial_version);
    }

    #[test]
    fn module_toggle_fetch_save_and_backup_restore() {
        let mut app = demo_app();

        // Save after modifying a field creates a demo backup snapshot.
        select_field_key(&mut app, "debug");
        app.handle_key(press(KeyCode::Enter));
        app.handle_key(ctrl(KeyCode::Char('s')));
        assert_eq!(app.workspace.modified_count(), 0);
        assert_eq!(app.backups().len(), 1);

        // Go to Backups view and restore snapshot.
        select_nav_where(&mut app, |i| matches!(i.target, NavTarget::Backups));
        app.focus = FocusPane::Content;
        app.handle_key(press(KeyCode::Enter));
        assert_eq!(
            app.workspace.get_value("sldata", "debug"),
            Some(&FieldValue::Bool(false))
        );

        // Go to Modules view, toggle install state with Space and fetch with Enter.
        select_nav_where(&mut app, |i| matches!(i.target, NavTarget::Modules));
        app.module_selected = 0; // danger
        app.handle_key(press(KeyCode::Char(' ')));
        assert!(!app.is_module_installed("danger"));
        app.handle_key(press(KeyCode::Enter));
        assert!(app.is_module_installed("danger"));
        assert!(app.workspace.module_states["danger"].last_sha256.is_some());
    }

    #[test]
    fn endpoints_view_filter_acl_toggle_duty_cycle_and_reset() {
        use studio_core::EndpointGrant;

        let mut app = demo_app();
        select_nav_where(&mut app, |i| matches!(i.target, NavTarget::Endpoints));
        app.focus = FocusPane::Content;

        assert_eq!(app.active_preview_file_id(), APIKEY_FILE_ID);
        assert_eq!(app.visible_endpoints().len(), 49);

        // Live filter via '/' matches endpoint path.
        app.handle_key(press(KeyCode::Char('/')));
        for ch in "console".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        app.handle_key(press(KeyCode::Enter));
        let filtered = app.visible_endpoints();
        assert_eq!(filtered.len(), 1);
        assert_eq!(filtered[0].path, "/control/console/");

        // Clear filter with Esc.
        app.handle_key(press(KeyCode::Esc));
        assert!(app.filter_query.is_empty());
        assert_eq!(app.visible_endpoints().len(), 49);

        // Select `/control/player/data` (ACL endpoint, default catalog=true, duty=read-only).
        let player_idx = app
            .visible_endpoints()
            .iter()
            .position(|e| e.path == "/control/player/data")
            .expect("player data endpoint");
        app.endpoint_selected = player_idx;

        // Enter toggles endpoint_catalog switch off.
        app.handle_key(press(KeyCode::Enter));
        assert_eq!(
            app.workspace
                .apikey_current
                .endpoint_catalog
                .get("/control/player/data"),
            Some(&false)
        );
        assert_eq!(app.nav_modified_count(app.current_nav_item()), 1);
        assert!(!app.workspace.diff_lines(APIKEY_FILE_ID).is_empty());

        // Space cycles duty grant: 只读 -> 允许 -> 禁止 -> 只读.
        app.handle_key(press(KeyCode::Char(' ')));
        assert_eq!(
            app.workspace
                .apikey_current
                .duty_endpoints
                .get("/control/player/data"),
            Some(&EndpointGrant::Allow(true))
        );
        app.handle_key(press(KeyCode::Char(' ')));
        assert_eq!(
            app.workspace
                .apikey_current
                .duty_endpoints
                .get("/control/player/data"),
            Some(&EndpointGrant::Allow(false))
        );
        app.handle_key(press(KeyCode::Char(' ')));
        assert_eq!(
            app.workspace
                .apikey_current
                .duty_endpoints
                .get("/control/player/data"),
            Some(&EndpointGrant::ReadWrite {
                read: true,
                write: false
            })
        );

        // R restores current endpoint back to baseline.
        app.handle_key(press(KeyCode::Char('r')));
        assert_eq!(
            app.workspace
                .apikey_current
                .endpoint_catalog
                .get("/control/player/data"),
            Some(&true)
        );
        assert_eq!(app.workspace.apikey_modified_count(), 0);

        // Test config_toggle endpoint (`danger_files`).
        let danger_idx = app
            .visible_endpoints()
            .iter()
            .position(|e| e.id == "danger_files")
            .expect("danger_files endpoint");
        app.endpoint_selected = danger_idx;
        let orig = app
            .workspace
            .get_value("sldata", "danger_files_enabled")
            .and_then(FieldValue::as_bool)
            .unwrap_or(false);
        app.handle_key(press(KeyCode::Enter));
        assert_eq!(
            app.workspace
                .get_value("sldata", "danger_files_enabled")
                .and_then(FieldValue::as_bool),
            Some(!orig)
        );
        app.handle_key(press(KeyCode::Char('R')));
        assert_eq!(
            app.workspace
                .get_value("sldata", "danger_files_enabled")
                .and_then(FieldValue::as_bool),
            Some(orig)
        );
    }

    #[test]
    fn modal_edit_float_validates_bounds_and_commits() {
        let mut app = demo_app();
        select_nav_where(&mut app, |item| item.label == "HitINF");
        select_field_key(&mut app, "display_kit_hud_duration_seconds");

        app.handle_key(press(KeyCode::Enter));
        assert!(app.edit_modal.is_some());

        // Clear "5.0" and enter out-of-range "99.5" -> stays open with error.
        for _ in 0..3 {
            app.handle_key(press(KeyCode::Backspace));
        }
        for ch in "99.5".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        app.handle_key(press(KeyCode::Enter));
        assert!(app.edit_modal.is_some());
        assert!(app.edit_modal.as_ref().unwrap().error.is_some());

        // Enter valid "8.25" -> commits and closes.
        for _ in 0..4 {
            app.handle_key(press(KeyCode::Backspace));
        }
        for ch in "8.25".chars() {
            app.handle_key(press(KeyCode::Char(ch)));
        }
        app.handle_key(press(KeyCode::Enter));
        assert!(app.edit_modal.is_none());
        assert_eq!(
            app.workspace
                .get_value("hitinf", "display_kit_hud_duration_seconds"),
            Some(&FieldValue::Float(8.25))
        );
    }
}
