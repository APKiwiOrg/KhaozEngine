#pragma once

#include "canvas_layer_targets.hpp"
#include "canvas_transform.hpp"

#include <optional>

namespace khaoz::render::canvas {

struct layer_layout {
    vector crop;
    transform content;
    layer_size size;
    bool device_pixels{};
};

struct layer_region {
    vector bounds;
    vector available;
};

[[nodiscard]] std::optional<layer_layout> crop_layer(const layer_region& region, const transform& display,
                                                     uint32_t pixel_limit);
[[nodiscard]] bool translation_only(const transform& matrix) noexcept;

} // namespace khaoz::render::canvas
