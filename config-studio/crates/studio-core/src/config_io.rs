//! YAML configuration reading, conversion, and module-filtered rendering.

use std::collections::BTreeMap;
use std::fs;
use std::path::Path;

use crate::schema::{
    format_float, ConfigFileSchema, ConfigSectionSchema, FieldSchema, FieldType, FieldValue,
    StudioSchema,
};
use crate::{StudioError, StudioResult};

/// Returns whether a configuration file is active given the installed module state map.
///
/// Files without a bound module (such as `sldata`) are always enabled.
pub fn is_file_enabled(
    file_schema: &ConfigFileSchema,
    installed_modules: &BTreeMap<String, bool>,
) -> bool {
    match file_schema.module.as_deref() {
        Some(mod_id) => installed_modules.get(mod_id).copied().unwrap_or(false),
        None => true,
    }
}

/// Returns whether a configuration section is active given the installed module state map.
///
/// Sections without a bound module are always enabled.
pub fn is_section_enabled(
    section: &ConfigSectionSchema,
    installed_modules: &BTreeMap<String, bool>,
) -> bool {
    match section.module.as_deref() {
        Some(mod_id) => installed_modules.get(mod_id).copied().unwrap_or(false),
        None => true,
    }
}

/// Loads configuration values for `file_id` from `configs_dir/<file.path>`.
///
/// If `configs_dir` is `None` or the target file does not exist on disk, falls back
/// cleanly to the schema defaults.
pub fn load_file_values(
    schema: &StudioSchema,
    configs_dir: Option<&Path>,
    file_id: &str,
) -> StudioResult<BTreeMap<String, FieldValue>> {
    let file_schema = schema
        .file_by_id(file_id)
        .ok_or_else(|| StudioError::UnknownFile(file_id.to_string()))?;

    let Some(base_dir) = configs_dir else {
        return Ok(schema.default_values_for_file(file_id));
    };

    let target_path = base_dir.join(&file_schema.path);
    if !target_path.is_file() {
        return Ok(schema.default_values_for_file(file_id));
    }

    let raw_yaml = fs::read_to_string(&target_path)?;
    parse_yaml_for_file(schema, file_id, &raw_yaml)
}

/// Parses a YAML string into a map of schema-validated `FieldValue` entries for `file_id`.
///
/// Missing keys inherit schema defaults; unknown keys are ignored for forward compatibility.
pub fn parse_yaml_for_file(
    schema: &StudioSchema,
    file_id: &str,
    yaml_text: &str,
) -> StudioResult<BTreeMap<String, FieldValue>> {
    let file_schema = schema
        .file_by_id(file_id)
        .ok_or_else(|| StudioError::UnknownFile(file_id.to_string()))?;

    let mut result = schema.default_values_for_file(file_id);

    let trimmed = yaml_text.trim();
    if trimmed.is_empty() {
        return Ok(result);
    }

    let parsed: serde_yaml::Value =
        serde_yaml::from_str(yaml_text).map_err(|e| StudioError::YamlParse(e.to_string()))?;

    let mapping = match parsed {
        serde_yaml::Value::Null => return Ok(result),
        serde_yaml::Value::Mapping(map) => map,
        other => {
            return Err(StudioError::YamlParse(format!(
                "期望 YAML 顶层为键值映射，实际为 {:?}",
                other
            )));
        }
    };

    let field_lookup: BTreeMap<&str, &FieldSchema> = file_schema
        .sections
        .iter()
        .flat_map(|s| s.fields.iter())
        .map(|f| (f.key.as_str(), f))
        .collect();

    for (k, v) in mapping {
        let Some(key_str) = k.as_str() else {
            continue;
        };
        let Some(field) = field_lookup.get(key_str) else {
            // Ignore unknown keys to remain compatible with extra user/plugin keys.
            continue;
        };
        if let Some(converted) = yaml_value_to_field_value(&v, field.field_type) {
            result.insert(key_str.to_string(), converted);
        }
    }

    Ok(result)
}

fn yaml_value_to_field_value(value: &serde_yaml::Value, field_type: FieldType) -> Option<FieldValue> {
    match field_type {
        FieldType::Bool => match value {
            serde_yaml::Value::Bool(b) => Some(FieldValue::Bool(*b)),
            serde_yaml::Value::String(s) => match s.trim().to_ascii_lowercase().as_str() {
                "true" | "yes" | "on" | "1" => Some(FieldValue::Bool(true)),
                "false" | "no" | "off" | "0" => Some(FieldValue::Bool(false)),
                _ => None,
            },
            serde_yaml::Value::Number(n) => n.as_i64().map(|i| FieldValue::Bool(i != 0)),
            _ => None,
        },
        FieldType::Int => match value {
            serde_yaml::Value::Number(n) => n
                .as_i64()
                .or_else(|| n.as_u64().and_then(|u| i64::try_from(u).ok()))
                .or_else(|| n.as_f64().map(|f| f as i64))
                .map(FieldValue::Int),
            serde_yaml::Value::String(s) => s.trim().parse::<i64>().ok().map(FieldValue::Int),
            _ => None,
        },
        FieldType::Float => match value {
            serde_yaml::Value::Number(n) => n
                .as_f64()
                .filter(|f| f.is_finite())
                .map(FieldValue::Float),
            serde_yaml::Value::String(s) => s
                .trim()
                .parse::<f64>()
                .ok()
                .filter(|f| f.is_finite())
                .map(FieldValue::Float),
            _ => None,
        },
        FieldType::Enum | FieldType::String | FieldType::Secret => match value {
            serde_yaml::Value::String(s) => Some(FieldValue::String(s.clone())),
            serde_yaml::Value::Null => Some(FieldValue::String(String::new())),
            serde_yaml::Value::Bool(b) => Some(FieldValue::String(b.to_string())),
            serde_yaml::Value::Number(n) => Some(FieldValue::String(n.to_string())),
            _ => None,
        },
        FieldType::List => match value {
            serde_yaml::Value::Sequence(seq) => {
                let items = seq
                    .iter()
                    .filter_map(|item| match item {
                        serde_yaml::Value::String(s) => Some(s.clone()),
                        serde_yaml::Value::Number(n) => Some(n.to_string()),
                        serde_yaml::Value::Bool(b) => Some(b.to_string()),
                        _ => None,
                    })
                    .collect();
                Some(FieldValue::List(items))
            }
            serde_yaml::Value::Null => Some(FieldValue::List(Vec::new())),
            serde_yaml::Value::String(s) => {
                if s.trim().is_empty() {
                    Some(FieldValue::List(Vec::new()))
                } else {
                    Some(FieldValue::List(vec![s.clone()]))
                }
            }
            _ => None,
        },
    }
}

/// Renders a valid YAML `config.yml` document strictly following schema ordering.
///
/// - Sections bound to an uninstalled module are omitted completely.
/// - Independent files (`echo`, `hitinf`) whose module is not installed emit only a
///   header comment noting that the module is uninstalled and skipped.
pub fn render_yaml(
    schema: &StudioSchema,
    file_id: &str,
    values: &BTreeMap<String, FieldValue>,
    installed_modules: &BTreeMap<String, bool>,
) -> StudioResult<String> {
    let file_schema = schema
        .file_by_id(file_id)
        .ok_or_else(|| StudioError::UnknownFile(file_id.to_string()))?;

    let mut out = String::new();
    out.push_str(&format!("# {} 配置文件\n", file_schema.path));
    out.push_str("# 由 SLDataAPI Config Studio 自动生成（作者：DNTOF）\n");

    if !is_file_enabled(file_schema, installed_modules) {
        let mod_name = file_schema
            .module
            .as_deref()
            .and_then(|id| schema.module_by_id(id))
            .map(|m| m.name.as_str())
            .or(file_schema.module.as_deref())
            .unwrap_or("未知模块");
        out.push_str(&format!(
            "# 模块 {} 未安装，已跳过写入本配置文件。\n",
            mod_name
        ));
        return Ok(out);
    }

    for section in &file_schema.sections {
        if !is_section_enabled(section, installed_modules) {
            continue;
        }
        if section.fields.is_empty() {
            continue;
        }

        out.push('\n');
        out.push_str(&format!("# === {} ===\n", section.title));
        if let Some(note) = section.note.as_deref() {
            for line in note.lines() {
                out.push_str(&format!("# {line}\n"));
            }
        }

        for field in &section.fields {
            let value = values.get(&field.key).unwrap_or(&field.value);
            write_yaml_entry(&mut out, &field.key, value);
        }
    }

    if !out.ends_with('\n') {
        out.push('\n');
    }

    Ok(out)
}

fn write_yaml_entry(out: &mut String, key: &str, value: &FieldValue) {
    match value {
        FieldValue::Bool(b) => {
            out.push_str(&format!("{key}: {}\n", if *b { "true" } else { "false" }));
        }
        FieldValue::Int(i) => {
            out.push_str(&format!("{key}: {i}\n"));
        }
        FieldValue::Float(f) => {
            out.push_str(&format!("{key}: {}\n", format_float(*f)));
        }
        FieldValue::String(s) => {
            out.push_str(&format!("{key}: {}\n", format_yaml_scalar(s)));
        }
        FieldValue::List(items) => {
            if items.is_empty() {
                out.push_str(&format!("{key}: []\n"));
            } else {
                out.push_str(&format!("{key}:\n"));
                for item in items {
                    out.push_str(&format!("  - {}\n", format_yaml_scalar(item)));
                }
            }
        }
    }
}

/// Formats a string as a safe YAML scalar, quoting when required to preserve exact value.
pub(crate) fn format_yaml_scalar(s: &str) -> String {
    if needs_yaml_quotes(s) {
        let mut quoted = String::with_capacity(s.len() + 2);
        quoted.push('"');
        for ch in s.chars() {
            match ch {
                '\\' => quoted.push_str("\\\\"),
                '"' => quoted.push_str("\\\""),
                '\n' => quoted.push_str("\\n"),
                '\r' => quoted.push_str("\\r"),
                '\t' => quoted.push_str("\\t"),
                c if c.is_control() => {
                    quoted.push_str(&format!("\\u{:04x}", c as u32));
                }
                c => quoted.push(c),
            }
        }
        quoted.push('"');
        quoted
    } else {
        s.to_string()
    }
}

fn needs_yaml_quotes(s: &str) -> bool {
    if s.is_empty() {
        return true;
    }
    if s.starts_with(char::is_whitespace) || s.ends_with(char::is_whitespace) {
        return true;
    }
    if s.contains('\n') || s.contains('\r') || s.contains('\t') {
        return true;
    }
    if s.chars().any(char::is_control) {
        return true;
    }

    let lower = s.to_ascii_lowercase();
    if matches!(
        lower.as_str(),
        "true" | "false" | "null" | "~" | "yes" | "no" | "on" | "off" | "y" | "n"
    ) {
        return true;
    }

    // Numeric strings must be quoted so YAML parsers keep them as strings.
    if s.parse::<i64>().is_ok() || s.parse::<f64>().is_ok() {
        return true;
    }

    // Check characters that carry special meaning in YAML plain scalars.
    if let Some(first) = s.chars().next() {
        if matches!(
            first,
            '-' | '?' | ':' | '[' | ']' | '{' | '}' | ',' | '&' | '*' | '!' | '|' | '>' | '\''
                | '"' | '%' | '@' | '`' | '#' | '\\'
        ) {
            return true;
        }
    }

    if s.contains(": ")
        || s.contains(" #")
        || s.ends_with(':')
        || s.contains('#')
        || s.contains('[')
        || s.contains(']')
        || s.contains('{')
        || s.contains('}')
        || s.contains(',')
        || s.contains('&')
        || s.contains('*')
        || s.contains('!')
        || s.contains('|')
        || s.contains('>')
        || s.contains('\'')
        || s.contains('"')
        || s.contains('%')
        || s.contains('@')
        || s.contains('`')
        || s.contains('\\')
    {
        return true;
    }

    false
}

#[cfg(test)]
mod tests {
    use super::*;

    fn all_modules_installed(schema: &StudioSchema, installed: bool) -> BTreeMap<String, bool> {
        schema
            .modules
            .iter()
            .map(|m| (m.id.clone(), installed))
            .collect()
    }

    #[test]
    fn yaml_roundtrip_all_files_and_special_values() {
        let schema = StudioSchema::load_embedded().expect("schema");
        let installed = all_modules_installed(&schema, true);

        for file_id in ["sldata", "echo", "hitinf"] {
            let mut values = schema.default_values_for_file(file_id);
            if file_id == "sldata" {
                values.insert("debug".into(), FieldValue::Bool(true));
                values.insert("http_port".into(), FieldValue::Int(9091));
                values.insert(
                    "verify_token".into(),
                    FieldValue::String("P@ss:word#123 \"quoted\"\\end".into()),
                );
                values.insert(
                    "log_directory".into(),
                    FieldValue::String("C:\\Server\\Logs".into()),
                );
                values.insert(
                    "trusted_proxies".into(),
                    FieldValue::List(vec!["127.0.0.1".into(), "10.0.0.0/8".into()]),
                );
            } else if file_id == "echo" {
                values.insert(
                    "access_token".into(),
                    FieldValue::String("true".into()),
                );
                values.insert(
                    "access_tokens".into(),
                    FieldValue::List(vec!["tok-a:1".into(), "tok-b#2".into()]),
                );
            } else if file_id == "hitinf" {
                values.insert(
                    "display_kit_hud_duration_seconds".into(),
                    FieldValue::Float(7.5),
                );
                values.insert(
                    "display_kit_hud_scale".into(),
                    FieldValue::Float(1.0),
                );
            }

            let yaml = render_yaml(&schema, file_id, &values, &installed).expect("render");
            let parsed = parse_yaml_for_file(&schema, file_id, &yaml).expect("parse");
            assert_eq!(parsed, values, "roundtrip mismatch for {file_id}");
        }
    }

    #[test]
    fn uninstalled_modules_are_excluded_from_yaml() {
        let schema = StudioSchema::load_embedded().expect("schema");
        let mut installed = all_modules_installed(&schema, false);
        installed.insert("replay".into(), true);

        let sldata_values = schema.default_values_for_file("sldata");
        let sldata_yaml = render_yaml(&schema, "sldata", &sldata_values, &installed).expect("render");
        // Core and installed replay keys are emitted.
        assert!(sldata_yaml.contains("http_port: 8081"));
        assert!(sldata_yaml.contains("round_replay: true"));
        // Uninstalled submodule keys must NOT be emitted.
        assert!(!sldata_yaml.contains("danger_zone_enabled:"));
        assert!(!sldata_yaml.contains("webdav_upload_enabled:"));
        assert!(!sldata_yaml.contains("voice_port:"));
        assert!(!sldata_yaml.contains("hitbox_stats_enabled:"));

        // Independent plugin files whose modules are uninstalled emit only header comments.
        let echo_values = schema.default_values_for_file("echo");
        let echo_yaml = render_yaml(&schema, "echo", &echo_values, &installed).expect("render");
        assert!(echo_yaml.contains("未安装"));
        assert!(!echo_yaml.contains("voice_port:"));

        let hitinf_values = schema.default_values_for_file("hitinf");
        let hitinf_yaml = render_yaml(&schema, "hitinf", &hitinf_values, &installed).expect("render");
        assert!(hitinf_yaml.contains("未安装"));
        assert!(!hitinf_yaml.contains("max_players:"));
    }

    #[test]
    fn unknown_yaml_keys_ignored_and_missing_file_uses_defaults() {
        let schema = StudioSchema::load_embedded().expect("schema");
        let yaml = "debug: true\nfuture_unknown_key: 123\n";
        let parsed = parse_yaml_for_file(&schema, "sldata", yaml).expect("parse");
        assert_eq!(parsed.get("debug"), Some(&FieldValue::Bool(true)));
        assert!(!parsed.contains_key("future_unknown_key"));
        assert_eq!(parsed.len(), 74);

        let defaults = load_file_values(&schema, None, "hitinf").expect("defaults");
        assert_eq!(defaults.len(), 20);

        // Float fields accept integer YAML scalars and ignore non-finite values.
        let float_yaml = "display_kit_hud_duration_seconds: 8\ndisplay_kit_hud_scale: .nan\ndisplay_kit_hud_fade_in_seconds: \"0.35\"\n";
        let parsed_hitinf = parse_yaml_for_file(&schema, "hitinf", float_yaml).expect("parse hitinf");
        assert_eq!(
            parsed_hitinf.get("display_kit_hud_duration_seconds"),
            Some(&FieldValue::Float(8.0))
        );
        assert_eq!(
            parsed_hitinf.get("display_kit_hud_scale"),
            Some(&FieldValue::Float(1.0))
        );
        assert_eq!(
            parsed_hitinf.get("display_kit_hud_fade_in_seconds"),
            Some(&FieldValue::Float(0.35))
        );
    }
}
