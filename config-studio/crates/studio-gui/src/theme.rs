//! Engineering-tool light and dark themes for SLDataAPI Config Studio.
//!
//! Authored by DNTOF.

use eframe::egui::{self, Color32, Margin, Rounding, Stroke, Vec2};

/// Active UI color theme.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ThemeMode {
    Light,
    Dark,
}

impl ThemeMode {
    pub fn toggle(&mut self) {
        *self = match *self {
            ThemeMode::Light => ThemeMode::Dark,
            ThemeMode::Dark => ThemeMode::Light,
        };
    }

    pub fn switch_button_label(self) -> &'static str {
        match self {
            ThemeMode::Light => "深色主题",
            ThemeMode::Dark => "浅色主题",
        }
    }
}

/// Complete semantic color palette for a theme mode.
#[derive(Debug, Clone, Copy)]
pub struct Palette {
    pub bg: Color32,
    pub sidebar_bg: Color32,
    pub card_bg: Color32,
    pub border: Color32,
    pub text: Color32,
    pub muted_text: Color32,
    pub accent: Color32,
    pub accent_soft: Color32,
    pub on_accent: Color32,
    pub danger: Color32,
    pub danger_soft: Color32,
    pub success: Color32,
    pub success_soft: Color32,
    pub warn: Color32,
    pub warn_soft: Color32,
    pub diff_add_bg: Color32,
    pub diff_add_fg: Color32,
    pub diff_del_bg: Color32,
    pub diff_del_fg: Color32,
    pub code_bg: Color32,
}

/// Returns the semantic color palette for the requested theme mode.
pub fn palette(mode: ThemeMode) -> Palette {
    match mode {
        ThemeMode::Light => Palette {
            bg: Color32::from_rgb(0xF5, 0xF4, 0xF0),
            sidebar_bg: Color32::from_rgb(0xEF, 0xEC, 0xE6),
            card_bg: Color32::from_rgb(0xFF, 0xFF, 0xFF),
            border: Color32::from_rgb(0xDF, 0xDD, 0xD6),
            text: Color32::from_rgb(0x1C, 0x1B, 0x19),
            muted_text: Color32::from_rgb(0x62, 0x5F, 0x58),
            accent: Color32::from_rgb(0x1E, 0x4E, 0x5F),
            accent_soft: Color32::from_rgb(0xE8, 0xF0, 0xF2),
            on_accent: Color32::from_rgb(0xFF, 0xFF, 0xFF),
            danger: Color32::from_rgb(0xA6, 0x3A, 0x2B),
            danger_soft: Color32::from_rgb(0xF9, 0xEC, 0xEA),
            success: Color32::from_rgb(0x2E, 0x6B, 0x46),
            success_soft: Color32::from_rgb(0xEB, 0xF5, 0xEE),
            warn: Color32::from_rgb(0x8A, 0x5A, 0x12),
            warn_soft: Color32::from_rgb(0xFB, 0xF3, 0xE4),
            diff_add_bg: Color32::from_rgb(0xEB, 0xF5, 0xEE),
            diff_add_fg: Color32::from_rgb(0x1E, 0x56, 0x31),
            diff_del_bg: Color32::from_rgb(0xFC, 0xEC, 0xEB),
            diff_del_fg: Color32::from_rgb(0x8E, 0x2B, 0x20),
            code_bg: Color32::from_rgb(0xF8, 0xF7, 0xF4),
        },
        ThemeMode::Dark => Palette {
            bg: Color32::from_rgb(0x15, 0x17, 0x18),
            sidebar_bg: Color32::from_rgb(0x18, 0x1A, 0x1C),
            card_bg: Color32::from_rgb(0x1C, 0x1F, 0x21),
            border: Color32::from_rgb(0x2B, 0x30, 0x34),
            text: Color32::from_rgb(0xE4, 0xE6, 0xE8),
            muted_text: Color32::from_rgb(0x9B, 0xA1, 0xA6),
            accent: Color32::from_rgb(0x4E, 0xA0, 0xB5),
            accent_soft: Color32::from_rgb(0x1B, 0x2E, 0x34),
            on_accent: Color32::from_rgb(0x0E, 0x13, 0x15),
            danger: Color32::from_rgb(0xD9, 0x68, 0x59),
            danger_soft: Color32::from_rgb(0x33, 0x1F, 0x1D),
            success: Color32::from_rgb(0x5C, 0xB8, 0x7A),
            success_soft: Color32::from_rgb(0x1A, 0x2F, 0x22),
            warn: Color32::from_rgb(0xD9, 0xA4, 0x4E),
            warn_soft: Color32::from_rgb(0x30, 0x27, 0x18),
            diff_add_bg: Color32::from_rgb(0x19, 0x30, 0x22),
            diff_add_fg: Color32::from_rgb(0x7A, 0xD1, 0x97),
            diff_del_bg: Color32::from_rgb(0x34, 0x1D, 0x1B),
            diff_del_fg: Color32::from_rgb(0xEE, 0x8C, 0x80),
            code_bg: Color32::from_rgb(0x12, 0x14, 0x15),
        },
    }
}

/// Applies the selected theme palette, crisp 1px borders, and restrained rounding to `ctx`.
pub fn apply_theme(ctx: &egui::Context, mode: ThemeMode) {
    let p = palette(mode);
    let mut visuals = match mode {
        ThemeMode::Light => egui::Visuals::light(),
        ThemeMode::Dark => egui::Visuals::dark(),
    };

    visuals.panel_fill = p.bg;
    visuals.window_fill = p.card_bg;
    visuals.extreme_bg_color = p.card_bg;
    visuals.faint_bg_color = p.sidebar_bg;
    visuals.code_bg_color = p.code_bg;
    visuals.override_text_color = Some(p.text);
    visuals.hyperlink_color = p.accent;
    visuals.warn_fg_color = p.warn;
    visuals.error_fg_color = p.danger;

    visuals.window_rounding = Rounding::same(6.0);
    visuals.window_stroke = Stroke::new(1.0_f32, p.border);
    visuals.menu_rounding = Rounding::same(4.0);
    visuals.popup_shadow = egui::epaint::Shadow::NONE;
    visuals.window_shadow = egui::epaint::Shadow::NONE;

    visuals.selection.bg_fill = p.accent_soft;
    visuals.selection.stroke = Stroke::new(1.0_f32, p.accent);

    let rounding = Rounding::same(4.0);
    visuals.widgets.noninteractive.bg_fill = p.card_bg;
    visuals.widgets.noninteractive.weak_bg_fill = p.sidebar_bg;
    visuals.widgets.noninteractive.bg_stroke = Stroke::new(1.0_f32, p.border);
    visuals.widgets.noninteractive.fg_stroke = Stroke::new(1.0_f32, p.text);
    visuals.widgets.noninteractive.rounding = rounding;

    visuals.widgets.inactive.bg_fill = p.card_bg;
    visuals.widgets.inactive.weak_bg_fill = p.sidebar_bg;
    visuals.widgets.inactive.bg_stroke = Stroke::new(1.0_f32, p.border);
    visuals.widgets.inactive.fg_stroke = Stroke::new(1.0_f32, p.text);
    visuals.widgets.inactive.rounding = rounding;

    visuals.widgets.hovered.bg_fill = p.accent_soft;
    visuals.widgets.hovered.weak_bg_fill = p.accent_soft;
    visuals.widgets.hovered.bg_stroke = Stroke::new(1.0_f32, p.accent);
    visuals.widgets.hovered.fg_stroke = Stroke::new(1.0_f32, p.text);
    visuals.widgets.hovered.rounding = rounding;

    visuals.widgets.active.bg_fill = p.accent;
    visuals.widgets.active.weak_bg_fill = p.accent;
    visuals.widgets.active.bg_stroke = Stroke::new(1.0_f32, p.accent);
    visuals.widgets.active.fg_stroke = Stroke::new(1.0_f32, p.on_accent);
    visuals.widgets.active.rounding = rounding;

    visuals.widgets.open.bg_fill = p.accent_soft;
    visuals.widgets.open.weak_bg_fill = p.accent_soft;
    visuals.widgets.open.bg_stroke = Stroke::new(1.0_f32, p.accent);
    visuals.widgets.open.fg_stroke = Stroke::new(1.0_f32, p.text);
    visuals.widgets.open.rounding = rounding;

    ctx.set_visuals(visuals);

    let mut style = (*ctx.style()).clone();
    style.spacing.item_spacing = Vec2::new(8.0, 6.0);
    style.spacing.button_padding = Vec2::new(9.0, 4.5);
    style.spacing.interact_size = Vec2::new(36.0, 24.0);
    style.text_styles.insert(
        egui::TextStyle::Heading,
        egui::FontId::new(18.0, egui::FontFamily::Proportional),
    );
    style.text_styles.insert(
        egui::TextStyle::Body,
        egui::FontId::new(13.5, egui::FontFamily::Proportional),
    );
    style.text_styles.insert(
        egui::TextStyle::Button,
        egui::FontId::new(13.0, egui::FontFamily::Proportional),
    );
    style.text_styles.insert(
        egui::TextStyle::Small,
        egui::FontId::new(11.5, egui::FontFamily::Proportional),
    );
    style.text_styles.insert(
        egui::TextStyle::Monospace,
        egui::FontId::new(12.5, egui::FontFamily::Monospace),
    );
    ctx.set_style(style);
}

/// Standard 1px-bordered card frame used across main forms and module views.
pub fn card_frame(p: &Palette) -> egui::Frame {
    egui::Frame::none()
        .fill(p.card_bg)
        .stroke(Stroke::new(1.0_f32, p.border))
        .rounding(Rounding::same(6.0))
        .inner_margin(Margin::symmetric(12.0, 10.0))
}

/// Renders a compact, flat pill badge with a 1px border.
pub fn pill_badge(
    ui: &mut egui::Ui,
    text: &str,
    fg: Color32,
    bg: Color32,
    border: Color32,
) {
    egui::Frame::none()
        .fill(bg)
        .stroke(Stroke::new(1.0_f32, border))
        .rounding(Rounding::same(4.0))
        .inner_margin(Margin::symmetric(6.0, 2.0))
        .show(ui, |ui| {
            ui.label(
                egui::RichText::new(text)
                    .size(11.5)
                    .color(fg),
            );
        });
}

/// Draws a crisp small circular indicator dot for installed/uninstalled module state.
pub fn status_dot(ui: &mut egui::Ui, color: Color32) {
    let desired = Vec2::splat(8.0);
    let (rect, _) = ui.allocate_exact_size(desired, egui::Sense::hover());
    ui.painter().circle_filled(rect.center(), 3.6, color);
}
