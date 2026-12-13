#include "khaoz/khaoz_tiles.h"

#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/refusal.hpp"
#include "worlddata/tiles/wire.hpp"

#include <cstring>

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

khaoz_status KHAOZ_CALL khaoz_tiles_hash_bytes(const khaoz_tiles_byte_view* input, khaoz_tiles_digest256* digest) {
    const khaoz::fp::FpScope scope;
    if (!valid_span(digest, 1))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto status = khaoz::abi::guard([&]() -> khaoz_status {
        std::span<const uint8_t> bytes;
        if (const auto checked = byte_view(input, bytes); checked != KHAOZ_OK)
            return checked;
        const auto hashed = sha256(std::as_bytes(bytes));
        std::memcpy(digest->bytes, hashed.data(), hashed.size());
        return KHAOZ_OK;
    });
    if (status != KHAOZ_OK)
        *digest = {};
    return status;
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_refusal(khaoz_worldstore_token detail, uint8_t* dst, uint32_t capacity,
                                                 uint32_t* required) {
    const khaoz::fp::FpScope scope;
    if (!valid_span(required, 1))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const bool valid_destination = valid_span(dst, capacity) && !overlaps({dst, capacity}, required);
    *required = 0;
    if (!valid_destination)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&] { return read_detail(detail, {dst, capacity}, *required); });
}

khaoz_status KHAOZ_CALL khaoz_tiles_release_refusal(khaoz_worldstore_token detail) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return release_detail(detail); });
}
