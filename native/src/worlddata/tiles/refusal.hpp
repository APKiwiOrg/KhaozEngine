#pragma once

#include "khaoz/khaoz_tiles.h"

#include <memory>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

struct refusal_field {
    uint16_t tag;
    uint8_t type;
    bool present;
    std::span<const uint8_t> bytes;
};

using refusal_bytes = std::vector<uint8_t>;
using refusal_owner = std::shared_ptr<const refusal_bytes>;
using detail_allocator = refusal_owner (*)(refusal_bytes&& bytes);

[[nodiscard]] refusal_owner allocate_detail(refusal_bytes&& bytes);
[[nodiscard]] khaoz_status build_refusal(khaoz_tiles_refusal& result, khaoz_tiles_refusal summary,
                                         std::span<const refusal_field> fields,
                                         detail_allocator allocate = allocate_detail);
[[nodiscard]] khaoz_status read_detail(khaoz_worldstore_token token, std::span<uint8_t> dst, uint32_t& required);
[[nodiscard]] khaoz_status release_detail(khaoz_worldstore_token token);

} // namespace khaoz::worlddata::tiles
