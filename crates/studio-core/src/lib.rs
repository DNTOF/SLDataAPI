//! Shared core library for SLDataAPI Config Studio.
//!
//! Authored by DNTOF.

pub mod backup;
pub mod config_io;
pub mod detect;
pub mod diff;
pub mod endpoints;
pub mod i18n;
pub mod modules;
pub mod schema;
pub mod workspace;

use thiserror::Error;

/// Unified error type returned across `studio-core`.
#[derive(Debug, Error)]
pub enum StudioError {
    #[error("配置 schema 解析失败：{0}")]
    SchemaParse(String),

    #[error("文件读写失败：{0}")]
    Io(#[from] std::io::Error),

    #[error("YAML 解析失败：{0}")]
    YamlParse(String),

    #[error("未知配置文件标识：{0}")]
    UnknownFile(String),

    #[error("文件 {file_id} 中不存在配置键：{key}")]
    UnknownKey { file_id: String, key: String },

    #[error("未知模块标识：{0}")]
    UnknownModule(String),

    #[error("配置键 {file_id}.{key} 的值类型不匹配，期望：{expected}")]
    TypeMismatch {
        file_id: String,
        key: String,
        expected: String,
    },

    #[error("SHA-256 校验失败：期望 {expected}，实际 {actual}")]
    ChecksumMismatch { expected: String, actual: String },

    #[error("网络请求失败：{0}")]
    Network(String),

    #[error("未找到匹配的发布资产：{0}")]
    AssetNotFound(String),

    #[error("未找到指定的备份快照：{0}")]
    BackupNotFound(String),

    #[error("当前模式不允许执行此操作：{0}")]
    OperationNotAllowed(String),
}

/// Convenience result alias for `studio-core`.
pub type StudioResult<T> = Result<T, StudioError>;

pub use backup::{
    list_backups, read_backup, write_with_backup, write_with_backup_for_file, BackupEntry,
};
pub use config_io::{
    is_file_enabled, is_section_enabled, load_file_values, parse_yaml_for_file, render_yaml,
};
pub use detect::{auto_detect, DetectedEnv, VERSION_14_LABEL, VERSION_15_LABEL};
pub use diff::{
    compute_diff_lines, compute_diff_lines_with_context, format_diff_lines,
    format_unified_diff, modified_keys_for_file, modified_keys_summary, DiffKind, DiffLine,
};
pub use endpoints::{
    build_endpoint_views, endpoint_catalog, load_apikey_config, parse_apikey_config,
    render_apikey_yaml, ApiKeyAclConfig, EndpointCatalogItem, EndpointGrant, ResolvedEndpointView,
    APIKEY_FILE_ID, APIKEY_REL_PATH, CURRENT_CATALOG_VERSION, DEFAULT_CATALOG_ORDER,
    ENDPOINT_CATALOG,
};
pub use modules::{
    compute_sha256, detect_installed_modules, fetch_module_asset, select_checksum_asset,
    select_release_asset, verify_sha256, FetchReport, ModuleRuntimeState, ReleaseAsset,
};
pub use schema::{
    ConfigFileSchema, ConfigSectionSchema, DisplayKitConstant, FieldSchema, FieldType, FieldValue,
    ModuleSchema, StudioSchema, EMBEDDED_SCHEMA_JSON,
};
pub use workspace::{BackupSnapshot, SaveReport, StudioWorkspace};
