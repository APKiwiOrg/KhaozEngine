#pragma once

#include "ground_lattice.hpp"

namespace khaoz::worlddata::tiles {

void read_corner_rectangle(const fp::FpScope& scope, const product_view& view, tile_coord origin, std::size_t width,
                           std::span<std::int16_t> heights, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
