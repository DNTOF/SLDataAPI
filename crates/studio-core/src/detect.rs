//! Read-only auto-detection for LabAPI directories and SCP:SL game version.
//!
//! This module intentionally exposes no API to manually override the detected game version.

use std::fs;
use std::path::{Path, PathBuf};

use serde::{Deserialize, Serialize};

/// Canonical label for SCP:SL 15.0 (LabAPI 2.0).
pub const VERSION_15_LABEL: &str = "SCP:SL 15.0 (LabAPI 2.0)";
/// Canonical label for SCP:SL 14.x.
pub const VERSION_14_LABEL: &str = "SCP:SL 14.x";

const VERSION_MARKER_FILES: [&str; 3] = ["labapi_version.txt", "version.txt", ".labapi-version"];
const MAX_PROBE_FILE_BYTES: u64 = 512 * 1024;

/// Read-only result of scanning the host environment for a LabAPI installation.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DetectedEnv {
    pub labapi_root: Option<PathBuf>,
    /// Always `LabAPI/plugins/global` when a local LabAPI directory is found (kept for compatibility).
    pub plugins_global_dir: Option<PathBuf>,
    /// Primary configuration directory: `LabAPI/configs/<server_scope>`.
    pub configs_dir: Option<PathBuf>,
    /// Locked server scope, e.g. `"7777"` or `"global"`.
    pub server_scope: String,
    /// Primary plugin directory: `LabAPI/plugins/<server_scope>`.
    pub plugins_dir: Option<PathBuf>,
    /// `LabAPI/plugins/global` when `server_scope` is not `global`.
    pub plugins_fallback_dir: Option<PathBuf>,
    /// `LabAPI/configs/global` when `server_scope` is not `global`.
    pub configs_fallback_dir: Option<PathBuf>,
    pub game_version: String,
    pub is_15: bool,
    pub local_found: bool,
    pub demo_mode: bool,
    pub detect_note: String,
}

impl DetectedEnv {
    fn demo(note: String) -> Self {
        Self {
            labapi_root: None,
            plugins_global_dir: None,
            configs_dir: None,
            server_scope: "demo".to_string(),
            plugins_dir: None,
            plugins_fallback_dir: None,
            configs_fallback_dir: None,
            game_version: VERSION_15_LABEL.to_string(),
            is_15: true,
            local_found: false,
            demo_mode: true,
            detect_note: note,
        }
    }

    /// Human readable scope label, e.g. `作用域: 7777 (回退 global)` or `作用域: global`.
    pub fn scope_label(&self) -> String {
        if self.demo_mode {
            return "作用域: 演示模式".to_string();
        }
        if self.server_scope.eq_ignore_ascii_case("global") {
            "作用域: global".to_string()
        } else {
            format!("作用域: {} (回退 global)", self.server_scope)
        }
    }

    /// Plugin directories to scan, primary port directory first, then `plugins/global`.
    pub fn plugin_scan_dirs(&self) -> Vec<PathBuf> {
        let mut dirs = Vec::new();
        for d in [self.plugins_dir.as_ref(), self.plugins_fallback_dir.as_ref()]
            .into_iter()
            .flatten()
        {
            if !dirs.contains(d) {
                dirs.push(d.clone());
            }
        }
        if dirs.is_empty() {
            if let Some(g) = self.plugins_global_dir.as_ref() {
                dirs.push(g.clone());
            }
        }
        dirs
    }

    /// Configuration directories to read from, primary first, then `configs/global`.
    pub fn config_read_dirs(&self) -> Vec<PathBuf> {
        let mut dirs = Vec::new();
        for d in [self.configs_dir.as_ref(), self.configs_fallback_dir.as_ref()]
            .into_iter()
            .flatten()
        {
            if !dirs.contains(d) {
                dirs.push(d.clone());
            }
        }
        dirs
    }
}

/// Automatically detects the LabAPI directory layout, server scope and game version.
///
/// Priority:
/// 1. Explicit `--dir <PATH>` (may point at `LabAPI`, `configs/<port>`, `configs/<port>/SLDataAPI`,
///    `plugins/<port>` ...). A port named by the path itself is locked directly.
/// 2. Directory of the running executable, then the current working directory (e.g. the exe was
///    placed into `LabAPI/configs/7777/SLDataAPI/`).
/// 3. Platform default LabAPI directories, choosing the port directory that holds `SLDataAPI.dll`
///    (or `configs/<port>/SLDataAPI`) before falling back to `global`.
///
/// The game version is always read-only; this module exposes no manual version override.
/// Never modifies any file on disk.
pub fn auto_detect(custom_dir: Option<&Path>, force_demo: bool) -> DetectedEnv {
    if force_demo {
        return DetectedEnv::demo(
            "已强制启用演示模式，伪加载全部 9 个模块（不会向磁盘写入配置或插件文件）。".to_string(),
        );
    }

    if let Some(custom) = custom_dir {
        if let Some((root, scope)) = locate_labapi(custom) {
            return build_detected_env(&root, scope, "已从自定义目录自动探测到本地 LabAPI 环境");
        }
        return DetectedEnv::demo(format!(
            "在指定目录 {} 中未检测到有效的 LabAPI 结构，已启用演示模式伪加载 9 个模块。",
            custom.display()
        ));
    }

    let mut starts: Vec<(PathBuf, &str)> = Vec::new();
    if let Ok(exe) = std::env::current_exe() {
        if let Some(parent) = exe.parent() {
            starts.push((parent.to_path_buf(), "已根据程序所在目录定位本地 LabAPI 环境"));
        }
    }
    if let Ok(cwd) = std::env::current_dir() {
        starts.push((cwd, "已根据当前工作目录定位本地 LabAPI 环境"));
    }
    for (start, note) in starts {
        if let Some((root, scope)) = locate_labapi(&start) {
            return build_detected_env(&root, scope, note);
        }
    }

    for candidate in platform_default_paths() {
        if let Some((root, scope)) = locate_labapi(&candidate) {
            return build_detected_env(&root, scope, "已自动探测到本地 LabAPI 目录");
        }
    }

    DetectedEnv::demo(
        "未检测到本地服目录，已启用演示模式伪加载 9 个模块（所有保存均在内存快照中完成，不会写入磁盘）。"
            .to_string(),
    )
}

#[derive(Debug)]
struct ResolvedPaths {
    labapi_root: PathBuf,
    server_scope: String,
    plugins_dir: PathBuf,
    plugins_fallback_dir: Option<PathBuf>,
    plugins_global_dir: PathBuf,
    configs_dir: PathBuf,
    configs_fallback_dir: Option<PathBuf>,
}

fn platform_default_paths() -> Vec<PathBuf> {
    let mut paths = Vec::new();

    #[cfg(target_os = "windows")]
    {
        if let Some(appdata) = std::env::var_os("APPDATA") {
            paths.push(
                PathBuf::from(appdata)
                    .join("SCP Secret Laboratory")
                    .join("LabAPI"),
            );
        }
        if let Some(config_dir) = dirs::config_dir() {
            let candidate = config_dir.join("SCP Secret Laboratory").join("LabAPI");
            if !paths.contains(&candidate) {
                paths.push(candidate);
            }
        }
    }

    #[cfg(not(target_os = "windows"))]
    {
        if let Some(config_dir) = dirs::config_dir() {
            paths.push(config_dir.join("SCP Secret Laboratory").join("LabAPI"));
        }
        if let Some(data_local) = dirs::data_local_dir() {
            let candidate = data_local.join("SCP Secret Laboratory").join("LabAPI");
            if !paths.contains(&candidate) {
                paths.push(candidate);
            }
        }
        if let Some(home) = std::env::var_os("HOME") {
            let home_path = PathBuf::from(home);
            let cfg = home_path
                .join(".config")
                .join("SCP Secret Laboratory")
                .join("LabAPI");
            if !paths.contains(&cfg) {
                paths.push(cfg);
            }
            let local = home_path
                .join(".local")
                .join("share")
                .join("SCP Secret Laboratory")
                .join("LabAPI");
            if !paths.contains(&local) {
                paths.push(local);
            }
        }
    }

    paths
}

fn name_of(path: &Path) -> String {
    path.file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("")
        .to_string()
}

fn is_named(path: &Path, name: &str) -> bool {
    name_of(path).eq_ignore_ascii_case(name)
}

/// Locates the LabAPI root for `input` (the path itself or any ancestor), and, when `input`
/// lies inside `LabAPI/configs/<scope>` or `LabAPI/plugins/<scope>`, the scope named by the path.
fn locate_labapi(input: &Path) -> Option<(PathBuf, Option<String>)> {
    let start: PathBuf = if input.is_file() {
        input.parent()?.to_path_buf()
    } else {
        input.to_path_buf()
    };
    if !start.is_dir() {
        return None;
    }

    let mut chain: Vec<PathBuf> = Vec::new();
    let mut cur = start.clone();
    loop {
        chain.push(cur.clone());
        match cur.parent() {
            Some(p) if p != cur => cur = p.to_path_buf(),
            _ => break,
        }
    }

    for (idx, dir) in chain.iter().enumerate() {
        if looks_like_labapi(dir) {
            let scope = if idx >= 2 {
                let container = &chain[idx - 1];
                if is_named(container, "configs") || is_named(container, "plugins") {
                    Some(name_of(&chain[idx - 2]))
                } else {
                    None
                }
            } else if idx == 1 && (is_named(&chain[0], "configs") || is_named(&chain[0], "plugins")) {
                None
            } else {
                None
            };
            let scope = scope.filter(|s| !s.is_empty());
            return Some((dir.clone(), scope));
        }

        if idx == 0 {
            let direct = dir.join("LabAPI");
            if direct.is_dir() && looks_like_labapi(&direct) {
                return Some((direct, None));
            }
            let nested = dir.join("SCP Secret Laboratory").join("LabAPI");
            if nested.is_dir() && looks_like_labapi(&nested) {
                return Some((nested, None));
            }
        }
    }
    None
}

fn looks_like_labapi(dir: &Path) -> bool {
    if !dir.is_dir() {
        return false;
    }
    if is_named(dir, "LabAPI") || is_labapi_root(dir) {
        return true;
    }
    false
}

fn list_scope_dirs(base: &Path) -> Vec<String> {
    let mut names: Vec<String> = match fs::read_dir(base) {
        Ok(entries) => entries
            .filter_map(Result::ok)
            .filter(|e| e.path().is_dir())
            .filter_map(|e| e.file_name().into_string().ok())
            .filter(|n| !n.eq_ignore_ascii_case("global") && !n.eq_ignore_ascii_case("modules"))
            .collect(),
        Err(_) => Vec::new(),
    };
    names.sort_by(|a, b| {
        let an = !a.is_empty() && a.chars().all(|c| c.is_ascii_digit());
        let bn = !b.is_empty() && b.chars().all(|c| c.is_ascii_digit());
        bn.cmp(&an).then_with(|| a.cmp(b))
    });
    names
}

fn is_core_dll_name(name: &str) -> bool {
    let lower = name.to_ascii_lowercase();
    if !lower.ends_with(".dll") || !lower.starts_with("sldataapi") {
        return false;
    }
    if lower.starts_with("sldataapi.module") {
        return false;
    }
    let rest = &lower["sldataapi".len()..];
    rest == ".dll" || rest.starts_with('-') || rest.starts_with('_')
}

/// True when `plugins/<scope>` (or its `modules/` sub directory) contains the SLDataAPI core DLL.
pub fn scope_has_core_dll(plugins_scope_dir: &Path) -> bool {
    for dir in [plugins_scope_dir.to_path_buf(), plugins_scope_dir.join("modules")] {
        let Ok(entries) = fs::read_dir(&dir) else {
            continue;
        };
        for entry in entries.filter_map(Result::ok) {
            if entry.path().is_file() {
                if let Some(name) = entry.file_name().to_str() {
                    if is_core_dll_name(name) {
                        return true;
                    }
                }
            }
        }
    }
    false
}

/// Chooses the server scope for a LabAPI root: port directory holding SLDataAPI first,
/// then `configs/<port>/SLDataAPI`, and finally `global`.
pub fn choose_server_scope(root: &Path) -> String {
    let plugins = root.join("plugins");
    for scope in list_scope_dirs(&plugins) {
        if scope_has_core_dll(&plugins.join(&scope)) {
            return scope;
        }
    }

    let configs = root.join("configs");
    let mut config_scopes = list_scope_dirs(&configs);
    for scope in list_scope_dirs(&plugins) {
        if !config_scopes.contains(&scope) {
            config_scopes.push(scope);
        }
    }
    config_scopes.sort_by(|a, b| {
        let an = !a.is_empty() && a.chars().all(|c| c.is_ascii_digit());
        let bn = !b.is_empty() && b.chars().all(|c| c.is_ascii_digit());
        bn.cmp(&an).then_with(|| a.cmp(b))
    });
    for scope in config_scopes {
        if configs.join(&scope).join("SLDataAPI").is_dir() {
            return scope;
        }
    }

    "global".to_string()
}

fn resolve_scope(root: &Path, explicit: Option<String>) -> ResolvedPaths {
    let server_scope = explicit.unwrap_or_else(|| choose_server_scope(root));
    let is_global = server_scope.eq_ignore_ascii_case("global");
    let plugins_global_dir = root.join("plugins").join("global");
    let configs_global_dir = root.join("configs").join("global");
    ResolvedPaths {
        labapi_root: root.to_path_buf(),
        plugins_dir: root.join("plugins").join(&server_scope),
        plugins_fallback_dir: if is_global { None } else { Some(plugins_global_dir.clone()) },
        plugins_global_dir,
        configs_dir: root.join("configs").join(&server_scope),
        configs_fallback_dir: if is_global { None } else { Some(configs_global_dir) },
        server_scope,
    }
}

fn is_labapi_root(dir: &Path) -> bool {
    let plugins = dir.join("plugins");
    let configs = dir.join("configs");
    if plugins.is_dir() || configs.is_dir() {
        return true;
    }
    VERSION_MARKER_FILES.iter().any(|m| dir.join(m).is_file())
}

fn build_detected_env(root: &Path, explicit_scope: Option<String>, prefix_note: &str) -> DetectedEnv {
    let resolved = resolve_scope(root, explicit_scope);
    let (is_15, reason) = detect_game_version(&resolved);
    let game_version = if is_15 {
        VERSION_15_LABEL.to_string()
    } else {
        VERSION_14_LABEL.to_string()
    };

    let scope_text = if resolved.server_scope.eq_ignore_ascii_case("global") {
        "作用域: global".to_string()
    } else {
        format!("作用域: {} (回退 global)", resolved.server_scope)
    };

    let detect_note = format!(
        "{prefix_note}：{}，{}，主插件目录 {}，主配置目录 {}，自动识别版本为 {}（依据：{}）。",
        resolved.labapi_root.display(),
        scope_text,
        resolved.plugins_dir.display(),
        resolved.configs_dir.display(),
        game_version,
        reason
    );

    DetectedEnv {
        labapi_root: Some(resolved.labapi_root),
        plugins_global_dir: Some(resolved.plugins_global_dir),
        configs_dir: Some(resolved.configs_dir),
        server_scope: resolved.server_scope,
        plugins_dir: Some(resolved.plugins_dir),
        plugins_fallback_dir: resolved.plugins_fallback_dir,
        configs_fallback_dir: resolved.configs_fallback_dir,
        game_version,
        is_15,
        local_found: true,
        demo_mode: false,
        detect_note,
    }
}

fn detect_game_version(paths: &ResolvedPaths) -> (bool, String) {
    // Priority 1: Explicit version marker files in LabAPI root or configs dirs.
    let mut marker_dirs = vec![paths.labapi_root.clone(), paths.configs_dir.clone()];
    if let Some(f) = &paths.configs_fallback_dir {
        marker_dirs.push(f.clone());
    }
    for dir in &marker_dirs {
        for marker in VERSION_MARKER_FILES {
            let path = dir.join(marker);
            if let Some(content) = read_small_text(&path) {
                if let Some(is_15) = classify_version_token(&content) {
                    return (is_15, format!("版本标记文件 {marker}"));
                }
            }
        }
    }

    // Priority 2: DLL filename clues in the port plugin directory first, then plugins/global.
    let mut plugin_dirs = vec![paths.plugins_dir.clone(), paths.plugins_dir.join("modules")];
    if let Some(f) = &paths.plugins_fallback_dir {
        plugin_dirs.push(f.clone());
        plugin_dirs.push(f.join("modules"));
    }
    let mut saw_15_dll = None;
    let mut saw_14_dll = None;
    for dir in plugin_dirs {
        if let Ok(entries) = fs::read_dir(&dir) {
            let mut names: Vec<String> = entries
                .filter_map(Result::ok)
                .filter_map(|e| e.file_name().into_string().ok())
                .collect();
            names.sort();
            for name in names {
                if !name.to_ascii_lowercase().ends_with(".dll") {
                    continue;
                }
                match classify_version_token(&name) {
                    Some(true) => {
                        if saw_15_dll.is_none() {
                            saw_15_dll = Some(name);
                        }
                    }
                    Some(false) => {
                        if saw_14_dll.is_none() {
                            saw_14_dll = Some(name);
                        }
                    }
                    None => {}
                }
            }
        }
    }

    if let Some(dll) = saw_14_dll {
        if saw_15_dll.is_none() {
            return (false, format!("插件文件名 {dll}"));
        }
    }
    if let Some(dll) = saw_15_dll {
        return (true, format!("插件文件名 {dll}"));
    }

    // Priority 3: Config file clues in the port configs directory first, then configs/global.
    let mut cfg_dirs = vec![paths.configs_dir.clone()];
    if let Some(f) = &paths.configs_fallback_dir {
        cfg_dirs.push(f.clone());
    }
    for cfg_dir in cfg_dirs {
        for rel in ["SLDataAPI/config.yml", "HitINF/config.yml"] {
            let cfg_path = cfg_dir.join(rel);
            if let Some(content) = read_small_text(&cfg_path) {
                let lower = content.to_ascii_lowercase();
                if lower.contains("scp:sl 14")
                    || lower.contains("sl14")
                    || lower.contains("labapi 1.")
                    || lower.contains("labapi1")
                    || lower.contains("14.x")
                {
                    return (false, format!("配置文件特征 {rel}"));
                }
                if lower.contains("hitbox_fine_use_hitreg_event")
                    || lower.contains("fine_event_pair_window_ms")
                    || lower.contains("labapi 2.")
                    || lower.contains("scp:sl 15")
                {
                    return (true, format!("配置文件特征 {rel}"));
                }
            }
        }
    }

    // Default when no 14.x clue exists.
    (true, "未发现 14.x 线索，默认按 15.0 (LabAPI 2.0) 处理".to_string())
}

fn read_small_text(path: &Path) -> Option<String> {
    let meta = fs::metadata(path).ok()?;
    if !meta.is_file() || meta.len() > MAX_PROBE_FILE_BYTES {
        return None;
    }
    fs::read_to_string(path).ok()
}

fn classify_version_token(text: &str) -> Option<bool> {
    let lower = text.to_ascii_lowercase();
    let is_15 = lower.contains("15.0")
        || lower.contains("sl15")
        || lower.contains("15x")
        || lower.contains("15.x")
        || lower.contains("labapi2")
        || lower.contains("labapi-2")
        || lower.contains("labapi 2");
    let is_14 = lower.contains("14.")
        || lower.contains("14x")
        || lower.contains("14.x")
        || lower.contains("sl14")
        || lower.contains("labapi1")
        || lower.contains("labapi-1")
        || lower.contains("labapi 1");

    match (is_15, is_14) {
        (true, false) => Some(true),
        (false, true) => Some(false),
        _ => None,
    }
}


#[cfg(test)]
mod tests {
    use super::*;
    use std::time::{SystemTime, UNIX_EPOCH};

    struct TempDir(PathBuf);

    impl TempDir {
        fn new(prefix: &str) -> Self {
            let nanos = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .expect("clock")
                .as_nanos();
            let dir = std::env::temp_dir().join(format!(
                "studio-core-detect-{prefix}-{}-{nanos}",
                std::process::id()
            ));
            fs::create_dir_all(&dir).expect("create temp dir");
            Self(dir)
        }

        fn path(&self) -> &Path {
            &self.0
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn force_demo_and_missing_dir_enter_demo_mode() {
        let env = auto_detect(None, true);
        assert!(env.demo_mode);
        assert!(!env.local_found);
        assert!(env.is_15);
        assert_eq!(env.game_version, VERSION_15_LABEL);
        assert!(env.detect_note.contains("演示模式"));

        let missing = PathBuf::from("/nonexistent-labapi-path-for-studio-core-test-99999");
        let env2 = auto_detect(Some(&missing), false);
        assert!(env2.demo_mode);
        assert!(!env2.local_found);
        assert_eq!(env2.game_version, VERSION_15_LABEL);
    }

    #[test]
    fn detects_14x_from_dll_filename() {
        let tmp = TempDir::new("14x");
        let plugins = tmp.path().join("plugins").join("global");
        let configs = tmp.path().join("configs").join("global").join("SLDataAPI");
        fs::create_dir_all(&plugins).unwrap();
        fs::create_dir_all(&configs).unwrap();
        fs::write(plugins.join("SLDataAPI-14.x.dll"), b"stub").unwrap();

        let env = auto_detect(Some(tmp.path()), false);
        assert!(env.local_found);
        assert!(!env.demo_mode);
        assert!(!env.is_15);
        assert_eq!(env.game_version, VERSION_14_LABEL);
        assert_eq!(env.labapi_root.as_deref(), Some(tmp.path()));
    }

    #[test]
    fn detects_15_from_dll_and_default_fallback() {
        let tmp = TempDir::new("15");
        let plugins = tmp.path().join("plugins").join("global");
        let configs = tmp.path().join("configs").join("global");
        fs::create_dir_all(&plugins).unwrap();
        fs::create_dir_all(&configs).unwrap();
        fs::write(plugins.join("SLDataAPI-15.0.dll"), b"stub").unwrap();

        let env = auto_detect(Some(tmp.path()), false);
        assert!(env.local_found);
        assert!(!env.demo_mode);
        assert!(env.is_15);
        assert_eq!(env.game_version, VERSION_15_LABEL);

        // Without any version clues, default should remain SCP:SL 15.0 (LabAPI 2.0).
        fs::remove_file(plugins.join("SLDataAPI-15.0.dll")).unwrap();
        let env_default = auto_detect(Some(tmp.path()), false);
        assert!(env_default.local_found);
        assert!(env_default.is_15);
        assert_eq!(env_default.game_version, VERSION_15_LABEL);
    }

    #[test]
    fn resolves_parent_and_configs_subdirectories() {
        let tmp = TempDir::new("parent");
        let root = tmp.path().join("LabAPI");
        let configs_port = root.join("configs").join("7777");
        fs::create_dir_all(configs_port.join("SLDataAPI")).unwrap();
        fs::create_dir_all(root.join("plugins").join("global")).unwrap();

        let from_parent = auto_detect(Some(tmp.path()), false);
        assert!(from_parent.local_found);
        assert_eq!(from_parent.labapi_root.as_deref(), Some(root.as_path()));
        assert_eq!(from_parent.configs_dir.as_deref(), Some(configs_port.as_path()));

        let from_configs = auto_detect(Some(&root.join("configs")), false);
        assert!(from_configs.local_found);
        assert_eq!(from_configs.labapi_root.as_deref(), Some(root.as_path()));
        assert_eq!(from_configs.configs_dir.as_deref(), Some(configs_port.as_path()));
    }

    fn touch(path: PathBuf) {
        fs::create_dir_all(path.parent().unwrap()).unwrap();
        fs::write(path, b"stub").unwrap();
    }

    #[test]
    fn port_dir_with_core_and_modules_locks_7777_and_detects_all_nine() {
        let tmp = TempDir::new("port7777");
        let root = tmp.path();
        let p7777 = root.join("plugins").join("7777");
        fs::create_dir_all(root.join("plugins").join("global")).unwrap();
        fs::create_dir_all(root.join("configs").join("global")).unwrap();
        touch(p7777.join("SLDataAPI.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.DangerZone.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.Replay.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.DisplayKit.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.WebDav.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.Map.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.SlPlayer.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.Reports.dll"));
        touch(p7777.join("EchoExpress.dll"));
        touch(p7777.join("HitINF.dll"));

        let env = auto_detect(Some(root), false);
        assert!(env.local_found);
        assert_eq!(env.server_scope, "7777");
        assert_eq!(env.plugins_dir.as_deref(), Some(p7777.as_path()));
        assert_eq!(
            env.plugins_fallback_dir.as_deref(),
            Some(root.join("plugins").join("global").as_path())
        );
        assert_eq!(env.scope_label(), "作用域: 7777 (回退 global)");

        let schema = crate::schema::StudioSchema::load_embedded().unwrap();
        let states = crate::modules::detect_installed_modules(&env, &schema);
        assert_eq!(states.len(), 9);
        for (id, st) in &states {
            assert!(st.installed, "module {id} should be detected in plugins/7777");
            let file = st.detected_file.as_ref().unwrap();
            assert!(file.starts_with(&p7777), "{id} path {}", file.display());
        }
    }

    #[test]
    fn mixed_port_and_global_modules_are_both_detected() {
        let tmp = TempDir::new("mixed");
        let root = tmp.path();
        let p7777 = root.join("plugins").join("7777");
        let pglobal = root.join("plugins").join("global");
        touch(p7777.join("SLDataAPI.dll"));
        touch(p7777.join("modules").join("SLDataAPI.Module.DangerZone.dll"));
        touch(pglobal.join("EchoExpress.dll"));

        let env = auto_detect(Some(root), false);
        assert_eq!(env.server_scope, "7777");
        let schema = crate::schema::StudioSchema::load_embedded().unwrap();
        let states = crate::modules::detect_installed_modules(&env, &schema);
        assert!(states["danger"].installed);
        assert!(states["echo"].installed);
        assert!(states["echo"].detected_file.as_ref().unwrap().starts_with(&pglobal));
        assert!(!states["hitinf"].installed);
    }

    #[test]
    fn configs_port_sldataapi_subdir_locks_that_port() {
        let tmp = TempDir::new("cfgsub");
        let root = tmp.path().join("LabAPI");
        let sub = root.join("configs").join("7777").join("SLDataAPI");
        fs::create_dir_all(&sub).unwrap();
        fs::create_dir_all(root.join("plugins").join("global")).unwrap();
        fs::create_dir_all(root.join("configs").join("global")).unwrap();
        touch(root.join("plugins").join("7777").join("EchoExpress.dll"));

        // Simulates double-clicking the exe placed in LabAPI\configs\7777\SLDataAPI\.
        let env = auto_detect(Some(&sub), false);
        assert!(env.local_found);
        assert_eq!(env.labapi_root.as_deref(), Some(root.as_path()));
        assert_eq!(env.server_scope, "7777");
        assert_eq!(
            env.configs_dir.as_deref(),
            Some(root.join("configs").join("7777").as_path())
        );

        let from_plugins_port = auto_detect(Some(&root.join("plugins").join("7777")), false);
        assert_eq!(from_plugins_port.server_scope, "7777");
        let from_configs_port = auto_detect(Some(&root.join("configs").join("7777")), false);
        assert_eq!(from_configs_port.server_scope, "7777");
    }

    #[test]
    fn only_global_core_falls_back_to_global() {
        let tmp = TempDir::new("onlyglobal");
        let root = tmp.path();
        let pglobal = root.join("plugins").join("global");
        touch(pglobal.join("SLDataAPI.dll"));
        fs::create_dir_all(root.join("plugins").join("7777")).unwrap();
        fs::create_dir_all(root.join("configs").join("global")).unwrap();

        let env = auto_detect(Some(root), false);
        assert_eq!(env.server_scope, "global");
        assert_eq!(env.plugins_dir.as_deref(), Some(pglobal.as_path()));
        assert!(env.plugins_fallback_dir.is_none());
        assert_eq!(env.scope_label(), "作用域: global");
    }

    #[test]
    fn configs_port_dir_used_when_plugins_port_has_no_core() {
        let tmp = TempDir::new("cfgport");
        let root = tmp.path();
        touch(root.join("plugins").join("global").join("SLDataAPI.dll"));
        fs::create_dir_all(root.join("configs").join("7779").join("SLDataAPI")).unwrap();
        let env = auto_detect(Some(root), false);
        assert_eq!(env.server_scope, "7779");
    }
}
