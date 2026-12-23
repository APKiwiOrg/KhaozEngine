#pragma once

#include <cstdint>

namespace khaoz::worlddata::tiles {

struct region_coord {
    std::int32_t rx = 0;
    std::int32_t rz = 0;
    bool operator==(const region_coord&) const = default;
};

// NOLINTNEXTLINE(performance-enum-size): edited GroundMaterialKind values retain their signed 32-bit representation.
enum class material_kind : std::int32_t { ground, water };
// NOLINTNEXTLINE(performance-enum-size): relief diagnostics report the original signed 32-bit value.
enum class anti_tiling : std::int32_t { none, offset, rotate };

} // namespace khaoz::worlddata::tiles
