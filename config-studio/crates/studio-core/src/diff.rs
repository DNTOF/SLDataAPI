//! Unified diff generation and modified-key statistics.

use std::collections::BTreeMap;

use serde::{Deserialize, Serialize};
use similar::{ChangeTag, TextDiff};

use crate::schema::{FieldValue, StudioSchema};

/// Line classification for a unified diff.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub enum DiffKind {
    Context,
    Added,
    Removed,
}

/// Structured single line from a unified diff.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DiffLine {
    pub kind: DiffKind,
    pub text: String,
}

impl DiffLine {
    pub fn prefix(&self) -> char {
        match self.kind {
            DiffKind::Context => ' ',
            DiffKind::Added => '+',
            DiffKind::Removed => '-',
        }
    }
}

/// Computes structured unified diff lines between `baseline_yaml` and `current_yaml`
/// with a default context radius of 3 lines.
///
/// Returns an empty vector when the two inputs are identical.
pub fn compute_diff_lines(baseline_yaml: &str, current_yaml: &str) -> Vec<DiffLine> {
    compute_diff_lines_with_context(baseline_yaml, current_yaml, 3)
}

/// Computes structured unified diff lines with a custom context radius.
pub fn compute_diff_lines_with_context(
    baseline_yaml: &str,
    current_yaml: &str,
    context_radius: usize,
) -> Vec<DiffLine> {
    if baseline_yaml == current_yaml {
        return Vec::new();
    }

    let diff = TextDiff::from_lines(baseline_yaml, current_yaml);
    let mut lines = Vec::new();

    for group in diff.grouped_ops(context_radius) {
        if !lines.is_empty() {
            lines.push(DiffLine {
                kind: DiffKind::Context,
                text: "...".to_string(),
            });
        }
        for op in group {
            for change in diff.iter_changes(&op) {
                let kind = match change.tag() {
                    ChangeTag::Equal => DiffKind::Context,
                    ChangeTag::Delete => DiffKind::Removed,
                    ChangeTag::Insert => DiffKind::Added,
                };
                let text = change
                    .value()
                    .trim_end_matches('\n')
                    .trim_end_matches('\r')
                    .to_string();
                lines.push(DiffLine { kind, text });
            }
        }
    }

    lines
}

/// Renders a standard plain-text unified diff with `--- a/<path>` and `+++ b/<path>` headers.
pub fn format_unified_diff(file_path: &str, baseline_yaml: &str, current_yaml: &str) -> String {
    if baseline_yaml == current_yaml {
        return String::new();
    }
    let diff = TextDiff::from_lines(baseline_yaml, current_yaml);
    diff.unified_diff()
        .context_radius(3)
        .header(&format!("a/{file_path}"), &format!("b/{file_path}"))
        .to_string()
}

/// Formats structured `DiffLine` items back into prefixed plain text.
pub fn format_diff_lines(lines: &[DiffLine]) -> String {
    let mut out = String::new();
    for line in lines {
        out.push(line.prefix());
        out.push_str(&line.text);
        out.push('\n');
    }
    out
}

/// Returns the list of modified configuration keys for a single file, in schema order.
///
/// When `installed_modules` is provided, keys belonging to uninstalled modules are excluded.
pub fn modified_keys_for_file(
    schema: &StudioSchema,
    file_id: &str,
    baseline: &BTreeMap<String, FieldValue>,
    current: &BTreeMap<String, FieldValue>,
    installed_modules: Option<&BTreeMap<String, bool>>,
) -> Vec<String> {
    let Some(file_schema) = schema.file_by_id(file_id) else {
        return Vec::new();
    };

    if let Some(mods) = installed_modules {
        if let Some(file_mod) = file_schema.module.as_deref() {
            if !mods.get(file_mod).copied().unwrap_or(false) {
                return Vec::new();
            }
        }
    }

    let mut modified = Vec::new();
    for section in &file_schema.sections {
        if let Some(mods) = installed_modules {
            if let Some(sec_mod) = section.module.as_deref() {
                if !mods.get(sec_mod).copied().unwrap_or(false) {
                    continue;
                }
            }
        }
        for field in &section.fields {
            if let Some(mods) = installed_modules {
                if let Some(field_mod) = field.module.as_deref() {
                    if !mods.get(field_mod).copied().unwrap_or(false) {
                        continue;
                    }
                }
            }
            let base_val = baseline.get(&field.key).unwrap_or(&field.value);
            let curr_val = current.get(&field.key).unwrap_or(&field.value);
            if base_val != curr_val {
                modified.push(field.key.clone());
            }
        }
    }
    modified
}

/// Returns a per-file map of modified configuration keys across all files in `schema`.
pub fn modified_keys_summary(
    schema: &StudioSchema,
    baseline: &BTreeMap<String, BTreeMap<String, FieldValue>>,
    current: &BTreeMap<String, BTreeMap<String, FieldValue>>,
    installed_modules: Option<&BTreeMap<String, bool>>,
) -> BTreeMap<String, Vec<String>> {
    let empty = BTreeMap::new();
    let mut summary = BTreeMap::new();
    for file in &schema.files {
        let base_map = baseline.get(&file.id).unwrap_or(&empty);
        let curr_map = current.get(&file.id).unwrap_or(&empty);
        let keys = modified_keys_for_file(schema, &file.id, base_map, curr_map, installed_modules);
        summary.insert(file.id.clone(), keys);
    }
    summary
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn identical_inputs_produce_empty_diff() {
        let text = "debug: false\nhttp_port: 8081\n";
        assert!(compute_diff_lines(text, text).is_empty());
        assert!(format_unified_diff("SLDataAPI/config.yml", text, text).is_empty());
    }

    #[test]
    fn changed_inputs_produce_structured_and_plain_diff() {
        let base = "debug: false\nhttp_port: 8081\ntls_mode: optional\n";
        let curr = "debug: true\nhttp_port: 8081\ntls_mode: required\n";

        let lines = compute_diff_lines(base, curr);
        assert!(lines
            .iter()
            .any(|l| l.kind == DiffKind::Removed && l.text == "debug: false"));
        assert!(lines
            .iter()
            .any(|l| l.kind == DiffKind::Added && l.text == "debug: true"));
        assert!(lines
            .iter()
            .any(|l| l.kind == DiffKind::Context && l.text == "http_port: 8081"));

        let plain = format_unified_diff("SLDataAPI/config.yml", base, curr);
        assert!(plain.contains("--- a/SLDataAPI/config.yml"));
        assert!(plain.contains("+++ b/SLDataAPI/config.yml"));
        assert!(plain.contains("-debug: false"));
        assert!(plain.contains("+debug: true"));

        let formatted = format_diff_lines(&lines);
        assert!(formatted.contains("-debug: false\n"));
        assert!(formatted.contains("+debug: true\n"));
    }

    #[test]
    fn modified_key_stats_respect_installed_modules() {
        let schema = StudioSchema::load_embedded().expect("schema");
        let base = schema.default_values_for_file("sldata");
        let mut curr = base.clone();
        curr.insert("debug".into(), FieldValue::Bool(true));
        curr.insert("danger_zone_enabled".into(), FieldValue::Bool(true));

        let all_modified = modified_keys_for_file(&schema, "sldata", &base, &curr, None);
        assert_eq!(all_modified, vec!["debug", "danger_zone_enabled"]);

        let mut mods = BTreeMap::new();
        mods.insert("danger".into(), false);
        let filtered = modified_keys_for_file(&schema, "sldata", &base, &curr, Some(&mods));
        assert_eq!(filtered, vec!["debug"]);
    }
}
