#ifndef SLDA_LZSS_H
#define SLDA_LZSS_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Decompress flag-byte grouped LZSS stream into dst[0..dst_cap).
 * Returns decompressed length, or 0 on invalid/truncated input. */
size_t lzss_decompress(const uint8_t *src, size_t src_len, uint8_t *dst, size_t dst_cap);

/* Compress src[0..src_len) into dst[0..dst_cap) using the matching LZSS format.
 * Returns compressed length, or 0 if dst_cap is insufficient. */
size_t lzss_compress(const uint8_t *src, size_t src_len, uint8_t *dst, size_t dst_cap);

#ifdef __cplusplus
}
#endif

#endif /* SLDA_LZSS_H */
