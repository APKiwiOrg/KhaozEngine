#include "collision_boxes.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using box_slots = std::span<const std::optional<catalog_box>>;

box_slots slots_of(const catalog_archetype& archetype) noexcept {
    return archetype.collision_boxes ? box_slots(*archetype.collision_boxes) : box_slots{};
}

/// A NaN is out of order. An infinite bound is not.
bool ordered(const catalog_box& box) noexcept {
    return box.min_x < box.max_x && box.min_y < box.max_y && box.min_z < box.max_z;
}

/// The turn of the box axes: the rotation, the offset of the archetype and the yaw of the box.
struct box_turn {
    float degrees, yaw;
    basis axes;
    bool cardinal;
};

/// The double sum decides the quarter turn. The float sum is what is reported and what the trigonometry takes.
box_turn turn_of(const fp::FpScope& scope, const placement& placed, const catalog_box& box) noexcept {
    const auto rotation = placed.object.rotation;
    const float offset = placed.archetype.yaw_offset_degrees;
    const double exact =
        static_cast<double>(rotation) * double{degrees_per_rotation} + double{offset} + double{box.yaw_degrees};
    const float degrees = static_cast<float>(rotation) * degrees_per_rotation + offset + box.yaw_degrees;
    const float yaw = yaw_of_turn(scope, degrees);
    const auto axes = planar_basis(scope, exact, yaw);
    return {degrees, yaw, axes, is_cardinal(axes)};
}

/// The managed product adds its terms in this order, which decides where a large point overflows. Its fused steps scale
/// by one or minus one, so they round as these plain sums do:
/// https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/System.Private.CoreLib/src/System/Numerics/Quaternion.cs
quat multiply(const quat& left, const quat& right) noexcept {
    return {right.x * left.w + right.w * left.x + right.z * left.y - right.y * left.z,
            right.y * left.w - right.z * left.x + right.w * left.y + right.x * left.z,
            right.z * left.w + right.y * left.x - right.x * left.y + right.w * left.z,
            right.w * left.w - right.x * left.x - right.y * left.y - right.z * left.z};
}

void list_placed_boxes(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                       row_tally<sourced_box> boxes, product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::catalog);
    const auto* body = view.resident(region);
    if (!body)
        return;
    const loaded_corners loaded(view);
    for (std::size_t slot = 0; slot < object_count(*body) && !outcome.failed() && !boxes.overflowed(); ++slot) {
        const auto held = object_at(*body, slot, outcome);
        if (!held)
            continue;
        const auto object = borrowed(held);
        const auto* archetype = object.plane == plane ? find_archetype(*view.catalog, object.archetype_id) : nullptr;
        if (archetype && collides_by_boxes(*archetype))
            add_placed_boxes(scope, view, loaded, {*archetype, object},
                             {region, plane, static_cast<std::uint32_t>(slot), 0, object.id}, boxes, outcome);
    }
}

} // namespace

/// Vector3.Transform, which turns the point as a quaternion with a W of 1.
vec3 rotate_collider_point(const vec3& point, const quat& turn) noexcept {
    const auto turned =
        multiply(turn, multiply({point.x, point.y, point.z, 1.0F}, {-turn.x, -turn.y, -turn.z, turn.w}));
    return {turned.x, turned.y, turned.z};
}

double midpoint(const fp::FpScope&, float low, float high) noexcept { return (double{low} + double{high}) * 0.5; }
double half_length(const fp::FpScope&, float low, float high) noexcept { return (double{high} - double{low}) * 0.5; }

/// Whether physics can hold the box. The declared bounds widen by one float, so a corner at the largest one becomes
/// infinite. An orientation of NaN fails at every corner.
bool holds(const fp::FpScope&, const placed_box& box) noexcept {
    const auto positive = [](float length) { return length > 0.0F && std::isfinite(length); };
    const auto representable = [](float metres) { return std::abs(metres) < std::numeric_limits<float>::max(); };
    const auto& half = box.half_extents;
    if (!positive(half.x) || !positive(half.y) || !positive(half.z) || !std::isfinite(box.bottom) ||
        !std::isfinite(box.top) || !(box.bottom < box.top))
        return false;
    for (const float x : {-half.x, half.x})
        for (const float y : {-half.y, half.y})
            for (const float z : {-half.z, half.z}) {
                const auto corner = rotate_collider_point({x, y, z}, box.orientation);
                if (!representable(corner.x + box.centre.x) || !representable(corner.y + box.centre.y) ||
                    !representable(corner.z + box.centre.z))
                    return false;
            }
    return true;
}

bool collides_by_boxes(const catalog_archetype& archetype) noexcept {
    return !archetype.is_roof && !slots_of(archetype).empty() &&
           (archetype.collision == collision_kind::solid || archetype.collision == collision_kind::diagonal);
}

std::optional<placed_box> place_box(const fp::FpScope& scope, const product_view& view, const loaded_corners& loaded,
                                    const placement& placed, const catalog_box& box, product_outcome& outcome) {
    if (!ordered(box) || !std::isfinite(box.yaw_degrees))
        return std::nullopt;
    const auto at = anchor(scope, view, placed, outcome);
    if (outcome.failed())
        return std::nullopt;

    const auto [cosine, sine] = planar_basis(scope, placed);
    const double local_x = midpoint(scope, box.min_x, box.max_x), local_z = midpoint(scope, box.min_z, box.max_z);
    double half_x = half_length(scope, box.min_x, box.max_x), half_z = half_length(scope, box.min_z, box.max_z);
    const double centre_x = double{at.x} + local_x * double{cosine} + local_z * double{sine};
    const double centre_z = double{at.z} + local_z * double{cosine} - local_x * double{sine};
    const auto turn = turn_of(scope, placed, box);

    const double top = double{at.y} + double{box.max_y};
    double bottom = double{at.y} + double{box.min_y};
    if (box.min_y <= 0.0F) {
        const double along = std::abs(double{turn.axes.cos}), across = std::abs(double{turn.axes.sin});
        const double span_x = along * half_x + across * half_z, span_z = across * half_x + along * half_z;
        const plan_extents extents{centre_x - span_x, centre_x + span_x, centre_z - span_z, centre_z + span_z};
        const auto lowest = lowest_corner(scope, view, loaded.under(scope, extents, placed.object.plane), outcome);
        if (outcome.failed())
            return std::nullopt;
        // The ground is never NaN or a negative zero, so this keeps the bottom where Math.Min does.
        bottom = std::min(bottom, double{static_cast<float>(lowest.height_cm) * 0.01F});
    }

    if (turn.cardinal && turn.axes.sin != 0.0F)
        std::swap(half_x, half_z);
    const placed_box result{
        {static_cast<float>(centre_x), static_cast<float>((bottom + top) * 0.5), static_cast<float>(centre_z)},
        {static_cast<float>(half_x), static_cast<float>((top - bottom) * 0.5), static_cast<float>(half_z)},
        static_cast<float>(bottom),
        static_cast<float>(top),
        turn.cardinal ? 0.0F : turn.degrees,
        orientation(scope, turn.yaw, turn.cardinal)};
    return holds(scope, result) ? std::optional(result) : std::nullopt;
}

std::optional<placed_box> place_box(const fp::FpScope& scope, const version& snapshot, const placement& placed,
                                    const catalog_box& box, product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::world);
    return place_box(scope, view, loaded_corners(view), placed, box, outcome);
}

void add_placed_boxes(const fp::FpScope& scope, const product_view& view, const loaded_corners& loaded,
                      const placement& placed, box_source source, row_tally<sourced_box>& boxes,
                      product_outcome& outcome) {
    for (const auto& box : slots_of(placed.archetype)) {
        const auto found = box ? place_box(scope, view, loaded, placed, *box, outcome) : std::nullopt;
        if (outcome.failed())
            return;
        if (found)
            boxes.add({source, *found});
        if (boxes.overflowed())
            return;
        ++source.box_slot;
    }
}

std::vector<sourced_box> read_placed_boxes(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                           std::int32_t plane, product_outcome& outcome) {
    std::vector<sourced_box> boxes;
    list_placed_boxes(scope, snapshot, region, plane, row_tally(boxes), outcome);
    if (outcome.failed())
        return {};
    return boxes;
}

void count_placed_boxes(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                        std::uint64_t& count, product_outcome& outcome) {
    list_placed_boxes(scope, snapshot, region, plane, row_tally<sourced_box>(count), outcome);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the object slot before the box slot, as in box_source.
attached_box find_box(const product_view& view, region_coord region, std::uint32_t object_slot, std::uint32_t box_slot,
                      product_outcome& outcome) {
    const auto owner = find_attached(view, region, object_slot, outcome);
    if (!owner.archetype)
        return {owner, nullptr};
    const auto slots = slots_of(*owner.archetype);
    if (box_slot >= slots.size()) {
        fail(outcome, {KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_NONE,
                       KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES, region, std::nullopt, box_slot});
        return {owner, nullptr};
    }
    const auto& box = slots[box_slot];
    return {owner, box ? &*box : nullptr};
}

} // namespace khaoz::worlddata::tiles
