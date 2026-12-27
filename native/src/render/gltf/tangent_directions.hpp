#pragma once

#include "geometry_vertex.hpp"
#include "render/frame_math.hpp"

#include <array>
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

[[nodiscard]] tangent_directions face_directions(const std::array<frame_vec3, 3>& positions,
                                                 const std::array<mesh_uv, 3>& uvs) noexcept;
[[nodiscard]] frame_vec4 resolve_tangent(frame_vec3 normal, const tangent_directions& sums,
                                         std::optional<frame_vec4> source) noexcept;

} // namespace khaoz::render::gltf
