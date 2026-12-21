#ifdef _WIN32

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <shlobj.h>
#include <stdlib.h>
#include <string.h>

#include "core.h"
#include "win_http.h"

#define WM_APP_HTTP_DONE (WM_APP + 10)

enum {
    IDC_BTN_LANG = 1000,
    IDC_BTN_SELECT_DIR = 1001,
    IDC_BTN_RESCAN,
    IDC_BTN_SAVE,
    IDC_BTN_RESTORE,
    IDC_TAB_MAIN,

    /* Tab 0: Overview & Modules */
    IDC_EDT_SUMMARY = 1101,
    IDC_LV_MODULES,
    IDC_BTN_CHECK_UPDATE,
    IDC_BTN_FETCH_MOD,
    IDC_LBL_HTTP_STATUS,

    /* Tab 1: Config Editor */
    IDC_CMB_PLUGIN = 1201,
    IDC_EDT_SEARCH,
    IDC_LV_FIELDS,
    IDC_LBL_FLD_META,
    IDC_LBL_FLD_DESC,
    IDC_CHK_FLD_BOOL,
    IDC_CMB_FLD_ENUM,
    IDC_EDT_FLD_TEXT,
    IDC_EDT_FLD_LIST,
    IDC_BTN_FLD_DEFAULT,

    /* Tab 2: Endpoints */
    IDC_EDT_EP_PORT = 1301,
    IDC_CMB_EP_TLS,
    IDC_CMB_EP_TRANS,
    IDC_CHK_EP_CTRL,
    IDC_EDT_EP_EBIND,
    IDC_EDT_EP_EPORT,
    IDC_LV_ACLS,
    IDC_CHK_ACL_ON,
    IDC_CMB_ACL_DUTY,
    IDC_BTN_ACL_RESET,
    IDC_LV_ROUTES,

    /* Tab 3: Preview & Diff */
    IDC_CMB_PREV_FILE = 1401,
    IDC_CMB_PREV_MODE,
    IDC_EDT_PREVIEW
};

static HINSTANCE g_hInst = NULL;
static HWND g_hMain = NULL;
static HFONT g_fontUI = NULL;
static HFONT g_fontMono = NULL;
static UINT g_dpi = 96;

static Workspace *g_ws_ptr = NULL;
#define g_ws (*g_ws_ptr)
static char g_custom_dir[SLDA_MAX_PATH];
static bool g_updating_ui = false;
static bool g_http_busy = false;
static bool g_http_custom_msg = false;
static char g_http_msg[320];
static int g_sel_field = -1;
static int g_sel_acl = 0;

/* Controls */
static HWND g_lblRoot, g_lblScopeVer;
static HWND g_btnLang, g_btnDir, g_btnRescan, g_btnSave, g_btnRestore;
static HWND g_tab;

/* Tab 0 */
static HWND g_edtSummary, g_lvModules, g_btnCheckUpd, g_btnFetchMod, g_lblHttp;

/* Tab 1 */
static HWND g_lblPlugin, g_cmbPlugin, g_lblSearch, g_edtSearch, g_lvFields;
static HWND g_grpFld, g_lblFldMeta, g_lblFldDesc;
static HWND g_chkFldBool, g_cmbFldEnum, g_edtFldText, g_edtFldList, g_btnFldDefault;

/* Tab 2 */
static HWND g_lblEpPort, g_edtEpPort, g_lblEpTls, g_cmbEpTls;
static HWND g_lblEpTrans, g_cmbEpTrans, g_chkEpCtrl;
static HWND g_lblEpEbind, g_edtEpEbind, g_lblEpEport, g_edtEpEport;
static HWND g_lvAcls, g_chkAclOn, g_lblAclDuty, g_cmbAclDuty, g_btnAclReset;
static HWND g_lblRoutes, g_lvRoutes;

/* Tab 3 */
static HWND g_lblPrevFile, g_cmbPrevFile, g_lblPrevMode, g_cmbPrevMode, g_edtPreview;

static const char *T(const char *zh, const char *en) {
    return (g_ws_ptr && g_ws.lang == LANG_EN) ? en : zh;
}

static int S(int px) {
    return MulDiv(px, (int)g_dpi, 96);
}

static wchar_t *u2w(const char *s) {
    if (!s) s = "";
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    if (n <= 0) {
        return (wchar_t *)calloc(1, sizeof(wchar_t));
    }
    wchar_t *w = (wchar_t *)malloc((size_t)n * sizeof(wchar_t));
    if (!w) return NULL;
    MultiByteToWideChar(CP_UTF8, 0, s, -1, w, n);
    return w;
}

static char *w2u(const wchar_t *w) {
    if (!w) w = L"";
    int n = WideCharToMultiByte(CP_UTF8, 0, w, -1, NULL, 0, NULL, NULL);
    if (n <= 0) {
        return (char *)calloc(1, 1);
    }
    char *u = (char *)malloc((size_t)n);
    if (!u) return NULL;
    WideCharToMultiByte(CP_UTF8, 0, w, -1, u, n, NULL, NULL);
    return u;
}

static void set_text_u8(HWND h, const char *s) {
    wchar_t *w = u2w(s);
    if (w) {
        SetWindowTextW(h, w);
        free(w);
    }
}

static char *get_text_u8(HWND h) {
    int len = GetWindowTextLengthW(h);
    wchar_t *w = (wchar_t *)malloc((size_t)(len + 1) * sizeof(wchar_t));
    if (!w) return (char *)calloc(1, 1);
    GetWindowTextW(h, w, len + 1);
    char *u = w2u(w);
    free(w);
    return u;
}

static void msgbox_u8(HWND hwnd, const char *text, const char *title, UINT flags) {
    wchar_t *wt = u2w(text);
    wchar_t *wc = u2w(title);
    if (wt && wc) {
        MessageBoxW(hwnd, wt, wc, flags);
    }
    free(wt);
    free(wc);
}

static int msgbox_ret_u8(HWND hwnd, const char *text, const char *title, UINT flags) {
    wchar_t *wt = u2w(text);
    wchar_t *wc = u2w(title);
    int ret = IDNO;
    if (wt && wc) {
        ret = MessageBoxW(hwnd, wt, wc, flags);
    }
    free(wt);
    free(wc);
    return ret;
}

static void set_multiline_crlf(HWND h, const char *utf8) {
    if (!utf8) utf8 = "";
    StrBuf sb;
    sb_init(&sb);
    for (const char *p = utf8; *p; p++) {
        if (*p == '\n' && (p == utf8 || p[-1] != '\r')) {
            sb_append_char(&sb, '\r');
        }
        sb_append_char(&sb, *p);
    }
    set_text_u8(h, sb.data ? sb.data : "");
    sb_free(&sb);
}

static void lv_add_col_u8(HWND lv, int idx, const char *title, int width_96) {
    wchar_t *w = u2w(title);
    LVCOLUMNW col;
    memset(&col, 0, sizeof(col));
    col.mask = LVCF_TEXT | LVCF_WIDTH | LVCF_SUBITEM;
    col.cx = S(width_96);
    col.pszText = w;
    col.iSubItem = idx;
    SendMessageW(lv, LVM_INSERTCOLUMNW, (WPARAM)idx, (LPARAM)&col);
    free(w);
}

static void lv_set_col_title(HWND lv, int idx, const char *title) {
    wchar_t *w = u2w(title);
    LVCOLUMNW col;
    memset(&col, 0, sizeof(col));
    col.mask = LVCF_TEXT;
    col.pszText = w;
    SendMessageW(lv, LVM_SETCOLUMNW, (WPARAM)idx, (LPARAM)&col);
    free(w);
}

static void tab_set_title(int idx, const char *title) {
    wchar_t *w = u2w(title);
    TCITEMW ti;
    memset(&ti, 0, sizeof(ti));
    ti.mask = TCIF_TEXT;
    ti.pszText = w;
    SendMessageW(g_tab, TCM_SETITEMW, (WPARAM)idx, (LPARAM)&ti);
    free(w);
}

static void cmb_add_u8(HWND cmb, const char *text) {
    wchar_t *w = u2w(text);
    if (w) {
        SendMessageW(cmb, CB_ADDSTRING, 0, (LPARAM)w);
        free(w);
    }
}

static int lv_insert_row(HWND lv, int row, const char *col0, LPARAM lparam) {
    wchar_t *w = u2w(col0);
    LVITEMW it;
    memset(&it, 0, sizeof(it));
    it.mask = LVIF_TEXT | LVIF_PARAM;
    it.iItem = row;
    it.iSubItem = 0;
    it.lParam = lparam;
    it.pszText = w;
    int idx = (int)SendMessageW(lv, LVM_INSERTITEMW, 0, (LPARAM)&it);
    free(w);
    return idx;
}

static void lv_set_sub(HWND lv, int row, int col, const char *text) {
    wchar_t *w = u2w(text);
    LVITEMW it;
    memset(&it, 0, sizeof(it));
    it.iSubItem = col;
    it.pszText = w;
    SendMessageW(lv, LVM_SETITEMTEXTW, (WPARAM)row, (LPARAM)&it);
    free(w);
}

static int lv_get_selected(HWND lv) {
    return (int)SendMessageW(lv, LVM_GETNEXTITEM, (WPARAM)-1, MAKELPARAM(LVNI_SELECTED, 0));
}

static LPARAM lv_get_lparam(HWND lv, int row) {
    LVITEMW it;
    memset(&it, 0, sizeof(it));
    it.mask = LVIF_PARAM;
    it.iItem = row;
    SendMessageW(lv, LVM_GETITEMW, 0, (LPARAM)&it);
    return it.lParam;
}

static HWND mk_ctrl(const wchar_t *cls, const wchar_t *txt, DWORD style, DWORD exStyle,
                    int id, HFONT font) {
    HWND h = CreateWindowExW(exStyle, cls, txt, WS_CHILD | WS_VISIBLE | style,
                             0, 0, 10, 10, g_hMain, (HMENU)(UINT_PTR)id, g_hInst, NULL);
    if (h && font) {
        SendMessageW(h, WM_SETFONT, (WPARAM)font, TRUE);
    }
    return h;
}

static void recreate_fonts(void) {
    if (g_fontUI) DeleteObject(g_fontUI);
    if (g_fontMono) DeleteObject(g_fontMono);

    int hUI = -MulDiv(9, (int)g_dpi, 72);
    int hMono = -MulDiv(9, (int)g_dpi, 72);

    g_fontUI = CreateFontW(hUI, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                           DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
                           CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_SWISS, L"Microsoft YaHei UI");
    if (!g_fontUI) {
        g_fontUI = CreateFontW(hUI, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                               DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
                               CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_SWISS, L"Segoe UI");
    }
    g_fontMono = CreateFontW(hMono, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                             DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
                             CLEARTYPE_QUALITY, FIXED_PITCH | FF_MODERN, L"Consolas");
}

static void apply_fonts_recursive(void) {
    HWND child = GetWindow(g_hMain, GW_CHILD);
    while (child) {
        HFONT f = (child == g_edtPreview) ? g_fontMono : g_fontUI;
        SendMessageW(child, WM_SETFONT, (WPARAM)f, TRUE);
        child = GetWindow(child, GW_HWNDNEXT);
    }
}

/* ---- Data refresh functions ---- */

static void refresh_status_bar(void) {
    StrBuf sb;
    sb_init(&sb);
    sb_append(&sb, T("LabAPI 目录: ", "LabAPI Dir: "));
    if (g_ws.env.labapi_root[0]) {
        sb_append(&sb, g_ws.env.labapi_root);
    } else {
        sb_append(&sb, T("（未检测到本地目录 - 演示模式）", "(No local server detected - Demo Mode)"));
    }
    set_text_u8(g_lblRoot, sb.data);

    sb.len = 0;
    sb_append(&sb, g_ws.env.scope_label);
    sb_append(&sb, T("    |    游戏版本（只读）: ", "    |    Game Version (Read-Only): "));
    sb_append(&sb, g_ws.env.game_version);
    sb_append(&sb, T("    |    待保存修改: ", "    |    Pending Changes: "));
    sb_append_i64(&sb, core_modified_count(&g_ws));
    set_text_u8(g_lblScopeVer, sb.data);
    sb_free(&sb);
}

static void refresh_overview_tab(void) {
    int installed = 0;
    for (int i = 0; i < (int)g_ws.meta.module_count && i < SLDA_MAX_MODULES; i++) {
        if (g_ws.modules[i].installed) installed++;
    }
    StrBuf sb;
    sb_init(&sb);
    sb_append(&sb, T("环境状态: ", "Environment: "));
    sb_append(&sb, g_ws.env.detect_note);
    sb_append(&sb, T("\r\n主插件目录: ", "\r\nPlugins Dir: "));
    sb_append(&sb, g_ws.env.plugins_dir[0] ? g_ws.env.plugins_dir : T("（无）", "(none)"));
    if (g_ws.env.plugins_fallback_dir[0]) {
        sb_append(&sb, T("    回退: ", "    Fallback: "));
        sb_append(&sb, g_ws.env.plugins_fallback_dir);
    }
    sb_append(&sb, T("\r\n主配置目录: ", "\r\nConfigs Dir: "));
    sb_append(&sb, g_ws.env.configs_dir[0] ? g_ws.env.configs_dir : T("（无）", "(none)"));
    if (g_ws.env.configs_fallback_dir[0]) {
        sb_append(&sb, T("    回退: ", "    Fallback: "));
        sb_append(&sb, g_ws.env.configs_fallback_dir);
    }
    sb_append(&sb, T("\r\n已加载配置项: ", "\r\nLoaded Keys: "));
    sb_append_i64(&sb, g_ws.meta.field_count);
    sb_append(&sb, T("（SLDataAPI 74 / EchoExpress 18 / HitINF 14）    已安装模块: ",
                     " (SLDataAPI 74 / EchoExpress 18 / HitINF 14)    Modules: "));
    sb_append_i64(&sb, installed);
    sb_append(&sb, "/");
    sb_append_i64(&sb, g_ws.meta.module_count);
    sb_append(&sb, T("    ACL 项: ", "    ACL: "));
    sb_append_i64(&sb, g_ws.meta.acl_count);
    sb_append(&sb, T("    路由: ", "    Routes: "));
    sb_append_i64(&sb, g_ws.meta.route_count);
    set_text_u8(g_edtSummary, sb.data);

    int prev_sel = lv_get_selected(g_lvModules);
    SendMessageW(g_lvModules, LVM_DELETEALLITEMS, 0, 0);
    for (int i = 0; i < (int)g_ws.meta.module_count && i < SLDA_MAX_MODULES; i++) {
        const ModuleMeta *m = &g_ws.meta.modules[i];
        const ModuleState *st = &g_ws.modules[i];
        lv_insert_row(g_lvModules, i, m->name, (LPARAM)i);
        lv_set_sub(g_lvModules, i, 1,
                   st->status_msg[0] ? st->status_msg
                                     : (st->installed ? T("已安装", "Installed")
                                                      : T("未安装", "Not Installed")));
        sb.len = 0;
        if (st->detected_path[0]) {
            sb_append(&sb, st->detected_path);
        } else if (g_ws.env.demo_mode) {
            sb_append(&sb, T("演示模式（模拟）", "Demo Mode (Simulated)"));
        } else {
            sb_append(&sb, "-");
        }
        if (st->remote_tag[0]) {
            sb_append(&sb, T(" [最新: ", " [Latest: "));
            sb_append(&sb, st->remote_tag);
            sb_append(&sb, "]");
        }
        lv_set_sub(g_lvModules, i, 2, sb.data);
        lv_set_sub(g_lvModules, i, 3, core_module_desc(m, g_ws.lang));
    }
    sb_free(&sb);
    if (prev_sel >= 0 && prev_sel < (int)g_ws.meta.module_count) {
        ListView_SetItemState(g_lvModules, prev_sel, LVIS_SELECTED | LVIS_FOCUSED, LVIS_SELECTED | LVIS_FOCUSED);
    }
    if (!g_http_busy && !g_http_custom_msg) {
        set_text_u8(g_lblHttp, T("就绪（基于 Windows 原生 WinHTTP HTTPS）",
                                 "Ready (Windows native WinHTTP HTTPS)"));
    }
}

static bool contains_ci_u8(const char *hay, const char *kw_low) {
    if (!hay) return false;
    size_t lh = strlen(hay);
    size_t ln = strlen(kw_low);
    if (ln == 0) return true;
    if (ln > lh) return false;
    for (size_t p = 0; p + ln <= lh; p++) {
        bool eq = true;
        for (size_t k = 0; k < ln; k++) {
            unsigned char ch = (unsigned char)hay[p + k];
            char cl = (ch >= 'A' && ch <= 'Z') ? (char)(ch + 32) : (char)ch;
            if (cl != kw_low[k]) { eq = false; break; }
        }
        if (eq) return true;
    }
    return false;
}

static bool field_matches_filter(const FieldMeta *fm, const char *kw) {
    if (!kw || !*kw) return true;
    char kw_low[256];
    size_t i = 0;
    for (; kw[i] && i < 255; i++) {
        unsigned char c = (unsigned char)kw[i];
        kw_low[i] = (c >= 'A' && c <= 'Z') ? (char)(c + 32) : kw[i];
    }
    kw_low[i] = '\0';
    return contains_ci_u8(fm->key, kw_low) ||
           contains_ci_u8(fm->label, kw_low) ||
           contains_ci_u8(fm->desc, kw_low) ||
           contains_ci_u8(fm->label_en, kw_low) ||
           contains_ci_u8(fm->desc_en, kw_low);
}

static void show_field_editor(int field_idx) {
    g_sel_field = field_idx;
    g_updating_ui = true;

    ShowWindow(g_chkFldBool, SW_HIDE);
    ShowWindow(g_cmbFldEnum, SW_HIDE);
    ShowWindow(g_edtFldText, SW_HIDE);
    ShowWindow(g_edtFldList, SW_HIDE);

    if (field_idx < 0 || field_idx >= (int)g_ws.meta.field_count) {
        set_text_u8(g_lblFldMeta, T("未选择配置项", "No setting selected"));
        set_text_u8(g_lblFldDesc, T("请在上方列表中选择一项进行编辑。",
                                    "Select a setting from the list above to edit."));
        EnableWindow(g_btnFldDefault, FALSE);
        g_updating_ui = false;
        return;
    }

    const FieldMeta *fm = &g_ws.meta.fields[field_idx];
    const char *val = g_ws.current_vals[field_idx];
    EnableWindow(g_btnFldDefault, TRUE);

    StrBuf meta;
    sb_init(&meta);
    sb_append(&meta, core_field_label(fm, g_ws.lang));
    sb_append(&meta, "    (");
    sb_append(&meta, fm->key);
    sb_append(&meta, T(")    默认值: ", ")    Default: "));
    if (fm->field_type == FT_LIST) {
        sb_append(&meta, fm->default_val[0] ? fm->default_val : "[]");
    } else {
        sb_append(&meta, fm->default_val[0] ? fm->default_val : T("（空）", "(empty)"));
    }
    if (fm->flags & FLD_FLAG_HAS_MIN) {
        sb_append(&meta, T("    最小: ", "    Min: "));
        sb_append_i64(&meta, fm->min_val);
    }
    if (fm->flags & FLD_FLAG_HAS_MAX) {
        sb_append(&meta, T("    最大: ", "    Max: "));
        sb_append_i64(&meta, fm->max_val);
    }
    if (fm->flags & FLD_FLAG_RESTART) {
        sb_append(&meta, T("    [需重启]", "    [Restart]"));
    }
    if (fm->flags & FLD_FLAG_DANGER) {
        sb_append(&meta, T("    [高风险]", "    [Danger]"));
    }
    if (fm->flags & FLD_FLAG_DEPRECATED) {
        sb_append(&meta, T("    [已停用]", "    [Deprecated]"));
    }
    set_text_u8(g_lblFldMeta, meta.data);
    sb_free(&meta);
    set_text_u8(g_lblFldDesc, core_field_desc(fm, g_ws.lang));

    if (fm->field_type == FT_BOOL) {
        bool bv = (strcmp(val, "true") == 0 || strcmp(val, "1") == 0);
        SendMessageW(g_chkFldBool, BM_SETCHECK, bv ? BST_CHECKED : BST_UNCHECKED, 0);
        set_text_u8(g_chkFldBool, bv ? T("已开启 (true)", "Enabled (true)")
                                     : T("已关闭 (false)", "Disabled (false)"));
        ShowWindow(g_chkFldBool, SW_SHOW);
    } else if (fm->field_type == FT_ENUM) {
        SendMessageW(g_cmbFldEnum, CB_RESETCONTENT, 0, 0);
        int sel = 0;
        for (int o = 0; o < fm->opt_count; o++) {
            cmb_add_u8(g_cmbFldEnum, fm->options[o]);
            if (strcmp(fm->options[o], val) == 0) sel = o;
        }
        SendMessageW(g_cmbFldEnum, CB_SETCURSEL, (WPARAM)sel, 0);
        ShowWindow(g_cmbFldEnum, SW_SHOW);
    } else if (fm->field_type == FT_LIST) {
        set_multiline_crlf(g_edtFldList, val);
        ShowWindow(g_edtFldList, SW_SHOW);
    } else {
        set_text_u8(g_edtFldText, val);
        ShowWindow(g_edtFldText, SW_SHOW);
    }

    g_updating_ui = false;
}

static void format_field_val_preview(const FieldMeta *fm, const char *v, char *out, size_t cap) {
    if (fm->field_type == FT_LIST) {
        size_t n = 0;
        for (const char *p = v; *p && n + 1 < cap; p++) {
            if (*p == '\n') {
                if (n + 2 < cap) { out[n++] = ','; out[n++] = ' '; }
            } else {
                out[n++] = *p;
            }
        }
        out[n] = '\0';
        if (n == 0) {
            out[0] = '[';
            out[1] = ']';
            out[2] = '\0';
        }
    } else if (v[0]) {
        size_t n = strlen(v);
        if (n >= cap) n = cap - 1;
        memcpy(out, v, n);
        out[n] = '\0';
    } else {
        const char *em = T("（空）", "(empty)");
        size_t n = strlen(em);
        if (n >= cap) n = cap - 1;
        memcpy(out, em, n);
        out[n] = '\0';
    }
}

static void refresh_fields_list(void) {
    int fidx = (int)SendMessageW(g_cmbPlugin, CB_GETCURSEL, 0, 0);
    if (fidx < 0 || fidx > 2) fidx = 0;
    char *kw = get_text_u8(g_edtSearch);

    SendMessageW(g_lvFields, LVM_DELETEALLITEMS, 0, 0);
    int row = 0;
    int restore_row = -1;
    char preview[128];
    for (int i = 0; i < (int)g_ws.meta.field_count; i++) {
        const FieldMeta *fm = &g_ws.meta.fields[i];
        if (fm->file_idx != fidx) continue;
        if (!field_matches_filter(fm, kw)) continue;
        lv_insert_row(g_lvFields, row, core_field_label(fm, g_ws.lang), (LPARAM)i);
        lv_set_sub(g_lvFields, row, 1, fm->key);
        format_field_val_preview(fm, g_ws.current_vals[i], preview, sizeof(preview));
        lv_set_sub(g_lvFields, row, 2, preview);
        lv_set_sub(g_lvFields, row, 3,
                   core_is_field_modified(&g_ws, i) ? T("* 已修改", "* Mod") : "");
        if (i == g_sel_field) restore_row = row;
        row++;
    }
    free(kw);

    if (restore_row >= 0) {
        ListView_SetItemState(g_lvFields, restore_row, LVIS_SELECTED | LVIS_FOCUSED, LVIS_SELECTED | LVIS_FOCUSED);
        show_field_editor(g_sel_field);
    } else if (row > 0) {
        ListView_SetItemState(g_lvFields, 0, LVIS_SELECTED | LVIS_FOCUSED, LVIS_SELECTED | LVIS_FOCUSED);
        show_field_editor((int)lv_get_lparam(g_lvFields, 0));
    } else {
        show_field_editor(-1);
    }
}

static void update_selected_field_row(int field_idx) {
    int count = (int)SendMessageW(g_lvFields, LVM_GETITEMCOUNT, 0, 0);
    for (int r = 0; r < count; r++) {
        if ((int)lv_get_lparam(g_lvFields, r) == field_idx) {
            const FieldMeta *fm = &g_ws.meta.fields[field_idx];
            char preview[128];
            format_field_val_preview(fm, g_ws.current_vals[field_idx], preview, sizeof(preview));
            lv_set_sub(g_lvFields, r, 2, preview);
            lv_set_sub(g_lvFields, r, 3,
                       core_is_field_modified(&g_ws, field_idx) ? T("* 已修改", "* Mod") : "");
            break;
        }
    }
}

static void refresh_endpoint_quick_edits(void) {
    g_updating_ui = true;
    set_text_u8(g_edtEpPort, core_get_value(&g_ws, FILE_SLDATA, "http_port"));

    const char *tls = core_get_value(&g_ws, FILE_SLDATA, "tls_mode");
    int tsel = 1;
    if (strcmp(tls, "off") == 0) tsel = 0;
    else if (strcmp(tls, "required") == 0) tsel = 2;
    SendMessageW(g_cmbEpTls, CB_SETCURSEL, (WPARAM)tsel, 0);

    const char *tr = core_get_value(&g_ws, FILE_SLDATA, "control_transport");
    SendMessageW(g_cmbEpTrans, CB_SETCURSEL, (strcmp(tr, "ws") == 0) ? 1 : 0, 0);

    const char *ce = core_get_value(&g_ws, FILE_SLDATA, "control_enabled");
    SendMessageW(g_chkEpCtrl, BM_SETCHECK, (strcmp(ce, "true") == 0) ? BST_CHECKED : BST_UNCHECKED, 0);

    set_text_u8(g_edtEpEbind, core_get_value(&g_ws, FILE_ECHO, "bind_address"));
    set_text_u8(g_edtEpEport, core_get_value(&g_ws, FILE_ECHO, "voice_port"));
    g_updating_ui = false;
}

static void sync_acl_editor(void) {
    g_updating_ui = true;
    if (g_sel_acl >= 0 && g_sel_acl < (int)g_ws.meta.acl_count && g_sel_acl < SLDA_MAX_ACLS) {
        SendMessageW(g_chkAclOn, BM_SETCHECK, g_ws.acl_current[g_sel_acl] ? BST_CHECKED : BST_UNCHECKED, 0);
        SendMessageW(g_cmbAclDuty, CB_SETCURSEL, (WPARAM)g_ws.duty_current[g_sel_acl], 0);
        EnableWindow(g_chkAclOn, TRUE);
        EnableWindow(g_cmbAclDuty, TRUE);
    } else {
        EnableWindow(g_chkAclOn, FALSE);
        EnableWindow(g_cmbAclDuty, FALSE);
    }
    g_updating_ui = false;
}

static void refresh_routes_list(void) {
    SendMessageW(g_lvRoutes, LVM_DELETEALLITEMS, 0, 0);
    for (int i = 0; i < (int)g_ws.meta.route_count; i++) {
        const RouteMeta *r = &g_ws.meta.routes[i];
        RouteView rv;
        core_resolve_route(&g_ws, i, &rv);
        lv_insert_row(g_lvRoutes, i, r->method, (LPARAM)i);
        lv_set_sub(g_lvRoutes, i, 1, r->module_id);
        lv_set_sub(g_lvRoutes, i, 2, rv.status_label);
        lv_set_sub(g_lvRoutes, i, 3, rv.resolved_url);
        lv_set_sub(g_lvRoutes, i, 4, core_route_auth_note(r, g_ws.lang));
        lv_set_sub(g_lvRoutes, i, 5, core_route_label(r, g_ws.lang));
    }
}

static void refresh_acls_list(void) {
    SendMessageW(g_lvAcls, LVM_DELETEALLITEMS, 0, 0);
    for (int i = 0; i < (int)g_ws.meta.acl_count && i < SLDA_MAX_ACLS; i++) {
        const AclMeta *a = &g_ws.meta.acls[i];
        lv_insert_row(g_lvAcls, i, a->key, (LPARAM)i);
        lv_set_sub(g_lvAcls, i, 1, core_acl_label(a, g_ws.lang));
        lv_set_sub(g_lvAcls, i, 2, g_ws.acl_current[i] ? T("开启", "On") : T("禁用", "Off"));
        lv_set_sub(g_lvAcls, i, 3, core_duty_label_lang(g_ws.duty_current[i], g_ws.lang));
        lv_set_sub(g_lvAcls, i, 4, core_acl_desc(a, g_ws.lang));
    }
    if (g_sel_acl >= 0 && g_sel_acl < (int)g_ws.meta.acl_count) {
        ListView_SetItemState(g_lvAcls, g_sel_acl, LVIS_SELECTED | LVIS_FOCUSED, LVIS_SELECTED | LVIS_FOCUSED);
    }
    sync_acl_editor();
}

static void refresh_preview_tab(void) {
    int fidx = (int)SendMessageW(g_cmbPrevFile, CB_GETCURSEL, 0, 0);
    int mode = (int)SendMessageW(g_cmbPrevMode, CB_GETCURSEL, 0, 0);
    if (fidx < 0 || fidx >= FILE_COUNT) fidx = 0;
    FileId fid = (FileId)fidx;

    char *curr = core_render_file(&g_ws, fid, false);
    if (mode == 0) {
        char *base = core_render_file(&g_ws, fid, true);
        char *diff = core_unified_diff(core_file_rel_path(fid), base, curr);
        if (!diff || !diff[0]) {
            set_multiline_crlf(g_edtPreview,
                               T("（当前文件与磁盘/基准内容一致，无变更差异）\n",
                                 "(No differences between current edits and baseline file)\n"));
        } else {
            set_multiline_crlf(g_edtPreview, diff);
        }
        free(diff);
        free(base);
    } else {
        set_multiline_crlf(g_edtPreview, curr);
    }
    free(curr);
}

static void refresh_all(void) {
    refresh_status_bar();
    refresh_overview_tab();
    refresh_fields_list();
    refresh_endpoint_quick_edits();
    refresh_acls_list();
    refresh_routes_list();
    refresh_preview_tab();
}

static void apply_language_ui(void) {
    g_updating_ui = true;

    set_text_u8(g_hMain, "SLDataAPI Setting");
    set_text_u8(g_btnLang, g_ws.lang == LANG_EN ? "中 / EN" : "中 / EN");
    set_text_u8(g_btnDir, T("选择目录", "Select Dir"));
    set_text_u8(g_btnRescan, T("重新扫描", "Rescan"));
    set_text_u8(g_btnSave, T("保存修改", "Save All"));
    set_text_u8(g_btnRestore, T("恢复备份", "Restore"));

    tab_set_title(0, T("概览与模块", "Overview & Modules"));
    tab_set_title(1, T("配置编辑", "Config Editor"));
    tab_set_title(2, T("端点配置", "Endpoints & ACL"));
    tab_set_title(3, T("预览与差异", "Preview & Diff"));

    /* Tab 0 */
    lv_set_col_title(g_lvModules, 0, T("模块名称", "Module"));
    lv_set_col_title(g_lvModules, 1, T("状态", "Status"));
    lv_set_col_title(g_lvModules, 2, T("检测路径 / 最新版本", "Path / Latest"));
    lv_set_col_title(g_lvModules, 3, T("说明", "Description"));
    set_text_u8(g_btnCheckUpd, T("检查更新", "Check Updates"));
    set_text_u8(g_btnFetchMod, T("在线拉取", "Download"));

    /* Tab 1 */
    set_text_u8(g_lblPlugin, T("插件:", "Plugin:"));
    set_text_u8(g_lblSearch, T("搜索:", "Search:"));
    lv_set_col_title(g_lvFields, 0, T("配置名称", "Setting"));
    lv_set_col_title(g_lvFields, 1, T("YAML 键", "YAML Key"));
    lv_set_col_title(g_lvFields, 2, T("当前值", "Value"));
    lv_set_col_title(g_lvFields, 3, T("修改", "Mod"));
    set_text_u8(g_grpFld, T("当前项编辑", "Selected Setting"));
    set_text_u8(g_btnFldDefault, T("恢复默认", "Default"));

    /* Tab 2 */
    set_text_u8(g_lblEpPort, T("HTTP端口:", "HTTP Port:"));
    set_text_u8(g_lblEpTls, "TLS:");
    set_text_u8(g_lblEpTrans, T("控制传输:", "Transport:"));
    set_text_u8(g_chkEpCtrl, T("开启控制面", "Control On"));
    set_text_u8(g_lblEpEbind, T("Echo绑定:", "Echo Bind:"));
    set_text_u8(g_lblEpEport, T("语音端口:", "Voice Port:"));

    lv_set_col_title(g_lvAcls, 0, T("endpoint_catalog 键", "ACL Key"));
    lv_set_col_title(g_lvAcls, 1, T("名称", "Name"));
    lv_set_col_title(g_lvAcls, 2, T("目录开关", "ACL"));
    lv_set_col_title(g_lvAcls, 3, T("值班权限", "Duty Perm"));
    lv_set_col_title(g_lvAcls, 4, T("说明", "Description"));

    set_text_u8(g_chkAclOn, T("启用选中 ACL 端点", "Enable selected ACL"));
    set_text_u8(g_lblAclDuty, T("值班权限:", "Duty Perm:"));
    int duty_sel = (int)SendMessageW(g_cmbAclDuty, CB_GETCURSEL, 0, 0);
    SendMessageW(g_cmbAclDuty, CB_RESETCONTENT, 0, 0);
    cmb_add_u8(g_cmbAclDuty, core_duty_label_lang(DUTY_DISABLED, g_ws.lang));
    cmb_add_u8(g_cmbAclDuty, core_duty_label_lang(DUTY_READ, g_ws.lang));
    cmb_add_u8(g_cmbAclDuty, core_duty_label_lang(DUTY_READ_WRITE, g_ws.lang));
    if (duty_sel < 0 || duty_sel > 2) duty_sel = 0;
    SendMessageW(g_cmbAclDuty, CB_SETCURSEL, (WPARAM)duty_sel, 0);
    set_text_u8(g_btnAclReset, T("恢复 ACL 默认", "Reset ACLs"));

    set_text_u8(g_lblRoutes, T("核心与模块完整路由列表（实时根据上方端口、TLS、传输模式生成）:",
                               "Live routes (resolved dynamically from port, TLS, and transport above):"));
    lv_set_col_title(g_lvRoutes, 0, T("方法", "Method"));
    lv_set_col_title(g_lvRoutes, 1, T("模块", "Module"));
    lv_set_col_title(g_lvRoutes, 2, T("状态", "Status"));
    lv_set_col_title(g_lvRoutes, 3, T("完整访问地址", "Resolved URL"));
    lv_set_col_title(g_lvRoutes, 4, T("认证", "Auth"));
    lv_set_col_title(g_lvRoutes, 5, T("说明", "Label"));

    /* Tab 3 */
    set_text_u8(g_lblPrevFile, T("文件:", "File:"));
    set_text_u8(g_lblPrevMode, T("模式:", "Mode:"));
    int mode_sel = (int)SendMessageW(g_cmbPrevMode, CB_GETCURSEL, 0, 0);
    SendMessageW(g_cmbPrevMode, CB_RESETCONTENT, 0, 0);
    cmb_add_u8(g_cmbPrevMode, T("变更差异 Diff", "Unified Diff"));
    cmb_add_u8(g_cmbPrevMode, T("完整待写入内容", "Full Rendered File"));
    if (mode_sel < 0 || mode_sel > 1) mode_sel = 0;
    SendMessageW(g_cmbPrevMode, CB_SETCURSEL, (WPARAM)mode_sel, 0);

    g_updating_ui = false;
    refresh_all();
    InvalidateRect(g_hMain, NULL, TRUE);
}

/* ---- Tab visibility & responsive WM_SIZE layout ---- */

static void show_tab_page(int tab) {
    int s0 = (tab == 0) ? SW_SHOW : SW_HIDE;
    int s1 = (tab == 1) ? SW_SHOW : SW_HIDE;
    int s2 = (tab == 2) ? SW_SHOW : SW_HIDE;
    int s3 = (tab == 3) ? SW_SHOW : SW_HIDE;

    ShowWindow(g_edtSummary, s0);
    ShowWindow(g_lvModules, s0);
    ShowWindow(g_btnCheckUpd, s0);
    ShowWindow(g_btnFetchMod, s0);
    ShowWindow(g_lblHttp, s0);

    ShowWindow(g_lblPlugin, s1);
    ShowWindow(g_cmbPlugin, s1);
    ShowWindow(g_lblSearch, s1);
    ShowWindow(g_edtSearch, s1);
    ShowWindow(g_lvFields, s1);
    ShowWindow(g_grpFld, s1);
    ShowWindow(g_lblFldMeta, s1);
    ShowWindow(g_lblFldDesc, s1);
    ShowWindow(g_btnFldDefault, s1);
    if (tab == 1) {
        show_field_editor(g_sel_field);
    } else {
        ShowWindow(g_chkFldBool, SW_HIDE);
        ShowWindow(g_cmbFldEnum, SW_HIDE);
        ShowWindow(g_edtFldText, SW_HIDE);
        ShowWindow(g_edtFldList, SW_HIDE);
    }

    ShowWindow(g_lblEpPort, s2);
    ShowWindow(g_edtEpPort, s2);
    ShowWindow(g_lblEpTls, s2);
    ShowWindow(g_cmbEpTls, s2);
    ShowWindow(g_lblEpTrans, s2);
    ShowWindow(g_cmbEpTrans, s2);
    ShowWindow(g_chkEpCtrl, s2);
    ShowWindow(g_lblEpEbind, s2);
    ShowWindow(g_edtEpEbind, s2);
    ShowWindow(g_lblEpEport, s2);
    ShowWindow(g_edtEpEport, s2);
    ShowWindow(g_lvAcls, s2);
    ShowWindow(g_chkAclOn, s2);
    ShowWindow(g_lblAclDuty, s2);
    ShowWindow(g_cmbAclDuty, s2);
    ShowWindow(g_btnAclReset, s2);
    ShowWindow(g_lblRoutes, s2);
    ShowWindow(g_lvRoutes, s2);

    ShowWindow(g_lblPrevFile, s3);
    ShowWindow(g_cmbPrevFile, s3);
    ShowWindow(g_lblPrevMode, s3);
    ShowWindow(g_cmbPrevMode, s3);
    ShowWindow(g_edtPreview, s3);
}

static void layout_controls(int cw, int ch) {
    int pad = S(10);
    int gap = S(6);
    int btnW = S(84);
    int langW = S(68);
    int btnH = S(28);
    int topH = S(58);

    /* Top bar buttons aligned right */
    int bx = cw - pad - btnW;
    MoveWindow(g_btnRestore, bx, pad + S(8), btnW, btnH, TRUE); bx -= (btnW + gap);
    MoveWindow(g_btnSave, bx, pad + S(8), btnW, btnH, TRUE); bx -= (btnW + gap);
    MoveWindow(g_btnRescan, bx, pad + S(8), btnW, btnH, TRUE); bx -= (btnW + gap);
    MoveWindow(g_btnDir, bx, pad + S(8), btnW, btnH, TRUE); bx -= (langW + gap);
    MoveWindow(g_btnLang, bx, pad + S(8), langW, btnH, TRUE);

    int lblW = bx - pad - S(10);
    if (lblW < S(120)) lblW = S(120);
    MoveWindow(g_lblRoot, pad, pad, lblW, S(20), TRUE);
    MoveWindow(g_lblScopeVer, pad, pad + S(23), lblW, S(20), TRUE);

    /* Tab control */
    int tabY = topH;
    int tabH = ch - tabY - pad;
    if (tabH < S(100)) tabH = S(100);
    MoveWindow(g_tab, pad, tabY, cw - pad * 2, tabH, TRUE);

    RECT rc = { pad, tabY, cw - pad, tabY + tabH };
    SendMessageW(g_tab, TCM_ADJUSTRECT, FALSE, (LPARAM)&rc);
    int px = rc.left + S(6);
    int py = rc.top + S(6);
    int pw = rc.right - rc.left - S(12);
    int ph = rc.bottom - rc.top - S(12);
    if (pw < S(100)) pw = S(100);
    if (ph < S(100)) ph = S(100);

    /* Tab 0 */
    int sumH = S(82);
    int footH = S(34);
    MoveWindow(g_edtSummary, px, py, pw, sumH, TRUE);
    MoveWindow(g_lvModules, px, py + sumH + gap, pw, ph - sumH - footH - gap * 2, TRUE);
    int b0y = py + ph - S(28);
    MoveWindow(g_btnCheckUpd, px, b0y, S(108), S(28), TRUE);
    MoveWindow(g_btnFetchMod, px + S(116), b0y, S(100), S(28), TRUE);
    MoveWindow(g_lblHttp, px + S(226), b0y + S(5), pw - S(226), S(20), TRUE);

    /* Tab 1 */
    int fltH = S(26);
    MoveWindow(g_lblPlugin, px, py + S(4), S(48), S(20), TRUE);
    MoveWindow(g_cmbPlugin, px + S(50), py, S(130), S(200), TRUE);
    MoveWindow(g_lblSearch, px + S(194), py + S(4), S(52), S(20), TRUE);
    MoveWindow(g_edtSearch, px + S(248), py, pw - S(248), fltH, TRUE);

    int edH = S(138);
    int lv1H = ph - fltH - edH - gap * 2;
    if (lv1H < S(80)) lv1H = S(80);
    MoveWindow(g_lvFields, px, py + fltH + gap, pw, lv1H, TRUE);

    int gy = py + fltH + gap + lv1H + gap;
    MoveWindow(g_grpFld, px, gy, pw, edH, TRUE);
    MoveWindow(g_lblFldMeta, px + S(10), gy + S(18), pw - S(120), S(20), TRUE);
    MoveWindow(g_btnFldDefault, px + pw - S(98), gy + S(14), S(88), S(26), TRUE);
    MoveWindow(g_lblFldDesc, px + S(10), gy + S(42), pw - S(20), S(38), TRUE);
    MoveWindow(g_chkFldBool, px + S(10), gy + S(86), S(240), S(26), TRUE);
    MoveWindow(g_cmbFldEnum, px + S(10), gy + S(86), S(240), S(160), TRUE);
    MoveWindow(g_edtFldText, px + S(10), gy + S(86), pw - S(20), S(26), TRUE);
    MoveWindow(g_edtFldList, px + S(10), gy + S(82), pw - S(20), S(48), TRUE);

    /* Tab 2 */
    int qx = px;
    MoveWindow(g_lblEpPort, qx, py + S(4), S(68), S(20), TRUE); qx += S(70);
    MoveWindow(g_edtEpPort, qx, py, S(60), S(24), TRUE); qx += S(68);
    MoveWindow(g_lblEpTls, qx, py + S(4), S(32), S(20), TRUE); qx += S(34);
    MoveWindow(g_cmbEpTls, qx, py, S(84), S(160), TRUE); qx += S(92);
    MoveWindow(g_lblEpTrans, qx, py + S(4), S(66), S(20), TRUE); qx += S(68);
    MoveWindow(g_cmbEpTrans, qx, py, S(62), S(160), TRUE); qx += S(70);
    MoveWindow(g_chkEpCtrl, qx, py + S(2), S(96), S(22), TRUE); qx += S(102);
    MoveWindow(g_lblEpEbind, qx, py + S(4), S(68), S(20), TRUE); qx += S(70);
    MoveWindow(g_edtEpEbind, qx, py, S(94), S(24), TRUE); qx += S(102);
    MoveWindow(g_lblEpEport, qx, py + S(4), S(68), S(20), TRUE); qx += S(70);
    MoveWindow(g_edtEpEport, qx, py, S(58), S(24), TRUE);

    int aclCtrlH = S(28);
    int routeHdrH = S(20);
    int remain = ph - S(30) - aclCtrlH - routeHdrH - gap * 3;
    int aclH = (remain * 48) / 100;
    int rtH = remain - aclH;
    if (aclH < S(80)) aclH = S(80);
    if (rtH < S(80)) rtH = S(80);

    int yAcl = py + S(30) + gap;
    MoveWindow(g_lvAcls, px, yAcl, pw, aclH, TRUE);
    int yAclBar = yAcl + aclH + gap;
    MoveWindow(g_chkAclOn, px, yAclBar + S(2), S(166), S(24), TRUE);
    MoveWindow(g_lblAclDuty, px + S(178), yAclBar + S(5), S(72), S(20), TRUE);
    MoveWindow(g_cmbAclDuty, px + S(252), yAclBar, S(102), S(160), TRUE);
    MoveWindow(g_btnAclReset, px + S(368), yAclBar, S(116), S(26), TRUE);
    int yRtLbl = yAclBar + aclCtrlH + gap;
    MoveWindow(g_lblRoutes, px, yRtLbl, pw, routeHdrH, TRUE);
    MoveWindow(g_lvRoutes, px, yRtLbl + routeHdrH, pw, rtH, TRUE);

    /* Tab 3 */
    MoveWindow(g_lblPrevFile, px, py + S(4), S(38), S(20), TRUE);
    MoveWindow(g_cmbPrevFile, px + S(40), py, S(220), S(180), TRUE);
    MoveWindow(g_lblPrevMode, px + S(276), py + S(4), S(42), S(20), TRUE);
    MoveWindow(g_cmbPrevMode, px + S(320), py, S(170), S(140), TRUE);
    MoveWindow(g_edtPreview, px, py + S(30) + gap, pw, ph - S(30) - gap, TRUE);
}

/* ---- Background WinHTTP thread ---- */

typedef struct {
    bool is_fetch;
    int module_idx;
    UiLang lang;
    DetectedEnv env;
    MetadataStore *meta;
} HttpJob;

static DWORD WINAPI http_thread_proc(LPVOID param) {
    HttpJob *job = (HttpJob *)param;
    HttpResult *res = (HttpResult *)calloc(1, sizeof(HttpResult));
    if (res) {
        if (job->is_fetch) {
            winhttp_fetch_module(&job->env, job->meta, job->module_idx, job->lang, res);
        } else {
            winhttp_check_updates(job->meta, job->lang, res);
        }
        PostMessageW(g_hMain, WM_APP_HTTP_DONE, (WPARAM)(job->is_fetch ? 1 : 0), (LPARAM)res);
    }
    free(job);
    return 0;
}

static void start_http_job(bool is_fetch, int module_idx) {
    if (g_http_busy) return;
    HttpJob *job = (HttpJob *)calloc(1, sizeof(HttpJob));
    if (!job) return;
    job->is_fetch = is_fetch;
    job->module_idx = module_idx;
    job->lang = g_ws.lang;
    job->env = g_ws.env;
    job->meta = &g_ws.meta;

    g_http_busy = true;
    g_http_custom_msg = true;
    EnableWindow(g_btnCheckUpd, FALSE);
    EnableWindow(g_btnFetchMod, FALSE);
    set_text_u8(g_lblHttp,
                is_fetch ? T("正在通过 WinHTTP 下载模块…", "Downloading module via WinHTTP...")
                         : T("正在检查 GitHub 最新版本…", "Checking latest GitHub releases..."));

    HANDLE th = CreateThread(NULL, 0, http_thread_proc, job, 0, NULL);
    if (th) {
        CloseHandle(th);
    } else {
        free(job);
        g_http_busy = false;
        EnableWindow(g_btnCheckUpd, TRUE);
        EnableWindow(g_btnFetchMod, TRUE);
        set_text_u8(g_lblHttp, T("创建后台网络线程失败。", "Failed to create background network thread."));
    }
}

/* ---- Actions ---- */

static void on_select_dir(void) {
    BROWSEINFOW bi;
    memset(&bi, 0, sizeof(bi));
    bi.hwndOwner = g_hMain;
    wchar_t *wt = u2w(T("请选择 LabAPI 目录（或其上级/子目录）",
                        "Select LabAPI directory (or its parent/subfolder)"));
    bi.lpszTitle = wt;
    bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE;
    PIDLIST_ABSOLUTE pidl = SHBrowseForFolderW(&bi);
    free(wt);
    if (!pidl) return;
    wchar_t wpath[SLDA_MAX_PATH];
    if (SHGetPathFromIDListW(pidl, wpath)) {
        char *u = w2u(wpath);
        if (u) {
            size_t n = strlen(u);
            if (n >= sizeof(g_custom_dir)) n = sizeof(g_custom_dir) - 1;
            memcpy(g_custom_dir, u, n);
            g_custom_dir[n] = '\0';
            free(u);
            core_workspace_reload(&g_ws, g_custom_dir, false);
            apply_language_ui();
        }
    }
    CoTaskMemFree(pidl);
}

static void on_save_all(void) {
    char report[512] = { 0 };
    bool ok = core_save_all(&g_ws, report, sizeof(report));
    refresh_all();
    msgbox_u8(g_hMain, report,
              ok ? T("保存完成", "Saved") : T("保存存在错误", "Save Warning"),
              MB_OK | (ok ? MB_ICONINFORMATION : MB_ICONWARNING));
}

static void on_restore_backup(void) {
    if (msgbox_ret_u8(g_hMain,
                      T("确定从最新的 .bak 备份恢复配置文件吗？未保存修改将被覆盖。",
                        "Restore configuration files from the latest .bak backups? Unsaved edits will be discarded."),
                      T("恢复备份", "Restore Backup"),
                      MB_YESNO | MB_ICONQUESTION) != IDYES) {
        return;
    }
    char report[512] = { 0 };
    bool ok = core_restore_all_latest_backups(&g_ws, report, sizeof(report));
    refresh_all();
    msgbox_u8(g_hMain, report,
              ok ? T("恢复完成", "Restored") : T("提示", "Notice"),
              MB_OK | (ok ? MB_ICONINFORMATION : MB_ICONWARNING));
}

static void apply_editor_value_to_ws(const char *new_val) {
    if (g_sel_field < 0 || g_sel_field >= (int)g_ws.meta.field_count) return;
    const FieldMeta *fm = &g_ws.meta.fields[g_sel_field];
    core_set_value(&g_ws, fm->file_idx, fm->key, new_val);
    update_selected_field_row(g_sel_field);
    refresh_status_bar();
    refresh_endpoint_quick_edits();
    refresh_routes_list();
}

/* ---- Control Creation ---- */

static void create_all_controls(void) {
    g_lblRoot = mk_ctrl(L"STATIC", L"", SS_PATHELLIPSIS | SS_NOPREFIX, 0, 0, g_fontUI);
    g_lblScopeVer = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);

    g_btnLang = mk_ctrl(L"BUTTON", L"中 / EN", BS_PUSHBUTTON, 0, IDC_BTN_LANG, g_fontUI);
    g_btnDir = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_SELECT_DIR, g_fontUI);
    g_btnRescan = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_RESCAN, g_fontUI);
    g_btnSave = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_SAVE, g_fontUI);
    g_btnRestore = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_RESTORE, g_fontUI);

    g_tab = mk_ctrl(WC_TABCONTROLW, L"", TCS_TABS, 0, IDC_TAB_MAIN, g_fontUI);
    for (int i = 0; i < 4; i++) {
        TCITEMW ti;
        memset(&ti, 0, sizeof(ti));
        ti.mask = TCIF_TEXT;
        ti.pszText = (LPWSTR)L"";
        SendMessageW(g_tab, TCM_INSERTITEMW, (WPARAM)i, (LPARAM)&ti);
    }

    /* Tab 0 */
    g_edtSummary = mk_ctrl(L"EDIT", L"", ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL | WS_VSCROLL,
                           WS_EX_CLIENTEDGE, IDC_EDT_SUMMARY, g_fontUI);
    g_lvModules = mk_ctrl(WC_LISTVIEWW, L"", LVS_REPORT | LVS_SINGLESEL | LVS_SHOWSELALWAYS,
                          WS_EX_CLIENTEDGE, IDC_LV_MODULES, g_fontUI);
    SendMessageW(g_lvModules, LVM_SETEXTENDEDLISTVIEWSTYLE, 0,
                 LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES | LVS_EX_DOUBLEBUFFER);
    lv_add_col_u8(g_lvModules, 0, "Module", 190);
    lv_add_col_u8(g_lvModules, 1, "Status", 95);
    lv_add_col_u8(g_lvModules, 2, "Path / Latest", 270);
    lv_add_col_u8(g_lvModules, 3, "Description", 340);
    g_btnCheckUpd = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_CHECK_UPDATE, g_fontUI);
    g_btnFetchMod = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_FETCH_MOD, g_fontUI);
    g_lblHttp = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, IDC_LBL_HTTP_STATUS, g_fontUI);

    /* Tab 1 */
    g_lblPlugin = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_cmbPlugin = mk_ctrl(L"COMBOBOX", L"", CBS_DROPDOWNLIST | WS_VSCROLL, 0, IDC_CMB_PLUGIN, g_fontUI);
    cmb_add_u8(g_cmbPlugin, "SLDataAPI (74)");
    cmb_add_u8(g_cmbPlugin, "EchoExpress (18)");
    cmb_add_u8(g_cmbPlugin, "HitINF (14)");
    SendMessageW(g_cmbPlugin, CB_SETCURSEL, 0, 0);

    g_lblSearch = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_edtSearch = mk_ctrl(L"EDIT", L"", ES_AUTOHSCROLL, WS_EX_CLIENTEDGE, IDC_EDT_SEARCH, g_fontUI);

    g_lvFields = mk_ctrl(WC_LISTVIEWW, L"", LVS_REPORT | LVS_SINGLESEL | LVS_SHOWSELALWAYS,
                         WS_EX_CLIENTEDGE, IDC_LV_FIELDS, g_fontUI);
    SendMessageW(g_lvFields, LVM_SETEXTENDEDLISTVIEWSTYLE, 0,
                 LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES | LVS_EX_DOUBLEBUFFER);
    lv_add_col_u8(g_lvFields, 0, "Setting", 260);
    lv_add_col_u8(g_lvFields, 1, "YAML Key", 210);
    lv_add_col_u8(g_lvFields, 2, "Value", 290);
    lv_add_col_u8(g_lvFields, 3, "Mod", 80);

    g_grpFld = mk_ctrl(L"BUTTON", L"", BS_GROUPBOX, 0, 0, g_fontUI);
    g_lblFldMeta = mk_ctrl(L"STATIC", L"", SS_NOPREFIX | SS_ENDELLIPSIS, 0, IDC_LBL_FLD_META, g_fontUI);
    g_lblFldDesc = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, IDC_LBL_FLD_DESC, g_fontUI);
    g_chkFldBool = mk_ctrl(L"BUTTON", L"", BS_AUTOCHECKBOX, 0, IDC_CHK_FLD_BOOL, g_fontUI);
    g_cmbFldEnum = mk_ctrl(L"COMBOBOX", L"", CBS_DROPDOWNLIST | WS_VSCROLL, 0, IDC_CMB_FLD_ENUM, g_fontUI);
    g_edtFldText = mk_ctrl(L"EDIT", L"", ES_AUTOHSCROLL, WS_EX_CLIENTEDGE, IDC_EDT_FLD_TEXT, g_fontUI);
    g_edtFldList = mk_ctrl(L"EDIT", L"", ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN | WS_VSCROLL,
                           WS_EX_CLIENTEDGE, IDC_EDT_FLD_LIST, g_fontUI);
    g_btnFldDefault = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_FLD_DEFAULT, g_fontUI);

    /* Tab 2 */
    g_lblEpPort = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_edtEpPort = mk_ctrl(L"EDIT", L"", ES_AUTOHSCROLL | ES_NUMBER, WS_EX_CLIENTEDGE, IDC_EDT_EP_PORT, g_fontUI);
    g_lblEpTls = mk_ctrl(L"STATIC", L"TLS:", SS_NOPREFIX, 0, 0, g_fontUI);
    g_cmbEpTls = mk_ctrl(L"COMBOBOX", L"", CBS_DROPDOWNLIST, 0, IDC_CMB_EP_TLS, g_fontUI);
    cmb_add_u8(g_cmbEpTls, "off");
    cmb_add_u8(g_cmbEpTls, "optional");
    cmb_add_u8(g_cmbEpTls, "required");
    g_lblEpTrans = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_cmbEpTrans = mk_ctrl(L"COMBOBOX", L"", CBS_DROPDOWNLIST, 0, IDC_CMB_EP_TRANS, g_fontUI);
    cmb_add_u8(g_cmbEpTrans, "http");
    cmb_add_u8(g_cmbEpTrans, "ws");
    g_chkEpCtrl = mk_ctrl(L"BUTTON", L"", BS_AUTOCHECKBOX, 0, IDC_CHK_EP_CTRL, g_fontUI);
    g_lblEpEbind = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_edtEpEbind = mk_ctrl(L"EDIT", L"", ES_AUTOHSCROLL, WS_EX_CLIENTEDGE, IDC_EDT_EP_EBIND, g_fontUI);
    g_lblEpEport = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_edtEpEport = mk_ctrl(L"EDIT", L"", ES_AUTOHSCROLL | ES_NUMBER, WS_EX_CLIENTEDGE, IDC_EDT_EP_EPORT, g_fontUI);

    g_lvAcls = mk_ctrl(WC_LISTVIEWW, L"", LVS_REPORT | LVS_SINGLESEL | LVS_SHOWSELALWAYS,
                       WS_EX_CLIENTEDGE, IDC_LV_ACLS, g_fontUI);
    SendMessageW(g_lvAcls, LVM_SETEXTENDEDLISTVIEWSTYLE, 0,
                 LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES | LVS_EX_DOUBLEBUFFER);
    lv_add_col_u8(g_lvAcls, 0, "ACL Key", 210);
    lv_add_col_u8(g_lvAcls, 1, "Name", 160);
    lv_add_col_u8(g_lvAcls, 2, "ACL", 68);
    lv_add_col_u8(g_lvAcls, 3, "Duty Perm", 86);
    lv_add_col_u8(g_lvAcls, 4, "Description", 330);

    g_chkAclOn = mk_ctrl(L"BUTTON", L"", BS_AUTOCHECKBOX, 0, IDC_CHK_ACL_ON, g_fontUI);
    g_lblAclDuty = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_cmbAclDuty = mk_ctrl(L"COMBOBOX", L"", CBS_DROPDOWNLIST, 0, IDC_CMB_ACL_DUTY, g_fontUI);
    g_btnAclReset = mk_ctrl(L"BUTTON", L"", BS_PUSHBUTTON, 0, IDC_BTN_ACL_RESET, g_fontUI);

    g_lblRoutes = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_lvRoutes = mk_ctrl(WC_LISTVIEWW, L"", LVS_REPORT | LVS_SINGLESEL | LVS_SHOWSELALWAYS,
                         WS_EX_CLIENTEDGE, IDC_LV_ROUTES, g_fontUI);
    SendMessageW(g_lvRoutes, LVM_SETEXTENDEDLISTVIEWSTYLE, 0,
                 LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES | LVS_EX_DOUBLEBUFFER);
    lv_add_col_u8(g_lvRoutes, 0, "Method", 78);
    lv_add_col_u8(g_lvRoutes, 1, "Module", 78);
    lv_add_col_u8(g_lvRoutes, 2, "Status", 82);
    lv_add_col_u8(g_lvRoutes, 3, "Resolved URL", 320);
    lv_add_col_u8(g_lvRoutes, 4, "Auth", 140);
    lv_add_col_u8(g_lvRoutes, 5, "Label", 180);

    /* Tab 3 */
    g_lblPrevFile = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_cmbPrevFile = mk_ctrl(L"COMBOBOX", L"", CBS_DROPDOWNLIST, 0, IDC_CMB_PREV_FILE, g_fontUI);
    for (int f = 0; f < FILE_COUNT; f++) {
        cmb_add_u8(g_cmbPrevFile, core_file_rel_path((FileId)f));
    }
    SendMessageW(g_cmbPrevFile, CB_SETCURSEL, 0, 0);

    g_lblPrevMode = mk_ctrl(L"STATIC", L"", SS_NOPREFIX, 0, 0, g_fontUI);
    g_cmbPrevMode = mk_ctrl(L"COMBOBOX", L"", CBS_DROPDOWNLIST, 0, IDC_CMB_PREV_MODE, g_fontUI);

    g_edtPreview = mk_ctrl(L"EDIT", L"",
                           ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL | ES_AUTOHSCROLL |
                           WS_VSCROLL | WS_HSCROLL,
                           WS_EX_CLIENTEDGE, IDC_EDT_PREVIEW, g_fontMono);
    SendMessageW(g_edtPreview, EM_SETLIMITTEXT, (WPARAM)0x7FFFFFFE, 0);
}

/* ---- Window Procedure ---- */

static LRESULT CALLBACK MainWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {
    case WM_CREATE: {
        g_hMain = hwnd;
        recreate_fonts();
        create_all_controls();
        apply_language_ui();
        show_tab_page(0);
        return 0;
    }
    case WM_GETMINMAXINFO: {
        MINMAXINFO *mmi = (MINMAXINFO *)lParam;
        mmi->ptMinTrackSize.x = S(860);
        mmi->ptMinTrackSize.y = S(560);
        return 0;
    }
    case WM_DPICHANGED: {
        g_dpi = HIWORD(wParam);
        recreate_fonts();
        apply_fonts_recursive();
        RECT *prc = (RECT *)lParam;
        SetWindowPos(hwnd, NULL, prc->left, prc->top,
                     prc->right - prc->left, prc->bottom - prc->top,
                     SWP_NOZORDER | SWP_NOACTIVATE);
        return 0;
    }
    case WM_SIZE: {
        layout_controls(LOWORD(lParam), HIWORD(lParam));
        return 0;
    }
    case WM_NOTIFY: {
        NMHDR *nm = (NMHDR *)lParam;
        if (nm->idFrom == IDC_TAB_MAIN && nm->code == TCN_SELCHANGE) {
            int sel = (int)SendMessageW(g_tab, TCM_GETCURSEL, 0, 0);
            show_tab_page(sel);
            if (sel == 3) {
                refresh_preview_tab();
            }
            return 0;
        }
        if (nm->idFrom == IDC_LV_FIELDS && nm->code == LVN_ITEMCHANGED) {
            NMLISTVIEW *lv = (NMLISTVIEW *)lParam;
            if ((lv->uNewState & LVIS_SELECTED) && !(lv->uOldState & LVIS_SELECTED)) {
                show_field_editor((int)lv->lParam);
            }
            return 0;
        }
        if (nm->idFrom == IDC_LV_ACLS && nm->code == LVN_ITEMCHANGED) {
            NMLISTVIEW *lv = (NMLISTVIEW *)lParam;
            if ((lv->uNewState & LVIS_SELECTED) && !(lv->uOldState & LVIS_SELECTED)) {
                g_sel_acl = (int)lv->lParam;
                sync_acl_editor();
            }
            return 0;
        }
        if (nm->idFrom == IDC_LV_ACLS && nm->code == NM_DBLCLK) {
            int row = lv_get_selected(g_lvAcls);
            if (row >= 0 && row < (int)g_ws.meta.acl_count && row < SLDA_MAX_ACLS) {
                g_sel_acl = row;
                g_ws.acl_current[row] = !g_ws.acl_current[row];
                lv_set_sub(g_lvAcls, row, 2,
                           g_ws.acl_current[row] ? T("开启", "On") : T("禁用", "Off"));
                sync_acl_editor();
                refresh_status_bar();
                refresh_routes_list();
            }
            return 0;
        }
        break;
    }
    case WM_COMMAND: {
        if (g_updating_ui) return 0;
        int id = LOWORD(wParam);
        int code = HIWORD(wParam);

        switch (id) {
        case IDC_BTN_LANG:
            core_workspace_set_lang(&g_ws, g_ws.lang == LANG_ZH ? LANG_EN : LANG_ZH);
            g_http_custom_msg = false;
            apply_language_ui();
            return 0;
        case IDC_BTN_SELECT_DIR:
            on_select_dir();
            return 0;
        case IDC_BTN_RESCAN:
            core_workspace_reload(&g_ws, g_custom_dir[0] ? g_custom_dir : NULL, false);
            g_http_custom_msg = false;
            apply_language_ui();
            return 0;
        case IDC_BTN_SAVE:
            on_save_all();
            return 0;
        case IDC_BTN_RESTORE:
            on_restore_backup();
            return 0;
        case IDC_BTN_CHECK_UPDATE:
            start_http_job(false, -1);
            return 0;
        case IDC_BTN_FETCH_MOD: {
            int sel = lv_get_selected(g_lvModules);
            if (sel < 0) {
                msgbox_u8(hwnd,
                          T("请先在模块列表中选中一个模块。", "Please select a module from the list first."),
                          T("提示", "Notice"), MB_OK | MB_ICONINFORMATION);
            } else {
                start_http_job(true, sel);
            }
            return 0;
        }
        case IDC_CMB_PLUGIN:
            if (code == CBN_SELCHANGE) {
                g_sel_field = -1;
                refresh_fields_list();
            }
            return 0;
        case IDC_EDT_SEARCH:
            if (code == EN_CHANGE) {
                refresh_fields_list();
            }
            return 0;
        case IDC_CHK_FLD_BOOL: {
            bool bv = (SendMessageW(g_chkFldBool, BM_GETCHECK, 0, 0) == BST_CHECKED);
            set_text_u8(g_chkFldBool, bv ? T("已开启 (true)", "Enabled (true)")
                                         : T("已关闭 (false)", "Disabled (false)"));
            apply_editor_value_to_ws(bv ? "true" : "false");
            return 0;
        }
        case IDC_CMB_FLD_ENUM:
            if (code == CBN_SELCHANGE && g_sel_field >= 0) {
                int osel = (int)SendMessageW(g_cmbFldEnum, CB_GETCURSEL, 0, 0);
                const FieldMeta *fm = &g_ws.meta.fields[g_sel_field];
                if (osel >= 0 && osel < fm->opt_count) {
                    apply_editor_value_to_ws(fm->options[osel]);
                }
            }
            return 0;
        case IDC_EDT_FLD_TEXT:
            if (code == EN_CHANGE) {
                char *u = get_text_u8(g_edtFldText);
                apply_editor_value_to_ws(u);
                free(u);
            }
            return 0;
        case IDC_EDT_FLD_LIST:
            if (code == EN_CHANGE) {
                char *u = get_text_u8(g_edtFldList);
                StrBuf norm;
                sb_init(&norm);
                for (const char *p = u; *p; p++) {
                    if (*p != '\r') sb_append_char(&norm, *p);
                }
                apply_editor_value_to_ws(norm.data ? norm.data : "");
                sb_free(&norm);
                free(u);
            }
            return 0;
        case IDC_BTN_FLD_DEFAULT:
            if (g_sel_field >= 0) {
                core_reset_field_default(&g_ws, g_sel_field);
                show_field_editor(g_sel_field);
                update_selected_field_row(g_sel_field);
                refresh_status_bar();
                refresh_endpoint_quick_edits();
                refresh_routes_list();
            }
            return 0;
        case IDC_EDT_EP_PORT:
            if (code == EN_CHANGE) {
                char *u = get_text_u8(g_edtEpPort);
                core_set_value(&g_ws, FILE_SLDATA, "http_port", u[0] ? u : "8081");
                free(u);
                refresh_status_bar();
                refresh_routes_list();
                refresh_fields_list();
            }
            return 0;
        case IDC_CMB_EP_TLS:
            if (code == CBN_SELCHANGE) {
                static const char *const vals[3] = { "off", "optional", "required" };
                int s = (int)SendMessageW(g_cmbEpTls, CB_GETCURSEL, 0, 0);
                if (s >= 0 && s < 3) {
                    core_set_value(&g_ws, FILE_SLDATA, "tls_mode", vals[s]);
                    refresh_status_bar();
                    refresh_routes_list();
                    refresh_fields_list();
                }
            }
            return 0;
        case IDC_CMB_EP_TRANS:
            if (code == CBN_SELCHANGE) {
                int s = (int)SendMessageW(g_cmbEpTrans, CB_GETCURSEL, 0, 0);
                core_set_value(&g_ws, FILE_SLDATA, "control_transport", s == 1 ? "ws" : "http");
                refresh_status_bar();
                refresh_routes_list();
                refresh_fields_list();
            }
            return 0;
        case IDC_CHK_EP_CTRL: {
            bool on = (SendMessageW(g_chkEpCtrl, BM_GETCHECK, 0, 0) == BST_CHECKED);
            core_set_value(&g_ws, FILE_SLDATA, "control_enabled", on ? "true" : "false");
            refresh_status_bar();
            refresh_routes_list();
            refresh_fields_list();
            return 0;
        }
        case IDC_EDT_EP_EBIND:
            if (code == EN_CHANGE) {
                char *u = get_text_u8(g_edtEpEbind);
                core_set_value(&g_ws, FILE_ECHO, "bind_address", u);
                free(u);
                refresh_status_bar();
                refresh_routes_list();
                refresh_fields_list();
            }
            return 0;
        case IDC_EDT_EP_EPORT:
            if (code == EN_CHANGE) {
                char *u = get_text_u8(g_edtEpEport);
                core_set_value(&g_ws, FILE_ECHO, "voice_port", u[0] ? u : "8082");
                free(u);
                refresh_status_bar();
                refresh_routes_list();
                refresh_fields_list();
            }
            return 0;
        case IDC_CHK_ACL_ON:
            if (g_sel_acl >= 0 && g_sel_acl < (int)g_ws.meta.acl_count && g_sel_acl < SLDA_MAX_ACLS) {
                g_ws.acl_current[g_sel_acl] = (SendMessageW(g_chkAclOn, BM_GETCHECK, 0, 0) == BST_CHECKED);
                lv_set_sub(g_lvAcls, g_sel_acl, 2,
                           g_ws.acl_current[g_sel_acl] ? T("开启", "On") : T("禁用", "Off"));
                refresh_status_bar();
                refresh_routes_list();
            }
            return 0;
        case IDC_CMB_ACL_DUTY:
            if (code == CBN_SELCHANGE && g_sel_acl >= 0 && g_sel_acl < (int)g_ws.meta.acl_count &&
                g_sel_acl < SLDA_MAX_ACLS) {
                int s = (int)SendMessageW(g_cmbAclDuty, CB_GETCURSEL, 0, 0);
                if (s >= 0 && s <= 2) {
                    g_ws.duty_current[g_sel_acl] = (uint8_t)s;
                    lv_set_sub(g_lvAcls, g_sel_acl, 3, core_duty_label_lang((uint8_t)s, g_ws.lang));
                    refresh_status_bar();
                }
            }
            return 0;
        case IDC_BTN_ACL_RESET:
            core_reset_acls_default(&g_ws);
            refresh_acls_list();
            refresh_status_bar();
            refresh_routes_list();
            return 0;
        case IDC_CMB_PREV_FILE:
        case IDC_CMB_PREV_MODE:
            if (code == CBN_SELCHANGE) {
                refresh_preview_tab();
            }
            return 0;
        }
        break;
    }
    case WM_APP_HTTP_DONE: {
        HttpResult *res = (HttpResult *)lParam;
        bool is_fetch = (wParam != 0);
        g_http_busy = false;
        EnableWindow(g_btnCheckUpd, TRUE);
        EnableWindow(g_btnFetchMod, TRUE);
        if (res) {
            size_t ml = strlen(res->message);
            if (ml >= sizeof(g_http_msg)) ml = sizeof(g_http_msg) - 1;
            memcpy(g_http_msg, res->message, ml);
            g_http_msg[ml] = '\0';
            g_http_custom_msg = true;
            set_text_u8(g_lblHttp, g_http_msg);
            if (!is_fetch) {
                for (int i = 0; i < (int)g_ws.meta.module_count && i < SLDA_MAX_MODULES; i++) {
                    if (res->remote_tags[i][0]) {
                        size_t tl = strlen(res->remote_tags[i]);
                        if (tl >= sizeof(g_ws.modules[i].remote_tag)) tl = sizeof(g_ws.modules[i].remote_tag) - 1;
                        memcpy(g_ws.modules[i].remote_tag, res->remote_tags[i], tl);
                        g_ws.modules[i].remote_tag[tl] = '\0';
                    }
                }
            } else if (res->ok && res->module_idx >= 0 && res->module_idx < SLDA_MAX_MODULES) {
                ModuleState *st = &g_ws.modules[res->module_idx];
                st->installed = true;
                size_t pl = strlen(res->target_path);
                if (pl >= sizeof(st->detected_path)) pl = sizeof(st->detected_path) - 1;
                memcpy(st->detected_path, res->target_path, pl);
                st->detected_path[pl] = '\0';
                const char *inst = T("已安装", "Installed");
                size_t il = strlen(inst);
                memcpy(st->status_msg, inst, il + 1);
                if (res->remote_tags[res->module_idx][0]) {
                    size_t tl = strlen(res->remote_tags[res->module_idx]);
                    if (tl >= sizeof(st->remote_tag)) tl = sizeof(st->remote_tag) - 1;
                    memcpy(st->remote_tag, res->remote_tags[res->module_idx], tl);
                    st->remote_tag[tl] = '\0';
                }
                refresh_routes_list();
            }
            refresh_overview_tab();
            free(res);
        }
        return 0;
    }
    case WM_DESTROY:
        if (g_fontUI) { DeleteObject(g_fontUI); g_fontUI = NULL; }
        if (g_fontMono) { DeleteObject(g_fontMono); g_fontMono = NULL; }
        if (g_ws_ptr) { core_workspace_free(g_ws_ptr); free(g_ws_ptr); g_ws_ptr = NULL; }
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

int WINAPI wWinMain(HINSTANCE hInst, HINSTANCE hPrev, LPWSTR lpCmdLine, int nCmdShow) {
    (void)hPrev;
    (void)lpCmdLine;
    g_hInst = hInst;

    /* PerMonitorV2 DPI awareness (best effort on older Windows) */
    HMODULE hUser = GetModuleHandleW(L"user32.dll");
    if (hUser) {
        typedef BOOL (WINAPI *SetCtxFn)(HANDLE);
        SetCtxFn fn = (SetCtxFn)(void *)GetProcAddress(hUser, "SetProcessDpiAwarenessContext");
        if (fn) {
            fn((HANDLE)(INT_PTR)-4);
        }
        typedef UINT (WINAPI *GetSysDpiFn)(void);
        GetSysDpiFn gfn = (GetSysDpiFn)(void *)GetProcAddress(hUser, "GetDpiForSystem");
        if (gfn) {
            UINT d = gfn();
            if (d >= 72 && d <= 480) g_dpi = d;
        }
    }

    CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    INITCOMMONCONTROLSEX icc;
    icc.dwSize = sizeof(icc);
    icc.dwICC = ICC_TAB_CLASSES | ICC_LISTVIEW_CLASSES | ICC_STANDARD_CLASSES;
    InitCommonControlsEx(&icc);

    g_ws_ptr = (Workspace *)calloc(1, sizeof(Workspace));
    if (!g_ws_ptr || !core_workspace_init(g_ws_ptr, NULL, false)) {
        UiLang fb = core_detect_system_lang();
        free(g_ws_ptr);
        g_ws_ptr = NULL;
        MessageBoxW(NULL,
                    fb == LANG_EN ? L"Failed to initialize metadata." : L"初始化元数据失败。",
                    fb == LANG_EN ? L"Error" : L"错误",
                    MB_OK | MB_ICONERROR);
        CoUninitialize();
        return 1;
    }

    WNDCLASSEXW wc;
    memset(&wc, 0, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = MainWndProc;
    wc.hInstance = hInst;
    wc.hIcon = LoadIconW(NULL, IDI_APPLICATION);
    wc.hCursor = LoadCursorW(NULL, IDC_ARROW);
    wc.hbrBackground = (HBRUSH)(COLOR_BTNFACE + 1);
    wc.lpszClassName = L"SLDataAPISettingWnd";
    RegisterClassExW(&wc);

    int w = S(1060);
    int h = S(700);
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, L"SLDataAPI Setting",
                                WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT,
                                w, h, NULL, NULL, hInst, NULL);
    if (!hwnd) {
        core_workspace_free(g_ws_ptr);
        free(g_ws_ptr);
        g_ws_ptr = NULL;
        CoUninitialize();
        return 1;
    }

    ShowWindow(hwnd, nCmdShow);
    UpdateWindow(hwnd);

    MSG msg;
    while (GetMessageW(&msg, NULL, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    CoUninitialize();
    return (int)msg.wParam;
}

#endif /* _WIN32 */
