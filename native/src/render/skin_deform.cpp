#include "skin_deform.hpp"

#include <bit>
#include <cmath>
#include <cstring>

namespace khaoz::render {
namespace {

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

} // namespace khaoz::render
