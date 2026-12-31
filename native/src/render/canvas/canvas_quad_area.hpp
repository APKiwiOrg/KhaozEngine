#pragma once

#include "canvas_scope.hpp"

namespace khaoz::render::canvas {

[[nodiscard]] vector pixel_extent(const vector& bounds) noexcept;
[[nodiscard]] vector whole_pixels(const vector& bounds) noexcept;
[[nodiscard]] bool reliable_device_mapping(const instance& item) noexcept;
[[nodiscard]] vector clip_interior(const instance& item, std::span<const clip> clips) noexcept;
struct rounded_bounds {
    vector bounds;
    vector radii;
};
[[nodiscard]] vector flat_interior(const transform& mapping, const rounded_bounds& shape) noexcept;

} // namespace khaoz::render::canvas
