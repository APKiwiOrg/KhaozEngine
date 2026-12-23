#include "skin_deform.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstring>

namespace khaoz::render {
namespace {

using bone_matrix = std::array<float, 16>;
using bone_window = std::array<bone_matrix, KHAOZ_RENDER_MAX_SKIN_BONES>;

constexpr bone_matrix identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

bool unweighted(const frame_vec4& weights) noexcept {
    return weights[0] + weights[1] + weights[2] + weights[3] < 1e-8F;
}

// .NET truncates an index and turns NaN into zero. Its saturated value for any other index is outside the window too.
std::optional<uint32_t> palette_slot(float index) noexcept {
    if (std::isnan(index))
        return 0;
    if (index <= -1.0F || index >= static_cast<float>(KHAOZ_RENDER_MAX_SKIN_BONES))
        return std::nullopt;
    return static_cast<uint32_t>(static_cast<int32_t>(index));
}

bone_matrix blend(const bone_window& bones, const rest_vertex& vertex) noexcept {
    if (unweighted(vertex.weights))
        return identity;
    bone_matrix skin{};
    for (std::size_t bone = 0; bone < vertex.bones.size(); ++bone) {
        const auto& matrix = bones[vertex.bones[bone]];
        const float weight = vertex.weights[bone];
        for (std::size_t lane = 0; lane < skin.size(); ++lane)
            skin[lane] += matrix[lane] * weight;
    }
    return skin;
}

// Vector3.TransformNormal, whose sum Vector3.Transform then adds the translation to.
template <bool Fused> frame_vec4 turn(frame_vec3 direction, const bone_matrix& skin) noexcept {
    frame_vec4 turned{};
    for (std::size_t lane = 0; lane < turned.size(); ++lane) {
        const float x = skin[lane] * direction[0];
        const float xy = frame_multiply_add(skin[4 + lane], direction[1], x, Fused);
        turned[lane] = frame_multiply_add(skin[8 + lane], direction[2], xy, Fused);
    }
    return turned;
}

template <bool Fused> frame_vec3 unit_turn(frame_vec3 direction, const bone_matrix& skin) noexcept {
    const auto lanes = turn<Fused>(direction, skin);
    const frame_vec3 turned{lanes[0], lanes[1], lanes[2]};
    const float length = std::sqrt(dot(turned, turned));
    return length > 1e-8F ? turned / length : direction;
}

template <bool Fused>
void deform(std::span<const rest_vertex> rest, const bone_window& bones, std::span<deformed_vertex> deformed) noexcept {
    std::ranges::transform(rest, deformed.begin(), [&bones](const rest_vertex& vertex) {
        const auto skin = blend(bones, vertex);
        const auto turned = turn<Fused>(vertex.position, skin);
        deformed_vertex result{{turned[0] + skin[12], turned[1] + skin[13], turned[2] + skin[14]},
                               unit_turn<Fused>(vertex.normal, skin),
                               vertex.color,
                               vertex.uv,
                               {}};
        const frame_vec3 tangent{vertex.tangent[0], vertex.tangent[1], vertex.tangent[2]};
        if (dot(tangent, tangent) > 1e-12F) {
            const auto unit = unit_turn<Fused>(tangent, skin);
            result.tangent = {unit[0], unit[1], unit[2], vertex.tangent[3]};
        }
        return result;
    });
}

} // namespace

rest_pose::rest_pose(std::span<const std::byte> vertices) : vertices_(vertices.size() / sizeof(rest_vertex)) {
    std::memcpy(vertices_.data(), vertices.data(), vertices_.size() * sizeof(rest_vertex));
    for (uint32_t index = 0; auto& vertex : vertices_) {
        // Managed reads no index of a vertex without weight.
        const bool unread = unweighted(vertex.weights);
        for (auto& bone : vertex.bones) {
            const auto slot = unread ? 0U : palette_slot(std::bit_cast<float>(bone));
            if (!slot && !first_unposable_)
                first_unposable_ = index;
            bone = slot.value_or(0);
        }
        ++index;
    }
}

void deform_skin(const rest_pose& rest, std::span<const khaoz_render_bone_matrix> bones, bool fused,
                 std::span<deformed_vertex> deformed) noexcept {
    bone_window window;
    const auto given = bones.first(std::min(bones.size(), window.size()));
    const auto tail = std::ranges::transform(given, window.begin(), [](const khaoz_render_bone_matrix& bone) {
                          return std::bit_cast<bone_matrix>(bone);
                      }).out;
    std::fill(tail, window.end(), identity);
    if (fused)
        deform<true>(rest.vertices(), window, deformed);
    else
        deform<false>(rest.vertices(), window, deformed);
}

} // namespace khaoz::render
