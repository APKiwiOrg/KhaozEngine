#pragma once

#include "khaoz/worlddata/tiles_read.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Borrows width times height cells, each 0 or 1, with cell (x, z) at z * width + x. Neither axis is negative.
struct mask_view {
    std::span<const std::uint8_t> cells;
    std::int32_t width = 0, height = 0;
};

/// Rectangle mode finds no bodies.
enum class mask_mode : std::uint8_t { rectangles, components };

struct water_product {
    std::vector<water_body> bodies;
    std::vector<water_rectangle> rectangles;
};

/// Cuts a mask as TileWaterBodies.Rectangles or Components does, in mask cells. It leaves surface_y_metres at zero.
[[nodiscard]] water_product cover_water_mask(const mask_view& mask, mask_mode mode);

} // namespace khaoz::worlddata::tiles
