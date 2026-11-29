#pragma once

#include "physics/world/cost_probe.hpp"

#include "khaoz/khaoz_shapes.h"

#include <span>
#include <vector>

namespace khaoz::physics {

struct AuthoredPlane {
    khaoz_vec3 a, b, c;
    int side(khaoz_vec3 point) const;
};

bool has_authored_volume(std::span<const khaoz_vec3> points);
CostVector<uint32_t> authored_hull_corners(std::span<const khaoz_vec3> points);

} // namespace khaoz::physics
