#pragma once

#include "lowest_corner.hpp"
#include "placement.hpp"

#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::worlddata::tiles {

/// One collision box in world metres.
struct placed_box {
    vec3 centre, half_extents;
    float bottom, top;
    /// Clockwise seen from above. A cardinal turn has 0 and the identity, and half extents along the world axes.
    float yaw_degrees;
    quat orientation;
};

/// Raw slots of the object list of a region and of the box list of an archetype.
struct box_source {
    region_coord region;
    std::int32_t plane;
    std::uint32_t object_slot, box_slot;
    std::int64_t object_id;
    bool operator==(const box_source&) const = default;
};

struct sourced_box {
    box_source source;
    placed_box placed;
};

/// Whether an archetype collides by its boxes: a solid or diagonal one that is no roof and lists a slot.
[[nodiscard]] bool collides_by_boxes(const catalog_archetype& archetype) noexcept;

/// Places any box, also one of an archetype that does not collide by it. Bounds out of order and a yaw that is not
/// finite give nothing before the document is read. A box that a float cannot hold gives nothing after its reads. A
/// failed read is recorded. A box that starts at or below its base reaches down to the lowest corner under it.
[[nodiscard]] std::optional<placed_box> place_box(const fp::FpScope& scope, const version& snapshot,
                                                  const loaded_corners& loaded, const placement& placed,
                                                  const catalog_box& box, product_outcome& outcome);
/// The same for a single box, which takes the loaded corners itself.
[[nodiscard]] std::optional<placed_box> place_box(const fp::FpScope& scope, const version& snapshot,
                                                  const placement& placed, const catalog_box& box,
                                                  product_outcome& outcome);

/// The boxes of the objects that one region lists on one plane, ascending by object slot, then box slot. A slot that
/// places nothing has no row, and the ordinals of the others do not close up. A failed read leaves nothing.
[[nodiscard]] std::vector<sourced_box> read_placed_boxes(const fp::FpScope& scope, const version& snapshot,
                                                         region_coord region, std::int32_t plane,
                                                         product_outcome& outcome);

/// One named box slot. The object is null without a resident region, the archetype when the key of the object does not
/// resolve, and the box for a null slot.
struct attached_box {
    attached_object owner;
    const catalog_box* box;
};

/// The view needs its catalog. An empty object slot, and an object or box slot past the end of its list, record a
/// failure. An archetype without a box list has no slot.
[[nodiscard]] attached_box find_box(const product_view& view, region_coord region, std::uint32_t object_slot,
                                    std::uint32_t box_slot, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
