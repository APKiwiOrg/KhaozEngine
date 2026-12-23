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

/// The authored boxes and the walk decks that TileColliderBuilder places for one region on one plane. Both lists ascend
/// by the Z, X and id of the object, then by its slot and the slot of the box or surface. A roof has neither. A solid
/// or diagonal archetype without boxes has a fallback collider in the builder, which is left out here together with
/// its reads and the refusal of a missing collision height. The thickness is taken as it is, and one that is not
/// finite and positive places no deck. All boxes come before the first deck, so the first failure can belong to a
/// later object, and it leaves both lists empty.
[[nodiscard]] authored_rows physics_rows(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                         std::int32_t plane, float thickness, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
