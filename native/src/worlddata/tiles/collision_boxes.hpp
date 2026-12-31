#pragma once

#include "lowest_corner.hpp"
#include "placement.hpp"
#include "row_tally.hpp"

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

/// The middle and half the length between two bounds, whose sum or difference may be too large for a float.
[[nodiscard]] double midpoint(const fp::FpScope& scope, float low, float high) noexcept;
[[nodiscard]] double half_length(const fp::FpScope& scope, float low, float high) noexcept;

/// Whether physics can hold a box and the bounds it declares. The yaw has no part in it.
[[nodiscard]] bool holds(const fp::FpScope& scope, const placed_box& box) noexcept;

[[nodiscard]] vec3 rotate_collider_point(const vec3& point, const quat& turn) noexcept;

/// Whether an archetype collides by its boxes: a solid or diagonal one that is no roof and lists a slot.
[[nodiscard]] bool collides_by_boxes(const catalog_archetype& archetype) noexcept;

/// Places any box, whatever its archetype collides by. Bounds out of order and a yaw that is not finite give nothing
/// without a read, and so does a box that a float cannot hold, after its reads.
[[nodiscard]] std::optional<placed_box> place_box(const fp::FpScope& scope, const product_view& view,
                                                  const loaded_corners& loaded, const placement& placed,
                                                  const catalog_box& box, product_outcome& outcome);
/// The same for a single box, which takes the view and the loaded corners itself.
[[nodiscard]] std::optional<placed_box> place_box(const fp::FpScope& scope, const version& snapshot,
                                                  const placement& placed, const catalog_box& box,
                                                  product_outcome& outcome);

/// Adds the boxes that one object places, ascending by box slot. The source names the object, and its box slot is where
/// the count starts. It stops at the first failure or overflow.
void add_placed_boxes(const fp::FpScope& scope, const product_view& view, const loaded_corners& loaded,
                      const placement& placed, box_source source, row_tally<sourced_box>& boxes,
                      product_outcome& outcome);

/// The boxes of the objects that one region lists on one plane, ascending by object slot, then box slot. A slot that
/// places nothing has no row, and the ordinals of the others do not close up. A failed read leaves nothing.
[[nodiscard]] std::vector<sourced_box> read_placed_boxes(const fp::FpScope& scope, const version& snapshot,
                                                         region_coord region, std::int32_t plane,
                                                         product_outcome& outcome);

/// Adds the number of the same boxes and stores none. It stops at the first failure, or once the number no longer fits
/// in 32 bits.
void count_placed_boxes(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                        std::uint64_t& count, product_outcome& outcome);

/// One named box slot. The object is null without a resident region, the archetype when the key of the object does not
/// resolve, and the box for a null slot.
struct attached_box {
    attached_object owner;
    const catalog_box* box;
};

/// The view needs its catalog. An object or box slot past the end of its list records a failure. An archetype without a
/// box list has no slot.
[[nodiscard]] attached_box find_box(const product_view& view, region_coord region, std::uint32_t object_slot,
                                    std::uint32_t box_slot, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
