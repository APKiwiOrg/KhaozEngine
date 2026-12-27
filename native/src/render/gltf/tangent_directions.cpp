#include "tangent_directions.hpp"

#include "geometry_vertex.hpp"
#include "render/frame_math.hpp"

#include <array>
#include <cmath>
#include <optional>
#include <span>

namespace khaoz::render::gltf {

tangent_directions face_directions(const std::array<frame_vec3, 3>& positions,
                                   const std::array<mesh_uv, 3>& uvs) noexcept {
    const auto& [a, b, c] = positions;
    const auto& [uv_a, uv_b, uv_c] = uvs;
    const auto e1 = b - a;
    const auto e2 = c - a;
    const float du1 = uv_b[0] - uv_a[0], dv1 = uv_b[1] - uv_a[1];
    const float du2 = uv_c[0] - uv_a[0], dv2 = uv_c[1] - uv_a[1];
    const float r = du1 * dv2 - du2 * dv1;
    if (std::fabs(r) > 1e-12F) {
        const float f = 1.0F / r;
        return {(e1 * dv2 - e2 * dv1) * f, (e2 * du1 - e1 * du2) * f};
    }
    return {};
}

frame_vec4 resolve_tangent(frame_vec3 normal, const tangent_directions& sums,
                           std::optional<frame_vec4> source) noexcept {
    if (source) {
        const auto src = xyz(std::span{*source}.first<3>());
        const float length = dot(src, src);
        if (length <= 1e-12F)
            return {};
        const auto [x, y, z] = src / std::sqrt(length);
        const float sign = (*source)[3];
        return {x, y, z, sign == 0.0F ? 1.0F : sign};
    }
    const auto [s, t] = sums;
    const auto ortho = s - normal * dot(normal, s);
    const float length = dot(ortho, ortho);
    if (length <= 1e-12F)
        return {};
    const auto [x, y, z] = ortho / std::sqrt(length);
    const float sign = dot(cross(normal, s), t) < 0 ? -1.0F : 1.0F;
    return {x, y, z, sign};
}

} // namespace khaoz::render::gltf
