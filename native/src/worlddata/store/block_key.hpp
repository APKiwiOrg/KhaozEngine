#pragma once

#include <compare>
#include <cstdint>

namespace khaoz::worlddata {

struct block_key {
    uint16_t area;
    uint16_t kind;
    int32_t x;
    int32_t z;
    uint32_t index;

    auto operator<=>(const block_key&) const = default;
};

} // namespace khaoz::worlddata
