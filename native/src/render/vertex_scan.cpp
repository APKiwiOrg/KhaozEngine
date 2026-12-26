#include "vertex_scan.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::render {

void vertex_scan::add(std::span<const std::byte> bytes) noexcept {
    if (held_ != 0) {
        const auto rest = bytes.first(std::min(bytes.size(), model_vertex_bytes - held_));
        std::ranges::copy(rest, partial_.begin() + static_cast<std::ptrdiff_t>(held_));
        held_ += rest.size();
        bytes = bytes.subspan(rest.size());
        if (held_ < model_vertex_bytes)
            return;
        take(partial_);
    }
    for (; bytes.size() >= model_vertex_bytes; bytes = bytes.subspan(model_vertex_bytes))
        take(bytes.first<model_vertex_bytes>());
    std::ranges::copy(bytes, partial_.begin());
    held_ = bytes.size();
}

void vertex_scan::take(std::span<const std::byte, model_vertex_bytes> vertex) noexcept {
    constexpr std::size_t tangent = 12 * sizeof(float);
    cascade_vec position{};
    std::memcpy(position.data(), vertex.data(), sizeof(position));
    for (std::size_t axis = 0; axis < position.size(); ++axis) {
        min_[axis] = std::min(min_[axis], position[axis]);
        max_[axis] = std::max(max_[axis], position[axis]);
    }
    if (has_tangents_)
        return;
    std::array<float, 4> lanes{};
    std::memcpy(lanes.data(), vertex.data() + tangent, sizeof(lanes));
    has_tangents_ = std::ranges::any_of(lanes, [](float lane) { return lane != 0.0F; });
}

mesh_shadow_bounds vertex_scan::bounds() const noexcept {
    return {(min_ + max_) * 0.5F, cascade_length(max_ - min_) * 0.5F};
}

} // namespace khaoz::render
