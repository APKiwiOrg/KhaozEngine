#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

void khaoz_hacl_sha256(const uint8_t* input, size_t length, uint8_t* digest, bool force_split_updates);

#ifdef __cplusplus
}
#endif
