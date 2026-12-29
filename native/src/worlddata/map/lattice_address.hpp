#pragma once

#include <cstdint>

namespace khaoz::worlddata::map {

struct lattice_address {
    std::int64_t x;
    std::int64_t z;
    std::int32_t denominator;

    bool operator==(const lattice_address&) const noexcept = default;
};

} // namespace khaoz::worlddata::map
