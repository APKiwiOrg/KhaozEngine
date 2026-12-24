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

inline mesh_shadow_bounds shadow_world_sphere(const rigid_shadow_source& source, mesh_shadow_bounds local,
                                              bool fused) noexcept {
    return world_sphere(local, absolute_shadow_transform(source), fused);
}

} // namespace khaoz::render
