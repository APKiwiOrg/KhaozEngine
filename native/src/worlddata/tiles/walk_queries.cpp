#include "walk_queries.hpp"

#include "common/fp_scope.hpp"
#include "placement.hpp"
#include "vector_math.hpp"
#include "walk_extents.hpp"
#include "walk_rows.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

/// From here on a tile and the reach could leave the signed range.
constexpr float farthest_tile = 0x1p28F;
constexpr float unreachable = std::numeric_limits<float>::infinity();

/// Null for an object whose archetype does not resolve or has no surface slot.
const catalog_archetype* walkable_archetype(const product_view& view, const object_ref& object) {
    const auto* archetype = find_archetype(*view.catalog, object.archetype_id);
    return archetype && !slots_of(*archetype).empty() ? archetype : nullptr;
}

/// Where the mesh of an object stands and how it is turned.
struct mesh_frame {
    planar_point anchor;
    basis turn;

    /// Undoes the turn after the anchor is subtracted.
    [[nodiscard]] planar_point local(planar_point world) const noexcept {
        const float x = world.x - anchor.x, z = world.z - anchor.z;
        return {x * turn.cos - z * turn.sin, x * turn.sin + z * turn.cos};
    }
};

/// The edges are inside. A NaN is outside.
bool covers(const mesh_extents& extents, planar_point point) noexcept {
    return point.x >= extents.min_x && point.x <= extents.max_x && point.z >= extents.min_z && point.z <= extents.max_z;
}

/// The surfaces of one object, measured where the managed queries measure them.
class standing_surfaces {
  public:
    standing_surfaces(const fp::FpScope& scope, const product_view& view, const placement& placed)
        : scope_(scope), view_(view), placed_(placed),
          frame_{world_anchor(scope, placed, view.geometry.tile_size), planar_basis(scope, placed)} {}

    /// The ground is read only when a surface covers the point.
    [[nodiscard]] std::optional<float> highest_over(planar_point world, product_outcome& outcome) const {
        const auto point = frame_.local(world);
        std::optional<float> highest;
        for (const auto& surface : slots_of(placed_.archetype))
            if (surface && covers(extents(*surface), point) && (!highest || surface->height > *highest))
                highest = surface->height;
        if (!highest)
            return std::nullopt;
        const float ground = anchor_height(outcome);
        return outcome.failed() ? std::nullopt : std::optional(ground + *highest);
    }

    /// Visits the landings on this object's surfaces.
    template <class Report> void land(const ray_request& ray, Report report, product_outcome& outcome) const {
        const float ground = anchor_height(outcome);
        if (outcome.failed())
            return;
        const auto& [plane, origin, direction, limit] = ray;
        const auto surfaces = slots_of(placed_.archetype);
        for (std::size_t slot = 0; slot < surfaces.size(); ++slot) {
            const auto& surface = surfaces[slot];
            if (!surface)
                continue;
            const float distance = (ground + surface->height - origin.y) / direction.y;
            if (!(distance >= 0.0F) || distance > limit || !std::isfinite(distance))
                continue;
            const vec3 point{origin.x + direction.x * distance, origin.y + direction.y * distance,
                             origin.z + direction.z * distance};
            if (covers(extents(*surface), frame_.local({point.x, point.z})))
                report(ray_hit{true, {}, point, distance}, static_cast<std::uint32_t>(slot));
        }
    }

  private:
    [[nodiscard]] mesh_extents extents(const catalog_surface& surface) const noexcept {
        return extents_of(scope_, placed_.archetype, surface, view_.geometry.tile_size);
    }

    [[nodiscard]] float anchor_height(product_outcome& outcome) const {
        const height_request at{frame_.anchor.x, frame_.anchor.z, placed_.object.plane};
        return bilinear_height(scope_, view_, at, outcome).metres;
    }

    const fp::FpScope& scope_;
    const product_view& view_;
    placement placed_;
    mesh_frame frame_;
};

bool holds(const walk_anchor_window& window, const object_ref& object) noexcept {
    return object.x >= window.west && object.x <= window.east && object.z >= window.south && object.z <= window.north;
}

/// Raises the height to the highest surface that one region lists over the point.
void raise(const fp::FpScope& scope, const product_view& view, const region_block& body,
           const walk_anchor_window& window, const height_request& request, height_result& highest,
           product_outcome& outcome) {
    for (std::size_t slot = 0; slot < object_count(body); ++slot) {
        const auto held = object_at(body, slot, outcome);
        if (!held)
            return;
        const auto object = borrowed(held);
        if (object.plane != request.plane || !holds(window, object))
            continue;
        const auto* archetype = walkable_archetype(view, object);
        if (!archetype)
            continue;
        const auto top = standing_surfaces(scope, view, {*archetype, object})
                             .highest_over({request.world_x, request.world_z}, outcome);
        if (outcome.failed())
            return;
        // The first of equal tops stays, and so does a first NaN.
        if (top && (!highest.found || *top > highest.metres))
            highest = {true, *top};
    }
}

/// The part of a ray inside a box.
struct ray_span {
    float enter = -unreachable, leave = unreachable;
};

struct slab {
    float low, high;
};

/// Cuts the span to one axis of the box. It returns false when the ray never enters that slab.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the origin before the direction, as in a ray.
bool cut(ray_span& span, float origin, float direction, slab axis) noexcept {
    if (std::isnan(origin) || std::isnan(direction))
        return false;
    if (direction == 0.0F)
        return origin >= axis.low && origin <= axis.high;
    const float inverse = 1.0F / direction;
    float near_side = (axis.low - origin) * inverse, far_side = (axis.high - origin) * inverse;
    if (near_side > far_side)
        std::swap(near_side, far_side);
    if (near_side > span.enter)
        span.enter = near_side;
    if (far_side < span.leave)
        span.leave = far_side;
    return true;
}

/// Tells which regions and objects are too far from the shadow of a ray on the ground to be hit.
class ray_shadow {
  public:
    ray_shadow(const fp::FpScope& scope, const ray_request& ray, float tile_size, std::int32_t reach) noexcept
        : scope_(scope), ray_(ray), tile_size_(tile_size), reach_(static_cast<float>(reach) * tile_size) {}

    /// The box of a region has no roof and no floor.
    [[nodiscard]] bool reaches(region_coord region) const noexcept {
        constexpr float tallest = std::numeric_limits<float>::max();
        const auto west = wrap_multiply(region.rx, region_edge), south = wrap_multiply(region.rz, region_edge);
        const auto east = wrap_add(west, region_edge), north = wrap_add(south, region_edge);
        const auto& [plane, origin, direction, limit] = ray_;
        ray_span span;
        if (!cut(span, origin.x, direction.x, {world_x(west) - reach_, world_x(east) + reach_}) ||
            !cut(span, origin.y, direction.y, {-tallest, tallest}) ||
            !cut(span, origin.z, direction.z, {world_z(north) - reach_, world_z(south) + reach_}))
            return false;
        return span.leave >= 0.0F && span.enter <= span.leave && std::max(span.enter, 0.0F) <= limit;
    }

    /// Measures from the southwest corner of the anchor tile, not from the anchor.
    [[nodiscard]] bool reaches(const object_ref& object) const noexcept {
        const auto& [plane, origin, direction, limit] = ray_;
        const float x = world_x(object.x) - origin.x, z = world_z(object.z) - origin.z;
        const float squared = direction.x * direction.x + direction.z * direction.z;
        float along = squared > 0.0F ? (x * direction.x + z * direction.z) / squared : 0.0F;
        // A NaN passes both and fails the last comparison.
        if (along < 0.0F)
            along = 0.0F;
        else if (along > limit)
            along = limit;
        const float off_x = x - direction.x * along, off_z = z - direction.z * along;
        return off_x * off_x + off_z * off_z <= reach_ * reach_;
    }

  private:
    [[nodiscard]] float world_x(std::int32_t tile) const noexcept {
        return tile_to_world_x(scope_, static_cast<float>(tile), tile_size_);
    }
    [[nodiscard]] float world_z(std::int32_t tile) const noexcept {
        return tile_to_world_z(scope_, static_cast<float>(tile), tile_size_);
    }

    const fp::FpScope& scope_;
    const ray_request& ray_;
    float tile_size_, reach_;
};

/// The same ray with a unit direction, or nothing when it cannot land on a surface.
std::optional<ray_request> descending(const fp::FpScope& scope, const ray_request& request) {
    const auto& [plane, origin, direction, limit] = request;
    const float squared = dot(scope, direction, direction);
    if (!(limit >= 0.0F) || !(squared >= 1e-12F) || !std::isfinite(squared) || !std::isfinite(origin.x) ||
        !std::isfinite(origin.y) || !std::isfinite(origin.z))
        return std::nullopt;
    const vec3 unit = normalize(scope, direction);
    return unit.y < 0.0F ? std::optional(ray_request{plane, origin, unit, limit}) : std::nullopt;
}

template <class Report>
void trace_landings(const fp::FpScope& scope, const product_view& view, std::int32_t reach, const ray_request& request,
                    Report report, product_outcome& outcome) {
    const auto ray = descending(scope, request);
    product_outcome outside;
    if (!ray || !check_plane(view, request.plane, outside) || reach < 0)
        return;
    const float tile_size = view.geometry.tile_size;
    const ray_shadow shadow(scope, *ray, tile_size, reach);
    for (const auto region : view.order) {
        const auto* body = shadow.reaches(region) ? view.resident(region) : nullptr;
        for (std::size_t slot = 0; body && slot < object_count(*body); ++slot) {
            if (const auto held = object_at(*body, slot, outcome)) {
                const auto object = borrowed(held);
                if (object.plane == ray->plane && shadow.reaches(object))
                    if (const auto* archetype = walkable_archetype(view, object))
                        standing_surfaces(scope, view, {*archetype, object})
                            .land(
                                *ray,
                                [&](ray_hit hit, std::uint32_t surface_slot) {
                                    report(walk_ray_candidate{hit, object.id, surface_slot});
                                },
                                outcome);
            }
            if (outcome.failed())
                return;
        }
    }
}

void locate_landing(const fp::FpScope& scope, float tile_size, std::int32_t plane, ray_hit& hit) {
    hit.tile = {truncate_i32(std::floor(world_to_tile_x(scope, hit.point.x, tile_size))),
                truncate_i32(std::floor(world_to_tile_z(scope, hit.point.z, tile_size))), plane};
}

} // namespace

height_result sample_walk_surface(const fp::FpScope& scope, const version& snapshot, height_request request,
                                  product_outcome& outcome) {
    return walk_height(scope, product_view_of(snapshot, product_need::catalog), request, outcome);
}

height_result walk_height(const fp::FpScope& scope, const product_view& view, height_request request,
                          product_outcome& outcome) {
    product_outcome outside;
    if (!check_plane(view, request.plane, outside))
        return {};
    const auto window = walk_window(scope, view.geometry, request, walk_reach(scope, *view.snapshot));
    if (!window)
        return {};
    return walk_height_in_window(scope, view, *window, request, outcome);
}

std::optional<walk_anchor_window> walk_window(const fp::FpScope& scope, const tile_geometry& geometry,
                                              height_request request, std::int32_t reach) {
    if (reach < 0 || static_cast<std::uint32_t>(request.plane) >= static_cast<std::uint32_t>(geometry.plane_count))
        return std::nullopt;
    const float x = world_to_tile_x(scope, request.world_x, geometry.tile_size);
    const float z = world_to_tile_z(scope, request.world_z, geometry.tile_size);
    if (!(std::abs(x) < farthest_tile) || !(std::abs(z) < farthest_tile))
        return std::nullopt;
    const auto tile_x = truncate_i32(std::floor(x)), tile_z = truncate_i32(std::floor(z));
    return walk_anchor_window{tile_x - reach, tile_x + reach, tile_z - reach, tile_z + reach};
}

height_result walk_height_in_window(const fp::FpScope& scope, const product_view& view,
                                    const walk_anchor_window& window, height_request request,
                                    product_outcome& outcome) {
    const auto first = region_of(window.west, window.south), last = region_of(window.east, window.north);
    height_result highest{};
    for (auto rz = first.rz; rz <= last.rz; ++rz)
        for (auto rx = first.rx; rx <= last.rx; ++rx) {
            if (const auto* body = view.resident({rx, rz}))
                raise(scope, view, *body, window, request, highest, outcome);
            if (outcome.failed())
                return {};
        }
    return highest;
}

height_result walk_height_in_region(const fp::FpScope& scope, const product_view& view, const region_block& region,
                                    const walk_anchor_window& window, height_request request,
                                    product_outcome& outcome) {
    height_result highest{};
    raise(scope, view, region, window, request, highest, outcome);
    return outcome.failed() ? height_result{} : highest;
}

ray_hit raycast_walk_surface(const fp::FpScope& scope, const version& snapshot, const ray_request& request,
                             product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::catalog);
    return walk_ray_first(scope, view, walk_reach(scope, *view.catalog, view.geometry.tile_size), request, outcome);
}

ray_hit walk_ray_first(const fp::FpScope& scope, const product_view& view, std::int32_t reach,
                       const ray_request& request, product_outcome& outcome) {
    ray_hit nearest{};
    nearest.distance_metres = unreachable;
    trace_landings(
        scope, view, reach, request,
        [&](walk_ray_candidate candidate) {
            if (candidate.hit.distance_metres < nearest.distance_metres)
                nearest = candidate.hit;
        },
        outcome);
    if (outcome.failed() || !nearest.found)
        return {};
    locate_landing(scope, view.geometry.tile_size, request.plane, nearest);
    return nearest;
}

std::vector<walk_ray_candidate> walk_ray_candidates(const fp::FpScope& scope, const product_view& view,
                                                    std::int32_t reach, const ray_request& request,
                                                    product_outcome& outcome) {
    std::vector<walk_ray_candidate> candidates;
    trace_landings(
        scope, view, reach, request, [&](walk_ray_candidate value) { candidates.push_back(value); }, outcome);
    if (outcome.failed())
        return {};
    std::stable_sort(candidates.begin(), candidates.end(), [](const auto& left, const auto& right) {
        return left.hit.distance_metres < right.hit.distance_metres;
    });
    for (auto& candidate : candidates)
        locate_landing(scope, view.geometry.tile_size, request.plane, candidate.hit);
    return candidates;
}

} // namespace khaoz::worlddata::tiles
