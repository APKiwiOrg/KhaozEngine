#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

enum class corner_mode : std::uint8_t { legacy, strict };

/// World metres on one plane.
struct height_request {
    float world_x, world_z;
    std::int32_t plane;
};

struct height_result {
    bool found;
    float metres;
};

/// The tile under a point and the point itself, in tiles.
struct bilinear_cell {
    float tile_x, tile_z;
    std::int32_t west, south;
};

[[nodiscard]] bilinear_cell cell_under(const fp::FpScope& scope, const tile_geometry& geometry,
                                       height_request request) noexcept;

/// Legacy fills only the legacy sample. Strict fills every other member and leaves the legacy sample default.
[[nodiscard]] corner_result read_corner(const fp::FpScope& scope, const version& snapshot, tile_coord tile,
                                        corner_mode mode, product_outcome& outcome);

/// The legacy sample through a view the caller already holds.
[[nodiscard]] corner_sample legacy_corner(const fp::FpScope& scope, const product_view& view, tile_coord tile,
                                          product_outcome& outcome);

/// The strict half of the corner through a view the caller already holds. The legacy sample stays default.
[[nodiscard]] corner_result strict_corner(const fp::FpScope& scope, const product_view& view, tile_coord tile,
                                          product_outcome& outcome);

/// The legacy sample of every corner on a plane that no resident region supplies.
[[nodiscard]] corner_sample unsupplied_corner(const fp::FpScope& scope, const product_view& view, std::int32_t plane,
                                              product_outcome& outcome) noexcept;

/// Copies one row of legacy corners, borrowing authored heights for each owned run.
void read_corner_row(const fp::FpScope& scope, const product_view& view, tile_coord start,
                     std::span<std::int16_t> heights, product_outcome& outcome);

/// Interpolates four legacy corners. It finds a height unless a corner records a failure.
[[nodiscard]] height_result sample_bilinear(const fp::FpScope& scope, const version& snapshot, height_request request,
                                            product_outcome& outcome);

/// The same through a view the caller already holds.
[[nodiscard]] height_result bilinear_height(const fp::FpScope& scope, const product_view& view, height_request request,
                                            product_outcome& outcome);

/// The stored heights of one plane, empty when it has none of its own.
[[nodiscard]] std::span<const std::int16_t> authored_lattice(const region_block* body, std::int32_t plane) noexcept;
[[nodiscard]] std::optional<float> authored_bilinear(const region_block* body, const bilinear_cell& cell,
                                                     std::int32_t plane) noexcept;

/// The southwest tile of a region, wrapped as the managed arithmetic does, with the tile size of the document.
[[nodiscard]] tile_origin region_origin(const product_view& view, region_coord region) noexcept;

/// Appends every region that this height looks in, resident or not. A corner stops at its first resident region.
void add_bilinear_regions(const fp::FpScope& scope, const product_view& view, height_request request,
                          std::vector<region_coord>& regions);

} // namespace khaoz::worlddata::tiles
