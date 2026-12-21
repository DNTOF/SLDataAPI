//! Unified workspace controller shared by both GUI and TUI frontends.

use std::collections::BTreeMap;
use std::path::{Path, PathBuf};

use chrono::Local;
use serde::{Deserialize, Serialize};

use crate::backup::{self, parse_timestamp_sort_key};
use crate::config_io;
use crate::detect::{self, DetectedEnv};
use crate::diff::{self, DiffLine};
use crate::endpoints::{
    self, ApiKeyAclConfig, EndpointGrant, ResolvedEndpointView, APIKEY_FILE_ID, APIKEY_REL_PATH,
};
use crate::modules::{self, ModuleRuntimeState};
use crate::schema::{FieldValue, StudioSchema};
use crate::{StudioError, StudioResult};

/// Unified backup snapshot representation for both in-memory demo mode and disk `.bak` files.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct BackupSnapshot {
    pub id: String,
    pub file_id: String,
    pub file_name: String,
    pub timestamp_label: String,
    pub size_bytes: u64,
    pub is_demo: bool,
    pub path: Option<PathBuf>,
    pub content: Option<String>,
}

/// Summary returned after saving all active configuration files.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct SaveReport {
    pub saved_files: Vec<String>,
    pub skipped_files: Vec<String>,
    pub created_backups: Vec<BackupSnapshot>,
    pub demo_mode: bool,
}

/// Shared state controller holding schema, detected environment, module states,
/// baseline/current values, logs, and backup snapshots.
#[derive(Debug, Clone)]
pub struct StudioWorkspace {
    pub schema: StudioSchema,
    pub env: DetectedEnv,
    pub module_states: BTreeMap<String, ModuleRuntimeState>,
    pub baseline_values: BTreeMap<String, BTreeMap<String, FieldValue>>,
    pub current_values: BTreeMap<String, BTreeMap<String, FieldValue>>,
    pub apikey_baseline: ApiKeyAclConfig,
    pub apikey_current: ApiKeyAclConfig,
    pub logs: Vec<String>,
    pub backups: Vec<BackupSnapshot>,
    baseline_module_installed: BTreeMap<String, bool>,
    demo_backup_seq: u64,
}

impl StudioWorkspace {
    /// Initializes a workspace by loading the embedded schema, auto-detecting the
    /// environment and game version, scanning installed modules, and reading existing
    /// configuration files (or falling back to schema defaults).
    pub fn load(custom_dir: Option<&Path>, force_demo: bool) -> StudioResult<Self> {
        let schema = StudioSchema::load_embedded()?;
        let env = detect::auto_detect(custom_dir, force_demo);
        let module_states = modules::detect_installed_modules(&env, &schema);
        let installed_map: BTreeMap<String, bool> = module_states
            .iter()
            .map(|(id, state)| (id.clone(), state.installed))
            .collect();

        let read_dirs: Vec<PathBuf> = if env.demo_mode {
            Vec::new()
        } else {
            env.config_read_dirs()
        };

        let mut baseline_values = BTreeMap::new();
        let mut load_notes = Vec::new();
        for file in &schema.files {
            let mut loaded = None;
            for dir in &read_dirs {
                let candidate = dir.join(&file.path);
                if candidate.is_file() {
                    loaded = Some((dir.clone(), candidate));
                    break;
                }
            }
            let values = match &loaded {
                Some((dir, _)) => config_io::load_file_values(&schema, Some(dir.as_path()), &file.id)?,
                None => config_io::load_file_values(&schema, None, &file.id)?,
            };
            if let Some((_, path)) = loaded {
                load_notes.push(format!("已读取配置：{}", path.display()));
            }
            baseline_values.insert(file.id.clone(), values);
        }
        let current_values = baseline_values.clone();

        let apikey_baseline = if env.demo_mode {
            ApiKeyAclConfig::default()
        } else {
            let (cfg, loaded_path) = endpoints::load_apikey_config(&read_dirs)?;
            if let Some(path) = loaded_path {
                load_notes.push(format!("已读取配置：{}", path.display()));
            }
            cfg
        };
        let apikey_current = apikey_baseline.clone();

        let mut workspace = Self {
            schema,
            env,
            module_states,
            baseline_values,
            current_values,
            apikey_baseline,
            apikey_current,
            logs: Vec::new(),
            backups: Vec::new(),
            baseline_module_installed: installed_map,
            demo_backup_seq: 0,
        };

        workspace.push_log(workspace.env.detect_note.clone());
        let installed_count = workspace
            .module_states
            .values()
            .filter(|s| s.installed)
            .count();
        workspace.push_log(format!(
            "已加载配置 schema（{} 项配置键），当前启用模块：{}/{}。",
            workspace.schema.total_field_count(),
            installed_count,
            workspace.module_states.len()
        ));

        if !workspace.env.demo_mode {
            workspace.push_log(workspace.env.scope_label());
            for note in load_notes {
                workspace.push_log(note);
            }
            workspace.backups = workspace.scan_disk_backups();
        }

        Ok(workspace)
    }

    /// Updates a single configuration key in the working state after validating file, key, and type.
    pub fn set_value(&mut self, file_id: &str, key: &str, value: FieldValue) -> StudioResult<()> {
        let field = self.schema.find_field(file_id, key).ok_or_else(|| {
            if self.schema.file_by_id(file_id).is_none() {
                StudioError::UnknownFile(file_id.to_string())
            } else {
                StudioError::UnknownKey {
                    file_id: file_id.to_string(),
                    key: key.to_string(),
                }
            }
        })?;

        if !value.matches_type(field.field_type) {
            return Err(StudioError::TypeMismatch {
                file_id: file_id.to_string(),
                key: key.to_string(),
                expected: field.field_type.as_str().to_string(),
            });
        }

        let map = self
            .current_values
            .entry(file_id.to_string())
            .or_insert_with(|| self.schema.default_values_for_file(file_id));
        map.insert(key.to_string(), value);
        Ok(())
    }

    /// Returns the current value for a configuration key, if present.
    pub fn get_value(&self, file_id: &str, key: &str) -> Option<&FieldValue> {
        self.current_values.get(file_id).and_then(|m| m.get(key))
    }

    /// Restores a single configuration key to its baseline value.
    pub fn reset_key(&mut self, file_id: &str, key: &str) -> StudioResult<()> {
        let field = self.schema.find_field(file_id, key).ok_or_else(|| {
            if self.schema.file_by_id(file_id).is_none() {
                StudioError::UnknownFile(file_id.to_string())
            } else {
                StudioError::UnknownKey {
                    file_id: file_id.to_string(),
                    key: key.to_string(),
                }
            }
        })?;

        let baseline_val = self
            .baseline_values
            .get(file_id)
            .and_then(|m| m.get(key))
            .cloned()
            .unwrap_or_else(|| field.default_value());

        let map = self
            .current_values
            .entry(file_id.to_string())
            .or_insert_with(|| self.schema.default_values_for_file(file_id));
        map.insert(key.to_string(), baseline_val);
        Ok(())
    }

    /// Restores all keys in `file_id` back to their baseline values.
    pub fn reset_file(&mut self, file_id: &str) -> StudioResult<()> {
        if file_id == APIKEY_FILE_ID {
            self.apikey_current = self.apikey_baseline.clone();
            return Ok(());
        }
        if self.schema.file_by_id(file_id).is_none() {
            return Err(StudioError::UnknownFile(file_id.to_string()));
        }
        let baseline_map = self
            .baseline_values
            .get(file_id)
            .cloned()
            .unwrap_or_else(|| self.schema.default_values_for_file(file_id));
        self.current_values.insert(file_id.to_string(), baseline_map);
        Ok(())
    }

    /// Resets all keys in `file_id` back to schema default values.
    pub fn reset_to_defaults(&mut self, file_id: &str) -> StudioResult<()> {
        if file_id == APIKEY_FILE_ID {
            let defaults = ApiKeyAclConfig::default();
            self.apikey_current.endpoint_catalog_version = defaults.endpoint_catalog_version;
            self.apikey_current.endpoint_catalog = defaults.endpoint_catalog;
            self.apikey_current.duty_description = defaults.duty_description;
            self.apikey_current.duty_endpoints = defaults.duty_endpoints;
            self.push_log("已将 apikey ACL 恢复为默认值（保留现有密钥与自定义模板，尚未保存）。".to_string());
            return Ok(());
        }
        if self.schema.file_by_id(file_id).is_none() {
            return Err(StudioError::UnknownFile(file_id.to_string()));
        }
        let defaults = self.schema.default_values_for_file(file_id);
        self.current_values.insert(file_id.to_string(), defaults);
        self.push_log(format!("已将 {file_id} 恢复为 schema 默认值（尚未保存）。"));
        Ok(())
    }

    /// Returns whether a specific key currently differs from its baseline value.
    pub fn is_key_modified(&self, file_id: &str, key: &str) -> bool {
        let Some(field) = self.schema.find_field(file_id, key) else {
            return false;
        };
        let base_val = self
            .baseline_values
            .get(file_id)
            .and_then(|m| m.get(key))
            .unwrap_or(&field.value);
        let curr_val = self
            .current_values
            .get(file_id)
            .and_then(|m| m.get(key))
            .unwrap_or(&field.value);
        base_val != curr_val
    }

    /// Returns the count of modified active keys for a single file.
    pub fn file_modified_count(&self, file_id: &str) -> usize {
        if file_id == APIKEY_FILE_ID {
            return self.apikey_modified_count();
        }
        let empty = BTreeMap::new();
        let base_map = self.baseline_values.get(file_id).unwrap_or(&empty);
        let curr_map = self.current_values.get(file_id).unwrap_or(&empty);
        let installed = self.installed_module_map();
        diff::modified_keys_for_file(&self.schema, file_id, base_map, curr_map, Some(&installed))
            .len()
    }

    /// Returns the total count of modified active keys across all files and `apikey.config`.
    pub fn modified_count(&self) -> usize {
        let installed = self.installed_module_map();
        let config_mods: usize = diff::modified_keys_summary(
            &self.schema,
            &self.baseline_values,
            &self.current_values,
            Some(&installed),
        )
        .values()
        .map(Vec::len)
        .sum();
        config_mods + self.apikey_modified_count()
    }

    /// Updates a single `endpoint_catalog` entry in `apikey_current`.
    pub fn set_endpoint_catalog(&mut self, key: &str, enabled: bool) -> StudioResult<()> {
        if !self.apikey_current.endpoint_catalog.contains_key(key)
            && ApiKeyAclConfig::default_catalog_value(key).is_none()
        {
            return Err(StudioError::UnknownKey {
                file_id: APIKEY_FILE_ID.to_string(),
                key: key.to_string(),
            });
        }
        self.apikey_current
            .endpoint_catalog
            .insert(key.to_string(), enabled);
        Ok(())
    }

    /// Restores a single `endpoint_catalog` entry to its baseline value.
    pub fn reset_endpoint_catalog(&mut self, key: &str) -> StudioResult<()> {
        let baseline_val = self
            .apikey_baseline
            .endpoint_catalog
            .get(key)
            .copied()
            .or_else(|| ApiKeyAclConfig::default_catalog_value(key))
            .ok_or_else(|| StudioError::UnknownKey {
                file_id: APIKEY_FILE_ID.to_string(),
                key: key.to_string(),
            })?;
        self.apikey_current
            .endpoint_catalog
            .insert(key.to_string(), baseline_val);
        Ok(())
    }

    /// Updates a single `templates.duty.endpoints` grant in `apikey_current`.
    pub fn set_duty_grant(&mut self, key: &str, grant: EndpointGrant) -> StudioResult<()> {
        if !self.apikey_current.duty_endpoints.contains_key(key)
            && ApiKeyAclConfig::default_duty_grant(key).is_none()
        {
            return Err(StudioError::UnknownKey {
                file_id: APIKEY_FILE_ID.to_string(),
                key: key.to_string(),
            });
        }
        self.apikey_current
            .duty_endpoints
            .insert(key.to_string(), grant);
        Ok(())
    }

    /// Restores a single `templates.duty.endpoints` grant to its baseline value.
    pub fn reset_duty_grant(&mut self, key: &str) -> StudioResult<()> {
        let baseline_grant = self
            .apikey_baseline
            .duty_endpoints
            .get(key)
            .copied()
            .or_else(|| ApiKeyAclConfig::default_duty_grant(key))
            .ok_or_else(|| StudioError::UnknownKey {
                file_id: APIKEY_FILE_ID.to_string(),
                key: key.to_string(),
            })?;
        self.apikey_current
            .duty_endpoints
            .insert(key.to_string(), baseline_grant);
        Ok(())
    }

    /// Returns whether an ACL key differs from baseline in either catalog or duty grant.
    pub fn is_endpoint_acl_modified(&self, key: &str) -> bool {
        let cat_base = self.apikey_baseline.endpoint_catalog.get(key);
        let cat_curr = self.apikey_current.endpoint_catalog.get(key);
        let duty_base = self.apikey_baseline.duty_endpoints.get(key);
        let duty_curr = self.apikey_current.duty_endpoints.get(key);
        cat_base != cat_curr || duty_base != duty_curr
    }

    /// Returns the number of modified fields in `apikey.config`.
    pub fn apikey_modified_count(&self) -> usize {
        let mut keys = std::collections::BTreeSet::new();
        keys.extend(self.apikey_baseline.endpoint_catalog.keys().cloned());
        keys.extend(self.apikey_current.endpoint_catalog.keys().cloned());
        keys.extend(self.apikey_baseline.duty_endpoints.keys().cloned());
        keys.extend(self.apikey_current.duty_endpoints.keys().cloned());

        let mut count = keys
            .iter()
            .filter(|k| self.is_endpoint_acl_modified(k))
            .count();

        if self.apikey_baseline.duty_description != self.apikey_current.duty_description {
            count += 1;
        }
        if self.apikey_baseline.extra_templates != self.apikey_current.extra_templates {
            count += 1;
        }
        if self.apikey_baseline.raw_keys != self.apikey_current.raw_keys {
            count += 1;
        }
        count
    }

    /// Renders the current `SLDataAPI/apikey.config` YAML text.
    pub fn render_apikey_yaml(&self) -> String {
        endpoints::render_apikey_yaml(&self.apikey_current)
    }

    /// Renders the baseline `SLDataAPI/apikey.config` YAML text.
    pub fn render_baseline_apikey_yaml(&self) -> String {
        endpoints::render_apikey_yaml(&self.apikey_baseline)
    }

    /// Computes structured unified diff lines for `SLDataAPI/apikey.config`.
    pub fn diff_apikey_lines(&self) -> Vec<DiffLine> {
        let base_yaml = self.render_baseline_apikey_yaml();
        let curr_yaml = self.render_apikey_yaml();
        diff::compute_diff_lines(&base_yaml, &curr_yaml)
    }

    /// Returns resolved endpoint views with dynamic URLs and effective runtime states.
    pub fn endpoint_views(&self) -> Vec<ResolvedEndpointView> {
        endpoints::build_endpoint_views(self)
    }

    /// Returns a map of `module_id -> installed` for the current workspace state.
    pub fn installed_module_map(&self) -> BTreeMap<String, bool> {
        self.module_states
            .iter()
            .map(|(id, state)| (id.clone(), state.installed))
            .collect()
    }

    /// Toggles simulated installation state of a module (demo mode only).
    pub fn toggle_module_installed(&mut self, module_id: &str) -> StudioResult<bool> {
        if !self.env.demo_mode {
            return Err(StudioError::OperationNotAllowed(
                "仅演示模式支持手动切换模拟安装状态".to_string(),
            ));
        }

        let Some(module) = self.schema.module_by_id(module_id) else {
            return Err(StudioError::UnknownModule(module_id.to_string()));
        };
        let module_name = module.name.clone();

        let state = self
            .module_states
            .entry(module_id.to_string())
            .or_insert_with(|| ModuleRuntimeState {
                id: module_id.to_string(),
                installed: true,
                detected_file: None,
                version_hint: Some("demo".to_string()),
                last_sha256: None,
                status_message: String::new(),
            });

        state.installed = !state.installed;
        let new_state = state.installed;
        state.status_message = if new_state {
            "演示模式：已模拟安装".to_string()
        } else {
            "演示模式：已模拟卸载（相关配置节将不写入）".to_string()
        };

        self.push_log(format!(
            "演示模式已{}模块 {module_name}。",
            if new_state { "启用" } else { "停用" }
        ));

        Ok(new_state)
    }

    /// Fetches and verifies a module asset, updating its runtime state and log.
    pub fn fetch_and_verify_module(&mut self, module_id: &str) -> StudioResult<String> {
        let module = self
            .schema
            .module_by_id(module_id)
            .ok_or_else(|| StudioError::UnknownModule(module_id.to_string()))?
            .clone();

        let report = modules::fetch_module_asset(&self.env, &module)?;
        let message = report.message.clone();

        let state = self
            .module_states
            .entry(module_id.to_string())
            .or_insert_with(|| ModuleRuntimeState {
                id: module_id.to_string(),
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

        self.push_log(message.clone());
        Ok(message)
    }

    /// Renders the current working YAML for `file_id` respecting installed modules.
    /// Also supports `"apikey"` (`SLDataAPI/apikey.config`).
    pub fn render_yaml(&self, file_id: &str) -> String {
        if file_id == APIKEY_FILE_ID {
            return self.render_apikey_yaml();
        }
        let empty = BTreeMap::new();
        let values = self.current_values.get(file_id).unwrap_or(&empty);
        let installed = self.installed_module_map();
        config_io::render_yaml(&self.schema, file_id, values, &installed)
            .unwrap_or_else(|e| format!("# 渲染失败：{e}\n"))
    }

    /// Renders the baseline YAML for `file_id` using the baseline module installation state.
    /// Also supports `"apikey"` (`SLDataAPI/apikey.config`).
    pub fn render_baseline_yaml(&self, file_id: &str) -> String {
        if file_id == APIKEY_FILE_ID {
            return self.render_baseline_apikey_yaml();
        }
        let empty = BTreeMap::new();
        let values = self.baseline_values.get(file_id).unwrap_or(&empty);
        config_io::render_yaml(
            &self.schema,
            file_id,
            values,
            &self.baseline_module_installed,
        )
        .unwrap_or_else(|e| format!("# 渲染失败：{e}\n"))
    }

    /// Computes structured unified diff lines between baseline and current YAML for `file_id`.
    pub fn diff_lines(&self, file_id: &str) -> Vec<DiffLine> {
        let base_yaml = self.render_baseline_yaml(file_id);
        let curr_yaml = self.render_yaml(file_id);
        diff::compute_diff_lines(&base_yaml, &curr_yaml)
    }

    /// Saves all enabled configuration files and creates `.bak` snapshots.
    ///
    /// - In demo mode, stores pre-save baseline YAML snapshots strictly in memory without
    ///   touching disk, then advances baseline values.
    /// - In real mode, writes files atomically via `backup::write_with_backup_for_file`.
    pub fn save_all_with_backup(&mut self) -> StudioResult<SaveReport> {
        let installed = self.installed_module_map();
        let mut saved_files = Vec::new();
        let mut skipped_files = Vec::new();
        let mut created_backups = Vec::new();

        let file_meta: Vec<(String, String, bool)> = self
            .schema
            .files
            .iter()
            .map(|f| {
                (
                    f.id.clone(),
                    f.path.clone(),
                    config_io::is_file_enabled(f, &installed),
                )
            })
            .collect();

        if self.env.demo_mode {
            let stamp = Local::now().format("%Y%m%d-%H%M%S").to_string();
            for (file_id, rel_path, enabled) in file_meta {
                if !enabled {
                    skipped_files.push(file_id);
                    continue;
                }

                let baseline_yaml = self.render_baseline_yaml(&file_id);
                let current_yaml = self.render_yaml(&file_id);
                if baseline_yaml == current_yaml {
                    continue;
                }

                self.demo_backup_seq = self.demo_backup_seq.saturating_add(1);
                let base_name = Path::new(&rel_path)
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or("config.yml");
                let label = format!("{stamp}-{}", self.demo_backup_seq);
                let snapshot = BackupSnapshot {
                    id: format!("demo:{file_id}:{label}"),
                    file_id: file_id.clone(),
                    file_name: format!("{base_name}.{label}.bak"),
                    timestamp_label: label,
                    size_bytes: baseline_yaml.len() as u64,
                    is_demo: true,
                    path: None,
                    content: Some(baseline_yaml),
                };

                self.backups.insert(0, snapshot.clone());
                created_backups.push(snapshot);
                saved_files.push(file_id);
            }

            if self.apikey_current != self.apikey_baseline {
                let baseline_yaml = self.render_baseline_apikey_yaml();
                let current_yaml = self.render_apikey_yaml();
                if baseline_yaml != current_yaml {
                    self.demo_backup_seq = self.demo_backup_seq.saturating_add(1);
                    let base_name = Path::new(APIKEY_REL_PATH)
                        .file_name()
                        .and_then(|n| n.to_str())
                        .unwrap_or("apikey.config");
                    let label = format!("{stamp}-{}", self.demo_backup_seq);
                    let snapshot = BackupSnapshot {
                        id: format!("demo:{APIKEY_FILE_ID}:{label}"),
                        file_id: APIKEY_FILE_ID.to_string(),
                        file_name: format!("{base_name}.{label}.bak"),
                        timestamp_label: label,
                        size_bytes: baseline_yaml.len() as u64,
                        is_demo: true,
                        path: None,
                        content: Some(baseline_yaml),
                    };
                    self.backups.insert(0, snapshot.clone());
                    created_backups.push(snapshot);
                    saved_files.push(APIKEY_FILE_ID.to_string());
                }
            }

            self.baseline_values = self.current_values.clone();
            self.apikey_baseline = self.apikey_current.clone();
            self.baseline_module_installed = installed;
            self.push_log(format!(
                "演示模式已保存 {} 个配置文件（生成 {} 份内存 .bak 快照，跳过 {} 个未安装模块文件，未写入磁盘）。",
                saved_files.len(),
                created_backups.len(),
                skipped_files.len()
            ));

            return Ok(SaveReport {
                saved_files,
                skipped_files,
                created_backups,
                demo_mode: true,
            });
        }

        let configs_dir = self
            .env
            .configs_dir
            .clone()
            .ok_or_else(|| StudioError::OperationNotAllowed("未检测到 configs 目录".to_string()))?;

        for (file_id, rel_path, enabled) in file_meta {
            if !enabled {
                skipped_files.push(file_id);
                continue;
            }

            let target_path = configs_dir.join(&rel_path);
            let baseline_yaml = self.render_baseline_yaml(&file_id);
            let current_yaml = self.render_yaml(&file_id);
            // When the values came from the global fallback and the port directory has no
            // file yet, still materialise the config into the primary port directory.
            if target_path.is_file() && baseline_yaml == current_yaml {
                continue;
            }

            if let Some(entry) =
                backup::write_with_backup_for_file(&file_id, &target_path, &current_yaml)?
            {
                let snapshot = BackupSnapshot {
                    id: entry.backup_path.to_string_lossy().to_string(),
                    file_id: entry.file_id,
                    file_name: entry.file_name,
                    timestamp_label: entry.timestamp_label,
                    size_bytes: entry.size_bytes,
                    is_demo: false,
                    path: Some(entry.backup_path),
                    content: None,
                };
                created_backups.push(snapshot);
            }
            saved_files.push(file_id);
        }

        if self.apikey_current != self.apikey_baseline {
            let target_path = configs_dir.join(APIKEY_REL_PATH);
            let current_yaml = self.render_apikey_yaml();
            if let Some(entry) =
                backup::write_with_backup_for_file(APIKEY_FILE_ID, &target_path, &current_yaml)?
            {
                let snapshot = BackupSnapshot {
                    id: entry.backup_path.to_string_lossy().to_string(),
                    file_id: entry.file_id,
                    file_name: entry.file_name,
                    timestamp_label: entry.timestamp_label,
                    size_bytes: entry.size_bytes,
                    is_demo: false,
                    path: Some(entry.backup_path),
                    content: None,
                };
                created_backups.push(snapshot);
            }
            saved_files.push(APIKEY_FILE_ID.to_string());
        }

        self.baseline_values = self.current_values.clone();
        self.apikey_baseline = self.apikey_current.clone();
        self.baseline_module_installed = installed;
        self.backups = self.scan_disk_backups();

        self.push_log(format!(
            "已保存 {} 个配置文件（生成 {} 份磁盘 .bak 备份，跳过 {} 个未安装模块文件）。",
            saved_files.len(),
            created_backups.len(),
            skipped_files.len()
        ));

        Ok(SaveReport {
            saved_files,
            skipped_files,
            created_backups,
            demo_mode: false,
        })
    }

    /// Returns all available backup snapshots sorted newest-first.
    pub fn list_all_backups(&self) -> Vec<BackupSnapshot> {
        let mut items = if self.env.demo_mode {
            self.backups.clone()
        } else {
            self.scan_disk_backups()
        };

        items.sort_by(|a, b| {
            parse_timestamp_sort_key(&b.timestamp_label)
                .cmp(&parse_timestamp_sort_key(&a.timestamp_label))
                .then_with(|| b.file_name.cmp(&a.file_name))
        });

        items
    }

    /// Reads the YAML text contained in a backup snapshot for preview.
    pub fn preview_backup(&self, snapshot_id: &str) -> StudioResult<String> {
        let snapshot = self
            .find_snapshot(snapshot_id)
            .ok_or_else(|| StudioError::BackupNotFound(snapshot_id.to_string()))?;

        if let Some(content) = snapshot.content {
            return Ok(content);
        }
        if let Some(path) = snapshot.path {
            return backup::read_backup(&path);
        }

        Err(StudioError::BackupNotFound(snapshot_id.to_string()))
    }

    /// Restores configuration values from a backup snapshot into the current working state.
    pub fn restore_backup(&mut self, snapshot_id: &str) -> StudioResult<()> {
        let snapshot = self
            .find_snapshot(snapshot_id)
            .ok_or_else(|| StudioError::BackupNotFound(snapshot_id.to_string()))?;

        let yaml_text = if let Some(content) = snapshot.content.clone() {
            content
        } else if let Some(path) = snapshot.path.as_deref() {
            backup::read_backup(path)?
        } else {
            return Err(StudioError::BackupNotFound(snapshot_id.to_string()));
        };

        if snapshot.file_id == APIKEY_FILE_ID {
            let restored = endpoints::parse_apikey_config(&yaml_text)?;
            self.apikey_current = restored;
            self.push_log(format!(
                "已从备份 {} 恢复 {} 到当前工作区（尚未保存写盘）。",
                snapshot.file_name, snapshot.file_id
            ));
            return Ok(());
        }

        let restored = config_io::parse_yaml_for_file(&self.schema, &snapshot.file_id, &yaml_text)?;
        self.current_values.insert(snapshot.file_id.clone(), restored);
        self.push_log(format!(
            "已从备份 {} 恢复 {} 到当前工作区（尚未保存写盘）。",
            snapshot.file_name, snapshot.file_id
        ));
        Ok(())
    }

    fn find_snapshot(&self, snapshot_id: &str) -> Option<BackupSnapshot> {
        self.list_all_backups()
            .into_iter()
            .find(|s| s.id == snapshot_id)
    }

    fn scan_disk_backups(&self) -> Vec<BackupSnapshot> {
        let dirs = self.env.config_read_dirs();
        if dirs.is_empty() {
            return Vec::new();
        }

        let mut snapshots = Vec::new();
        for configs_dir in &dirs {
            for file in &self.schema.files {
                for entry in backup::list_backups(configs_dir, &file.id, &file.path) {
                    snapshots.push(BackupSnapshot {
                        id: entry.backup_path.to_string_lossy().to_string(),
                        file_id: entry.file_id,
                        file_name: entry.file_name,
                        timestamp_label: entry.timestamp_label,
                        size_bytes: entry.size_bytes,
                        is_demo: false,
                        path: Some(entry.backup_path),
                        content: None,
                    });
                }
            }
            for entry in backup::list_backups(configs_dir, APIKEY_FILE_ID, APIKEY_REL_PATH) {
                snapshots.push(BackupSnapshot {
                    id: entry.backup_path.to_string_lossy().to_string(),
                    file_id: entry.file_id,
                    file_name: entry.file_name,
                    timestamp_label: entry.timestamp_label,
                    size_bytes: entry.size_bytes,
                    is_demo: false,
                    path: Some(entry.backup_path),
                    content: None,
                });
            }
        }
        snapshots
    }

    fn push_log(&mut self, message: String) {
        let ts = Local::now().format("%H:%M:%S");
        self.logs.push(format!("[{ts}] {message}"));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::diff::DiffKind;
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    struct TempDir(PathBuf);

    impl TempDir {
        fn new(prefix: &str) -> Self {
            let nanos = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .expect("clock")
                .as_nanos();
            let dir = std::env::temp_dir().join(format!(
                "studio-core-ws-{prefix}-{}-{nanos}",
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
    fn demo_workspace_edit_diff_reset_save_and_restore() {
        let mut ws = StudioWorkspace::load(None, true).expect("load demo workspace");
        assert!(ws.env.demo_mode);
        assert_eq!(ws.schema.total_field_count(), 113);
        assert_eq!(ws.modified_count(), 0);
        assert!(ws.diff_lines("sldata").is_empty());

        ws.set_value("sldata", "debug", FieldValue::Bool(true)).unwrap();
        ws.set_value("sldata", "http_port", FieldValue::Int(9081)).unwrap();
        assert!(ws.is_key_modified("sldata", "debug"));
        assert_eq!(ws.file_modified_count("sldata"), 2);
        assert_eq!(ws.modified_count(), 2);

        let lines = ws.diff_lines("sldata");
        assert!(lines
            .iter()
            .any(|l| l.kind == DiffKind::Removed && l.text == "http_port: 8081"));
        assert!(lines
            .iter()
            .any(|l| l.kind == DiffKind::Added && l.text == "http_port: 9081"));

        // Reset single key.
        ws.reset_key("sldata", "debug").unwrap();
        assert!(!ws.is_key_modified("sldata", "debug"));
        assert_eq!(ws.modified_count(), 1);

        // Save in demo mode creates an in-memory snapshot and advances baseline.
        let report = ws.save_all_with_backup().unwrap();
        assert!(report.demo_mode);
        assert_eq!(report.saved_files, vec!["sldata"]);
        assert_eq!(report.created_backups.len(), 1);
        assert_eq!(ws.modified_count(), 0);
        assert!(ws.diff_lines("sldata").is_empty());

        // Restore snapshot brings old value (8081) back into working state.
        let backups = ws.list_all_backups();
        assert_eq!(backups.len(), 1);
        ws.restore_backup(&backups[0].id).unwrap();
        assert_eq!(
            ws.get_value("sldata", "http_port"),
            Some(&FieldValue::Int(8081))
        );
        assert_eq!(ws.modified_count(), 1);

        // Reset whole file clears diff.
        ws.reset_file("sldata").unwrap();
        assert_eq!(ws.modified_count(), 0);
        assert!(ws.diff_lines("sldata").is_empty());
    }

    #[test]
    fn demo_toggle_module_and_fetch_work() {
        let mut ws = StudioWorkspace::load(None, true).unwrap();
        let enabled = ws.toggle_module_installed("danger").unwrap();
        assert!(!enabled);
        let yaml = ws.render_yaml("sldata");
        assert!(!yaml.contains("danger_zone_enabled:"));

        let msg = ws.fetch_and_verify_module("danger").unwrap();
        assert!(msg.contains("SHA-256"));
        assert!(ws.module_states["danger"].installed);
        assert!(ws.module_states["danger"].last_sha256.is_some());
    }

    #[test]
    fn real_workspace_save_backup_and_restore() {
        let tmp = TempDir::new("real");
        let plugins_global = tmp.path().join("plugins").join("global");
        let configs_global = tmp.path().join("configs").join("global");
        fs::create_dir_all(&plugins_global).unwrap();
        fs::create_dir_all(configs_global.join("SLDataAPI")).unwrap();
        fs::write(
            configs_global.join("SLDataAPI").join("config.yml"),
            "debug: false\nhttp_port: 8081\n",
        )
        .unwrap();

        let mut ws = StudioWorkspace::load(Some(tmp.path()), false).unwrap();
        assert!(!ws.env.demo_mode);
        assert!(ws.env.local_found);

        // In real mode, manual module toggling is forbidden.
        assert!(matches!(
            ws.toggle_module_installed("danger"),
            Err(StudioError::OperationNotAllowed(_))
        ));

        ws.set_value("sldata", "http_port", FieldValue::Int(8181)).unwrap();
        let report = ws.save_all_with_backup().unwrap();
        assert!(!report.demo_mode);
        // Echo and HitINF are uninstalled so they must be skipped.
        assert!(report.skipped_files.contains(&"echo".to_string()));
        assert!(report.skipped_files.contains(&"hitinf".to_string()));
        assert_eq!(report.saved_files, vec!["sldata"]);
        assert_eq!(report.created_backups.len(), 1);

        let disk_content =
            fs::read_to_string(configs_global.join("SLDataAPI").join("config.yml")).unwrap();
        assert!(disk_content.contains("http_port: 8181"));
        assert!(!disk_content.contains("danger_zone_enabled:"));

        let backups = ws.list_all_backups();
        assert_eq!(backups.len(), 1);
        let preview = ws.preview_backup(&backups[0].id).unwrap();
        assert!(preview.contains("http_port: 8081"));

        ws.restore_backup(&backups[0].id).unwrap();
        assert_eq!(
            ws.get_value("sldata", "http_port"),
            Some(&FieldValue::Int(8081))
        );
    }

    #[test]
    fn port_scope_reads_global_fallback_and_writes_port_dir() {
        let tmp = TempDir::new("portcfg");
        let root = tmp.path();
        let plugins_port = root.join("plugins").join("7777");
        fs::create_dir_all(&plugins_port).unwrap();
        fs::write(plugins_port.join("SLDataAPI.dll"), b"stub").unwrap();
        let global_cfg = root.join("configs").join("global").join("SLDataAPI");
        fs::create_dir_all(&global_cfg).unwrap();
        fs::write(global_cfg.join("config.yml"), "debug: false\nhttp_port: 8099\n").unwrap();

        let mut ws = StudioWorkspace::load(Some(root), false).unwrap();
        assert_eq!(ws.env.server_scope, "7777");
        assert_eq!(ws.get_value("sldata", "http_port"), Some(&FieldValue::Int(8099)));

        ws.set_value("sldata", "http_port", FieldValue::Int(8181)).unwrap();
        let report = ws.save_all_with_backup().unwrap();
        assert!(report.saved_files.contains(&"sldata".to_string()));

        let port_file = root.join("configs").join("7777").join("SLDataAPI").join("config.yml");
        let written = fs::read_to_string(&port_file).unwrap();
        assert!(written.contains("http_port: 8181"));
        // global file untouched
        let global_text = fs::read_to_string(global_cfg.join("config.yml")).unwrap();
        assert!(global_text.contains("http_port: 8099"));
    }

    #[test]
    fn demo_workspace_apikey_acl_diff_save_and_restore() {
        let mut ws = StudioWorkspace::load(None, true).unwrap();
        assert_eq!(ws.apikey_modified_count(), 0);
        assert!(ws.diff_apikey_lines().is_empty());
        assert!(ws.diff_lines("apikey").is_empty());

        ws.set_endpoint_catalog("/control/console/", true).unwrap();
        ws.set_duty_grant("/control/broadcast", EndpointGrant::Allow(true))
            .unwrap();
        assert!(ws.is_endpoint_acl_modified("/control/console/"));
        assert!(ws.is_endpoint_acl_modified("/control/broadcast"));
        assert_eq!(ws.apikey_modified_count(), 2);
        assert_eq!(ws.file_modified_count("apikey"), 2);
        assert_eq!(ws.modified_count(), 2);

        let yaml = ws.render_yaml("apikey");
        assert!(yaml.contains("\"/control/console/\": true"));
        assert!(yaml.contains("\"/control/broadcast\": true"));
        assert_eq!(yaml, ws.render_apikey_yaml());

        let diff = ws.diff_lines("apikey");
        assert!(diff
            .iter()
            .any(|l| l.kind == DiffKind::Removed && l.text.contains("\"/control/console/\": false")));
        assert!(diff
            .iter()
            .any(|l| l.kind == DiffKind::Added && l.text.contains("\"/control/console/\": true")));
        assert_eq!(diff, ws.diff_apikey_lines());

        // Reset single entries.
        ws.reset_endpoint_catalog("/control/console/").unwrap();
        assert!(!ws.is_endpoint_acl_modified("/control/console/"));
        assert_eq!(ws.apikey_modified_count(), 1);

        // Save creates in-memory apikey snapshot.
        let report = ws.save_all_with_backup().unwrap();
        assert!(report.demo_mode);
        assert_eq!(report.saved_files, vec!["apikey"]);
        assert_eq!(report.created_backups.len(), 1);
        assert_eq!(report.created_backups[0].file_id, "apikey");
        assert_eq!(ws.modified_count(), 0);

        // Restore reverts broadcast grant back to false.
        let snap = ws.list_all_backups().into_iter().find(|b| b.file_id == "apikey").unwrap();
        ws.restore_backup(&snap.id).unwrap();
        assert_eq!(
            ws.apikey_current.duty_endpoints.get("/control/broadcast"),
            Some(&EndpointGrant::Allow(false))
        );
        assert_eq!(ws.apikey_modified_count(), 1);

        // Unknown key errors cleanly.
        assert!(matches!(
            ws.set_endpoint_catalog("/control/nonexistent", true),
            Err(StudioError::UnknownKey { .. })
        ));
    }

    #[test]
    fn real_workspace_apikey_save_backup_preserves_keys_and_respects_port_scope() {
        let tmp = TempDir::new("apikey");
        let root = tmp.path();
        let plugins_port = root.join("plugins").join("7777");
        let global_cfg = root.join("configs").join("global").join("SLDataAPI");
        let port_cfg = root.join("configs").join("7777").join("SLDataAPI");
        fs::create_dir_all(&plugins_port).unwrap();
        fs::write(plugins_port.join("SLDataAPI.dll"), b"stub").unwrap();
        fs::create_dir_all(&global_cfg).unwrap();
        fs::write(
            global_cfg.join("apikey.config"),
            r#"endpoint_catalog_version: 2
endpoint_catalog:
  "/control/files/": true
keys:
  - id: "k_keep"
    name: "值班密钥"
    sha256: "deadbeef12345678"
"#,
        )
        .unwrap();

        let mut ws = StudioWorkspace::load(Some(root), false).unwrap();
        assert_eq!(ws.env.server_scope, "7777");
        assert_eq!(ws.apikey_current.endpoint_catalog.get("/control/files/"), Some(&true));
        assert_eq!(ws.apikey_current.raw_keys.len(), 1);

        // Modify and save -> writes into configs/7777/SLDataAPI/apikey.config, leaves global untouched.
        ws.set_endpoint_catalog("/control/console/", true).unwrap();
        let report1 = ws.save_all_with_backup().unwrap();
        assert!(report1.saved_files.contains(&"apikey".to_string()));
        let port_path = port_cfg.join("apikey.config");
        assert!(port_path.is_file());
        let text1 = fs::read_to_string(&port_path).unwrap();
        assert!(text1.contains("\"/control/console/\": true"));
        assert!(text1.contains("deadbeef12345678"));
        let global_text = fs::read_to_string(global_cfg.join("apikey.config")).unwrap();
        assert!(!global_text.contains("\"/control/console/\": true"));

        // Second edit and save -> creates .bak snapshot of previous port file.
        ws.set_duty_grant(
            "/control/player/inventory",
            EndpointGrant::ReadWrite {
                read: true,
                write: false,
            },
        )
        .unwrap();
        let report2 = ws.save_all_with_backup().unwrap();
        assert_eq!(report2.saved_files, vec!["apikey"]);
        assert_eq!(report2.created_backups.len(), 1);
        assert_eq!(report2.created_backups[0].file_id, "apikey");

        let backups = ws.list_all_backups();
        assert_eq!(backups.len(), 1);
        assert_eq!(backups[0].file_id, "apikey");

        // Reset to defaults preserves existing raw_keys.
        ws.reset_to_defaults("apikey").unwrap();
        assert_eq!(ws.apikey_current.raw_keys.len(), 1);
        assert_eq!(ws.apikey_current.endpoint_catalog.get("/control/console/"), Some(&false));

        // Restore backup recovers the pre-second-save state.
        ws.restore_backup(&backups[0].id).unwrap();
        assert_eq!(ws.apikey_current.endpoint_catalog.get("/control/console/"), Some(&true));
        assert_eq!(
            ws.apikey_current
                .duty_endpoints
                .get("/control/player/inventory"),
            Some(&EndpointGrant::Allow(false))
        );
        assert_eq!(ws.apikey_current.raw_keys.len(), 1);
    }
}
