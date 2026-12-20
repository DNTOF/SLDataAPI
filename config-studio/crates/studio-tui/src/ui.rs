//! Deep-charcoal three-pane terminal renderer built with ratatui.
//!
//! Authored by DNTOF.

use ratatui::layout::{Alignment, Constraint, Direction, Layout, Rect};
use ratatui::style::{Color, Modifier, Style};
use ratatui::text::{Line, Span};
use ratatui::widgets::{
    Block, BorderType, Borders, Cell, Clear, Paragraph, Row, Table, TableState, Wrap,
};
use ratatui::Frame;
use studio_core::{
    DiffKind, FieldSchema, FieldType, FieldValue, ResolvedEndpointView, APIKEY_FILE_ID,
    APIKEY_REL_PATH,
};

use crate::app::{App, FocusPane, NavEntry, NavTarget, PreviewMode};

// Deep-charcoal palette.
const BG_CANVAS: Color = Color::Rgb(0x15, 0x17, 0x18);
const BG_SURFACE: Color = Color::Rgb(0x1C, 0x1F, 0x21);
const BG_SELECTED: Color = Color::Rgb(0x26, 0x2F, 0x36);
const BORDER_ACTIVE: Color = Color::Rgb(0x4E, 0xA0, 0xB5);
const BORDER_INACTIVE: Color = Color::Rgb(0x3A, 0x40, 0x46);
const FG_PRIMARY: Color = Color::Rgb(0xE4, 0xE6, 0xE8);
const FG_MUTED: Color = Color::Rgb(0x9B, 0xA1, 0xA6);
const COLOR_SUCCESS: Color = Color::Rgb(0x4C, 0xA6, 0x70);
const COLOR_DANGER: Color = Color::Rgb(0xD9, 0x68, 0x59);
const COLOR_AMBER: Color = Color::Rgb(0xD9, 0xA0, 0x4E);

/// Renders the full TUI frame and updates `app.layout_rects` for mouse hit-testing.
pub fn render(frame: &mut Frame, app: &mut App) {
    let area = frame.area();
    frame.render_widget(
        Block::default().style(Style::default().bg(BG_CANVAS).fg(FG_PRIMARY)),
        area,
    );

    let root = Layout::default()
        .direction(Direction::Vertical)
        .constraints([
            Constraint::Length(2),
            Constraint::Min(8),
            Constraint::Length(1),
        ])
        .split(area);

    render_top_bar(frame, root[0], app);

    let columns = Layout::default()
        .direction(Direction::Horizontal)
        .constraints([
            Constraint::Percentage(24),
            Constraint::Percentage(44),
            Constraint::Percentage(32),
        ])
        .split(root[1]);

    app.layout_rects.nav = columns[0];
    render_nav_pane(frame, columns[0], app);
    render_content_pane(frame, columns[1], app);
    render_right_pane(frame, columns[2], app);
    render_bottom_bar(frame, root[2], app);

    if app.edit_modal.is_some() {
        render_edit_modal(frame, area, app);
    }
}

fn pane_block<'a>(title: impl Into<Line<'a>>, active: bool) -> Block<'a> {
    let border_color = if active {
        BORDER_ACTIVE
    } else {
        BORDER_INACTIVE
    };
    Block::default()
        .title(title)
        .borders(Borders::ALL)
        .border_type(BorderType::Plain)
        .border_style(Style::default().fg(border_color))
        .style(Style::default().bg(BG_SURFACE).fg(FG_PRIMARY))
}

fn render_top_bar(frame: &mut Frame, area: Rect, app: &App) {
    let rows = Layout::default()
        .direction(Direction::Vertical)
        .constraints([Constraint::Length(1), Constraint::Length(1)])
        .split(area);

    let cols = Layout::default()
        .direction(Direction::Horizontal)
        .constraints([Constraint::Percentage(48), Constraint::Percentage(52)])
        .split(rows[0]);

    let mode_span = if app.workspace.env.demo_mode {
        Span::styled(
            app.t(" [演示·不写盘] "),
            Style::default()
                .fg(COLOR_AMBER)
                .add_modifier(Modifier::BOLD),
        )
    } else {
        Span::styled(
            app.t(" [本地目录] "),
            Style::default()
                .fg(COLOR_SUCCESS)
                .add_modifier(Modifier::BOLD),
        )
    };

    let dir_text = app
        .workspace
        .env
        .configs_dir
        .as_ref()
        .or(app.workspace.env.labapi_root.as_ref())
        .map(|p| p.display().to_string())
        .unwrap_or_else(|| app.t("内存虚拟工作区").to_string());

    let left_line = Line::from(vec![
        Span::styled(
            " SLDataAPI Config Studio ",
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        mode_span,
        Span::styled(truncate_chars(&dir_text, 44), Style::default().fg(FG_MUTED)),
    ]);

    let modified = app.workspace.modified_count();
    let mod_style = if modified > 0 {
        Style::default()
            .fg(COLOR_AMBER)
            .add_modifier(Modifier::BOLD)
    } else {
        Style::default().fg(FG_MUTED)
    };

    // Read-only auto-detected game version (no manual toggle exists).
    let right_line = Line::from(vec![
        Span::styled(
            app.t(&format!("{}  |  ", app.workspace.env.scope_label())),
            Style::default().fg(FG_MUTED),
        ),
        Span::styled(app.t("自动探测："), Style::default().fg(FG_MUTED)),
        Span::styled(
            app.workspace.env.game_version.as_str(),
            Style::default()
                .fg(BORDER_ACTIVE)
                .add_modifier(Modifier::BOLD),
        ),
        Span::styled("  |  ", Style::default().fg(BORDER_INACTIVE)),
        Span::styled(app.t(&format!("未保存修改：{modified} ")), mod_style),
    ]);

    frame.render_widget(
        Paragraph::new(left_line).style(Style::default().bg(BG_SURFACE)),
        cols[0],
    );
    frame.render_widget(
        Paragraph::new(right_line)
            .alignment(Alignment::Right)
            .style(Style::default().bg(BG_SURFACE)),
        cols[1],
    );

    let sep = "─".repeat(area.width as usize);
    frame.render_widget(
        Paragraph::new(sep).style(Style::default().bg(BG_CANVAS).fg(BORDER_INACTIVE)),
        rows[1],
    );
}

fn render_nav_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let active = app.focus == FocusPane::Nav;
    let block = pane_block(
        Line::from(vec![Span::styled(
            app.t(" 1 导航 "),
            Style::default()
                .fg(if active { BORDER_ACTIVE } else { FG_PRIMARY })
                .add_modifier(Modifier::BOLD),
        )]),
        active,
    );
    let inner = block.inner(area);
    frame.render_widget(block, area);

    let height = inner.height as usize;
    if height == 0 {
        return;
    }

    let selected_entry = app.current_nav_entry_index();
    if selected_entry < app.nav_scroll {
        app.nav_scroll = selected_entry;
    } else if selected_entry >= app.nav_scroll.saturating_add(height) {
        app.nav_scroll = selected_entry.saturating_add(1).saturating_sub(height);
    }

    let end = app
        .nav_scroll
        .saturating_add(height)
        .min(app.nav_entries.len());
    let mut lines = Vec::with_capacity(height);

    for entry_idx in app.nav_scroll..end {
        match &app.nav_entries[entry_idx] {
            NavEntry::Header(title) => {
                lines.push(Line::from(vec![Span::styled(
                    format!("▸ {}", app.t(title)),
                    Style::default()
                        .fg(FG_MUTED)
                        .add_modifier(Modifier::BOLD),
                )]));
            }
            NavEntry::Item(item) => {
                let is_selected = entry_idx == selected_entry;
                let bg = if is_selected { BG_SELECTED } else { BG_SURFACE };
                let pointer = if is_selected { "❯" } else { " " };

                let mod_count = app.nav_modified_count(item);
                let marker_span = match &item.target {
                    NavTarget::ConfigSection {
                        module_id: Some(mod_id),
                        ..
                    } => {
                        if app.is_module_installed(mod_id) {
                            Span::styled("● ", Style::default().fg(COLOR_SUCCESS).bg(bg))
                        } else {
                            Span::styled("○ ", Style::default().fg(FG_MUTED).bg(bg))
                        }
                    }
                    NavTarget::ConfigSection {
                        module_id: None, ..
                    } => Span::styled("▪ ", Style::default().fg(BORDER_ACTIVE).bg(bg)),
                    NavTarget::Endpoints => Span::styled("⇄ ", Style::default().fg(BORDER_ACTIVE).bg(bg)),
                    NavTarget::Modules => Span::styled("⚙ ", Style::default().fg(BORDER_ACTIVE).bg(bg)),
                    NavTarget::Backups => Span::styled("↺ ", Style::default().fg(COLOR_AMBER).bg(bg)),
                };

                let label_style = if is_selected {
                    Style::default()
                        .fg(FG_PRIMARY)
                        .bg(bg)
                        .add_modifier(Modifier::BOLD)
                } else if matches!(
                    &item.target,
                    NavTarget::ConfigSection {
                        module_id: Some(m), ..
                    } if !app.is_module_installed(m)
                ) {
                    Style::default().fg(FG_MUTED).bg(bg)
                } else {
                    Style::default().fg(FG_PRIMARY).bg(bg)
                };

                let mut spans = vec![
                    Span::styled(
                        format!("{pointer} "),
                        Style::default().fg(BORDER_ACTIVE).bg(bg),
                    ),
                    marker_span,
                    Span::styled(studio_core::i18n::nav_label(app.lang, &item.label), label_style),
                ];

                if mod_count > 0 {
                    spans.push(Span::styled(
                        format!(" *{mod_count}"),
                        Style::default()
                            .fg(COLOR_AMBER)
                            .bg(bg)
                            .add_modifier(Modifier::BOLD),
                    ));
                } else if matches!(item.target, NavTarget::Backups) {
                    let bcount = app.backups().len();
                    if bcount > 0 {
                        spans.push(Span::styled(
                            format!(" ({bcount})"),
                            Style::default().fg(FG_MUTED).bg(bg),
                        ));
                    }
                }

                lines.push(Line::from(spans).style(Style::default().bg(bg)));
            }
        }
    }

    frame.render_widget(Paragraph::new(lines), inner);
}

fn render_content_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    match app.current_nav_item().target.clone() {
        NavTarget::ConfigSection {
            is_displaykit: true,
            ..
        } => render_displaykit_pane(frame, area, app),
        NavTarget::ConfigSection { .. } => render_config_section_pane(frame, area, app),
        NavTarget::Endpoints => render_endpoints_pane(frame, area, app),
        NavTarget::Modules => render_modules_pane(frame, area, app),
        NavTarget::Backups => render_backups_pane(frame, area, app),
    }
}

fn render_config_section_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let active = app.focus == FocusPane::Content;
    let nav_label = studio_core::i18n::nav_label(app.lang, &app.current_nav_item().label);
    let show_filter = app.filter_active || !app.filter_query.is_empty();

    let (list_area, filter_area, detail_area) = if show_filter {
        let chunks = Layout::default()
            .direction(Direction::Vertical)
            .constraints([
                Constraint::Length(3),
                Constraint::Min(6),
                Constraint::Length(10),
            ])
            .split(area);
        (chunks[1], Some(chunks[0]), chunks[2])
    } else {
        let chunks = Layout::default()
            .direction(Direction::Vertical)
            .constraints([Constraint::Min(6), Constraint::Length(10)])
            .split(area);
        (chunks[0], None, chunks[1])
    };

    if let Some(f_area) = filter_area {
        let f_active = app.filter_active;
        let f_title = if f_active {
            app.t(" 过滤配置项（输入中 · Enter 确认 / Esc 清空） ")
        } else {
            app.t(" 当前过滤（/ 编辑 / Esc 清空） ")
        };
        let f_block = pane_block(
            Span::styled(
                f_title,
                Style::default()
                    .fg(if f_active { COLOR_AMBER } else { BORDER_ACTIVE })
                    .add_modifier(Modifier::BOLD),
            ),
            f_active,
        );
        let cursor = if f_active { "▌" } else { "" };
        let text = Line::from(vec![
            Span::styled("/ ", Style::default().fg(BORDER_ACTIVE)),
            Span::styled(
                format!("{}{}", app.filter_query, cursor),
                Style::default().fg(FG_PRIMARY),
            ),
        ]);
        frame.render_widget(Paragraph::new(text).block(f_block), f_area);
    }

    app.layout_rects.content_list = list_area;

    let fields = app.visible_fields();
    let list_block = pane_block(
        Line::from(vec![Span::styled(
            app.t(&format!(" 2 {nav_label}（{} 项） ", fields.len())),
            Style::default()
                .fg(if active { BORDER_ACTIVE } else { FG_PRIMARY })
                .add_modifier(Modifier::BOLD),
        )]),
        active,
    );
    let inner = list_block.inner(list_area);
    frame.render_widget(list_block, list_area);

    let height = inner.height as usize;
    if fields.is_empty() {
        let msg = if !app.filter_query.is_empty() {
            app.t("没有匹配当前过滤条件的配置项（按 Esc 清空过滤）。")
        } else {
            app.t("当前分组暂无 YAML 配置项。")
        };
        frame.render_widget(
            Paragraph::new(msg)
                .style(Style::default().fg(FG_MUTED))
                .wrap(Wrap { trim: false }),
            inner,
        );
    } else if height > 0 {
        if app.field_selected >= fields.len() {
            app.field_selected = fields.len() - 1;
        }
        if app.field_selected < app.field_scroll {
            app.field_scroll = app.field_selected;
        } else if app.field_selected >= app.field_scroll.saturating_add(height) {
            app.field_scroll = app.field_selected.saturating_add(1).saturating_sub(height);
        }

        let end = app.field_scroll.saturating_add(height).min(fields.len());
        let mut lines = Vec::with_capacity(height);
        let value_col_budget = (inner.width as usize).clamp(12, 22);

        for (idx, field_ref) in fields.iter().enumerate().take(end).skip(app.field_scroll) {
            let Some(schema) = app
                .workspace
                .schema
                .find_field(&field_ref.file_id, &field_ref.key)
            else {
                continue;
            };
            let is_selected = idx == app.field_selected;
            let is_mod = app
                .workspace
                .is_key_modified(&field_ref.file_id, &field_ref.key);
            let bg = if is_selected { BG_SELECTED } else { BG_SURFACE };

            let mod_span = if is_mod {
                Span::styled(
                    "● ",
                    Style::default()
                        .fg(COLOR_AMBER)
                        .bg(bg)
                        .add_modifier(Modifier::BOLD),
                )
            } else {
                Span::styled("  ", Style::default().bg(bg))
            };

            let current_val = app.field_value(&field_ref.file_id, schema);
            let val_text = format_field_value_compact(schema, current_val, app.lang);
            let val_style = match current_val {
                FieldValue::Bool(true) => Style::default().fg(COLOR_SUCCESS).bg(bg),
                FieldValue::Bool(false) => Style::default().fg(FG_MUTED).bg(bg),
                _ if is_mod => Style::default().fg(COLOR_AMBER).bg(bg),
                _ => Style::default().fg(BORDER_ACTIVE).bg(bg),
            };

            let label_style = if is_selected {
                Style::default()
                    .fg(FG_PRIMARY)
                    .bg(bg)
                    .add_modifier(Modifier::BOLD)
            } else {
                Style::default().fg(FG_PRIMARY).bg(bg)
            };

            let spans = vec![
                mod_span,
                Span::styled(truncate_chars(&i18n_field_label(app, &field_ref.file_id, schema), 24), label_style),
                Span::styled("  ", Style::default().bg(bg)),
                Span::styled(schema.key.clone(), Style::default().fg(FG_MUTED).bg(bg)),
                Span::styled(" = ", Style::default().fg(BORDER_INACTIVE).bg(bg)),
                Span::styled(truncate_chars(&val_text, value_col_budget), val_style),
            ];
            lines.push(Line::from(spans).style(Style::default().bg(bg)));
        }

        frame.render_widget(Paragraph::new(lines), inner);
    }

    render_field_detail_box(frame, detail_area, app);
}

fn render_field_detail_box(frame: &mut Frame, area: Rect, app: &App) {
    let block = pane_block(
        Span::styled(
            app.t(" 配置项详情 "),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        false,
    );

    let Some((field_ref, field)) = app.selected_field() else {
        frame.render_widget(
            Paragraph::new(app.t("未选中配置项。"))
                .style(Style::default().fg(FG_MUTED))
                .block(block),
            area,
        );
        return;
    };

    let current_val = app.field_value(&field_ref.file_id, field);
    let mut lines = Vec::new();

    // Header + badges
    let mut header_spans = vec![
        Span::styled(
            i18n_field_label(app, &field_ref.file_id, field),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        Span::styled(
            format!("  ({}.{})", field_ref.file_id, field.key),
            Style::default().fg(FG_MUTED),
        ),
    ];
    if field.restart {
        header_spans.push(Span::styled(
            app.t(" [需重启]"),
            Style::default()
                .fg(COLOR_AMBER)
                .add_modifier(Modifier::BOLD),
        ));
    }
    if field.danger {
        header_spans.push(Span::styled(
            app.t(" [危险]"),
            Style::default()
                .fg(COLOR_DANGER)
                .add_modifier(Modifier::BOLD),
        ));
    }
    if field.only15 {
        header_spans.push(Span::styled(
            app.t(" [仅15.0]"),
            Style::default()
                .fg(BORDER_ACTIVE)
                .add_modifier(Modifier::BOLD),
        ));
    }
    if field.deprecated {
        header_spans.push(Span::styled(
            app.t(" [旧配置项]"),
            Style::default()
                .fg(FG_MUTED)
                .add_modifier(Modifier::BOLD),
        ));
    }
    lines.push(Line::from(header_spans));

    // Full Chinese description
    lines.push(Line::from(vec![Span::styled(
        studio_core::i18n::field_desc(app.lang, &field_ref.file_id, &field.key, &field.desc).into_owned(),
        Style::default().fg(FG_PRIMARY),
    )]));

    // Type, default, range, options
    let default_str = format_field_value_full(field, &field.value, app.lang);
    let curr_str = format_field_value_full(field, current_val, app.lang);
    let mut meta_parts = vec![
        app.t(&format!("类型: {}", field.field_type.as_str())),
        app.t(&format!("默认: {default_str}")),
        app.t(&format!("当前: {curr_str}")),
    ];
    if let (Some(min), Some(max)) = (field.min, field.max) {
        meta_parts.push(app.t(&format!("范围: {min}..={max}")));
    } else if let Some(min) = field.min {
        meta_parts.push(app.t(&format!("最小: {min}")));
    } else if let Some(max) = field.max {
        meta_parts.push(app.t(&format!("最大: {max}")));
    } else if let (Some(min), Some(max)) = (field.min_float, field.max_float) {
        meta_parts.push(app.t(&format!("范围: {min}..={max}")));
    } else if let Some(min) = field.min_float {
        meta_parts.push(app.t(&format!("最小: {min}")));
    } else if let Some(max) = field.max_float {
        meta_parts.push(app.t(&format!("最大: {max}")));
    }
    if !field.options.is_empty() {
        meta_parts.push(app.t(&format!("可选: {}", field.options.join(" / "))));
    }
    if field.bytes {
        if let Some(n) = current_val.as_int() {
            meta_parts.push(app.t(&format!("约 {}", format_bytes_u64(n.max(0) as u64))));
        }
    }
    lines.push(Line::from(vec![Span::styled(
        meta_parts.join("  |  "),
        Style::default().fg(FG_MUTED),
    )]));

    if let Some(note) = field.note.as_deref() {
        lines.push(Line::from(vec![Span::styled(
            app.t(&format!("提示：{}", studio_core::i18n::meta_text(app.lang, note))),
            Style::default().fg(COLOR_AMBER),
        )]));
    }

    if let Some(mod_id) = app
        .workspace
        .schema
        .field_module(&field_ref.file_id, &field.key)
    {
        if let Some(module) = app.workspace.schema.module_by_id(mod_id) {
            if let Some(binding) = module.binding.as_deref() {
                lines.push(Line::from(vec![Span::styled(
                    app.t(&format!("绑定提示：{}", studio_core::i18n::meta_text(app.lang, binding))),
                    Style::default().fg(COLOR_DANGER),
                )]));
            }
        }
    }

    frame.render_widget(
        Paragraph::new(lines)
            .block(block)
            .wrap(Wrap { trim: false }),
        area,
    );
}

fn render_displaykit_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let active = app.focus == FocusPane::Content;
    let chunks = Layout::default()
        .direction(Direction::Vertical)
        .constraints([
            Constraint::Length(3),
            Constraint::Min(8),
            Constraint::Length(7),
        ])
        .split(area);

    let installed = app.is_module_installed("displaykit");
    let banner = Paragraph::new(Line::from(vec![
        Span::styled(app.t("DisplayKit 无 YAML 配置键（0 项）"), Style::default().fg(FG_PRIMARY).add_modifier(Modifier::BOLD)),
        Span::styled("  |  ", Style::default().fg(BORDER_INACTIVE)),
        Span::styled(
            if installed { app.t("状态：已安装/模拟加载") } else { app.t("状态：未安装") },
            Style::default().fg(if installed { COLOR_SUCCESS } else { FG_MUTED }),
        ),
    ]))
    .block(pane_block(
        Span::styled(app.t(" 2 DisplayKit · 屏幕显示扩展 "), Style::default().fg(BORDER_ACTIVE).add_modifier(Modifier::BOLD)),
        false,
    ));
    frame.render_widget(banner, chunks[0]);

    app.layout_rects.content_list = chunks[1];

    let constants = &app.workspace.schema.displaykit_constants;
    let rows: Vec<Row> = constants
        .iter()
        .enumerate()
        .map(|(idx, c)| {
            let selected = idx == app.displaykit_selected;
            let bg = if selected { BG_SELECTED } else { BG_SURFACE };
            Row::new(vec![
                Cell::from(c.name().to_string()).style(Style::default().fg(BORDER_ACTIVE).bg(bg)),
                Cell::from(c.value().to_string()).style(Style::default().fg(COLOR_SUCCESS).bg(bg)),
                Cell::from(studio_core::i18n::meta_text(app.lang, c.desc()).into_owned()).style(Style::default().fg(FG_PRIMARY).bg(bg)),
            ])
            .style(Style::default().bg(bg))
        })
        .collect();

    let table = Table::new(
        rows,
        [
            Constraint::Length(24),
            Constraint::Length(8),
            Constraint::Min(16),
        ],
    )
    .header(
        Row::new(vec![app.t("内置常量名"), app.t("默认值"), app.t("用途说明")])
            .style(
                Style::default()
                    .fg(FG_MUTED)
                    .add_modifier(Modifier::BOLD),
            ),
    )
    .block(pane_block(
        Span::styled(
            app.t(&format!(" 内置常量表（{} 项，只读） ", constants.len())),
            Style::default()
                .fg(if active { BORDER_ACTIVE } else { FG_PRIMARY })
                .add_modifier(Modifier::BOLD),
        ),
        active,
    ));

    let mut table_state = TableState::default();
    if !constants.is_empty() {
        table_state.select(Some(app.displaykit_selected.min(constants.len() - 1)));
    }
    frame.render_stateful_widget(table, chunks[1], &mut table_state);

    let detail_block = pane_block(
        Span::styled(
            app.t(" 常量详情 "),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        false,
    );
    let detail_text = constants
        .get(app.displaykit_selected)
        .map(|c| {
            vec![
                Line::from(vec![
                    Span::styled(
                        c.name().to_string(),
                        Style::default()
                            .fg(BORDER_ACTIVE)
                            .add_modifier(Modifier::BOLD),
                    ),
                    Span::styled(
                        format!("  =  {}", c.value()),
                        Style::default()
                            .fg(COLOR_SUCCESS)
                            .add_modifier(Modifier::BOLD),
                    ),
                ]),
                Line::from(Span::styled(studio_core::i18n::meta_text(app.lang, c.desc()).into_owned(), Style::default().fg(FG_PRIMARY))),
                Line::from(Span::styled(
                    app.t("DisplayKit 由代码内置常量控制，无需修改 config.yml。"),
                    Style::default().fg(FG_MUTED),
                )),
            ]
        })
        .unwrap_or_default();
    frame.render_widget(
        Paragraph::new(detail_text)
            .block(detail_block)
            .wrap(Wrap { trim: false }),
        chunks[2],
    );
}

fn render_endpoints_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let active = app.focus == FocusPane::Content;
    let show_filter = app.filter_active || !app.filter_query.is_empty();

    let (list_area, filter_area, detail_area) = if show_filter {
        let chunks = Layout::default()
            .direction(Direction::Vertical)
            .constraints([
                Constraint::Length(3),
                Constraint::Min(6),
                Constraint::Length(10),
            ])
            .split(area);
        (chunks[1], Some(chunks[0]), chunks[2])
    } else {
        let chunks = Layout::default()
            .direction(Direction::Vertical)
            .constraints([Constraint::Min(6), Constraint::Length(10)])
            .split(area);
        (chunks[0], None, chunks[1])
    };

    if let Some(f_area) = filter_area {
        let f_active = app.filter_active;
        let f_title = if f_active {
            app.t(" 过滤端点（输入中 · Enter 确认 / Esc 清空） ")
        } else {
            app.t(" 当前过滤（/ 编辑 / Esc 清空） ")
        };
        let f_block = pane_block(
            Span::styled(
                f_title,
                Style::default()
                    .fg(if f_active { COLOR_AMBER } else { BORDER_ACTIVE })
                    .add_modifier(Modifier::BOLD),
            ),
            f_active,
        );
        let cursor = if f_active { "▌" } else { "" };
        let text = Line::from(vec![
            Span::styled("/ ", Style::default().fg(BORDER_ACTIVE)),
            Span::styled(
                format!("{}{}", app.filter_query, cursor),
                Style::default().fg(FG_PRIMARY),
            ),
        ]);
        frame.render_widget(Paragraph::new(text).block(f_block), f_area);
    }

    app.layout_rects.content_list = list_area;

    let endpoints = app.visible_endpoints();
    let list_block = pane_block(
        Line::from(vec![Span::styled(
            app.t(&format!(" 2 端点配置（{} 项） ", endpoints.len())),
            Style::default()
                .fg(if active { BORDER_ACTIVE } else { FG_PRIMARY })
                .add_modifier(Modifier::BOLD),
        )]),
        active,
    );
    let inner = list_block.inner(list_area);
    frame.render_widget(list_block, list_area);

    let height = inner.height as usize;
    let selected_view: Option<ResolvedEndpointView> = if endpoints.is_empty() {
        frame.render_widget(
            Paragraph::new(app.t("没有匹配当前过滤条件的端点（按 Esc 清空过滤）。"))
                .style(Style::default().fg(FG_MUTED))
                .wrap(Wrap { trim: false }),
            inner,
        );
        None
    } else {
        if app.endpoint_selected >= endpoints.len() {
            app.endpoint_selected = endpoints.len() - 1;
        }
        if height > 0 {
            if app.endpoint_selected < app.endpoint_scroll {
                app.endpoint_scroll = app.endpoint_selected;
            } else if app.endpoint_selected >= app.endpoint_scroll.saturating_add(height) {
                app.endpoint_scroll = app.endpoint_selected.saturating_add(1).saturating_sub(height);
            }

            let end = app.endpoint_scroll.saturating_add(height).min(endpoints.len());
            let path_budget = (inner.width as usize).saturating_sub(26).clamp(12, 34);
            let show_label = inner.width >= 52;
            let mut lines = Vec::with_capacity(height);

            for (idx, ep) in endpoints
                .iter()
                .enumerate()
                .take(end)
                .skip(app.endpoint_scroll)
            {
                let is_selected = idx == app.endpoint_selected;
                let is_mod = app.is_endpoint_modified(ep);
                let bg = if is_selected { BG_SELECTED } else { BG_SURFACE };

                let mod_span = if is_mod {
                    Span::styled(
                        "● ",
                        Style::default()
                            .fg(COLOR_AMBER)
                            .bg(bg)
                            .add_modifier(Modifier::BOLD),
                    )
                } else {
                    Span::styled("  ", Style::default().bg(bg))
                };

                let (method_short, method_color) = match ep.method.as_str() {
                    "GET" => ("[GET]", BORDER_ACTIVE),
                    "POST" => ("[PST]", COLOR_AMBER),
                    "GET/POST" => ("[G/P]", COLOR_AMBER),
                    "WS" => ("[WS ]", COLOR_SUCCESS),
                    "INTERNAL" => ("[INT]", FG_MUTED),
                    "OUTBOUND" => ("[OUT]", FG_MUTED),
                    _ => ("[API]", FG_MUTED),
                };

                let status_span = if ep.acl_key.is_some() {
                    let cat_on = ep.catalog_enabled.unwrap_or(false);
                    let mode_text = ep.duty_grant.map(|g| g.mode_label()).unwrap_or("-");
                    let color = if cat_on { COLOR_SUCCESS } else { COLOR_DANGER };
                    Span::styled(
                        app.t(&format!("[{}|{mode_text}]", if cat_on { app.t("开") } else { app.t("关") })),
                        Style::default().fg(color).bg(bg),
                    )
                } else {
                    let color = if ep.effective_enabled {
                        COLOR_SUCCESS
                    } else if ep.danger && ep.module_installed {
                        COLOR_DANGER
                    } else {
                        FG_MUTED
                    };
                    Span::styled(
                        format!("[{}]", app.t(&ep.status_label)),
                        Style::default().fg(color).bg(bg),
                    )
                };

                let path_style = if is_selected {
                    Style::default()
                        .fg(FG_PRIMARY)
                        .bg(bg)
                        .add_modifier(Modifier::BOLD)
                } else if ep.danger {
                    Style::default().fg(COLOR_DANGER).bg(bg)
                } else {
                    Style::default().fg(FG_PRIMARY).bg(bg)
                };

                let mut spans = vec![
                    mod_span,
                    Span::styled(format!("{method_short} "), Style::default().fg(method_color).bg(bg)),
                    Span::styled(truncate_chars(&ep.path, path_budget), path_style),
                    Span::styled(" ", Style::default().bg(bg)),
                    status_span,
                ];

                if show_label {
                    spans.push(Span::styled(" ", Style::default().bg(bg)));
                    spans.push(Span::styled(
                        truncate_chars(&studio_core::i18n::route_label(app.lang, &ep.id, &ep.label), 16),
                        Style::default().fg(FG_MUTED).bg(bg),
                    ));
                }

                lines.push(Line::from(spans).style(Style::default().bg(bg)));
            }

            frame.render_widget(Paragraph::new(lines), inner);
        }
        endpoints.get(app.endpoint_selected).cloned()
    };

    render_endpoint_detail_box(frame, detail_area, selected_view.as_ref(), app.lang);
}

fn render_endpoint_detail_box(
    frame: &mut Frame,
    area: Rect,
    endpoint: Option<&ResolvedEndpointView>,
    lang: studio_core::i18n::UiLang,
) {
    let t = |text: &str| studio_core::i18n::loc(lang, text).into_owned();
    let block = pane_block(
        Span::styled(
            t(" 端点详情 "),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        false,
    );

    let Some(ep) = endpoint else {
        frame.render_widget(
            Paragraph::new(t("未选中端点。"))
                .style(Style::default().fg(FG_MUTED))
                .block(block),
            area,
        );
        return;
    };

    let mut header_spans = vec![
        Span::styled(
            studio_core::i18n::route_label(lang, &ep.id, &ep.label).into_owned(),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        Span::styled(
            format!("  [{}]  {} · {}", ep.method, studio_core::i18n::category(lang, &ep.category), ep.module_id),
            Style::default().fg(FG_MUTED),
        ),
    ];
    if ep.danger {
        header_spans.push(Span::styled(
            t(" [危险]"),
            Style::default()
                .fg(COLOR_DANGER)
                .add_modifier(Modifier::BOLD),
        ));
    }
    header_spans.push(Span::styled(
        format!("  [{}]", t(&ep.status_label)),
        Style::default()
            .fg(if ep.effective_enabled {
                COLOR_SUCCESS
            } else {
                COLOR_AMBER
            })
            .add_modifier(Modifier::BOLD),
    ));

    let auth_color = if ep.danger { COLOR_DANGER } else { COLOR_AMBER };
    let mut lines = vec![
        Line::from(header_spans),
        Line::from(vec![
            Span::styled(t("地址: "), Style::default().fg(FG_MUTED)),
            Span::styled(
                ep.resolved_url.clone(),
                Style::default()
                    .fg(BORDER_ACTIVE)
                    .add_modifier(Modifier::BOLD),
            ),
        ]),
        Line::from(vec![
            Span::styled(t("权限: "), Style::default().fg(FG_MUTED)),
            Span::styled(studio_core::i18n::auth_note(lang, &ep.auth_note).into_owned(), Style::default().fg(auth_color)),
            Span::styled("  |  ", Style::default().fg(BORDER_INACTIVE)),
            Span::styled(t(&ep.status_reason), Style::default().fg(FG_MUTED)),
        ]),
        Line::from(Span::styled(studio_core::i18n::route_desc(lang, &ep.id, &ep.desc).into_owned(), Style::default().fg(FG_PRIMARY))),
    ];

    if let Some(ref acl_key) = ep.acl_key {
        let cat_label = if ep.catalog_enabled.unwrap_or(false) {
            t("开启")
        } else {
            t("关闭")
        };
        let duty_label = ep.duty_grant.map(|g| t(g.mode_label())).unwrap_or_else(|| t("禁止"));
        lines.push(Line::from(vec![
            Span::styled(t("ACL 键: "), Style::default().fg(FG_MUTED)),
            Span::styled(acl_key.clone(), Style::default().fg(FG_PRIMARY)),
            Span::styled(
                t(&format!("  |  全局开关: {cat_label}  |  值班模板(duty): {duty_label}")),
                Style::default().fg(COLOR_AMBER),
            ),
        ]));
    } else if let Some((ref file_id, ref key)) = ep.config_toggle {
        let state_label = match ep.config_enabled {
            Some(true) => t("开启"),
            Some(false) => t("关闭"),
            None => t("未知"),
        };
        lines.push(Line::from(vec![
            Span::styled(t("关联开关: "), Style::default().fg(FG_MUTED)),
            Span::styled(
                format!("{file_id}.{key} = {state_label}"),
                Style::default().fg(COLOR_AMBER),
            ),
        ]));
    }

    lines.push(Line::from(Span::styled(
        t("操作: Enter 切换开关 | Space 切换值班模板(禁止/只读/允许) | R 还原当前端点"),
        Style::default().fg(BORDER_ACTIVE),
    )));

    frame.render_widget(
        Paragraph::new(lines)
            .block(block)
            .wrap(Wrap { trim: false }),
        area,
    );
}

fn render_modules_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let active = app.focus == FocusPane::Content;
    let detail_height = area.height.saturating_sub(8).clamp(8, 16);
    let chunks = Layout::default()
        .direction(Direction::Vertical)
        .constraints([Constraint::Min(8), Constraint::Length(detail_height)])
        .split(area);

    app.layout_rects.content_list = chunks[0];

    let modules = &app.workspace.schema.modules;
    let block = pane_block(
        Span::styled(
            app.t(&format!(" 2 模块管理 ({}) · Enter 拉取 / Space 演示 ", modules.len())),
            Style::default()
                .fg(if active { BORDER_ACTIVE } else { FG_PRIMARY })
                .add_modifier(Modifier::BOLD),
        ),
        active,
    );
    let inner = block.inner(chunks[0]);
    frame.render_widget(block, chunks[0]);

    let use_short_name = inner.width < 58;
    let mut lines = Vec::new();
    for (idx, module) in modules.iter().enumerate() {
        let is_selected = idx == app.module_selected;
        let bg = if is_selected { BG_SELECTED } else { BG_SURFACE };
        let state = app.workspace.module_states.get(&module.id);
        let installed = state.map(|s| s.installed).unwrap_or(false);
        let kind_label = if module.is_submodule() { app.t("仓内") } else { app.t("独立") };
        let display_name = if use_short_name {
            module.short.clone()
        } else {
            module.name.clone()
        };

        let mut spans = vec![
            Span::styled(
                if is_selected { "❯ " } else { "  " },
                Style::default().fg(BORDER_ACTIVE).bg(bg),
            ),
            Span::styled(
                if installed { app.t("[已装] ") } else { app.t("[未装] ") },
                Style::default()
                    .fg(if installed { COLOR_SUCCESS } else { FG_MUTED })
                    .bg(bg)
                    .add_modifier(Modifier::BOLD),
            ),
            Span::styled(
                format!("[{kind_label}] "),
                Style::default().fg(BORDER_ACTIVE).bg(bg),
            ),
            Span::styled(
                display_name,
                Style::default()
                    .fg(FG_PRIMARY)
                    .bg(bg)
                    .add_modifier(if is_selected { Modifier::BOLD } else { Modifier::empty() }),
            ),
        ];

        if module.binding.is_some() {
            spans.push(Span::styled(
                app.t(" [须配核心]"),
                Style::default()
                    .fg(COLOR_DANGER)
                    .bg(bg)
                    .add_modifier(Modifier::BOLD),
            ));
        }

        if let Some(sha) = state.and_then(|s| s.last_sha256.as_deref()) {
            let short = &sha[..sha.len().min(10)];
            spans.push(Span::styled(
                format!("  sha256:{short}…"),
                Style::default().fg(COLOR_SUCCESS).bg(bg),
            ));
        }

        lines.push(Line::from(spans).style(Style::default().bg(bg)));
    }
    frame.render_widget(Paragraph::new(lines), inner);

    // Module detail box
    let detail_block = pane_block(
        Span::styled(
            app.t(" 模块详情与校验状态 "),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        false,
    );

    let Some(module) = app.selected_module() else {
        frame.render_widget(Paragraph::new(app.t("无模块数据")).block(detail_block), chunks[1]);
        return;
    };

    let state = app.workspace.module_states.get(&module.id);
    let kind_label = if module.is_submodule() {
        app.t("仓内子模块")
    } else {
        app.t("独立插件")
    };

    let mut detail_lines = vec![Line::from(vec![
        Span::styled(
            module.name.clone(),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        Span::styled(format!("  ·  {kind_label}"), Style::default().fg(BORDER_ACTIVE)),
    ])];

    if let Some(binding) = module.binding.as_deref() {
        detail_lines.push(Line::from(vec![Span::styled(
            app.t(&format!("! 绑定警示：{}", studio_core::i18n::meta_text(app.lang, binding))),
            Style::default()
                .fg(COLOR_DANGER)
                .add_modifier(Modifier::BOLD),
        )]));
    }

    detail_lines.push(Line::from(Span::styled(
        studio_core::i18n::module_desc(app.lang, &module.id, &module.desc).into_owned(),
        Style::default().fg(FG_PRIMARY),
    )));
    detail_lines.push(Line::from(vec![
        Span::styled(app.t("仓库: "), Style::default().fg(FG_MUTED)),
        Span::styled(module.repo.clone(), Style::default().fg(FG_PRIMARY)),
        Span::styled(app.t("  |  配置: "), Style::default().fg(FG_MUTED)),
        Span::styled(studio_core::i18n::module_config_path(app.lang, &module.id, &module.config_path).into_owned(), Style::default().fg(FG_PRIMARY)),
    ]));

    if let Some(st) = state {
        let ver = st.version_hint.clone().unwrap_or_else(|| app.t("未知"));
        detail_lines.push(Line::from(vec![
            Span::styled(app.t("状态: "), Style::default().fg(FG_MUTED)),
            Span::styled(
                app.t(&format!("{}（版本提示: {ver}）", st.status_message)),
                Style::default().fg(if st.installed { COLOR_SUCCESS } else { FG_MUTED }),
            ),
        ]));
        let sha_text = st.last_sha256.clone().unwrap_or_else(|| app.t("尚未校验"));
        detail_lines.push(Line::from(vec![
            Span::styled(app.t("最近 SHA-256: "), Style::default().fg(FG_MUTED)),
            Span::styled(
                sha_text.to_string(),
                Style::default().fg(if st.last_sha256.is_some() {
                    COLOR_SUCCESS
                } else {
                    FG_MUTED
                }),
            ),
        ]));
    }

    frame.render_widget(
        Paragraph::new(detail_lines)
            .block(detail_block)
            .wrap(Wrap { trim: false }),
        chunks[1],
    );
}

fn render_backups_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let active = app.focus == FocusPane::Content;
    let chunks = Layout::default()
        .direction(Direction::Vertical)
        .constraints([Constraint::Min(8), Constraint::Length(12)])
        .split(area);

    app.layout_rects.content_list = chunks[0];

    let backups = app.backups();
    let block = pane_block(
        Span::styled(
            app.t(&format!(" 2 备份与回滚（{} 份） · Enter 恢复到工作区 ", backups.len())),
            Style::default()
                .fg(if active { BORDER_ACTIVE } else { FG_PRIMARY })
                .add_modifier(Modifier::BOLD),
        ),
        active,
    );
    let inner = block.inner(chunks[0]);
    frame.render_widget(block, chunks[0]);

    if backups.is_empty() {
        frame.render_widget(
            Paragraph::new(app.t("暂无 .bak 快照。\n修改任意配置并按 S / W 保存后，会自动在此生成备份快照。"))
                .style(Style::default().fg(FG_MUTED))
                .wrap(Wrap { trim: false }),
            inner,
        );
    } else {
        let mut lines = Vec::new();
        for (idx, snap) in backups.iter().enumerate() {
            let is_selected = idx == app.backup_selected;
            let bg = if is_selected { BG_SELECTED } else { BG_SURFACE };
            let kind = if snap.is_demo { app.t("[内存]") } else { app.t("[磁盘]") };
            lines.push(
                Line::from(vec![
                    Span::styled(
                        if is_selected { "❯ " } else { "  " },
                        Style::default().fg(BORDER_ACTIVE).bg(bg),
                    ),
                    Span::styled(
                        format!("{} ", snap.timestamp_label),
                        Style::default().fg(COLOR_AMBER).bg(bg),
                    ),
                    Span::styled(
                        format!("{kind} "),
                        Style::default()
                            .fg(if snap.is_demo { BORDER_ACTIVE } else { COLOR_SUCCESS })
                            .bg(bg),
                    ),
                    Span::styled(
                        snap.file_name.clone(),
                        Style::default()
                            .fg(FG_PRIMARY)
                            .bg(bg)
                            .add_modifier(if is_selected { Modifier::BOLD } else { Modifier::empty() }),
                    ),
                    Span::styled(
                        format!("  ({})", format_bytes_u64(snap.size_bytes)),
                        Style::default().fg(FG_MUTED).bg(bg),
                    ),
                ])
                .style(Style::default().bg(bg)),
            );
        }
        frame.render_widget(Paragraph::new(lines), inner);
    }

    let detail_block = pane_block(
        Span::styled(
            app.t(" 快照详情与 YAML 预览 "),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        false,
    );
    let detail_lines = if let Some(snap) = app.selected_backup() {
        let mut ls = vec![
            Line::from(vec![
                Span::styled(app.t("文件: "), Style::default().fg(FG_MUTED)),
                Span::styled(snap.file_name.clone(), Style::default().fg(FG_PRIMARY).add_modifier(Modifier::BOLD)),
                Span::styled(
                    app.t(&format!("  |  归属: {}  |  大小: {}", snap.file_id, format_bytes_u64(snap.size_bytes))),
                    Style::default().fg(FG_MUTED),
                ),
            ]),
            Line::from(Span::styled(
                app.t("按 Enter 将该快照恢复至当前工作区（需按 S / W 确认写盘）。"),
                Style::default().fg(COLOR_AMBER),
            )),
        ];
        if let Some(preview) = app.selected_backup_preview() {
            for line in preview.lines().take(7) {
                ls.push(Line::from(Span::styled(
                    line.to_string(),
                    Style::default().fg(FG_MUTED),
                )));
            }
        }
        ls
    } else {
        vec![Line::from(Span::styled(
            app.t("未选中备份快照。"),
            Style::default().fg(FG_MUTED),
        ))]
    };

    frame.render_widget(
        Paragraph::new(detail_lines)
            .block(detail_block)
            .wrap(Wrap { trim: false }),
        chunks[1],
    );
}

fn render_right_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let chunks = Layout::default()
        .direction(Direction::Vertical)
        .constraints([Constraint::Percentage(70), Constraint::Percentage(30)])
        .split(area);

    app.layout_rects.preview = chunks[0];
    render_preview_pane(frame, chunks[0], app);
    render_logs_pane(frame, chunks[1], app);
}

fn render_preview_pane(frame: &mut Frame, area: Rect, app: &mut App) {
    let active = app.focus == FocusPane::Preview;
    let file_id = app.active_preview_file_id();
    let file_path = if file_id == APIKEY_FILE_ID {
        APIKEY_REL_PATH
    } else {
        app.workspace
            .schema
            .file_by_id(&file_id)
            .map(|f| f.path.as_str())
            .unwrap_or(&file_id)
    };
    let mode_tag = match app.preview_mode {
        PreviewMode::Diff => "Diff".to_string(),
        PreviewMode::FullYaml => app.t("完整 YAML"),
    };

    let full_title = format!(" 3 {file_path} [{mode_tag}] ");
    let title_budget = (area.width as usize).saturating_sub(2);
    let preview_title = if full_title.chars().count() <= title_budget {
        full_title
    } else {
        let short_name = file_path.rsplit('/').next().unwrap_or(file_path);
        let short_mode = match app.preview_mode {
            PreviewMode::Diff => "Diff",
            PreviewMode::FullYaml => "YAML",
        };
        format!(" 3 {short_name} [{short_mode}] ")
    };

    let block = pane_block(
        Line::from(vec![Span::styled(
            preview_title,
            Style::default()
                .fg(if active { BORDER_ACTIVE } else { FG_PRIMARY })
                .add_modifier(Modifier::BOLD),
        )]),
        active,
    );
    let inner = block.inner(area);
    frame.render_widget(block, area);

    let all_lines: Vec<Line<'static>> = match app.preview_mode {
        PreviewMode::Diff => {
            let diff = app.workspace.diff_lines(&file_id);
            if diff.is_empty() {
                vec![
                    Line::from(Span::styled(
                        app.t("当前文件与基线一致，无未保存变更。"),
                        Style::default().fg(FG_MUTED),
                    )),
                    Line::from(Span::styled(
                        app.t("提示：按 D 切换为完整 YAML 预览。"),
                        Style::default().fg(BORDER_ACTIVE),
                    )),
                ]
            } else {
                diff.into_iter()
                    .map(|line| {
                        let prefix = line.prefix();
                        let style = match line.kind {
                            DiffKind::Added => Style::default().fg(COLOR_SUCCESS),
                            DiffKind::Removed => Style::default().fg(COLOR_DANGER),
                            DiffKind::Context => Style::default().fg(FG_MUTED),
                        };
                        Line::from(Span::styled(format!("{prefix}{}", line.text), style))
                    })
                    .collect()
            }
        }
        PreviewMode::FullYaml => {
            let yaml = app.workspace.render_yaml(&file_id);
            yaml.lines()
                .map(|line| {
                    let style = if line.trim_start().starts_with('#') {
                        Style::default().fg(FG_MUTED)
                    } else if let Some((k, v)) = line.split_once(':') {
                        return Line::from(vec![
                            Span::styled(format!("{k}:"), Style::default().fg(BORDER_ACTIVE)),
                            Span::styled(v.to_string(), Style::default().fg(FG_PRIMARY)),
                        ]);
                    } else {
                        Style::default().fg(FG_PRIMARY)
                    };
                    Line::from(Span::styled(line.to_string(), style))
                })
                .collect()
        }
    };

    let visible_height = inner.height as usize;
    let max_scroll = all_lines.len().saturating_sub(visible_height);
    if app.preview_scroll > max_scroll {
        app.preview_scroll = max_scroll;
    }

    let end = app
        .preview_scroll
        .saturating_add(visible_height)
        .min(all_lines.len());
    let slice: Vec<Line<'static>> = all_lines[app.preview_scroll..end].to_vec();
    frame.render_widget(Paragraph::new(slice), inner);
}

fn render_logs_pane(frame: &mut Frame, area: Rect, app: &App) {
    let block = pane_block(
        Span::styled(
            app.t(&format!(" 运行日志（{} 条） ", app.workspace.logs.len())),
            Style::default()
                .fg(FG_PRIMARY)
                .add_modifier(Modifier::BOLD),
        ),
        false,
    );
    let inner = block.inner(area);
    frame.render_widget(block, area);

    let height = inner.height as usize;
    if height == 0 {
        return;
    }

    let logs = &app.workspace.logs;
    let start = logs.len().saturating_sub(height);
    let lines: Vec<Line> = logs[start..]
        .iter()
        .map(|entry| {
            let color = if entry.contains("失败") || entry.contains("错误") || entry.contains("[Error]") {
                COLOR_DANGER
            } else if entry.contains("SHA-256") || entry.contains("已保存") {
                COLOR_SUCCESS
            } else if entry.contains("演示") {
                COLOR_AMBER
            } else {
                FG_MUTED
            };
            Line::from(Span::styled(app.t(entry), Style::default().fg(color)))
        })
        .collect();

    frame.render_widget(Paragraph::new(lines).wrap(Wrap { trim: false }), inner);
}

fn render_bottom_bar(frame: &mut Frame, area: Rect, app: &App) {
    // Strictly NO V / manual game version switching shortcut.
    let hint = if app.edit_modal.is_some() {
        app.t(" [弹窗编辑] Enter 确认并关闭 | Esc 取消 | ←→ 移动光标 | Backspace 删除 ")
    } else if app.filter_active {
        app.t(" [过滤输入] 输入中文名/键名/说明实时筛选 | Enter 确认 | Esc 清空并退出 ")
    } else {
        app.t(" ↑↓/jk 移动 | Tab/←→ 切窗格 | Enter/Space 编辑 | R 还原 | I 安装态 | M 拉取校验 | W 保存 | D Diff/YAML | / 过滤 | q 退出")
    };

    let line = Line::from(vec![Span::styled(
        hint,
        Style::default().fg(FG_MUTED).bg(BG_SURFACE),
    )]);
    frame.render_widget(
        Paragraph::new(line).style(Style::default().bg(BG_SURFACE)),
        area,
    );
}

fn render_edit_modal(frame: &mut Frame, area: Rect, app: &App) {
    let Some(modal) = app.edit_modal.as_ref() else {
        return;
    };

    let modal_area = centered_rect(area, 64, 11);
    frame.render_widget(Clear, modal_area);

    let block = Block::default()
        .title(Span::styled(
            app.t(&format!(" 编辑配置：{} ", modal.label)),
            Style::default()
                .fg(BORDER_ACTIVE)
                .add_modifier(Modifier::BOLD),
        ))
        .borders(Borders::ALL)
        .border_type(BorderType::Plain)
        .border_style(Style::default().fg(BORDER_ACTIVE))
        .style(Style::default().bg(BG_SURFACE).fg(FG_PRIMARY));

    let inner = block.inner(modal_area);
    frame.render_widget(block, modal_area);

    let rows = Layout::default()
        .direction(Direction::Vertical)
        .constraints([
            Constraint::Length(1),
            Constraint::Length(1),
            Constraint::Length(3),
            Constraint::Length(1),
            Constraint::Length(1),
        ])
        .split(inner);

    frame.render_widget(
        Paragraph::new(Line::from(vec![
            Span::styled(app.t("键名: "), Style::default().fg(FG_MUTED)),
            Span::styled(
                format!("{}.{}  [{}]", modal.file_id, modal.key, modal.field_type.as_str()),
                Style::default().fg(FG_PRIMARY),
            ),
        ])),
        rows[0],
    );

    frame.render_widget(
        Paragraph::new(Line::from(Span::styled(
            app.t(&modal.hint),
            Style::default().fg(FG_MUTED),
        ))),
        rows[1],
    );

    // Input box with visible caret at character index `modal.cursor`.
    let before: String = modal.input.chars().take(modal.cursor).collect();
    let after: String = modal.input.chars().skip(modal.cursor).collect();
    let input_line = Line::from(vec![
        Span::styled(before, Style::default().fg(FG_PRIMARY)),
        Span::styled("▌", Style::default().fg(COLOR_AMBER)),
        Span::styled(after, Style::default().fg(FG_PRIMARY)),
    ]);
    let input_box = Block::default()
        .borders(Borders::ALL)
        .border_style(Style::default().fg(if modal.error.is_some() {
            COLOR_DANGER
        } else {
            BORDER_ACTIVE
        }))
        .style(Style::default().bg(BG_CANVAS));
    frame.render_widget(Paragraph::new(input_line).block(input_box), rows[2]);

    if let Some(err) = modal.error.as_deref() {
        frame.render_widget(
            Paragraph::new(Line::from(Span::styled(
                app.t(&format!("错误：{err}")),
                Style::default()
                    .fg(COLOR_DANGER)
                    .add_modifier(Modifier::BOLD),
            ))),
            rows[3],
        );
    }

    frame.render_widget(
        Paragraph::new(Line::from(vec![
            Span::styled("Enter", Style::default().fg(COLOR_SUCCESS).add_modifier(Modifier::BOLD)),
            Span::styled(app.t(" 确认保存并关闭   "), Style::default().fg(FG_MUTED)),
            Span::styled("Esc", Style::default().fg(COLOR_AMBER).add_modifier(Modifier::BOLD)),
            Span::styled(app.t(" 取消"), Style::default().fg(FG_MUTED)),
        ]))
        .alignment(Alignment::Right),
        rows[4],
    );
}

fn centered_rect(area: Rect, max_width: u16, height: u16) -> Rect {
    let width = area.width.saturating_sub(4).clamp(24, max_width);
    let h = area.height.saturating_sub(2).clamp(7, height);
    let x = area.x + area.width.saturating_sub(width) / 2;
    let y = area.y + area.height.saturating_sub(h) / 2;
    Rect::new(x, y, width, h)
}

fn format_field_value_compact(field: &FieldSchema, value: &FieldValue, lang: studio_core::i18n::UiLang) -> String {
    let t = |text: &str| studio_core::i18n::loc(lang, text).into_owned();
    match (field.field_type, value) {
        (FieldType::Secret, FieldValue::String(s)) => {
            if s.is_empty() {
                t("（空）").to_string()
            } else {
                let len = s.chars().count();
                if len <= 4 {
                    "****".to_string()
                } else {
                    let prefix: String = s.chars().take(2).collect();
                    format!("{prefix}••••({len})")
                }
            }
        }
        (FieldType::List, FieldValue::List(items)) => {
            if items.is_empty() {
                "[]".to_string()
            } else {
                format!("[{}]", items.join(", "))
            }
        }
        (FieldType::String, FieldValue::String(s)) if s.is_empty() => t("（空）").to_string(),
        _ => value.to_display_string(),
    }
}

fn format_field_value_full(field: &FieldSchema, value: &FieldValue, lang: studio_core::i18n::UiLang) -> String {
    let t = |text: &str| studio_core::i18n::loc(lang, text).into_owned();
    match (field.field_type, value) {
        (FieldType::List, FieldValue::List(items)) => {
            if items.is_empty() {
                "[]".to_string()
            } else {
                items.join(", ")
            }
        }
        (FieldType::String | FieldType::Secret, FieldValue::String(s)) if s.is_empty() => {
            t("（空）").to_string()
        }
        _ => value.to_display_string(),
    }
}

fn format_bytes_u64(bytes: u64) -> String {
    const KIB: f64 = 1024.0;
    const MIB: f64 = KIB * 1024.0;
    const GIB: f64 = MIB * 1024.0;
    let b = bytes as f64;
    if b >= GIB {
        format!("{:.2} GiB", b / GIB)
    } else if b >= MIB {
        format!("{:.1} MiB", b / MIB)
    } else if b >= KIB {
        format!("{:.1} KiB", b / KIB)
    } else {
        format!("{bytes} B")
    }
}

fn truncate_chars(input: &str, max_chars: usize) -> String {
    if input.chars().count() <= max_chars {
        return input.to_string();
    }
    if max_chars <= 1 {
        return "…".to_string();
    }
    let mut out: String = input.chars().take(max_chars - 1).collect();
    out.push('…');
    out
}

#[cfg(test)]
mod tests {
    use super::*;
    use crossterm::event::{KeyCode, KeyEvent, KeyModifiers};
    use ratatui::backend::TestBackend;
    use ratatui::Terminal;
    use studio_core::StudioWorkspace;

    fn render_buffer_text(app: &mut App, width: u16, height: u16) -> String {
        let backend = TestBackend::new(width, height);
        let mut terminal = Terminal::new(backend).expect("test terminal");
        terminal.draw(|f| render(f, app)).expect("draw");
        let buf = terminal.backend().buffer().clone();
        let mut out = String::new();
        for y in 0..buf.area.height {
            let mut x = 0;
            while x < buf.area.width {
                let sym = buf[(x, y)].symbol();
                out.push_str(sym);
                let is_wide = sym.chars().any(|c| {
                    matches!(c as u32,
                        0x1100..=0x115F
                        | 0x2E80..=0xA4CF
                        | 0xAC00..=0xD7A3
                        | 0xF900..=0xFAFF
                        | 0xFE10..=0xFE19
                        | 0xFE30..=0xFE6F
                        | 0xFF00..=0xFF60
                        | 0xFFE0..=0xFFE6
                    )
                });
                x += if is_wide { 2 } else { 1 };
            }
            out.push('\n');
        }
        out
    }

    #[test]
    fn renders_all_views_at_standard_and_compact_sizes() {
        let ws = StudioWorkspace::load(None, true).expect("demo workspace");
        let mut app = App::new(ws);
        app.lang = studio_core::i18n::UiLang::Zh;

        let text = render_buffer_text(&mut app, 120, 36);
        assert!(text.contains("SLDataAPI Config Studio"));
        assert!(text.contains("自动探测"));
        assert!(text.contains("SCP:SL 15.0 (LabAPI 2.0)"));
        assert!(text.contains("DangerZone"));
        assert!(text.contains("模块管理与拉取 (9)"));
        assert!(text.contains("q 退出"));
        assert!(text.contains("I 安装态"));
        assert!(text.contains("M 拉取校验"));
        assert!(!text.contains(" V "));

        // Filter bar + EditModal + Full YAML
        app.handle_key(KeyEvent::new(KeyCode::Char('d'), KeyModifiers::NONE));
        let _ = render_buffer_text(&mut app, 80, 24);

        app.handle_key(KeyEvent::new(KeyCode::Char('/'), KeyModifiers::NONE));
        let _ = render_buffer_text(&mut app, 120, 36);
        app.handle_key(KeyEvent::new(KeyCode::Esc, KeyModifiers::NONE));

        // DisplayKit view (8 built-in constants)
        let dk_idx = (0..app.nav_selectable_indices.len())
            .find(|&i| {
                matches!(
                    app.nav_entries[app.nav_selectable_indices[i]],
                    NavEntry::Item(ref item) if matches!(item.target, NavTarget::ConfigSection { is_displaykit: true, .. })
                )
            })
            .expect("displaykit nav");
        app.nav_selected = dk_idx;
        let dk_text = render_buffer_text(&mut app, 120, 36);
        assert!(dk_text.contains("MaxManagedCanvases"));
        assert!(dk_text.contains("DefaultBackgroundAlpha"));

        // Modules view (9 modules + DangerZone binding warning)
        let mod_idx = (0..app.nav_selectable_indices.len())
            .find(|&i| {
                matches!(
                    app.nav_entries[app.nav_selectable_indices[i]],
                    NavEntry::Item(ref item) if matches!(item.target, NavTarget::Modules)
                )
            })
            .expect("modules nav");
        app.nav_selected = mod_idx;
        let mod_text = render_buffer_text(&mut app, 120, 36);
        assert!(mod_text.contains("SLDataAPI.Module.DangerZone"));
        assert!(mod_text.contains("[须配核心]"));
        assert!(mod_text.contains("必须搭配 SLDataAPI"));
        assert!(mod_text.contains("核心一起用"));
        assert!(mod_text.contains("最近 SHA-256"));

        // Backups view
        let bak_idx = (0..app.nav_selectable_indices.len())
            .find(|&i| {
                matches!(
                    app.nav_entries[app.nav_selectable_indices[i]],
                    NavEntry::Item(ref item) if matches!(item.target, NavTarget::Backups)
                )
            })
            .expect("backups nav");
        app.nav_selected = bak_idx;
        let bak_text = render_buffer_text(&mut app, 120, 36);
        assert!(bak_text.contains("备份与回滚"));

        // Centered EditModal overlay
        app.nav_selected = 1; // 网络端口
        app.field_selected = 0; // http_port
        app.handle_key(KeyEvent::new(KeyCode::Enter, KeyModifiers::NONE));
        let modal_text = render_buffer_text(&mut app, 120, 36);
        assert!(modal_text.contains("编辑配置"));
        assert!(modal_text.contains("确认保存并关闭"));
    }

    #[test]
    fn renders_endpoints_view_at_standard_and_compact_sizes() {
        let ws = StudioWorkspace::load(None, true).expect("demo workspace");
        let mut app = App::new(ws);
        app.lang = studio_core::i18n::UiLang::Zh;

        let ep_idx = (0..app.nav_selectable_indices.len())
            .find(|&i| {
                matches!(
                    app.nav_entries[app.nav_selectable_indices[i]],
                    NavEntry::Item(ref item) if matches!(item.target, NavTarget::Endpoints)
                )
            })
            .expect("endpoints nav");
        app.nav_selected = ep_idx;
        app.focus = FocusPane::Content;

        // Standard 120x36 Diff view
        let diff_text = render_buffer_text(&mut app, 120, 36);
        assert!(diff_text.contains("端点配置"));
        assert!(diff_text.contains("SLDataAPI/apikey.config"));
        assert!(diff_text.contains("127.0.0.1:8081"));
        assert!(diff_text.contains("Enter"));
        assert!(diff_text.contains("Space"));
        assert!(diff_text.contains("R"));
        assert!(!diff_text.contains(" V "));

        // Toggle Full YAML and compact 80x24
        app.handle_key(KeyEvent::new(KeyCode::Char('d'), KeyModifiers::NONE));
        let compact_yaml = render_buffer_text(&mut app, 80, 24);
        assert!(compact_yaml.contains("端点配置"));
        assert!(compact_yaml.contains("apikey.config"));
        assert!(!compact_yaml.contains(" V "));

        // Active filter bar in Endpoints view
        app.handle_key(KeyEvent::new(KeyCode::Char('/'), KeyModifiers::NONE));
        app.handle_key(KeyEvent::new(KeyCode::Char('m'), KeyModifiers::NONE));
        app.handle_key(KeyEvent::new(KeyCode::Char('a'), KeyModifiers::NONE));
        app.handle_key(KeyEvent::new(KeyCode::Char('p'), KeyModifiers::NONE));
        let filtered_text = render_buffer_text(&mut app, 120, 36);
        assert!(filtered_text.contains("过滤端点"));
        assert!(filtered_text.contains("/control/map/"));
    }
}

fn i18n_field_label(app: &App, file_id: &str, field: &FieldSchema) -> String {
    studio_core::i18n::field_label(app.lang, file_id, &field.key, &field.label).into_owned()
}
