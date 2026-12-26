#pragma once

#include <array>

namespace khaoz::render {

struct frame_packet;

// The square of still water the caustics cover, on a lattice fixed to the world. Its corner is render relative.
struct water_surface_window {
    static constexpr float cell_metres = 0.125F;
    static constexpr float extent_metres = 64.0F;

    std::array<float, 2> low{};

    [[nodiscard]] std::array<float, 2> high() const noexcept {
        return {low[0] + extent_metres, low[1] + extent_metres};
    }
};

// Follows the water in view rather than an eye far above it.
[[nodiscard]] water_surface_window place_surface_window(const frame_packet& packet, float surface_y);

} // namespace khaoz::render
