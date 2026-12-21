//! Bilingual (zh-CN / en) interface language support.
//!
//! The configuration data stays untouched; only the text shown by the desktop GUI
//! and the terminal TUI is translated. English metadata comes from the shared
//! bilingual tables, and interface chrome plus runtime messages are translated
//! by exact match, by template match, or by phrase replacement.
//!
//! Author: DNTOF.

use std::borrow::Cow;
use std::sync::OnceLock;

use crate::schema::FieldValue;
use crate::workspace::StudioWorkspace;

mod data {
    include!("i18n_data.rs");
}

/// Interface language.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
pub enum UiLang {
    #[default]
    Zh,
    En,
}

impl UiLang {
    pub fn code(self) -> &'static str {
        match self {
            UiLang::Zh => "zh-CN",
            UiLang::En => "en",
        }
    }

    pub fn toggled(self) -> UiLang {
        match self {
            UiLang::Zh => UiLang::En,
            UiLang::En => UiLang::Zh,
        }
    }
}

/// Parses `zh`, `zh-CN`, `cn`, `en`, `en-US` (case-insensitive).
pub fn parse_lang_code(code: &str) -> Option<UiLang> {
    let c = code.trim().to_ascii_lowercase();
    if c.starts_with("zh") || c == "cn" || c == "chinese" {
        Some(UiLang::Zh)
    } else if c.starts_with("en") || c == "english" {
        Some(UiLang::En)
    } else {
        None
    }
}

/// Detects the system UI language.
///
/// Windows: the user default UI language. Other systems: `LC_ALL`, `LC_MESSAGES`,
/// then `LANG`; a value containing `zh` selects Chinese, any other non-empty value
/// selects English. Falls back to English when nothing is set.
pub fn detect_system_lang() -> UiLang {
    #[cfg(windows)]
    {
        #[link(name = "kernel32")]
        extern "system" {
            fn GetUserDefaultUILanguage() -> u16;
        }
        // SAFETY: GetUserDefaultUILanguage takes no arguments and has no side effects.
        let lid = unsafe { GetUserDefaultUILanguage() };
        return if lid & 0x3ff == 0x04 { UiLang::Zh } else { UiLang::En };
    }
    #[cfg(not(windows))]
    {
        for var in ["LC_ALL", "LC_MESSAGES", "LANG"] {
            if let Ok(v) = std::env::var(var) {
                if !v.is_empty() {
                    return if v.to_ascii_lowercase().contains("zh") {
                        UiLang::Zh
                    } else {
                        UiLang::En
                    };
                }
            }
        }
        UiLang::En
    }
}

/// Initial interface language: the `language` key of `SLDataAPI/config.yml` when it
/// holds a recognized value, otherwise the system language.
pub fn initial_lang(workspace: &StudioWorkspace) -> UiLang {
    if let Some(FieldValue::String(v)) = workspace.get_value("sldata", "language") {
        if let Some(lang) = parse_lang_code(v) {
            return lang;
        }
    }
    detect_system_lang()
}

fn has_cjk(s: &str) -> bool {
    s.chars().any(|c| {
        matches!(c as u32, 0x3000..=0x303F | 0x3400..=0x4DBF | 0x4E00..=0x9FFF | 0xFF00..=0xFFEF)
    })
}

fn lookup<'a>(table: &'a [(&'static str, &'static str)], zh: &str) -> Option<&'a str> {
    table.iter().find(|(z, _)| *z == zh).map(|(_, e)| *e)
}

// ---------------------------------------------------------------------------
// Metadata lookups
// ---------------------------------------------------------------------------

pub fn section_title<'a>(lang: UiLang, file_id: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some((_, _, en)) = data::SECTION_EN
            .iter()
            .find(|(f, z, _)| *f == file_id && *z == zh)
        {
            return Cow::Borrowed(en);
        }
    }
    Cow::Borrowed(zh)
}

fn field_entry(file_id: &str, key: &str) -> Option<&'static (&'static str, &'static str, &'static str, &'static str)> {
    data::FIELD_EN.iter().find(|(f, k, _, _)| *f == file_id && *k == key)
}

pub fn field_label<'a>(lang: UiLang, file_id: &str, key: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(e) = field_entry(file_id, key) {
            return Cow::Borrowed(e.2);
        }
    }
    Cow::Borrowed(zh)
}

pub fn field_desc<'a>(lang: UiLang, file_id: &str, key: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(e) = field_entry(file_id, key) {
            return Cow::Borrowed(e.3);
        }
    }
    Cow::Borrowed(zh)
}

pub fn field_placeholder<'a>(lang: UiLang, file_id: &str, key: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some((_, _, en)) = data::PLACEHOLDER_EN
            .iter()
            .find(|(f, k, _)| *f == file_id && *k == key)
        {
            return Cow::Borrowed(en);
        }
        return Cow::Owned(loc(lang, zh).into_owned());
    }
    Cow::Borrowed(zh)
}

fn module_entry(id: &str) -> Option<&'static (&'static str, &'static str, &'static str)> {
    data::MODULE_EN.iter().find(|(m, _, _)| *m == id)
}

pub fn module_desc<'a>(lang: UiLang, id: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(e) = module_entry(id) {
            return Cow::Borrowed(e.2);
        }
    }
    Cow::Borrowed(zh)
}

pub fn module_config_path<'a>(lang: UiLang, id: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(e) = module_entry(id) {
            return Cow::Borrowed(e.1);
        }
    }
    Cow::Borrowed(zh)
}

pub fn category<'a>(lang: UiLang, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(en) = lookup(data::CATEGORY_EN, zh) {
            return Cow::Borrowed(en);
        }
        if zh == "全部" {
            return Cow::Borrowed("All");
        }
    }
    Cow::Borrowed(zh)
}

pub fn auth_note<'a>(lang: UiLang, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(en) = lookup(data::AUTH_NOTE_EN, zh) {
            return Cow::Borrowed(en);
        }
    }
    Cow::Borrowed(zh)
}

fn route_entry(id: &str) -> Option<&'static (&'static str, &'static str, &'static str)> {
    data::ROUTE_EN
        .iter()
        .find(|(r, _, _)| *r == id)
        .or_else(|| data::ACL_EN.iter().find(|(r, _, _)| *r == id))
}

pub fn route_label<'a>(lang: UiLang, id: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(e) = route_entry(id) {
            return Cow::Borrowed(e.1);
        }
        if let Some(e) = data::ACL_EN.iter().find(|(_, l, _)| *l == zh) {
            return Cow::Borrowed(e.1);
        }
    }
    Cow::Borrowed(zh)
}

pub fn route_desc<'a>(lang: UiLang, id: &str, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(e) = route_entry(id) {
            return Cow::Borrowed(e.2);
        }
    }
    Cow::Borrowed(zh)
}

/// Translates a stored navigation label: navigation chrome first, then schema section titles.
pub fn nav_label(lang: UiLang, label: &str) -> String {
    if lang == UiLang::Zh {
        return label.to_string();
    }
    let t = loc(lang, label);
    if t != label {
        return t.into_owned();
    }
    for fid in ["sldata", "echo", "hitinf"] {
        let st = section_title(lang, fid, label);
        if st != label {
            return st.into_owned();
        }
    }
    label.to_string()
}

/// Translates a schema text (section note, module binding note, DisplayKit constant
/// description) by exact Chinese match.
pub fn meta_text<'a>(lang: UiLang, zh: &'a str) -> Cow<'a, str> {
    if lang == UiLang::En {
        if let Some(en) = lookup(META_TEXT_EN, zh) {
            return Cow::Borrowed(en);
        }
        return loc(lang, zh);
    }
    Cow::Borrowed(zh)
}

const META_TEXT_EN: &[(&str, &str)] = &[
    ("地图功能（/control/map/*）已拆分为 SLDataAPI.Module.Map；文件管理端点（/control/files/*）已合并入 SLDataAPI.Module.DangerZone；玩家举报端点（/control/reports）已拆分为 SLDataAPI.Module.Reports（复用此处的 report_* 配置项）。",
     "Map features (/control/map/*) moved to SLDataAPI.Module.Map; file management endpoints (/control/files/*) merged into SLDataAPI.Module.DangerZone; player report endpoints (/control/reports) moved to SLDataAPI.Module.Reports (which reuses the report_* keys here)."),
    ("DisplayKit 模块没有自己的配置项；要显示什么文字、放在哪里、什么样式，由发起显示请求时填写的参数决定。",
     "DisplayKit has no configuration keys of its own; the text, position and style are decided by the parameters of each display request."),
    ("这些配置项仍保留在 SLDataAPI 的配置文件里，方便沿用旧设置；拆分后语音功能由 EchoExpress 提供，EchoExpress 自己的配置在 EchoExpress/config.yml。",
     "These keys remain in the SLDataAPI config file for compatibility; voice features are now provided by EchoExpress, whose own settings live in EchoExpress/config.yml."),
    ("这些配置项仍保留在 SLDataAPI 的配置文件里，方便沿用旧设置；拆分后 11 个身体部位的命中统计由 HitINF 提供，HitINF 自己的配置在 HitINF/config.yml。",
     "These keys remain in the SLDataAPI config file for compatibility; 11-part hitbox statistics are now provided by HitINF, whose own settings live in HitINF/config.yml."),
    ("必须搭配 SLDataAPI 核心一起用：它使用核心的权限检查、核心唯一的最高权限密钥和加密连接，不能脱离 SLDataAPI 单独运行。",
     "Must be used together with the SLDataAPI core: it relies on the core permission checks, the core's single root key and encrypted connections, and cannot run without SLDataAPI."),
    ("屏幕上最多同时显示多少个文字框", "Maximum number of text boxes shown on screen at once"),
    ("一条文字最多多少个字", "Maximum characters per text"),
    ("默认字号（最大 120）", "Default font size (max 120)"),
    ("默认不透明度（1 = 完全不透明）", "Default opacity (1 = fully opaque)"),
    ("文字和边框之间的默认留白（最大 100）", "Default padding between text and border (max 100)"),
    ("文字框默认圆角（最大 64）", "Default text box corner radius (max 64)"),
    ("文字框默认最多占屏幕宽度的百分比（10 到 100）", "Default maximum text box width as a percentage of screen width (10 to 100)"),
    ("默认背景透明度", "Default background alpha"),
];

// ---------------------------------------------------------------------------
// Interface text translation
// ---------------------------------------------------------------------------

/// Translates interface text to English when `lang` is English.
///
/// Multi-line text is translated line by line. Each line is matched exactly,
/// then against templates with `{}` placeholders, then by replacing known
/// Chinese phrases. Unknown text is returned unchanged.
pub fn loc<'a>(lang: UiLang, text: &'a str) -> Cow<'a, str> {
    if lang == UiLang::Zh || !has_cjk(text) {
        return Cow::Borrowed(text);
    }
    if text.contains('\n') {
        let trailing = text.ends_with('\n');
        let mut parts: Vec<String> = text
            .trim_end_matches('\n')
            .split('\n')
            .map(|line| loc_line(line))
            .collect();
        let mut joined = parts.join("\n");
        parts.clear();
        if trailing {
            joined.push('\n');
        }
        return Cow::Owned(joined);
    }
    Cow::Owned(loc_line(text))
}

fn loc_line(text: &str) -> String {
    if !has_cjk(text) {
        return text.to_string();
    }
    // Keep a leading "[HH:MM:SS] " log timestamp and translate the message after it.
    let bytes = text.as_bytes();
    if bytes.len() > 11
        && bytes[0] == b'['
        && bytes[3] == b':'
        && bytes[6] == b':'
        && bytes[9] == b']'
        && bytes[10] == b' '
        && bytes[1..3].iter().chain(&bytes[4..6]).chain(&bytes[7..9]).all(u8::is_ascii_digit)
    {
        return format!("{}{}", &text[..11], loc_line(&text[11..]));
    }
    if let Some(en) = lookup(UI_EN, text) {
        return en.to_string();
    }
    if let Some(en) = lookup(META_TEXT_EN, text) {
        return en.to_string();
    }
    for (zh, en) in TEMPLATES.get_or_init(build_templates) {
        if let Some(caps) = match_template(zh, text) {
            let translated: Vec<String> = caps.iter().map(|c| loc_line(c)).collect();
            return fill_template(en, &translated);
        }
    }
    // Composite messages joined as "{note}（{suffix}）": translate both halves.
    if let Some(idx) = text.rfind("（") {
        if text.ends_with('）') && idx > 0 {
            let head = &text[..idx];
            let tail = &text[idx..];
            let th = loc_line(head);
            let tt = loc_line(tail);
            if th != head || tt != tail {
                return format!("{th} {tt}");
            }
        }
    }
    let mut out = text.to_string();
    for (zh, en) in PHRASES.get_or_init(build_phrases) {
        if out.contains(zh) {
            out = out.replace(zh, en);
        }
    }
    out
}

fn is_placeholder_start(chars: &[char], i: usize) -> Option<usize> {
    // Returns the index after the placeholder if chars[i] starts `{...}`.
    if chars.get(i) != Some(&'{') {
        return None;
    }
    let mut j = i + 1;
    while j < chars.len() && chars[j] != '}' && chars[j] != '{' {
        j += 1;
    }
    if chars.get(j) == Some(&'}') {
        Some(j + 1)
    } else {
        None
    }
}

fn split_template(t: &str) -> Vec<String> {
    let chars: Vec<char> = t.chars().collect();
    let mut parts = Vec::new();
    let mut cur = String::new();
    let mut i = 0;
    while i < chars.len() {
        if let Some(next) = is_placeholder_start(&chars, i) {
            parts.push(std::mem::take(&mut cur));
            i = next;
            continue;
        }
        cur.push(chars[i]);
        i += 1;
    }
    parts.push(cur);
    parts
}

fn match_template(template: &str, text: &str) -> Option<Vec<String>> {
    let parts = split_template(template);
    if parts.len() < 2 {
        return None;
    }
    let first = &parts[0];
    if !text.starts_with(first.as_str()) {
        return None;
    }
    let mut rest = &text[first.len()..];
    let mut caps = Vec::new();
    for (idx, lit) in parts.iter().enumerate().skip(1) {
        let last = idx == parts.len() - 1;
        if last {
            if !rest.ends_with(lit.as_str()) || rest.len() < lit.len() {
                return None;
            }
            caps.push(rest[..rest.len() - lit.len()].to_string());
        } else if lit.is_empty() {
            return None;
        } else {
            let pos = rest.find(lit.as_str())?;
            caps.push(rest[..pos].to_string());
            rest = &rest[pos + lit.len()..];
        }
    }
    Some(caps)
}

fn fill_template(en: &str, caps: &[String]) -> String {
    let parts = split_template(en);
    let mut out = String::new();
    for (i, p) in parts.iter().enumerate() {
        out.push_str(p);
        if i + 1 < parts.len() {
            if let Some(c) = caps.get(i) {
                out.push_str(c);
            }
        }
    }
    out
}

static TEMPLATES: OnceLock<Vec<(&'static str, &'static str)>> = OnceLock::new();
static PHRASES: OnceLock<Vec<(&'static str, &'static str)>> = OnceLock::new();

fn build_templates() -> Vec<(&'static str, &'static str)> {
    UI_EN
        .iter()
        .chain(META_TEXT_EN.iter())
        .filter(|(zh, _)| zh.contains("{}") || zh.contains('{'))
        .copied()
        .collect()
}

fn build_phrases() -> Vec<(&'static str, &'static str)> {
    let mut v: Vec<(&'static str, &'static str)> = UI_EN
        .iter()
        .chain(META_TEXT_EN.iter())
        .filter(|(zh, _)| !zh.contains('{') && zh.chars().count() >= 2 && zh.chars().count() > 1)
        .filter(|(zh, _)| zh.chars().filter(|c| (*c as u32) >= 0x4E00 && (*c as u32) <= 0x9FFF).count() >= 4)
        .copied()
        .collect();
    v.extend(EXTRA_PHRASES.iter().copied());
    v.sort_by(|a, b| b.0.chars().count().cmp(&a.0.chars().count()));
    v
}

const EXTRA_PHRASES: &[(&str, &str)] = &[
    ("主插件目录", "primary plugins directory"),
    ("主配置目录", "primary configs directory"),
    ("自动识别版本为", "detected version"),
    ("依据：", "source: "),
    ("版本标记文件", "version marker file"),
    ("插件文件名", "plugin file name"),
    ("配置文件特征", "config file signature"),
    ("作用域: ", "Scope: "),
    ("(回退 global)", "(fallback global)"),
    ("[操作] ", "[Action] "),
    ("[拉取] ", "[Fetch] "),
    ("[错误] ", "[Error] "),
    (" 或 ", " or "),
];

/// Exact interface strings and message templates (placeholders written as `{}` or `{name}`).
const UI_EN: &[(&str, &str)] = &[
    // Common
    ("全部", "All"),
    ("是", "yes"),
    ("否", "no"),
    ("开启", "on"),
    ("关闭", "off"),
    ("开", "on"),
    ("关", "off"),
    ("未知", "unknown"),
    ("允许", "Allow"),
    ("禁止", "Deny"),
    ("只读", "Read-only"),
    ("仅写", "Write-only"),
    ("当前：仅写", "Current: write-only"),
    ("已安装", "Installed"),
    ("未安装", "Not installed"),
    ("核心", "Core"),
    ("演示模式", "Demo mode"),
    ("还原", "Reset"),
    ("显示", "Show"),
    ("隐藏", "Hide"),
    ("删除", "Delete"),
    ("预览", "Preview"),
    ("旧", "legacy"),
    ("端点配置", "Endpoints"),
    ("备份与回滚", "Backups & Rollback"),
    ("完整 YAML", "Full YAML"),
    ("（空）", "(empty)"),
    ("仓内模块", "In-repo Modules"),
    ("独立项目", "Standalone Projects"),
    ("仓内子模块", "In-repo module"),
    ("独立插件", "Standalone plugin"),
    ("模块管理与拉取 ({})", "Modules & Download ({})"),
    ("模块管理与拉取（已安装 {installed_count}/{total}）", "Modules & Download (installed {installed_count}/{total})"),
    ("备份与回滚 ({backup_count})", "Backups & Rollback ({backup_count})"),
    ("备份与回滚（{} 份快照）", "Backups & Rollback ({} snapshots)"),
    // Endpoint categories
    ("监听与数据", "Listeners & Data"),
    ("控制面 ACL", "Control ACL"),
    ("危险区", "Danger Zone"),
    ("回放", "Replay"),
    ("语音服务", "Voice Service"),
    ("命中统计", "Hitbox Stats"),
    ("模块扩展", "Module Extensions"),
    // GUI header
    ("{}（已加载中文字体：{name}）", "{} (loaded CJK font: {name})"),
    ("{}（未找到系统 CJK 字体，部分中文可能无法正常显示）", "{} (no system CJK font found; some Chinese text may not display correctly)"),
    ("LabAPI 目录（留空自动探测）", "LabAPI directory (blank = auto-detect)"),
    ("重新探测", "Rescan"),
    ("已探测: {game_version}", "Detected: {game_version}"),
    ("未保存: {modified_total}", "Unsaved: {modified_total}"),
    ("保存快照（演示）", "Save snapshot (demo)"),
    ("写入磁盘并自动备份", "Write to disk with auto backup"),
    ("隐藏检查器", "Hide inspector"),
    ("显示检查器", "Show inspector"),
    ("深色主题", "Dark theme"),
    ("浅色主题", "Light theme"),
    ("已切换界面语言为中文。", "已切换界面语言为中文。"),
    ("Switched interface language to English.", "Switched interface language to English."),
    // GUI status messages
    ("后台拉取线程意外结束", "Background download thread ended unexpectedly"),
    ("拉取模块 {module_id} 失败：{err}", "Failed to download module {module_id}: {err}"),
    ("重新加载工作区失败：{err}", "Failed to reload workspace: {err}"),
    ("演示快照已保存：更新 {} 个文件，生成 {} 份内存备份，跳过 {} 个未安装模块文件。", "Demo snapshot saved: {} files updated, {} in-memory backups created, {} files of uninstalled modules skipped."),
    ("已写入磁盘并完成备份：更新 {} 个文件，生成 {} 份 .bak 备份，跳过 {} 个未安装模块文件。", "Written to disk with backup: {} files updated, {} .bak backups created, {} files of uninstalled modules skipped."),
    ("保存失败：{err}", "Save failed: {err}"),
    ("修改失败：{err}", "Change failed: {err}"),
    ("还原失败：{err}", "Reset failed: {err}"),
    ("已还原 {file_id}.{key} 到基线值。", "Reset {file_id}.{key} to its baseline value."),
    ("更新端点开关失败：{err}", "Failed to update endpoint switch: {err}"),
    ("更新值班模板权限失败：{err}", "Failed to update duty template permission: {err}"),
    ("还原端点失败：{err}", "Failed to reset endpoint: {err}"),
    ("已还原该端点配置至基线值。", "Reset this endpoint to its baseline value."),
    ("演示模式：模块 {module_id} 当前状态为「{label}」。", "Demo mode: module {module_id} is now \"{label}\"."),
    ("切换模块失败：{err}", "Failed to toggle module: {err}"),
    ("模拟拉取失败：{err}", "Simulated download failed: {err}"),
    ("正在后台拉取并校验 {}...", "Downloading and verifying {} in the background..."),
    ("已刷新备份快照列表。", "Backup snapshot list refreshed."),
    ("已恢复快照到工作区（{file_id}），右侧已切换为基线 Diff 对比。", "Snapshot restored into the workspace ({file_id}); the inspector now shows the baseline diff."),
    ("恢复快照失败：{err}", "Failed to restore snapshot: {err}"),
    ("已复制当前检查器视图内容到剪贴板。", "Copied the current inspector view to the clipboard."),
    ("# 读取备份内容失败：{err}\n", "# Failed to read backup: {err}\n"),
    // GUI sidebar
    ("搜索中文名 / YAML 键 / 说明...", "Search name / YAML key / description..."),
    ("核心配置", "Core Settings"),
    ("DangerZone 危险区", "DangerZone Danger Zone"),
    ("须配核心", "needs core"),
    ("Replay 回合回放", "Replay Round Replay"),
    ("DisplayKit 屏幕显示", "DisplayKit Screen HUD"),
    ("WebDav 网盘上传", "WebDav Cloud Upload"),
    ("旧兼容 · 语音 (EchoExpress)", "Legacy voice (EchoExpress)"),
    ("旧兼容 · 命中 (HitINF)", "Legacy hitbox (HitINF)"),
    ("工具", "Tools"),
    // GUI inspector
    ("复制当前视图", "Copy current view"),
    ("# 当前无未保存变更\n", "# No unsaved changes\n"),
    ("无未保存变更（当前配置与基线一致）", "No unsaved changes (configuration matches the baseline)"),
    ("▼ 运行与备份日志 ({})", "▼ Activity & backup log ({})"),
    ("▶ 运行与备份日志 ({})", "▶ Activity & backup log ({})"),
    // GUI search & sections
    ("搜索结果：\"{query}\"（{} 项）", "Search results: \"{query}\" ({} items)"),
    ("清除搜索", "Clear search"),
    ("没有找到匹配的配置项，请尝试其他中文关键词或 YAML 键名。", "No matching settings found. Try another keyword or a YAML key name."),
    ("定位分组", "Go to section"),
    ("未找到对应的配置文件 schema。", "Configuration file schema not found."),
    ("未找到对应的配置分组。", "Configuration section not found."),
    ("当前未检测到模块「{mod_name}」，本分组配置键在保存时将自动跳过写入。", "Module \"{mod_name}\" was not detected; keys in this section are skipped when saving."),
    ("前往模块管理", "Go to modules"),
    ("DisplayKit 内置常量（只读参考，共 8 项）", "DisplayKit built-in constants (read-only reference, 8 items)"),
    ("常量名", "Constant"),
    ("默认值", "Default"),
    ("通俗说明", "Description"),
    ("需重启", "Restart"),
    ("危险", "Danger"),
    ("仅15.0", "15.0 only"),
    ("旧配置项", "Legacy"),
    ("已启用 (true)", "Enabled (true)"),
    ("已关闭 (false)", "Disabled (false)"),
    ("范围：{mn} ~ {mx}", "Range: {mn} ~ {mx}"),
    ("最小：{mn}", "Min: {mn}"),
    ("最大：{mx}", "Max: {mx}"),
    ("当前为空列表 []", "Currently an empty list []"),
    ("输入新条目后回车或点击新增", "Type a new entry, then press Enter or click Add"),
    ("新增条目", "Add entry"),
    // GUI endpoints
    ("已生效 {active_count}/{total}", "Active {active_count}/{total}"),
    ("未保存 {apikey_mods} 项", "{apikey_mods} unsaved"),
    ("查看所有真实接口的实时完整地址，直接调整监听参数与 apikey.config 的全局开关和值班模板权限。", "See the live full address of every real endpoint, and adjust listener settings plus the global switches and duty template permissions in apikey.config."),
    ("SLDataAPI 网页端口", "SLDataAPI web port"),
    ("加密连接模式", "TLS mode"),
    ("控制连接方式", "Control transport"),
    ("开启网页控制", "Enable web control"),
    ("语音监听地址", "Voice listen address"),
    ("语音端口", "Voice port"),
    ("筛选端点（按路径 / 中文名 / 模块 / 权限说明）...", "Filter endpoints (path / name / module / permission)..."),
    ("当前筛选条件下没有匹配的端点，请切换分类或清空搜索词。", "No endpoints match the current filter. Change the category or clear the search."),
    ("状态说明：{}", "Status details: {}"),
    ("全局开关（endpoint_catalog）", "Global switch (endpoint_catalog)"),
    ("值班模板权限（duty）:", "Duty template permission (duty):"),
    // GUI modules
    ("当前处于演示模式：可切换模拟安装态观察 YAML 过滤效果，并执行内存 SHA-256 模拟拉取校验。", "Demo mode: toggle simulated installation to see YAML filtering, and run in-memory simulated downloads with SHA-256 checks."),
    ("本地真实模式：优先扫描 SLDataAPI 所在的服务器端口目录（如 plugins/7777 及其 modules 子目录），找不到时再回退扫描 plugins/global，支持从 GitHub Releases 拉取并校验 SHA-256。", "Local mode: scans the server port directory that contains SLDataAPI first (such as plugins/7777 and its modules subfolder), falls back to plugins/global, and can download from GitHub Releases with SHA-256 verification."),
    ("强绑定警示：{binding}", "Binding warning: {binding}"),
    ("未检测到本地 DLL", "No local DLL detected"),
    ("DLL 路径：{dll_text}", "DLL path: {dll_text}"),
    ("最近 SHA-256：{sha}", "Last SHA-256: {sha}"),
    ("状态：{}", "Status: {}"),
    ("切换安装态（设为未安装）", "Toggle install state (mark not installed)"),
    ("切换安装态（设为已安装）", "Toggle install state (mark installed)"),
    ("正在拉取并校验...", "Downloading and verifying..."),
    ("拉取并校验 SHA-256", "Download & verify SHA-256"),
    ("仓库：{}", "Repository: {}"),
    // GUI backups
    ("刷新列表", "Refresh list"),
    ("点击快照可预览内容；点击「恢复到工作区」将回滚到当前工作区并在右侧 Diff 视图中与基线对比。", "Click a snapshot to preview it; \"Restore to workspace\" rolls the workspace back and compares it with the baseline in the diff view."),
    ("暂无 .bak 快照。修改配置并点击右上角保存后会自动生成备份快照。", "No .bak snapshots yet. Change a setting and save with the button at the top right to create one."),
    ("演示快照", "Demo snapshot"),
    ("磁盘 .bak", "Disk .bak"),
    ("目标：{}  ·  时间：{}  ·  大小：{}", "Target: {}  ·  Time: {}  ·  Size: {}"),
    ("恢复到工作区", "Restore to workspace"),
    ("快照预览：{id}", "Snapshot preview: {id}"),
    // CLI
    ("参数 --dir 缺少目录路径", "Option --dir requires a directory path"),
    ("参数 --dir 不能为空", "Option --dir must not be empty"),
    ("未知参数：{other}", "Unknown option: {other}"),
    ("参数 --lang 缺少语言代码", "Option --lang requires a language code"),
    ("参数 --lang 无效（应为 zh 或 en）", "Invalid --lang value (expected zh or en)"),
    ("SLDataAPI Config Studio — 自检通过", "SLDataAPI Config Studio - self-check passed"),
    ("SLDataAPI Config Studio (TUI) — 自检通过", "SLDataAPI Config Studio (TUI) - self-check passed"),
    ("界面语言: {}", "Interface language: {}"),
    ("探测版本: {}", "Detected version: {}"),
    ("本地目录发现: {}", "Local directory found: {}"),
    ("主插件目录: {}", "Primary plugins directory: {}"),
    ("演示模式: {}", "Demo mode: {}"),
    ("LabAPI 根目录: {}", "LabAPI root: {}"),
    ("配置目录: {}", "Configs directory: {}"),
    ("探测说明: {}", "Detection note: {}"),
    ("总配置键数: {total_keys}", "Total config keys: {total_keys}"),
    ("模块总数: {total_modules}（当前启用: {installed_modules}）", "Modules: {total_modules} (enabled: {installed_modules})"),
    ("自检失败：{err}", "Self-check failed: {err}"),
    ("参数错误：{err}", "Argument error: {err}"),
    ("加载工作区失败：{err}", "Failed to load workspace: {err}"),
    ("GUI 启动失败：{err}", "Failed to start the GUI: {err}"),
    ("工作区初始化失败：{err}", "Failed to initialize workspace: {err}"),
    ("终端界面运行异常：{err}", "Terminal UI error: {err}"),
    ("错误：当前标准输入/输出不是交互式终端（TTY）。", "Error: standard input/output is not an interactive terminal (TTY)."),
    ("请在真实终端中运行 sldataapi-studio-tui，或使用 --check 执行无头自检。", "Run Setting in a real terminal, or use --check for a headless self-check."),
    // TUI top bar and panes
    (" [演示·不写盘] ", " [Demo - no disk writes] "),
    (" [本地目录] ", " [Local directory] "),
    ("内存虚拟工作区", "In-memory virtual workspace"),
    ("自动探测：", "Auto-detected: "),
    ("未保存修改：{modified} ", "Unsaved changes: {modified} "),
    (" 1 导航 ", " 1 Navigation "),
    (" 过滤配置项（输入中 · Enter 确认 / Esc 清空） ", " Filter settings (typing - Enter confirm / Esc clear) "),
    (" 当前过滤（/ 编辑 / Esc 清空） ", " Current filter (/ edit / Esc clear) "),
    (" 2 {nav_label}（{} 项） ", " 2 {nav_label} ({} items) "),
    ("没有匹配当前过滤条件的配置项（按 Esc 清空过滤）。", "No settings match the current filter (press Esc to clear)."),
    ("当前分组暂无 YAML 配置项。", "This section has no YAML settings."),
    (" 配置项详情 ", " Setting details "),
    ("未选中配置项。", "No setting selected."),
    (" [需重启]", " [Restart]"),
    (" [危险]", " [Danger]"),
    (" [仅15.0]", " [15.0 only]"),
    (" [旧配置项]", " [Legacy]"),
    ("类型: {}", "Type: {}"),
    ("默认: {default_str}", "Default: {default_str}"),
    ("当前: {curr_str}", "Current: {curr_str}"),
    ("范围: {min}..={max}", "Range: {min}..={max}"),
    ("最小: {min}", "Min: {min}"),
    ("最大: {max}", "Max: {max}"),
    ("可选: {}", "Options: {}"),
    ("约 {}", "about {}"),
    ("提示：{note}", "Note: {note}"),
    ("绑定提示：{binding}", "Binding note: {binding}"),
    ("DisplayKit 无 YAML 配置键（0 项）", "DisplayKit has no YAML keys (0 items)"),
    ("状态：已安装/模拟加载", "Status: installed / simulated"),
    ("状态：未安装", "Status: not installed"),
    (" 2 DisplayKit · 屏幕显示扩展 ", " 2 DisplayKit - Screen HUD "),
    ("内置常量名", "Constant"),
    ("用途说明", "Purpose"),
    (" 内置常量表（{} 项，只读） ", " Built-in constants ({} items, read-only) "),
    (" 常量详情 ", " Constant details "),
    ("DisplayKit 由代码内置常量控制，无需修改 config.yml。", "DisplayKit is controlled by built-in constants; config.yml does not need changes."),
    (" 过滤端点（输入中 · Enter 确认 / Esc 清空） ", " Filter endpoints (typing - Enter confirm / Esc clear) "),
    (" 2 端点配置（{} 项） ", " 2 Endpoints ({} items) "),
    ("没有匹配当前过滤条件的端点（按 Esc 清空过滤）。", "No endpoints match the current filter (press Esc to clear)."),
    (" 端点详情 ", " Endpoint details "),
    ("未选中端点。", "No endpoint selected."),
    ("地址: ", "Address: "),
    ("权限: ", "Auth: "),
    ("ACL 键: ", "ACL key: "),
    ("  |  全局开关: {cat_label}  |  值班模板(duty): {duty_label}", "  |  Global switch: {cat_label}  |  Duty template (duty): {duty_label}"),
    ("关联开关: ", "Linked switch: "),
    ("操作: Enter 切换开关 | Space 切换值班模板(禁止/只读/允许) | R 还原当前端点", "Keys: Enter toggle switch | Space cycle duty template (deny/read/allow) | R reset endpoint"),
    (" 2 模块管理 ({}) · Enter 拉取 / Space 演示 ", " 2 Modules ({}) - Enter download / Space demo "),
    ("仓内", "in-repo"),
    ("独立", "standalone"),
    ("[已装] ", "[installed] "),
    ("[未装] ", "[missing] "),
    (" [须配核心]", " [needs core]"),
    (" 模块详情与校验状态 ", " Module details & verification "),
    ("无模块数据", "No module data"),
    ("! 绑定警示：{binding}", "! Binding warning: {binding}"),
    ("仓库: ", "Repository: "),
    ("  |  配置: ", "  |  Config: "),
    ("状态: ", "Status: "),
    ("{}（版本提示: {ver}）", "{} (version hint: {ver})"),
    ("尚未校验", "not verified yet"),
    ("最近 SHA-256: ", "Last SHA-256: "),
    (" 2 备份与回滚（{} 份） · Enter 恢复到工作区 ", " 2 Backups & Rollback ({}) - Enter restore "),
    ("暂无 .bak 快照。", "No .bak snapshots yet."),
    ("修改任意配置并按 S / W 保存后，会自动在此生成备份快照。", "Change any setting and press S / W to save; a backup snapshot then appears here."),
    ("[内存]", "[memory]"),
    ("[磁盘]", "[disk]"),
    (" 快照详情与 YAML 预览 ", " Snapshot details & YAML preview "),
    ("文件: ", "File: "),
    ("  |  归属: {}  |  大小: {}", "  |  Belongs to: {}  |  Size: {}"),
    ("按 Enter 将该快照恢复至当前工作区（需按 S / W 确认写盘）。", "Press Enter to restore this snapshot into the workspace (press S / W to write it to disk)."),
    ("未选中备份快照。", "No backup snapshot selected."),
    ("当前文件与基线一致，无未保存变更。", "The current file matches the baseline; no unsaved changes."),
    ("提示：按 D 切换为完整 YAML 预览。", "Tip: press D to switch to the full YAML preview."),
    (" 运行日志（{} 条） ", " Activity log ({} entries) "),
    (" [弹窗编辑] Enter 确认并关闭 | Esc 取消 | ←→ 移动光标 | Backspace 删除 ", " [Edit dialog] Enter confirm & close | Esc cancel | Left/Right move cursor | Backspace delete "),
    (" [过滤输入] 输入中文名/键名/说明实时筛选 | Enter 确认 | Esc 清空并退出 ", " [Filter input] Type name/key/description to filter | Enter confirm | Esc clear & exit "),
    (" ↑↓/jk 移动 | Tab/←→ 切窗格 | Enter/Space 编辑 | R 还原 | I 安装态 | M 拉取校验 | W 保存 | D Diff/YAML | / 过滤 | q 退出", " Up/Down/jk move | Tab/Left/Right panes | Enter/Space edit | R reset | I install state | M download | W save | D Diff/YAML | / filter | L language | q quit"),
    (" 编辑配置：{} ", " Edit setting: {} "),
    ("键名: ", "Key: "),
    ("错误：{err}", "Error: {err}"),
    (" 确认保存并关闭   ", " Confirm & close   "),
    (" 取消", " Cancel"),
    // TUI app messages
    ("请输入有效的整数", "Enter a valid integer"),
    ("请输入有效的小数或数字", "Enter a valid number"),
    ("数值不能小于最小值 {min}", "Value must not be below the minimum {min}"),
    ("数值不能大于最大值 {max}", "Value must not exceed the maximum {max}"),
    ("当前字段类型不使用文本弹窗编辑", "This field type is not edited in the text dialog"),
    ("请输入整数（范围：{min} ..= {max}）", "Enter an integer (range: {min} ..= {max})"),
    ("请输入整数（最小：{min}）", "Enter an integer (min: {min})"),
    ("请输入整数（最大：{max}）", "Enter an integer (max: {max})"),
    ("请输入整数", "Enter an integer"),
    ("请输入数字（范围：{min} ..= {max}）", "Enter a number (range: {min} ..= {max})"),
    ("请输入数字（最小：{min}）", "Enter a number (min: {min})"),
    ("请输入数字（最大：{max}）", "Enter a number (max: {max})"),
    ("请输入数字", "Enter a number"),
    ("多个条目请使用英文逗号（,）分隔；留空表示空列表", "Separate multiple entries with commas (,); leave blank for an empty list"),
    ("敏感配置项（写入 YAML 时保留明文）", "Sensitive setting (stored in plain text in YAML)"),
    ("请输入文本值（留空表示空字符串）", "Enter a text value (blank = empty string)"),
    ("# 无法读取备份：{err}", "# Unable to read backup: {err}"),
    ("已清空过滤条件。", "Filter cleared."),
    ("右侧预览已切换为 {mode_label} 模式。", "Right preview switched to {mode_label} mode."),
    ("已修改 {label} ({file_id}.{field_key}) = {}", "Changed {label} ({file_id}.{field_key}) = {}"),
    ("DisplayKit 无 YAML 配置项，仅展示 8 项内置只读常量。", "DisplayKit has no YAML settings; showing 8 built-in read-only constants."),
    ("切换失败：{err}", "Toggle failed: {err}"),
    ("已切换 {label} ({file_id}.{key}) = {next}", "Switched {label} ({file_id}.{key}) = {next}"),
    ("切换枚举失败：{err}", "Failed to cycle option: {err}"),
    ("已切换 {label} ({file_id}.{key}) = {next_val}", "Switched {label} ({file_id}.{key}) = {next_val}"),
    ("切换端点开关失败：{err}", "Failed to toggle endpoint switch: {err}"),
    ("已切换端点 {} 全局开关为 {}", "Set global switch of endpoint {} to {}"),
    ("切换开关失败：{err}", "Failed to toggle switch: {err}"),
    ("已切换 {file_id}.{key} = {next}", "Switched {file_id}.{key} = {next}"),
    ("当前端点为只读或常驻端点，无独立开关。", "This endpoint is read-only or always on and has no separate switch."),
    ("切换值班模板权限失败：{err}", "Failed to change duty template permission: {err}"),
    ("已切换端点 {} 值班模板权限为「{}」", "Set duty template permission of endpoint {} to \"{}\""),
    ("当前端点未绑定值班模板（duty）权限。", "This endpoint has no duty template (duty) permission."),
    ("还原端点开关失败：{err}", "Failed to reset endpoint switch: {err}"),
    ("还原值班模板权限失败：{err}", "Failed to reset duty template permission: {err}"),
    ("还原开关失败：{err}", "Failed to reset switch: {err}"),
    ("已还原端点 {} ({}) 至基线值。", "Reset endpoint {} ({}) to its baseline value."),
    ("当前端点为只读或常驻端点，无需还原。", "This endpoint is read-only or always on; nothing to reset."),
    ("已还原 {label} ({}.{}) 至基线值。", "Reset {label} ({}.{}) to its baseline value."),
    ("切换安装态失败：{err}", "Failed to toggle install state: {err}"),
    ("当前分组未绑定独立模块，请先切换到模块分组或「模块管理与拉取 (9)」。", "This section is not bound to a module; switch to a module section or \"Modules & Download (9)\" first."),
    ("拉取校验失败：{err}", "Download verification failed: {err}"),
    ("拉取模块 {id} 失败：{err}", "Failed to download module {id}: {err}"),
    ("当前没有可恢复的备份快照。", "There is no backup snapshot to restore."),
    ("恢复备份失败：{err}", "Failed to restore backup: {err}"),
    ("已切换界面语言为 English。", "Switched interface language to English."),
    // TUI navigation
    ("核心分组", "Core Sections"),
    ("DangerZone（须配核心）", "DangerZone (needs core)"),
    ("Replay · 走位回放", "Replay - Movement Replay"),
    ("DisplayKit · 屏幕显示", "DisplayKit - Screen HUD"),
    ("0键", "0 keys"),
    ("WebDav · 录音上传", "WebDav - Recording Upload"),
    ("语音旧配置 (Echo)", "Legacy voice (Echo)"),
    ("命中旧配置 (HitINF)", "Legacy hitbox (HitINF)"),
    ("管理与维护", "Management"),
    // Core workspace
    ("已读取配置：{}", "Loaded config: {}"),
    ("已加载配置 schema（{} 项配置键），当前启用模块：{}/{}。", "Loaded config schema ({} keys); enabled modules: {}/{}."),
    ("已将 apikey ACL 恢复为默认值（保留现有密钥与自定义模板，尚未保存）。", "Reset apikey ACL to defaults (existing keys and custom templates kept, not saved yet)."),
    ("已将 {file_id} 恢复为 schema 默认值（尚未保存）。", "Reset {file_id} to schema defaults (not saved yet)."),
    ("仅演示模式支持手动切换模拟安装状态", "Simulated install state can only be toggled in demo mode"),
    ("演示模式：已模拟安装", "Demo mode: simulated install"),
    ("演示模式：已模拟卸载（相关配置节将不写入）", "Demo mode: simulated uninstall (related sections will not be written)"),
    ("演示模式已{}模块 {module_name}。", "Demo mode {} module {module_name}."),
    ("启用", "enabled"),
    ("停用", "disabled"),
    ("# 渲染失败：{e}\n", "# Render failed: {e}\n"),
    ("演示模式已保存 {} 个配置文件（生成 {} 份内存 .bak 快照，跳过 {} 个未安装模块文件，未写入磁盘）。", "Demo mode saved {} config files ({} in-memory .bak snapshots created, {} files of uninstalled modules skipped, nothing written to disk)."),
    ("未检测到 configs 目录", "configs directory not detected"),
    ("已保存 {} 个配置文件（生成 {} 份磁盘 .bak 备份，跳过 {} 个未安装模块文件）。", "Saved {} config files ({} disk .bak backups created, {} files of uninstalled modules skipped)."),
    ("已从备份 {} 恢复 {} 到当前工作区（尚未保存写盘）。", "Restored {} from backup {} into the workspace (not written to disk yet)."),
    // Core detection
    ("作用域: 演示模式", "Scope: demo mode"),
    ("作用域: global", "Scope: global"),
    ("作用域: {} (回退 global)", "Scope: {} (fallback global)"),
    ("已强制启用演示模式，伪加载全部 9 个模块（不会向磁盘写入配置或插件文件）。", "Demo mode forced; all 9 modules simulated as loaded (no config or plugin files are written to disk)."),
    ("已从自定义目录自动探测到本地 LabAPI 环境", "Detected a local LabAPI environment from the custom directory"),
    ("在指定目录 {} 中未检测到有效的 LabAPI 结构，已启用演示模式伪加载 9 个模块。", "No valid LabAPI layout found in {}; demo mode enabled with all 9 modules simulated."),
    ("已根据程序所在目录定位本地 LabAPI 环境", "Located the local LabAPI environment from the program directory"),
    ("已根据当前工作目录定位本地 LabAPI 环境", "Located the local LabAPI environment from the current working directory"),
    ("已自动探测到本地 LabAPI 目录", "Detected the local LabAPI directory automatically"),
    ("未检测到本地服目录，已启用演示模式伪加载 9 个模块（所有保存均在内存快照中完成，不会写入磁盘）。", "No local server directory found; demo mode enabled with all 9 modules simulated (saves stay in memory snapshots and never touch disk)."),
    ("{}：{}，{}，主插件目录 {}，主配置目录 {}，自动识别版本为 {}（依据：{}）。", "{}: {}, {}, primary plugins directory {}, primary configs directory {}, detected version {} (source: {})."),
    ("未发现 14.x 线索，默认按 15.0 (LabAPI 2.0) 处理", "no 14.x hints found, defaulting to 15.0 (LabAPI 2.0)"),
    // Core modules
    ("演示模式伪加载（可切换模拟安装状态）", "Demo mode simulation (install state can be toggled)"),
    ("已检测到本地模块：{}", "Local module detected: {}"),
    ("未在 {} 中检测到以 {} 开头的 .dll", "No .dll starting with {} found in {}"),
    ("演示模式模拟拉取 {asset_name} 并通过 SHA-256 校验（{}…，未写入磁盘）", "Demo mode simulated download of {asset_name} with SHA-256 check ({}..., nothing written to disk)"),
    ("未检测到插件目录", "plugins directory not detected"),
    ("请求 {api_url} 失败：{e}", "Request to {api_url} failed: {e}"),
    ("解析 GitHub Release JSON 失败：{e}", "Failed to parse GitHub Release JSON: {e}"),
    ("仓库 {} ({}) 中未找到匹配 {} 的 .dll/.zip 资产", "No .dll/.zip asset matching {} found in repository {} ({})"),
    ("校验文件不是有效 UTF-8：{e}", "Checksum file is not valid UTF-8: {e}"),
    ("已下载 {} ({}) 并通过 SHA-256 校验（{short_hash}…），已写入 {}", "Downloaded {} ({}) and verified SHA-256 ({short_hash}...); written to {}"),
    ("已下载 {} ({})，发布页未提供 .sha256 文件，已记录本地摘要（{short_hash}…），已写入 {}", "Downloaded {} ({}); the release has no .sha256 file, local digest recorded ({short_hash}...); written to {}"),
    ("下载 {url} 失败：{e}", "Download of {url} failed: {e}"),
    ("下载资产超过大小上限（{MAX_DOWNLOAD_BYTES} 字节）：{url}", "Downloaded asset exceeds the size limit ({MAX_DOWNLOAD_BYTES} bytes): {url}"),
    // Core endpoints status
    ("已启用", "Enabled"),
    ("已关闭", "Disabled"),
    ("未桥接", "Not bridged"),
    ("目录禁用", "Disabled in catalog"),
    ("缺少依赖", "Missing dependency"),
    ("需 TLS", "Needs TLS"),
    ("模块开关", "Module switch"),
    ("需 WS 模式", "Needs WS mode"),
    ("值班：只读信息（含地图定位只读），不可执行管理命令", "Duty: read-only info (including map location), no admin commands"),
    ("管理：控制面全开（不含 /get_sl_data，数据口仍用 verify_token）", "Admin: full control plane (excluding /get_sl_data, which still uses verify_token)"),
    ("EchoExpress 已桥接且目录允许", "EchoExpress is bridged and allowed by the catalog"),
    ("EchoExpress 已桥接到 SLDataAPI", "EchoExpress is bridged to SLDataAPI"),
    ("EchoExpress 未启用 sl_data_api_bridge_enabled", "EchoExpress has sl_data_api_bridge_enabled disabled"),
    ("控制面已开启，任意已鉴权 API Key 可调用（免 ACL）", "Control plane is on; any authenticated API Key may call (no ACL required)"),
    ("DangerZone 已加载且控制面已开启，任意已鉴权 API Key 可查询（免 ACL 与危险区门控）", "DangerZone is loaded and control plane is on; any authenticated API Key may query (no ACL or Danger Zone gate required)"),
    ("hitbox_stats_enabled 为 false", "hitbox_stats_enabled is false"),
    ("HitINF 未启用 sl_data_api_bridge_enabled", "HitINF has sl_data_api_bridge_enabled disabled"),
    ("HitINF 已桥接到 SLDataAPI", "HitINF is bridged to SLDataAPI"),
    ("control_enabled 为 false", "control_enabled is false"),
    ("endpoint_catalog[\"/control/adapted/\"] 为 false", "endpoint_catalog[\"/control/adapted/\"] is false"),
    ("控制面与 /control/adapted/ 均已允许", "Control plane and /control/adapted/ are both allowed"),
    ("round_replay 为 false", "round_replay is false"),
    ("读取回放端点需要同时安装 DangerZone 模块", "Reading replay endpoints also requires the DangerZone module"),
    ("需同时开启 danger_zone_enabled 和 danger_replays_enabled", "Requires both danger_zone_enabled and danger_replays_enabled"),
    ("危险区要求原生 TLS（tls_mode 不能为 off）", "Danger zone requires native TLS (tls_mode must not be off)"),
    ("仅限 root API Key 且通过 TLS 访问", "Root API Key over TLS only"),
    ("danger_zone_enabled 为 false", "danger_zone_enabled is false"),
    ("{key_name} 为 false", "{key_name} is false"),
    ("echo.voice_enabled 为 false", "echo.voice_enabled is false"),
    ("EchoExpress 独立语音服务端口已开启", "EchoExpress standalone voice service port is open"),
    ("HitINF 命中统计接口已开启", "HitINF hitbox statistics API is enabled"),
    ("endpoint_catalog 中已禁用该端点", "Endpoint disabled in endpoint_catalog"),
    ("当前 control_transport 为 {control_transport}，切换为 ws 后可用", "control_transport is currently {control_transport}; available after switching to ws"),
    ("控制面已开启且目录允许（仍受 API Key 权限控制）", "Control plane is on and allowed by the catalog (still subject to API Key permissions)"),
    // Errors
    ("期望 YAML 顶层为键值映射，实际为 {:?}", "Expected a YAML mapping at the top level, got {:?}"),
    ("期望 apikey.config 顶层为键值映射，实际为 {:?}", "Expected a mapping at the top level of apikey.config, got {:?}"),
    ("配置 schema 解析失败：{0}", "Failed to parse config schema: {0}"),
    ("文件读写失败：{0}", "File I/O failed: {0}"),
    ("YAML 解析失败：{0}", "Failed to parse YAML: {0}"),
    ("未知配置文件标识：{0}", "Unknown config file id: {0}"),
    ("文件 {file_id} 中不存在配置键：{key}", "Config key {key} does not exist in file {file_id}"),
    ("未知模块标识：{0}", "Unknown module id: {0}"),
    ("配置键 {file_id}.{key} 的值类型不匹配，期望：{expected}", "Value type mismatch for {file_id}.{key}, expected: {expected}"),
    ("SHA-256 校验失败：期望 {expected}，实际 {actual}", "SHA-256 verification failed: expected {expected}, got {actual}"),
    ("网络请求失败：{0}", "Network request failed: {0}"),
    ("未找到匹配的发布资产：{0}", "No matching release asset found: {0}"),
    ("未找到指定的备份快照：{0}", "Backup snapshot not found: {0}"),
    ("当前模式不允许执行此操作：{0}", "Operation not allowed in the current mode: {0}"),
];

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_and_template_translation() {
        assert_eq!(loc(UiLang::En, "重新探测"), "Rescan");
        assert_eq!(loc(UiLang::Zh, "重新探测"), "重新探测");
        assert_eq!(loc(UiLang::En, "已探测: SCP:SL 15.0"), "Detected: SCP:SL 15.0");
        assert_eq!(loc(UiLang::En, "未保存: 3"), "Unsaved: 3");
        assert_eq!(loc(UiLang::En, "作用域: 7777 (回退 global)"), "Scope: 7777 (fallback global)");
    }

    #[test]
    fn metadata_tables_cover_schema() {
        let schema = crate::schema::StudioSchema::load_embedded().expect("schema");
        assert_eq!(data::FIELD_EN.len(), schema.total_field_count());
        assert_eq!(data::FIELD_EN.len(), 113);
        assert_eq!(data::MODULE_EN.len(), schema.modules.len());
        assert_eq!(section_title(UiLang::En, "sldata", "基础与日志"), "Basics & Logging");

        for file in &schema.files {
            for sec in &file.sections {
                assert!(
                    data::SECTION_EN
                        .iter()
                        .any(|(f, z, _)| *f == file.id && *z == sec.title),
                    "missing SECTION_EN for {}.{}",
                    file.id,
                    sec.title
                );
                for field in &sec.fields {
                    assert!(
                        data::FIELD_EN
                            .iter()
                            .any(|(f, k, _, _)| *f == file.id && *k == field.key),
                        "missing FIELD_EN for {}.{}",
                        file.id,
                        field.key
                    );
                }
            }
        }

        for ep in crate::endpoints::endpoint_catalog() {
            assert!(
                data::ROUTE_EN.iter().any(|(id, _, _)| *id == ep.id),
                "missing ROUTE_EN for endpoint {}",
                ep.id
            );
            assert!(
                data::AUTH_NOTE_EN.iter().any(|(zh, _)| *zh == ep.auth_note),
                "missing AUTH_NOTE_EN for {}",
                ep.auth_note
            );
        }
    }

    #[test]
    fn lang_codes() {
        assert_eq!(parse_lang_code("zh-CN"), Some(UiLang::Zh));
        assert_eq!(parse_lang_code("en"), Some(UiLang::En));
        assert_eq!(parse_lang_code("fr"), None);
    }
}


