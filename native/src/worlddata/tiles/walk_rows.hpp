#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

/// The walk surfaces that one region lists on one plane.
struct walk_product {
    /// Ascending by object slot, then surface slot.
    std::vector<walk_descriptor> surfaces;
    /// The key of each archetype in the rows, once and without a terminator.
    std::vector<std::uint8_t> text_utf16le;
};

/// One row per surface slot of every object on the plane whose archetype resolves, or nothing when a read fails.
[[nodiscard]] walk_product build_walk_rows(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                           std::int32_t plane, product_outcome& outcome);

/// The same through a view the caller already holds, which needs its catalog.
[[nodiscard]] walk_product place_walk_rows(const fp::FpScope& scope, const product_view& view, region_coord region,
                                           std::int32_t plane, product_outcome& outcome);

/// The lengths of the two arrays of a walk product.
struct walk_sizes {
    std::uint64_t surfaces = 0, text_bytes = 0;
};

/// Adds up the lengths of the same product and stores none of it. It stops at the first failure, or once a length no
/// longer fits in 32 bits.
void count_walk_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                     walk_sizes& sizes, product_outcome& outcome);

/// The search window of a point query in tiles, over placed and unplaced archetypes, or -1 without a surface.
[[nodiscard]] std::int32_t walk_reach(const fp::FpScope& scope, const version& snapshot);
[[nodiscard]] std::int32_t walk_reach(const fp::FpScope& scope, const catalog_data& catalog, float tile_size);

} // namespace khaoz::worlddata::tiles
