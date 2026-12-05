#pragma once

#include "khaoz/khaoz_native.h"

#include <Jolt/Jolt.h>
#include <Jolt/Math/DVec3.h>

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::physics {

inline bool mesh_cast_has_clearance(const khaoz_query& request, const khaoz_geometry_triangle& vertices,
                                    JPH::DVec3Arg translation, JPH::Vec3Arg reported_normal, float half_height) {
    const auto promote = [](khaoz_vec3 v) { return JPH::DVec3(v.x, v.y, v.z); };
    const auto start = promote(request.pose.position);
    const JPH::Vec3 direction(request.direction.x, request.direction.y, request.direction.z);
    const auto delta = JPH::DVec3(direction * request.max_distance);
    const auto reported = JPH::DVec3(reported_normal);
    constexpr double roundoff = 32 * std::numeric_limits<double>::epsilon();
    if (reported.Dot(delta) <= roundoff * reported.Abs().Dot(delta.Abs()))
        return false;

    const auto a = promote(vertices.a);
    const auto b = promote(vertices.b);
    const auto c = promote(vertices.c);
    auto normal = (c - a).Cross(b - a);
    if (normal.Dot(reported) < 0)
        normal = -normal;
    const double extent = half_height * std::abs(normal.GetY()) + request.radius * normal.Length();
    const double travel = normal.Dot(delta);
    const auto absolute_translation = start.Abs() + translation.Abs() + delta.Abs();

    // GJK can return a zero fraction within its tolerance. Prove clearance against all three
    // vertices over the entire cast before discarding this candidate.
    const auto clear = [&](JPH::DVec3Arg vertex) {
        const double projection = normal.Dot(start - translation - vertex);
        const double error = roundoff * (normal.Abs().Dot(absolute_translation + vertex.Abs()) + extent);
        return std::min(projection, projection + travel) - extent > error;
    };
    return clear(a) && clear(b) && clear(c);
}

} // namespace khaoz::physics
