#pragma once

#include "product_read.hpp"
#include "worlddata/common/sha256.hpp"

#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

struct movement_triangle {
    std::uint8_t a, b, c;
    vec3 first, second, third;
};

struct movement_cell {
    std::int32_t x, z;
    std::size_t first;
    std::uint32_t count;
};

struct ground_snapshot {
    std::vector<movement_cell> cells;
    std::vector<movement_triangle> triangles;
    float min_y = 0.0F, max_y = 0.0F;
    digest256 fingerprint, content_id;
};

struct ground_snapshot_size {
    std::uint64_t cells, triangles;
};

[[nodiscard]] ground_snapshot_size count_ground_snapshot(const version& world);

[[nodiscard]] ground_snapshot capture_ground(const fp::FpScope& scope, const version& world, bool content_id,
                                             product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
