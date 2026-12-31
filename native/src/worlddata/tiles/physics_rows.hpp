#pragma once

#include "collision_boxes.hpp"

#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

struct listed_physics_object {
    std::uint32_t slot;
    object_handle object;
    const catalog_archetype* archetype;
};

/// Resolved non-roof objects in z, x, id and slot order.
[[nodiscard]] std::vector<listed_physics_object>
list_physics_objects(const product_view& view, const region_block& body, std::int32_t plane, product_outcome& outcome);

/// The box that hangs under one walk surface.
struct sourced_deck {
    surface_source source;
    std::int64_t object_id;
    vec3 centre, half_extents;
    /// The identity for an object on a quarter turn, whose half extents lie along the world axes.
    quat orientation;
};

void add_physics_decks(const fp::FpScope& scope, const product_view& view, const placement& placed,
                       surface_source source, float thickness, row_tally<sourced_deck>& decks,
                       product_outcome& outcome);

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
