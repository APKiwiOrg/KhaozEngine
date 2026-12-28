#include "weld_mesh.hpp"

#include "finite.hpp"
#include "geometry_vertex.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "tangent_directions.hpp"
#include "weld_key.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <utility>

namespace khaoz::render::gltf {

std::uint32_t weld_mesh::resolve(const mesh_corner& corner, frame_vec3 face_normal, const tangent_directions& face) {
    const weld_key key{corner};
    const auto next = static_cast<std::uint32_t>(mesh_.vertices.size());
    const auto index = slots_.resolve(key.hash(), next, [&](std::uint32_t candidate) {
        const auto& state = state_[candidate];
        return weld_key{mesh_corner{mesh_.vertices[candidate], state.has_normal, state.has_tangent, state.has_color}} ==
               key;
    });
    if (index == next) {
        auto vertex = corner.value;
        if (!corner.has_normal)
            vertex.normal = face_normal;
        mesh_.vertices.push_back(vertex);
        state_.push_back({face, corner.has_normal, corner.has_tangent, corner.has_color});
    } else {
        if (!corner.has_normal)
            mesh_.vertices[index].normal = mesh_.vertices[index].normal + face_normal;
        state_[index].sums.add(face);
    }
    return index;
}

void weld_mesh::add(const std::array<mesh_corner, 3>& triangle) {
    const auto& [a, b, c] = triangle;
    const auto face_normal = cross(b.value.position - a.value.position, c.value.position - a.value.position);
    const auto face =
        face_directions({a.value.position, b.value.position, c.value.position}, {a.value.uv, b.value.uv, c.value.uv});
    for (const auto& corner : triangle)
        mesh_.indices.push_back(resolve(corner, face_normal, face));
}

rigid_mesh weld_mesh::finish() {
    for (std::size_t i = 0; i < mesh_.vertices.size(); ++i) {
        auto& vertex = mesh_.vertices[i];
        const float length = dot(vertex.normal, vertex.normal);
        vertex.normal = length > 1e-12F ? vertex.normal / std::sqrt(length) : frame_vec3{0, 1, 0};
        const auto& state = state_[i];
        vertex.tangent = resolve_tangent(vertex.normal, state.sums,
                                         state.has_tangent ? std::optional{vertex.tangent} : std::nullopt);
        if (!finite(vertex.normal) || !finite(vertex.tangent))
            refuse(refusal_reason::arithmetic_overflow, {}, i);
    }
    return std::move(mesh_);
}

} // namespace khaoz::render::gltf
