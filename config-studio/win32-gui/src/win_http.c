#ifdef _WIN32

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>
#include <bcrypt.h>
#include <stdlib.h>
#include <string.h>

#include "win_http.h"

#ifndef WINHTTP_OPTION_REDIRECT_POLICY
#define WINHTTP_OPTION_REDIRECT_POLICY 88
#endif
#ifndef WINHTTP_OPTION_REDIRECT_POLICY_ALWAYS
#define WINHTTP_OPTION_REDIRECT_POLICY_ALWAYS 2
#endif

#define MAX_HTTP_BYTES (32u * 1024u * 1024u)
#define MAX_ASSETS 64

static void copy_s(char *dst, size_t cap, const char *src) {
    if (!dst || cap == 0) return;
    if (!src) { dst[0] = '\0'; return; }
    size_t n = strlen(src);
    if (n >= cap) n = cap - 1u;
    memcpy(dst, src, n);
    dst[n] = '\0';
}

static void append_s(char *dst, size_t cap, const char *src) {
    if (!dst || cap == 0 || !src) return;
    size_t cur = strlen(dst);
    if (cur >= cap - 1u) return;
    copy_s(dst + cur, cap - cur, src);
}

static wchar_t *to_wide(const char *s) {
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    if (n <= 0) return NULL;
    wchar_t *w = (wchar_t *)malloc((size_t)n * sizeof(wchar_t));
    if (!w) return NULL;
    MultiByteToWideChar(CP_UTF8, 0, s, -1, w, n);
    return w;
}

static uint8_t *http_get(const char *url_utf8, size_t *out_len, DWORD *out_status) {
    if (out_len) *out_len = 0;
    if (out_status) *out_status = 0;

    wchar_t *wurl = to_wide(url_utf8);
    if (!wurl) return NULL;

    wchar_t host[256] = { 0 };
    wchar_t path[1024] = { 0 };
    URL_COMPONENTS uc;
    memset(&uc, 0, sizeof(uc));
    uc.dwStructSize = sizeof(uc);
    uc.lpszHostName = host;
    uc.dwHostNameLength = 256;
    uc.lpszUrlPath = path;
    uc.dwUrlPathLength = 1024;
    if (!WinHttpCrackUrl(wurl, 0, 0, &uc)) {
        free(wurl);
        return NULL;
    }
    free(wurl);

    HINTERNET hSess = WinHttpOpen(L"SLDataAPI-Setting/1.0",
                                  WINHTTP_ACCESS_TYPE_DEFAULT_PROXY,
                                  WINHTTP_NO_PROXY_NAME,
                                  WINHTTP_NO_PROXY_BYPASS, 0);
    if (!hSess) return NULL;
    WinHttpSetTimeouts(hSess, 10000, 10000, 15000, 30000);
    DWORD policy = WINHTTP_OPTION_REDIRECT_POLICY_ALWAYS;
    WinHttpSetOption(hSess, WINHTTP_OPTION_REDIRECT_POLICY, &policy, sizeof(policy));

    HINTERNET hConn = WinHttpConnect(hSess, host, uc.nPort, 0);
    if (!hConn) {
        WinHttpCloseHandle(hSess);
        return NULL;
    }
    DWORD flags = (uc.nScheme == INTERNET_SCHEME_HTTPS) ? WINHTTP_FLAG_SECURE : 0;
    HINTERNET hReq = WinHttpOpenRequest(hConn, L"GET", path[0] ? path : L"/",
                                        NULL, WINHTTP_NO_REFERER,
                                        WINHTTP_DEFAULT_ACCEPT_TYPES, flags);
    if (!hReq) {
        WinHttpCloseHandle(hConn);
        WinHttpCloseHandle(hSess);
        return NULL;
    }

    WinHttpAddRequestHeaders(hReq, L"Accept: application/vnd.github+json\r\n",
                             (DWORD)-1, WINHTTP_ADDREQ_FLAG_ADD);

    uint8_t *buf = NULL;
    size_t len = 0, cap = 0;

    if (WinHttpSendRequest(hReq, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                           WINHTTP_NO_REQUEST_DATA, 0, 0, 0) &&
        WinHttpReceiveResponse(hReq, NULL)) {
        DWORD status = 0, sz = sizeof(status);
        WinHttpQueryHeaders(hReq, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                            WINHTTP_HEADER_NAME_BY_INDEX, &status, &sz, WINHTTP_NO_HEADER_INDEX);
        if (out_status) *out_status = status;
        if (status >= 200 && status < 300) {
            for (;;) {
                DWORD avail = 0;
                if (!WinHttpQueryDataAvailable(hReq, &avail) || avail == 0) {
                    break;
                }
                if (len + avail > MAX_HTTP_BYTES) {
                    free(buf);
                    buf = NULL;
                    len = 0;
                    break;
                }
                if (len + avail + 1u > cap) {
                    size_t ncap = cap ? cap * 2u : 16384u;
                    while (ncap < len + avail + 1u) ncap *= 2u;
                    uint8_t *nb = (uint8_t *)realloc(buf, ncap);
                    if (!nb) {
                        free(buf);
                        buf = NULL;
                        len = 0;
                        break;
                    }
                    buf = nb;
                    cap = ncap;
                }
                DWORD read = 0;
                if (!WinHttpReadData(hReq, buf + len, avail, &read) || read == 0) {
                    break;
                }
                len += read;
            }
            if (buf) {
                buf[len] = '\0';
            }
        }
    }

    WinHttpCloseHandle(hReq);
    WinHttpCloseHandle(hConn);
    WinHttpCloseHandle(hSess);
    if (out_len) *out_len = len;
    return buf;
}

static bool sha256_hex(const uint8_t *data, size_t len, char out_hex[65]) {
    BCRYPT_ALG_HANDLE hAlg = NULL;
    if (BCryptOpenAlgorithmProvider(&hAlg, BCRYPT_SHA256_ALGORITHM, NULL, 0) != 0) {
        return false;
    }
    uint8_t digest[32];
    bool ok = (BCryptHash(hAlg, NULL, 0, (PUCHAR)data, (ULONG)len, digest, 32) == 0);
    BCryptCloseAlgorithmProvider(hAlg, 0);
    if (!ok) return false;
    static const char hex[] = "0123456789abcdef";
    for (int i = 0; i < 32; i++) {
        out_hex[i * 2] = hex[(digest[i] >> 4) & 0xFu];
        out_hex[i * 2 + 1] = hex[digest[i] & 0xFu];
    }
    out_hex[64] = '\0';
    return true;
}

bool winhttp_check_updates(const MetadataStore *meta, UiLang lang, HttpResult *res) {
    bool en = (lang == LANG_EN);
    memset(res, 0, sizeof(*res));
    res->module_idx = -1;
    int checked = 0, failed = 0;

    for (uint16_t i = 0; i < meta->module_count && i < SLDA_MAX_MODULES; i++) {
        const char *repo = meta->modules[i].repo;
        bool reused = false;
        for (uint16_t j = 0; j < i; j++) {
            if (strcmp(meta->modules[j].repo, repo) == 0) {
                copy_s(res->remote_tags[i], sizeof(res->remote_tags[i]), res->remote_tags[j]);
                reused = true;
                break;
            }
        }
        if (reused) continue;

        char url[256];
        copy_s(url, sizeof(url), "https://api.github.com/repos/");
        append_s(url, sizeof(url), repo);
        append_s(url, sizeof(url), "/releases/latest");

        size_t body_len = 0;
        DWORD status = 0;
        uint8_t *body = http_get(url, &body_len, &status);
        if (body && body_len > 0) {
            if (core_json_extract_string((const char *)body, "tag_name",
                                         res->remote_tags[i], sizeof(res->remote_tags[i]))) {
                checked++;
            } else {
                failed++;
            }
            free(body);
        } else {
            free(body);
            failed++;
        }
    }

    res->ok = (checked > 0);
    if (res->ok) {
        char nb[16];
        core_fmt_i64(checked, nb, sizeof(nb));
        if (en) {
            copy_s(res->message, sizeof(res->message), "Update check complete: fetched ");
            append_s(res->message, sizeof(res->message), nb);
            append_s(res->message, sizeof(res->message), " repo(s).");
            if (failed > 0) {
                core_fmt_i64(failed, nb, sizeof(nb));
                append_s(res->message, sizeof(res->message), " (");
                append_s(res->message, sizeof(res->message), nb);
                append_s(res->message, sizeof(res->message), " failed)");
            }
        } else {
            copy_s(res->message, sizeof(res->message), "已完成检查更新，成功获取 ");
            append_s(res->message, sizeof(res->message), nb);
            append_s(res->message, sizeof(res->message), " 个仓库最新版本。");
            if (failed > 0) {
                core_fmt_i64(failed, nb, sizeof(nb));
                append_s(res->message, sizeof(res->message), "（");
                append_s(res->message, sizeof(res->message), nb);
                append_s(res->message, sizeof(res->message), " 个失败）");
            }
        }
    } else {
        copy_s(res->message, sizeof(res->message),
               en ? "Update check failed: cannot reach GitHub Releases API."
                  : "检查更新失败：无法连接 GitHub Releases API。");
    }
    return res->ok;
}

bool winhttp_fetch_module(const DetectedEnv *env, const MetadataStore *meta,
                          int module_idx, UiLang lang, HttpResult *res) {
    bool en = (lang == LANG_EN);
    memset(res, 0, sizeof(*res));
    res->module_idx = module_idx;
    if (module_idx < 0 || module_idx >= (int)meta->module_count) {
        copy_s(res->message, sizeof(res->message),
               en ? "Invalid module index." : "无效的模块索引。");
        return false;
    }
    const ModuleMeta *mod = &meta->modules[module_idx];
    if (env->demo_mode || !env->plugins_dir[0]) {
        copy_s(res->message, sizeof(res->message),
               en ? "Downloads are disabled in demo mode. Select a local LabAPI directory first."
                  : "演示模式下不执行在线写入，请先选择本地 LabAPI 目录。");
        return false;
    }

    char api_url[256];
    copy_s(api_url, sizeof(api_url), "https://api.github.com/repos/");
    append_s(api_url, sizeof(api_url), mod->repo);
    append_s(api_url, sizeof(api_url), "/releases/latest");

    size_t body_len = 0;
    DWORD status = 0;
    uint8_t *body = http_get(api_url, &body_len, &status);
    if (!body || body_len == 0) {
        free(body);
        copy_s(res->message, sizeof(res->message),
               en ? "Failed to query GitHub Release (network or rate limit)."
                  : "请求 GitHub Release 失败（网络或限流）。");
        return false;
    }

    char tag[64] = { 0 };
    core_json_extract_string((const char *)body, "tag_name", tag, sizeof(tag));
    copy_s(res->version_hint, sizeof(res->version_hint), tag);
    copy_s(res->remote_tags[module_idx], sizeof(res->remote_tags[module_idx]), tag);

    ParsedReleaseAsset *assets = (ParsedReleaseAsset *)calloc(MAX_ASSETS, sizeof(ParsedReleaseAsset));
    ReleaseAssetInfo *infos = (ReleaseAssetInfo *)calloc(MAX_ASSETS, sizeof(ReleaseAssetInfo));
    if (!assets || !infos) {
        free(assets);
        free(infos);
        free(body);
        copy_s(res->message, sizeof(res->message), en ? "Out of memory." : "内存不足。");
        return false;
    }
    int acount = core_parse_release_assets((const char *)body, assets, MAX_ASSETS);
    free(body);
    for (int i = 0; i < acount; i++) {
        infos[i].name = assets[i].name;
        infos[i].url = assets[i].url;
    }

    int best = core_select_release_asset(infos, acount, mod->asset_prefix, env->is_15);
    if (best < 0) {
        free(assets);
        free(infos);
        copy_s(res->message, sizeof(res->message),
               en ? "No matching .dll/.zip asset found for this version."
                  : "Release 中未找到匹配当前版本的 .dll/.zip 资产。");
        return false;
    }

    size_t file_len = 0;
    uint8_t *file_bytes = http_get(assets[best].url, &file_len, &status);
    if (!file_bytes || file_len == 0) {
        free(file_bytes);
        free(assets);
        free(infos);
        copy_s(res->message, sizeof(res->message),
               en ? "Failed to download module asset." : "下载模块资产失败。");
        return false;
    }

    int sha_idx = core_select_checksum_asset(infos, acount, assets[best].name);
    bool verified = false;
    if (sha_idx >= 0) {
        size_t sha_len = 0;
        uint8_t *sha_bytes = http_get(assets[sha_idx].url, &sha_len, &status);
        if (sha_bytes && sha_len >= 64) {
            char actual[65];
            if (sha256_hex(file_bytes, file_len, actual)) {
                char expected[65];
                memcpy(expected, sha_bytes, 64);
                expected[64] = '\0';
                for (int k = 0; k < 64; k++) {
                    if (expected[k] >= 'A' && expected[k] <= 'F') expected[k] += ('a' - 'A');
                }
                if (strcmp(actual, expected) != 0) {
                    free(sha_bytes);
                    free(file_bytes);
                    free(assets);
                    free(infos);
                    copy_s(res->message, sizeof(res->message),
                           en ? "SHA-256 verification failed; write aborted."
                              : "SHA-256 校验失败，已放弃写入。");
                    return false;
                }
                verified = true;
            }
        }
        free(sha_bytes);
    }

    char target_dir[SLDA_MAX_PATH];
    if (mod->is_submodule) {
        core_join_path(target_dir, sizeof(target_dir), env->plugins_dir, "modules");
    } else {
        copy_s(target_dir, sizeof(target_dir), env->plugins_dir);
    }
    char target_path[SLDA_MAX_PATH];
    core_join_path(target_path, sizeof(target_path), target_dir, assets[best].name);

    bool wrote = core_atomic_write_bytes(target_path, file_bytes, file_len);
    free(file_bytes);
    char chosen_name[192];
    copy_s(chosen_name, sizeof(chosen_name), assets[best].name);
    free(assets);
    free(infos);

    if (!wrote) {
        copy_s(res->message, sizeof(res->message),
               en ? "Failed to write to plugins directory. Check permissions."
                  : "写入插件目录失败，请检查权限。");
        return false;
    }

    res->ok = true;
    copy_s(res->target_path, sizeof(res->target_path), target_path);
    copy_s(res->message, sizeof(res->message), en ? "Downloaded " : "已下载 ");
    append_s(res->message, sizeof(res->message), chosen_name);
    if (tag[0]) {
        append_s(res->message, sizeof(res->message), " (");
        append_s(res->message, sizeof(res->message), tag);
        append_s(res->message, sizeof(res->message), ")");
    }
    if (en) {
        append_s(res->message, sizeof(res->message),
                 verified ? ", SHA-256 verified and saved." : ", saved to plugins directory.");
    } else {
        append_s(res->message, sizeof(res->message),
                 verified ? "，通过 SHA-256 校验并已写入。" : "，已写入目标目录。");
    }
    return true;
}

#endif /* _WIN32 */
