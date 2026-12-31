#pragma once

#include "product_read.hpp"

#include <array>
#include <span>

namespace khaoz::worlddata::tiles {

/// East and north of a tile's southwest corner, in tiles.
struct plan_point {
    float x, z;
};

/// Indexed by lattice_point.
inline constexpr std::array<plan_point, 8> lattice_plan{
    {{0.0F, 0.0F}, {1.0F, 0.0F}, {0.0F, 1.0F}, {1.0F, 1.0F}, {0.5F, 0.0F}, {1.0F, 0.5F}, {0.5F, 1.0F}, {0.0F, 0.5F}}};

/// The corners that a lattice point lies between. A corner is both of its own.
struct lattice_ends {
    lattice_point first, second;
};
[[nodiscard]] lattice_ends ends_of(lattice_point point) noexcept;
[[nodiscard]] vec3 place_lattice_point(lattice_point point, const std::array<vec3, 4>& corners) noexcept;

/// The tile whose southwest corner this is. It wraps at the ends of the world.
[[nodiscard]] tile_coord corner_tile(tile_coord tile, lattice_point corner) noexcept;

/// What decides the cut of a tile. The corners are indexed by lattice_point.
struct tile_shape {
    std::array<corner_sample, 4> corners;
    cell_cut authored;
    bool split_sw_ne;
};
[[nodiscard]] tile_shape read_tile_shape(const fp::FpScope& scope, const product_view& view, tile_coord tile,
                                         product_outcome& outcome);

[[nodiscard]] bool is_drawable(const product_view& view, tile_coord tile, product_outcome& outcome);

struct drawn_region_size {
    std::uint32_t cells, triangles;
};

[[nodiscard]] drawn_region_size count_drawn_region(const region_block* home);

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
