#pragma once

#include "vector_math.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::tiles {

struct ray_span {
    float enter = -std::numeric_limits<float>::infinity();
    float leave = std::numeric_limits<float>::infinity();
};

struct slab {
    float low, high;
};

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the origin before the direction, as in a ray.
inline bool cut_slab(ray_span& span, float origin, float direction, slab axis) noexcept {
    if (std::isnan(origin) || std::isnan(direction))
        return false;
    if (direction == 0.F)
        return origin >= axis.low && origin <= axis.high;
    const float inverse = 1.F / direction;
    float near_side = (axis.low - origin) * inverse;
    float far_side = (axis.high - origin) * inverse;
    if (near_side > far_side)
        std::swap(near_side, far_side);
    if (near_side > span.enter)
        span.enter = near_side;
    if (far_side < span.leave)
        span.leave = far_side;
    return true;
}

inline bool intersect_box(const vec3& origin, const vec3& direction, const vec3& low, const vec3& high,
                          ray_span& span) noexcept {
    if (!cut_slab(span, origin.x, direction.x, {low.x, high.x}) ||
        !cut_slab(span, origin.y, direction.y, {low.y, high.y}) ||
        !cut_slab(span, origin.z, direction.z, {low.z, high.z}) || span.leave < 0.F || span.enter > span.leave)
        return false;
    span.enter = span.enter > 0.F ? span.enter : 0.F;
    return true;
}

} // namespace khaoz::worlddata::tiles
