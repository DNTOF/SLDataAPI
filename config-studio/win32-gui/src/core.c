#ifndef _WIN32
#ifndef _POSIX_C_SOURCE
#define _POSIX_C_SOURCE 200809L
#endif
#endif

#include "core.h"
#include "lzss.h"
#include "metadata_gen.h"

#include <ctype.h>
#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#define PATH_SEP '\\'
#else
#include <dirent.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <sys/types.h>
#include <unistd.h>
#define PATH_SEP '/'
#endif

/* ---- Tiny portable string helpers ---- */

static char *xstrdup(const char *s) {
    if (!s) {
        s = "";
    }
    size_t n = strlen(s);
    char *p = (char *)malloc(n + 1u);
    if (p) {
        memcpy(p, s, n + 1u);
    }
    return p;
}

static char *xstrndup(const char *s, size_t n) {
    char *p = (char *)malloc(n + 1u);
    if (p) {
        memcpy(p, s, n);
        p[n] = '\0';
    }
    return p;
}

static void copy_str(char *dst, size_t cap, const char *src) {
    if (!dst || cap == 0) {
        return;
    }
    if (!src) {
        dst[0] = '\0';
        return;
    }
    size_t n = strlen(src);
    if (n >= cap) {
        n = cap - 1u;
    }
    memcpy(dst, src, n);
    dst[n] = '\0';
}

static void append_str(char *dst, size_t cap, const char *src) {
    if (!dst || cap == 0 || !src) {
        return;
    }
    size_t cur = strlen(dst);
    if (cur >= cap - 1u) {
        return;
    }
    copy_str(dst + cur, cap - cur, src);
}

static int ascii_tolower(int c) {
    if (c >= 'A' && c <= 'Z') {
        return c + ('a' - 'A');
    }
    return c;
}

static int str_icmp(const char *a, const char *b) {
    while (*a && *b) {
        int ca = ascii_tolower((unsigned char)*a);
        int cb = ascii_tolower((unsigned char)*b);
        if (ca != cb) {
            return ca - cb;
        }
        a++;
        b++;
    }
    return ascii_tolower((unsigned char)*a) - ascii_tolower((unsigned char)*b);
}

static int str_nicmp(const char *a, const char *b, size_t n) {
    for (size_t i = 0; i < n; i++) {
        int ca = ascii_tolower((unsigned char)a[i]);
        int cb = ascii_tolower((unsigned char)b[i]);
        if (ca != cb) {
            return ca - cb;
        }
        if (ca == 0) {
            return 0;
        }
    }
    return 0;
}

static bool starts_with_ci(const char *s, const char *prefix) {
    return str_nicmp(s, prefix, strlen(prefix)) == 0;
}

static bool ends_with_ci(const char *s, const char *suffix) {
    size_t ls = strlen(s);
    size_t lf = strlen(suffix);
    if (ls < lf) {
        return false;
    }
    return str_icmp(s + ls - lf, suffix) == 0;
}

static bool contains_ci(const char *hay, const char *needle) {
    size_t lh = strlen(hay);
    size_t ln = strlen(needle);
    if (ln == 0) {
        return true;
    }
    if (lh < ln) {
        return false;
    }
    for (size_t i = 0; i + ln <= lh; i++) {
        if (str_nicmp(hay + i, needle, ln) == 0) {
            return true;
        }
    }
    return false;
}

static bool is_all_digits(const char *s) {
    if (!s || !*s) {
        return false;
    }
    for (const char *p = s; *p; p++) {
        if (*p < '0' || *p > '9') {
            return false;
        }
    }
    return true;
}

static bool is_sep(char c) {
    return c == '/' || c == '\\';
}

void core_fmt_i64(int64_t v, char *buf, size_t cap) {
    if (!buf || cap == 0) {
        return;
    }
    char tmp[32];
    int pos = 0;
    uint64_t u;
    bool neg = false;
    if (v < 0) {
        neg = true;
        u = (uint64_t)(-(v + 1)) + 1u;
    } else {
        u = (uint64_t)v;
    }
    if (u == 0) {
        tmp[pos++] = '0';
    } else {
        while (u > 0) {
            tmp[pos++] = (char)('0' + (u % 10u));
            u /= 10u;
        }
    }
    if (neg) {
        tmp[pos++] = '-';
    }
    size_t out = 0;
    while (pos > 0 && out + 1u < cap) {
        buf[out++] = tmp[--pos];
    }
    buf[out] = '\0';
}

static bool parse_i64_strict(const char *s, int64_t *out) {
    if (!s) {
        return false;
    }
    while (*s == ' ' || *s == '\t') {
        s++;
    }
    if (!*s) {
        return false;
    }
    char *end = NULL;
    errno = 0;
    long long val = strtoll(s, &end, 10);
    if (errno != 0 || end == s) {
        return false;
    }
    while (*end == ' ' || *end == '\t' || *end == '\r' || *end == '\n') {
        end++;
    }
    if (*end != '\0') {
        return false;
    }
    if (out) {
        *out = (int64_t)val;
    }
    return true;
}

static bool parse_bool_str(const char *s, bool *out) {
    if (!s) {
        return false;
    }
    while (*s == ' ' || *s == '\t') {
        s++;
    }
    size_t n = strlen(s);
    while (n > 0 && (s[n - 1] == ' ' || s[n - 1] == '\t' || s[n - 1] == '\r' || s[n - 1] == '\n')) {
        n--;
    }
    if ((n == 4 && str_nicmp(s, "true", 4) == 0) ||
        (n == 3 && str_nicmp(s, "yes", 3) == 0) ||
        (n == 2 && str_nicmp(s, "on", 2) == 0) ||
        (n == 1 && s[0] == '1')) {
        *out = true;
        return true;
    }
    if ((n == 5 && str_nicmp(s, "false", 5) == 0) ||
        (n == 2 && str_nicmp(s, "no", 2) == 0) ||
        (n == 3 && str_nicmp(s, "off", 3) == 0) ||
        (n == 1 && s[0] == '0')) {
        *out = false;
        return true;
    }
    return false;
}

/* ---- StrBuf ---- */

void sb_init(StrBuf *sb) {
    sb->data = NULL;
    sb->len = 0;
    sb->cap = 0;
}

void sb_free(StrBuf *sb) {
    free(sb->data);
    sb->data = NULL;
    sb->len = 0;
    sb->cap = 0;
}

bool sb_reserve(StrBuf *sb, size_t extra) {
    size_t need = sb->len + extra + 1u;
    if (need <= sb->cap) {
        return true;
    }
    size_t new_cap = sb->cap ? sb->cap * 2u : 256u;
    while (new_cap < need) {
        new_cap *= 2u;
    }
    char *p = (char *)realloc(sb->data, new_cap);
    if (!p) {
        return false;
    }
    sb->data = p;
    sb->cap = new_cap;
    return true;
}

bool sb_append_mem(StrBuf *sb, const char *s, size_t n) {
    if (!sb_reserve(sb, n)) {
        return false;
    }
    if (n > 0) {
        memcpy(sb->data + sb->len, s, n);
    }
    sb->len += n;
    sb->data[sb->len] = '\0';
    return true;
}

bool sb_append(StrBuf *sb, const char *s) {
    if (!s) {
        return true;
    }
    return sb_append_mem(sb, s, strlen(s));
}

bool sb_append_char(StrBuf *sb, char c) {
    return sb_append_mem(sb, &c, 1u);
}

bool sb_append_i64(StrBuf *sb, int64_t v) {
    char buf[32];
    core_fmt_i64(v, buf, sizeof(buf));
    return sb_append(sb, buf);
}

/* ---- Platform filesystem helpers (UTF-8 everywhere) ---- */

#ifdef _WIN32
static wchar_t *utf8_to_wide(const char *s) {
    if (!s) {
        return NULL;
    }
    int wlen = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    if (wlen <= 0) {
        return NULL;
    }
    wchar_t *w = (wchar_t *)malloc((size_t)wlen * sizeof(wchar_t));
    if (!w) {
        return NULL;
    }
    MultiByteToWideChar(CP_UTF8, 0, s, -1, w, wlen);
    return w;
}

static char *wide_to_utf8(const wchar_t *w) {
    if (!w) {
        return NULL;
    }
    int ulen = WideCharToMultiByte(CP_UTF8, 0, w, -1, NULL, 0, NULL, NULL);
    if (ulen <= 0) {
        return NULL;
    }
    char *u = (char *)malloc((size_t)ulen);
    if (!u) {
        return NULL;
    }
    WideCharToMultiByte(CP_UTF8, 0, w, -1, u, ulen, NULL, NULL);
    return u;
}
#endif

static void strip_trailing_seps(char *p) {
    size_t n = strlen(p);
    while (n > 1u && is_sep(p[n - 1u])) {
#ifdef _WIN32
        if (n == 3u && p[1] == ':' && is_sep(p[2])) {
            break;
        }
#endif
        p[--n] = '\0';
    }
}

void core_join_path(char *out, size_t cap, const char *a, const char *b) {
    copy_str(out, cap, a);
    strip_trailing_seps(out);
    if (!b || !*b) {
        return;
    }
    size_t la = strlen(out);
    if (la > 0 && !is_sep(out[la - 1u])) {
        char sep[2] = { PATH_SEP, '\0' };
        append_str(out, cap, sep);
    }
    char bbuf[SLDA_MAX_PATH];
    copy_str(bbuf, sizeof(bbuf), b);
#ifdef _WIN32
    for (char *p = bbuf; *p; p++) {
        if (*p == '/') {
            *p = '\\';
        }
    }
#endif
    append_str(out, cap, bbuf);
}

static bool path_parent(const char *path, char *out, size_t cap) {
    if (!path || !*path) {
        return false;
    }
    char tmp[SLDA_MAX_PATH];
    copy_str(tmp, sizeof(tmp), path);
    strip_trailing_seps(tmp);
    size_t n = strlen(tmp);
#ifdef _WIN32
    if (n == 3u && tmp[1] == ':' && is_sep(tmp[2])) {
        return false;
    }
    if (n == 2u && tmp[1] == ':') {
        return false;
    }
#else
    if (n == 1u && tmp[0] == '/') {
        return false;
    }
#endif
    size_t cut = n;
    while (cut > 0 && !is_sep(tmp[cut - 1u])) {
        cut--;
    }
    if (cut == 0) {
        return false;
    }
    if (cut == 1u) {
        tmp[1] = '\0';
#ifdef _WIN32
    } else if (cut == 3u && tmp[1] == ':') {
        tmp[3] = '\0';
#endif
    } else {
        tmp[cut - 1u] = '\0';
    }
    if (strcmp(tmp, path) == 0) {
        return false;
    }
    copy_str(out, cap, tmp);
    return true;
}

static void path_basename(const char *path, char *out, size_t cap) {
    char tmp[SLDA_MAX_PATH];
    copy_str(tmp, sizeof(tmp), path);
    strip_trailing_seps(tmp);
    size_t n = strlen(tmp);
    size_t start = n;
    while (start > 0 && !is_sep(tmp[start - 1u])) {
        start--;
    }
    copy_str(out, cap, tmp + start);
}

bool core_dir_exists(const char *path) {
    if (!path || !*path) {
        return false;
    }
#ifdef _WIN32
    wchar_t *w = utf8_to_wide(path);
    if (!w) {
        return false;
    }
    DWORD attr = GetFileAttributesW(w);
    free(w);
    return (attr != INVALID_FILE_ATTRIBUTES) && (attr & FILE_ATTRIBUTE_DIRECTORY);
#else
    struct stat st;
    return stat(path, &st) == 0 && S_ISDIR(st.st_mode);
#endif
}

bool core_file_exists(const char *path) {
    if (!path || !*path) {
        return false;
    }
#ifdef _WIN32
    wchar_t *w = utf8_to_wide(path);
    if (!w) {
        return false;
    }
    DWORD attr = GetFileAttributesW(w);
    free(w);
    return (attr != INVALID_FILE_ATTRIBUTES) && !(attr & FILE_ATTRIBUTE_DIRECTORY);
#else
    struct stat st;
    return stat(path, &st) == 0 && S_ISREG(st.st_mode);
#endif
}

static bool mkdir_recursive(const char *dir) {
    if (!dir || !*dir) {
        return false;
    }
    if (core_dir_exists(dir)) {
        return true;
    }
    char parent[SLDA_MAX_PATH];
    if (path_parent(dir, parent, sizeof(parent))) {
        if (!core_dir_exists(parent)) {
            if (!mkdir_recursive(parent)) {
                return false;
            }
        }
    }
#ifdef _WIN32
    wchar_t *w = utf8_to_wide(dir);
    if (!w) {
        return false;
    }
    BOOL ok = CreateDirectoryW(w, NULL);
    DWORD err = GetLastError();
    free(w);
    return ok || err == ERROR_ALREADY_EXISTS;
#else
    if (mkdir(dir, 0755) == 0 || errno == EEXIST) {
        return true;
    }
    return false;
#endif
}

static void get_exe_dir(char *out, size_t cap) {
    out[0] = '\0';
#ifdef _WIN32
    wchar_t wbuf[SLDA_MAX_PATH];
    DWORD len = GetModuleFileNameW(NULL, wbuf, SLDA_MAX_PATH);
    if (len > 0 && len < SLDA_MAX_PATH) {
        char *u = wide_to_utf8(wbuf);
        if (u) {
            path_parent(u, out, cap);
            free(u);
        }
    }
#else
    char buf[SLDA_MAX_PATH];
    ssize_t n = readlink("/proc/self/exe", buf, sizeof(buf) - 1u);
    if (n > 0) {
        buf[n] = '\0';
        path_parent(buf, out, cap);
    }
#endif
}

static void get_cwd_dir(char *out, size_t cap) {
    out[0] = '\0';
#ifdef _WIN32
    wchar_t wbuf[SLDA_MAX_PATH];
    DWORD len = GetCurrentDirectoryW(SLDA_MAX_PATH, wbuf);
    if (len > 0 && len < SLDA_MAX_PATH) {
        char *u = wide_to_utf8(wbuf);
        if (u) {
            copy_str(out, cap, u);
            free(u);
        }
    }
#else
    if (!getcwd(out, cap)) {
        out[0] = '\0';
    }
#endif
}

static void get_env_utf8(const char *name, char *out, size_t cap) {
    out[0] = '\0';
#ifdef _WIN32
    wchar_t *wn = utf8_to_wide(name);
    if (!wn) {
        return;
    }
    wchar_t wbuf[SLDA_MAX_PATH];
    DWORD len = GetEnvironmentVariableW(wn, wbuf, SLDA_MAX_PATH);
    free(wn);
    if (len > 0 && len < SLDA_MAX_PATH) {
        char *u = wide_to_utf8(wbuf);
        if (u) {
            copy_str(out, cap, u);
            free(u);
        }
    }
#else
    const char *v = getenv(name);
    if (v) {
        copy_str(out, cap, v);
    }
#endif
}

typedef struct {
    char **items;
    size_t count;
    size_t cap;
} StrList;

static void sl_init(StrList *sl) {
    sl->items = NULL;
    sl->count = 0;
    sl->cap = 0;
}

static void sl_free(StrList *sl) {
    for (size_t i = 0; i < sl->count; i++) {
        free(sl->items[i]);
    }
    free(sl->items);
    sl->items = NULL;
    sl->count = 0;
    sl->cap = 0;
}

static void sl_push(StrList *sl, const char *s) {
    if (sl->count == sl->cap) {
        size_t ncap = sl->cap ? sl->cap * 2u : 16u;
        char **p = (char **)realloc(sl->items, ncap * sizeof(char *));
        if (!p) {
            return;
        }
        sl->items = p;
        sl->cap = ncap;
    }
    sl->items[sl->count++] = xstrdup(s);
}

static bool sl_contains_ci(const StrList *sl, const char *s) {
    for (size_t i = 0; i < sl->count; i++) {
        if (str_icmp(sl->items[i], s) == 0) {
            return true;
        }
    }
    return false;
}

static void list_dir_entries(const char *dir, bool want_dirs, StrList *out) {
    if (!dir || !*dir) {
        return;
    }
#ifdef _WIN32
    char pattern[SLDA_MAX_PATH];
    core_join_path(pattern, sizeof(pattern), dir, "*");
    wchar_t *wpat = utf8_to_wide(pattern);
    if (!wpat) {
        return;
    }
    WIN32_FIND_DATAW fd;
    HANDLE h = FindFirstFileW(wpat, &fd);
    free(wpat);
    if (h == INVALID_HANDLE_VALUE) {
        return;
    }
    do {
        if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) {
            continue;
        }
        bool is_dir = (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        if (is_dir == want_dirs) {
            char *name = wide_to_utf8(fd.cFileName);
            if (name) {
                sl_push(out, name);
                free(name);
            }
        }
    } while (FindNextFileW(h, &fd));
    FindClose(h);
#else
    DIR *dp = opendir(dir);
    if (!dp) {
        return;
    }
    struct dirent *ent;
    while ((ent = readdir(dp)) != NULL) {
        if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0) {
            continue;
        }
        char full[SLDA_MAX_PATH];
        core_join_path(full, sizeof(full), dir, ent->d_name);
        struct stat st;
        if (stat(full, &st) != 0) {
            continue;
        }
        bool is_dir = S_ISDIR(st.st_mode);
        bool is_reg = S_ISREG(st.st_mode);
        if ((want_dirs && is_dir) || (!want_dirs && is_reg)) {
            sl_push(out, ent->d_name);
        }
    }
    closedir(dp);
#endif
}

static int cmp_str_asc(const void *a, const void *b) {
    const char *sa = *(const char *const *)a;
    const char *sb = *(const char *const *)b;
    return strcmp(sa, sb);
}

static int cmp_scope_priority(const void *a, const void *b) {
    const char *sa = *(const char *const *)a;
    const char *sb = *(const char *const *)b;
    bool an = is_all_digits(sa);
    bool bn = is_all_digits(sb);
    if (an != bn) {
        return bn ? 1 : -1;
    }
    return strcmp(sa, sb);
}

char *core_read_file_utf8(const char *path, size_t *out_len) {
    if (out_len) {
        *out_len = 0;
    }
    if (!path || !*path) {
        return NULL;
    }
#ifdef _WIN32
    wchar_t *w = utf8_to_wide(path);
    if (!w) {
        return NULL;
    }
    HANDLE h = CreateFileW(w, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL,
                           OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    free(w);
    if (h == INVALID_HANDLE_VALUE) {
        return NULL;
    }
    LARGE_INTEGER li;
    if (!GetFileSizeEx(h, &li) || li.QuadPart < 0 || li.QuadPart > 8 * 1024 * 1024) {
        CloseHandle(h);
        return NULL;
    }
    size_t sz = (size_t)li.QuadPart;
    char *buf = (char *)malloc(sz + 1u);
    if (!buf) {
        CloseHandle(h);
        return NULL;
    }
    size_t pos = 0;
    while (pos < sz) {
        DWORD got = 0;
        DWORD want = (DWORD)((sz - pos) > 65536u ? 65536u : (sz - pos));
        if (!ReadFile(h, buf + pos, want, &got, NULL) || got == 0) {
            break;
        }
        pos += got;
    }
    CloseHandle(h);
    buf[pos] = '\0';
    if (out_len) {
        *out_len = pos;
    }
    return buf;
#else
    FILE *fp = fopen(path, "rb");
    if (!fp) {
        return NULL;
    }
    if (fseek(fp, 0, SEEK_END) != 0) {
        fclose(fp);
        return NULL;
    }
    long sz = ftell(fp);
    if (sz < 0 || sz > 8L * 1024L * 1024L) {
        fclose(fp);
        return NULL;
    }
    fseek(fp, 0, SEEK_SET);
    char *buf = (char *)malloc((size_t)sz + 1u);
    if (!buf) {
        fclose(fp);
        return NULL;
    }
    size_t got = (sz > 0) ? fread(buf, 1u, (size_t)sz, fp) : 0u;
    fclose(fp);
    buf[got] = '\0';
    if (out_len) {
        *out_len = got;
    }
    return buf;
#endif
}

static char *read_small_text(const char *path) {
    if (!core_file_exists(path)) {
        return NULL;
    }
    size_t len = 0;
    char *txt = core_read_file_utf8(path, &len);
    if (txt && len > 512u * 1024u) {
        free(txt);
        return NULL;
    }
    return txt;
}

static uint32_t g_tmp_seq = 0;

bool core_atomic_write_bytes(const char *path, const uint8_t *bytes, size_t len) {
    if (!path || !*path) {
        return false;
    }
    char parent[SLDA_MAX_PATH];
    if (path_parent(path, parent, sizeof(parent))) {
        if (!mkdir_recursive(parent)) {
            return false;
        }
    }
    char tmp_path[SLDA_MAX_PATH];
    char seq_buf[32];
    core_fmt_i64((int64_t)(++g_tmp_seq), seq_buf, sizeof(seq_buf));
    copy_str(tmp_path, sizeof(tmp_path), path);
    append_str(tmp_path, sizeof(tmp_path), ".tmp-");
    append_str(tmp_path, sizeof(tmp_path), seq_buf);

#ifdef _WIN32
    wchar_t *wtmp = utf8_to_wide(tmp_path);
    wchar_t *wdst = utf8_to_wide(path);
    if (!wtmp || !wdst) {
        free(wtmp);
        free(wdst);
        return false;
    }
    HANDLE h = CreateFileW(wtmp, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS,
                           FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE) {
        free(wtmp);
        free(wdst);
        return false;
    }
    bool ok = true;
    size_t pos = 0;
    while (pos < len) {
        DWORD put = 0;
        DWORD want = (DWORD)((len - pos) > 65536u ? 65536u : (len - pos));
        if (!WriteFile(h, bytes + pos, want, &put, NULL) || put == 0) {
            ok = false;
            break;
        }
        pos += put;
    }
    if (ok) {
        FlushFileBuffers(h);
    }
    CloseHandle(h);
    if (ok) {
        ok = MoveFileExW(wtmp, wdst, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
    }
    if (!ok) {
        DeleteFileW(wtmp);
    }
    free(wtmp);
    free(wdst);
    return ok;
#else
    FILE *fp = fopen(tmp_path, "wb");
    if (!fp) {
        return false;
    }
    bool ok = (len == 0) || (fwrite(bytes, 1u, len, fp) == len);
    if (ok) {
        fflush(fp);
        fsync(fileno(fp));
    }
    if (fclose(fp) != 0) {
        ok = false;
    }
    if (ok) {
        ok = (rename(tmp_path, path) == 0);
    }
    if (!ok) {
        unlink(tmp_path);
    }
    return ok;
#endif
}

static bool copy_file_raw(const char *src, const char *dst) {
    size_t len = 0;
    char *data = core_read_file_utf8(src, &len);
    if (!data) {
        return false;
    }
    bool ok = core_atomic_write_bytes(dst, (const uint8_t *)data, len);
    free(data);
    return ok;
}

/* ---- Metadata constants & decompression ---- */

const char *core_file_rel_path(FileId fid) {
    switch (fid) {
    case FILE_SLDATA: return "SLDataAPI/config.yml";
    case FILE_ECHO:   return "EchoExpress/config.yml";
    case FILE_HITINF: return "HitINF/config.yml";
    case FILE_APIKEY: return "SLDataAPI/apikey.config";
    default:          return "";
    }
}

const char *core_file_id_name(FileId fid) {
    switch (fid) {
    case FILE_SLDATA: return "sldata";
    case FILE_ECHO:   return "echo";
    case FILE_HITINF: return "hitinf";
    case FILE_APIKEY: return "apikey";
    default:          return "";
    }
}

const char *core_pick_str(UiLang lang, const char *zh, const char *en) {
    if (lang == LANG_EN) {
        return (en && en[0]) ? en : (zh ? zh : "");
    }
    return (zh && zh[0]) ? zh : (en ? en : "");
}

const char *core_lang_code(UiLang lang) {
    return (lang == LANG_EN) ? "en" : "zh-CN";
}

bool core_parse_lang_code(const char *s, UiLang *out) {
    if (!s || !*s) {
        return false;
    }
    while (*s == ' ' || *s == '\t' || *s == '\r' || *s == '\n') {
        s++;
    }
    if (starts_with_ci(s, "en")) {
        if (out) *out = LANG_EN;
        return true;
    }
    if (starts_with_ci(s, "zh")) {
        if (out) *out = LANG_ZH;
        return true;
    }
    return false;
}

UiLang core_detect_system_lang(void) {
#ifdef _WIN32
    LANGID lid = GetUserDefaultUILanguage();
    return (PRIMARYLANGID(lid) == LANG_CHINESE) ? LANG_ZH : LANG_EN;
#else
    static const char *const vars[3] = { "LC_ALL", "LC_MESSAGES", "LANG" };
    for (int i = 0; i < 3; i++) {
        const char *v = getenv(vars[i]);
        if (v && v[0]) {
            return contains_ci(v, "zh") ? LANG_ZH : LANG_EN;
        }
    }
    return LANG_EN;
#endif
}

UiLang core_detect_lang(const Workspace *ws) {
    if (ws && ws->sldata_raw_lang[0]) {
        UiLang parsed = LANG_ZH;
        if (core_parse_lang_code(ws->sldata_raw_lang, &parsed)) {
            return parsed;
        }
    }
    return core_detect_system_lang();
}

const char *core_section_title(const SectionMeta *s, UiLang lang) {
    return s ? core_pick_str(lang, s->title, s->title_en) : "";
}

const char *core_field_label(const FieldMeta *f, UiLang lang) {
    return f ? core_pick_str(lang, f->label, f->label_en) : "";
}

const char *core_field_desc(const FieldMeta *f, UiLang lang) {
    return f ? core_pick_str(lang, f->desc, f->desc_en) : "";
}

const char *core_field_placeholder(const FieldMeta *f, UiLang lang) {
    return f ? core_pick_str(lang, f->placeholder, f->placeholder_en) : "";
}

const char *core_module_desc(const ModuleMeta *m, UiLang lang) {
    return m ? core_pick_str(lang, m->desc, m->desc_en) : "";
}

const char *core_module_config_path(const ModuleMeta *m, UiLang lang) {
    return m ? core_pick_str(lang, m->config_path, m->config_path_en) : "";
}

const char *core_acl_category(const AclMeta *a, UiLang lang) {
    return a ? core_pick_str(lang, a->category, a->category_en) : "";
}

const char *core_acl_label(const AclMeta *a, UiLang lang) {
    return a ? core_pick_str(lang, a->label, a->label_en) : "";
}

const char *core_acl_desc(const AclMeta *a, UiLang lang) {
    return a ? core_pick_str(lang, a->desc, a->desc_en) : "";
}

const char *core_route_category(const RouteMeta *r, UiLang lang) {
    return r ? core_pick_str(lang, r->category, r->category_en) : "";
}

const char *core_route_label(const RouteMeta *r, UiLang lang) {
    return r ? core_pick_str(lang, r->label, r->label_en) : "";
}

const char *core_route_desc(const RouteMeta *r, UiLang lang) {
    return r ? core_pick_str(lang, r->desc, r->desc_en) : "";
}

const char *core_route_auth_note(const RouteMeta *r, UiLang lang) {
    return r ? core_pick_str(lang, r->auth_note, r->auth_note_en) : "";
}

const char *core_duty_label_lang(uint8_t perm, UiLang lang) {
    if (lang == LANG_EN) {
        switch (perm) {
        case DUTY_READ:       return "Read-Only";
        case DUTY_READ_WRITE: return "Read/Write";
        default:              return "Disabled";
        }
    }
    switch (perm) {
    case DUTY_READ:       return "只读";
    case DUTY_READ_WRITE: return "读写";
    default:              return "禁用";
    }
}

const char *core_duty_label(uint8_t perm) {
    return core_duty_label_lang(perm, LANG_ZH);
}

const char *core_duty_yaml(uint8_t perm) {
    switch (perm) {
    case DUTY_READ:       return "{ read: true, write: false }";
    case DUTY_READ_WRITE: return "true";
    default:              return "false";
    }
}

static bool read_u8(const uint8_t *buf, size_t len, size_t *pos, uint8_t *out) {
    if (*pos + 1u > len) {
        return false;
    }
    *out = buf[(*pos)++];
    return true;
}

static bool read_u16(const uint8_t *buf, size_t len, size_t *pos, uint16_t *out) {
    if (*pos + 2u > len) {
        return false;
    }
    *out = (uint16_t)buf[*pos] | ((uint16_t)buf[*pos + 1u] << 8);
    *pos += 2u;
    return true;
}

static bool read_i64(const uint8_t *buf, size_t len, size_t *pos, int64_t *out) {
    if (*pos + 8u > len) {
        return false;
    }
    uint64_t v = 0;
    for (int i = 0; i < 8; i++) {
        v |= ((uint64_t)buf[*pos + (size_t)i]) << (i * 8);
    }
    *pos += 8u;
    memcpy(out, &v, sizeof(v));
    return true;
}

static bool read_cstr(const uint8_t *buf, size_t len, size_t *pos, const char **out) {
    if (*pos >= len) {
        return false;
    }
    const char *start = (const char *)(buf + *pos);
    const void *nul = memchr(start, '\0', len - *pos);
    if (!nul) {
        return false;
    }
    *out = start;
    *pos = (size_t)((const uint8_t *)nul - buf) + 1u;
    return true;
}

void core_meta_free(MetadataStore *meta) {
    free(meta->sections);
    free(meta->fields);
    free(meta->modules);
    free(meta->acls);
    free(meta->routes);
    free(meta->blob);
    memset(meta, 0, sizeof(*meta));
}

bool core_meta_load(MetadataStore *meta) {
    memset(meta, 0, sizeof(*meta));
    meta->blob = (uint8_t *)malloc(METADATA_RAW_SIZE);
    if (!meta->blob) {
        return false;
    }
    size_t got = lzss_decompress(METADATA_COMPRESSED, METADATA_COMPRESSED_SIZE,
                                 meta->blob, METADATA_RAW_SIZE);
    if (got != METADATA_RAW_SIZE) {
        core_meta_free(meta);
        return false;
    }
    meta->blob_len = got;
    size_t pos = 0;
    const uint8_t *b = meta->blob;

    if (!read_u16(b, got, &pos, &meta->field_count) ||
        !read_u16(b, got, &pos, &meta->module_count) ||
        !read_u16(b, got, &pos, &meta->acl_count) ||
        !read_u16(b, got, &pos, &meta->route_count) ||
        !read_u16(b, got, &pos, &meta->section_count)) {
        core_meta_free(meta);
        return false;
    }

    meta->sections = (SectionMeta *)calloc(meta->section_count, sizeof(SectionMeta));
    meta->fields = (FieldMeta *)calloc(meta->field_count, sizeof(FieldMeta));
    meta->modules = (ModuleMeta *)calloc(meta->module_count, sizeof(ModuleMeta));
    meta->acls = (AclMeta *)calloc(meta->acl_count, sizeof(AclMeta));
    meta->routes = (RouteMeta *)calloc(meta->route_count, sizeof(RouteMeta));
    if (!meta->sections || !meta->fields || !meta->modules || !meta->acls || !meta->routes) {
        core_meta_free(meta);
        return false;
    }

    for (uint16_t i = 0; i < meta->section_count; i++) {
        SectionMeta *s = &meta->sections[i];
        if (!read_u8(b, got, &pos, &s->file_idx) ||
            !read_cstr(b, got, &pos, &s->title) ||
            !read_cstr(b, got, &pos, &s->module_id)) {
            core_meta_free(meta);
            return false;
        }
    }

    for (uint16_t i = 0; i < meta->field_count; i++) {
        FieldMeta *f = &meta->fields[i];
        if (!read_u8(b, got, &pos, &f->file_idx) ||
            !read_u8(b, got, &pos, &f->section_idx) ||
            !read_u8(b, got, &pos, &f->field_type) ||
            !read_u8(b, got, &pos, &f->flags) ||
            !read_i64(b, got, &pos, &f->min_val) ||
            !read_i64(b, got, &pos, &f->max_val) ||
            !read_u8(b, got, &pos, &f->opt_count) ||
            f->opt_count > SLDA_MAX_OPTIONS ||
            !read_cstr(b, got, &pos, &f->key) ||
            !read_cstr(b, got, &pos, &f->default_val) ||
            !read_cstr(b, got, &pos, &f->label) ||
            !read_cstr(b, got, &pos, &f->desc) ||
            !read_cstr(b, got, &pos, &f->placeholder) ||
            !read_cstr(b, got, &pos, &f->module_id)) {
            core_meta_free(meta);
            return false;
        }
        for (uint8_t o = 0; o < f->opt_count; o++) {
            if (!read_cstr(b, got, &pos, &f->options[o])) {
                core_meta_free(meta);
                return false;
            }
        }
    }

    for (uint16_t i = 0; i < meta->module_count; i++) {
        ModuleMeta *m = &meta->modules[i];
        if (!read_u8(b, got, &pos, &m->is_submodule) ||
            !read_cstr(b, got, &pos, &m->id) ||
            !read_cstr(b, got, &pos, &m->name) ||
            !read_cstr(b, got, &pos, &m->short_name) ||
            !read_cstr(b, got, &pos, &m->asset_prefix) ||
            !read_cstr(b, got, &pos, &m->repo) ||
            !read_cstr(b, got, &pos, &m->config_path) ||
            !read_cstr(b, got, &pos, &m->desc)) {
            core_meta_free(meta);
            return false;
        }
    }

    for (uint16_t i = 0; i < meta->acl_count; i++) {
        AclMeta *a = &meta->acls[i];
        if (!read_u8(b, got, &pos, &a->default_enabled) ||
            !read_u8(b, got, &pos, &a->default_duty) ||
            !read_u8(b, got, &pos, &a->danger) ||
            !read_cstr(b, got, &pos, &a->key) ||
            !read_cstr(b, got, &pos, &a->category) ||
            !read_cstr(b, got, &pos, &a->label) ||
            !read_cstr(b, got, &pos, &a->desc)) {
            core_meta_free(meta);
            return false;
        }
    }

    for (uint16_t i = 0; i < meta->route_count; i++) {
        RouteMeta *r = &meta->routes[i];
        uint8_t aidx = 0, tfile = 0;
        if (!read_u8(b, got, &pos, &r->danger) ||
            !read_u8(b, got, &pos, &aidx) ||
            !read_u8(b, got, &pos, &tfile) ||
            !read_cstr(b, got, &pos, &r->id) ||
            !read_cstr(b, got, &pos, &r->method) ||
            !read_cstr(b, got, &pos, &r->path) ||
            !read_cstr(b, got, &pos, &r->module_id) ||
            !read_cstr(b, got, &pos, &r->category) ||
            !read_cstr(b, got, &pos, &r->label) ||
            !read_cstr(b, got, &pos, &r->desc) ||
            !read_cstr(b, got, &pos, &r->auth_note) ||
            !read_cstr(b, got, &pos, &r->toggle_key)) {
            core_meta_free(meta);
            return false;
        }
        r->acl_idx = (int8_t)aidx;
        r->toggle_file_idx = (int8_t)tfile;
    }

    /* Pass 2: English strings clustered at end of stream */
    for (uint16_t i = 0; i < meta->section_count; i++) {
        if (!read_cstr(b, got, &pos, &meta->sections[i].title_en)) {
            core_meta_free(meta);
            return false;
        }
    }

    for (uint16_t i = 0; i < meta->field_count; i++) {
        FieldMeta *f = &meta->fields[i];
        if (!read_cstr(b, got, &pos, &f->label_en) ||
            !read_cstr(b, got, &pos, &f->desc_en) ||
            !read_cstr(b, got, &pos, &f->placeholder_en)) {
            core_meta_free(meta);
            return false;
        }
    }

    for (uint16_t i = 0; i < meta->module_count; i++) {
        ModuleMeta *m = &meta->modules[i];
        if (!read_cstr(b, got, &pos, &m->config_path_en) ||
            !read_cstr(b, got, &pos, &m->desc_en)) {
            core_meta_free(meta);
            return false;
        }
    }

    for (uint16_t i = 0; i < meta->acl_count; i++) {
        AclMeta *a = &meta->acls[i];
        if (!read_cstr(b, got, &pos, &a->category_en) ||
            !read_cstr(b, got, &pos, &a->label_en) ||
            !read_cstr(b, got, &pos, &a->desc_en)) {
            core_meta_free(meta);
            return false;
        }
    }

    for (uint16_t i = 0; i < meta->route_count; i++) {
        RouteMeta *r = &meta->routes[i];
        if (!read_cstr(b, got, &pos, &r->category_en) ||
            !read_cstr(b, got, &pos, &r->label_en) ||
            !read_cstr(b, got, &pos, &r->desc_en) ||
            !read_cstr(b, got, &pos, &r->auth_note_en)) {
            core_meta_free(meta);
            return false;
        }
    }

    if (pos != got) {
        core_meta_free(meta);
        return false;
    }
    return true;
}

/* ---- Directory & read-only game version detection ---- */

static const char *const VERSION_MARKERS[3] = {
    "labapi_version.txt", "version.txt", ".labapi-version"
};

static bool is_labapi_root_dir(const char *dir) {
    char p[SLDA_MAX_PATH];
    core_join_path(p, sizeof(p), dir, "plugins");
    if (core_dir_exists(p)) {
        return true;
    }
    core_join_path(p, sizeof(p), dir, "configs");
    if (core_dir_exists(p)) {
        return true;
    }
    for (int i = 0; i < 3; i++) {
        core_join_path(p, sizeof(p), dir, VERSION_MARKERS[i]);
        if (core_file_exists(p)) {
            return true;
        }
    }
    return false;
}

static bool looks_like_labapi(const char *dir) {
    if (!core_dir_exists(dir)) {
        return false;
    }
    char name[256];
    path_basename(dir, name, sizeof(name));
    return str_icmp(name, "LabAPI") == 0 || is_labapi_root_dir(dir);
}

static bool locate_labapi(const char *input, char *out_root, size_t root_cap,
                          char *out_scope, size_t scope_cap) {
    out_root[0] = '\0';
    out_scope[0] = '\0';
    if (!input || !*input) {
        return false;
    }
    char start[SLDA_MAX_PATH];
    copy_str(start, sizeof(start), input);
    strip_trailing_seps(start);
    if (core_file_exists(start)) {
        char par[SLDA_MAX_PATH];
        if (!path_parent(start, par, sizeof(par))) {
            return false;
        }
        copy_str(start, sizeof(start), par);
    }
    if (!core_dir_exists(start)) {
        return false;
    }

    char chain[32][SLDA_MAX_PATH];
    int depth = 0;
    copy_str(chain[depth++], SLDA_MAX_PATH, start);
    while (depth < 32) {
        if (!path_parent(chain[depth - 1], chain[depth], SLDA_MAX_PATH)) {
            break;
        }
        depth++;
    }

    for (int idx = 0; idx < depth; idx++) {
        if (looks_like_labapi(chain[idx])) {
            copy_str(out_root, root_cap, chain[idx]);
            if (idx >= 2) {
                char cont[256];
                path_basename(chain[idx - 1], cont, sizeof(cont));
                if (str_icmp(cont, "configs") == 0 || str_icmp(cont, "plugins") == 0) {
                    path_basename(chain[idx - 2], out_scope, scope_cap);
                }
            }
            return true;
        }
        if (idx == 0) {
            char cand[SLDA_MAX_PATH];
            core_join_path(cand, sizeof(cand), chain[0], "LabAPI");
            if (looks_like_labapi(cand)) {
                copy_str(out_root, root_cap, cand);
                return true;
            }
            core_join_path(cand, sizeof(cand), chain[0], "SCP Secret Laboratory");
            char cand2[SLDA_MAX_PATH];
            core_join_path(cand2, sizeof(cand2), cand, "LabAPI");
            if (looks_like_labapi(cand2)) {
                copy_str(out_root, root_cap, cand2);
                return true;
            }
        }
    }
    return false;
}

static bool is_core_dll_name(const char *name) {
    if (!ends_with_ci(name, ".dll") || !starts_with_ci(name, "sldataapi")) {
        return false;
    }
    if (starts_with_ci(name, "sldataapi.module")) {
        return false;
    }
    const char *rest = name + 9;
    return str_icmp(rest, ".dll") == 0 || rest[0] == '-' || rest[0] == '_';
}

static bool scope_has_core_dll(const char *plugins_scope_dir) {
    char sub[SLDA_MAX_PATH];
    core_join_path(sub, sizeof(sub), plugins_scope_dir, "modules");
    const char *dirs[2] = { plugins_scope_dir, sub };
    for (int d = 0; d < 2; d++) {
        StrList files;
        sl_init(&files);
        list_dir_entries(dirs[d], false, &files);
        bool found = false;
        for (size_t i = 0; i < files.count; i++) {
            if (is_core_dll_name(files.items[i])) {
                found = true;
                break;
            }
        }
        sl_free(&files);
        if (found) {
            return true;
        }
    }
    return false;
}

static void list_scope_dirs(const char *base, StrList *out) {
    StrList all;
    sl_init(&all);
    list_dir_entries(base, true, &all);
    for (size_t i = 0; i < all.count; i++) {
        if (str_icmp(all.items[i], "global") != 0 && str_icmp(all.items[i], "modules") != 0) {
            sl_push(out, all.items[i]);
        }
    }
    sl_free(&all);
    if (out->count > 1) {
        qsort(out->items, out->count, sizeof(char *), cmp_scope_priority);
    }
}

static void choose_server_scope(const char *root, char *out, size_t cap) {
    char plugins[SLDA_MAX_PATH], configs[SLDA_MAX_PATH];
    core_join_path(plugins, sizeof(plugins), root, "plugins");
    core_join_path(configs, sizeof(configs), root, "configs");

    StrList pscopes;
    sl_init(&pscopes);
    list_scope_dirs(plugins, &pscopes);
    for (size_t i = 0; i < pscopes.count; i++) {
        char sp[SLDA_MAX_PATH];
        core_join_path(sp, sizeof(sp), plugins, pscopes.items[i]);
        if (scope_has_core_dll(sp)) {
            copy_str(out, cap, pscopes.items[i]);
            sl_free(&pscopes);
            return;
        }
    }

    StrList cscopes;
    sl_init(&cscopes);
    list_scope_dirs(configs, &cscopes);
    for (size_t i = 0; i < pscopes.count; i++) {
        if (!sl_contains_ci(&cscopes, pscopes.items[i])) {
            sl_push(&cscopes, pscopes.items[i]);
        }
    }
    sl_free(&pscopes);
    if (cscopes.count > 1) {
        qsort(cscopes.items, cscopes.count, sizeof(char *), cmp_scope_priority);
    }
    for (size_t i = 0; i < cscopes.count; i++) {
        char sc[SLDA_MAX_PATH], sld[SLDA_MAX_PATH];
        core_join_path(sc, sizeof(sc), configs, cscopes.items[i]);
        core_join_path(sld, sizeof(sld), sc, "SLDataAPI");
        if (core_dir_exists(sld)) {
            copy_str(out, cap, cscopes.items[i]);
            sl_free(&cscopes);
            return;
        }
    }
    sl_free(&cscopes);
    copy_str(out, cap, "global");
}

/* Returns: 1 = 15.0, 0 = 14.x, -1 = unknown */
static int classify_version_token(const char *text) {
    bool is_15 = contains_ci(text, "15.0") || contains_ci(text, "sl15") ||
                 contains_ci(text, "15x") || contains_ci(text, "15.x") ||
                 contains_ci(text, "labapi2") || contains_ci(text, "labapi-2") ||
                 contains_ci(text, "labapi 2");
    bool is_14 = contains_ci(text, "14.") || contains_ci(text, "14x") ||
                 contains_ci(text, "14.x") || contains_ci(text, "sl14") ||
                 contains_ci(text, "labapi1") || contains_ci(text, "labapi-1") ||
                 contains_ci(text, "labapi 1");
    if (is_15 && !is_14) {
        return 1;
    }
    if (is_14 && !is_15) {
        return 0;
    }
    return -1;
}


static void detect_game_version(DetectedEnv *env) {
    /* 1. Explicit version marker files */
    const char *marker_dirs[3] = {
        env->labapi_root, env->configs_dir, env->configs_fallback_dir
    };
    for (int d = 0; d < 3; d++) {
        if (!marker_dirs[d][0]) {
            continue;
        }
        for (int m = 0; m < 3; m++) {
            char p[SLDA_MAX_PATH];
            core_join_path(p, sizeof(p), marker_dirs[d], VERSION_MARKERS[m]);
            char *txt = read_small_text(p);
            if (txt) {
                int cls = classify_version_token(txt);
                free(txt);
                if (cls >= 0) {
                    env->is_15 = (cls == 1);
                    env->ver_reason_kind = VER_REASON_MARKER_FILE;
                    copy_str(env->ver_reason_detail, sizeof(env->ver_reason_detail), VERSION_MARKERS[m]);
                    return;
                }
            }
        }
    }

    /* 2. DLL filename clues */
    char pmod[SLDA_MAX_PATH], fmod[SLDA_MAX_PATH];
    core_join_path(pmod, sizeof(pmod), env->plugins_dir, "modules");
    fmod[0] = '\0';
    if (env->plugins_fallback_dir[0]) {
        core_join_path(fmod, sizeof(fmod), env->plugins_fallback_dir, "modules");
    }
    const char *pdirs[4] = { env->plugins_dir, pmod, env->plugins_fallback_dir, fmod };
    char saw15[256] = { 0 }, saw14[256] = { 0 };
    for (int d = 0; d < 4; d++) {
        if (!pdirs[d][0]) {
            continue;
        }
        StrList files;
        sl_init(&files);
        list_dir_entries(pdirs[d], false, &files);
        if (files.count > 1) {
            qsort(files.items, files.count, sizeof(char *), cmp_str_asc);
        }
        for (size_t i = 0; i < files.count; i++) {
            if (!ends_with_ci(files.items[i], ".dll")) {
                continue;
            }
            int cls = classify_version_token(files.items[i]);
            if (cls == 1 && !saw15[0]) {
                copy_str(saw15, sizeof(saw15), files.items[i]);
            } else if (cls == 0 && !saw14[0]) {
                copy_str(saw14, sizeof(saw14), files.items[i]);
            }
        }
        sl_free(&files);
    }
    if (saw14[0] && !saw15[0]) {
        env->is_15 = false;
        env->ver_reason_kind = VER_REASON_DLL_NAME;
        copy_str(env->ver_reason_detail, sizeof(env->ver_reason_detail), saw14);
        return;
    }
    if (saw15[0]) {
        env->is_15 = true;
        env->ver_reason_kind = VER_REASON_DLL_NAME;
        copy_str(env->ver_reason_detail, sizeof(env->ver_reason_detail), saw15);
        return;
    }

    /* 3. Config file clues */
    const char *cdirs[2] = { env->configs_dir, env->configs_fallback_dir };
    const char *rels[2] = { "SLDataAPI/config.yml", "HitINF/config.yml" };
    for (int d = 0; d < 2; d++) {
        if (!cdirs[d][0]) {
            continue;
        }
        for (int r = 0; r < 2; r++) {
            char p[SLDA_MAX_PATH];
            core_join_path(p, sizeof(p), cdirs[d], rels[r]);
            char *txt = read_small_text(p);
            if (!txt) {
                continue;
            }
            if (contains_ci(txt, "scp:sl 14") || contains_ci(txt, "sl14") ||
                contains_ci(txt, "labapi 1.") || contains_ci(txt, "labapi1") ||
                contains_ci(txt, "14.x")) {
                free(txt);
                env->is_15 = false;
                env->ver_reason_kind = VER_REASON_CONFIG_FILE;
                copy_str(env->ver_reason_detail, sizeof(env->ver_reason_detail), rels[r]);
                return;
            }
            if (contains_ci(txt, "hitbox_fine_use_hitreg_event") ||
                contains_ci(txt, "fine_event_pair_window_ms") ||
                contains_ci(txt, "labapi 2.") || contains_ci(txt, "scp:sl 15")) {
                free(txt);
                env->is_15 = true;
                env->ver_reason_kind = VER_REASON_CONFIG_FILE;
                copy_str(env->ver_reason_detail, sizeof(env->ver_reason_detail), rels[r]);
                return;
            }
            free(txt);
        }
    }

    env->is_15 = true;
    env->ver_reason_kind = VER_REASON_DEFAULT_15;
    env->ver_reason_detail[0] = '\0';
}

void core_env_localize(DetectedEnv *env, UiLang lang) {
    bool en = (lang == LANG_EN);
    if (env->demo_mode) {
        copy_str(env->scope_label, sizeof(env->scope_label),
                 en ? "Scope: Demo Mode" : "作用域: 演示模式");
        switch (env->detect_source) {
        case DETECT_SRC_DEMO_FORCED:
            copy_str(env->detect_note, sizeof(env->detect_note),
                     en ? "Demo mode forced; all 9 modules are simulated in memory (no disk writes)."
                        : "已强制启用演示模式，伪加载全部 9 个模块（不会向磁盘写入文件）。");
            break;
        case DETECT_SRC_DEMO_MISSING_CUSTOM:
            copy_str(env->detect_note, sizeof(env->detect_note),
                     en ? "No valid LabAPI layout found in the specified directory; switched to demo mode."
                        : "指定目录中未检测到有效的 LabAPI 结构，已进入演示模式。");
            break;
        default:
            copy_str(env->detect_note, sizeof(env->detect_note),
                     en ? "No local server directory detected; demo mode enabled (changes stay in memory only)."
                        : "未检测到本地服目录，已启用演示模式（修改仅保留在内存中，不会写入磁盘）。");
            break;
        }
        return;
    }

    bool is_global = (str_icmp(env->server_scope, "global") == 0);
    if (!is_global) {
        copy_str(env->scope_label, sizeof(env->scope_label), en ? "Scope: " : "作用域: ");
        append_str(env->scope_label, sizeof(env->scope_label), env->server_scope);
        append_str(env->scope_label, sizeof(env->scope_label),
                   en ? " (fallback global)" : " (回退 global)");
    } else {
        copy_str(env->scope_label, sizeof(env->scope_label),
                 en ? "Scope: global" : "作用域: global");
    }

    const char *prefix = "";
    switch (env->detect_source) {
    case DETECT_SRC_CUSTOM_DIR:
        prefix = en ? "Located local LabAPI from specified path" : "已从指定目录定位本地 LabAPI 环境";
        break;
    case DETECT_SRC_EXE_DIR:
        prefix = en ? "Located local LabAPI from executable directory" : "已根据程序所在目录定位本地 LabAPI 环境";
        break;
    case DETECT_SRC_CWD_DIR:
        prefix = en ? "Located local LabAPI from working directory" : "已根据当前工作目录定位本地 LabAPI 环境";
        break;
    default:
        prefix = en ? "Auto-detected local LabAPI directory" : "已自动探测到本地 LabAPI 目录";
        break;
    }

    const char *rprefix = "";
    switch (env->ver_reason_kind) {
    case VER_REASON_MARKER_FILE:
        rprefix = en ? "marker file " : "版本标记文件 ";
        break;
    case VER_REASON_DLL_NAME:
        rprefix = en ? "plugin DLL " : "插件文件名 ";
        break;
    case VER_REASON_CONFIG_FILE:
        rprefix = en ? "config hint " : "配置文件特征 ";
        break;
    default:
        rprefix = en ? "no 14.x marker found, defaulting to 15.0 (LabAPI 2.0)"
                     : "未发现 14.x 线索，默认按 15.0 (LabAPI 2.0) 处理";
        break;
    }

    copy_str(env->detect_note, sizeof(env->detect_note), prefix);
    append_str(env->detect_note, sizeof(env->detect_note), en ? ": " : "：");
    append_str(env->detect_note, sizeof(env->detect_note), env->labapi_root);
    append_str(env->detect_note, sizeof(env->detect_note), en ? ", " : "，");
    append_str(env->detect_note, sizeof(env->detect_note), env->scope_label);
    append_str(env->detect_note, sizeof(env->detect_note), en ? ", version " : "，版本 ");
    append_str(env->detect_note, sizeof(env->detect_note), env->game_version);
    append_str(env->detect_note, sizeof(env->detect_note), en ? " (basis: " : "（依据：");
    append_str(env->detect_note, sizeof(env->detect_note), rprefix);
    if (env->ver_reason_detail[0]) {
        append_str(env->detect_note, sizeof(env->detect_note), env->ver_reason_detail);
    }
    append_str(env->detect_note, sizeof(env->detect_note), en ? ")" : "）");
}

static void build_env(const char *root, const char *explicit_scope,
                      uint8_t detect_source, DetectedEnv *out) {
    memset(out, 0, sizeof(*out));
    copy_str(out->labapi_root, sizeof(out->labapi_root), root);
    if (explicit_scope && explicit_scope[0]) {
        copy_str(out->server_scope, sizeof(out->server_scope), explicit_scope);
    } else {
        choose_server_scope(root, out->server_scope, sizeof(out->server_scope));
    }

    char pbase[SLDA_MAX_PATH], cbase[SLDA_MAX_PATH];
    core_join_path(pbase, sizeof(pbase), root, "plugins");
    core_join_path(cbase, sizeof(cbase), root, "configs");
    core_join_path(out->plugins_dir, sizeof(out->plugins_dir), pbase, out->server_scope);
    core_join_path(out->configs_dir, sizeof(out->configs_dir), cbase, out->server_scope);

    bool is_global = (str_icmp(out->server_scope, "global") == 0);
    if (!is_global) {
        core_join_path(out->plugins_fallback_dir, sizeof(out->plugins_fallback_dir), pbase, "global");
        core_join_path(out->configs_fallback_dir, sizeof(out->configs_fallback_dir), cbase, "global");
    }

    detect_game_version(out);
    copy_str(out->game_version, sizeof(out->game_version),
             out->is_15 ? SLDA_VERSION_15_LABEL : SLDA_VERSION_14_LABEL);
    out->local_found = true;
    out->demo_mode = false;
    out->detect_source = detect_source;
    core_env_localize(out, LANG_ZH);
}

static void init_demo_env(DetectedEnv *out, uint8_t detect_source) {
    memset(out, 0, sizeof(*out));
    copy_str(out->server_scope, sizeof(out->server_scope), "demo");
    copy_str(out->game_version, sizeof(out->game_version), SLDA_VERSION_15_LABEL);
    out->is_15 = true;
    out->local_found = false;
    out->demo_mode = true;
    out->detect_source = detect_source;
    core_env_localize(out, LANG_ZH);
}

void core_detect_env(const char *custom_dir, bool force_demo, DetectedEnv *out) {
    if (force_demo) {
        init_demo_env(out, DETECT_SRC_DEMO_FORCED);
        return;
    }

    char root[SLDA_MAX_PATH], scope[128];
    if (custom_dir && custom_dir[0]) {
        if (locate_labapi(custom_dir, root, sizeof(root), scope, sizeof(scope))) {
            build_env(root, scope, DETECT_SRC_CUSTOM_DIR, out);
            return;
        }
        init_demo_env(out, DETECT_SRC_DEMO_MISSING_CUSTOM);
        return;
    }

    char exe_dir[SLDA_MAX_PATH], cwd_dir[SLDA_MAX_PATH];
    get_exe_dir(exe_dir, sizeof(exe_dir));
    if (exe_dir[0] && locate_labapi(exe_dir, root, sizeof(root), scope, sizeof(scope))) {
        build_env(root, scope, DETECT_SRC_EXE_DIR, out);
        return;
    }

    get_cwd_dir(cwd_dir, sizeof(cwd_dir));
    if (cwd_dir[0] && locate_labapi(cwd_dir, root, sizeof(root), scope, sizeof(scope))) {
        build_env(root, scope, DETECT_SRC_CWD_DIR, out);
        return;
    }

#ifdef _WIN32
    char appdata[SLDA_MAX_PATH];
    get_env_utf8("APPDATA", appdata, sizeof(appdata));
    if (appdata[0]) {
        char cand[SLDA_MAX_PATH];
        core_join_path(cand, sizeof(cand), appdata, "SCP Secret Laboratory\\LabAPI");
        if (locate_labapi(cand, root, sizeof(root), scope, sizeof(scope))) {
            build_env(root, scope, DETECT_SRC_AUTO_LOCAL, out);
            return;
        }
    }
#else
    char home[SLDA_MAX_PATH];
    get_env_utf8("HOME", home, sizeof(home));
    if (home[0]) {
        char cand[SLDA_MAX_PATH];
        core_join_path(cand, sizeof(cand), home, ".config/SCP Secret Laboratory/LabAPI");
        if (locate_labapi(cand, root, sizeof(root), scope, sizeof(scope))) {
            build_env(root, scope, DETECT_SRC_AUTO_LOCAL, out);
            return;
        }
        core_join_path(cand, sizeof(cand), home, ".local/share/SCP Secret Laboratory/LabAPI");
        if (locate_labapi(cand, root, sizeof(root), scope, sizeof(scope))) {
            build_env(root, scope, DETECT_SRC_AUTO_LOCAL, out);
            return;
        }
    }
#endif

    init_demo_env(out, DETECT_SRC_DEMO_AUTO_MISSING);
}

static void extract_version_hint(const char *file_name, char *out, size_t cap) {
    if (contains_ci(file_name, "15.0") || contains_ci(file_name, "sl15") ||
        contains_ci(file_name, "labapi2")) {
        copy_str(out, cap, "15.0");
    } else if (contains_ci(file_name, "14.x") || contains_ci(file_name, "14.") ||
               contains_ci(file_name, "sl14") || contains_ci(file_name, "labapi1")) {
        copy_str(out, cap, "14.x");
    } else {
        out[0] = '\0';
    }
}

void core_detect_modules(const DetectedEnv *env, const MetadataStore *meta, ModuleState *out) {
    uint16_t mc = meta->module_count;
    if (mc > SLDA_MAX_MODULES) {
        mc = SLDA_MAX_MODULES;
    }
    for (uint16_t i = 0; i < mc; i++) {
        memset(&out[i], 0, sizeof(out[i]));
        if (env->demo_mode) {
            out[i].installed = true;
            copy_str(out[i].version_hint, sizeof(out[i].version_hint), "demo");
            copy_str(out[i].status_msg, sizeof(out[i].status_msg), "演示模式已加载");
        }
    }
    if (env->demo_mode) {
        return;
    }

    char pmod[SLDA_MAX_PATH], fmod[SLDA_MAX_PATH];
    core_join_path(pmod, sizeof(pmod), env->plugins_dir, "modules");
    fmod[0] = '\0';
    if (env->plugins_fallback_dir[0]) {
        core_join_path(fmod, sizeof(fmod), env->plugins_fallback_dir, "modules");
    }
    const char *dirs[4] = { env->plugins_dir, pmod, env->plugins_fallback_dir, fmod };

    for (uint16_t m = 0; m < mc; m++) {
        const char *prefix = meta->modules[m].asset_prefix;
        bool found = false;
        for (int d = 0; d < 4 && !found; d++) {
            if (!dirs[d][0]) {
                continue;
            }
            StrList files;
            sl_init(&files);
            list_dir_entries(dirs[d], false, &files);
            if (files.count > 1) {
                qsort(files.items, files.count, sizeof(char *), cmp_str_asc);
            }
            for (size_t i = 0; i < files.count; i++) {
                if (starts_with_ci(files.items[i], prefix) && ends_with_ci(files.items[i], ".dll")) {
                    out[m].installed = true;
                    core_join_path(out[m].detected_path, sizeof(out[m].detected_path),
                                   dirs[d], files.items[i]);
                    extract_version_hint(files.items[i], out[m].version_hint,
                                         sizeof(out[m].version_hint));
                    copy_str(out[m].status_msg, sizeof(out[m].status_msg), "已安装");
                    found = true;
                    break;
                }
            }
            sl_free(&files);
        }
        if (!found) {
            copy_str(out[m].status_msg, sizeof(out[m].status_msg), "未安装");
        }
    }
}

/* ---- YAML scalar quoting & unquoting ---- */

static bool is_decimal_number(const char *s) {
    if (!s || !*s) {
        return false;
    }
    const char *p = s;
    if (*p == '+' || *p == '-') {
        p++;
    }
    bool saw_digit = false;
    while (*p >= '0' && *p <= '9') {
        saw_digit = true;
        p++;
    }
    if (*p == '.') {
        p++;
        while (*p >= '0' && *p <= '9') {
            saw_digit = true;
            p++;
        }
    }
    if (!saw_digit) {
        return false;
    }
    if (*p == 'e' || *p == 'E') {
        p++;
        if (*p == '+' || *p == '-') {
            p++;
        }
        bool exp_digit = false;
        while (*p >= '0' && *p <= '9') {
            exp_digit = true;
            p++;
        }
        if (!exp_digit) {
            return false;
        }
    }
    return *p == '\0';
}

static bool yaml_needs_quotes(const char *s) {
    if (!s || !*s) {
        return true;
    }
    size_t len = strlen(s);
    if (isspace((unsigned char)s[0]) || isspace((unsigned char)s[len - 1u])) {
        return true;
    }
    static const char *const kw[] = {
        "true", "false", "null", "~", "yes", "no", "on", "off", "y", "n", NULL
    };
    for (int i = 0; kw[i]; i++) {
        if (str_icmp(s, kw[i]) == 0) {
            return true;
        }
    }
    /* Numeric-looking strings must be quoted to stay strings */
    if (is_decimal_number(s)) {
        return true;
    }
    char f = s[0];
    if (strchr("-?:[]{},&*!|>\"'%@`#\\", f) != NULL) {
        return true;
    }
    if (s[len - 1u] == ':') {
        return true;
    }
    if (strstr(s, ": ") || strstr(s, " #")) {
        return true;
    }
    for (size_t i = 0; i < len; i++) {
        unsigned char c = (unsigned char)s[i];
        if (c < 0x20u || c == 0x7Fu) {
            return true;
        }
        if (strchr("#[]{},&*!|>'\"%@`\\", (int)c) != NULL) {
            return true;
        }
    }
    return false;
}

static void sb_append_yaml_scalar(StrBuf *sb, const char *s) {
    if (!s) {
        s = "";
    }
    if (!yaml_needs_quotes(s)) {
        sb_append(sb, s);
        return;
    }
    sb_append_char(sb, '"');
    for (const char *p = s; *p; p++) {
        unsigned char c = (unsigned char)*p;
        switch (c) {
        case '\\': sb_append(sb, "\\\\"); break;
        case '"':  sb_append(sb, "\\\""); break;
        case '\n': sb_append(sb, "\\n"); break;
        case '\r': sb_append(sb, "\\r"); break;
        case '\t': sb_append(sb, "\\t"); break;
        default:
            if (c < 0x20u) {
                static const char hex[] = "0123456789abcdef";
                char esc[7] = { '\\', 'u', '0', '0', hex[(c >> 4) & 0xFu], hex[c & 0xFu], '\0' };
                sb_append(sb, esc);
            } else {
                sb_append_char(sb, (char)c);
            }
            break;
        }
    }
    sb_append_char(sb, '"');
}

static void trim_inplace(char *s) {
    char *p = s;
    while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') {
        p++;
    }
    if (p != s) {
        memmove(s, p, strlen(p) + 1u);
    }
    size_t n = strlen(s);
    while (n > 0 && (s[n - 1u] == ' ' || s[n - 1u] == '\t' || s[n - 1u] == '\r' || s[n - 1u] == '\n')) {
        s[--n] = '\0';
    }
}

static char *yaml_strip_comment_and_unquote(const char *raw) {
    while (*raw == ' ' || *raw == '\t') {
        raw++;
    }
    if (*raw == '\0' || *raw == '#') {
        return xstrdup("");
    }
    StrBuf sb;
    sb_init(&sb);
    if (*raw == '"') {
        raw++;
        while (*raw && *raw != '"') {
            if (*raw == '\\' && raw[1]) {
                raw++;
                switch (*raw) {
                case 'n': sb_append_char(&sb, '\n'); break;
                case 'r': sb_append_char(&sb, '\r'); break;
                case 't': sb_append_char(&sb, '\t'); break;
                case '\\': sb_append_char(&sb, '\\'); break;
                case '"': sb_append_char(&sb, '"'); break;
                case 'u':
                    if (isxdigit((unsigned char)raw[1]) && isxdigit((unsigned char)raw[2]) &&
                        isxdigit((unsigned char)raw[3]) && isxdigit((unsigned char)raw[4])) {
                        char hb[5] = { raw[1], raw[2], raw[3], raw[4], '\0' };
                        unsigned long cp = strtoul(hb, NULL, 16);
                        if (cp < 0x80u) {
                            sb_append_char(&sb, (char)cp);
                        }
                        raw += 4;
                    }
                    break;
                default: sb_append_char(&sb, *raw); break;
                }
            } else {
                sb_append_char(&sb, *raw);
            }
            raw++;
        }
        if (!sb.data) {
            return xstrdup("");
        }
        return sb.data;
    }
    if (*raw == '\'') {
        raw++;
        while (*raw) {
            if (*raw == '\'' && raw[1] == '\'') {
                sb_append_char(&sb, '\'');
                raw += 2;
            } else if (*raw == '\'') {
                break;
            } else {
                sb_append_char(&sb, *raw);
                raw++;
            }
        }
        if (!sb.data) {
            return xstrdup("");
        }
        return sb.data;
    }
    /* Plain scalar: strip trailing # comment preceded by whitespace */
    const char *p = raw;
    while (*p) {
        if (*p == '#' && p > raw && (p[-1] == ' ' || p[-1] == '\t')) {
            break;
        }
        sb_append_char(&sb, *p);
        p++;
    }
    if (!sb.data) {
        return xstrdup("");
    }
    trim_inplace(sb.data);
    return sb.data;
}

static size_t line_indent(const char *line) {
    size_t n = 0;
    while (line[n] == ' ') {
        n++;
    }
    return n;
}

static bool is_blank_or_comment(const char *line) {
    while (*line == ' ' || *line == '\t' || *line == '\r') {
        line++;
    }
    return *line == '\0' || *line == '#';
}

/* Split a YAML mapping line into unquoted key and pointer to value text after ':'. */
static bool parse_yaml_kv_line(const char *line, char *key_out, size_t key_cap, const char **val_out) {
    size_t ind = line_indent(line);
    const char *p = line + ind;
    if (*p == '\0' || *p == '#' || *p == '-') {
        return false;
    }
    if (*p == '"' || *p == '\'') {
        char q = *p++;
        size_t ko = 0;
        while (*p && *p != q) {
            if (q == '"' && *p == '\\' && p[1]) {
                p++;
            }
            if (ko + 1u < key_cap) {
                key_out[ko++] = *p;
            }
            p++;
        }
        key_out[ko] = '\0';
        if (*p != q) {
            return false;
        }
        p++;
        while (*p == ' ' || *p == '\t') {
            p++;
        }
        if (*p != ':') {
            return false;
        }
        p++;
        while (*p == ' ' || *p == '\t') {
            p++;
        }
        *val_out = p;
        return true;
    }
    const char *colon = strchr(p, ':');
    if (!colon) {
        return false;
    }
    /* Ensure ':' is followed by space, tab, CR, or NUL */
    if (colon[1] != '\0' && colon[1] != ' ' && colon[1] != '\t' && colon[1] != '\r') {
        return false;
    }
    size_t klen = (size_t)(colon - p);
    while (klen > 0 && (p[klen - 1u] == ' ' || p[klen - 1u] == '\t')) {
        klen--;
    }
    if (klen == 0 || klen >= key_cap) {
        return false;
    }
    memcpy(key_out, p, klen);
    key_out[klen] = '\0';
    const char *vp = colon + 1;
    while (*vp == ' ' || *vp == '\t') {
        vp++;
    }
    *val_out = vp;
    return true;
}

typedef struct {
    char **lines;
    size_t count;
} LineVec;

static void lv_free(LineVec *lv) {
    for (size_t i = 0; i < lv->count; i++) {
        free(lv->lines[i]);
    }
    free(lv->lines);
    lv->lines = NULL;
    lv->count = 0;
}

static LineVec split_lines(const char *text) {
    LineVec lv = { NULL, 0 };
    if (!text || !*text) {
        return lv;
    }
    size_t cap = 64u;
    lv.lines = (char **)malloc(cap * sizeof(char *));
    if (!lv.lines) {
        return lv;
    }
    const char *p = text;
    while (*p) {
        const char *nl = strchr(p, '\n');
        size_t len = nl ? (size_t)(nl - p) : strlen(p);
        if (len > 0 && p[len - 1u] == '\r') {
            len--;
        }
        if (lv.count == cap) {
            cap *= 2u;
            char **np = (char **)realloc(lv.lines, cap * sizeof(char *));
            if (!np) {
                break;
            }
            lv.lines = np;
        }
        lv.lines[lv.count++] = xstrndup(p, len);
        if (!nl) {
            break;
        }
        p = nl + 1;
    }
    return lv;
}

/* ---- Config YAML parsing & lossless rendering ---- */

static void parse_inline_list(const char *val, StrBuf *out) {
    /* Input starts with '[' */
    const char *p = val + 1;
    bool first = true;
    while (*p) {
        while (*p == ' ' || *p == '\t') {
            p++;
        }
        if (*p == ']' || *p == '\0') {
            break;
        }
        const char *start = p;
        char q = 0;
        while (*p) {
            if (q) {
                if (q == '"' && *p == '\\' && p[1]) {
                    p += 2;
                    continue;
                }
                if (*p == q) {
                    q = 0;
                }
            } else {
                if (*p == '"' || *p == '\'') {
                    q = *p;
                } else if (*p == ',' || *p == ']') {
                    break;
                }
            }
            p++;
        }
        char *seg = xstrndup(start, (size_t)(p - start));
        char *item = yaml_strip_comment_and_unquote(seg);
        free(seg);
        if (item[0]) {
            if (!first) {
                sb_append_char(out, '\n');
            }
            sb_append(out, item);
            first = false;
        }
        free(item);
        if (*p == ',') {
            p++;
        }
    }
}

static void set_field_str_slot(char **slots, int idx, const char *val) {
    free(slots[idx]);
    slots[idx] = xstrdup(val ? val : "");
}

void core_parse_config_yaml(Workspace *ws, int file_idx, const char *yaml) {
    /* Track explicit language field in SLDataAPI/config.yml separately from defaults */
    if (file_idx == FILE_SLDATA) {
        ws->sldata_raw_lang[0] = '\0';
    }
    /* Reset to defaults first */
    for (uint16_t i = 0; i < ws->meta.field_count; i++) {
        if (ws->meta.fields[i].file_idx == file_idx) {
            set_field_str_slot(ws->baseline_vals, i, ws->meta.fields[i].default_val);
            set_field_str_slot(ws->current_vals, i, ws->meta.fields[i].default_val);
        }
    }
    if (!yaml || !*yaml) {
        return;
    }

    LineVec lv = split_lines(yaml);
    for (size_t i = 0; i < lv.count; i++) {
        const char *line = lv.lines[i];
        if (is_blank_or_comment(line) || line_indent(line) != 0) {
            continue;
        }
        char key[128];
        const char *val = NULL;
        if (!parse_yaml_kv_line(line, key, sizeof(key), &val)) {
            continue;
        }
        int fidx = core_find_field(ws, file_idx, key);
        if (fidx < 0) {
            continue;
        }
        const FieldMeta *fm = &ws->meta.fields[fidx];
        if (fm->field_type == FT_LIST) {
            StrBuf lb;
            sb_init(&lb);
            const char *vt = val;
            if (*vt == '[') {
                parse_inline_list(vt, &lb);
            } else if (*vt != '\0' && *vt != '#') {
                char *unq = yaml_strip_comment_and_unquote(vt);
                if (unq[0]) {
                    sb_append(&lb, unq);
                }
                free(unq);
            } else {
                bool first = true;
                while (i + 1u < lv.count) {
                    const char *next = lv.lines[i + 1u];
                    if (is_blank_or_comment(next)) {
                        i++;
                        continue;
                    }
                    size_t ni = line_indent(next);
                    const char *np = next + ni;
                    if (ni == 0 && *np != '-') {
                        break;
                    }
                    if (*np == '-' && (np[1] == ' ' || np[1] == '\t' || np[1] == '\0')) {
                        char *item = yaml_strip_comment_and_unquote(np + 1);
                        if (!first) {
                            sb_append_char(&lb, '\n');
                        }
                        sb_append(&lb, item);
                        free(item);
                        first = false;
                        i++;
                    } else {
                        break;
                    }
                }
            }
            set_field_str_slot(ws->baseline_vals, fidx, lb.data ? lb.data : "");
            set_field_str_slot(ws->current_vals, fidx, lb.data ? lb.data : "");
            sb_free(&lb);
        } else {
            char *unq = yaml_strip_comment_and_unquote(val);
            if (fm->field_type == FT_BOOL) {
                bool bv = false;
                if (parse_bool_str(unq, &bv)) {
                    set_field_str_slot(ws->baseline_vals, fidx, bv ? "true" : "false");
                    set_field_str_slot(ws->current_vals, fidx, bv ? "true" : "false");
                }
            } else if (fm->field_type == FT_INT) {
                int64_t iv = 0;
                if (parse_i64_strict(unq, &iv)) {
                    char ibuf[32];
                    core_fmt_i64(iv, ibuf, sizeof(ibuf));
                    set_field_str_slot(ws->baseline_vals, fidx, ibuf);
                    set_field_str_slot(ws->current_vals, fidx, ibuf);
                }
            } else {
                if (str_icmp(unq, "null") == 0 || strcmp(unq, "~") == 0) {
                    set_field_str_slot(ws->baseline_vals, fidx, "");
                    set_field_str_slot(ws->current_vals, fidx, "");
                } else {
                    set_field_str_slot(ws->baseline_vals, fidx, unq);
                    set_field_str_slot(ws->current_vals, fidx, unq);
                    if (file_idx == FILE_SLDATA && strcmp(key, "language") == 0) {
                        copy_str(ws->sldata_raw_lang, sizeof(ws->sldata_raw_lang), unq);
                    }
                }
            }
            free(unq);
        }
    }
    lv_free(&lv);
}

static void append_yaml_entry(StrBuf *sb, const FieldMeta *fm, const char *val, const char *indent) {
    if (!val) {
        val = "";
    }
    sb_append(sb, indent);
    sb_append(sb, fm->key);
    sb_append(sb, ": ");
    if (fm->field_type == FT_BOOL) {
        bool bv = false;
        parse_bool_str(val, &bv);
        sb_append(sb, bv ? "true\n" : "false\n");
    } else if (fm->field_type == FT_INT || fm->field_type == FT_FLOAT) {
        sb_append(sb, val[0] ? val : "0");
        sb_append_char(sb, '\n');
    } else if (fm->field_type == FT_LIST) {
        /* Trim empty lines */
        LineVec items = split_lines(val);
        size_t nonempty = 0;
        for (size_t i = 0; i < items.count; i++) {
            trim_inplace(items.lines[i]);
            if (items.lines[i][0]) {
                nonempty++;
            }
        }
        if (nonempty == 0) {
            sb_append(sb, "[]\n");
        } else {
            sb_append_char(sb, '\n');
            for (size_t i = 0; i < items.count; i++) {
                if (!items.lines[i][0]) {
                    continue;
                }
                sb_append(sb, indent);
                sb_append(sb, "  - ");
                sb_append_yaml_scalar(sb, items.lines[i]);
                sb_append_char(sb, '\n');
            }
        }
        lv_free(&items);
    } else {
        sb_append_yaml_scalar(sb, val);
        sb_append_char(sb, '\n');
    }
}

static bool is_module_installed(const Workspace *ws, const char *mod_id) {
    if (!mod_id || !*mod_id) {
        return true;
    }
    int idx = core_find_module(&ws->meta, mod_id);
    if (idx < 0 || idx >= SLDA_MAX_MODULES) {
        return false;
    }
    return ws->modules[idx].installed;
}

char *core_render_config_yaml(const Workspace *ws, int file_idx, bool use_baseline) {
    const char *raw = ws->raw_files[file_idx];
    char **vals = use_baseline ? ws->baseline_vals : ws->current_vals;
    StrBuf sb;
    sb_init(&sb);

    if (raw && raw[0]) {
        /* Lossless in-place update preserving comments, unknown keys, and ordering. */
        uint8_t seen[256];
        memset(seen, 0, sizeof(seen));
        LineVec lv = split_lines(raw);
        for (size_t i = 0; i < lv.count; i++) {
            const char *line = lv.lines[i];
            if (!is_blank_or_comment(line) && line_indent(line) == 0) {
                char key[128];
                const char *val = NULL;
                if (parse_yaml_kv_line(line, key, sizeof(key), &val)) {
                    int fidx = core_find_field(ws, file_idx, key);
                    if (fidx >= 0 && fidx < 256) {
                        seen[fidx] = 1;
                        bool modified = (!use_baseline &&
                                         strcmp(ws->baseline_vals[fidx], ws->current_vals[fidx]) != 0);
                        if (modified) {
                            const FieldMeta *fm = &ws->meta.fields[fidx];
                            append_yaml_entry(&sb, fm, vals[fidx], "");
                            /* Skip original block list items if replacing a list */
                            if (fm->field_type == FT_LIST && (*val == '\0' || *val == '#')) {
                                while (i + 1u < lv.count) {
                                    const char *next = lv.lines[i + 1u];
                                    if (is_blank_or_comment(next)) {
                                        /* Preserve trailing blank line outside list */
                                        size_t look = i + 2u;
                                        bool more = false;
                                        while (look < lv.count && is_blank_or_comment(lv.lines[look])) {
                                            look++;
                                        }
                                        if (look < lv.count) {
                                            const char *lp = lv.lines[look] + line_indent(lv.lines[look]);
                                            if (*lp == '-' && (lp[1] == ' ' || lp[1] == '\t' || lp[1] == '\0')) {
                                                more = true;
                                            }
                                        }
                                        if (!more) {
                                            break;
                                        }
                                        i++;
                                        continue;
                                    }
                                    size_t ni = line_indent(next);
                                    const char *np = next + ni;
                                    if (*np == '-' && (np[1] == ' ' || np[1] == '\t' || np[1] == '\0')) {
                                        i++;
                                    } else {
                                        break;
                                    }
                                }
                            }
                            continue;
                        }
                    }
                }
            }
            sb_append(&sb, line);
            sb_append_char(&sb, '\n');
        }
        lv_free(&lv);

        /* Append missing schema keys that were modified (only when rendering pending changes) */
        if (!use_baseline) {
            bool added_hdr = false;
            for (uint16_t i = 0; i < ws->meta.field_count; i++) {
                const FieldMeta *fm = &ws->meta.fields[i];
                if (fm->file_idx != file_idx || (i < 256 && seen[i])) {
                    continue;
                }
                if (strcmp(ws->baseline_vals[i], ws->current_vals[i]) != 0) {
                    if (!added_hdr) {
                        if (sb.len > 0 && sb.data[sb.len - 1u] != '\n') {
                            sb_append_char(&sb, '\n');
                        }
                        sb_append(&sb, "\n# 新增配置项\n");
                        added_hdr = true;
                    }
                    append_yaml_entry(&sb, fm, vals[i], "");
                }
            }
        }
        return sb.data ? sb.data : xstrdup("");
    }

    /* Fresh generation when file does not exist on disk */
    sb_append(&sb, "# ");
    sb_append(&sb, core_file_rel_path((FileId)file_idx));
    sb_append(&sb, " 配置文件\n");
    sb_append(&sb, "# 由 SLDataAPI Setting 自动生成\n");

    const char *file_mod = NULL;
    if (file_idx == FILE_ECHO) {
        file_mod = "echo";
    } else if (file_idx == FILE_HITINF) {
        file_mod = "hitinf";
    }
    if (file_mod && !is_module_installed(ws, file_mod)) {
        sb_append(&sb, "# 模块 ");
        sb_append(&sb, file_mod);
        sb_append(&sb, " 未安装，已跳过写入本配置文件。\n");
        return sb.data;
    }

    for (uint16_t s = 0; s < ws->meta.section_count; s++) {
        const SectionMeta *sec = &ws->meta.sections[s];
        if (sec->file_idx != file_idx) {
            continue;
        }
        if (sec->module_id[0] && !is_module_installed(ws, sec->module_id)) {
            continue;
        }
        sb_append(&sb, "\n# === ");
        sb_append(&sb, sec->title);
        sb_append(&sb, " ===\n");
        for (uint16_t i = 0; i < ws->meta.field_count; i++) {
            const FieldMeta *fm = &ws->meta.fields[i];
            if (fm->file_idx == file_idx && fm->section_idx == s) {
                append_yaml_entry(&sb, fm, vals[i], "");
            }
        }
    }
    return sb.data ? sb.data : xstrdup("");
}

/* ---- Lossless apikey.config v2 parsing & rendering ---- */

static int find_acl_idx(const Workspace *ws, const char *key) {
    for (uint16_t i = 0; i < ws->meta.acl_count; i++) {
        if (strcmp(ws->meta.acls[i].key, key) == 0) {
            return (int)i;
        }
    }
    return -1;
}


static bool parse_duty_grant_str(const char *val, uint8_t *out) {
    char *s = xstrdup(val);
    trim_inplace(s);
    if (!s[0]) {
        free(s);
        return false;
    }
    if (s[0] == '{') {
        bool has_r = false, has_w = false, rv = false, wv = false;
        const char *p = s + 1;
        while (*p && *p != '}') {
            while (*p == ' ' || *p == '\t' || *p == ',') {
                p++;
            }
            const char *ks = p;
            while (*p && *p != ':' && *p != '}' && *p != ',') {
                p++;
            }
            if (*p != ':') {
                break;
            }
            char *k = xstrndup(ks, (size_t)(p - ks));
            trim_inplace(k);
            p++;
            const char *vs = p;
            while (*p && *p != ',' && *p != '}') {
                p++;
            }
            char *vraw = xstrndup(vs, (size_t)(p - vs));
            char *v = yaml_strip_comment_and_unquote(vraw);
            free(vraw);
            bool bv = false;
            if (parse_bool_str(v, &bv)) {
                if (str_icmp(k, "read") == 0) {
                    has_r = true;
                    rv = bv;
                } else if (str_icmp(k, "write") == 0) {
                    has_w = true;
                    wv = bv;
                }
            }
            free(k);
            free(v);
        }
        free(s);
        if (!has_r && !has_w) {
            return false;
        }
        if (rv && wv) {
            *out = DUTY_READ_WRITE;
        } else if (rv) {
            *out = DUTY_READ;
        } else {
            *out = DUTY_DISABLED;
        }
        return true;
    }

    char *u = yaml_strip_comment_and_unquote(s);
    free(s);
    bool bv = false;
    if (parse_bool_str(u, &bv)) {
        *out = bv ? DUTY_READ_WRITE : DUTY_DISABLED;
        free(u);
        return true;
    }
    if (str_icmp(u, "ro") == 0 || str_icmp(u, "readonly") == 0 ||
        str_icmp(u, "read_only") == 0 || str_icmp(u, "read-only") == 0) {
        *out = DUTY_READ;
        free(u);
        return true;
    }
    if (str_icmp(u, "rw") == 0 || str_icmp(u, "readwrite") == 0 ||
        str_icmp(u, "read_write") == 0 || str_icmp(u, "read-write") == 0) {
        *out = DUTY_READ_WRITE;
        free(u);
        return true;
    }
    free(u);
    return false;
}

void core_parse_apikey_yaml(Workspace *ws, const char *yaml) {
    ws->apikey_version = 2;
    ws->apikey_migrated = false;
    for (uint16_t i = 0; i < ws->meta.acl_count && i < SLDA_MAX_ACLS; i++) {
        ws->acl_baseline[i] = ws->meta.acls[i].default_enabled != 0;
        ws->acl_current[i] = ws->acl_baseline[i];
        ws->duty_baseline[i] = ws->meta.acls[i].default_duty;
        ws->duty_current[i] = ws->duty_baseline[i];
    }
    if (!yaml || !*yaml) {
        return;
    }

    bool saw_version = false;
    bool saw_catalog = false;
    uint32_t source_version = 0;

    int top_sec = 0; /* 0=none, 1=catalog, 2=templates */
    int tpl_sub = 0; /* 0=none, 1=duty, 2=other */
    int duty_sub = 0; /* 0=none, 1=endpoints */
    size_t tpl_ind = 0, duty_ind = 0, ep_ind = 0, cat_ind = 0;

    LineVec lv = split_lines(yaml);
    for (size_t i = 0; i < lv.count; i++) {
        const char *line = lv.lines[i];
        if (is_blank_or_comment(line)) {
            continue;
        }
        size_t ind = line_indent(line);
        char key[128];
        const char *val = NULL;
        if (!parse_yaml_kv_line(line, key, sizeof(key), &val)) {
            continue;
        }
        if (ind == 0) {
            tpl_sub = 0;
            duty_sub = 0;
            if (str_icmp(key, "endpoint_catalog_version") == 0) {
                char *u = yaml_strip_comment_and_unquote(val);
                int64_t iv = 0;
                if (parse_i64_strict(u, &iv) && iv >= 0) {
                    source_version = (uint32_t)iv;
                    saw_version = true;
                }
                free(u);
                top_sec = 0;
            } else if (str_icmp(key, "endpoint_catalog") == 0) {
                top_sec = 1;
                saw_catalog = true;
                cat_ind = 0;
            } else if (str_icmp(key, "templates") == 0) {
                top_sec = 2;
                tpl_ind = 0;
            } else {
                top_sec = 0;
            }
            continue;
        }

        if (top_sec == 1) {
            if (cat_ind == 0) {
                cat_ind = ind;
            }
            if (ind == cat_ind) {
                int aidx = find_acl_idx(ws, key);
                if (aidx >= 0 && aidx < SLDA_MAX_ACLS) {
                    char *u = yaml_strip_comment_and_unquote(val);
                    bool bv = false;
                    if (parse_bool_str(u, &bv)) {
                        ws->acl_baseline[aidx] = bv;
                        ws->acl_current[aidx] = bv;
                    }
                    free(u);
                }
            }
        } else if (top_sec == 2) {
            if (tpl_ind == 0) {
                tpl_ind = ind;
            }
            if (ind == tpl_ind) {
                duty_sub = 0;
                duty_ind = 0;
                ep_ind = 0;
                if (str_icmp(key, "duty") == 0) {
                    tpl_sub = 1;
                } else {
                    tpl_sub = 2;
                }
            } else if (tpl_sub == 1) {
                if (duty_ind == 0) {
                    duty_ind = ind;
                }
                if (ind == duty_ind) {
                    ep_ind = 0;
                    if (str_icmp(key, "endpoints") == 0) {
                        duty_sub = 1;
                    } else {
                        duty_sub = 0;
                    }
                } else if (duty_sub == 1) {
                    if (ep_ind == 0) {
                        ep_ind = ind;
                    }
                    if (ind == ep_ind) {
                        int aidx = find_acl_idx(ws, key);
                        if (aidx >= 0 && aidx < SLDA_MAX_ACLS) {
                            uint8_t perm = DUTY_DISABLED;
                            if (parse_duty_grant_str(val, &perm)) {
                                ws->duty_baseline[aidx] = perm;
                                ws->duty_current[aidx] = perm;
                            }
                        }
                    }
                }
            }
        }
    }
    lv_free(&lv);

    if (!saw_version) {
        source_version = saw_catalog ? 0u : 2u;
    }
    /* v1 -> v2 migration for /control/player/inventory */
    if (source_version < 2u) {
        int inv = find_acl_idx(ws, "/control/player/inventory");
        if (inv >= 0 && inv < SLDA_MAX_ACLS && !ws->acl_current[inv]) {
            ws->acl_current[inv] = true;
            ws->acl_baseline[inv] = true;
            ws->apikey_migrated = true;
        }
    }
    ws->apikey_version = (source_version > 2u) ? source_version : 2u;
}

static void sb_append_indent(StrBuf *sb, size_t n) {
    for (size_t i = 0; i < n; i++) {
        sb_append_char(sb, ' ');
    }
}

char *core_render_apikey_yaml(const Workspace *ws, bool use_baseline) {
    const char *raw = ws->raw_files[FILE_APIKEY];
    const bool *acls = use_baseline ? ws->acl_baseline : ws->acl_current;
    const uint8_t *duties = use_baseline ? ws->duty_baseline : ws->duty_current;
    StrBuf sb;
    sb_init(&sb);

    if (raw && raw[0]) {
        /* Lossless in-place update preserving comments, keys fingerprints, custom templates, unknown fields. */
        bool saw_ver = false, saw_cat = false, saw_tpl = false, saw_duty = false, saw_duty_ep = false;
        uint8_t seen_cat[SLDA_MAX_ACLS] = { 0 };
        uint8_t seen_duty[SLDA_MAX_ACLS] = { 0 };

        int top_sec = 0; /* 0=none, 1=catalog, 2=templates */
        int tpl_sub = 0; /* 0=none, 1=duty, 2=other */
        int duty_sub = 0; /* 0=none, 1=endpoints */
        size_t cat_ind = 2, tpl_ind = 2, duty_ind = 4, ep_ind = 6;
        bool cat_ind_set = false, tpl_ind_set = false, duty_ind_set = false, ep_ind_set = false;

        LineVec lv = split_lines(raw);
        for (size_t i = 0; i < lv.count; i++) {
            const char *line = lv.lines[i];
            if (is_blank_or_comment(line)) {
                sb_append(&sb, line);
                sb_append_char(&sb, '\n');
                continue;
            }
            size_t ind = line_indent(line);
            char key[128];
            const char *val = NULL;
            bool is_kv = parse_yaml_kv_line(line, key, sizeof(key), &val);

            /* Flush missing modified entries when exiting a section */
            if (top_sec == 1 && ind == 0) {
                for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                    if (!seen_cat[a] && (acls[a] != ws->acl_baseline[a] || !use_baseline)) {
                        if (!seen_cat[a] && !use_baseline && acls[a] != ws->acl_baseline[a]) {
                            sb_append_indent(&sb, cat_ind);
                            sb_append_char(&sb, '"');
                            sb_append(&sb, ws->meta.acls[a].key);
                            sb_append(&sb, "\": ");
                            sb_append(&sb, acls[a] ? "true\n" : "false\n");
                        }
                    }
                }
                top_sec = 0;
            } else if (top_sec == 2 && tpl_sub == 1 && duty_sub == 1 &&
                       (!ep_ind_set || ind < ep_ind)) {
                for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                    if (!seen_duty[a] && !use_baseline && duties[a] != ws->duty_baseline[a]) {
                        sb_append_indent(&sb, ep_ind);
                        sb_append_char(&sb, '"');
                        sb_append(&sb, ws->meta.acls[a].key);
                        sb_append(&sb, "\": ");
                        sb_append(&sb, core_duty_yaml(duties[a]));
                        sb_append_char(&sb, '\n');
                    }
                }
                duty_sub = 0;
            }

            if (is_kv && ind == 0) {
                tpl_sub = 0;
                duty_sub = 0;
                if (str_icmp(key, "endpoint_catalog_version") == 0) {
                    saw_ver = true;
                    sb_append(&sb, "endpoint_catalog_version: ");
                    sb_append_i64(&sb, (int64_t)(ws->apikey_version >= 2 ? ws->apikey_version : 2));
                    sb_append_char(&sb, '\n');
                    top_sec = 0;
                    continue;
                }
                if (str_icmp(key, "endpoint_catalog") == 0) {
                    saw_cat = true;
                    top_sec = 1;
                    cat_ind_set = false;
                } else if (str_icmp(key, "templates") == 0) {
                    saw_tpl = true;
                    top_sec = 2;
                    tpl_ind_set = false;
                } else {
                    top_sec = 0;
                }
                sb_append(&sb, line);
                sb_append_char(&sb, '\n');
                continue;
            }

            if (is_kv && top_sec == 1) {
                if (!cat_ind_set) {
                    cat_ind = ind;
                    cat_ind_set = true;
                }
                if (ind == cat_ind) {
                    int aidx = find_acl_idx(ws, key);
                    if (aidx >= 0 && aidx < SLDA_MAX_ACLS) {
                        seen_cat[aidx] = 1;
                        if (!use_baseline && acls[aidx] != ws->acl_baseline[aidx]) {
                            sb_append_indent(&sb, ind);
                            sb_append_char(&sb, '"');
                            sb_append(&sb, ws->meta.acls[aidx].key);
                            sb_append(&sb, "\": ");
                            sb_append(&sb, acls[aidx] ? "true\n" : "false\n");
                            continue;
                        }
                    }
                }
            } else if (is_kv && top_sec == 2) {
                if (!tpl_ind_set) {
                    tpl_ind = ind;
                    tpl_ind_set = true;
                }
                if (ind == tpl_ind) {
                    duty_sub = 0;
                    duty_ind_set = false;
                    ep_ind_set = false;
                    if (str_icmp(key, "duty") == 0) {
                        tpl_sub = 1;
                        saw_duty = true;
                    } else {
                        tpl_sub = 2;
                    }
                } else if (tpl_sub == 1) {
                    if (!duty_ind_set) {
                        duty_ind = ind;
                        duty_ind_set = true;
                    }
                    if (ind == duty_ind) {
                        ep_ind_set = false;
                        if (str_icmp(key, "endpoints") == 0) {
                            duty_sub = 1;
                            saw_duty_ep = true;
                        } else {
                            duty_sub = 0;
                        }
                    } else if (duty_sub == 1) {
                        if (!ep_ind_set) {
                            ep_ind = ind;
                            ep_ind_set = true;
                        }
                        if (ind == ep_ind) {
                            int aidx = find_acl_idx(ws, key);
                            if (aidx >= 0 && aidx < SLDA_MAX_ACLS) {
                                seen_duty[aidx] = 1;
                                if (!use_baseline && duties[aidx] != ws->duty_baseline[aidx]) {
                                    sb_append_indent(&sb, ind);
                                    sb_append_char(&sb, '"');
                                    sb_append(&sb, ws->meta.acls[aidx].key);
                                    sb_append(&sb, "\": ");
                                    sb_append(&sb, core_duty_yaml(duties[aidx]));
                                    sb_append_char(&sb, '\n');
                                    continue;
                                }
                            }
                        }
                    }
                }
            }

            sb_append(&sb, line);
            sb_append_char(&sb, '\n');
        }
        lv_free(&lv);

        /* Flush trailing open sections */
        if (top_sec == 1 && !use_baseline) {
            for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                if (!seen_cat[a] && acls[a] != ws->acl_baseline[a]) {
                    sb_append_indent(&sb, cat_ind);
                    sb_append_char(&sb, '"');
                    sb_append(&sb, ws->meta.acls[a].key);
                    sb_append(&sb, "\": ");
                    sb_append(&sb, acls[a] ? "true\n" : "false\n");
                }
            }
        } else if (top_sec == 2 && tpl_sub == 1 && duty_sub == 1 && !use_baseline) {
            for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                if (!seen_duty[a] && duties[a] != ws->duty_baseline[a]) {
                    sb_append_indent(&sb, ep_ind);
                    sb_append_char(&sb, '"');
                    sb_append(&sb, ws->meta.acls[a].key);
                    sb_append(&sb, "\": ");
                    sb_append(&sb, core_duty_yaml(duties[a]));
                    sb_append_char(&sb, '\n');
                }
            }
        }

        if (!saw_ver && !use_baseline) {
            StrBuf prefixed;
            sb_init(&prefixed);
            sb_append(&prefixed, "endpoint_catalog_version: 2\n");
            sb_append_mem(&prefixed, sb.data ? sb.data : "", sb.len);
            sb_free(&sb);
            sb = prefixed;
        }
        if (!saw_cat && !use_baseline) {
            sb_append(&sb, "\nendpoint_catalog:\n");
            for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                sb_append(&sb, "  \"");
                sb_append(&sb, ws->meta.acls[a].key);
                sb_append(&sb, "\": ");
                sb_append(&sb, acls[a] ? "true\n" : "false\n");
            }
        }
        if (!saw_tpl && !use_baseline) {
            sb_append(&sb, "\ntemplates:\n  duty:\n    description: \"值班：只读信息（含地图定位只读），不可执行管理命令\"\n    endpoints:\n");
            for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                sb_append(&sb, "      \"");
                sb_append(&sb, ws->meta.acls[a].key);
                sb_append(&sb, "\": ");
                sb_append(&sb, core_duty_yaml(duties[a]));
                sb_append_char(&sb, '\n');
            }
        } else if (saw_tpl && !saw_duty && !use_baseline) {
            sb_append(&sb, "  duty:\n    description: \"值班：只读信息（含地图定位只读），不可执行管理命令\"\n    endpoints:\n");
            for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                sb_append(&sb, "      \"");
                sb_append(&sb, ws->meta.acls[a].key);
                sb_append(&sb, "\": ");
                sb_append(&sb, core_duty_yaml(duties[a]));
                sb_append_char(&sb, '\n');
            }
        } else if (saw_duty && !saw_duty_ep && !use_baseline) {
            sb_append(&sb, "    endpoints:\n");
            for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
                sb_append(&sb, "      \"");
                sb_append(&sb, ws->meta.acls[a].key);
                sb_append(&sb, "\": ");
                sb_append(&sb, core_duty_yaml(duties[a]));
                sb_append_char(&sb, '\n');
            }
        }
        return sb.data ? sb.data : xstrdup("");
    }

    /* Fresh canonical v2 generation */
    sb_append(&sb, "# SLDataAPI/apikey.config 配置文件\n");
    sb_append(&sb, "# 由 SLDataAPI Setting 自动生成\n");
    sb_append(&sb, "endpoint_catalog_version: ");
    sb_append_i64(&sb, (int64_t)(ws->apikey_version >= 2 ? ws->apikey_version : 2));
    sb_append(&sb, "\n\nendpoint_catalog:\n");
    for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
        sb_append(&sb, "  \"");
        sb_append(&sb, ws->meta.acls[a].key);
        sb_append(&sb, "\": ");
        sb_append(&sb, acls[a] ? "true\n" : "false\n");
    }
    sb_append(&sb, "\ntemplates:\n");
    sb_append(&sb, "  duty:\n");
    sb_append(&sb, "    description: \"值班：只读信息（含地图定位只读），不可执行管理命令\"\n");
    sb_append(&sb, "    endpoints:\n");
    for (uint16_t a = 0; a < ws->meta.acl_count && a < SLDA_MAX_ACLS; a++) {
        sb_append(&sb, "      \"");
        sb_append(&sb, ws->meta.acls[a].key);
        sb_append(&sb, "\": ");
        sb_append(&sb, core_duty_yaml(duties[a]));
        sb_append_char(&sb, '\n');
    }
    sb_append(&sb, "  admin:\n");
    sb_append(&sb, "    description: \"管理：控制面全开（不含 /get_sl_data，数据口仍用 verify_token）\"\n");
    sb_append(&sb, "    endpoints: all_control_true\n");
    sb_append(&sb, "\nkeys: []\n");
    return sb.data ? sb.data : xstrdup("");
}

char *core_render_file(const Workspace *ws, FileId fid, bool use_baseline) {
    if (fid == FILE_APIKEY) {
        return core_render_apikey_yaml(ws, use_baseline);
    }
    return core_render_config_yaml(ws, (int)fid, use_baseline);
}

/* ---- Unified Diff generator ---- */

typedef struct {
    char tag; /* ' ', '-', '+' */
    const char *text;
    size_t old_ln;
    size_t new_ln;
} DiffOp;

char *core_unified_diff(const char *rel_path, const char *old_text, const char *new_text) {
    if (!old_text) {
        old_text = "";
    }
    if (!new_text) {
        new_text = "";
    }
    if (strcmp(old_text, new_text) == 0) {
        return xstrdup("");
    }

    LineVec a = split_lines(old_text);
    LineVec b = split_lines(new_text);

    size_t pre = 0;
    while (pre < a.count && pre < b.count && strcmp(a.lines[pre], b.lines[pre]) == 0) {
        pre++;
    }
    size_t suf = 0;
    while (suf < (a.count - pre) && suf < (b.count - pre) &&
           strcmp(a.lines[a.count - 1u - suf], b.lines[b.count - 1u - suf]) == 0) {
        suf++;
    }

    size_t m = a.count - pre - suf;
    size_t n = b.count - pre - suf;
    size_t max_ops = a.count + b.count + 4u;
    DiffOp *ops = (DiffOp *)malloc(max_ops * sizeof(DiffOp));
    if (!ops) {
        lv_free(&a);
        lv_free(&b);
        return xstrdup("");
    }
    size_t nops = 0;

    for (size_t i = 0; i < pre; i++) {
        ops[nops++] = (DiffOp){ ' ', a.lines[i], i + 1u, i + 1u };
    }

    if (m * n <= 160000u && m > 0 && n > 0) {
        size_t stride = n + 1u;
        uint32_t *dp = (uint32_t *)calloc((m + 1u) * stride, sizeof(uint32_t));
        if (dp) {
            for (size_t i = m; i > 0; i--) {
                for (size_t j = n; j > 0; j--) {
                    if (strcmp(a.lines[pre + i - 1u], b.lines[pre + j - 1u]) == 0) {
                        dp[(i - 1u) * stride + (j - 1u)] = dp[i * stride + j] + 1u;
                    } else {
                        uint32_t d1 = dp[i * stride + (j - 1u)];
                        uint32_t d2 = dp[(i - 1u) * stride + j];
                        dp[(i - 1u) * stride + (j - 1u)] = (d1 > d2) ? d1 : d2;
                    }
                }
            }
            size_t i = 0, j = 0;
            while (i < m && j < n) {
                if (strcmp(a.lines[pre + i], b.lines[pre + j]) == 0) {
                    ops[nops++] = (DiffOp){ ' ', a.lines[pre + i], pre + i + 1u, pre + j + 1u };
                    i++;
                    j++;
                } else if (dp[(i + 1u) * stride + j] >= dp[i * stride + (j + 1u)]) {
                    ops[nops++] = (DiffOp){ '-', a.lines[pre + i], pre + i + 1u, pre + j + 1u };
                    i++;
                } else {
                    ops[nops++] = (DiffOp){ '+', b.lines[pre + j], pre + i + 1u, pre + j + 1u };
                    j++;
                }
            }
            while (i < m) {
                ops[nops++] = (DiffOp){ '-', a.lines[pre + i], pre + i + 1u, pre + j + 1u };
                i++;
            }
            while (j < n) {
                ops[nops++] = (DiffOp){ '+', b.lines[pre + j], pre + i + 1u, pre + j + 1u };
                j++;
            }
            free(dp);
        } else {
            for (size_t i = 0; i < m; i++) {
                ops[nops++] = (DiffOp){ '-', a.lines[pre + i], pre + i + 1u, pre + 1u };
            }
            for (size_t j = 0; j < n; j++) {
                ops[nops++] = (DiffOp){ '+', b.lines[pre + j], pre + m + 1u, pre + j + 1u };
            }
        }
    } else {
        for (size_t i = 0; i < m; i++) {
            ops[nops++] = (DiffOp){ '-', a.lines[pre + i], pre + i + 1u, pre + 1u };
        }
        for (size_t j = 0; j < n; j++) {
            ops[nops++] = (DiffOp){ '+', b.lines[pre + j], pre + m + 1u, pre + j + 1u };
        }
    }

    for (size_t i = 0; i < suf; i++) {
        ops[nops++] = (DiffOp){
            ' ', a.lines[pre + m + i], pre + m + i + 1u, pre + n + i + 1u
        };
    }

    /* Group changed ops into hunks with context radius 3 */
    const size_t ctx = 3u;
    StrBuf sb;
    sb_init(&sb);
    sb_append(&sb, "--- a/");
    sb_append(&sb, rel_path ? rel_path : "file");
    sb_append(&sb, "\n+++ b/");
    sb_append(&sb, rel_path ? rel_path : "file");
    sb_append_char(&sb, '\n');

    size_t idx = 0;
    while (idx < nops) {
        if (ops[idx].tag == ' ') {
            idx++;
            continue;
        }
        size_t hstart = (idx > ctx) ? (idx - ctx) : 0u;
        size_t hend = idx;
        while (hend < nops) {
            if (ops[hend].tag != ' ') {
                hend++;
                continue;
            }
            /* Check if another change appears within 2*ctx lines */
            size_t look = hend;
            while (look < nops && look <= hend + ctx * 2u && ops[look].tag == ' ') {
                look++;
            }
            if (look < nops && look <= hend + ctx * 2u && ops[look].tag != ' ') {
                hend = look;
            } else {
                break;
            }
        }
        size_t hstop = (hend + ctx < nops) ? (hend + ctx) : nops;
        size_t old_cnt = 0, new_cnt = 0;
        for (size_t k = hstart; k < hstop; k++) {
            if (ops[k].tag != '+') {
                old_cnt++;
            }
            if (ops[k].tag != '-') {
                new_cnt++;
            }
        }
        size_t old_start = old_cnt ? ops[hstart].old_ln : 0u;
        size_t new_start = new_cnt ? ops[hstart].new_ln : 0u;
        sb_append(&sb, "@@ -");
        sb_append_i64(&sb, (int64_t)old_start);
        sb_append_char(&sb, ',');
        sb_append_i64(&sb, (int64_t)old_cnt);
        sb_append(&sb, " +");
        sb_append_i64(&sb, (int64_t)new_start);
        sb_append_char(&sb, ',');
        sb_append_i64(&sb, (int64_t)new_cnt);
        sb_append(&sb, " @@\n");
        for (size_t k = hstart; k < hstop; k++) {
            sb_append_char(&sb, ops[k].tag);
            sb_append(&sb, ops[k].text);
            sb_append_char(&sb, '\n');
        }
        idx = hstop;
    }

    free(ops);
    lv_free(&a);
    lv_free(&b);
    return sb.data ? sb.data : xstrdup("");
}

/* ---- Workspace lifecycle ---- */

static void load_workspace_files(Workspace *ws) {
    for (int f = 0; f < FILE_COUNT; f++) {
        free(ws->raw_files[f]);
        ws->raw_files[f] = NULL;
    }

    if (!ws->env.demo_mode && ws->env.configs_dir[0]) {
        const char *cdirs[2] = { ws->env.configs_dir, ws->env.configs_fallback_dir };
        for (int f = 0; f < FILE_COUNT; f++) {
            const char *rel = core_file_rel_path((FileId)f);
            for (int d = 0; d < 2; d++) {
                if (!cdirs[d][0]) {
                    continue;
                }
                char p[SLDA_MAX_PATH];
                core_join_path(p, sizeof(p), cdirs[d], rel);
                if (core_file_exists(p)) {
                    ws->raw_files[f] = core_read_file_utf8(p, NULL);
                    break;
                }
            }
        }
    }

    for (int f = 0; f < 3; f++) {
        core_parse_config_yaml(ws, f, ws->raw_files[f]);
    }
    core_parse_apikey_yaml(ws, ws->raw_files[FILE_APIKEY]);
}

void core_workspace_set_lang(Workspace *ws, UiLang lang) {
    if (!ws) {
        return;
    }
    ws->lang = (lang == LANG_EN) ? LANG_EN : LANG_ZH;
    core_env_localize(&ws->env, ws->lang);
    for (uint16_t i = 0; i < ws->meta.module_count && i < SLDA_MAX_MODULES; i++) {
        if (ws->env.demo_mode) {
            copy_str(ws->modules[i].status_msg, sizeof(ws->modules[i].status_msg),
                     ws->lang == LANG_EN ? "Demo Loaded" : "演示模式已加载");
        } else if (ws->modules[i].installed) {
            copy_str(ws->modules[i].status_msg, sizeof(ws->modules[i].status_msg),
                     ws->lang == LANG_EN ? "Installed" : "已安装");
        } else {
            copy_str(ws->modules[i].status_msg, sizeof(ws->modules[i].status_msg),
                     ws->lang == LANG_EN ? "Not Installed" : "未安装");
        }
    }
}

bool core_workspace_init(Workspace *ws, const char *custom_dir, bool force_demo) {
    memset(ws, 0, sizeof(*ws));
    if (!core_meta_load(&ws->meta)) {
        return false;
    }
    ws->baseline_vals = (char **)calloc(ws->meta.field_count, sizeof(char *));
    ws->current_vals = (char **)calloc(ws->meta.field_count, sizeof(char *));
    if (!ws->baseline_vals || !ws->current_vals) {
        core_workspace_free(ws);
        return false;
    }
    core_detect_env(custom_dir, force_demo, &ws->env);
    core_detect_modules(&ws->env, &ws->meta, ws->modules);
    load_workspace_files(ws);
    core_workspace_set_lang(ws, core_detect_lang(ws));
    return true;
}

bool core_workspace_reload(Workspace *ws, const char *custom_dir, bool force_demo) {
    core_detect_env(custom_dir, force_demo, &ws->env);
    core_detect_modules(&ws->env, &ws->meta, ws->modules);
    load_workspace_files(ws);
    core_workspace_set_lang(ws, core_detect_lang(ws));
    return true;
}

void core_workspace_free(Workspace *ws) {
    if (ws->baseline_vals) {
        for (uint16_t i = 0; i < ws->meta.field_count; i++) {
            free(ws->baseline_vals[i]);
        }
        free(ws->baseline_vals);
    }
    if (ws->current_vals) {
        for (uint16_t i = 0; i < ws->meta.field_count; i++) {
            free(ws->current_vals[i]);
        }
        free(ws->current_vals);
    }
    for (int f = 0; f < FILE_COUNT; f++) {
        free(ws->raw_files[f]);
        free(ws->demo_bak[f]);
    }
    core_meta_free(&ws->meta);
    memset(ws, 0, sizeof(*ws));
}

int core_find_field(const Workspace *ws, int file_idx, const char *key) {
    if (!key) {
        return -1;
    }
    for (uint16_t i = 0; i < ws->meta.field_count; i++) {
        if (ws->meta.fields[i].file_idx == file_idx &&
            strcmp(ws->meta.fields[i].key, key) == 0) {
            return (int)i;
        }
    }
    return -1;
}


int core_find_module(const MetadataStore *meta, const char *module_id) {
    if (!module_id) {
        return -1;
    }
    for (uint16_t i = 0; i < meta->module_count; i++) {
        if (str_icmp(meta->modules[i].id, module_id) == 0) {
            return (int)i;
        }
    }
    return -1;
}


const char *core_get_value(const Workspace *ws, int file_idx, const char *key) {
    int idx = core_find_field(ws, file_idx, key);
    if (idx < 0) {
        return "";
    }
    return ws->current_vals[idx] ? ws->current_vals[idx] : "";
}

bool core_set_value(Workspace *ws, int file_idx, const char *key, const char *val) {
    int idx = core_find_field(ws, file_idx, key);
    if (idx < 0) {
        return false;
    }
    set_field_str_slot(ws->current_vals, idx, val ? val : "");
    return true;
}

bool core_is_field_modified(const Workspace *ws, int field_idx) {
    if (field_idx < 0 || field_idx >= (int)ws->meta.field_count) {
        return false;
    }
    return strcmp(ws->baseline_vals[field_idx], ws->current_vals[field_idx]) != 0;
}

bool core_is_acl_modified(const Workspace *ws, int acl_idx) {
    if (acl_idx < 0 || acl_idx >= (int)ws->meta.acl_count || acl_idx >= SLDA_MAX_ACLS) {
        return false;
    }
    return ws->acl_baseline[acl_idx] != ws->acl_current[acl_idx] ||
           ws->duty_baseline[acl_idx] != ws->duty_current[acl_idx];
}

int core_modified_count(const Workspace *ws) {
    int count = 0;
    for (uint16_t i = 0; i < ws->meta.field_count; i++) {
        if (core_is_field_modified(ws, (int)i)) {
            count++;
        }
    }
    for (uint16_t i = 0; i < ws->meta.acl_count && i < SLDA_MAX_ACLS; i++) {
        if (core_is_acl_modified(ws, (int)i)) {
            count++;
        }
    }
    return count;
}

void core_reset_field_default(Workspace *ws, int field_idx) {
    if (field_idx < 0 || field_idx >= (int)ws->meta.field_count) {
        return;
    }
    set_field_str_slot(ws->current_vals, field_idx, ws->meta.fields[field_idx].default_val);
}

void core_reset_acls_default(Workspace *ws) {
    for (uint16_t i = 0; i < ws->meta.acl_count && i < SLDA_MAX_ACLS; i++) {
        ws->acl_current[i] = ws->meta.acls[i].default_enabled != 0;
        ws->duty_current[i] = ws->meta.acls[i].default_duty;
    }
}

/* ---- Backup & rollback ---- */

static void format_timestamp(char *out, size_t cap) {
    time_t now = time(NULL);
    struct tm tmv;
#ifdef _WIN32
    localtime_s(&tmv, &now);
#else
    localtime_r(&now, &tmv);
#endif
    strftime(out, cap, "%Y%m%d-%H%M%S", &tmv);
}

static bool allocate_backup_path(const char *target_path, char *out, size_t cap) {
    char stamp[32];
    format_timestamp(stamp, sizeof(stamp));
    copy_str(out, cap, target_path);
    append_str(out, cap, ".");
    append_str(out, cap, stamp);
    append_str(out, cap, ".bak");
    if (!core_file_exists(out)) {
        return true;
    }
    for (int seq = 1; seq < 1000; seq++) {
        char sbuf[16];
        core_fmt_i64(seq, sbuf, sizeof(sbuf));
        copy_str(out, cap, target_path);
        append_str(out, cap, ".");
        append_str(out, cap, stamp);
        append_str(out, cap, "-");
        append_str(out, cap, sbuf);
        append_str(out, cap, ".bak");
        if (!core_file_exists(out)) {
            return true;
        }
    }
    return false;
}

static void parse_bak_sort_key(const char *fname, size_t prefix_len,
                               char *stamp_out, size_t stamp_cap, uint64_t *seq_out) {
    size_t flen = strlen(fname);
    if (flen <= prefix_len + 4u) {
        stamp_out[0] = '\0';
        *seq_out = 0;
        return;
    }
    size_t mlen = flen - prefix_len - 4u;
    char label[64];
    if (mlen >= sizeof(label)) {
        mlen = sizeof(label) - 1u;
    }
    memcpy(label, fname + prefix_len, mlen);
    label[mlen] = '\0';
    if (mlen > 16u && label[15] == '-') {
        int64_t sq = 0;
        if (parse_i64_strict(label + 16, &sq) && sq >= 0) {
            label[15] = '\0';
            copy_str(stamp_out, stamp_cap, label);
            *seq_out = (uint64_t)sq;
            return;
        }
    }
    copy_str(stamp_out, stamp_cap, label);
    *seq_out = 0;
}

bool core_find_latest_backup(const char *configs_dir, FileId fid, char *out_path, size_t out_cap) {
    out_path[0] = '\0';
    if (!configs_dir || !*configs_dir) {
        return false;
    }
    char target[SLDA_MAX_PATH], parent[SLDA_MAX_PATH], base[128], prefix[140];
    core_join_path(target, sizeof(target), configs_dir, core_file_rel_path(fid));
    if (!path_parent(target, parent, sizeof(parent))) {
        return false;
    }
    path_basename(target, base, sizeof(base));
    copy_str(prefix, sizeof(prefix), base);
    append_str(prefix, sizeof(prefix), ".");
    size_t plen = strlen(prefix);

    StrList files;
    sl_init(&files);
    list_dir_entries(parent, false, &files);

    char best_name[256] = { 0 };
    char best_stamp[64] = { 0 };
    uint64_t best_seq = 0;

    for (size_t i = 0; i < files.count; i++) {
        const char *fn = files.items[i];
        if (!starts_with_ci(fn, prefix) || !ends_with_ci(fn, ".bak")) {
            continue;
        }
        char st[64];
        uint64_t sq = 0;
        parse_bak_sort_key(fn, plen, st, sizeof(st), &sq);
        if (!st[0]) {
            continue;
        }
        int cmp = strcmp(st, best_stamp);
        if (!best_name[0] || cmp > 0 || (cmp == 0 && sq > best_seq) ||
            (cmp == 0 && sq == best_seq && strcmp(fn, best_name) > 0)) {
            copy_str(best_stamp, sizeof(best_stamp), st);
            best_seq = sq;
            copy_str(best_name, sizeof(best_name), fn);
        }
    }
    sl_free(&files);

    if (!best_name[0]) {
        return false;
    }
    core_join_path(out_path, out_cap, parent, best_name);
    return true;
}

static bool file_is_enabled_for_save(const Workspace *ws, FileId fid) {
    if (fid == FILE_ECHO) {
        return is_module_installed(ws, "echo");
    }
    if (fid == FILE_HITINF) {
        return is_module_installed(ws, "hitinf");
    }
    return true;
}

bool core_save_all(Workspace *ws, char *report_buf, size_t report_cap) {
    int saved = 0, backups = 0, skipped = 0;
    bool all_ok = true;

    for (int f = 0; f < FILE_COUNT; f++) {
        FileId fid = (FileId)f;
        if (!file_is_enabled_for_save(ws, fid)) {
            skipped++;
            continue;
        }
        char *base_txt = core_render_file(ws, fid, true);
        char *curr_txt = core_render_file(ws, fid, false);
        bool changed = (strcmp(base_txt, curr_txt) != 0);

        if (ws->env.demo_mode) {
            if (changed) {
                free(ws->demo_bak[f]);
                ws->demo_bak[f] = xstrdup(base_txt);
                free(ws->raw_files[f]);
                ws->raw_files[f] = xstrdup(curr_txt);
                backups++;
                saved++;
            }
        } else {
            char target[SLDA_MAX_PATH];
            core_join_path(target, sizeof(target), ws->env.configs_dir, core_file_rel_path(fid));
            bool exists = core_file_exists(target);
            if (!exists || changed) {
                if (exists) {
                    char bak_path[SLDA_MAX_PATH];
                    if (!allocate_backup_path(target, bak_path, sizeof(bak_path)) ||
                        !copy_file_raw(target, bak_path)) {
                        all_ok = false;
                        free(base_txt);
                        free(curr_txt);
                        continue;
                    }
                    backups++;
                }
                if (!core_atomic_write_bytes(target, (const uint8_t *)curr_txt, strlen(curr_txt))) {
                    all_ok = false;
                    free(base_txt);
                    free(curr_txt);
                    continue;
                }
                free(ws->raw_files[f]);
                ws->raw_files[f] = xstrdup(curr_txt);
                saved++;
            }
        }
        free(base_txt);
        free(curr_txt);
    }

    if (all_ok) {
        for (uint16_t i = 0; i < ws->meta.field_count; i++) {
            set_field_str_slot(ws->baseline_vals, i, ws->current_vals[i]);
        }
        for (uint16_t i = 0; i < ws->meta.acl_count && i < SLDA_MAX_ACLS; i++) {
            ws->acl_baseline[i] = ws->acl_current[i];
            ws->duty_baseline[i] = ws->duty_current[i];
        }
    }

    if (report_buf && report_cap > 0) {
        char n1[16], n2[16], n3[16];
        core_fmt_i64(saved, n1, sizeof(n1));
        core_fmt_i64(backups, n2, sizeof(n2));
        core_fmt_i64(skipped, n3, sizeof(n3));
        if (ws->lang == LANG_EN) {
            copy_str(report_buf, report_cap, ws->env.demo_mode ? "[Demo] Saved " : "Saved ");
            append_str(report_buf, report_cap, n1);
            append_str(report_buf, report_cap, " file(s), created ");
            append_str(report_buf, report_cap, n2);
            append_str(report_buf, report_cap, " .bak backup(s), skipped ");
            append_str(report_buf, report_cap, n3);
            append_str(report_buf, report_cap, " uninstalled module file(s).");
        } else {
            copy_str(report_buf, report_cap, ws->env.demo_mode ? "演示模式已保存 " : "已保存 ");
            append_str(report_buf, report_cap, n1);
            append_str(report_buf, report_cap, " 个文件，生成 ");
            append_str(report_buf, report_cap, n2);
            append_str(report_buf, report_cap, " 份 .bak 备份，跳过 ");
            append_str(report_buf, report_cap, n3);
            append_str(report_buf, report_cap, " 个未安装模块文件。");
        }
    }
    return all_ok;
}

bool core_restore_all_latest_backups(Workspace *ws, char *report_buf, size_t report_cap) {
    int restored = 0;
    for (int f = 0; f < FILE_COUNT; f++) {
        FileId fid = (FileId)f;
        if (ws->env.demo_mode) {
            if (ws->demo_bak[f]) {
                free(ws->raw_files[f]);
                ws->raw_files[f] = xstrdup(ws->demo_bak[f]);
                if (f < 3) {
                    core_parse_config_yaml(ws, f, ws->raw_files[f]);
                } else {
                    core_parse_apikey_yaml(ws, ws->raw_files[f]);
                }
                restored++;
            }
            continue;
        }
        char bak_path[SLDA_MAX_PATH];
        if (!core_find_latest_backup(ws->env.configs_dir, fid, bak_path, sizeof(bak_path))) {
            continue;
        }
        char target[SLDA_MAX_PATH];
        core_join_path(target, sizeof(target), ws->env.configs_dir, core_file_rel_path(fid));
        if (copy_file_raw(bak_path, target)) {
            free(ws->raw_files[f]);
            ws->raw_files[f] = core_read_file_utf8(target, NULL);
            if (f < 3) {
                core_parse_config_yaml(ws, f, ws->raw_files[f]);
            } else {
                core_parse_apikey_yaml(ws, ws->raw_files[f]);
            }
            restored++;
        }
    }
    if (report_buf && report_cap > 0) {
        if (restored == 0) {
            copy_str(report_buf, report_cap,
                     ws->lang == LANG_EN ? "No .bak backup files found to restore."
                                         : "未找到可恢复的 .bak 备份文件。");
        } else {
            char nb[16];
            core_fmt_i64(restored, nb, sizeof(nb));
            if (ws->lang == LANG_EN) {
                copy_str(report_buf, report_cap, "Restored ");
                append_str(report_buf, report_cap, nb);
                append_str(report_buf, report_cap, " config file(s) from the latest .bak backup.");
            } else {
                copy_str(report_buf, report_cap, "已从最新 .bak 备份恢复 ");
                append_str(report_buf, report_cap, nb);
                append_str(report_buf, report_cap, " 个配置文件。");
            }
        }
    }
    return restored > 0;
}

/* ---- Dynamic endpoint URL & status resolver ---- */

static const char *normalize_display_host(const char *bind) {
    if (!bind || !*bind || strcmp(bind, "0.0.0.0") == 0 ||
        strcmp(bind, "::") == 0 || strcmp(bind, "[::]") == 0 ||
        strcmp(bind, "*") == 0) {
        return "127.0.0.1";
    }
    return bind;
}

static void fmt_host_port(const char *host, int64_t port, char *out, size_t cap) {
    char pbuf[16];
    core_fmt_i64(port, pbuf, sizeof(pbuf));
    if (strchr(host, ':') && host[0] != '[') {
        copy_str(out, cap, "[");
        append_str(out, cap, host);
        append_str(out, cap, "]:");
    } else {
        copy_str(out, cap, host);
        append_str(out, cap, ":");
    }
    append_str(out, cap, pbuf);
}

static bool get_bool_or_def(const Workspace *ws, int file_idx, const char *key, bool def) {
    const char *s = core_get_value(ws, file_idx, key);
    bool bv = def;
    if (s && s[0]) {
        parse_bool_str(s, &bv);
    }
    return bv;
}

static int64_t get_int_or_def(const Workspace *ws, int file_idx, const char *key, int64_t def) {
    const char *s = core_get_value(ws, file_idx, key);
    int64_t iv = def;
    if (s && s[0]) {
        parse_i64_strict(s, &iv);
    }
    return iv;
}

void core_resolve_route(const Workspace *ws, int route_idx, RouteView *out) {
    memset(out, 0, sizeof(*out));
    if (route_idx < 0 || route_idx >= (int)ws->meta.route_count) {
        return;
    }
    const RouteMeta *r = &ws->meta.routes[route_idx];

    int64_t http_port = get_int_or_def(ws, FILE_SLDATA, "http_port", 8081);
    const char *tls_mode = core_get_value(ws, FILE_SLDATA, "tls_mode");
    if (!tls_mode[0]) {
        tls_mode = "optional";
    }
    bool ctrl_on = get_bool_or_def(ws, FILE_SLDATA, "control_enabled", false);
    const char *ctrl_tr = core_get_value(ws, FILE_SLDATA, "control_transport");
    if (!ctrl_tr[0]) {
        ctrl_tr = "http";
    }
    bool danger_on = get_bool_or_def(ws, FILE_SLDATA, "danger_zone_enabled", false);
    bool replay_on = get_bool_or_def(ws, FILE_SLDATA, "round_replay", true);
    const char *webdav_url = core_get_value(ws, FILE_SLDATA, "webdav_url");

    const char *echo_bind = normalize_display_host(core_get_value(ws, FILE_ECHO, "bind_address"));
    int64_t echo_port = get_int_or_def(ws, FILE_ECHO, "voice_port", 8082);
    bool echo_bridge = get_bool_or_def(ws, FILE_ECHO, "sl_data_api_bridge_enabled", true);
    bool hitinf_bridge = get_bool_or_def(ws, FILE_HITINF, "sl_data_api_bridge_enabled", true);

    bool tls_req = (str_icmp(tls_mode, "required") == 0);
    bool tls_off = (str_icmp(tls_mode, "off") == 0);
    const char *http_scheme = tls_req ? "https" : "http";
    const char *ws_scheme = tls_req ? "wss" : "ws";

    char core_addr[128], echo_addr[128];
    fmt_host_port("127.0.0.1", http_port, core_addr, sizeof(core_addr));
    fmt_host_port(echo_bind, echo_port, echo_addr, sizeof(echo_addr));

    bool en = (ws->lang == LANG_EN);
    /* Resolve full URL */
    if (strcmp(r->id, "ext_displaykit_internal") == 0) {
        copy_str(out->resolved_url, sizeof(out->resolved_url),
                 en ? "In-process rendering (no standalone HTTP endpoint)"
                    : "进程内渲染（无独立 HTTP 端点）");
    } else if (strcmp(r->id, "ext_webdav_outbound") == 0) {
        copy_str(out->resolved_url, sizeof(out->resolved_url),
                 webdav_url[0] ? webdav_url : (en ? "webdav_url not set" : "未配置 webdav_url"));
    } else if (strcmp(r->id, "echo_ws") == 0 || strcmp(r->id, "acl_voice_ws") == 0) {
        copy_str(out->resolved_url, sizeof(out->resolved_url), "ws://");
        append_str(out->resolved_url, sizeof(out->resolved_url), echo_addr);
        append_str(out->resolved_url, sizeof(out->resolved_url), "/ws");
    } else if (strcmp(r->id, "echo_status") == 0 || strcmp(r->id, "acl_voice_status") == 0) {
        copy_str(out->resolved_url, sizeof(out->resolved_url), "http://");
        append_str(out->resolved_url, sizeof(out->resolved_url), echo_addr);
        append_str(out->resolved_url, sizeof(out->resolved_url), "/status");
    } else if (strcmp(r->id, "echo_health") == 0) {
        copy_str(out->resolved_url, sizeof(out->resolved_url), "http://");
        append_str(out->resolved_url, sizeof(out->resolved_url), echo_addr);
        append_str(out->resolved_url, sizeof(out->resolved_url), "/health");
    } else if (strcmp(r->id, "acl_ws_subscribe_events") == 0) {
        copy_str(out->resolved_url, sizeof(out->resolved_url), ws_scheme);
        append_str(out->resolved_url, sizeof(out->resolved_url), "://");
        append_str(out->resolved_url, sizeof(out->resolved_url), core_addr);
        append_str(out->resolved_url, sizeof(out->resolved_url), "/control/ws");
    } else {
        copy_str(out->resolved_url, sizeof(out->resolved_url),
                 (strcmp(r->method, "WS") == 0) ? ws_scheme : http_scheme);
        append_str(out->resolved_url, sizeof(out->resolved_url), "://");
        append_str(out->resolved_url, sizeof(out->resolved_url), core_addr);
        append_str(out->resolved_url, sizeof(out->resolved_url), r->path);
    }

    /* Resolve status */
    bool mod_ok = (strcmp(r->module_id, "core") == 0) || is_module_installed(ws, r->module_id);
    if (!mod_ok) {
        copy_str(out->status_label, sizeof(out->status_label), en ? "Not Inst." : "未安装");
        copy_str(out->status_reason, sizeof(out->status_reason),
                 en ? "Corresponding module is not installed" : "对应模块未安装");
        return;
    }

    bool has_cfg = (r->toggle_file_idx >= 0 && r->toggle_key[0]);
    bool cfg_on = has_cfg ? get_bool_or_def(ws, r->toggle_file_idx, r->toggle_key, false) : true;
    bool has_acl = (r->acl_idx >= 0 && r->acl_idx < SLDA_MAX_ACLS);
    bool acl_on = has_acl ? ws->acl_current[r->acl_idx] : true;

    if (strcmp(r->id, "core_get_sl_data") == 0 ||
        strcmp(r->id, "core_plugins_adapted") == 0 ||
        strcmp(r->id, "core_plugins_id") == 0) {
        out->effective_enabled = true;
        copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
        copy_str(out->status_reason, sizeof(out->status_reason),
                 en ? "Core read-only listener (verify_token)" : "核心只读数据监听（verify_token）");
        return;
    }
    if (strcmp(r->id, "core_control_ws") == 0) {
        if (!ctrl_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Disabled" : "已关闭");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "control_enabled is false" : "control_enabled 为 false");
        } else if (str_icmp(ctrl_tr, "ws") != 0) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Inactive" : "未激活");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "control_transport is not ws" : "control_transport 非 ws");
        } else {
            out->effective_enabled = true;
            copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
            copy_str(out->status_reason, sizeof(out->status_reason), "control_transport=ws");
        }
        return;
    }
    if (strcmp(r->id, "ext_displaykit_internal") == 0) {
        out->effective_enabled = true;
        copy_str(out->status_label, sizeof(out->status_label), en ? "Loaded" : "已加载");
        copy_str(out->status_reason, sizeof(out->status_reason),
                 en ? "In-process HUD extension module" : "进程内 HUD 扩展模块");
        return;
    }
    if (strcmp(r->id, "ext_webdav_outbound") == 0) {
        if (!cfg_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Disabled" : "已关闭");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "webdav_upload_enabled is false" : "webdav_upload_enabled 为 false");
        } else if (!webdav_url[0]) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Pending" : "待配置");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "webdav_url is empty" : "尚未填写 webdav_url");
        } else if (!starts_with_ci(webdav_url, "https://")) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "HTTPS Req." : "需 HTTPS");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "webdav_url must start with https://" : "webdav_url 必须为 https://");
        } else {
            out->effective_enabled = true;
            copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "Outbound HTTPS upload ready" : "出站 HTTPS 上传已就绪");
        }
        return;
    }
    if (strcmp(r->id, "acl_voice_ws") == 0 || strcmp(r->id, "acl_voice_status") == 0) {
        if (!is_module_installed(ws, "echo")) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Not Inst." : "未安装");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "EchoExpress not installed" : "EchoExpress 未安装");
        } else if (!echo_bridge) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Unbridged" : "未桥接");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "sl_data_api_bridge_enabled is false" : "未开启 sl_data_api_bridge_enabled");
        } else if (!acl_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "ACL Off" : "目录禁用");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "Disabled in endpoint_catalog" : "endpoint_catalog 已禁用");
        } else {
            out->effective_enabled = true;
            copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
            copy_str(out->status_reason, sizeof(out->status_reason),
                     en ? "EchoExpress bridged & ACL enabled" : "EchoExpress 已桥接且目录允许");
        }
        return;
    }
    if (strcmp(r->id, "hitinf_plugins_view") == 0) {
        if (!cfg_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Disabled" : "已关闭");
        } else if (!hitinf_bridge) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Unbridged" : "未桥接");
        } else {
            out->effective_enabled = true;
            copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
        }
        return;
    }
    if (strcmp(r->id, "hitinf_adapted_actions") == 0) {
        if (!cfg_on || !ctrl_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Disabled" : "已关闭");
        } else if (!hitinf_bridge) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Unbridged" : "未桥接");
        } else if (!acl_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "ACL Off" : "目录禁用");
        } else {
            out->effective_enabled = true;
            copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
        }
        return;
    }
    if (strcmp(r->id, "replay_danger_endpoints") == 0) {
        if (!replay_on || !ctrl_on || !danger_on || !cfg_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Disabled" : "已关闭");
        } else if (!is_module_installed(ws, "danger")) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Missing Dep" : "缺少依赖");
        } else if (tls_off) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "TLS Req." : "需 TLS");
        } else {
            out->effective_enabled = true;
            copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
        }
        return;
    }
    if (strcmp(r->module_id, "danger") == 0 && strcmp(r->id, "acl_files") != 0) {
        if (!ctrl_on || !danger_on || !cfg_on) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "Disabled" : "已关闭");
        } else if (tls_off) {
            copy_str(out->status_label, sizeof(out->status_label), en ? "TLS Req." : "需 TLS");
        } else {
            out->effective_enabled = true;
            copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
        }
        return;
    }
    if (strcmp(r->module_id, "echo") == 0 || strcmp(r->module_id, "hitinf") == 0) {
        out->effective_enabled = cfg_on;
        copy_str(out->status_label, sizeof(out->status_label),
                 cfg_on ? (en ? "Enabled" : "已启用") : (en ? "Disabled" : "已关闭"));
        return;
    }

    if (!ctrl_on) {
        copy_str(out->status_label, sizeof(out->status_label), en ? "Disabled" : "已关闭");
        copy_str(out->status_reason, sizeof(out->status_reason),
                 en ? "control_enabled is false" : "control_enabled 为 false");
    } else if (!acl_on) {
        copy_str(out->status_label, sizeof(out->status_label), en ? "ACL Off" : "目录禁用");
        copy_str(out->status_reason, sizeof(out->status_reason),
                 en ? "Disabled in endpoint_catalog" : "endpoint_catalog 已禁用");
    } else if (strcmp(r->id, "acl_ws_subscribe_events") == 0 && str_icmp(ctrl_tr, "ws") != 0) {
        copy_str(out->status_label, sizeof(out->status_label), en ? "WS Mode" : "需 WS 模式");
        copy_str(out->status_reason, sizeof(out->status_reason),
                 en ? "control_transport must be ws" : "control_transport 需为 ws");
    } else {
        out->effective_enabled = true;
        copy_str(out->status_label, sizeof(out->status_label), en ? "Enabled" : "已启用");
        copy_str(out->status_reason, sizeof(out->status_reason),
                 en ? "Control enabled & ACL allowed" : "控制面已开启且目录允许");
    }
}

/* ---- Release asset selection ---- */

int core_select_release_asset(const ReleaseAssetInfo *assets, int count,
                              const char *asset_prefix, bool is_15) {
    int best_idx = -1;
    int best_score = -10000;
    size_t plen = strlen(asset_prefix);

    for (int i = 0; i < count; i++) {
        const char *name = assets[i].name;
        if (!name || !starts_with_ci(name, asset_prefix)) {
            continue;
        }
        bool is_dll = ends_with_ci(name, ".dll");
        bool is_zip = ends_with_ci(name, ".zip");
        if (!is_dll && !is_zip) {
            continue;
        }
        if (ends_with_ci(name, ".sha256") || ends_with_ci(name, ".sha256.txt")) {
            continue;
        }
        bool has15 = contains_ci(name, "15.0") || contains_ci(name, "15.x") ||
                     contains_ci(name, "sl15") || contains_ci(name, "labapi2");
        bool has14 = contains_ci(name, "14.") || contains_ci(name, "14x") ||
                     contains_ci(name, "sl14") || contains_ci(name, "labapi1");
        int score = is_dll ? 20 : 10;
        if (is_15) {
            if (has15 && !has14) score += 50;
            else if (has14 && !has15) score -= 50;
        } else {
            if (has14 && !has15) score += 50;
            else if (has15 && !has14) score -= 50;
        }
        char next = name[plen];
        if (next == '.' || next == '-' || next == '_') {
            score += 5;
        }
        if (best_idx < 0 || score > best_score) {
            best_idx = i;
            best_score = score;
        }
    }
    return best_idx;
}

int core_select_checksum_asset(const ReleaseAssetInfo *assets, int count,
                               const char *primary_name) {
    char s1[320], s2[320];
    copy_str(s1, sizeof(s1), primary_name);
    append_str(s1, sizeof(s1), ".sha256");
    copy_str(s2, sizeof(s2), primary_name);
    append_str(s2, sizeof(s2), ".sha256.txt");
    for (int i = 0; i < count; i++) {
        if (assets[i].name && (str_icmp(assets[i].name, s1) == 0 || str_icmp(assets[i].name, s2) == 0)) {
            return i;
        }
    }
    return -1;
}

/* ---- Minimal JSON helpers shared by WinHTTP and Linux curl clients ---- */

static const char *json_parse_str_local(const char *p, char *out, size_t cap) {
    if (!p || *p != '"') {
        return NULL;
    }
    p++;
    size_t o = 0;
    while (*p && *p != '"') {
        if (*p == '\\' && p[1]) {
            p++;
            char c = *p;
            if (c == 'n') c = '\n';
            else if (c == 'r') c = '\r';
            else if (c == 't') c = '\t';
            if (o + 1u < cap) out[o++] = c;
        } else {
            if (o + 1u < cap) out[o++] = *p;
        }
        p++;
    }
    if (cap > 0) out[o] = '\0';
    return (*p == '"') ? (p + 1) : p;
}

bool core_json_extract_string(const char *json, const char *key, char *out, size_t cap) {
    if (!json || !key || !out || cap == 0) {
        return false;
    }
    out[0] = '\0';
    char pat[64];
    pat[0] = '"';
    copy_str(pat + 1, sizeof(pat) - 2, key);
    append_str(pat, sizeof(pat), "\"");
    const char *p = strstr(json, pat);
    if (!p) {
        return false;
    }
    p += strlen(pat);
    while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') {
        p++;
    }
    if (*p != ':') {
        return false;
    }
    p++;
    while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') {
        p++;
    }
    if (*p != '"') {
        return false;
    }
    return json_parse_str_local(p, out, cap) != NULL;
}

int core_parse_release_assets(const char *json, ParsedReleaseAsset *out, int max_count) {
    if (!json || !out || max_count <= 0) {
        return 0;
    }
    const char *arr = strstr(json, "\"assets\"");
    if (!arr) {
        return 0;
    }
    arr = strchr(arr, '[');
    if (!arr) {
        return 0;
    }
    int count = 0;
    const char *p = arr + 1;
    while (*p && *p != ']' && count < max_count) {
        const char *obj = strchr(p, '{');
        if (!obj) {
            break;
        }
        int depth = 1;
        const char *q = obj + 1;
        bool in_str = false;
        while (*q && depth > 0) {
            if (in_str) {
                if (*q == '\\' && q[1]) {
                    q += 2;
                    continue;
                }
                if (*q == '"') {
                    in_str = false;
                }
            } else {
                if (*q == '"') {
                    in_str = true;
                } else if (*q == '{') {
                    depth++;
                } else if (*q == '}') {
                    depth--;
                }
            }
            q++;
        }
        if (depth != 0) {
            break;
        }
        size_t olen = (size_t)(q - obj);
        char *slice = xstrndup(obj, olen);
        if (!slice) {
            break;
        }
        out[count].name[0] = '\0';
        out[count].url[0] = '\0';
        if (core_json_extract_string(slice, "name", out[count].name, sizeof(out[count].name)) &&
            core_json_extract_string(slice, "browser_download_url", out[count].url, sizeof(out[count].url))) {
            count++;
        }
        free(slice);
        p = q;
    }
    return count;
}
