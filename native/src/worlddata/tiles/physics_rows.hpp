#pragma once

#include "collision_boxes.hpp"

#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

/// The box that hangs under one walk surface.
struct sourced_deck {
    surface_source source;
    std::int64_t object_id;
    vec3 centre, half_extents;
    /// The identity for an object on a quarter turn, whose half extents lie along the world axes.
    quat orientation;
};

/// The boxes and decks of a region in the order in which physics installs each kind.
struct authored_rows {
    std::vector<sourced_box> boxes;
    std::vector<sourced_deck> decks;
};

/// The authored boxes and walk decks of TileColliderBuilder for one region on one plane, without its fallback solids.
/// The first failure leaves both lists empty.
[[nodiscard]] authored_rows physics_rows(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                         std::int32_t plane, float thickness, product_outcome& outcome);

/// The lengths of both lists.
struct authored_sizes {
    std::uint64_t boxes = 0, decks = 0;
};

/// Adds up the lengths of the same lists and stores no row. It stops at the first failure, or once a length no longer
/// fits in 32 bits.
void count_physics_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                        float thickness, authored_sizes& sizes, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
