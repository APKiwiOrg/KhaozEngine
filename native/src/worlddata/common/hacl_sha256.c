#include "hacl_sha256.h"

#include <Hacl_Hash_SHA2.h>
#include <internal/Hacl_Hash_SHA2.h>

void khaoz_hacl_sha256(const void* input, size_t length, void* digest, bool force_split_updates) {
    uint8_t empty = 0;
    // The pinned HACL* API takes mutable pointers but only reads the input.
    uint8_t* bytes = (uint8_t*)(length == 0 ? &empty : input);
    if (!force_split_updates && length <= UINT32_MAX) {
        Hacl_Hash_SHA2_hash_256(bytes, (uint32_t)length, digest);
        return;
    }

    const uint32_t block_size = 64;
    const uint32_t max_blocks = force_split_updates ? 1 : UINT32_MAX / block_size;
    uint32_t state[8];
    Hacl_Hash_Core_SHA2_init_256(state);
    size_t processed = 0;
    while (length - processed >= block_size) {
        const size_t remaining_blocks = (length - processed) / block_size;
        const uint32_t blocks = remaining_blocks > max_blocks ? max_blocks : (uint32_t)remaining_blocks;
        Hacl_Hash_SHA2_update_multi_256(state, bytes + processed, blocks);
        processed += (size_t)blocks * block_size;
    }
    Hacl_Hash_SHA2_update_last_256(state, (uint64_t)processed, bytes + processed, (uint32_t)(length - processed));
    Hacl_Hash_Core_SHA2_finish_256(state, digest);
}

void khaoz_hacl_sha256_blocks(uint32_t* state, const void* blocks, size_t count) {
    // Read only, like the input above.
    uint8_t* bytes = (uint8_t*)blocks;
    while (count != 0) {
        const uint32_t step = count > UINT32_MAX / 64 ? UINT32_MAX / 64 : (uint32_t)count;
        Hacl_Hash_SHA2_update_multi_256(state, bytes, step);
        bytes += (size_t)step * 64;
        count -= step;
    }
}
