#include "lzss.h"

size_t lzss_decompress(const uint8_t *src, size_t src_len, uint8_t *dst, size_t dst_cap) {
    size_t sp = 0;
    size_t dp = 0;
    while (sp < src_len) {
        uint8_t flags = src[sp++];
        for (int b = 0; b < 8 && sp < src_len; b++) {
            if (flags & (1u << b)) {
                if (sp + 2 > src_len) {
                    return 0;
                }
                uint8_t lo = src[sp++];
                uint8_t hi = src[sp++];
                size_t dist = (((size_t)(hi & 0xF0u) << 4) | lo) + 1u;
                size_t len = (size_t)(hi & 0x0Fu) + 3u;
                if (dist > dp || dp + len > dst_cap) {
                    return 0;
                }
                for (size_t i = 0; i < len; i++) {
                    dst[dp + i] = dst[dp + i - dist];
                }
                dp += len;
            } else {
                if (dp >= dst_cap) {
                    return 0;
                }
                dst[dp++] = src[sp++];
            }
        }
    }
    return dp;
}

size_t lzss_compress(const uint8_t *src, size_t src_len, uint8_t *dst, size_t dst_cap) {
    size_t sp = 0;
    size_t dp = 0;
    while (sp < src_len) {
        if (dp >= dst_cap) {
            return 0;
        }
        size_t flag_pos = dp++;
        uint8_t flags = 0;
        for (int b = 0; b < 8 && sp < src_len; b++) {
            size_t best_len = 0;
            size_t best_dist = 0;
            size_t win_start = (sp > 4096u) ? (sp - 4096u) : 0u;
            size_t max_len = src_len - sp;
            if (max_len > 18u) {
                max_len = 18u;
            }
            if (max_len >= 3u) {
                for (size_t pos = sp; pos > win_start; ) {
                    pos--;
                    size_t len = 0;
                    while (len < max_len && src[pos + len] == src[sp + len]) {
                        len++;
                    }
                    if (len >= 3u && len > best_len) {
                        best_len = len;
                        best_dist = sp - pos;
                        if (best_len == 18u) {
                            break;
                        }
                    }
                }
            }
            if (best_len >= 3u) {
                if (dp + 2 > dst_cap) {
                    return 0;
                }
                size_t d = best_dist - 1u;
                dst[dp++] = (uint8_t)(d & 0xFFu);
                dst[dp++] = (uint8_t)(((d >> 4) & 0xF0u) | ((best_len - 3u) & 0x0Fu));
                flags |= (uint8_t)(1u << b);
                sp += best_len;
            } else {
                if (dp >= dst_cap) {
                    return 0;
                }
                dst[dp++] = src[sp++];
            }
        }
        dst[flag_pos] = flags;
    }
    return dp;
}
