#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

void khaoz_hacl_sha256(const void* input, size_t length, void* digest, bool force_split_updates);
/// Folds `count` blocks of 64 bytes into a state of eight words.
void khaoz_hacl_sha256_blocks(uint32_t* state, const void* blocks, size_t count);

#ifdef __cplusplus
}
#endif
