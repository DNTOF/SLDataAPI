#ifndef SLDA_CORE_H
#define SLDA_CORE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define SLDA_MAX_PATH 1024
#define SLDA_MAX_OPTIONS 8
#define SLDA_MAX_MODULES 9
#define SLDA_MAX_ACLS 26
#define SLDA_VERSION_15_LABEL "SCP:SL 15.0 (LabAPI 2.0)"
#define SLDA_VERSION_14_LABEL "SCP:SL 14.x"

typedef enum {
    LANG_ZH = 0,
    LANG_EN = 1
} UiLang;

typedef enum {
    FILE_SLDATA = 0,
    FILE_ECHO   = 1,
    FILE_HITINF = 2,
    FILE_APIKEY = 3,
    FILE_COUNT  = 4
} FileId;

typedef enum {
    FT_BOOL   = 0,
    FT_INT    = 1,
    FT_FLOAT  = 2,
    FT_STRING = 3,
    FT_SECRET = 4,
    FT_ENUM   = 5,
    FT_LIST   = 6
} FieldType;

enum {
    FLD_FLAG_HAS_MIN    = 1u << 0,
    FLD_FLAG_HAS_MAX    = 1u << 1,
    FLD_FLAG_RESTART    = 1u << 2,
    FLD_FLAG_ONLY15     = 1u << 3,
    FLD_FLAG_DANGER     = 1u << 4,
    FLD_FLAG_DEPRECATED = 1u << 5,
    FLD_FLAG_BYTES      = 1u << 6
};

typedef enum {
    DUTY_DISABLED   = 0, /* 禁用 -> false */
    DUTY_READ       = 1, /* 只读 -> { read: true, write: false } */
    DUTY_READ_WRITE = 2  /* 读写 -> true */
} DutyPerm;

typedef enum {
    DETECT_SRC_DEMO_FORCED = 0,
    DETECT_SRC_DEMO_MISSING_CUSTOM,
    DETECT_SRC_DEMO_AUTO_MISSING,
    DETECT_SRC_CUSTOM_DIR,
    DETECT_SRC_EXE_DIR,
    DETECT_SRC_CWD_DIR,
    DETECT_SRC_AUTO_LOCAL
} DetectSource;

typedef enum {
    VER_REASON_DEFAULT_15 = 0,
    VER_REASON_MARKER_FILE,
    VER_REASON_DLL_NAME,
    VER_REASON_CONFIG_FILE
} VerReasonKind;

typedef struct {
    uint8_t file_idx;
    const char *title;
    const char *title_en;
    const char *module_id;
} SectionMeta;

typedef struct {
    uint8_t file_idx;
    uint8_t section_idx;
    uint8_t field_type;
    uint8_t flags;
    int64_t min_val;
    int64_t max_val;
    uint8_t opt_count;
    const char *key;
    const char *default_val;
    const char *label;
    const char *label_en;
    const char *desc;
    const char *desc_en;
    const char *placeholder;
    const char *placeholder_en;
    const char *module_id;
    const char *options[SLDA_MAX_OPTIONS];
} FieldMeta;

typedef struct {
    uint8_t is_submodule;
    const char *id;
    const char *name;
    const char *short_name;
    const char *asset_prefix;
    const char *repo;
    const char *config_path;
    const char *config_path_en;
    const char *desc;
    const char *desc_en;
} ModuleMeta;

typedef struct {
    uint8_t default_enabled;
    uint8_t default_duty;
    uint8_t danger;
    const char *key;
    const char *category;
    const char *category_en;
    const char *label;
    const char *label_en;
    const char *desc;
    const char *desc_en;
} AclMeta;

typedef struct {
    uint8_t danger;
    int8_t acl_idx;
    int8_t toggle_file_idx;
    const char *id;
    const char *method;
    const char *path;
    const char *module_id;
    const char *category;
    const char *category_en;
    const char *label;
    const char *label_en;
    const char *desc;
    const char *desc_en;
    const char *auth_note;
    const char *auth_note_en;
    const char *toggle_key;
} RouteMeta;

typedef struct {
    uint8_t *blob;
    size_t blob_len;
    uint16_t field_count;
    uint16_t module_count;
    uint16_t acl_count;
    uint16_t route_count;
    uint16_t section_count;
    SectionMeta *sections;
    FieldMeta *fields;
    ModuleMeta *modules;
    AclMeta *acls;
    RouteMeta *routes;
} MetadataStore;

typedef struct {
    char labapi_root[SLDA_MAX_PATH];
    char server_scope[128];
    char plugins_dir[SLDA_MAX_PATH];
    char plugins_fallback_dir[SLDA_MAX_PATH];
    char configs_dir[SLDA_MAX_PATH];
    char configs_fallback_dir[SLDA_MAX_PATH];
    char scope_label[192];
    char game_version[64];
    bool is_15;
    bool local_found;
    bool demo_mode;
    uint8_t detect_source;
    uint8_t ver_reason_kind;
    char ver_reason_detail[128];
    char detect_note[512];
} DetectedEnv;

typedef struct {
    bool installed;
    char detected_path[SLDA_MAX_PATH];
    char version_hint[32];
    char remote_tag[64];
    char status_msg[256];
} ModuleState;

typedef struct {
    char resolved_url[512];
    bool effective_enabled;
    char status_label[64];
    char status_reason[256];
} RouteView;

typedef struct {
    MetadataStore meta;
    DetectedEnv env;
    ModuleState modules[SLDA_MAX_MODULES];
    char **baseline_vals;
    char **current_vals;
    char *raw_files[FILE_COUNT];
    char *demo_bak[FILE_COUNT];
    uint32_t apikey_version;
    bool apikey_migrated;
    bool acl_baseline[SLDA_MAX_ACLS];
    bool acl_current[SLDA_MAX_ACLS];
    uint8_t duty_baseline[SLDA_MAX_ACLS];
    uint8_t duty_current[SLDA_MAX_ACLS];
    char sldata_raw_lang[32];
    UiLang lang;
} Workspace;

typedef struct {
    const char *name;
    const char *url;
} ReleaseAssetInfo;

typedef struct {
    char name[192];
    char url[512];
} ParsedReleaseAsset;

/* Simple growable UTF-8 string builder (public for tests and GUI). */
typedef struct {
    char *data;
    size_t len;
    size_t cap;
} StrBuf;

void sb_init(StrBuf *sb);
void sb_free(StrBuf *sb);
bool sb_reserve(StrBuf *sb, size_t extra);
bool sb_append_mem(StrBuf *sb, const char *s, size_t n);
bool sb_append(StrBuf *sb, const char *s);
bool sb_append_char(StrBuf *sb, char c);
bool sb_append_i64(StrBuf *sb, int64_t v);

/* Metadata & file helpers */
const char *core_file_rel_path(FileId fid);
const char *core_file_id_name(FileId fid);
const char *core_duty_label(uint8_t perm);
const char *core_duty_label_lang(uint8_t perm, UiLang lang);
const char *core_duty_yaml(uint8_t perm);
bool core_meta_load(MetadataStore *meta);
void core_meta_free(MetadataStore *meta);

/* i18n helpers & language auto-detection */
const char *core_pick_str(UiLang lang, const char *zh, const char *en);
const char *core_lang_code(UiLang lang);
bool core_parse_lang_code(const char *s, UiLang *out);
UiLang core_detect_system_lang(void);
UiLang core_detect_lang(const Workspace *ws);
void core_env_localize(DetectedEnv *env, UiLang lang);
void core_workspace_set_lang(Workspace *ws, UiLang lang);

const char *core_section_title(const SectionMeta *s, UiLang lang);
const char *core_field_label(const FieldMeta *f, UiLang lang);
const char *core_field_desc(const FieldMeta *f, UiLang lang);
const char *core_field_placeholder(const FieldMeta *f, UiLang lang);
const char *core_module_desc(const ModuleMeta *m, UiLang lang);
const char *core_module_config_path(const ModuleMeta *m, UiLang lang);
const char *core_acl_category(const AclMeta *a, UiLang lang);
const char *core_acl_label(const AclMeta *a, UiLang lang);
const char *core_acl_desc(const AclMeta *a, UiLang lang);
const char *core_route_category(const RouteMeta *r, UiLang lang);
const char *core_route_label(const RouteMeta *r, UiLang lang);
const char *core_route_desc(const RouteMeta *r, UiLang lang);
const char *core_route_auth_note(const RouteMeta *r, UiLang lang);

/* Minimal JSON helpers shared by WinHTTP and Linux curl clients */
bool core_json_extract_string(const char *json, const char *key, char *out, size_t cap);
int core_parse_release_assets(const char *json, ParsedReleaseAsset *out, int max_count);

/* Environment & module detection (read-only game version detection, no override) */
void core_detect_env(const char *custom_dir, bool force_demo, DetectedEnv *out);
void core_detect_modules(const DetectedEnv *env, const MetadataStore *meta, ModuleState *out);

/* Workspace lifecycle */
bool core_workspace_init(Workspace *ws, const char *custom_dir, bool force_demo);
bool core_workspace_reload(Workspace *ws, const char *custom_dir, bool force_demo);
void core_workspace_free(Workspace *ws);

/* Field accessors */
int core_find_field(const Workspace *ws, int file_idx, const char *key);
int core_find_module(const MetadataStore *meta, const char *module_id);
const char *core_get_value(const Workspace *ws, int file_idx, const char *key);
bool core_set_value(Workspace *ws, int file_idx, const char *key, const char *val);
bool core_is_field_modified(const Workspace *ws, int field_idx);
bool core_is_acl_modified(const Workspace *ws, int acl_idx);
int core_modified_count(const Workspace *ws);
void core_reset_field_default(Workspace *ws, int field_idx);
void core_reset_acls_default(Workspace *ws);

/* Lossless YAML parsing & rendering */
void core_parse_config_yaml(Workspace *ws, int file_idx, const char *yaml);
void core_parse_apikey_yaml(Workspace *ws, const char *yaml);
char *core_render_config_yaml(const Workspace *ws, int file_idx, bool use_baseline);
char *core_render_apikey_yaml(const Workspace *ws, bool use_baseline);
char *core_render_file(const Workspace *ws, FileId fid, bool use_baseline);

/* Unified diff (returns heap-allocated UTF-8 string; empty "" when identical) */
char *core_unified_diff(const char *rel_path, const char *old_text, const char *new_text);

/* Atomic save with .bak backup & one-click rollback */
bool core_save_all(Workspace *ws, char *report_buf, size_t report_cap);
bool core_find_latest_backup(const char *configs_dir, FileId fid, char *out_path, size_t out_cap);
bool core_restore_all_latest_backups(Workspace *ws, char *report_buf, size_t report_cap);

/* Dynamic endpoint URL & status resolver */
void core_resolve_route(const Workspace *ws, int route_idx, RouteView *out);

/* Release asset matching helper */
int core_select_release_asset(const ReleaseAssetInfo *assets, int count,
                              const char *asset_prefix, bool is_15);
int core_select_checksum_asset(const ReleaseAssetInfo *assets, int count,
                               const char *primary_name);

/* Portable UTF-8 file I/O helpers (used by GUI & tests) */
char *core_read_file_utf8(const char *path, size_t *out_len);
bool core_atomic_write_bytes(const char *path, const uint8_t *bytes, size_t len);
void core_join_path(char *out, size_t cap, const char *a, const char *b);
bool core_dir_exists(const char *path);
bool core_file_exists(const char *path);

/* Portable integer formatting helper */
void core_fmt_i64(int64_t v, char *buf, size_t cap);

#ifdef __cplusplus
}
#endif

#endif /* SLDA_CORE_H */
