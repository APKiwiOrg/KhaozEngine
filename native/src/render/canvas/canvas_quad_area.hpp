#pragma once

#include "canvas_primitive.hpp"

namespace khaoz::render::canvas {

inline constexpr float quad_rounding_guard = 0.03125F;

[[nodiscard]] vector pixel_extent(const vector& bounds) noexcept;
[[nodiscard]] vector whole_pixels(const vector& bounds) noexcept;
[[nodiscard]] bool reliable_device_mapping(const instance& item) noexcept;
[[nodiscard]] vector clip_interior(const instance& item, std::span<const vector> interiors) noexcept;
struct rounded_bounds {
    vector bounds;
    vector radii;
};
[[nodiscard]] vector clip_inner_bounds(const transform& inverse, const rounded_bounds& shape) noexcept;
[[nodiscard]] vector flat_interior(const transform& mapping, const rounded_bounds& shape) noexcept;

} // namespace khaoz::render::canvas
