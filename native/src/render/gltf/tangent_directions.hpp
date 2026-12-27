#pragma once

#include "geometry_vertex.hpp"
#include "render/frame_math.hpp"

#include <optional>

namespace khaoz::render::gltf {

struct tangent_directions {
    frame_vec3 tangent{};
    frame_vec3 bitangent{};

    void add(const tangent_directions& face) noexcept {
        tangent = tangent + face.tangent;
        bitangent = bitangent + face.bitangent;
    }
};

[[nodiscard]] tangent_directions face_directions(frame_vec3 a, frame_vec3 b, frame_vec3 c, mesh_uv uv_a, mesh_uv uv_b,
                                                 mesh_uv uv_c) noexcept;
[[nodiscard]] frame_vec4 resolve_tangent(frame_vec3 normal, const tangent_directions& sums,
                                         std::optional<frame_vec4> source) noexcept;

} // namespace khaoz::render::gltf
