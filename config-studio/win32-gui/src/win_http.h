#ifndef SLDA_WIN_HTTP_H
#define SLDA_WIN_HTTP_H

#include "core.h"

#ifdef _WIN32

#ifdef __cplusplus
extern "C" {
#endif

typedef struct {
    bool ok;
    int module_idx;
    char remote_tags[SLDA_MAX_MODULES][64];
    char target_path[SLDA_MAX_PATH];
    char version_hint[32];
    char message[320];
} HttpResult;

/* Check latest GitHub release tags for all modules (deduplicated by repo). */
bool winhttp_check_updates(const MetadataStore *meta, UiLang lang, HttpResult *res);

/* Download and optionally SHA-256 verify the best matching release asset for module_idx. */
bool winhttp_fetch_module(const DetectedEnv *env, const MetadataStore *meta,
                          int module_idx, UiLang lang, HttpResult *res);

#ifdef __cplusplus
}
#endif

#endif /* _WIN32 */

#endif /* SLDA_WIN_HTTP_H */
