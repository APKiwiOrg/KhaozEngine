#pragma once

#include "product_read.hpp"

#include <span>

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool is_drawable(const product_view& view, tile_coord tile, product_outcome& outcome);

/// Cuts one tile and writes its triangles, placed from `origin`, unless a read fails. The triangle offset stays zero.
[[nodiscard]] cell_desc describe_ground(const fp::FpScope& scope, const product_view& view, tile_coord tile,
                                        bool include_no_draw, tile_origin origin, std::span<ground_triangle, 4> into,
                                        product_outcome& outcome);

/// The same cell, placed from the southwest corner of the region that holds the tile.
[[nodiscard]] cell_desc describe_ground(const fp::FpScope& scope, const version& snapshot, tile_coord tile,
                                        bool include_no_draw, std::span<ground_triangle, 4> into,
                                        product_outcome& outcome);

/// The public lattice_position through a view the caller already holds, with a failed corner as an outcome.
[[nodiscard]] vec3 locate_lattice_point(const fp::FpScope& scope, const product_view& view, tile_coord tile,
                                        lattice_point point, tile_origin origin, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
