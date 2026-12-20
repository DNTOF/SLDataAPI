#ifndef _WIN32

#ifndef _POSIX_C_SOURCE
#define _POSIX_C_SOURCE 200809L
#endif

#include "core.h"

#include <ctype.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/wait.h>
#include <termios.h>
#include <unistd.h>

#define MAX_CMD_BYTES (32u * 1024u * 1024u)
#define MAX_ASSETS 64

/* ---- ANSI color codes ---- */
#define C_RESET    "\x1b[0m"
#define C_BOLD     "\x1b[1m"
#define C_DIM      "\x1b[2m"
#define C_HEADER   "\x1b[48;5;236;38;5;255m"
#define C_TAB_ACT  "\x1b[48;5;33;38;5;255;1m"
#define C_TAB_OFF  "\x1b[48;5;238;38;5;250m"
#define C_SEL      "\x1b[48;5;24;38;5;255;1m"
#define C_FOOTER   "\x1b[48;5;235;38;5;252m"
#define C_INPUT    "\x1b[48;5;238;38;5;231m"
#define C_GREEN    "\x1b[38;5;78m"
#define C_RED      "\x1b[38;5;203m"
#define C_YELLOW   "\x1b[38;5;221m"
#define C_CYAN     "\x1b[38;5;117m"
#define C_GRAY     "\x1b[38;5;244m"
#define C_MOD      "\x1b[38;5;214;1m"

/* ---- Terminal global state (async-signal-safe cleanup) ---- */
static struct termios g_orig_termios;
static volatile sig_atomic_t g_tui_active = 0;
static volatile sig_atomic_t g_resized = 0;

static void write_all_fd(int fd, const char *buf, size_t len) {
    size_t off = 0;
    while (off < len) {
        ssize_t w = write(fd, buf + off, len - off);
        if (w < 0) {
            if (errno == EINTR) continue;
            break;
        }
        off += (size_t)w;
    }
}

static void tui_leave_raw(void) {
    if (!g_tui_active) return;
    g_tui_active = 0;
    tcsetattr(STDIN_FILENO, TCSANOW, &g_orig_termios);
    static const char seq[] = "\x1b[0m\x1b[?25h\x1b[?1049l";
    write_all_fd(STDOUT_FILENO, seq, sizeof(seq) - 1u);
}

static void on_fatal_signal(int sig) {
    if (g_tui_active) {
        g_tui_active = 0;
        tcsetattr(STDIN_FILENO, TCSANOW, &g_orig_termios);
        static const char seq[] = "\x1b[0m\x1b[?25h\x1b[?1049l";
        ssize_t r = write(STDOUT_FILENO, seq, sizeof(seq) - 1u);
        (void)r;
    }
    _exit(128 + sig);
}

static void on_winch(int sig) {
    (void)sig;
    g_resized = 1;
}

static bool tui_enter(void) {
    if (!isatty(STDIN_FILENO) || !isatty(STDOUT_FILENO)) {
        return false;
    }
    if (tcgetattr(STDIN_FILENO, &g_orig_termios) != 0) {
        return false;
    }
    struct termios raw = g_orig_termios;
    raw.c_iflag &= (tcflag_t)~(BRKINT | ICRNL | INPCK | ISTRIP | IXON);
    raw.c_oflag &= (tcflag_t)~(OPOST);
    raw.c_cflag |= (tcflag_t)(CS8);
    raw.c_lflag &= (tcflag_t)~(ECHO | ICANON | IEXTEN | ISIG);
    raw.c_cc[VMIN] = 0;
    raw.c_cc[VTIME] = 1;
    if (tcsetattr(STDIN_FILENO, TCSANOW, &raw) != 0) {
        return false;
    }
    g_tui_active = 1;
    atexit(tui_leave_raw);

    struct sigaction sa;
    memset(&sa, 0, sizeof(sa));
    sa.sa_handler = on_fatal_signal;
    sigemptyset(&sa.sa_mask);
    sigaction(SIGINT, &sa, NULL);
    sigaction(SIGTERM, &sa, NULL);
    sigaction(SIGHUP, &sa, NULL);

    struct sigaction saw;
    memset(&saw, 0, sizeof(saw));
    saw.sa_handler = on_winch;
    sigemptyset(&saw.sa_mask);
    sigaction(SIGWINCH, &saw, NULL);

    static const char enter_seq[] = "\x1b[?1049h\x1b[?25l\x1b[2J\x1b[H";
    write_all_fd(STDOUT_FILENO, enter_seq, sizeof(enter_seq) - 1u);
    return true;
}

static void get_term_size(int *rows, int *cols) {
    struct winsize wsz;
    if (ioctl(STDOUT_FILENO, TIOCGWINSZ, &wsz) == 0 && wsz.ws_row > 0 && wsz.ws_col > 0) {
        *rows = (int)wsz.ws_row;
        *cols = (int)wsz.ws_col;
    } else {
        *rows = 24;
        *cols = 80;
    }
    if (*rows < 12) *rows = 12;
    if (*cols < 40) *cols = 40;
}

/* ---- UTF-8 display-width helpers ---- */

static uint32_t utf8_decode(const char *s, size_t *step) {
    unsigned char b0 = (unsigned char)s[0];
    if (b0 < 0x80u) {
        *step = 1u;
        return b0;
    }
    if ((b0 & 0xE0u) == 0xC0u && (s[1] & 0xC0) == 0x80) {
        *step = 2u;
        return ((uint32_t)(b0 & 0x1Fu) << 6) | (uint32_t)(s[1] & 0x3F);
    }
    if ((b0 & 0xF0u) == 0xE0u && (s[1] & 0xC0) == 0x80 && (s[2] & 0xC0) == 0x80) {
        *step = 3u;
        return ((uint32_t)(b0 & 0x0Fu) << 12) | ((uint32_t)(s[1] & 0x3F) << 6) |
               (uint32_t)(s[2] & 0x3F);
    }
    if ((b0 & 0xF8u) == 0xF0u && (s[1] & 0xC0) == 0x80 && (s[2] & 0xC0) == 0x80 &&
        (s[3] & 0xC0) == 0x80) {
        *step = 4u;
        return ((uint32_t)(b0 & 0x07u) << 18) | ((uint32_t)(s[1] & 0x3F) << 12) |
               ((uint32_t)(s[2] & 0x3F) << 6) | (uint32_t)(s[3] & 0x3F);
    }
    *step = 1u;
    return '?';
}

static int cp_width(uint32_t cp) {
    if (cp == 0 || cp < 0x20u || (cp >= 0x7Fu && cp < 0xA0u)) {
        return 0;
    }
    if ((cp >= 0x1100u && cp <= 0x115Fu) ||
        (cp >= 0x2E80u && cp <= 0xA4CFu && cp != 0x303Fu) ||
        (cp >= 0xAC00u && cp <= 0xD7A3u) ||
        (cp >= 0xF900u && cp <= 0xFAFFu) ||
        (cp >= 0xFE10u && cp <= 0xFE19u) ||
        (cp >= 0xFE30u && cp <= 0xFE6Fu) ||
        (cp >= 0xFF00u && cp <= 0xFF60u) ||
        (cp >= 0xFFE0u && cp <= 0xFFE6u) ||
        (cp >= 0x20000u && cp <= 0x3FFFDu)) {
        return 2;
    }
    return 1;
}

static void sb_append_spaces(StrBuf *sb, int count) {
    for (int i = 0; i < count; i++) {
        sb_append_char(sb, ' ');
    }
}

/* Append UTF-8 string clipped to max_cols (replacing newlines/tabs with space).
 * If pad is true, right-pad with spaces to exactly max_cols. */
static int sb_append_cols(StrBuf *sb, const char *s, int max_cols, bool pad) {
    if (!s) s = "";
    int used = 0;
    const char *p = s;
    while (*p && used < max_cols) {
        if (*p == '\n' || *p == '\r' || *p == '\t') {
            sb_append_char(sb, ' ');
            used++;
            p++;
            continue;
        }
        size_t step = 1u;
        uint32_t cp = utf8_decode(p, &step);
        int w = cp_width(cp);
        if (w == 0) {
            p += step;
            continue;
        }
        if (used + w > max_cols) {
            break;
        }
        sb_append_mem(sb, p, step);
        used += w;
        p += step;
    }
    if (pad && used < max_cols) {
        sb_append_spaces(sb, max_cols - used);
        used = max_cols;
    }
    return used;
}

/* ---- Keyboard decoding ---- */
enum {
    KEY_NONE = 0,
    KEY_UP = 1001,
    KEY_DOWN,
    KEY_LEFT,
    KEY_RIGHT,
    KEY_PGUP,
    KEY_PGDN,
    KEY_HOME,
    KEY_END,
    KEY_BACKSPACE,
    KEY_DELETE,
    KEY_ENTER,
    KEY_TAB,
    KEY_ESC,
    KEY_CTRL_C
};

typedef struct {
    int code;       /* KEY_* or 0 when utf8 has text */
    char utf8[8];
    size_t utf8_len;
} KeyEvent;

static bool read_byte_timeout(unsigned char *out, int wait_ms) {
    struct termios cur;
    if (wait_ms >= 0 && tcgetattr(STDIN_FILENO, &cur) == 0) {
        struct termios tmp = cur;
        tmp.c_cc[VMIN] = 0;
        tmp.c_cc[VTIME] = (cc_t)(wait_ms / 100);
        if (wait_ms > 0 && tmp.c_cc[VTIME] == 0) tmp.c_cc[VTIME] = 1;
        tcsetattr(STDIN_FILENO, TCSANOW, &tmp);
        ssize_t n = read(STDIN_FILENO, out, 1u);
        tcsetattr(STDIN_FILENO, TCSANOW, &cur);
        return n == 1;
    }
    ssize_t n = read(STDIN_FILENO, out, 1u);
    return n == 1;
}

static KeyEvent read_key(void) {
    KeyEvent ev;
    memset(&ev, 0, sizeof(ev));
    unsigned char b = 0;
    ssize_t n = read(STDIN_FILENO, &b, 1u);
    if (n <= 0) {
        return ev;
    }
    if (b == 3) {
        ev.code = KEY_CTRL_C;
        return ev;
    }
    if (b == '\r' || b == '\n') {
        ev.code = KEY_ENTER;
        return ev;
    }
    if (b == '\t') {
        ev.code = KEY_TAB;
        return ev;
    }
    if (b == 127 || b == 8) {
        ev.code = KEY_BACKSPACE;
        return ev;
    }
    if (b == 27) {
        unsigned char s1 = 0, s2 = 0;
        if (!read_byte_timeout(&s1, 30)) {
            ev.code = KEY_ESC;
            return ev;
        }
        if (s1 == '[') {
            if (!read_byte_timeout(&s2, 30)) {
                ev.code = KEY_ESC;
                return ev;
            }
            if (s2 == 'A') { ev.code = KEY_UP; return ev; }
            if (s2 == 'B') { ev.code = KEY_DOWN; return ev; }
            if (s2 == 'C') { ev.code = KEY_RIGHT; return ev; }
            if (s2 == 'D') { ev.code = KEY_LEFT; return ev; }
            if (s2 == 'H') { ev.code = KEY_HOME; return ev; }
            if (s2 == 'F') { ev.code = KEY_END; return ev; }
            if (s2 >= '0' && s2 <= '9') {
                unsigned char s3 = 0;
                read_byte_timeout(&s3, 30);
                if (s2 == '5' && s3 == '~') { ev.code = KEY_PGUP; return ev; }
                if (s2 == '6' && s3 == '~') { ev.code = KEY_PGDN; return ev; }
                if (s2 == '3' && s3 == '~') { ev.code = KEY_DELETE; return ev; }
                if ((s2 == '1' || s2 == '7') && s3 == '~') { ev.code = KEY_HOME; return ev; }
                if ((s2 == '4' || s2 == '8') && s3 == '~') { ev.code = KEY_END; return ev; }
            }
        } else if (s1 == 'O') {
            if (read_byte_timeout(&s2, 30)) {
                if (s2 == 'A') { ev.code = KEY_UP; return ev; }
                if (s2 == 'B') { ev.code = KEY_DOWN; return ev; }
                if (s2 == 'C') { ev.code = KEY_RIGHT; return ev; }
                if (s2 == 'D') { ev.code = KEY_LEFT; return ev; }
                if (s2 == 'H') { ev.code = KEY_HOME; return ev; }
                if (s2 == 'F') { ev.code = KEY_END; return ev; }
            }
        }
        ev.code = KEY_ESC;
        return ev;
    }

    /* UTF-8 character */
    ev.utf8[0] = (char)b;
    size_t need = 1u;
    if ((b & 0xE0u) == 0xC0u) need = 2u;
    else if ((b & 0xF0u) == 0xE0u) need = 3u;
    else if ((b & 0xF8u) == 0xF0u) need = 4u;
    for (size_t i = 1u; i < need; i++) {
        unsigned char cont = 0;
        if (read_byte_timeout(&cont, 20)) {
            ev.utf8[i] = (char)cont;
        } else {
            need = i;
            break;
        }
    }
    ev.utf8_len = need;
    ev.utf8[need] = '\0';
    return ev;
}

/* ---- Safe subprocess runner (fork/execvp, zero external libraries) ---- */

static bool run_cmd_capture(const char *const argv[], uint8_t **out_buf,
                            size_t *out_len, int *out_rc) {
    *out_buf = NULL;
    *out_len = 0;
    *out_rc = -1;

    int fds[2];
    if (pipe(fds) != 0) {
        return false;
    }
    pid_t pid = fork();
    if (pid < 0) {
        close(fds[0]);
        close(fds[1]);
        return false;
    }
    if (pid == 0) {
        close(fds[0]);
        if (dup2(fds[1], STDOUT_FILENO) < 0) _exit(127);
        int devnull = open("/dev/null", O_WRONLY);
        if (devnull >= 0) {
            dup2(devnull, STDERR_FILENO);
            close(devnull);
        }
        close(fds[1]);
        execvp(argv[0], (char *const *)argv);
        _exit(127);
    }
    close(fds[1]);

    size_t cap = 16384u, len = 0;
    uint8_t *buf = (uint8_t *)malloc(cap);
    if (!buf) {
        close(fds[0]);
        waitpid(pid, NULL, 0);
        return false;
    }
    bool ok = true;
    for (;;) {
        if (len + 4096u + 1u > cap) {
            if (cap >= MAX_CMD_BYTES) {
                ok = false;
                break;
            }
            size_t ncap = cap * 2u;
            if (ncap > MAX_CMD_BYTES + 1u) ncap = MAX_CMD_BYTES + 1u;
            uint8_t *nb = (uint8_t *)realloc(buf, ncap);
            if (!nb) {
                ok = false;
                break;
            }
            buf = nb;
            cap = ncap;
        }
        size_t avail = cap - len - 1u;
        if (avail > 8192u) avail = 8192u;
        ssize_t r = read(fds[0], buf + len, avail);
        if (r > 0) {
            len += (size_t)r;
        } else if (r == 0) {
            break;
        } else if (errno != EINTR) {
            ok = false;
            break;
        }
    }
    close(fds[0]);

    int status = 0;
    while (waitpid(pid, &status, 0) < 0 && errno == EINTR) {}
    if (WIFEXITED(status)) {
        *out_rc = WEXITSTATUS(status);
    } else {
        ok = false;
    }
    if (!ok) {
        free(buf);
        return false;
    }
    buf[len] = '\0';
    *out_buf = buf;
    *out_len = len;
    return (*out_rc == 0);
}

static uint8_t *curl_get(const char *url, size_t *out_len) {
    const char *const argv[] = {
        "curl", "-fsSL", "--max-time", "25",
        "-H", "Accept: application/vnd.github+json",
        "-A", "SLDataAPI-Setting/1.0",
        url, NULL
    };
    uint8_t *buf = NULL;
    size_t len = 0;
    int rc = -1;
    if (!run_cmd_capture(argv, &buf, &len, &rc) || !buf) {
        free(buf);
        *out_len = 0;
        return NULL;
    }
    *out_len = len;
    return buf;
}

static bool sha256sum_bytes(const uint8_t *data, size_t len, char out_hex[65]) {
    char tmpl[] = "/tmp/slda_sha_XXXXXX";
    int fd = mkstemp(tmpl);
    if (fd < 0) {
        return false;
    }
    size_t off = 0;
    bool wrote = true;
    while (off < len) {
        ssize_t w = write(fd, data + off, len - off);
        if (w < 0) {
            if (errno == EINTR) continue;
            wrote = false;
            break;
        }
        off += (size_t)w;
    }
    close(fd);
    if (!wrote) {
        unlink(tmpl);
        return false;
    }
    const char *const argv[] = { "sha256sum", tmpl, NULL };
    uint8_t *buf = NULL;
    size_t blen = 0;
    int rc = -1;
    bool ok = run_cmd_capture(argv, &buf, &blen, &rc) && buf && blen >= 64u;
    unlink(tmpl);
    if (ok) {
        memcpy(out_hex, buf, 64u);
        out_hex[64] = '\0';
        for (int i = 0; i < 64; i++) {
            if (out_hex[i] >= 'A' && out_hex[i] <= 'F') out_hex[i] += ('a' - 'A');
        }
    }
    free(buf);
    return ok;
}

/* ---- Application state ---- */
typedef enum {
    MODE_NORMAL = 0,
    MODE_SEARCH,
    MODE_EDIT_FIELD,
    MODE_EDIT_QUICK,
    MODE_CONFIRM_RESTORE,
    MODE_CONFIRM_QUIT
} InputMode;

typedef struct {
    Workspace ws;
    char custom_dir[SLDA_MAX_PATH];
    bool force_demo;
    int tab;            /* 0..3 */
    InputMode mode;
    int rows;
    int cols;
    char status_msg[512];

    /* View 0: Overview & Modules */
    int mod_sel;

    /* View 1: Config Editor */
    int plugin_filter;  /* 0=sldata, 1=echo, 2=hitinf, 3=all */
    int cfg_sel;
    int cfg_scroll;
    char search_buf[128];

    /* View 2: Endpoints & ACL */
    int ep_pane;        /* 0=quick, 1=acl, 2=routes */
    int quick_sel;      /* 0..5 */
    int acl_sel;
    int acl_scroll;
    int route_sel;
    int route_scroll;

    /* View 3: Preview & Diff */
    int prev_file;      /* 0..3 */
    int prev_mode;      /* 0=diff, 1=full */
    int prev_scroll;

    /* Inline editor buffer */
    char edit_buf[512];
    int edit_field_idx;
    int edit_quick_idx;
} AppState;

static const char *AT(const AppState *app, const char *zh, const char *en) {
    return (app->ws.lang == LANG_EN) ? en : zh;
}

static void set_status(AppState *app, const char *msg) {
    if (!msg) msg = "";
    size_t n = strlen(msg);
    if (n >= sizeof(app->status_msg)) n = sizeof(app->status_msg) - 1u;
    memcpy(app->status_msg, msg, n);
    app->status_msg[n] = '\0';
}

static bool str_contains_ci(const char *hay, const char *needle) {
    if (!needle || !*needle) return true;
    if (!hay) return false;
    size_t lh = strlen(hay);
    size_t ln = strlen(needle);
    if (ln > lh) return false;
    for (size_t i = 0; i + ln <= lh; i++) {
        bool eq = true;
        for (size_t k = 0; k < ln; k++) {
            int a = (unsigned char)hay[i + k];
            int b = (unsigned char)needle[k];
            if (a >= 'A' && a <= 'Z') a += 32;
            if (b >= 'A' && b <= 'Z') b += 32;
            if (a != b) { eq = false; break; }
        }
        if (eq) return true;
    }
    return false;
}

static void clamp_scroll(int sel, int count, int visible, int *scroll) {
    if (count <= 0 || visible <= 0) {
        *scroll = 0;
        return;
    }
    if (sel < *scroll) *scroll = sel;
    if (sel >= *scroll + visible) *scroll = sel - visible + 1;
    if (*scroll > count - visible) *scroll = count - visible;
    if (*scroll < 0) *scroll = 0;
}

/* ---- Filtered item builders ---- */
typedef struct {
    bool is_header;
    int idx; /* section_idx if header, field_idx otherwise */
} CfgRow;

static int build_cfg_rows(const AppState *app, CfgRow *out, int max_out) {
    int n = 0;
    int last_sec = -1;
    for (int i = 0; i < (int)app->ws.meta.field_count && n < max_out; i++) {
        const FieldMeta *fm = &app->ws.meta.fields[i];
        if (app->plugin_filter < 3 && fm->file_idx != app->plugin_filter) {
            continue;
        }
        if (app->search_buf[0]) {
            bool hit = str_contains_ci(fm->key, app->search_buf) ||
                       str_contains_ci(fm->label, app->search_buf) ||
                       str_contains_ci(fm->desc, app->search_buf) ||
                       str_contains_ci(fm->label_en, app->search_buf) ||
                       str_contains_ci(fm->desc_en, app->search_buf);
            if (!hit) continue;
        }
        if (fm->section_idx != last_sec) {
            out[n++] = (CfgRow){ true, fm->section_idx };
            last_sec = fm->section_idx;
            if (n >= max_out) break;
        }
        out[n++] = (CfgRow){ false, i };
    }
    return n;
}

static int find_next_cfg_field(const CfgRow *rows, int n, int cur, int dir) {
    int p = cur + dir;
    while (p >= 0 && p < n) {
        if (!rows[p].is_header) return p;
        p += dir;
    }
    return cur;
}

static int build_acl_indices(const AppState *app, int *out, int max_out) {
    int n = 0;
    for (int i = 0; i < (int)app->ws.meta.acl_count && i < SLDA_MAX_ACLS && n < max_out; i++) {
        const AclMeta *a = &app->ws.meta.acls[i];
        if (app->search_buf[0]) {
            bool hit = str_contains_ci(a->key, app->search_buf) ||
                       str_contains_ci(a->label, app->search_buf) ||
                       str_contains_ci(a->desc, app->search_buf) ||
                       str_contains_ci(a->label_en, app->search_buf) ||
                       str_contains_ci(a->desc_en, app->search_buf);
            if (!hit) continue;
        }
        out[n++] = i;
    }
    return n;
}

static int build_route_indices(const AppState *app, int *out, int max_out) {
    int n = 0;
    for (int i = 0; i < (int)app->ws.meta.route_count && n < max_out; i++) {
        const RouteMeta *r = &app->ws.meta.routes[i];
        if (app->search_buf[0]) {
            bool hit = str_contains_ci(r->path, app->search_buf) ||
                       str_contains_ci(r->module_id, app->search_buf) ||
                       str_contains_ci(r->label, app->search_buf) ||
                       str_contains_ci(r->desc, app->search_buf) ||
                       str_contains_ci(r->label_en, app->search_buf) ||
                       str_contains_ci(r->desc_en, app->search_buf);
            if (!hit) continue;
        }
        out[n++] = i;
    }
    return n;
}

/* ---- Online check & download actions ---- */
static void tui_check_updates(AppState *app) {
    set_status(app, AT(app, "正在通过 curl 检查 GitHub 最新版本…",
                       "Checking latest GitHub releases via curl..."));
    int checked = 0, failed = 0;
    for (uint16_t i = 0; i < app->ws.meta.module_count && i < SLDA_MAX_MODULES; i++) {
        const char *repo = app->ws.meta.modules[i].repo;
        bool reused = false;
        for (uint16_t j = 0; j < i; j++) {
            if (strcmp(app->ws.meta.modules[j].repo, repo) == 0) {
                snprintf(app->ws.modules[i].remote_tag, sizeof(app->ws.modules[i].remote_tag),
                         "%s", app->ws.modules[j].remote_tag);
                reused = true;
                break;
            }
        }
        if (reused) continue;

        char url[256];
        snprintf(url, sizeof(url), "https://api.github.com/repos/%s/releases/latest", repo);
        size_t blen = 0;
        uint8_t *body = curl_get(url, &blen);
        if (body && blen > 0) {
            if (core_json_extract_string((const char *)body, "tag_name",
                                         app->ws.modules[i].remote_tag,
                                         sizeof(app->ws.modules[i].remote_tag))) {
                checked++;
            } else {
                failed++;
            }
        } else {
            failed++;
        }
        free(body);
    }

    char msg[256];
    if (checked > 0) {
        if (app->ws.lang == LANG_EN) {
            snprintf(msg, sizeof(msg), "Update check complete: %d repo(s) fetched (%d failed).",
                     checked, failed);
        } else {
            snprintf(msg, sizeof(msg), "检查更新完成：成功获取 %d 个仓库最新版本（%d 个失败）。",
                     checked, failed);
        }
    } else {
        snprintf(msg, sizeof(msg), "%s",
                 AT(app, "检查更新失败：无法调用 curl 或无法连接 GitHub API。",
                    "Update check failed: curl unavailable or cannot reach GitHub API."));
    }
    set_status(app, msg);
}

static void tui_download_module(AppState *app, int mod_idx) {
    if (mod_idx < 0 || mod_idx >= (int)app->ws.meta.module_count) return;
    if (app->ws.env.demo_mode || !app->ws.env.plugins_dir[0]) {
        set_status(app, AT(app, "演示模式下不执行在线写入，请使用 --dir 指定本地 LabAPI 目录。",
                           "Downloads are disabled in demo mode. Use --dir to specify a local LabAPI directory."));
        return;
    }
    const ModuleMeta *mod = &app->ws.meta.modules[mod_idx];
    char url[256];
    snprintf(url, sizeof(url), "https://api.github.com/repos/%s/releases/latest", mod->repo);
    size_t blen = 0;
    uint8_t *body = curl_get(url, &blen);
    if (!body || blen == 0) {
        free(body);
        set_status(app, AT(app, "请求 GitHub Release 失败（网络或限流）。",
                           "Failed to fetch GitHub Release (network or rate limit)."));
        return;
    }

    char tag[64] = { 0 };
    core_json_extract_string((const char *)body, "tag_name", tag, sizeof(tag));

    ParsedReleaseAsset *assets = (ParsedReleaseAsset *)calloc(MAX_ASSETS, sizeof(ParsedReleaseAsset));
    ReleaseAssetInfo *infos = (ReleaseAssetInfo *)calloc(MAX_ASSETS, sizeof(ReleaseAssetInfo));
    if (!assets || !infos) {
        free(assets);
        free(infos);
        free(body);
        set_status(app, AT(app, "内存不足。", "Out of memory."));
        return;
    }
    int acount = core_parse_release_assets((const char *)body, assets, MAX_ASSETS);
    free(body);
    for (int i = 0; i < acount; i++) {
        infos[i].name = assets[i].name;
        infos[i].url = assets[i].url;
    }

    int best = core_select_release_asset(infos, acount, mod->asset_prefix, app->ws.env.is_15);
    if (best < 0) {
        free(assets);
        free(infos);
        set_status(app, AT(app, "Release 中未找到匹配当前版本的 .dll/.zip 资产。",
                           "No matching .dll/.zip asset found for this version."));
        return;
    }

    size_t flen = 0;
    uint8_t *fbytes = curl_get(assets[best].url, &flen);
    if (!fbytes || flen == 0) {
        free(fbytes);
        free(assets);
        free(infos);
        set_status(app, AT(app, "下载模块资产失败。", "Failed to download module asset."));
        return;
    }

    int sha_idx = core_select_checksum_asset(infos, acount, assets[best].name);
    bool verified = false;
    if (sha_idx >= 0) {
        size_t slen = 0;
        uint8_t *sbytes = curl_get(assets[sha_idx].url, &slen);
        if (sbytes && slen >= 64u) {
            char actual[65];
            if (sha256sum_bytes(fbytes, flen, actual)) {
                char expected[65];
                memcpy(expected, sbytes, 64u);
                expected[64] = '\0';
                for (int k = 0; k < 64; k++) {
                    if (expected[k] >= 'A' && expected[k] <= 'F') expected[k] += ('a' - 'A');
                }
                if (strcmp(actual, expected) != 0) {
                    free(sbytes);
                    free(fbytes);
                    free(assets);
                    free(infos);
                    set_status(app, AT(app, "SHA-256 校验失败，已放弃写入。",
                                       "SHA-256 verification failed; write aborted."));
                    return;
                }
                verified = true;
            }
        }
        free(sbytes);
    }

    char target_dir[SLDA_MAX_PATH], target_path[SLDA_MAX_PATH];
    if (mod->is_submodule) {
        core_join_path(target_dir, sizeof(target_dir), app->ws.env.plugins_dir, "modules");
    } else {
        snprintf(target_dir, sizeof(target_dir), "%s", app->ws.env.plugins_dir);
    }
    core_join_path(target_path, sizeof(target_path), target_dir, assets[best].name);
    bool wrote = core_atomic_write_bytes(target_path, fbytes, flen);
    char chosen[192];
    snprintf(chosen, sizeof(chosen), "%s", assets[best].name);
    free(fbytes);
    free(assets);
    free(infos);

    if (!wrote) {
        set_status(app, AT(app, "写入插件目录失败，请检查权限。",
                           "Failed to write to plugins directory. Check permissions."));
        return;
    }

    core_detect_modules(&app->ws.env, &app->ws.meta, app->ws.modules);
    core_workspace_set_lang(&app->ws, app->ws.lang);
    if (tag[0]) {
        snprintf(app->ws.modules[mod_idx].remote_tag,
                 sizeof(app->ws.modules[mod_idx].remote_tag), "%s", tag);
    }
    char msg[320];
    if (app->ws.lang == LANG_EN) {
        snprintf(msg, sizeof(msg), "Downloaded %s%s%s (%s).",
                 chosen, tag[0] ? " (" : "", tag[0] ? tag : "",
                 verified ? "SHA-256 verified" : "saved");
    } else {
        snprintf(msg, sizeof(msg), "已下载 %s%s%s（%s）。",
                 chosen, tag[0] ? " " : "", tag[0] ? tag : "",
                 verified ? "SHA-256 校验通过" : "已写入");
    }
    set_status(app, msg);
}

/* ---- Rendering helpers ---- */
static void put_hline(StrBuf *sb, int cols, const char *color) {
    sb_append(sb, color);
    for (int i = 0; i < cols; i++) {
        sb_append(sb, "-");
    }
    sb_append(sb, C_RESET "\r\n");
}

static void render_header(StrBuf *sb, const AppState *app) {
    char top[512];
    int mods = core_modified_count(&app->ws);
    if (app->ws.lang == LANG_EN) {
        snprintf(top, sizeof(top), " SLDataAPI Setting  |  %s  |  %s  |  Mod: %d  |  Lang: EN",
                 app->ws.env.scope_label, app->ws.env.game_version, mods);
    } else {
        snprintf(top, sizeof(top), " SLDataAPI Setting  |  %s  |  %s  |  待保存: %d  |  语言: 中文",
                 app->ws.env.scope_label, app->ws.env.game_version, mods);
    }
    sb_append(sb, C_HEADER C_BOLD);
    sb_append_cols(sb, top, app->cols, true);
    sb_append(sb, C_RESET "\r\n");

    const char *tabs_zh[4] = { " [1] 概览与模块 ", " [2] 配置编辑 ", " [3] 端点配置 ", " [4] 预览与差异 " };
    const char *tabs_en[4] = { " [1] Overview ", " [2] Configs ", " [3] Endpoints ", " [4] Preview/Diff " };
    int used = 0;
    for (int i = 0; i < 4; i++) {
        const char *lbl = (app->ws.lang == LANG_EN) ? tabs_en[i] : tabs_zh[i];
        sb_append(sb, (app->tab == i) ? C_TAB_ACT : C_TAB_OFF);
        used += sb_append_cols(sb, lbl, app->cols - used, false);
        sb_append(sb, C_TAB_OFF " ");
        used++;
    }
    sb_append(sb, C_TAB_OFF);
    if (used < app->cols) sb_append_spaces(sb, app->cols - used);
    sb_append(sb, C_RESET "\r\n");
}

static void render_overview(StrBuf *sb, const AppState *app, int body_rows) {
    int r = 0;
    int installed = 0;
    for (int i = 0; i < (int)app->ws.meta.module_count && i < SLDA_MAX_MODULES; i++) {
        if (app->ws.modules[i].installed) installed++;
    }

    char line[1024];
    sb_append(sb, C_CYAN);
    sb_append_cols(sb, AT(app, "  环境与目录信息", "  Environment & Directories"), app->cols, true);
    sb_append(sb, C_RESET "\r\n"); r++;

    snprintf(line, sizeof(line), "  %s: %s",
             AT(app, "LabAPI 目录", "LabAPI Dir "),
             app->ws.env.labapi_root[0] ? app->ws.env.labapi_root
                                        : AT(app, "(未检测到本地目录 - 演示模式)", "(None - Demo Mode)"));
    sb_append_cols(sb, line, app->cols, true); sb_append(sb, "\r\n"); r++;

    snprintf(line, sizeof(line), "  %s: %s",
             AT(app, "插件主目录 ", "Plugins Dir"),
             app->ws.env.plugins_dir[0] ? app->ws.env.plugins_dir : "-");
    sb_append_cols(sb, line, app->cols, true); sb_append(sb, "\r\n"); r++;

    snprintf(line, sizeof(line), "  %s: %s",
             AT(app, "配置主目录 ", "Configs Dir"),
             app->ws.env.configs_dir[0] ? app->ws.env.configs_dir : "-");
    sb_append_cols(sb, line, app->cols, true); sb_append(sb, "\r\n"); r++;

    snprintf(line, sizeof(line), "  %s: %s  |  %s: %u (74/18/14)  |  %s: %d/%u  |  ACL: %u  |  %s: %u",
             AT(app, "游戏版本(只读)", "Game Version(RO)"),
             app->ws.env.game_version,
             AT(app, "配置项", "Keys"), app->ws.meta.field_count,
             AT(app, "模块", "Modules"), installed, app->ws.meta.module_count,
             app->ws.meta.acl_count,
             AT(app, "路由", "Routes"), app->ws.meta.route_count);
    sb_append_cols(sb, line, app->cols, true); sb_append(sb, "\r\n"); r++;

    put_hline(sb, app->cols, C_GRAY); r++;

    sb_append(sb, C_CYAN);
    snprintf(line, sizeof(line), "  %-28s %-14s %-12s %s",
             AT(app, "模块名称", "Module"),
             AT(app, "状态", "Status"),
             AT(app, "最新", "Latest"),
             AT(app, "路径", "Path"));
    sb_append_cols(sb, line, app->cols, true);
    sb_append(sb, C_RESET "\r\n"); r++;

    for (int i = 0; i < (int)app->ws.meta.module_count && i < SLDA_MAX_MODULES; i++) {
        const ModuleMeta *m = &app->ws.meta.modules[i];
        const ModuleState *st = &app->ws.modules[i];
        bool sel = (i == app->mod_sel);
        if (sel) sb_append(sb, C_SEL);
        else sb_append(sb, st->installed ? C_GREEN : C_GRAY);
        snprintf(line, sizeof(line), "%s %-28s %-14s %-12s %s",
                 sel ? ">" : " ",
                 m->name,
                 st->status_msg[0] ? st->status_msg : (st->installed ? "Installed" : "Missing"),
                 st->remote_tag[0] ? st->remote_tag : "-",
                 st->detected_path[0] ? st->detected_path
                                      : (app->ws.env.demo_mode ? "[demo]" : "-"));
        sb_append_cols(sb, line, app->cols, true);
        sb_append(sb, C_RESET "\r\n"); r++;
    }

    put_hline(sb, app->cols, C_GRAY); r++;

    /* Selected module detail */
    if (app->mod_sel >= 0 && app->mod_sel < (int)app->ws.meta.module_count) {
        const ModuleMeta *m = &app->ws.meta.modules[app->mod_sel];
        snprintf(line, sizeof(line), "  %s (%s)  |  %s: %s",
                 m->name, m->repo,
                 AT(app, "配置", "Config"),
                 core_module_config_path(m, app->ws.lang));
        sb_append(sb, C_YELLOW);
        sb_append_cols(sb, line, app->cols, true);
        sb_append(sb, C_RESET "\r\n"); r++;

        snprintf(line, sizeof(line), "  %s", core_module_desc(m, app->ws.lang));
        sb_append_cols(sb, line, app->cols, true); sb_append(sb, "\r\n"); r++;

        if (r < body_rows - 1) {
            snprintf(line, sizeof(line), "  %s", app->ws.env.detect_note);
            sb_append(sb, C_DIM);
            sb_append_cols(sb, line, app->cols, true);
            sb_append(sb, C_RESET "\r\n"); r++;
        }
    }

    while (r < body_rows) {
        sb_append_spaces(sb, app->cols);
        sb_append(sb, "\r\n");
        r++;
    }
}

static void render_config_editor(StrBuf *sb, AppState *app, int body_rows) {
    static const char *const flt_zh[4] = { "SLDataAPI (74)", "EchoExpress (18)", "HitINF (14)", "全部 (106)" };
    static const char *const flt_en[4] = { "SLDataAPI (74)", "EchoExpress (18)", "HitINF (14)", "All (106)" };

    char bar[512];
    snprintf(bar, sizeof(bar), "  [%s] %s  |  %s: %s",
             AT(app, "F/←→ 插件", "F/←→ Plugin"),
             (app->ws.lang == LANG_EN) ? flt_en[app->plugin_filter] : flt_zh[app->plugin_filter],
             AT(app, "/ 搜索", "/ Search"),
             app->search_buf[0] ? app->search_buf : AT(app, "(无)", "(none)"));
    sb_append(sb, C_CYAN);
    sb_append_cols(sb, bar, app->cols, true);
    sb_append(sb, C_RESET "\r\n");

    CfgRow rows[256];
    int total = build_cfg_rows(app, rows, 256);
    if (total == 0) {
        app->cfg_sel = 0;
        app->cfg_scroll = 0;
    } else {
        if (app->cfg_sel >= total) app->cfg_sel = total - 1;
        if (app->cfg_sel < 0) app->cfg_sel = 0;
        if (rows[app->cfg_sel].is_header) {
            int nxt = find_next_cfg_field(rows, total, app->cfg_sel, 1);
            app->cfg_sel = nxt;
        }
    }

    int detail_rows = 4;
    int list_rows = body_rows - 1 - detail_rows;
    if (list_rows < 3) list_rows = 3;
    clamp_scroll(app->cfg_sel, total, list_rows, &app->cfg_scroll);

    int r = 0;
    int lbl_w = (app->cols - 42) / 2;
    if (lbl_w < 14) lbl_w = 14;
    int key_w = (app->cols - 42) / 2;
    if (key_w < 18) key_w = 18;
    int val_w = app->cols - lbl_w - key_w - 8;
    if (val_w < 12) val_w = 12;

    for (int i = 0; i < list_rows; i++) {
        int idx = app->cfg_scroll + i;
        if (idx >= total) {
            sb_append_spaces(sb, app->cols);
            sb_append(sb, "\r\n");
            r++;
            continue;
        }
        if (rows[idx].is_header) {
            const SectionMeta *sec = &app->ws.meta.sections[rows[idx].idx];
            sb_append(sb, C_YELLOW C_BOLD);
            sb_append_cols(sb, " -- ", 4, false);
            sb_append_cols(sb, core_section_title(sec, app->ws.lang), app->cols - 4, true);
            sb_append(sb, C_RESET "\r\n");
        } else {
            int fidx = rows[idx].idx;
            const FieldMeta *fm = &app->ws.meta.fields[fidx];
            bool mod = core_is_field_modified(&app->ws, fidx);
            bool sel = (idx == app->cfg_sel);
            if (sel) sb_append(sb, C_SEL);
            sb_append(sb, sel ? "" : (mod ? C_MOD : ""));
            sb_append(sb, mod ? "* " : "  ");
            sb_append(sb, (sel ? "> " : "  "));
            sb_append_cols(sb, core_field_label(fm, app->ws.lang), lbl_w, true);
            sb_append(sb, " ");
            if (!sel) sb_append(sb, C_GRAY);
            sb_append_cols(sb, fm->key, key_w, true);
            sb_append(sb, " ");
            if (!sel) sb_append(sb, mod ? C_MOD : C_GREEN);
            const char *val = app->ws.current_vals[fidx];
            char vbuf[160];
            if (fm->field_type == FT_LIST) {
                size_t o = 0;
                for (const char *p = val; *p && o + 2 < sizeof(vbuf); p++) {
                    if (*p == '\n') { vbuf[o++] = ','; vbuf[o++] = ' '; }
                    else vbuf[o++] = *p;
                }
                vbuf[o] = '\0';
                if (!o) snprintf(vbuf, sizeof(vbuf), "[]");
            } else {
                snprintf(vbuf, sizeof(vbuf), "%s", val[0] ? val : AT(app, "(空)", "(empty)"));
            }
            sb_append_cols(sb, vbuf, val_w, true);
            sb_append(sb, C_RESET "\r\n");
        }
        r++;
    }

    put_hline(sb, app->cols, C_GRAY); r++;
    if (total > 0 && !rows[app->cfg_sel].is_header) {
        int fidx = rows[app->cfg_sel].idx;
        const FieldMeta *fm = &app->ws.meta.fields[fidx];
        static const char *const tnames[7] = { "bool", "int", "float", "string", "secret", "enum", "list" };
        const char *tn = (fm->field_type < 7) ? tnames[fm->field_type] : "?";
        char d1[512];
        snprintf(d1, sizeof(d1), "  %s (%s)  [%s]  %s: %s%s%s%s",
                 core_field_label(fm, app->ws.lang), fm->key, tn,
                 AT(app, "默认", "Default"),
                 fm->default_val[0] ? fm->default_val : AT(app, "(空)", "(empty)"),
                 (fm->flags & FLD_FLAG_RESTART) ? AT(app, " [需重启]", " [Restart]") : "",
                 (fm->flags & FLD_FLAG_DANGER) ? AT(app, " [高风险]", " [Danger]") : "",
                 (fm->flags & FLD_FLAG_ONLY15) ? " [15.0]" : "");
        sb_append(sb, C_YELLOW);
        sb_append_cols(sb, d1, app->cols, true);
        sb_append(sb, C_RESET "\r\n"); r++;

        char d2[1024];
        snprintf(d2, sizeof(d2), "  %s", core_field_desc(fm, app->ws.lang));
        sb_append_cols(sb, d2, app->cols, true); sb_append(sb, "\r\n"); r++;

        if (r < body_rows) {
            char d3[256];
            snprintf(d3, sizeof(d3), "  %s",
                     AT(app, "Enter/Space 编辑或切换  |  X 恢复默认  |  F 切换插件",
                        "Enter/Space Edit/Toggle  |  X Reset Default  |  F Switch Plugin"));
            sb_append(sb, C_DIM);
            sb_append_cols(sb, d3, app->cols, true);
            sb_append(sb, C_RESET "\r\n"); r++;
        }
    } else {
        sb_append_cols(sb, AT(app, "  (无匹配配置项)", "  (No matching settings)"), app->cols, true);
        sb_append(sb, "\r\n"); r++;
    }

    while (r < body_rows - 1) {
        sb_append_spaces(sb, app->cols);
        sb_append(sb, "\r\n");
        r++;
    }
}

static void render_endpoints(StrBuf *sb, AppState *app, int body_rows) {
    int r = 0;
    /* Top quick settings pane (always visible) */
    const char *q_labels_zh[6] = {
        "HTTP端口", "TLS模式", "控制传输", "开启控制面", "Echo绑定", "Echo语音端口"
    };
    const char *q_labels_en[6] = {
        "HTTP Port", "TLS Mode", "Transport", "Control On", "Echo Bind", "Echo Port"
    };
    const char *q_vals[6] = {
        core_get_value(&app->ws, FILE_SLDATA, "http_port"),
        core_get_value(&app->ws, FILE_SLDATA, "tls_mode"),
        core_get_value(&app->ws, FILE_SLDATA, "control_transport"),
        core_get_value(&app->ws, FILE_SLDATA, "control_enabled"),
        core_get_value(&app->ws, FILE_ECHO, "bind_address"),
        core_get_value(&app->ws, FILE_ECHO, "voice_port"),
    };

    char hdr[256];
    snprintf(hdr, sizeof(hdr), "  %s  [V/←→ %s]",
             (app->ep_pane == 0) ? AT(app, "*快捷配置(6)*", "*Quick(6)*") : AT(app, " 快捷配置(6) ", " Quick(6) "),
             AT(app, "切换面板", "Switch Pane"));
    sb_append(sb, app->ep_pane == 0 ? C_YELLOW C_BOLD : C_CYAN);
    sb_append_cols(sb, hdr, app->cols, true);
    sb_append(sb, C_RESET "\r\n"); r++;

    /* 2 rows of 3 quick items */
    int cw = app->cols / 3;
    if (cw < 16) cw = 16;
    for (int row = 0; row < 2; row++) {
        int used = 0;
        for (int col = 0; col < 3; col++) {
            int qi = row * 3 + col;
            bool sel = (app->ep_pane == 0 && app->quick_sel == qi);
            if (sel) sb_append(sb, C_SEL);
            char cell[128];
            snprintf(cell, sizeof(cell), "%s%s: %s",
                     sel ? ">" : " ",
                     (app->ws.lang == LANG_EN) ? q_labels_en[qi] : q_labels_zh[qi],
                     q_vals[qi][0] ? q_vals[qi] : "-");
            int w = (col == 2) ? (app->cols - used) : cw;
            used += sb_append_cols(sb, cell, w, true);
            if (sel) sb_append(sb, C_RESET);
        }
        sb_append(sb, "\r\n"); r++;
    }

    put_hline(sb, app->cols, C_GRAY); r++;

    char subbar[256];
    snprintf(subbar, sizeof(subbar), "  %s   |   %s   |   %s: %s",
             (app->ep_pane == 1) ? AT(app, "*ACL 开关(26)*", "*ACL Catalog(26)*") : AT(app, " ACL 开关(26) ", " ACL Catalog(26) "),
             (app->ep_pane == 2) ? AT(app, "*实时路由(46)*", "*Live Routes(46)*") : AT(app, " 实时路由(46) ", " Live Routes(46) "),
             AT(app, "/ 搜索", "/ Search"),
             app->search_buf[0] ? app->search_buf : AT(app, "(无)", "(none)"));
    sb_append(sb, C_CYAN);
    sb_append_cols(sb, subbar, app->cols, true);
    sb_append(sb, C_RESET "\r\n"); r++;

    int list_rows = body_rows - r - 2;
    if (list_rows < 3) list_rows = 3;

    if (app->ep_pane == 2) {
        int idxs[64];
        int total = build_route_indices(app, idxs, 64);
        if (app->route_sel >= total) app->route_sel = total > 0 ? total - 1 : 0;
        clamp_scroll(app->route_sel, total, list_rows, &app->route_scroll);

        int url_w = app->cols - 34;
        if (url_w < 20) url_w = 20;
        for (int i = 0; i < list_rows; i++) {
            int pos = app->route_scroll + i;
            if (pos >= total) {
                sb_append_spaces(sb, app->cols);
                sb_append(sb, "\r\n"); r++;
                continue;
            }
            int ri = idxs[pos];
            const RouteMeta *rm = &app->ws.meta.routes[ri];
            RouteView rv;
            core_resolve_route(&app->ws, ri, &rv);
            bool sel = (pos == app->route_sel);
            if (sel) sb_append(sb, C_SEL);
            char left[64];
            snprintf(left, sizeof(left), "%s%-8s %-9s %-10s ",
                     sel ? ">" : " ", rm->method, rm->module_id, rv.status_label);
            int u = sb_append_cols(sb, left, 32, true);
            if (!sel) sb_append(sb, rv.effective_enabled ? C_GREEN : C_GRAY);
            sb_append_cols(sb, rv.resolved_url, app->cols - u, true);
            sb_append(sb, C_RESET "\r\n"); r++;
        }
        put_hline(sb, app->cols, C_GRAY); r++;
        if (total > 0) {
            const RouteMeta *rm = &app->ws.meta.routes[idxs[app->route_sel]];
            char d[512];
            snprintf(d, sizeof(d), "  [%s] %s  |  %s: %s",
                     core_route_auth_note(rm, app->ws.lang),
                     core_route_label(rm, app->ws.lang),
                     AT(app, "说明", "Info"),
                     core_route_desc(rm, app->ws.lang));
            sb_append(sb, C_DIM);
            sb_append_cols(sb, d, app->cols, true);
            sb_append(sb, C_RESET "\r\n"); r++;
        }
    } else {
        int idxs[SLDA_MAX_ACLS];
        int total = build_acl_indices(app, idxs, SLDA_MAX_ACLS);
        if (app->acl_sel >= total) app->acl_sel = total > 0 ? total - 1 : 0;
        clamp_scroll(app->acl_sel, total, list_rows, &app->acl_scroll);

        int key_w = 27;
        int name_w = app->cols - key_w - 22;
        if (name_w < 12) name_w = 12;
        for (int i = 0; i < list_rows; i++) {
            int pos = app->acl_scroll + i;
            if (pos >= total) {
                sb_append_spaces(sb, app->cols);
                sb_append(sb, "\r\n"); r++;
                continue;
            }
            int ai = idxs[pos];
            const AclMeta *am = &app->ws.meta.acls[ai];
            bool sel = (app->ep_pane == 1 && pos == app->acl_sel);
            bool mod = core_is_acl_modified(&app->ws, ai);
            if (sel) sb_append(sb, C_SEL);
            else if (mod) sb_append(sb, C_MOD);
            sb_append(sb, sel ? "> " : (mod ? "* " : "  "));
            sb_append_cols(sb, am->key, key_w, true);
            sb_append(sb, " ");
            if (!sel) sb_append(sb, app->ws.acl_current[ai] ? C_GREEN : C_RED);
            sb_append_cols(sb, app->ws.acl_current[ai] ? AT(app, "开启", "ON ") : AT(app, "禁用", "OFF"), 5, true);
            sb_append(sb, " ");
            if (!sel) sb_append(sb, C_YELLOW);
            sb_append_cols(sb, core_duty_label_lang(app->ws.duty_current[ai], app->ws.lang), 11, true);
            sb_append(sb, " ");
            if (!sel) sb_append(sb, C_RESET);
            sb_append_cols(sb, core_acl_label(am, app->ws.lang), name_w, true);
            sb_append(sb, C_RESET "\r\n"); r++;
        }
        put_hline(sb, app->cols, C_GRAY); r++;
        if (total > 0) {
            const AclMeta *am = &app->ws.meta.acls[idxs[app->acl_sel]];
            char d[512];
            snprintf(d, sizeof(d), "  %s  |  %s",
                     core_acl_desc(am, app->ws.lang),
                     AT(app, "Space 开关 ACL | Enter/T 切换值班权限 | X 恢复默认",
                        "Space Toggle ACL | Enter/T Cycle Duty | X Reset"));
            sb_append(sb, C_DIM);
            sb_append_cols(sb, d, app->cols, true);
            sb_append(sb, C_RESET "\r\n"); r++;
        }
    }

    while (r < body_rows) {
        sb_append_spaces(sb, app->cols);
        sb_append(sb, "\r\n");
        r++;
    }
}

static void render_preview(StrBuf *sb, AppState *app, int body_rows) {
    FileId fid = (FileId)app->prev_file;
    char hdr[256];
    snprintf(hdr, sizeof(hdr), "  [F/←→] %s  |  [M/Enter] %s",
             core_file_rel_path(fid),
             app->prev_mode == 0 ? AT(app, "变更差异 Diff", "Unified Diff")
                                 : AT(app, "完整文件内容", "Full Rendered File"));
    sb_append(sb, C_CYAN);
    sb_append_cols(sb, hdr, app->cols, true);
    sb_append(sb, C_RESET "\r\n");

    char *curr = core_render_file(&app->ws, fid, false);
    char *text = NULL;
    if (app->prev_mode == 0) {
        char *base = core_render_file(&app->ws, fid, true);
        char *diff = core_unified_diff(core_file_rel_path(fid), base, curr);
        free(base);
        free(curr);
        if (!diff || !diff[0]) {
            free(diff);
            text = strdup(AT(app, "(当前文件与磁盘/基准内容一致，无变更差异)\n",
                             "(No differences between current edits and baseline file)\n"));
        } else {
            text = diff;
        }
    } else {
        text = curr;
    }

    /* Count lines */
    int total_lines = 0;
    for (const char *p = text; *p; p++) {
        if (*p == '\n') total_lines++;
    }
    if (text[0] && text[strlen(text) - 1] != '\n') total_lines++;

    int view_rows = body_rows - 1;
    if (view_rows < 3) view_rows = 3;
    if (app->prev_scroll > total_lines - view_rows) app->prev_scroll = total_lines - view_rows;
    if (app->prev_scroll < 0) app->prev_scroll = 0;

    int ln = 0, shown = 0;
    const char *p = text;
    while (*p && shown < view_rows) {
        const char *nl = strchr(p, '\n');
        size_t len = nl ? (size_t)(nl - p) : strlen(p);
        if (ln >= app->prev_scroll) {
            char *line = (char *)malloc(len + 1u);
            if (line) {
                memcpy(line, p, len);
                line[len] = '\0';
                if (app->prev_mode == 0) {
                    if (line[0] == '+' && line[1] != '+') sb_append(sb, C_GREEN);
                    else if (line[0] == '-' && line[1] != '-') sb_append(sb, C_RED);
                    else if (line[0] == '@' && line[1] == '@') sb_append(sb, C_CYAN);
                } else if (line[0] == '#') {
                    sb_append(sb, C_GRAY);
                }
                sb_append_cols(sb, line, app->cols, true);
                sb_append(sb, C_RESET "\r\n");
                free(line);
            }
            shown++;
        }
        ln++;
        if (!nl) break;
        p = nl + 1;
    }
    free(text);
    while (shown < view_rows) {
        sb_append_spaces(sb, app->cols);
        sb_append(sb, "\r\n");
        shown++;
    }
}

static void render_frame(AppState *app) {
    StrBuf sb;
    sb_init(&sb);
    sb_append(&sb, "\x1b[H");
    render_header(&sb, app);

    int body_rows = app->rows - 4; /* 2 header + 2 footer */
    if (body_rows < 4) body_rows = 4;

    switch (app->tab) {
    case 0: render_overview(&sb, app, body_rows); break;
    case 1: render_config_editor(&sb, app, body_rows); break;
    case 2: render_endpoints(&sb, app, body_rows); break;
    default: render_preview(&sb, app, body_rows); break;
    }

    /* Footer row 1: status or active prompt */
    if (app->mode == MODE_SEARCH) {
        sb_append(&sb, C_INPUT);
        char p[256];
        snprintf(p, sizeof(p), " / %s_", app->search_buf);
        sb_append_cols(&sb, p, app->cols, true);
        sb_append(&sb, C_RESET "\r\n");
    } else if (app->mode == MODE_EDIT_FIELD || app->mode == MODE_EDIT_QUICK) {
        sb_append(&sb, C_INPUT);
        char p[640];
        snprintf(p, sizeof(p), " %s %s_",
                 AT(app, "输入新值 (Enter 应用 / Esc 取消):", "Value (Enter apply / Esc cancel):"),
                 app->edit_buf);
        sb_append_cols(&sb, p, app->cols, true);
        sb_append(&sb, C_RESET "\r\n");
    } else if (app->mode == MODE_CONFIRM_RESTORE) {
        sb_append(&sb, C_YELLOW C_BOLD);
        sb_append_cols(&sb, AT(app, " 确认从最新 .bak 备份恢复？[y/N]",
                               " Restore from latest .bak backup? [y/N]"),
                       app->cols, true);
        sb_append(&sb, C_RESET "\r\n");
    } else if (app->mode == MODE_CONFIRM_QUIT) {
        sb_append(&sb, C_YELLOW C_BOLD);
        sb_append_cols(&sb, AT(app, " 有未保存修改，确定退出吗？[y/N]",
                               " Unsaved changes exist. Quit anyway? [y/N]"),
                       app->cols, true);
        sb_append(&sb, C_RESET "\r\n");
    } else {
        sb_append(&sb, C_FOOTER);
        sb_append_cols(&sb, app->status_msg[0] ? app->status_msg : " ", app->cols, true);
        sb_append(&sb, C_RESET "\r\n");
    }

    /* Footer row 2: global shortcuts */
    sb_append(&sb, C_HEADER);
    sb_append_cols(&sb,
                   AT(app,
                      " Tab/1-4 切页 | j/k/↑↓ 移动 | / 搜索 | Enter/Space 编辑 | S 保存 | R 恢复 | L 中/EN | Q 退出",
                      " Tab/1-4 Tabs | j/k/↑↓ Move | / Search | Enter/Space Edit | S Save | R Restore | L EN/中 | Q Quit"),
                   app->cols, true);
    sb_append(&sb, C_RESET);

    write_all_fd(STDOUT_FILENO, sb.data, sb.len);
    sb_free(&sb);
}

/* ---- Input helpers ---- */
static void buf_pop_utf8(char *buf) {
    size_t len = strlen(buf);
    if (len == 0) return;
    size_t p = len - 1u;
    while (p > 0 && ((unsigned char)buf[p] & 0xC0u) == 0x80u) {
        p--;
    }
    buf[p] = '\0';
}

static void buf_push_utf8(char *buf, size_t cap, const char *ch, size_t clen) {
    if (clen == 0 || (unsigned char)ch[0] < 0x20u) return;
    size_t len = strlen(buf);
    if (len + clen + 1u > cap) return;
    memcpy(buf + len, ch, clen);
    buf[len + clen] = '\0';
}

static void quick_edit_activate(AppState *app, int qi) {
    static const int q_file[6] = { FILE_SLDATA, FILE_SLDATA, FILE_SLDATA, FILE_SLDATA, FILE_ECHO, FILE_ECHO };
    static const char *const q_key[6] = {
        "http_port", "tls_mode", "control_transport", "control_enabled", "bind_address", "voice_port"
    };
    const char *cur = core_get_value(&app->ws, q_file[qi], q_key[qi]);
    if (qi == 1) {
        const char *next = strcmp(cur, "off") == 0 ? "optional"
                          : (strcmp(cur, "optional") == 0 ? "required" : "off");
        core_set_value(&app->ws, FILE_SLDATA, "tls_mode", next);
    } else if (qi == 2) {
        core_set_value(&app->ws, FILE_SLDATA, "control_transport",
                       strcmp(cur, "ws") == 0 ? "http" : "ws");
    } else if (qi == 3) {
        core_set_value(&app->ws, FILE_SLDATA, "control_enabled",
                       strcmp(cur, "true") == 0 ? "false" : "true");
    } else {
        app->edit_quick_idx = qi;
        snprintf(app->edit_buf, sizeof(app->edit_buf), "%s", cur);
        app->mode = MODE_EDIT_QUICK;
    }
}

static void handle_edit_key(AppState *app, KeyEvent ev) {
    if (ev.code == KEY_ESC) {
        app->mode = MODE_NORMAL;
        return;
    }
    if (ev.code == KEY_BACKSPACE) {
        buf_pop_utf8(app->edit_buf);
        return;
    }
    if (ev.code == KEY_ENTER) {
        if (app->mode == MODE_EDIT_FIELD) {
            int fidx = app->edit_field_idx;
            const FieldMeta *fm = &app->ws.meta.fields[fidx];
            if (fm->field_type == FT_LIST) {
                StrBuf norm;
                sb_init(&norm);
                for (const char *p = app->edit_buf; *p; p++) {
                    if (*p == ',') {
                        sb_append_char(&norm, '\n');
                    } else if (!(*p == ' ' && norm.len > 0 && norm.data[norm.len - 1] == '\n')) {
                        sb_append_char(&norm, *p);
                    }
                }
                core_set_value(&app->ws, fm->file_idx, fm->key, norm.data ? norm.data : "");
                sb_free(&norm);
            } else {
                core_set_value(&app->ws, fm->file_idx, fm->key, app->edit_buf);
            }
            set_status(app, AT(app, "已更新内存配置（按 S 保存）。", "Updated in memory (press S to save)."));
        } else if (app->mode == MODE_EDIT_QUICK) {
            static const int q_file[6] = { FILE_SLDATA, FILE_SLDATA, FILE_SLDATA, FILE_SLDATA, FILE_ECHO, FILE_ECHO };
            static const char *const q_key[6] = {
                "http_port", "tls_mode", "control_transport", "control_enabled", "bind_address", "voice_port"
            };
            int qi = app->edit_quick_idx;
            core_set_value(&app->ws, q_file[qi], q_key[qi], app->edit_buf);
            set_status(app, AT(app, "已更新端点参数（实时路由已刷新）。", "Endpoint setting updated (routes refreshed)."));
        }
        app->mode = MODE_NORMAL;
        return;
    }
    if (ev.code == KEY_NONE && ev.utf8_len > 0) {
        buf_push_utf8(app->edit_buf, sizeof(app->edit_buf), ev.utf8, ev.utf8_len);
    }
}

static bool handle_normal_key(AppState *app, KeyEvent ev) {
    char c = (ev.code == KEY_NONE && ev.utf8_len == 1) ? ev.utf8[0] : 0;

    if (ev.code == KEY_CTRL_C) return false;
    if (c == 'q' || c == 'Q') {
        if (core_modified_count(&app->ws) > 0) {
            app->mode = MODE_CONFIRM_QUIT;
            return true;
        }
        return false;
    }
    if (c == 'l' || c == 'L') {
        core_workspace_set_lang(&app->ws, app->ws.lang == LANG_ZH ? LANG_EN : LANG_ZH);
        set_status(app, AT(app, "已切换为中文界面。", "Switched interface language to English."));
        return true;
    }
    if (c == 's' || c == 'S') {
        char rep[512] = { 0 };
        core_save_all(&app->ws, rep, sizeof(rep));
        set_status(app, rep);
        return true;
    }
    if (c == 'r' || c == 'R') {
        app->mode = MODE_CONFIRM_RESTORE;
        return true;
    }
    if (c == '/') {
        app->mode = MODE_SEARCH;
        return true;
    }
    if (ev.code == KEY_TAB) {
        app->tab = (app->tab + 1) % 4;
        return true;
    }
    if (c >= '1' && c <= '4') {
        app->tab = c - '1';
        return true;
    }

    if (app->tab == 0) {
        int mc = (int)app->ws.meta.module_count;
        if ((ev.code == KEY_UP || c == 'k' || c == 'K') && app->mod_sel > 0) app->mod_sel--;
        else if ((ev.code == KEY_DOWN || c == 'j' || c == 'J') && app->mod_sel + 1 < mc) app->mod_sel++;
        else if (c == 'u' || c == 'U') {
            tui_check_updates(app);
        } else if (c == 'd' || c == 'D' || ev.code == KEY_ENTER) {
            tui_download_module(app, app->mod_sel);
        }
    } else if (app->tab == 1) {
        CfgRow rows[256];
        int total = build_cfg_rows(app, rows, 256);
        if (ev.code == KEY_UP || c == 'k' || c == 'K') {
            app->cfg_sel = find_next_cfg_field(rows, total, app->cfg_sel, -1);
        } else if (ev.code == KEY_DOWN || c == 'j' || c == 'J') {
            app->cfg_sel = find_next_cfg_field(rows, total, app->cfg_sel, 1);
        } else if (ev.code == KEY_PGUP) {
            int cur = app->cfg_sel;
            for (int k = 0; k < 10; k++) cur = find_next_cfg_field(rows, total, cur, -1);
            app->cfg_sel = cur;
        } else if (ev.code == KEY_PGDN) {
            int cur = app->cfg_sel;
            for (int k = 0; k < 10; k++) cur = find_next_cfg_field(rows, total, cur, 1);
            app->cfg_sel = cur;
        } else if (c == 'f' || c == 'F' || ev.code == KEY_RIGHT) {
            app->plugin_filter = (app->plugin_filter + 1) % 4;
            app->cfg_sel = 0;
            app->cfg_scroll = 0;
        } else if (ev.code == KEY_LEFT) {
            app->plugin_filter = (app->plugin_filter + 3) % 4;
            app->cfg_sel = 0;
            app->cfg_scroll = 0;
        } else if ((ev.code == KEY_ENTER || c == ' ') && total > 0 && !rows[app->cfg_sel].is_header) {
            int fidx = rows[app->cfg_sel].idx;
            const FieldMeta *fm = &app->ws.meta.fields[fidx];
            const char *cur = app->ws.current_vals[fidx];
            if (fm->field_type == FT_BOOL) {
                bool bv = (strcmp(cur, "true") == 0 || strcmp(cur, "1") == 0);
                core_set_value(&app->ws, fm->file_idx, fm->key, bv ? "false" : "true");
            } else if (fm->field_type == FT_ENUM && fm->opt_count > 0) {
                int osel = 0;
                for (int o = 0; o < fm->opt_count; o++) {
                    if (strcmp(fm->options[o], cur) == 0) { osel = (o + 1) % fm->opt_count; break; }
                }
                core_set_value(&app->ws, fm->file_idx, fm->key, fm->options[osel]);
            } else if (fm->field_type == FT_LIST) {
                size_t o = 0;
                for (const char *p = cur; *p && o + 2 < sizeof(app->edit_buf); p++) {
                    app->edit_buf[o++] = (*p == '\n') ? ',' : *p;
                }
                app->edit_buf[o] = '\0';
                app->edit_field_idx = fidx;
                app->mode = MODE_EDIT_FIELD;
            } else {
                snprintf(app->edit_buf, sizeof(app->edit_buf), "%s", cur);
                app->edit_field_idx = fidx;
                app->mode = MODE_EDIT_FIELD;
            }
        } else if ((c == 'x' || c == 'X') && total > 0 && !rows[app->cfg_sel].is_header) {
            core_reset_field_default(&app->ws, rows[app->cfg_sel].idx);
            set_status(app, AT(app, "已恢复该配置项默认值。", "Reset setting to default."));
        }
    } else if (app->tab == 2) {
        if (c == 'v' || c == 'V' || ev.code == KEY_RIGHT) {
            app->ep_pane = (app->ep_pane + 1) % 3;
        } else if (ev.code == KEY_LEFT) {
            app->ep_pane = (app->ep_pane + 2) % 3;
        } else if (app->ep_pane == 0) {
            if ((ev.code == KEY_UP || c == 'k' || c == 'K') && app->quick_sel > 0) app->quick_sel--;
            else if ((ev.code == KEY_DOWN || c == 'j' || c == 'J') && app->quick_sel < 5) app->quick_sel++;
            else if (ev.code == KEY_ENTER || c == ' ') quick_edit_activate(app, app->quick_sel);
        } else if (app->ep_pane == 1) {
            int idxs[SLDA_MAX_ACLS];
            int total = build_acl_indices(app, idxs, SLDA_MAX_ACLS);
            if ((ev.code == KEY_UP || c == 'k' || c == 'K') && app->acl_sel > 0) app->acl_sel--;
            else if ((ev.code == KEY_DOWN || c == 'j' || c == 'J') && app->acl_sel + 1 < total) app->acl_sel++;
            else if (c == ' ' && total > 0) {
                int ai = idxs[app->acl_sel];
                app->ws.acl_current[ai] = !app->ws.acl_current[ai];
            } else if ((ev.code == KEY_ENTER || c == 't' || c == 'T') && total > 0) {
                int ai = idxs[app->acl_sel];
                app->ws.duty_current[ai] = (uint8_t)((app->ws.duty_current[ai] + 1) % 3);
            } else if (c == 'x' || c == 'X') {
                core_reset_acls_default(&app->ws);
                set_status(app, AT(app, "已恢复全部 ACL 与值班权限默认值。", "Reset all ACLs and duty permissions."));
            }
        } else {
            int idxs[64];
            int total = build_route_indices(app, idxs, 64);
            if ((ev.code == KEY_UP || c == 'k' || c == 'K') && app->route_sel > 0) app->route_sel--;
            else if ((ev.code == KEY_DOWN || c == 'j' || c == 'J') && app->route_sel + 1 < total) app->route_sel++;
            else if (ev.code == KEY_PGUP) {
                app->route_sel -= 10;
                if (app->route_sel < 0) app->route_sel = 0;
            } else if (ev.code == KEY_PGDN) {
                app->route_sel += 10;
                if (app->route_sel >= total) app->route_sel = total > 0 ? total - 1 : 0;
            }
        }
    } else {
        if (ev.code == KEY_UP || c == 'k' || c == 'K') {
            if (app->prev_scroll > 0) app->prev_scroll--;
        } else if (ev.code == KEY_DOWN || c == 'j' || c == 'J') {
            app->prev_scroll++;
        } else if (ev.code == KEY_PGUP) {
            app->prev_scroll -= 10;
            if (app->prev_scroll < 0) app->prev_scroll = 0;
        } else if (ev.code == KEY_PGDN) {
            app->prev_scroll += 10;
        } else if (c == 'f' || c == 'F' || ev.code == KEY_RIGHT) {
            app->prev_file = (app->prev_file + 1) % FILE_COUNT;
            app->prev_scroll = 0;
        } else if (ev.code == KEY_LEFT) {
            app->prev_file = (app->prev_file + FILE_COUNT - 1) % FILE_COUNT;
            app->prev_scroll = 0;
        } else if (c == 'm' || c == 'M' || ev.code == KEY_ENTER || c == ' ') {
            app->prev_mode = 1 - app->prev_mode;
            app->prev_scroll = 0;
        }
    }
    return true;
}

/* ---- CLI Help & Headless Self-Check ---- */
static void print_help(UiLang lang) {
    if (lang == LANG_EN) {
        puts("SLDataAPI Setting (Setting) - Native C11 Configuration Manager");
        puts("Usage: Setting [options]");
        puts("  -h, --help         Show this help message");
        puts("  --dir <path>       Specify LabAPI directory (or parent/subfolder)");
        puts("  --demo             Force demo mode (no disk writes)");
        puts("  --lang <zh|en>     Override display language (default: config.yml or system locale)");
        puts("  --check            Headless self-check and bilingual metadata summary");
    } else {
        puts("SLDataAPI Setting (Setting) - 纯 C11 原生配置管理工具");
        puts("用法: Setting [选项]");
        puts("  -h, --help         显示本帮助信息");
        puts("  --dir <path>       指定 LabAPI 目录（或其上级/子目录）");
        puts("  --demo             强制演示模式（不向磁盘写入文件）");
        puts("  --lang <zh|en>     覆盖界面语言（默认读取 config.yml 或系统语言）");
        puts("  --check            无头自检模式，输出环境与双语元数据核验摘要");
    }
}

static int run_self_check(const Workspace *ws) {
    const MetadataStore *m = &ws->meta;
    int c0 = 0, c1 = 0, c2 = 0, empty_zh = 0, empty_en = 0;

    for (uint16_t i = 0; i < m->section_count; i++) {
        if (!m->sections[i].title || !m->sections[i].title[0]) empty_zh++;
        if (!m->sections[i].title_en || !m->sections[i].title_en[0]) empty_en++;
    }
    for (uint16_t i = 0; i < m->field_count; i++) {
        if (m->fields[i].file_idx == 0) c0++;
        else if (m->fields[i].file_idx == 1) c1++;
        else if (m->fields[i].file_idx == 2) c2++;
        if (!m->fields[i].label[0] || !m->fields[i].desc[0]) empty_zh++;
        if (!m->fields[i].label_en[0] || !m->fields[i].desc_en[0]) empty_en++;
    }
    for (uint16_t i = 0; i < m->module_count; i++) {
        if (!m->modules[i].desc[0]) empty_zh++;
        if (!m->modules[i].desc_en[0]) empty_en++;
    }
    for (uint16_t i = 0; i < m->acl_count; i++) {
        if (!m->acls[i].label[0] || !m->acls[i].desc[0]) empty_zh++;
        if (!m->acls[i].label_en[0] || !m->acls[i].desc_en[0]) empty_en++;
    }
    for (uint16_t i = 0; i < m->route_count; i++) {
        if (!m->routes[i].label[0] || !m->routes[i].desc[0] || !m->routes[i].auth_note[0]) empty_zh++;
        if (!m->routes[i].label_en[0] || !m->routes[i].desc_en[0] || !m->routes[i].auth_note_en[0]) empty_en++;
    }

    int installed = 0;
    for (uint16_t i = 0; i < m->module_count && i < SLDA_MAX_MODULES; i++) {
        if (ws->modules[i].installed) installed++;
    }

    bool ok = (m->field_count == 106 && c0 == 74 && c1 == 18 && c2 == 14 &&
               m->module_count == 9 && m->acl_count == 26 && m->route_count == 46 &&
               empty_zh == 0 && empty_en == 0);

    if (ws->lang == LANG_EN) {
        printf("Program: SLDataAPI Setting\n");
        printf("Language: %s\n", core_lang_code(ws->lang));
        printf("Mode: %s\n", ws->env.demo_mode ? "Demo" : "Local");
        printf("%s\n", ws->env.scope_label);
        printf("Directory: %s\n", ws->env.labapi_root[0] ? ws->env.labapi_root : "(none - demo)");
        printf("Game Version (Read-Only): %s\n", ws->env.game_version);
        printf("Metadata: %u keys (%d+%d+%d), %u modules (%d loaded), %u ACLs, %u routes, %u sections\n",
               m->field_count, c0, c1, c2, m->module_count, installed,
               m->acl_count, m->route_count, m->section_count);
        printf("i18n Check: zh-CN missing=%d, en missing=%d -> %s\n",
               empty_zh, empty_en, ok ? "PASS" : "FAIL");
    } else {
        printf("程序名称: SLDataAPI Setting\n");
        printf("当前语言: %s\n", core_lang_code(ws->lang));
        printf("运行模式: %s\n", ws->env.demo_mode ? "演示模式" : "本地模式");
        printf("%s\n", ws->env.scope_label);
        printf("检测目录: %s\n", ws->env.labapi_root[0] ? ws->env.labapi_root : "（无 - 演示模式）");
        printf("游戏版本（只读）: %s\n", ws->env.game_version);
        printf("双语元数据: %u 项配置键 (%d+%d+%d), %u 个模块 (%d 已加载), %u 项 ACL, %u 条路由, %u 个分组\n",
               m->field_count, c0, c1, c2, m->module_count, installed,
               m->acl_count, m->route_count, m->section_count);
        printf("双语核验: zh-CN 缺失=%d, en 缺失=%d -> %s\n",
               empty_zh, empty_en, ok ? "PASS" : "FAIL");
    }
    return ok ? 0 : 1;
}

int main(int argc, char **argv) {
    const char *custom_dir = NULL;
    bool force_demo = false;
    bool do_check = false;
    bool do_help = false;
    bool has_lang_override = false;
    UiLang lang_override = LANG_ZH;

    for (int i = 1; i < argc; i++) {
        if (strcmp(argv[i], "-h") == 0 || strcmp(argv[i], "--help") == 0) {
            do_help = true;
        } else if (strcmp(argv[i], "--demo") == 0) {
            force_demo = true;
        } else if (strcmp(argv[i], "--check") == 0) {
            do_check = true;
        } else if (strcmp(argv[i], "--dir") == 0 && i + 1 < argc) {
            custom_dir = argv[++i];
        } else if (strcmp(argv[i], "--lang") == 0 && i + 1 < argc) {
            if (!core_parse_lang_code(argv[++i], &lang_override)) {
                fprintf(stderr, "Invalid --lang value (expected zh or en)\n");
                return 1;
            }
            has_lang_override = true;
        } else {
            fprintf(stderr, "Unknown option: %s\n", argv[i]);
            return 1;
        }
    }

    if (do_help) {
        print_help(has_lang_override ? lang_override : core_detect_system_lang());
        return 0;
    }

    AppState *app = (AppState *)calloc(1, sizeof(AppState));
    if (!app) {
        return 1;
    }
    if (custom_dir) {
        snprintf(app->custom_dir, sizeof(app->custom_dir), "%s", custom_dir);
    }
    app->force_demo = force_demo;

    if (!core_workspace_init(&app->ws, custom_dir, force_demo)) {
        fprintf(stderr, "Failed to initialize metadata.\n");
        free(app);
        return 1;
    }
    if (has_lang_override) {
        core_workspace_set_lang(&app->ws, lang_override);
    }

    if (do_check) {
        int rc = run_self_check(&app->ws);
        core_workspace_free(&app->ws);
        free(app);
        return rc;
    }

    if (!tui_enter()) {
        fprintf(stderr, "SLDataAPI Setting: interactive TTY required (use --check or --help).\n");
        core_workspace_free(&app->ws);
        free(app);
        return 1;
    }

    set_status(app, app->ws.env.detect_note);
    get_term_size(&app->rows, &app->cols);
    render_frame(app);

    bool running = true;
    while (running) {
        if (g_resized) {
            g_resized = 0;
            get_term_size(&app->rows, &app->cols);
            static const char clr[] = "\x1b[2J";
            write_all_fd(STDOUT_FILENO, clr, sizeof(clr) - 1u);
            render_frame(app);
        }
        KeyEvent ev = read_key();
        if (ev.code == KEY_NONE && ev.utf8_len == 0) {
            continue;
        }
        if (app->mode == MODE_SEARCH) {
            if (ev.code == KEY_ESC) {
                app->search_buf[0] = '\0';
                app->mode = MODE_NORMAL;
            } else if (ev.code == KEY_ENTER) {
                app->mode = MODE_NORMAL;
            } else if (ev.code == KEY_BACKSPACE) {
                buf_pop_utf8(app->search_buf);
            } else if (ev.code == KEY_NONE && ev.utf8_len > 0) {
                buf_push_utf8(app->search_buf, sizeof(app->search_buf), ev.utf8, ev.utf8_len);
                app->cfg_sel = 0;
                app->cfg_scroll = 0;
                app->acl_sel = 0;
                app->acl_scroll = 0;
                app->route_sel = 0;
                app->route_scroll = 0;
            }
        } else if (app->mode == MODE_EDIT_FIELD || app->mode == MODE_EDIT_QUICK) {
            handle_edit_key(app, ev);
        } else if (app->mode == MODE_CONFIRM_RESTORE) {
            char ch = (ev.code == KEY_NONE && ev.utf8_len == 1) ? ev.utf8[0] : 0;
            if (ch == 'y' || ch == 'Y') {
                char rep[512] = { 0 };
                core_restore_all_latest_backups(&app->ws, rep, sizeof(rep));
                set_status(app, rep);
            } else {
                set_status(app, AT(app, "已取消恢复备份。", "Restore canceled."));
            }
            app->mode = MODE_NORMAL;
        } else if (app->mode == MODE_CONFIRM_QUIT) {
            char ch = (ev.code == KEY_NONE && ev.utf8_len == 1) ? ev.utf8[0] : 0;
            if (ch == 'y' || ch == 'Y' || ev.code == KEY_CTRL_C) {
                running = false;
            } else {
                app->mode = MODE_NORMAL;
            }
        } else {
            running = handle_normal_key(app, ev);
        }
        if (running) {
            render_frame(app);
        }
    }

    tui_leave_raw();
    core_workspace_free(&app->ws);
    free(app);
    return 0;
}

#endif /* _WIN32 */
