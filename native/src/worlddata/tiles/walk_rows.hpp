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
    /// The blocks of every region that an anchor height looked in, resident or not, ascending without repeats.
    std::vector<block_key> anchor_taps;
};

/// One row per surface slot of every object on the plane whose archetype resolves, null slots included. Its axes snap
/// to quarter turns, unlike the yaw of place_object. Only a valid row reads a height. Empty when a read fails.
[[nodiscard]] walk_product build_walk_rows(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                           std::int32_t plane, product_outcome& outcome);

/// The search window of a point query in tiles, over placed and unplaced archetypes, or -1 without a surface.
[[nodiscard]] std::int32_t walk_reach(const fp::FpScope& scope, const version& snapshot);

} // namespace khaoz::worlddata::tiles
