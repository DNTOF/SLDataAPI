#ifndef _POSIX_C_SOURCE
#define _POSIX_C_SOURCE 200809L
#endif

#include "core.h"
#include "lzss.h"

#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static void make_dir_p(const char *path) {
    char buf[SLDA_MAX_PATH];
    snprintf(buf, sizeof(buf), "%s", path);
    for (char *p = buf + 1; *p; p++) {
        if (*p == '/') {
            *p = '\0';
            mkdir(buf, 0755);
            *p = '/';
        }
    }
    mkdir(buf, 0755);
}

static void write_file_str(const char *path, const char *content) {
    char parent[SLDA_MAX_PATH];
    snprintf(parent, sizeof(parent), "%s", path);
    char *slash = strrchr(parent, '/');
    if (slash) {
        *slash = '\0';
        make_dir_p(parent);
    }
    assert(core_atomic_write_bytes(path, (const uint8_t *)content, strlen(content)));
}

static void rm_rf(const char *path) {
    char cmd[SLDA_MAX_PATH + 32];
    snprintf(cmd, sizeof(cmd), "rm -rf '%s'", path);
    int rc = system(cmd);
    (void)rc;
}

static void test_lzss_and_metadata(void) {
    const char *sample = "SLDataAPI_TEST_PATTERN_123456_SLDataAPI_TEST_PATTERN_123456_SLDataAPI!";
    size_t slen = strlen(sample);
    uint8_t comp[256], decomp[256];
    size_t clen = lzss_compress((const uint8_t *)sample, slen, comp, sizeof(comp));
    assert(clen > 0 && clen < slen);
    size_t dlen = lzss_decompress(comp, clen, decomp, sizeof(decomp));
    assert(dlen == slen);
    assert(memcmp(sample, decomp, slen) == 0);

    MetadataStore meta;
    assert(core_meta_load(&meta));
    assert(meta.section_count == 17);
    assert(meta.field_count == 106);
    assert(meta.module_count == 9);
    assert(meta.acl_count == 26);
    assert(meta.route_count == 46);

    /* Validate all 17 sections have ZH & EN */
    for (int i = 0; i < meta.section_count; i++) {
        assert(meta.sections[i].title && meta.sections[i].title[0]);
        assert(meta.sections[i].title_en && meta.sections[i].title_en[0]);
        assert(strcmp(core_section_title(&meta.sections[i], LANG_ZH), meta.sections[i].title) == 0);
        assert(strcmp(core_section_title(&meta.sections[i], LANG_EN), meta.sections[i].title_en) == 0);
    }

    int c0 = 0, c1 = 0, c2 = 0;
    for (int i = 0; i < meta.field_count; i++) {
        const FieldMeta *f = &meta.fields[i];
        if (f->file_idx == 0) c0++;
        else if (f->file_idx == 1) c1++;
        else if (f->file_idx == 2) c2++;
        assert(f->key && f->key[0]);
        assert(f->label && f->label[0]);
        assert(f->label_en && f->label_en[0]);
        assert(f->desc && f->desc[0]);
        assert(f->desc_en && f->desc_en[0]);
        if (f->placeholder && f->placeholder[0]) {
            assert(f->placeholder_en && f->placeholder_en[0]);
        }
        assert(strcmp(f->key, "auto_update_compat_allow_prerelease") != 0);
        assert(strcmp(core_field_label(f, LANG_ZH), f->label) == 0);
        assert(strcmp(core_field_label(f, LANG_EN), f->label_en) == 0);
    }
    assert(c0 == 74);
    assert(c1 == 18);
    assert(c2 == 14);

    /* Validate all 9 modules have ZH & EN */
    for (int i = 0; i < meta.module_count; i++) {
        const ModuleMeta *m = &meta.modules[i];
        assert(m->config_path && m->config_path[0]);
        assert(m->config_path_en && m->config_path_en[0]);
        assert(m->desc && m->desc[0]);
        assert(m->desc_en && m->desc_en[0]);
    }
    assert(strcmp(meta.modules[0].id, "danger") == 0);
    assert(strcmp(meta.modules[4].id, "map") == 0);
    assert(strcmp(meta.modules[5].id, "slplayer") == 0);
    assert(strcmp(meta.modules[5].name, "SLDataAPI.Module.SlPlayer") == 0);
    assert(strcmp(meta.modules[5].short_name, "SlPlayer") == 0);
    assert(strcmp(meta.modules[5].asset_prefix, "SLDataAPI.Module.SlPlayer") == 0);
    assert(meta.modules[5].is_submodule);
    assert(strcmp(meta.modules[6].id, "reports") == 0);
    assert(strcmp(meta.modules[6].name, "SLDataAPI.Module.Reports") == 0);
    assert(strcmp(meta.modules[6].short_name, "Reports") == 0);
    assert(strcmp(meta.modules[6].asset_prefix, "SLDataAPI.Module.Reports") == 0);
    assert(strcmp(meta.modules[6].config_path, "SLDataAPI/config.yml") == 0);
    assert(meta.modules[6].is_submodule);
    assert(strcmp(meta.modules[8].id, "hitinf") == 0);

    /* Validate all 26 ACLs have ZH & EN */
    int dr = 0, drw = 0, ddis = 0;
    for (int i = 0; i < meta.acl_count; i++) {
        const AclMeta *a = &meta.acls[i];
        if (a->default_duty == DUTY_READ) dr++;
        else if (a->default_duty == DUTY_READ_WRITE) drw++;
        else ddis++;
        assert(a->key && a->key[0]);
        assert(a->category && a->category[0]);
        assert(a->category_en && a->category_en[0]);
        assert(a->label && a->label[0]);
        assert(a->label_en && a->label_en[0]);
        assert(a->desc && a->desc[0]);
        assert(a->desc_en && a->desc_en[0]);
    }
    assert(dr == 5);
    assert(drw == 2);
    assert(ddis == 19);

    /* Validate all 46 routes have ZH & EN */
    bool saw_acl_map = false;
    bool saw_acl_reports = false;
    bool saw_acl_files = false;
    for (int i = 0; i < meta.route_count; i++) {
        const RouteMeta *r = &meta.routes[i];
        assert(r->category && r->category[0]);
        assert(r->category_en && r->category_en[0]);
        assert(r->label && r->label[0]);
        assert(r->label_en && r->label_en[0]);
        assert(r->desc && r->desc[0]);
        assert(r->desc_en && r->desc_en[0]);
        assert(r->auth_note && r->auth_note[0]);
        assert(r->auth_note_en && r->auth_note_en[0]);
        if (strcmp(r->id, "acl_map") == 0) {
            assert(strcmp(r->module_id, "map") == 0);
            saw_acl_map = true;
        }
        if (strcmp(r->id, "acl_reports") == 0) {
            assert(strcmp(r->module_id, "reports") == 0);
            saw_acl_reports = true;
        }
        if (strcmp(r->id, "acl_files") == 0) {
            assert(strcmp(r->module_id, "danger") == 0);
            saw_acl_files = true;
        }
    }
    assert(saw_acl_map);
    assert(saw_acl_reports);
    assert(saw_acl_files);

    assert(strstr(meta.fields[0].label, "调试日志") != NULL);
    assert(strcmp(meta.fields[0].label_en, "Debug Logging") == 0);
    assert(strcmp(core_duty_label_lang(DUTY_DISABLED, LANG_ZH), "禁用") == 0);
    assert(strcmp(core_duty_label_lang(DUTY_READ, LANG_ZH), "只读") == 0);
    assert(strcmp(core_duty_label_lang(DUTY_READ_WRITE, LANG_ZH), "读写") == 0);
    assert(strcmp(core_duty_label_lang(DUTY_DISABLED, LANG_EN), "Disabled") == 0);
    assert(strcmp(core_duty_label_lang(DUTY_READ, LANG_EN), "Read-Only") == 0);
    assert(strcmp(core_duty_label_lang(DUTY_READ_WRITE, LANG_EN), "Read/Write") == 0);

    core_meta_free(&meta);
    printf("PASS: test_lzss_and_metadata\n");
}

static void save_env_var(const char *name, char *buf, size_t cap, bool *was_set) {
    const char *v = getenv(name);
    if (v) {
        *was_set = true;
        snprintf(buf, cap, "%s", v);
    } else {
        *was_set = false;
        buf[0] = '\0';
    }
}

static void restore_env_var(const char *name, const char *val, bool was_set) {
    if (was_set) {
        setenv(name, val, 1);
    } else {
        unsetenv(name);
    }
}

static void test_lang_auto_detection(void) {
    char orig_all[128], orig_msg[128], orig_lang[128];
    bool had_all = false, had_msg = false, had_lang = false;
    save_env_var("LC_ALL", orig_all, sizeof(orig_all), &had_all);
    save_env_var("LC_MESSAGES", orig_msg, sizeof(orig_msg), &had_msg);
    save_env_var("LANG", orig_lang, sizeof(orig_lang), &had_lang);

    /* Env precedence: LC_ALL > LC_MESSAGES > LANG */
    unsetenv("LC_ALL");
    unsetenv("LC_MESSAGES");
    unsetenv("LANG");
    assert(core_detect_system_lang() == LANG_EN);

    setenv("LANG", "zh_CN.UTF-8", 1);
    assert(core_detect_system_lang() == LANG_ZH);

    setenv("LC_MESSAGES", "en_US.UTF-8", 1);
    assert(core_detect_system_lang() == LANG_EN);

    setenv("LC_ALL", "ZH_TW.UTF-8", 1);
    assert(core_detect_system_lang() == LANG_ZH);

    setenv("LC_ALL", "C", 1);
    assert(core_detect_system_lang() == LANG_EN);

    /* config.yml language field overrides system env */
    char base[256], p[SLDA_MAX_PATH];
    snprintf(base, sizeof(base), "/tmp/slda_ctest_lang_%d", (int)getpid());
    rm_rf(base);
    snprintf(p, sizeof(p), "%s/plugins/7777/SLDataAPI.dll", base);
    write_file_str(p, "stub");
    snprintf(p, sizeof(p), "%s/configs/7777/SLDataAPI/config.yml", base);
    write_file_str(p, "language: en\nhttp_port: 8081\n");

    setenv("LC_ALL", "zh_CN.UTF-8", 1);
    Workspace ws;
    assert(core_workspace_init(&ws, base, false));
    assert(ws.lang == LANG_EN);
    assert(strstr(ws.env.scope_label, "Scope:") != NULL);
    assert(strcmp(ws.modules[0].status_msg, "Not Installed") == 0);

    /* Runtime switch back to ZH updates env/modules/routes */
    core_workspace_set_lang(&ws, LANG_ZH);
    assert(ws.lang == LANG_ZH);
    assert(strstr(ws.env.scope_label, "作用域:") != NULL);
    assert(strcmp(ws.modules[0].status_msg, "未安装") == 0);
    RouteView rv;
    core_resolve_route(&ws, 0, &rv);
    assert(strcmp(rv.status_label, "已启用") == 0);
    core_workspace_set_lang(&ws, LANG_EN);
    core_resolve_route(&ws, 0, &rv);
    assert(strcmp(rv.status_label, "Enabled") == 0);

    /* config.yml language: zh-CN overrides EN env */
    write_file_str(p, "language: zh-CN\nhttp_port: 8081\n");
    setenv("LC_ALL", "en_US.UTF-8", 1);
    assert(core_workspace_reload(&ws, base, false));
    assert(ws.lang == LANG_ZH);

    /* Empty/missing language falls back to system env */
    write_file_str(p, "http_port: 8081\n");
    setenv("LC_ALL", "en_US.UTF-8", 1);
    assert(core_workspace_reload(&ws, base, false));
    assert(ws.lang == LANG_EN);
    setenv("LC_ALL", "zh_CN.UTF-8", 1);
    assert(core_workspace_reload(&ws, base, false));
    assert(ws.lang == LANG_ZH);

    core_workspace_free(&ws);
    rm_rf(base);
    restore_env_var("LC_ALL", orig_all, had_all);
    restore_env_var("LC_MESSAGES", orig_msg, had_msg);
    restore_env_var("LANG", orig_lang, had_lang);
    printf("PASS: test_lang_auto_detection\n");
}

static void test_detect_port_fallback_and_version(void) {
    char base[256];
    snprintf(base, sizeof(base), "/tmp/slda_ctest_det_%d", (int)getpid());
    rm_rf(base);

    char p[SLDA_MAX_PATH];
    snprintf(p, sizeof(p), "%s/LabAPI/plugins/7777/SLDataAPI.dll", base);
    write_file_str(p, "stub");
    snprintf(p, sizeof(p), "%s/LabAPI/plugins/7777/modules/SLDataAPI.Module.DangerZone.dll", base);
    write_file_str(p, "stub");
    snprintf(p, sizeof(p), "%s/LabAPI/plugins/global/EchoExpress.dll", base);
    write_file_str(p, "stub");
    snprintf(p, sizeof(p), "%s/LabAPI/configs/global/SLDataAPI", base);
    make_dir_p(p);

    char root_dir[SLDA_MAX_PATH];
    snprintf(root_dir, sizeof(root_dir), "%s/LabAPI", base);

    Workspace ws;
    assert(core_workspace_init(&ws, root_dir, false));
    core_workspace_set_lang(&ws, LANG_ZH);
    assert(ws.env.local_found && !ws.env.demo_mode);
    assert(strcmp(ws.env.server_scope, "7777") == 0);
    assert(strcmp(ws.env.scope_label, "作用域: 7777 (回退 global)") == 0);
    assert(ws.env.is_15);
    assert(strcmp(ws.env.game_version, SLDA_VERSION_15_LABEL) == 0);

    core_workspace_set_lang(&ws, LANG_EN);
    assert(strcmp(ws.env.scope_label, "Scope: 7777 (fallback global)") == 0);

    int m_danger = core_find_module(&ws.meta, "danger");
    int m_echo = core_find_module(&ws.meta, "echo");
    int m_hitinf = core_find_module(&ws.meta, "hitinf");
    assert(ws.modules[m_danger].installed);
    assert(strstr(ws.modules[m_danger].detected_path, "7777") != NULL);
    assert(ws.modules[m_echo].installed);
    assert(strstr(ws.modules[m_echo].detected_path, "global") != NULL);
    assert(!ws.modules[m_hitinf].installed);

    /* Subdirectory launch locks port */
    snprintf(p, sizeof(p), "%s/LabAPI/configs/7777/SLDataAPI", base);
    make_dir_p(p);
    assert(core_workspace_reload(&ws, p, false));
    assert(strcmp(ws.env.server_scope, "7777") == 0);

    /* 14.x detection via marker file */
    snprintf(p, sizeof(p), "%s/LabAPI/labapi_version.txt", base);
    write_file_str(p, "SCP:SL 14.x\n");
    assert(core_workspace_reload(&ws, root_dir, false));
    assert(!ws.env.is_15);
    assert(strcmp(ws.env.game_version, SLDA_VERSION_14_LABEL) == 0);

    /* Missing dir -> demo mode */
    assert(core_workspace_reload(&ws, "/nonexistent-slda-test-dir-99999", false));
    assert(ws.env.demo_mode);
    assert(!ws.env.local_found);

    /* Global-only fallback */
    char gbase[256];
    snprintf(gbase, sizeof(gbase), "/tmp/slda_ctest_g_%d", (int)getpid());
    rm_rf(gbase);
    snprintf(p, sizeof(p), "%s/plugins/global/SLDataAPI.dll", gbase);
    write_file_str(p, "stub");
    snprintf(p, sizeof(p), "%s/configs/global", gbase);
    make_dir_p(p);
    assert(core_workspace_reload(&ws, gbase, false));
    core_workspace_set_lang(&ws, LANG_ZH);
    assert(strcmp(ws.env.server_scope, "global") == 0);
    assert(strcmp(ws.env.scope_label, "作用域: global") == 0);

    core_workspace_free(&ws);
    rm_rf(base);
    rm_rf(gbase);
    printf("PASS: test_detect_port_fallback_and_version\n");
}

static void test_lossless_yaml_and_diff(void) {
    Workspace ws;
    assert(core_workspace_init(&ws, NULL, true));

    const char *orig =
        "# 用户顶部注释\n"
        "debug: false\n"
        "custom_unknown_key: \"keep_me_123\"\n"
        "# 端口说明\n"
        "http_port: 8081\n"
        "trusted_proxies:\n"
        "  - 10.0.0.1\n"
        "  - 192.168.0.0/16\n";

    free(ws.raw_files[FILE_SLDATA]);
    ws.raw_files[FILE_SLDATA] = strdup(orig);
    core_parse_config_yaml(&ws, FILE_SLDATA, orig);

    assert(strcmp(core_get_value(&ws, FILE_SLDATA, "http_port"), "8081") == 0);
    assert(strcmp(core_get_value(&ws, FILE_SLDATA, "debug"), "false") == 0);
    assert(strstr(core_get_value(&ws, FILE_SLDATA, "trusted_proxies"), "10.0.0.1") != NULL);

    /* Unmodified render produces empty diff */
    char *base = core_render_config_yaml(&ws, FILE_SLDATA, true);
    char *same = core_render_config_yaml(&ws, FILE_SLDATA, false);
    char *empty_diff = core_unified_diff("SLDataAPI/config.yml", base, same);
    assert(empty_diff[0] == '\0');
    free(empty_diff);

    /* Modify existing + add missing key + special YAML quoting */
    core_set_value(&ws, FILE_SLDATA, "http_port", "9091");
    core_set_value(&ws, FILE_SLDATA, "debug", "true");
    core_set_value(&ws, FILE_SLDATA, "verify_token", "P@ss:word#1 \"q\"\\x");
    core_set_value(&ws, FILE_SLDATA, "trusted_proxies", "127.0.0.1\n172.16.0.0/12");

    char *mod = core_render_config_yaml(&ws, FILE_SLDATA, false);
    assert(strstr(mod, "# 用户顶部注释") != NULL);
    assert(strstr(mod, "custom_unknown_key: \"keep_me_123\"") != NULL);
    assert(strstr(mod, "# 端口说明") != NULL);
    assert(strstr(mod, "http_port: 9091") != NULL);
    assert(strstr(mod, "debug: true") != NULL);
    assert(strstr(mod, "  - 127.0.0.1") != NULL);
    assert(strstr(mod, "  - 172.16.0.0/12") != NULL);
    assert(strstr(mod, "verify_token: \"P@ss:word#1 \\\"q\\\"\\\\x\"") != NULL);

    char *diff = core_unified_diff("SLDataAPI/config.yml", base, mod);
    assert(strstr(diff, "--- a/SLDataAPI/config.yml") != NULL);
    assert(strstr(diff, "+++ b/SLDataAPI/config.yml") != NULL);
    assert(strstr(diff, "-http_port: 8081") != NULL);
    assert(strstr(diff, "+http_port: 9091") != NULL);
    assert(strstr(diff, "+debug: true") != NULL);

    /* Round-trip check */
    core_parse_config_yaml(&ws, FILE_SLDATA, mod);
    assert(strcmp(core_get_value(&ws, FILE_SLDATA, "http_port"), "9091") == 0);
    assert(strcmp(core_get_value(&ws, FILE_SLDATA, "verify_token"), "P@ss:word#1 \"q\"\\x") == 0);

    free(base);
    free(same);
    free(mod);
    free(diff);
    core_workspace_free(&ws);
    printf("PASS: test_lossless_yaml_and_diff\n");
}

static void test_lossless_apikey_v2(void) {
    Workspace ws;
    assert(core_workspace_init(&ws, NULL, true));

    const char *raw_v1 =
        "# 自定义密钥配置注释\n"
        "endpoint_catalog_version: 1\n"
        "custom_top_field: keep_top\n"
        "endpoint_catalog:\n"
        "  \"/control/player/inventory\": false\n"
        "  \"/control/console/\": false\n"
        "templates:\n"
        "  duty:\n"
        "    description: \"自定义值班\"\n"
        "    endpoints:\n"
        "      \"/control/player/data\": { read: true, write: false }\n"
        "      \"/control/logs\": true\n"
        "  observer:\n"
        "    description: \"观察者模板\"\n"
        "    endpoints:\n"
        "      \"/control/logs\": true\n"
        "keys:\n"
        "  - id: \"k_01\"\n"
        "    sha256: \"abcdef0123456789abcdef0123456789\"\n"
        "    role: \"duty\"\n";

    free(ws.raw_files[FILE_APIKEY]);
    ws.raw_files[FILE_APIKEY] = strdup(raw_v1);
    core_parse_apikey_yaml(&ws, raw_v1);

    /* Verify v1 -> v2 migration */
    assert(ws.apikey_version == 2);
    assert(ws.apikey_migrated);
    int inv = -1, con = -1, pdata = -1;
    for (int i = 0; i < ws.meta.acl_count; i++) {
        if (strcmp(ws.meta.acls[i].key, "/control/player/inventory") == 0) inv = i;
        if (strcmp(ws.meta.acls[i].key, "/control/console/") == 0) con = i;
        if (strcmp(ws.meta.acls[i].key, "/control/player/data") == 0) pdata = i;
    }
    assert(inv >= 0 && ws.acl_current[inv]);
    assert(con >= 0 && !ws.acl_current[con]);
    assert(pdata >= 0 && ws.duty_current[pdata] == DUTY_READ);

    /* Toggle ACL & change duty perm */
    ws.acl_current[con] = true;
    ws.duty_current[pdata] = DUTY_READ_WRITE;

    char *out = core_render_apikey_yaml(&ws, false);
    assert(strstr(out, "# 自定义密钥配置注释") != NULL);
    assert(strstr(out, "endpoint_catalog_version: 2") != NULL);
    assert(strstr(out, "custom_top_field: keep_top") != NULL);
    assert(strstr(out, "\"/control/console/\": true") != NULL);
    assert(strstr(out, "\"/control/player/data\": true") != NULL);
    assert(strstr(out, "observer:") != NULL);
    assert(strstr(out, "abcdef0123456789abcdef0123456789") != NULL);

    free(out);
    core_workspace_free(&ws);
    printf("PASS: test_lossless_apikey_v2\n");
}

static void test_backup_and_restore(void) {
    char base[256];
    snprintf(base, sizeof(base), "/tmp/slda_ctest_bak_%d", (int)getpid());
    rm_rf(base);

    char p[SLDA_MAX_PATH];
    snprintf(p, sizeof(p), "%s/plugins/7777/SLDataAPI.dll", base);
    write_file_str(p, "stub");
    snprintf(p, sizeof(p), "%s/configs/7777/SLDataAPI/config.yml", base);
    write_file_str(p, "http_port: 8081\n# original\n");

    Workspace ws;
    assert(core_workspace_init(&ws, base, false));
    core_set_value(&ws, FILE_SLDATA, "http_port", "9101");
    char rep[256];
    assert(core_save_all(&ws, rep, sizeof(rep)));

    /* Second save in same second must create a distinct collision-safe .bak */
    core_set_value(&ws, FILE_SLDATA, "http_port", "9202");
    assert(core_save_all(&ws, rep, sizeof(rep)));

    char bak[SLDA_MAX_PATH];
    assert(core_find_latest_backup(ws.env.configs_dir, FILE_SLDATA, bak, sizeof(bak)));
    char *bak_txt = core_read_file_utf8(bak, NULL);
    assert(bak_txt && strstr(bak_txt, "http_port: 9101") != NULL);
    free(bak_txt);

    /* Restore rolls back from latest .bak (9101) */
    assert(core_restore_all_latest_backups(&ws, rep, sizeof(rep)));
    assert(strcmp(core_get_value(&ws, FILE_SLDATA, "http_port"), "9101") == 0);

    core_workspace_free(&ws);
    rm_rf(base);
    printf("PASS: test_backup_and_restore\n");
}

static void test_dynamic_urls(void) {
    Workspace ws;
    assert(core_workspace_init(&ws, NULL, true));

    core_set_value(&ws, FILE_SLDATA, "http_port", "9123");
    core_set_value(&ws, FILE_SLDATA, "tls_mode", "required");
    core_set_value(&ws, FILE_SLDATA, "control_enabled", "true");
    core_set_value(&ws, FILE_SLDATA, "control_transport", "ws");
    core_set_value(&ws, FILE_ECHO, "bind_address", "192.168.1.10");
    core_set_value(&ws, FILE_ECHO, "voice_port", "9222");

    bool saw_data = false, saw_ws = false, saw_echo = false;
    for (int i = 0; i < ws.meta.route_count; i++) {
        RouteView rv;
        core_resolve_route(&ws, i, &rv);
        if (strcmp(ws.meta.routes[i].id, "core_get_sl_data") == 0) {
            assert(strcmp(rv.resolved_url, "https://127.0.0.1:9123/get_sl_data") == 0);
            assert(rv.effective_enabled);
            saw_data = true;
        } else if (strcmp(ws.meta.routes[i].id, "core_control_ws") == 0) {
            assert(strcmp(rv.resolved_url, "wss://127.0.0.1:9123/control/ws") == 0);
            assert(rv.effective_enabled);
            saw_ws = true;
        } else if (strcmp(ws.meta.routes[i].id, "echo_ws") == 0) {
            assert(strcmp(rv.resolved_url, "ws://192.168.1.10:9222/ws") == 0);
            assert(rv.effective_enabled);
            saw_echo = true;
        }
    }
    assert(saw_data && saw_ws && saw_echo);

    core_workspace_free(&ws);
    printf("PASS: test_dynamic_urls\n");
}

static void test_json_and_asset_selection(void) {
    const char *json =
        "{\"tag_name\":\"v2.3.4\",\"assets\":["
        "{\"name\":\"HitINF-14.x.dll\",\"browser_download_url\":\"https://example.com/h14.dll\"},"
        "{\"name\":\"HitINF-15.0.dll\",\"browser_download_url\":\"https://example.com/h15.dll\"},"
        "{\"name\":\"HitINF-15.0.dll.sha256\",\"browser_download_url\":\"https://example.com/h15.sha\"}"
        "]}";

    char tag[64];
    assert(core_json_extract_string(json, "tag_name", tag, sizeof(tag)));
    assert(strcmp(tag, "v2.3.4") == 0);

    ParsedReleaseAsset assets[8];
    int n = core_parse_release_assets(json, assets, 8);
    assert(n == 3);

    ReleaseAssetInfo infos[8];
    for (int i = 0; i < n; i++) {
        infos[i].name = assets[i].name;
        infos[i].url = assets[i].url;
    }
    int idx15 = core_select_release_asset(infos, n, "HitINF", true);
    int idx14 = core_select_release_asset(infos, n, "HitINF", false);
    assert(idx15 == 1);
    assert(idx14 == 0);
    assert(core_select_checksum_asset(infos, n, assets[idx15].name) == 2);

    printf("PASS: test_json_and_asset_selection\n");
}

int main(void) {
    test_lzss_and_metadata();
    test_lang_auto_detection();
    test_detect_port_fallback_and_version();
    test_lossless_yaml_and_diff();
    test_lossless_apikey_v2();
    test_backup_and_restore();
    test_dynamic_urls();
    test_json_and_asset_selection();
    printf("ALL TESTS PASSED!\n");
    return 0;
}
