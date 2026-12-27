#pragma once

#include "render/frame_math.hpp"

#include <array>

namespace khaoz::render::gltf {

using mesh_uv = std::array<float, 2>;

struct geometry_vertex {
    frame_vec3 position{};
    frame_vec3 normal{};
    frame_vec4 color{};
    mesh_uv uv{};
    frame_vec4 tangent{};
};

static_assert(sizeof(geometry_vertex) == 64);

struct mesh_corner {
    geometry_vertex value{};
    bool has_normal = false;
    bool has_tangent = false;
    bool has_color = false;
};

} // namespace khaoz::render::gltf
