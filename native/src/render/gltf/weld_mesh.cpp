#include "weld_mesh.hpp"

#include "geometry_vertex.hpp"
#include "render/frame_math.hpp"
#include "weld_key.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <span>
#include <utility>

namespace khaoz::render::gltf {

weld_mesh::directions weld_mesh::face_directions(const std::array<mesh_corner, 3>& triangle) noexcept {
    const auto& [a, b, c] = triangle;
    const auto e1 = b.value.position - a.value.position;
    const auto e2 = c.value.position - a.value.position;
    const float du1 = b.value.uv[0] - a.value.uv[0], dv1 = b.value.uv[1] - a.value.uv[1];
    const float du2 = c.value.uv[0] - a.value.uv[0], dv2 = c.value.uv[1] - a.value.uv[1];
    const float r = du1 * dv2 - du2 * dv1;
    if (std::fabs(r) > 1e-12F) {
        const float f = 1.0F / r;
        return {(e1 * dv2 - e2 * dv1) * f, (e2 * du1 - e1 * du2) * f};
    }
    return {};
}

frame_vec4 weld_mesh::tangent(const geometry_vertex& value, const vertex_state& state) noexcept {
    if (state.has_tangent) {
        const auto src = xyz(std::span{value.tangent}.first<3>());
        const float length = dot(src, src);
        if (length <= 1e-12F)
            return {};
        const auto [x, y, z] = src / std::sqrt(length);
        const float sign = value.tangent[3];
        return {x, y, z, sign == 0.0F ? 1.0F : sign};
    }
    const auto [s, t] = state.sums;
    const auto ortho = s - value.normal * dot(value.normal, s);
    const float length = dot(ortho, ortho);
    if (length <= 1e-12F)
        return {};
    const auto [x, y, z] = ortho / std::sqrt(length);
    const float sign = dot(cross(value.normal, s), t) < 0 ? -1.0F : 1.0F;
    return {x, y, z, sign};
}

std::uint32_t weld_mesh::resolve(const mesh_corner& corner, frame_vec3 face_normal, const directions& face) {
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
        auto& sums = state_[index].sums;
        sums.tangent = sums.tangent + face.tangent;
        sums.bitangent = sums.bitangent + face.bitangent;
    }
    return index;
}

void weld_mesh::add(const std::array<mesh_corner, 3>& triangle) {
    const auto& [a, b, c] = triangle;
    const auto face_normal = cross(b.value.position - a.value.position, c.value.position - a.value.position);
    const auto face = face_directions(triangle);
    for (const auto& corner : triangle)
        mesh_.indices.push_back(resolve(corner, face_normal, face));
}

rigid_mesh weld_mesh::finish() {
    for (std::size_t i = 0; i < mesh_.vertices.size(); ++i) {
        auto& vertex = mesh_.vertices[i];
        const float length = dot(vertex.normal, vertex.normal);
        vertex.normal = length > 1e-12F ? vertex.normal / std::sqrt(length) : frame_vec3{0, 1, 0};
        vertex.tangent = tangent(vertex, state_[i]);
    }
    return std::move(mesh_);
}

} // namespace khaoz::render::gltf
