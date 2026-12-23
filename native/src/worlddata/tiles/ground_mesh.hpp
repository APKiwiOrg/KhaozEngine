#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Three positions per triangle in metres from the region's southwest corner, never shared, and indices from zero.
struct ground_mesh {
    std::vector<vec3> positions;
    std::vector<std::int32_t> indices;
};

/// The drawn triangles of one region and plane, with Z outer and X inner. Empty when a read fails.
[[nodiscard]] ground_mesh build_ground_mesh(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                            std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
