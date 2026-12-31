#pragma once

#include "product_read.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

struct scene_pick_inputs;

/// World metres on one plane. The direction need not have unit length.
struct ray_request {
    std::int32_t plane;
    vec3 origin, direction;
    float max_metres;
};

/// Clear when the ray meets no ground.
struct ray_hit {
    bool found;
    tile_coord tile;
    vec3 point;
    float distance_metres;
};

/// The nearest ground in the first tile along the ray that has any within the limit, NoDraw tiles included. Only a
/// tile that the ray reaches is read, and a read that fails records an outcome and finds nothing.
[[nodiscard]] ray_hit raycast_ground(const fp::FpScope& scope, const version& snapshot, const ray_request& request,
                                     product_outcome& outcome);

[[nodiscard]] ray_hit ground_hit(const fp::FpScope& scope, const product_view& view, const ray_request& request,
                                 product_outcome& outcome, const scene_pick_inputs* inputs = nullptr);

} // namespace khaoz::worlddata::tiles
