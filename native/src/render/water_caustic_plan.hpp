#pragma once

#include "khaoz/khaoz_render.h"
#include "water_surface_window.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::render {

// A horizontal rectangle in render-relative metres, X before Z.
struct water_rectangle {
    std::array<float, 2> low{};
    std::array<float, 2> high{};

    [[nodiscard]] bool empty() const noexcept { return !(low[0] < high[0] && low[1] < high[1]); }
};

// A body with a layer of the atlases. The depth is that of the deepest of its four slices.
struct water_caustic_body {
    uint32_t plane;
    uint32_t look;
    uint32_t layer;
    float strength;
    float depth;
    water_rectangle area;
};

// Which water bodies throw caustics in a view, on which layer and inside which window.
class water_caustic_plan {
  public:
    static constexpr uint32_t maximum_layers = 4;

    void build(const frame_packet& packet);

    // In queue order.
    [[nodiscard]] std::span<const water_caustic_body> bodies() const noexcept { return bodies_; }
    [[nodiscard]] const water_surface_window& window() const noexcept { return window_; }
    [[nodiscard]] const khaoz_render_water_caustics& counts() const noexcept { return counts_; }
    // Room for every body that takes part, whether or not the window or the sun reaches it.
    [[nodiscard]] uint32_t required_layers() const noexcept { return required_layers_; }

  private:
    void count_opt_ins(const frame_packet& packet) noexcept;
    void assign_layers(const frame_packet& packet);
    [[nodiscard]] uint32_t free_layer(uint32_t look, const water_rectangle& area) const noexcept;

    std::vector<water_caustic_body> bodies_;
    water_surface_window window_;
    khaoz_render_water_caustics counts_{};
    uint32_t required_layers_{};
};

} // namespace khaoz::render
