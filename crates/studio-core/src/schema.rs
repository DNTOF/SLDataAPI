//! Compile-time embedded configuration schema and strongly-typed accessors.

use std::collections::BTreeMap;

use serde::{Deserialize, Serialize};

use crate::{StudioError, StudioResult};

/// Embedded `schema.json` compiled directly into the binary with zero external file dependency.
pub const EMBEDDED_SCHEMA_JSON: &str = include_str!("../assets/schema.json");

/// A single DisplayKit constant triple: `(name, default_value, description)`.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DisplayKitConstant(pub String, pub String, pub String);

impl DisplayKitConstant {
    pub fn name(&self) -> &str {
        &self.0
    }

    pub fn value(&self) -> &str {
        &self.1
    }

    pub fn desc(&self) -> &str {
        &self.2
    }
}

/// Root schema document describing all configuration files, modules, and DisplayKit constants.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct StudioSchema {
    pub schema: String,
    #[serde(default)]
    pub example: bool,
    pub generated_by: String,
    pub plugins_dir: String,
    pub modules_dir: String,
    pub files: Vec<ConfigFileSchema>,
    pub modules: Vec<ModuleSchema>,
    #[serde(default)]
    pub displaykit_constants: Vec<DisplayKitConstant>,
}

/// Schema for a single YAML configuration file (e.g. `sldata`, `echo`, `hitinf`).
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ConfigFileSchema {
    pub id: String,
    pub path: String,
    #[serde(default)]
    pub download: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub module: Option<String>,
    pub sections: Vec<ConfigSectionSchema>,
}

/// Logical section grouping within a configuration file.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ConfigSectionSchema {
    pub title: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub module: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub note: Option<String>,
    #[serde(default)]
    pub fields: Vec<FieldSchema>,
}

/// Supported schema field types.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum FieldType {
    Bool,
    Int,
    Float,
    Enum,
    String,
    Secret,
    List,
}

impl FieldType {
    pub fn as_str(self) -> &'static str {
        match self {
            FieldType::Bool => "bool",
            FieldType::Int => "int",
            FieldType::Float => "float",
            FieldType::Enum => "enum",
            FieldType::String => "string",
            FieldType::Secret => "secret",
            FieldType::List => "list",
        }
    }
}

fn canonical_f64_bits(v: f64) -> u64 {
    if v == 0.0 {
        0.0f64.to_bits()
    } else if v.is_nan() {
        f64::NAN.to_bits()
    } else {
        v.to_bits()
    }
}

/// Formats a finite `f64` preserving at least one decimal place (e.g. `5.0`, `0.7`).
pub fn format_float(v: f64) -> String {
    let normalized = if v == 0.0 { 0.0 } else { v };
    let s = normalized.to_string();
    if s.contains('.') || s.contains('e') || s.contains('E') {
        s
    } else {
        format!("{s}.0")
    }
}

/// Runtime value for a configuration field.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(untagged)]
pub enum FieldValue {
    Bool(bool),
    Int(i64),
    Float(f64),
    String(String),
    List(Vec<String>),
}

impl PartialEq for FieldValue {
    fn eq(&self, other: &Self) -> bool {
        match (self, other) {
            (FieldValue::Bool(a), FieldValue::Bool(b)) => a == b,
            (FieldValue::Int(a), FieldValue::Int(b)) => a == b,
            (FieldValue::Float(a), FieldValue::Float(b)) => {
                canonical_f64_bits(*a) == canonical_f64_bits(*b)
            }
            (FieldValue::String(a), FieldValue::String(b)) => a == b,
            (FieldValue::List(a), FieldValue::List(b)) => a == b,
            _ => false,
        }
    }
}

impl Eq for FieldValue {}

impl FieldValue {
    pub fn as_bool(&self) -> Option<bool> {
        match self {
            FieldValue::Bool(v) => Some(*v),
            _ => None,
        }
    }

    pub fn as_int(&self) -> Option<i64> {
        match self {
            FieldValue::Int(v) => Some(*v),
            _ => None,
        }
    }

    pub fn as_float(&self) -> Option<f64> {
        match self {
            FieldValue::Float(v) => Some(*v),
            FieldValue::Int(v) => Some(*v as f64),
            _ => None,
        }
    }

    pub fn as_str(&self) -> Option<&str> {
        match self {
            FieldValue::String(v) => Some(v.as_str()),
            _ => None,
        }
    }

    pub fn as_list(&self) -> Option<&[String]> {
        match self {
            FieldValue::List(v) => Some(v.as_slice()),
            _ => None,
        }
    }

    pub fn matches_type(&self, field_type: FieldType) -> bool {
        match field_type {
            FieldType::Bool => matches!(self, FieldValue::Bool(_)),
            FieldType::Int => matches!(self, FieldValue::Int(_)),
            FieldType::Float => matches!(self, FieldValue::Float(v) if v.is_finite()),
            FieldType::Enum | FieldType::String | FieldType::Secret => {
                matches!(self, FieldValue::String(_))
            }
            FieldType::List => matches!(self, FieldValue::List(_)),
        }
    }

    pub fn to_display_string(&self) -> String {
        match self {
            FieldValue::Bool(v) => v.to_string(),
            FieldValue::Int(v) => v.to_string(),
            FieldValue::Float(v) => format_float(*v),
            FieldValue::String(v) => v.clone(),
            FieldValue::List(items) => items.join(", "),
        }
    }
}

/// Schema definition for a single configuration key.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct FieldSchema {
    pub key: String,
    #[serde(rename = "type")]
    pub field_type: FieldType,
    pub value: FieldValue,
    pub label: String,
    #[serde(default)]
    pub desc: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub min: Option<i64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub max: Option<i64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub min_float: Option<f64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub max_float: Option<f64>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub options: Vec<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub placeholder: Option<String>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub bytes: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub only15: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub restart: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub deprecated: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub danger: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub note: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub module: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub binding: Option<String>,
}

impl PartialEq for FieldSchema {
    fn eq(&self, other: &Self) -> bool {
        let Self {
            key,
            field_type,
            value,
            label,
            desc,
            min,
            max,
            min_float,
            max_float,
            options,
            placeholder,
            bytes,
            only15,
            restart,
            deprecated,
            danger,
            note,
            module,
            binding,
        } = self;
        key == &other.key
            && field_type == &other.field_type
            && value == &other.value
            && label == &other.label
            && desc == &other.desc
            && min == &other.min
            && max == &other.max
            && min_float.map(canonical_f64_bits) == other.min_float.map(canonical_f64_bits)
            && max_float.map(canonical_f64_bits) == other.max_float.map(canonical_f64_bits)
            && options == &other.options
            && placeholder == &other.placeholder
            && bytes == &other.bytes
            && only15 == &other.only15
            && restart == &other.restart
            && deprecated == &other.deprecated
            && danger == &other.danger
            && note == &other.note
            && module == &other.module
            && binding == &other.binding
    }
}

impl Eq for FieldSchema {}

impl FieldSchema {
    /// Returns a cloned copy of the schema-defined default value.
    pub fn default_value(&self) -> FieldValue {
        self.value.clone()
    }
}

/// Schema metadata for an installable module or companion plugin.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ModuleSchema {
    pub id: String,
    pub name: String,
    pub short: String,
    pub kind: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub module_id: Option<String>,
    pub repo: String,
    pub releases: String,
    pub license: String,
    pub config_path: String,
    pub asset_prefix: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub binding: Option<String>,
    #[serde(default)]
    pub desc: String,
}

impl ModuleSchema {
    pub fn is_submodule(&self) -> bool {
        self.kind == "submodule"
    }

    pub fn is_independent(&self) -> bool {
        self.kind == "independent"
    }
}

impl StudioSchema {
    /// Loads the embedded schema compiled into `studio-core`.
    pub fn load_embedded() -> StudioResult<Self> {
        Self::from_json_str(EMBEDDED_SCHEMA_JSON)
    }

    /// Deserializes a schema from a JSON string.
    pub fn from_json_str(raw: &str) -> StudioResult<Self> {
        serde_json::from_str(raw).map_err(|e| StudioError::SchemaParse(e.to_string()))
    }

    /// Total number of configuration keys across all files (must be 112 for the embedded schema).
    pub fn total_field_count(&self) -> usize {
        self.files
            .iter()
            .flat_map(|f| f.sections.iter())
            .map(|s| s.fields.len())
            .sum()
    }

    /// Looks up a file schema by its id (`sldata`, `echo`, `hitinf`).
    pub fn file_by_id(&self, file_id: &str) -> Option<&ConfigFileSchema> {
        self.files.iter().find(|f| f.id == file_id)
    }

    /// Returns all field schemas belonging to the specified file, in schema order.
    pub fn fields_for_file(&self, file_id: &str) -> Vec<&FieldSchema> {
        self.file_by_id(file_id)
            .map(|file| {
                file.sections
                    .iter()
                    .flat_map(|section| section.fields.iter())
                    .collect()
            })
            .unwrap_or_default()
    }

    /// Finds a specific field schema by file id and configuration key.
    pub fn find_field(&self, file_id: &str, key: &str) -> Option<&FieldSchema> {
        self.file_by_id(file_id).and_then(|file| {
            file.sections
                .iter()
                .flat_map(|section| section.fields.iter())
                .find(|field| field.key == key)
        })
    }

    /// Looks up a module schema by id (`danger`, `replay`, `displaykit`, `webdav`, `map`, `slplayer`, `reports`, `echo`, `hitinf`).
    pub fn module_by_id(&self, id: &str) -> Option<&ModuleSchema> {
        self.modules.iter().find(|m| m.id == id)
    }

    /// Returns the default value of a specific field, if it exists.
    pub fn default_value(&self, file_id: &str, key: &str) -> Option<FieldValue> {
        self.find_field(file_id, key).map(FieldSchema::default_value)
    }

    /// Builds a map of all default values for a given file id.
    pub fn default_values_for_file(&self, file_id: &str) -> BTreeMap<String, FieldValue> {
        self.fields_for_file(file_id)
            .into_iter()
            .map(|field| (field.key.clone(), field.default_value()))
            .collect()
    }

    /// Resolves the effective owning module id for a field, checking field -> section -> file.
    pub fn field_module(&self, file_id: &str, key: &str) -> Option<&str> {
        let file = self.file_by_id(file_id)?;
        for section in &file.sections {
            if let Some(field) = section.fields.iter().find(|f| f.key == key) {
                return field
                    .module
                    .as_deref()
                    .or(section.module.as_deref())
                    .or(file.module.as_deref());
            }
        }
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn embedded_schema_counts_and_modules() {
        let schema = StudioSchema::load_embedded().expect("embedded schema should parse");
        assert_eq!(schema.total_field_count(), 112);
        assert_eq!(schema.fields_for_file("sldata").len(), 74);
        assert_eq!(schema.fields_for_file("echo").len(), 18);
        assert_eq!(schema.fields_for_file("hitinf").len(), 20);
        assert_eq!(schema.modules.len(), 9);
        assert_eq!(schema.displaykit_constants.len(), 8);

        for id in ["danger", "replay", "displaykit", "webdav", "map", "slplayer", "reports", "echo", "hitinf"] {
            assert!(schema.module_by_id(id).is_some(), "missing module {id}");
        }

        assert_eq!(schema.displaykit_constants[0].name(), "MaxManagedCanvases");
        assert_eq!(schema.displaykit_constants[0].value(), "16");

        let hud_dur = schema
            .find_field("hitinf", "display_kit_hud_duration_seconds")
            .expect("display_kit_hud_duration_seconds missing");
        assert_eq!(hud_dur.field_type, FieldType::Float);
        assert_eq!(hud_dur.value, FieldValue::Float(5.0));
        assert_eq!(hud_dur.min_float, Some(0.5));
        assert_eq!(hud_dur.max_float, Some(30.0));
        assert!(hud_dur.only15);

        let echo_bridge = schema
            .find_field("echo", "sl_data_api_bridge_enabled")
            .expect("echo bridge missing");
        assert!(echo_bridge.restart);

        // danger_recordings_enabled remains in SLDataAPI Config.cs and must stay in schema.
        assert!(schema
            .find_field("sldata", "danger_recordings_enabled")
            .is_some());
    }

    #[test]
    fn optional_fields_and_roundtrip_json() {
        let schema = StudioSchema::load_embedded().expect("embedded schema should parse");

        let http_port = schema
            .find_field("sldata", "http_port")
            .expect("http_port missing");
        assert_eq!(http_port.field_type, FieldType::Int);
        assert_eq!(http_port.min, Some(1));
        assert_eq!(http_port.max, Some(65535));
        assert!(http_port.restart);
        assert_eq!(schema.default_value("sldata", "http_port"), Some(FieldValue::Int(8081)));

        let tls_mode = schema
            .find_field("sldata", "tls_mode")
            .expect("tls_mode missing");
        assert_eq!(tls_mode.field_type, FieldType::Enum);
        assert_eq!(tls_mode.options, vec!["off", "optional", "required"]);

        let danger_flag = schema
            .find_field("sldata", "danger_zone_enabled")
            .expect("danger_zone_enabled missing");
        assert!(danger_flag.danger);
        assert_eq!(schema.field_module("sldata", "danger_zone_enabled"), Some("danger"));

        let control_token = schema
            .find_field("sldata", "control_token")
            .expect("control_token missing");
        assert!(control_token.deprecated);
        assert_eq!(control_token.field_type, FieldType::Secret);

        assert!(schema
            .find_field("sldata", "auto_update_compat_allow_prerelease")
            .is_none());
        let hitreg_compat = schema
            .find_field("sldata", "hitbox_fine_use_hitreg_event")
            .expect("hitbox_fine_use_hitreg_event missing");
        assert!(hitreg_compat.only15);

        let log_dir = schema
            .find_field("sldata", "log_directory")
            .expect("log_directory missing");
        assert!(log_dir.placeholder.is_some());

        let log_bytes = schema
            .find_field("sldata", "log_warn_total_bytes")
            .expect("log_warn_total_bytes missing");
        assert!(log_bytes.bytes);

        let danger_mod = schema.module_by_id("danger").expect("danger module missing");
        assert!(danger_mod.binding.is_some());
        assert!(danger_mod.is_submodule());

        let echo_mod = schema.module_by_id("echo").expect("echo module missing");
        assert!(echo_mod.is_independent());
        assert_eq!(schema.field_module("echo", "voice_port"), Some("echo"));

        let reencoded = serde_json::to_string(&schema).expect("serialize schema");
        let reparsed = StudioSchema::from_json_str(&reencoded).expect("re-parse schema");
        assert_eq!(reparsed.total_field_count(), 112);
        assert_eq!(reparsed.modules.len(), 9);
        assert_eq!(reparsed.displaykit_constants.len(), 8);
        assert_eq!(reparsed, schema);
        assert_eq!(FieldValue::Float(-0.0), FieldValue::Float(0.0));
        assert!(!FieldValue::Float(f64::NAN).matches_type(FieldType::Float));
        assert!(!FieldValue::Float(f64::INFINITY).matches_type(FieldType::Float));
    }

    #[test]
    fn custom_field_note_and_binding_deserialize() {
        let json = r#"{
            "key": "custom_flag",
            "type": "bool",
            "value": true,
            "label": "测试开关",
            "desc": "用于校验可选字段。",
            "note": "额外提示",
            "module": "danger",
            "binding": "core"
        }"#;
        let field: FieldSchema = serde_json::from_str(json).expect("field parse");
        assert_eq!(field.note.as_deref(), Some("额外提示"));
        assert_eq!(field.module.as_deref(), Some("danger"));
        assert_eq!(field.binding.as_deref(), Some("core"));
        assert_eq!(field.default_value(), FieldValue::Bool(true));
    }
}
