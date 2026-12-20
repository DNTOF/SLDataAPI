//! Endpoint metadata catalog, API key ACL configuration parsing/rendering,
//! and dynamic endpoint URL/status resolution.
//!
//! Authored by DNTOF.

use std::collections::BTreeMap;
use std::fs;
use std::path::PathBuf;

use serde::{Deserialize, Serialize};

use crate::config_io::format_yaml_scalar;
use crate::schema::FieldValue;
use crate::workspace::StudioWorkspace;
use crate::{StudioError, StudioResult};

/// Logical file identifier used for `SLDataAPI/apikey.config` across workspace, diff, and backups.
pub const APIKEY_FILE_ID: &str = "apikey";
/// Relative path under `LabAPI/configs/<scope>/`.
pub const APIKEY_REL_PATH: &str = "SLDataAPI/apikey.config";
/// Current endpoint catalog schema version.
pub const CURRENT_CATALOG_VERSION: u32 = 2;

/// Default description for the built-in `duty` template.
pub const DEFAULT_DUTY_DESCRIPTION: &str =
    "值班：只读信息（含地图定位只读），不可执行管理命令";
/// Default description for the built-in `admin` template.
pub const DEFAULT_ADMIN_DESCRIPTION: &str =
    "管理：控制面全开（不含 /get_sl_data，数据口仍用 verify_token）";

/// Exact 26 default endpoint catalog entries in canonical output order,
/// matching `EndpointAcl.DefaultCatalog` in SLDataAPI.
pub const DEFAULT_CATALOG_ORDER: &[(&str, bool)] = &[
    ("/control/player/data", true),
    ("/control/player/role", true),
    ("/control/player/effects", true),
    ("/control/player/inventory", true),
    ("/control/player/candy", true),
    ("/control/moderation/", true),
    ("/control/admin/", true),
    ("/control/broadcast", true),
    ("/control/staffchat", true),
    ("/control/round/", true),
    ("/control/round", true),
    ("/control/dummies/", true),
    ("/control/map/", true),
    ("/control/cassie", true),
    ("/control/console/", false),
    ("/control/plugins", false),
    ("/control/plugins/", false),
    ("/control/files/", false),
    ("/control/adapted/", false),
    ("/control/logs", true),
    ("/control/logs/status", true),
    ("/control/reports", true),
    ("/control/audit/list", true),
    ("voice:/ws", true),
    ("voice:/status", true),
    ("ws:subscribe_events", true),
];

/// Permission grant for a single endpoint inside an API key template (such as `duty`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub enum EndpointGrant {
    Allow(bool),
    ReadWrite { read: bool, write: bool },
}

impl EndpointGrant {
    /// Human-readable Chinese label describing the effective mode.
    pub fn mode_label(&self) -> &'static str {
        match *self {
            EndpointGrant::Allow(true) | EndpointGrant::ReadWrite { read: true, write: true } => {
                "允许"
            }
            EndpointGrant::Allow(false)
            | EndpointGrant::ReadWrite {
                read: false,
                write: false,
            } => "禁止",
            EndpointGrant::ReadWrite {
                read: true,
                write: false,
            } => "只读",
            EndpointGrant::ReadWrite {
                read: false,
                write: true,
            } => "仅写",
        }
    }

    /// Returns whether read operations are allowed under this grant.
    pub fn permits_read(&self) -> bool {
        match *self {
            EndpointGrant::Allow(allow) => allow,
            EndpointGrant::ReadWrite { read, .. } => read,
        }
    }

    /// Returns whether write/mutating operations are allowed under this grant.
    pub fn permits_write(&self) -> bool {
        match *self {
            EndpointGrant::Allow(allow) => allow,
            EndpointGrant::ReadWrite { write, .. } => write,
        }
    }

    /// Cycles UI grant mode: `禁止 -> 只读 -> 允许 -> 禁止`.
    pub fn cycle_next(&self) -> Self {
        match *self {
            EndpointGrant::Allow(false)
            | EndpointGrant::ReadWrite {
                read: false,
                write: false,
            } => EndpointGrant::ReadWrite {
                read: true,
                write: false,
            },
            EndpointGrant::ReadWrite {
                read: true,
                write: false,
            }
            | EndpointGrant::ReadWrite {
                read: false,
                write: true,
            } => EndpointGrant::Allow(true),
            EndpointGrant::Allow(true) | EndpointGrant::ReadWrite { read: true, write: true } => {
                EndpointGrant::Allow(false)
            }
        }
    }

    /// Formats the grant as an inline YAML value (`true`, `false`, or `{ read: ..., write: ... }`).
    pub fn to_yaml_inline(&self) -> String {
        match *self {
            EndpointGrant::Allow(allow) => if allow { "true" } else { "false" }.to_string(),
            EndpointGrant::ReadWrite { read, write } => {
                format!("{{ read: {read}, write: {write} }}")
            }
        }
    }
}

/// Structured representation of `SLDataAPI/apikey.config`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct ApiKeyAclConfig {
    pub endpoint_catalog_version: u32,
    pub endpoint_catalog: BTreeMap<String, bool>,
    pub duty_description: String,
    pub duty_endpoints: BTreeMap<String, EndpointGrant>,
    pub extra_templates: BTreeMap<String, serde_yaml::Value>,
    pub raw_keys: Vec<serde_yaml::Value>,
}

impl Default for ApiKeyAclConfig {
    fn default() -> Self {
        let mut extra_templates = BTreeMap::new();
        extra_templates.insert("admin".to_string(), Self::default_admin_template());
        Self {
            endpoint_catalog_version: CURRENT_CATALOG_VERSION,
            endpoint_catalog: Self::default_catalog(),
            duty_description: DEFAULT_DUTY_DESCRIPTION.to_string(),
            duty_endpoints: Self::default_duty_endpoints(),
            extra_templates,
            raw_keys: Vec::new(),
        }
    }
}

impl ApiKeyAclConfig {
    /// Returns the default 26-entry `endpoint_catalog` map.
    pub fn default_catalog() -> BTreeMap<String, bool> {
        DEFAULT_CATALOG_ORDER
            .iter()
            .map(|(k, v)| ((*k).to_string(), *v))
            .collect()
    }

    /// Returns the default 26-entry `duty` template endpoints map,
    /// matching `EndpointAcl.DutyDefaults` in SLDataAPI.
    pub fn default_duty_endpoints() -> BTreeMap<String, EndpointGrant> {
        DEFAULT_CATALOG_ORDER
            .iter()
            .map(|(k, _)| {
                let grant = Self::default_duty_grant(k).unwrap_or(EndpointGrant::Allow(false));
                ((*k).to_string(), grant)
            })
            .collect()
    }

    /// Returns the default YAML value for the built-in `admin` template.
    pub fn default_admin_template() -> serde_yaml::Value {
        let mut map = serde_yaml::Mapping::new();
        map.insert(
            serde_yaml::Value::String("description".to_string()),
            serde_yaml::Value::String(DEFAULT_ADMIN_DESCRIPTION.to_string()),
        );
        map.insert(
            serde_yaml::Value::String("endpoints".to_string()),
            serde_yaml::Value::String("all_control_true".to_string()),
        );
        serde_yaml::Value::Mapping(map)
    }

    /// Returns the default catalog boolean for `key`, if it is one of the 26 built-in keys.
    pub fn default_catalog_value(key: &str) -> Option<bool> {
        DEFAULT_CATALOG_ORDER
            .iter()
            .find(|(k, _)| *k == key)
            .map(|(_, v)| *v)
    }

    /// Returns the default `duty` grant for `key`, if it is one of the 26 built-in keys.
    pub fn default_duty_grant(key: &str) -> Option<EndpointGrant> {
        if !DEFAULT_CATALOG_ORDER.iter().any(|(k, _)| *k == key) {
            return None;
        }
        let grant = match key {
            "/control/player/data"
            | "/control/map/"
            | "/control/round/"
            | "/control/round"
            | "/control/logs/status" => EndpointGrant::ReadWrite {
                read: true,
                write: false,
            },
            "/control/logs" | "ws:subscribe_events" => EndpointGrant::Allow(true),
            _ => EndpointGrant::Allow(false),
        };
        Some(grant)
    }
}

/// Parses `SLDataAPI/apikey.config` YAML text onto default ACL values.
///
/// - Applies v1 -> v2 migration when `endpoint_catalog_version < 2` and
///   `"/control/player/inventory"` is `false`.
/// - Preserves `admin`, user-defined custom templates, and all existing `keys` fingerprints
///   losslessly.
/// - Ignores any illegal redefinition of the reserved `root` template.
pub fn parse_apikey_config(yaml_text: &str) -> StudioResult<ApiKeyAclConfig> {
    let mut cfg = ApiKeyAclConfig::default();

    let trimmed = yaml_text.trim();
    if trimmed.is_empty() {
        return Ok(cfg);
    }

    let parsed: serde_yaml::Value =
        serde_yaml::from_str(yaml_text).map_err(|e| StudioError::YamlParse(e.to_string()))?;

    let mapping = match parsed {
        serde_yaml::Value::Null => return Ok(cfg),
        serde_yaml::Value::Mapping(map) => map,
        other => {
            return Err(StudioError::YamlParse(format!(
                "期望 apikey.config 顶层为键值映射，实际为 {:?}",
                other
            )));
        }
    };

    let catalog_val = get_mapping_ci(&mapping, "endpoint_catalog");
    let source_version: u32 = match get_mapping_ci(&mapping, "endpoint_catalog_version") {
        Some(v) => parse_u32(v).unwrap_or(0),
        None => {
            if catalog_val.is_some() {
                0
            } else {
                CURRENT_CATALOG_VERSION
            }
        }
    };

    if let Some(serde_yaml::Value::Mapping(cat_map)) = catalog_val {
        for (k, v) in cat_map {
            let Some(key_str) = k.as_str() else {
                continue;
            };
            if let Some(b) = parse_yaml_bool(v) {
                cfg.endpoint_catalog.insert(key_str.to_string(), b);
            }
        }
    }

    // Real SLDataAPI v1 -> v2 catalog migration for player inventory endpoint.
    if source_version < 2 && cfg.endpoint_catalog.get("/control/player/inventory") == Some(&false) {
        cfg.endpoint_catalog
            .insert("/control/player/inventory".to_string(), true);
    }
    cfg.endpoint_catalog_version = source_version.max(CURRENT_CATALOG_VERSION);

    if let Some(serde_yaml::Value::Mapping(tpl_map)) = get_mapping_ci(&mapping, "templates") {
        let mut parsed_extra = BTreeMap::new();
        for (k, v) in tpl_map {
            let Some(name) = k.as_str() else {
                continue;
            };
            if name.eq_ignore_ascii_case("root") {
                continue;
            }
            if name.eq_ignore_ascii_case("duty") {
                if let serde_yaml::Value::Mapping(duty_map) = v {
                    if let Some(serde_yaml::Value::String(desc)) =
                        get_mapping_ci(duty_map, "description")
                    {
                        cfg.duty_description = desc.clone();
                    }
                    if let Some(serde_yaml::Value::Mapping(ep_map)) =
                        get_mapping_ci(duty_map, "endpoints")
                    {
                        for (ep_k, ep_v) in ep_map {
                            let Some(ep_key) = ep_k.as_str() else {
                                continue;
                            };
                            if let Some(grant) = parse_endpoint_grant(ep_v) {
                                cfg.duty_endpoints.insert(ep_key.to_string(), grant);
                            }
                        }
                    }
                }
            } else {
                parsed_extra.insert(name.to_string(), v.clone());
            }
        }
        if !parsed_extra.is_empty() {
            cfg.extra_templates = parsed_extra;
        }
    }

    if let Some(serde_yaml::Value::Sequence(seq)) = get_mapping_ci(&mapping, "keys") {
        cfg.raw_keys = seq.clone();
    }

    Ok(cfg)
}

/// Loads `SLDataAPI/apikey.config` following the `read_dirs` priority order
/// (port directory first, then `global` fallback). Returns defaults and `None` if absent.
pub fn load_apikey_config(read_dirs: &[PathBuf]) -> StudioResult<(ApiKeyAclConfig, Option<PathBuf>)> {
    for dir in read_dirs {
        let candidate = dir.join(APIKEY_REL_PATH);
        if candidate.is_file() {
            let text = fs::read_to_string(&candidate)?;
            let cfg = parse_apikey_config(&text)?;
            return Ok((cfg, Some(candidate)));
        }
    }
    Ok((ApiKeyAclConfig::default(), None))
}

/// Renders a canonical, SLDataAPI-compatible `apikey.config` YAML document.
pub fn render_apikey_yaml(cfg: &ApiKeyAclConfig) -> String {
    let mut out = String::new();
    out.push_str("# SLDataAPI/apikey.config 配置文件\n");
    out.push_str("# 由 SLDataAPI Config Studio 自动生成（作者：DNTOF）\n");
    out.push_str(&format!(
        "endpoint_catalog_version: {}\n",
        cfg.endpoint_catalog_version.max(CURRENT_CATALOG_VERSION)
    ));

    out.push('\n');
    out.push_str("endpoint_catalog:\n");
    for (key, default_val) in DEFAULT_CATALOG_ORDER {
        let val = cfg.endpoint_catalog.get(*key).copied().unwrap_or(*default_val);
        out.push_str(&format!(
            "  {}: {}\n",
            quote_yaml_key(key),
            if val { "true" } else { "false" }
        ));
    }
    for (key, val) in &cfg.endpoint_catalog {
        if !is_builtin_catalog_key(key) {
            out.push_str(&format!(
                "  {}: {}\n",
                quote_yaml_key(key),
                if *val { "true" } else { "false" }
            ));
        }
    }

    out.push('\n');
    out.push_str("templates:\n");
    out.push_str("  duty:\n");
    out.push_str(&format!(
        "    description: {}\n",
        format_yaml_scalar(&cfg.duty_description)
    ));
    out.push_str("    endpoints:\n");
    for (key, _) in DEFAULT_CATALOG_ORDER {
        let grant = cfg
            .duty_endpoints
            .get(*key)
            .copied()
            .or_else(|| ApiKeyAclConfig::default_duty_grant(key))
            .unwrap_or(EndpointGrant::Allow(false));
        out.push_str(&format!(
            "      {}: {}\n",
            quote_yaml_key(key),
            grant.to_yaml_inline()
        ));
    }
    for (key, grant) in &cfg.duty_endpoints {
        if !is_builtin_catalog_key(key) {
            out.push_str(&format!(
                "      {}: {}\n",
                quote_yaml_key(key),
                grant.to_yaml_inline()
            ));
        }
    }

    let valid_extras: BTreeMap<&str, &serde_yaml::Value> = cfg
        .extra_templates
        .iter()
        .filter(|(name, _)| !name.eq_ignore_ascii_case("root") && !name.eq_ignore_ascii_case("duty"))
        .map(|(k, v)| (k.as_str(), v))
        .collect();

    if valid_extras.is_empty() {
        let default_admin = ApiKeyAclConfig::default_admin_template();
        write_template_entry(&mut out, "admin", &default_admin);
    } else {
        if let Some(admin_val) = valid_extras.get("admin") {
            write_template_entry(&mut out, "admin", admin_val);
        }
        for (name, val) in &valid_extras {
            if *name != "admin" {
                write_template_entry(&mut out, name, val);
            }
        }
    }

    out.push('\n');
    if cfg.raw_keys.is_empty() {
        out.push_str("keys: []\n");
    } else {
        out.push_str("keys:\n");
        let seq_val = serde_yaml::Value::Sequence(cfg.raw_keys.clone());
        let serialized = serde_yaml::to_string(&seq_val).unwrap_or_else(|_| "[]\n".to_string());
        write_indented_yaml_block(&mut out, &serialized, 2);
    }

    out
}

fn write_template_entry(out: &mut String, name: &str, value: &serde_yaml::Value) {
    let key_str = format_yaml_scalar(name);
    match value {
        serde_yaml::Value::Null => {
            out.push_str(&format!("  {key_str}: null\n"));
        }
        serde_yaml::Value::Mapping(m) if m.is_empty() => {
            out.push_str(&format!("  {key_str}: {{}}\n"));
        }
        serde_yaml::Value::Sequence(s) if s.is_empty() => {
            out.push_str(&format!("  {key_str}: []\n"));
        }
        serde_yaml::Value::Bool(_)
        | serde_yaml::Value::Number(_)
        | serde_yaml::Value::String(_) => {
            let serialized = serde_yaml::to_string(value).unwrap_or_default();
            let trimmed = strip_yaml_doc_marker(&serialized).trim_end();
            out.push_str(&format!("  {key_str}: {trimmed}\n"));
        }
        _ => {
            out.push_str(&format!("  {key_str}:\n"));
            let serialized = serde_yaml::to_string(value).unwrap_or_default();
            write_indented_yaml_block(out, &serialized, 4);
        }
    }
}

fn write_indented_yaml_block(out: &mut String, yaml: &str, indent: usize) {
    let pad = " ".repeat(indent);
    let body = strip_yaml_doc_marker(yaml);
    for line in body.lines() {
        if line.is_empty() {
            out.push('\n');
        } else {
            out.push_str(&pad);
            out.push_str(line);
            out.push('\n');
        }
    }
}

fn strip_yaml_doc_marker(yaml: &str) -> &str {
    yaml.strip_prefix("---\n")
        .or_else(|| yaml.strip_prefix("---\r\n"))
        .unwrap_or(yaml)
}

fn quote_yaml_key(key: &str) -> String {
    let mut out = String::with_capacity(key.len() + 2);
    out.push('"');
    for ch in key.chars() {
        match ch {
            '\\' => out.push_str("\\\\"),
            '"' => out.push_str("\\\""),
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

fn is_builtin_catalog_key(key: &str) -> bool {
    DEFAULT_CATALOG_ORDER.iter().any(|(k, _)| *k == key)
}

fn get_mapping_ci<'a>(
    map: &'a serde_yaml::Mapping,
    target: &str,
) -> Option<&'a serde_yaml::Value> {
    map.iter().find_map(|(k, v)| {
        k.as_str()
            .filter(|s| s.eq_ignore_ascii_case(target))
            .map(|_| v)
    })
}

fn parse_u32(val: &serde_yaml::Value) -> Option<u32> {
    match val {
        serde_yaml::Value::Number(n) => n.as_u64().and_then(|u| u32::try_from(u).ok()),
        serde_yaml::Value::String(s) => s.trim().parse::<u32>().ok(),
        _ => None,
    }
}

fn parse_yaml_bool(val: &serde_yaml::Value) -> Option<bool> {
    match val {
        serde_yaml::Value::Bool(b) => Some(*b),
        serde_yaml::Value::Number(n) => n.as_i64().map(|i| i != 0),
        serde_yaml::Value::String(s) => match s.trim().to_ascii_lowercase().as_str() {
            "true" | "yes" | "on" | "1" => Some(true),
            "false" | "no" | "off" | "0" => Some(false),
            _ => None,
        },
        _ => None,
    }
}

fn parse_endpoint_grant(val: &serde_yaml::Value) -> Option<EndpointGrant> {
    match val {
        serde_yaml::Value::Bool(b) => Some(EndpointGrant::Allow(*b)),
        serde_yaml::Value::Number(n) => n.as_i64().map(|i| EndpointGrant::Allow(i != 0)),
        serde_yaml::Value::String(s) => match s.trim().to_ascii_lowercase().as_str() {
            "true" | "yes" | "on" | "1" => Some(EndpointGrant::Allow(true)),
            "false" | "no" | "off" | "0" => Some(EndpointGrant::Allow(false)),
            "ro" | "readonly" | "read_only" | "read-only" => Some(EndpointGrant::ReadWrite {
                read: true,
                write: false,
            }),
            "rw" | "readwrite" | "read_write" | "read-write" => Some(EndpointGrant::ReadWrite {
                read: true,
                write: true,
            }),
            _ => None,
        },
        serde_yaml::Value::Mapping(m) => {
            let read_val = get_mapping_ci(m, "read");
            let write_val = get_mapping_ci(m, "write");
            if read_val.is_none() && write_val.is_none() {
                return None;
            }
            let read = read_val.and_then(parse_yaml_bool).unwrap_or(false);
            let write = write_val.and_then(parse_yaml_bool).unwrap_or(false);
            Some(EndpointGrant::ReadWrite { read, write })
        }
        _ => None,
    }
}

/// Static metadata describing a real endpoint or module extension entry.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct EndpointCatalogItem {
    pub id: &'static str,
    pub method: &'static str,
    pub path: &'static str,
    pub module_id: &'static str,
    pub category: &'static str,
    pub label: &'static str,
    pub desc: &'static str,
    pub auth_note: &'static str,
    pub acl_key: Option<&'static str>,
    pub config_toggle: Option<(&'static str, &'static str)>,
    pub danger: bool,
}

/// Complete static catalog covering core listeners, all 26 ACL endpoints, DangerZone,
/// Replay, DisplayKit, WebDav, Map, SlPlayer, Reports, EchoExpress, and HitINF.
pub const ENDPOINT_CATALOG: &[EndpointCatalogItem] = &[
    // === 监听与数据 ===
    EndpointCatalogItem {
        id: "core_get_sl_data",
        method: "GET",
        path: "/get_sl_data",
        module_id: "core",
        category: "监听与数据",
        label: "服务器实时数据接口",
        desc: "给网页、机器人或状态板拉取当前在线人数、回合和玩家等实时数据。",
        auth_note: "verify_token",
        acl_key: None,
        config_toggle: None,
        danger: false,
    },
    EndpointCatalogItem {
        id: "core_plugins_adapted",
        method: "GET",
        path: "/plugins/adapted",
        module_id: "core",
        category: "监听与数据",
        label: "已适配插件清单",
        desc: "列出当前已接入 SLDataAPI 的第三方插件和它们登记的扩展接口。",
        auth_note: "verify_token",
        acl_key: None,
        config_toggle: None,
        danger: false,
    },
    EndpointCatalogItem {
        id: "core_plugins_id",
        method: "GET",
        path: "/plugins/<id>/<route>",
        module_id: "core",
        category: "监听与数据",
        label: "单个适配插件数据",
        desc: "按插件编号和子路由查询某个已接入插件公开的实时状态或统计数据（严格两段路径）。",
        auth_note: "verify_token",
        acl_key: None,
        config_toggle: None,
        danger: false,
    },
    EndpointCatalogItem {
        id: "core_control_ws",
        method: "WS",
        path: "/ws/control",
        module_id: "core",
        category: "监听与数据",
        label: "长连接控制通道",
        desc: "控制通道设为 ws 模式时使用的实时长连接地址（兼容别名 /control），适合网页控制台和事件订阅。",
        auth_note: "API Key + ACL",
        acl_key: None,
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "core_control_whoami",
        method: "POST",
        path: "/control/whoami",
        module_id: "core",
        category: "监听与数据",
        label: "当前密钥身份查询",
        desc: "查询当前 API Key 身份、模板及有效权限；任意已鉴权 Key 可调用，不受 ACL 限制。",
        auth_note: "API Key（免 ACL）",
        acl_key: None,
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    // === 控制面 ACL（全部 26 项真实键） ===
    EndpointCatalogItem {
        id: "acl_player_data",
        method: "POST",
        path: "/control/player/data",
        module_id: "core",
        category: "控制面 ACL",
        label: "玩家基础数据",
        desc: "查看玩家血量、位置、昵称和队伍等信息，也可按需修改部分玩家数据。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/player/data"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_player_role",
        method: "POST",
        path: "/control/player/role",
        module_id: "core",
        category: "控制面 ACL",
        label: "修改玩家角色",
        desc: "把指定玩家切换成其他阵营或职业角色。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/player/role"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_player_effects",
        method: "POST",
        path: "/control/player/effects",
        module_id: "core",
        category: "控制面 ACL",
        label: "玩家状态效果",
        desc: "给玩家添加、移除或调整加速、流血、中毒等游戏效果。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/player/effects"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_player_inventory",
        method: "POST",
        path: "/control/player/inventory",
        module_id: "core",
        category: "控制面 ACL",
        label: "玩家背包与物品",
        desc: "查看、发放或清理玩家背包里的武器、门卡和道具。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/player/inventory"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_player_candy",
        method: "POST",
        path: "/control/player/candy",
        module_id: "core",
        category: "控制面 ACL",
        label: "玩家糖果背包",
        desc: "向玩家发放或移除万圣节糖果（SCP-330）效果和物品。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/player/candy"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_moderation",
        method: "POST",
        path: "/control/moderation/",
        module_id: "core",
        category: "控制面 ACL",
        label: "踢人、封禁与禁言",
        desc: "执行踢出、临时/永久封禁、禁言等日常服管惩罚操作。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/moderation/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_admin",
        method: "POST",
        path: "/control/admin/",
        module_id: "core",
        category: "控制面 ACL",
        label: "常用管理指令",
        desc: "包含治疗、传送、开关神模式、清理物品等管理员常用操作。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/admin/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_broadcast",
        method: "POST",
        path: "/control/broadcast",
        module_id: "core",
        category: "控制面 ACL",
        label: "全服屏幕广播",
        desc: "在所有玩家或指定玩家屏幕上方弹出广播文字。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/broadcast"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_staffchat",
        method: "POST",
        path: "/control/staffchat",
        module_id: "core",
        category: "控制面 ACL",
        label: "管理频道消息",
        desc: "向游戏里的管理员聊天频道发送提醒或通知。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/staffchat"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_round_prefix",
        method: "POST",
        path: "/control/round/",
        module_id: "core",
        category: "控制面 ACL",
        label: "回合状态与操作（子路径）",
        desc: "查看回合状态、开始回合、重启回合、锁大厅等回合控制子接口。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/round/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_round_exact",
        method: "POST",
        path: "/control/round",
        module_id: "core",
        category: "控制面 ACL",
        label: "回合总览接口",
        desc: "直接查询当前回合状态，或发送基础回合控制指令。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/round"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_dummies",
        method: "POST",
        path: "/control/dummies/",
        module_id: "core",
        category: "控制面 ACL",
        label: "假人（NPC）管理",
        desc: "生成、控制或清理测试用的游戏假人。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/dummies/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_map",
        method: "POST",
        path: "/control/map/",
        module_id: "map",
        category: "控制面 ACL",
        label: "地图布局、导出与设施控制",
        desc: "由独立仓内模块 SLDataAPI.Module.Map 承载，提供 /control/map/* 全部 5 个端点（layout/export/seed/status/facility）：读取地图布局、种子与设施状态，写权限可控制门禁、电梯与灯光。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/map/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_cassie",
        method: "POST",
        path: "/control/cassie",
        module_id: "core",
        category: "控制面 ACL",
        label: "C.A.S.S.I.E. 广播语音",
        desc: "触发设施广播语音播放和配套字幕。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/cassie"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_console",
        method: "POST",
        path: "/control/console/",
        module_id: "core",
        category: "控制面 ACL",
        label: "服务器控制台命令",
        desc: "直接执行服务端控制台指令，权限接近管理员终端，默认关闭。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/console/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "acl_plugins_exact",
        method: "POST",
        path: "/control/plugins",
        module_id: "core",
        category: "控制面 ACL",
        label: "插件列表查询",
        desc: "列出当前加载的插件信息，默认关闭。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/plugins"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_plugins_prefix",
        method: "POST",
        path: "/control/plugins/",
        module_id: "core",
        category: "控制面 ACL",
        label: "插件管理子路径",
        desc: "管理或操作插件的扩展控制接口，默认关闭。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/plugins/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "acl_files",
        method: "POST",
        path: "/control/files/",
        module_id: "danger",
        category: "控制面 ACL",
        label: "受限目录文件管理",
        desc: "由 SLDataAPI.Module.DangerZone 合并承载，只允许读写 config 中 file_root 指定目录里的文件（含 file_root_ws 分块传输），默认关闭。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/files/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "acl_adapted",
        method: "POST",
        path: "/control/adapted/",
        module_id: "core",
        category: "控制面 ACL",
        label: "第三方插件扩展动作",
        desc: "调用已接入 SLDataAPI 的第三方插件登记的自定义控制接口，默认关闭。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/adapted/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_logs",
        method: "POST",
        path: "/control/logs",
        module_id: "core",
        category: "控制面 ACL",
        label: "服务器日志浏览",
        desc: "分页查阅或检索服务器日志文件，方便值班排查异常。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/logs"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_logs_status",
        method: "POST",
        path: "/control/logs/status",
        module_id: "core",
        category: "控制面 ACL",
        label: "日志目录状态",
        desc: "查看各类日志的文件数量、占用空间和是否触发体积提醒。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/logs/status"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_reports",
        method: "POST",
        path: "/control/reports",
        module_id: "reports",
        category: "控制面 ACL",
        label: "玩家举报管理",
        desc: "由独立仓内模块 SLDataAPI.Module.Reports 承载，查看游戏内玩家提交的举报记录（list）并标记处理状态（handle）。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/reports"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_audit_list",
        method: "POST",
        path: "/control/audit/list",
        module_id: "core",
        category: "控制面 ACL",
        label: "控制操作审计列表",
        desc: "查询 control_log.json 中的操作记录，追溯谁在何时调用了哪个接口。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/audit/list"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_voice_ws",
        method: "WS",
        path: "voice:/ws",
        module_id: "core",
        category: "控制面 ACL",
        label: "语音实时推流权限",
        desc: "控制 API Key 是否允许接入语音实时音频流（voice:/ws）。",
        auth_note: "API Key + ACL",
        acl_key: Some("voice:/ws"),
        config_toggle: None,
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_voice_status",
        method: "GET",
        path: "voice:/status",
        module_id: "core",
        category: "控制面 ACL",
        label: "语音状态查询权限",
        desc: "控制 API Key 是否允许查询语音服务的在线收听和录音状态。",
        auth_note: "API Key + ACL",
        acl_key: Some("voice:/status"),
        config_toggle: None,
        danger: false,
    },
    EndpointCatalogItem {
        id: "acl_ws_subscribe_events",
        method: "WS",
        path: "ws:subscribe_events",
        module_id: "core",
        category: "控制面 ACL",
        label: "实时事件订阅权限",
        desc: "控制长连接通道是否允许订阅回合、击杀、玩家进出等实时事件。",
        auth_note: "API Key + ACL",
        acl_key: Some("ws:subscribe_events"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    // === 危险区 ===
    EndpointCatalogItem {
        id: "danger_status",
        method: "POST",
        path: "/control/danger/status",
        module_id: "danger",
        category: "危险区",
        label: "危险区模块状态查询",
        desc: "查询危险区各子开关与审计健康状态；任意已鉴权 Key 可调用，不受 ACL 与危险区门控限制。",
        auth_note: "API Key（免 ACL）",
        acl_key: None,
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "danger_files",
        method: "POST",
        path: "/control/danger/files/*",
        module_id: "danger",
        category: "危险区",
        label: "服务器任意文件读写",
        desc: "突破 file_root 限制，直接浏览、上传、修改或删除服务器文件。",
        auth_note: "仅 root API Key + 原生 TLS",
        acl_key: None,
        config_toggle: Some(("sldata", "danger_files_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "danger_terminal_exec",
        method: "POST",
        path: "/control/danger/terminal/exec",
        module_id: "danger",
        category: "危险区",
        label: "远程终端单条命令",
        desc: "在宿主机执行单条系统命令并返回输出，风险极高。",
        auth_note: "仅 root API Key + 原生 TLS",
        acl_key: None,
        config_toggle: Some(("sldata", "danger_terminal_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "danger_terminal_ws",
        method: "WS",
        path: "/control/danger/terminal/ws",
        module_id: "danger",
        category: "危险区",
        label: "远程交互式终端",
        desc: "通过长连接打开持续交互的服务器命令行会话，风险极高。",
        auth_note: "仅 root API Key + 原生 TLS",
        acl_key: None,
        config_toggle: Some(("sldata", "danger_terminal_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "danger_plugins",
        method: "POST",
        path: "/control/danger/plugins/*",
        module_id: "danger",
        category: "危险区",
        label: "危险区插件上传管理",
        desc: "上传、替换或管理服务器上的插件 DLL 文件。",
        auth_note: "仅 root API Key + 原生 TLS",
        acl_key: None,
        config_toggle: Some(("sldata", "danger_plugins_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "danger_audit_query",
        method: "POST",
        path: "/control/danger/audit/query",
        module_id: "danger",
        category: "危险区",
        label: "危险区审计查询",
        desc: "按条件检索危险区操作日志和终端执行记录。",
        auth_note: "仅 root API Key + 原生 TLS",
        acl_key: None,
        config_toggle: Some(("sldata", "danger_zone_enabled")),
        danger: true,
    },
    EndpointCatalogItem {
        id: "danger_audit_export",
        method: "POST",
        path: "/control/danger/audit/export",
        module_id: "danger",
        category: "危险区",
        label: "危险区审计导出",
        desc: "导出危险区审计日志文件用于留档核查。",
        auth_note: "仅 root API Key + 原生 TLS",
        acl_key: None,
        config_toggle: Some(("sldata", "danger_zone_enabled")),
        danger: true,
    },
    // === 回放 ===
    EndpointCatalogItem {
        id: "replay_danger_endpoints",
        method: "GET/POST",
        path: "/control/danger/replays/list|map|frames|read_chunk|stream",
        module_id: "replay",
        category: "回放",
        label: "回合回放读取接口",
        desc: "列出回放包、读取地图数据、逐帧数据（POST）与分块/流式下载 .sldreplay.zip 文件（stream 支持 GET/HEAD）。",
        auth_note: "仅 root API Key + 原生 TLS",
        acl_key: None,
        config_toggle: Some(("sldata", "danger_replays_enabled")),
        danger: true,
    },
    // === 模块扩展 ===
    EndpointCatalogItem {
        id: "ext_displaykit_display",
        method: "POST",
        path: "/control/admin/display",
        module_id: "displaykit",
        category: "模块扩展",
        label: "DisplayKit 屏幕 HUD 显示",
        desc: "由 SLDataAPI.Module.DisplayKit 承载（仅 SCP:SL 15.0），向玩家屏幕渲染自定义 HUD 文本与提示框，也供 HitINF 等进程内调用；需授权 /control/admin/。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/admin/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "ext_slplayer_control",
        method: "POST",
        path: "/control/plugins/slplayer",
        module_id: "slplayer",
        category: "模块扩展",
        label: "SlPlayer 音乐播放控制",
        desc: "由 SLDataAPI.Module.SlPlayer 承载，通过反射控制 SLPlayer_GUI 音乐播放与云端歌单拉取；需授权 /control/plugins/。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/plugins/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "ext_webdav_outbound",
        method: "OUTBOUND",
        path: "（出站 WebDAV HTTPS PUT）",
        module_id: "webdav",
        category: "模块扩展",
        label: "WebDav 自动上传网盘",
        desc: "每局录音打包完成后由服务器主动上传到配置的 HTTPS 网盘地址。",
        auth_note: "Basic / 匿名（出站 HTTPS）",
        acl_key: None,
        config_toggle: Some(("sldata", "webdav_upload_enabled")),
        danger: false,
    },
    // === 语音服务（EchoExpress） ===
    EndpointCatalogItem {
        id: "echo_ws",
        method: "WS",
        path: "/ws",
        module_id: "echo",
        category: "语音服务",
        label: "EchoExpress 实时语音流",
        desc: "独立语音服务的实时音频订阅通道，供网页端或直播工具收听。",
        auth_note: "独立端口或 API Key",
        acl_key: None,
        config_toggle: Some(("echo", "voice_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "echo_status",
        method: "GET",
        path: "/status",
        module_id: "echo",
        category: "语音服务",
        label: "EchoExpress 服务状态",
        desc: "查询语音服务的连接数、录音状态和运行参数。",
        auth_note: "独立端口或 API Key",
        acl_key: None,
        config_toggle: Some(("echo", "voice_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "echo_plugins_view",
        method: "GET",
        path: "/plugins/echoexpress/<route>",
        module_id: "echo",
        category: "语音服务",
        label: "EchoExpress 桥接只读数据",
        desc: "通过 SLDataAPI 适配插件入口读取 EchoExpress 公开的只读子路由（status / catalog / usage）。",
        auth_note: "verify_token",
        acl_key: None,
        config_toggle: None,
        danger: false,
    },
    EndpointCatalogItem {
        id: "echo_adapted_actions",
        method: "POST",
        path: "/control/adapted/echoexpress/<action>",
        module_id: "echo",
        category: "语音服务",
        label: "EchoExpress 控制扩展动作",
        desc: "通过 SLDataAPI 适配控制口调用 EchoExpress 扩展动作（usage_refresh / recording_toggle），需同时授权 /control/adapted/。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/adapted/"),
        config_toggle: Some(("sldata", "control_enabled")),
        danger: false,
    },
    // === 命中统计（HitINF） ===
    EndpointCatalogItem {
        id: "hitinf_get_stats",
        method: "GET",
        path: "/get_hitbox_stats",
        module_id: "hitinf",
        category: "命中统计",
        label: "11 部位命中统计数据",
        desc: "通过 SLDataAPI 桥接查询玩家武器命中身体 11 个部位的详细统计和历史记录。",
        auth_note: "verify_token",
        acl_key: None,
        config_toggle: Some(("hitinf", "hitbox_stats_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "hitinf_plugins_view",
        method: "GET",
        path: "/plugins/hitinf/<route>",
        module_id: "hitinf",
        category: "命中统计",
        label: "HitINF 插件数据入口",
        desc: "通过 SLDataAPI 适配插件入口读取 HitINF 公开的实时子路由（status / stats / summary）。",
        auth_note: "verify_token",
        acl_key: None,
        config_toggle: Some(("hitinf", "hitbox_stats_enabled")),
        danger: false,
    },
    EndpointCatalogItem {
        id: "hitinf_adapted_actions",
        method: "POST",
        path: "/control/adapted/hitinf/<action>",
        module_id: "hitinf",
        category: "命中统计",
        label: "HitINF 控制扩展动作",
        desc: "通过 SLDataAPI 适配控制口调用 HitINF 提供的扩展操作（reset），需同时授权 /control/adapted/。",
        auth_note: "API Key + ACL",
        acl_key: Some("/control/adapted/"),
        config_toggle: Some(("hitinf", "hitbox_stats_enabled")),
        danger: false,
    },
];

/// Returns the static catalog of all real endpoints and module extensions.
pub fn endpoint_catalog() -> &'static [EndpointCatalogItem] {
    ENDPOINT_CATALOG
}

/// Dynamic, workspace-resolved view of a single endpoint entry.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ResolvedEndpointView {
    pub id: String,
    pub method: String,
    pub path: String,
    pub resolved_url: String,
    pub module_id: String,
    pub category: String,
    pub label: String,
    pub desc: String,
    pub auth_note: String,
    pub acl_key: Option<String>,
    pub config_toggle: Option<(String, String)>,
    pub danger: bool,
    pub module_installed: bool,
    pub catalog_enabled: Option<bool>,
    pub duty_grant: Option<EndpointGrant>,
    pub config_enabled: Option<bool>,
    pub effective_enabled: bool,
    pub status_label: String,
    pub status_reason: String,
}

/// Resolves full URLs and effective runtime status for every endpoint item using the
/// current workspace configuration, module installation state, and API key ACL settings.
pub fn build_endpoint_views(workspace: &StudioWorkspace) -> Vec<ResolvedEndpointView> {
    let http_port = workspace
        .get_value("sldata", "http_port")
        .and_then(FieldValue::as_int)
        .unwrap_or(8081);
    let tls_mode = workspace
        .get_value("sldata", "tls_mode")
        .and_then(FieldValue::as_str)
        .unwrap_or("optional");
    let control_enabled = workspace
        .get_value("sldata", "control_enabled")
        .and_then(FieldValue::as_bool)
        .unwrap_or(false);
    let control_transport = workspace
        .get_value("sldata", "control_transport")
        .and_then(FieldValue::as_str)
        .unwrap_or("http");
    let danger_zone_enabled = workspace
        .get_value("sldata", "danger_zone_enabled")
        .and_then(FieldValue::as_bool)
        .unwrap_or(false);
    let round_replay_enabled = workspace
        .get_value("sldata", "round_replay")
        .and_then(FieldValue::as_bool)
        .unwrap_or(true);
    let webdav_url = workspace
        .get_value("sldata", "webdav_url")
        .and_then(FieldValue::as_str)
        .unwrap_or("")
        .trim();

    let echo_bind = workspace
        .get_value("echo", "bind_address")
        .and_then(FieldValue::as_str)
        .unwrap_or("0.0.0.0");
    let echo_port = workspace
        .get_value("echo", "voice_port")
        .and_then(FieldValue::as_int)
        .unwrap_or(8082);
    let echo_bridge_enabled = workspace
        .get_value("echo", "sl_data_api_bridge_enabled")
        .and_then(FieldValue::as_bool)
        .unwrap_or(true);
    let hitinf_bridge_enabled = workspace
        .get_value("hitinf", "sl_data_api_bridge_enabled")
        .and_then(FieldValue::as_bool)
        .unwrap_or(true);

    let tls_required = tls_mode.eq_ignore_ascii_case("required");
    let tls_off = tls_mode.eq_ignore_ascii_case("off");
    let core_http_scheme = if tls_required { "https" } else { "http" };
    let core_ws_scheme = if tls_required { "wss" } else { "ws" };
    let echo_host = normalize_display_host(echo_bind);

    let installed = workspace.installed_module_map();
    let danger_installed = installed.get("danger").copied().unwrap_or(false);
    let echo_installed = installed.get("echo").copied().unwrap_or(false);

    ENDPOINT_CATALOG
        .iter()
        .map(|item| {
            let module_installed = if item.module_id == "core" {
                true
            } else {
                installed.get(item.module_id).copied().unwrap_or(false)
            };

            let config_enabled = item
                .config_toggle
                .and_then(|(file_id, key)| workspace.get_value(file_id, key).and_then(FieldValue::as_bool));

            let catalog_enabled = item.acl_key.map(|k| {
                workspace
                    .apikey_current
                    .endpoint_catalog
                    .get(k)
                    .copied()
                    .or_else(|| ApiKeyAclConfig::default_catalog_value(k))
                    .unwrap_or(false)
            });
            let duty_grant = item.acl_key.map(|k| {
                workspace
                    .apikey_current
                    .duty_endpoints
                    .get(k)
                    .copied()
                    .or_else(|| ApiKeyAclConfig::default_duty_grant(k))
                    .unwrap_or(EndpointGrant::Allow(false))
            });

            let resolved_url = resolve_endpoint_url(
                item,
                core_http_scheme,
                core_ws_scheme,
                http_port,
                echo_host,
                echo_port,
                webdav_url,
            );

            let (effective_enabled, status_label, status_reason) = resolve_status(
                item,
                module_installed,
                danger_installed,
                echo_installed,
                catalog_enabled,
                config_enabled,
                control_enabled,
                control_transport,
                danger_zone_enabled,
                round_replay_enabled,
                tls_off,
                webdav_url,
                echo_bridge_enabled,
                hitinf_bridge_enabled,
            );

            ResolvedEndpointView {
                id: item.id.to_string(),
                method: item.method.to_string(),
                path: item.path.to_string(),
                resolved_url,
                module_id: item.module_id.to_string(),
                category: item.category.to_string(),
                label: item.label.to_string(),
                desc: item.desc.to_string(),
                auth_note: item.auth_note.to_string(),
                acl_key: item.acl_key.map(str::to_string),
                config_toggle: item
                    .config_toggle
                    .map(|(f, k)| (f.to_string(), k.to_string())),
                danger: item.danger,
                module_installed,
                catalog_enabled,
                duty_grant,
                config_enabled,
                effective_enabled,
                status_label,
                status_reason,
            }
        })
        .collect()
}

fn normalize_display_host(bind: &str) -> &str {
    let trimmed = bind.trim();
    if trimmed.is_empty() || trimmed == "0.0.0.0" || trimmed == "::" || trimmed == "[::]" || trimmed == "*" {
        "127.0.0.1"
    } else {
        trimmed
    }
}

fn format_host_port(host: &str, port: i64) -> String {
    if host.contains(':') && !host.starts_with('[') {
        format!("[{host}]:{port}")
    } else {
        format!("{host}:{port}")
    }
}

fn resolve_endpoint_url(
    item: &EndpointCatalogItem,
    core_http_scheme: &str,
    core_ws_scheme: &str,
    http_port: i64,
    echo_host: &str,
    echo_port: i64,
    webdav_url: &str,
) -> String {
    let echo_addr = format_host_port(echo_host, echo_port);
    match item.id {
        "ext_webdav_outbound" => {
            if webdav_url.is_empty() {
                "未配置 webdav_url".to_string()
            } else {
                webdav_url.to_string()
            }
        }
        "echo_ws" => format!("ws://{echo_addr}/ws"),
        "echo_status" => format!("http://{echo_addr}/status"),
        "acl_voice_ws" => format!("ws://{echo_addr}/ws"),
        "acl_voice_status" => format!("http://{echo_addr}/status"),
        "acl_ws_subscribe_events" => format!("{core_ws_scheme}://127.0.0.1:{http_port}/ws/control"),
        _ if item.method == "WS" => {
            format!("{core_ws_scheme}://127.0.0.1:{http_port}{}", item.path)
        }
        _ => format!("{core_http_scheme}://127.0.0.1:{http_port}{}", item.path),
    }
}

#[allow(clippy::too_many_arguments)]
fn resolve_status(
    item: &EndpointCatalogItem,
    module_installed: bool,
    danger_installed: bool,
    echo_installed: bool,
    catalog_enabled: Option<bool>,
    config_enabled: Option<bool>,
    control_enabled: bool,
    control_transport: &str,
    danger_zone_enabled: bool,
    round_replay_enabled: bool,
    tls_off: bool,
    webdav_url: &str,
    echo_bridge_enabled: bool,
    hitinf_bridge_enabled: bool,
) -> (bool, String, String) {
    if !module_installed {
        return (
            false,
            "未安装".to_string(),
            format!("模块 {} 未安装，当前不生效", item.module_id),
        );
    }

    match item.id {
        "core_get_sl_data" | "core_plugins_adapted" | "core_plugins_id" => {
            return (true, "已启用".to_string(), "核心只读数据监听默认开启（verify_token）".to_string());
        }
        "core_control_ws" => {
            if !control_enabled {
                return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
            }
            if !control_transport.eq_ignore_ascii_case("ws") {
                return (
                    false,
                    "未激活".to_string(),
                    format!("当前 control_transport 为 {control_transport}，切换到 ws 后启用"),
                );
            }
            return (true, "已启用".to_string(), "control_transport=ws，实时控制通道已开启".to_string());
        }
        "core_control_whoami" => {
            if !control_enabled {
                return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
            }
            return (
                true,
                "已启用".to_string(),
                "控制面已开启，任意已鉴权 API Key 可调用（免 ACL）".to_string(),
            );
        }
        "danger_status" => {
            if !control_enabled {
                return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
            }
            return (
                true,
                "已启用".to_string(),
                "DangerZone 已加载且控制面已开启，任意已鉴权 API Key 可查询（免 ACL 与危险区门控）".to_string(),
            );
        }
        "ext_webdav_outbound" => {
            if config_enabled != Some(true) {
                return (false, "已关闭".to_string(), "webdav_upload_enabled 为 false".to_string());
            }
            if webdav_url.is_empty() {
                return (false, "待配置".to_string(), "已开启开关但尚未填写 webdav_url".to_string());
            }
            if !webdav_url.to_ascii_lowercase().starts_with("https://") {
                return (
                    false,
                    "需 HTTPS".to_string(),
                    "webdav_url 必须使用 https:// 加密地址".to_string(),
                );
            }
            return (true, "已启用".to_string(), "录音完成后自动通过 HTTPS PUT 上传".to_string());
        }
        "acl_voice_ws" | "acl_voice_status" => {
            if !echo_installed {
                return (false, "未安装".to_string(), "EchoExpress 未安装，语音 ACL 暂不生效".to_string());
            }
            if !echo_bridge_enabled {
                return (
                    false,
                    "未桥接".to_string(),
                    "EchoExpress 未启用 sl_data_api_bridge_enabled".to_string(),
                );
            }
            if catalog_enabled == Some(false) {
                return (false, "目录禁用".to_string(), "endpoint_catalog 中已禁用该语音权限".to_string());
            }
            return (true, "已启用".to_string(), "EchoExpress 已桥接且目录允许".to_string());
        }
        "echo_plugins_view" => {
            if !echo_bridge_enabled {
                return (
                    false,
                    "未桥接".to_string(),
                    "EchoExpress 未启用 sl_data_api_bridge_enabled".to_string(),
                );
            }
            return (true, "已启用".to_string(), "EchoExpress 已桥接到 SLDataAPI".to_string());
        }
        "echo_adapted_actions" => {
            if !echo_bridge_enabled {
                return (
                    false,
                    "未桥接".to_string(),
                    "EchoExpress 未启用 sl_data_api_bridge_enabled".to_string(),
                );
            }
            if !control_enabled {
                return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
            }
            if catalog_enabled != Some(true) {
                return (
                    false,
                    "目录禁用".to_string(),
                    "endpoint_catalog[\"/control/adapted/\"] 为 false".to_string(),
                );
            }
            return (true, "已启用".to_string(), "控制面与 /control/adapted/ 均已允许".to_string());
        }
        "hitinf_get_stats" | "hitinf_plugins_view" => {
            if config_enabled == Some(false) {
                return (false, "已关闭".to_string(), "hitbox_stats_enabled 为 false".to_string());
            }
            if !hitinf_bridge_enabled {
                return (
                    false,
                    "未桥接".to_string(),
                    "HitINF 未启用 sl_data_api_bridge_enabled".to_string(),
                );
            }
            return (true, "已启用".to_string(), "HitINF 已桥接到 SLDataAPI".to_string());
        }
        "hitinf_adapted_actions" => {
            if config_enabled == Some(false) {
                return (false, "已关闭".to_string(), "hitbox_stats_enabled 为 false".to_string());
            }
            if !hitinf_bridge_enabled {
                return (
                    false,
                    "未桥接".to_string(),
                    "HitINF 未启用 sl_data_api_bridge_enabled".to_string(),
                );
            }
            if !control_enabled {
                return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
            }
            if catalog_enabled != Some(true) {
                return (
                    false,
                    "目录禁用".to_string(),
                    "endpoint_catalog[\"/control/adapted/\"] 为 false".to_string(),
                );
            }
            return (true, "已启用".to_string(), "控制面与 /control/adapted/ 均已允许".to_string());
        }
        "replay_danger_endpoints" => {
            if !round_replay_enabled {
                return (false, "已关闭".to_string(), "round_replay 为 false".to_string());
            }
            if !danger_installed {
                return (
                    false,
                    "缺少依赖".to_string(),
                    "读取回放端点需要同时安装 DangerZone 模块".to_string(),
                );
            }
            if !control_enabled {
                return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
            }
            if !danger_zone_enabled || config_enabled != Some(true) {
                return (
                    false,
                    "已关闭".to_string(),
                    "需同时开启 danger_zone_enabled 和 danger_replays_enabled".to_string(),
                );
            }
            if tls_off {
                return (
                    false,
                    "需 TLS".to_string(),
                    "危险区要求原生 TLS（tls_mode 不能为 off）".to_string(),
                );
            }
            return (true, "已启用".to_string(), "仅限 root API Key 且通过 TLS 访问".to_string());
        }
        _ => {}
    }

    if item.module_id == "danger" && item.category == "危险区" {
        if !control_enabled {
            return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
        }
        if !danger_zone_enabled {
            return (false, "已关闭".to_string(), "danger_zone_enabled 为 false".to_string());
        }
        if config_enabled == Some(false) {
            let key_name = item.config_toggle.map(|(_, k)| k).unwrap_or("模块开关");
            return (false, "已关闭".to_string(), format!("{key_name} 为 false"));
        }
        if tls_off {
            return (
                false,
                "需 TLS".to_string(),
                "危险区要求原生 TLS（tls_mode 不能为 off）".to_string(),
            );
        }
        return (true, "已启用".to_string(), "仅限 root API Key 且通过 TLS 访问".to_string());
    }

    if item.module_id == "echo" {
        if config_enabled == Some(false) {
            return (false, "已关闭".to_string(), "echo.voice_enabled 为 false".to_string());
        }
        return (true, "已启用".to_string(), "EchoExpress 独立语音服务端口已开启".to_string());
    }

    if item.module_id == "hitinf" {
        if config_enabled == Some(false) {
            return (false, "已关闭".to_string(), "hitbox_stats_enabled 为 false".to_string());
        }
        return (true, "已启用".to_string(), "HitINF 命中统计接口已开启".to_string());
    }

    // Standard core control-plane ACL endpoints.
    if !control_enabled {
        return (false, "已关闭".to_string(), "control_enabled 为 false".to_string());
    }
    if catalog_enabled == Some(false) {
        return (
            false,
            "目录禁用".to_string(),
            "endpoint_catalog 中已禁用该端点".to_string(),
        );
    }
    if item.id == "acl_ws_subscribe_events" && !control_transport.eq_ignore_ascii_case("ws") {
        return (
            false,
            "需 WS 模式".to_string(),
            format!("当前 control_transport 为 {control_transport}，切换为 ws 后可用"),
        );
    }

    (true, "已启用".to_string(), "控制面已开启且目录允许（仍受 API Key 权限控制）".to_string())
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
                "studio-core-ep-{prefix}-{}-{nanos}",
                std::process::id()
            ));
            fs::create_dir_all(&dir).expect("create temp dir");
            Self(dir)
        }

        fn path(&self) -> &PathBuf {
            &self.0
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn defaults_match_all_26_catalog_and_duty_entries() {
        let cfg = ApiKeyAclConfig::default();
        assert_eq!(cfg.endpoint_catalog_version, 2);
        assert_eq!(DEFAULT_CATALOG_ORDER.len(), 26);
        assert_eq!(cfg.endpoint_catalog.len(), 26);
        assert_eq!(cfg.duty_endpoints.len(), 26);

        let false_catalog: Vec<&str> = cfg
            .endpoint_catalog
            .iter()
            .filter(|(_, v)| !**v)
            .map(|(k, _)| k.as_str())
            .collect();
        assert_eq!(
            false_catalog,
            vec![
                "/control/adapted/",
                "/control/console/",
                "/control/files/",
                "/control/plugins",
                "/control/plugins/",
            ]
        );

        let ro_duty: Vec<&str> = cfg
            .duty_endpoints
            .iter()
            .filter(|(_, g)| **g == EndpointGrant::ReadWrite { read: true, write: false })
            .map(|(k, _)| k.as_str())
            .collect();
        assert_eq!(
            ro_duty,
            vec![
                "/control/logs/status",
                "/control/map/",
                "/control/player/data",
                "/control/round",
                "/control/round/",
            ]
        );

        let allow_duty: Vec<&str> = cfg
            .duty_endpoints
            .iter()
            .filter(|(_, g)| **g == EndpointGrant::Allow(true))
            .map(|(k, _)| k.as_str())
            .collect();
        assert_eq!(allow_duty, vec!["/control/logs", "ws:subscribe_events"]);

        let deny_count = cfg
            .duty_endpoints
            .values()
            .filter(|g| **g == EndpointGrant::Allow(false))
            .count();
        assert_eq!(deny_count, 19);

        assert!(cfg.extra_templates.contains_key("admin"));
        assert_eq!(cfg.duty_description, DEFAULT_DUTY_DESCRIPTION);

        // Every built-in catalog key must have a corresponding control-plane metadata item.
        for (key, _) in DEFAULT_CATALOG_ORDER {
            assert!(
                ENDPOINT_CATALOG
                    .iter()
                    .any(|item| item.category == "控制面 ACL" && item.acl_key == Some(*key)),
                "missing metadata item for ACL key {key}"
            );
        }
    }

    #[test]
    fn endpoint_grant_helpers_and_cycle() {
        let deny = EndpointGrant::Allow(false);
        assert_eq!(deny.mode_label(), "禁止");
        assert!(!deny.permits_read());
        assert!(!deny.permits_write());
        assert_eq!(deny.to_yaml_inline(), "false");

        let ro = deny.cycle_next();
        assert_eq!(ro, EndpointGrant::ReadWrite { read: true, write: false });
        assert_eq!(ro.mode_label(), "只读");
        assert!(ro.permits_read());
        assert!(!ro.permits_write());
        assert_eq!(ro.to_yaml_inline(), "{ read: true, write: false }");

        let allow = ro.cycle_next();
        assert_eq!(allow, EndpointGrant::Allow(true));
        assert_eq!(allow.mode_label(), "允许");
        assert!(allow.permits_read());
        assert!(allow.permits_write());
        assert_eq!(allow.to_yaml_inline(), "true");

        assert_eq!(allow.cycle_next(), EndpointGrant::Allow(false));

        let wo = EndpointGrant::ReadWrite {
            read: false,
            write: true,
        };
        assert_eq!(wo.mode_label(), "仅写");
        assert!(!wo.permits_read());
        assert!(wo.permits_write());
        assert_eq!(wo.cycle_next(), EndpointGrant::Allow(true));
    }

    #[test]
    fn v1_inventory_migration_rules() {
        let v1_yaml = r#"
endpoint_catalog_version: 1
endpoint_catalog:
  "/control/player/inventory": false
  "/control/console/": false
"#;
        let migrated = parse_apikey_config(v1_yaml).unwrap();
        assert_eq!(migrated.endpoint_catalog_version, 2);
        assert_eq!(migrated.endpoint_catalog.get("/control/player/inventory"), Some(&true));
        assert_eq!(migrated.endpoint_catalog.get("/control/console/"), Some(&false));

        // Omitted version with endpoint_catalog also triggers v1 -> v2 migration.
        let legacy_yaml = r#"
endpoint_catalog:
  "/control/player/inventory": "false"
"#;
        let migrated_legacy = parse_apikey_config(legacy_yaml).unwrap();
        assert_eq!(migrated_legacy.endpoint_catalog_version, 2);
        assert_eq!(
            migrated_legacy
                .endpoint_catalog
                .get("/control/player/inventory"),
            Some(&true)
        );

        // Version 2 explicitly keeping inventory false must NOT be overwritten.
        let v2_yaml = r#"
endpoint_catalog_version: 2
endpoint_catalog:
  "/control/player/inventory": false
"#;
        let kept_v2 = parse_apikey_config(v2_yaml).unwrap();
        assert_eq!(kept_v2.endpoint_catalog_version, 2);
        assert_eq!(kept_v2.endpoint_catalog.get("/control/player/inventory"), Some(&false));
    }

    #[test]
    fn parse_render_roundtrip_preserves_keys_and_custom_templates() {
        let raw = r#"
endpoint_catalog_version: 2
endpoint_catalog:
  "/control/console/": true
  "/control/player/data": "TRUE"
templates:
  root:
    description: "illegal override"
    endpoints: "none"
  duty:
    description: "夜班值守模板"
    endpoints:
      "/control/player/data": { Read: "true", WRITE: "false" }
      "/control/map/": { read: true, write: true }
      "/control/broadcast": "yes"
      "/control/cassie": "RO"
  observer:
    description: "仅观察者"
    endpoints:
      "/control/logs": true
keys:
  - id: "k_01"
    name: "值班小李"
    role: "duty"
    sha256: "abcdef0123456789"
    tags:
      - "night"
      - "web"
    created_at: "2026-01-01T00:00:00Z"
  - id: "k_02"
    name: "主管理"
    role: "admin"
    sha256: "9876543210fedcba"
    enabled: true
"#;

        let parsed = parse_apikey_config(raw).expect("parse apikey yaml");
        assert_eq!(parsed.endpoint_catalog.get("/control/console/"), Some(&true));
        assert_eq!(parsed.duty_description, "夜班值守模板");
        assert_eq!(
            parsed.duty_endpoints.get("/control/player/data"),
            Some(&EndpointGrant::ReadWrite {
                read: true,
                write: false
            })
        );
        assert_eq!(
            parsed.duty_endpoints.get("/control/map/"),
            Some(&EndpointGrant::ReadWrite {
                read: true,
                write: true
            })
        );
        assert_eq!(
            parsed.duty_endpoints.get("/control/broadcast"),
            Some(&EndpointGrant::Allow(true))
        );
        assert_eq!(
            parsed.duty_endpoints.get("/control/cassie"),
            Some(&EndpointGrant::ReadWrite {
                read: true,
                write: false
            })
        );

        // Illegal root redefinition must be ignored; observer custom template must be kept.
        assert!(!parsed.extra_templates.contains_key("root"));
        assert!(parsed.extra_templates.contains_key("observer"));
        assert_eq!(parsed.raw_keys.len(), 2);

        let rendered = render_apikey_yaml(&parsed);
        assert!(rendered.contains("endpoint_catalog_version: 2"));
        assert!(!rendered.contains("illegal override"));
        assert!(rendered.contains("observer:"));
        assert!(rendered.contains("k_01"));
        assert!(rendered.contains("abcdef0123456789"));
        assert!(rendered.contains("k_02"));

        let reparsed = parse_apikey_config(&rendered).expect("re-parse rendered yaml");
        assert_eq!(reparsed.endpoint_catalog, parsed.endpoint_catalog);
        assert_eq!(reparsed.duty_description, parsed.duty_description);
        assert_eq!(reparsed.duty_endpoints, parsed.duty_endpoints);
        assert_eq!(reparsed.extra_templates, parsed.extra_templates);
        assert_eq!(reparsed.raw_keys, parsed.raw_keys);
    }

    #[test]
    fn load_apikey_prefers_port_dir_then_global_then_default() {
        let tmp = TempDir::new("load");
        let port_dir = tmp.path().join("configs").join("7777");
        let global_dir = tmp.path().join("configs").join("global");
        fs::create_dir_all(port_dir.join("SLDataAPI")).unwrap();
        fs::create_dir_all(global_dir.join("SLDataAPI")).unwrap();

        let dirs = vec![port_dir.clone(), global_dir.clone()];

        // Neither exists -> default + None.
        let (cfg0, src0) = load_apikey_config(&dirs).unwrap();
        assert!(src0.is_none());
        assert_eq!(cfg0, ApiKeyAclConfig::default());

        // Only global exists -> fallback to global.
        let global_file = global_dir.join(APIKEY_REL_PATH);
        fs::write(
            &global_file,
            "endpoint_catalog_version: 2\nendpoint_catalog:\n  \"/control/console/\": true\n",
        )
        .unwrap();
        let (cfg1, src1) = load_apikey_config(&dirs).unwrap();
        assert_eq!(src1.as_deref(), Some(global_file.as_path()));
        assert_eq!(cfg1.endpoint_catalog.get("/control/console/"), Some(&true));

        // Port dir exists -> overrides global.
        let port_file = port_dir.join(APIKEY_REL_PATH);
        fs::write(
            &port_file,
            "endpoint_catalog_version: 2\nendpoint_catalog:\n  \"/control/console/\": false\n  \"/control/files/\": true\n",
        )
        .unwrap();
        let (cfg2, src2) = load_apikey_config(&dirs).unwrap();
        assert_eq!(src2.as_deref(), Some(port_file.as_path()));
        assert_eq!(cfg2.endpoint_catalog.get("/control/console/"), Some(&false));
        assert_eq!(cfg2.endpoint_catalog.get("/control/files/"), Some(&true));
    }

    #[test]
    fn dynamic_urls_and_status_follow_workspace_config() {
        let mut ws = StudioWorkspace::load(None, true).unwrap();
        ws.set_value("sldata", "http_port", FieldValue::Int(9123))
            .unwrap();
        ws.set_value("sldata", "tls_mode", FieldValue::String("required".into()))
            .unwrap();
        ws.set_value("sldata", "control_enabled", FieldValue::Bool(true))
            .unwrap();
        ws.set_value("sldata", "control_transport", FieldValue::String("ws".into()))
            .unwrap();
        ws.set_value(
            "echo",
            "bind_address",
            FieldValue::String("192.168.1.10".into()),
        )
        .unwrap();
        ws.set_value("echo", "voice_port", FieldValue::Int(9222))
            .unwrap();
        ws.set_value("sldata", "webdav_upload_enabled", FieldValue::Bool(true))
            .unwrap();
        ws.set_value(
            "sldata",
            "webdav_url",
            FieldValue::String("https://dav.example.com/rec/".into()),
        )
        .unwrap();

        let views = build_endpoint_views(&ws);
        let find = |id: &str| views.iter().find(|v| v.id == id).unwrap();

        let data = find("core_get_sl_data");
        assert_eq!(data.resolved_url, "https://127.0.0.1:9123/get_sl_data");
        assert!(data.effective_enabled);

        let ctrl_ws = find("core_control_ws");
        assert_eq!(ctrl_ws.resolved_url, "wss://127.0.0.1:9123/ws/control");
        assert!(ctrl_ws.effective_enabled);

        let sub_ev = find("acl_ws_subscribe_events");
        assert_eq!(sub_ev.resolved_url, "wss://127.0.0.1:9123/ws/control");

        let whoami = find("core_control_whoami");
        assert_eq!(whoami.resolved_url, "https://127.0.0.1:9123/control/whoami");
        assert!(whoami.effective_enabled);

        let danger_status = find("danger_status");
        assert_eq!(
            danger_status.resolved_url,
            "https://127.0.0.1:9123/control/danger/status"
        );
        assert!(danger_status.effective_enabled);

        let echo_ws = find("echo_ws");
        assert_eq!(echo_ws.resolved_url, "ws://192.168.1.10:9222/ws");
        assert!(echo_ws.effective_enabled);

        let echo_bridge = find("echo_plugins_view");
        assert_eq!(
            echo_bridge.resolved_url,
            "https://127.0.0.1:9123/plugins/echoexpress/<route>"
        );
        assert!(echo_bridge.effective_enabled);

        let webdav = find("ext_webdav_outbound");
        assert_eq!(webdav.resolved_url, "https://dav.example.com/rec/");
        assert!(webdav.effective_enabled);

        let displaykit = find("ext_displaykit_display");
        assert_eq!(displaykit.method, "POST");
        assert_eq!(
            displaykit.resolved_url,
            "https://127.0.0.1:9123/control/admin/display"
        );
        assert!(displaykit.effective_enabled);

        let slplayer = find("ext_slplayer_control");
        assert_eq!(slplayer.module_id, "slplayer");
        assert_eq!(
            slplayer.resolved_url,
            "https://127.0.0.1:9123/control/plugins/slplayer"
        );
        // /control/plugins/ is disabled in default endpoint_catalog.
        assert!(!slplayer.effective_enabled);

        // Removed dead routes must not exist in ENDPOINT_CATALOG.
        assert!(!views
            .iter()
            .any(|v| v.path == "/control/danger/recordings/stream" || v.path == "/health"));

        // Every one of the 9 modules must be represented in ENDPOINT_CATALOG.
        for mod_id in [
            "danger",
            "replay",
            "displaykit",
            "webdav",
            "map",
            "slplayer",
            "reports",
            "echo",
            "hitinf",
        ] {
            assert!(
                views.iter().any(|v| v.module_id == mod_id),
                "missing endpoint catalog entry for module {mod_id}"
            );
        }

        let acl_map = find("acl_map");
        assert_eq!(acl_map.module_id, "map");
        assert!(acl_map.effective_enabled);

        let acl_reports = find("acl_reports");
        assert_eq!(acl_reports.module_id, "reports");
        assert!(acl_reports.effective_enabled);

        let acl_files = find("acl_files");
        assert_eq!(acl_files.module_id, "danger");
        assert!(!acl_files.effective_enabled);

        let replay = find("replay_danger_endpoints");
        assert!(!replay.effective_enabled);

        ws.apikey_current
            .endpoint_catalog
            .insert("/control/files/".to_string(), true);
        let views_files = build_endpoint_views(&ws);
        let acl_files_on = views_files.iter().find(|v| v.id == "acl_files").unwrap();
        assert!(acl_files_on.effective_enabled);

        ws.set_value("sldata", "danger_zone_enabled", FieldValue::Bool(true))
            .unwrap();
        ws.set_value("sldata", "danger_replays_enabled", FieldValue::Bool(true))
            .unwrap();
        let views2 = build_endpoint_views(&ws);
        let replay2 = views2
            .iter()
            .find(|v| v.id == "replay_danger_endpoints")
            .unwrap();
        assert!(replay2.effective_enabled);
    }
}
