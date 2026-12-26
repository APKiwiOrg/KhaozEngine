#pragma once

#include "frame_math.hpp"
#include "frame_packers.hpp"
#include "mesh_bounds.hpp"

#include <algorithm>
#include <array>
#include <cmath>

namespace khaoz::render {

inline std::array<float, 16> absolute_shadow_transform(const rigid_shadow_source& source) noexcept {
    auto world = source.transform;
    if (source.anchored)
        for (std::size_t axis = 0; axis < source.anchor.size(); ++axis)
            world[12 + axis] = anchor_relative(source.anchor[axis], 0.0F, world[12 + axis]);
    return world;
}

inline mesh_shadow_bounds world_sphere(mesh_shadow_bounds local, std::span<const float, 16> world,
                                       bool fused) noexcept {
    const auto scale = [&](std::size_t row) {
        const auto v = xyz(world.subspan(row * 4).first<3>());
        return std::sqrt(dot(v, v));
    };
    const auto center = local.center;
    const auto positioned = transform({center[0], center[1], center[2], 1.0F}, world, fused);
    return {xyz(std::span{positioned}.first<3>()), local.radius * std::max(scale(0), std::max(scale(1), scale(2)))};
}

// Whether a box reaches into the volumes a capture takes casters from. No capture takes them all.
inline bool within_capture(frame_vec3 minimum, frame_vec3 maximum,
                           const khaoz_render_shadow_capture& capture) noexcept {
    for (std::size_t volume = 0; volume < capture.count; ++volume) {
        bool intersects = true;
        for (std::size_t axis = 0; axis < minimum.size(); ++axis)
            intersects &= capture.caster_mins[volume * 3 + axis] <= maximum[axis] &&
                          capture.caster_maxes[volume * 3 + axis] >= minimum[axis];
        if (intersects)
            return true;
    }
    return capture.count == 0;
}

inline mesh_shadow_bounds shadow_world_sphere(const rigid_shadow_source& source, mesh_shadow_bounds local,
                                              bool fused) noexcept {
    return world_sphere(local, absolute_shadow_transform(source), fused);
}

} // namespace khaoz::render
