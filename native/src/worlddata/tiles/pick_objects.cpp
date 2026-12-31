#include "pick_objects.hpp"

#include "pick_cut.hpp"
#include "placement.hpp"
#include "ray_box.hpp"
#include "tile_math.hpp"
#include "worlddata/math/portable_math.hpp"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <optional>
#include <tuple>

namespace khaoz::worlddata::tiles {
namespace {

bool can_pick(const fp::FpScope& scope, const ray_request& ray) noexcept {
    return !(ray.max_metres <= 0.F || dot(scope, ray.direction, ray.direction) <= 1e-12F);
}

struct search_area {
    std::int32_t west, south, east, north;
};

std::optional<search_area> search_for(const fp::FpScope& scope, const ray_request& ray, float tile_size,
                                      product_outcome& outcome) {
    constexpr std::int32_t pad = 8;
    const auto& [plane, origin, direction, reach] = ray;
    const float x0 = world_to_tile_x(scope, origin.x, tile_size);
    const float x1 = world_to_tile_x(scope, origin.x + direction.x * reach, tile_size);
    const float z0 = world_to_tile_z(scope, origin.z, tile_size);
    const float z1 = world_to_tile_z(scope, origin.z + direction.z * reach, tile_size);
    const auto west = truncate_i32(std::floor(minimum_f32(x0, x1)));
    const auto east = truncate_i32(std::ceil(maximum_f32(x0, x1)));
    const auto south = truncate_i32(std::floor(minimum_f32(z0, z1)));
    const auto north = truncate_i32(std::ceil(maximum_f32(z0, z1)));
    const auto start_x = wrap_add(west, -pad);
    const auto start_z = wrap_add(south, -pad);
    const auto width = wrap_add(wrap_add(east, wrap_multiply(west, -1)), 2 * pad + 1);
    const auto height = wrap_add(wrap_add(north, wrap_multiply(south, -1)), 2 * pad + 1);
    if (width <= 0 || height <= 0)
        return std::nullopt;
    const auto end_x = far_edge(start_x, width);
    const auto end_z = far_edge(start_z, height);
    if (!end_x || !end_z) {
        outcome.kind = KHAOZ_TILES_OUTCOME_INVALID_OPERATION;
        return std::nullopt;
    }
    return search_area{start_x, start_z, *end_x, *end_z};
}

bool finite(const vec3& value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

vec3 unrotate(const vec3& value, float cosine, float sine) noexcept {
    return {value.x * cosine + value.z * sine, value.y, -value.x * sine + value.z * cosine};
}

std::optional<object_pick_hit> hit_box(const fp::FpScope& scope, const product_view& view, const ray_request& ray,
                                       const scene_pick_inputs& inputs, bool gameplay, const pick_object_box& box,
                                       product_outcome& outcome) {
    const auto object = find_attached(view, box.source.region, box.source.slot, outcome);
    if (!object.object || object.archetype == nullptr)
        return std::nullopt;
    const auto item = borrowed(object.object);
    if (item.id != box.source.id || item.plane != ray.plane)
        return std::nullopt;

    const auto centre = anchor(scope, view, {*object.archetype, item}, outcome);
    if (outcome.failed())
        return std::nullopt;
    const float inverted = -yaw_radians(scope, item.rotation, object.archetype->yaw_offset_degrees);
    const float cos = math::cosf(inverted);
    const float sin = math::sinf(inverted);
    const vec3 relative{ray.origin.x - centre.x, ray.origin.y - centre.y, ray.origin.z - centre.z};
    const auto start = unrotate(relative, cos, sin);
    const auto direction = unrotate(ray.direction, cos, sin);
    ray_span segment;
    if (!intersect_box(start, direction, box.low, box.high, segment) || segment.enter >= ray.max_metres)
        return std::nullopt;
    const bool starts_inside = start.x >= box.low.x && start.x <= box.high.x && start.y >= box.low.y &&
                               start.y <= box.high.y && start.z >= box.low.z && start.z <= box.high.z;
    if (inputs.cut && (box.cut || (gameplay && inputs.cuts(item.archetype_id)))) {
        const float limit = minimum_f32(segment.leave, ray.max_metres);
        if (!finite(ray.origin) || !finite(ray.direction) || !std::isfinite(segment.enter) || !std::isfinite(limit) ||
            limit < segment.enter) {
            outcome.kind = KHAOZ_TILES_OUTCOME_ARGUMENT;
            return std::nullopt;
        }
        const auto visible = pick_first_uncut(*inputs.cut, ray.origin, ray.direction, {segment.enter, limit});
        if (!visible || *visible >= limit)
            return std::nullopt;
        segment.enter = *visible;
    }

    if (gameplay && inputs.region(region_of(item.x, item.z)) == nullptr)
        return std::nullopt;
    return object_pick_hit{item.id, segment.enter, starts_inside};
}

} // namespace

std::vector<pick_object_slot> pick_object_candidates(const fp::FpScope& scope, const product_view& view,
                                                     const ray_request& ray, product_outcome& outcome) {
    const auto area = can_pick(scope, ray) ? search_for(scope, ray, view.geometry.tile_size, outcome) : std::nullopt;
    if (!area)
        return {};
    const auto first = region_of(area->west, area->south);
    const auto last = region_of(area->east - 1, area->north - 1);
    if (first.rx > last.rx || first.rz > last.rz)
        return {};
    std::vector<pick_object_slot> candidates;
    for (auto rz = first.rz; rz <= last.rz; ++rz) {
        for (auto rx = first.rx; rx <= last.rx; ++rx) {
            const region_coord key{rx, rz};
            const auto* body = view.resident(key);
            for (std::size_t slot = 0; body && slot < object_count(*body); ++slot) {
                const auto held = object_at(*body, slot, outcome);
                if (!held)
                    return {};
                const auto object = borrowed(held);
                if (object.plane == ray.plane && object.x >= area->west && object.x < area->east &&
                    object.z >= area->south && object.z < area->north &&
                    find_archetype(*view.catalog, object.archetype_id))
                    candidates.push_back({key, static_cast<std::uint32_t>(slot), object.id});
            }
        }
    }
    return candidates;
}

std::vector<object_pick_hit> pick_objects(const fp::FpScope& scope, const product_view& view, const ray_request& ray,
                                          const scene_pick_inputs& inputs, bool gameplay,
                                          std::span<const pick_object_box> boxes, product_outcome& outcome) {
    if (!can_pick(scope, ray))
        return {};
    std::vector<object_pick_hit> hits;
    for (const auto& box : boxes) {
        if (const auto hit = hit_box(scope, view, ray, inputs, gameplay, box, outcome))
            hits.push_back(*hit);
        if (outcome.failed())
            return {};
    }
    std::ranges::sort(hits, [](const auto& left, const auto& right) {
        return std::tie(left.distance, left.id) < std::tie(right.distance, right.id);
    });
    return hits;
}

} // namespace khaoz::worlddata::tiles
