#include "pick_surface.hpp"

#include "common/fp_scope.hpp"
#include "ray_box.hpp"
#include "tile_math.hpp"
#include "vector_math.hpp"
#include "walk_queries.hpp"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <tuple>

namespace khaoz::worlddata::tiles {
namespace {

bool finite(const vec3& value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

ray_hit water_hit(const fp::FpScope& scope, const ray_request& ray, float tile_size,
                  const khaoz_tiles_pick_water& water) noexcept {
    const vec3 low{water.center_x - water.half_extent_x, water.surface_y, water.center_z - water.half_extent_z};
    const vec3 high{water.center_x + water.half_extent_x, water.surface_y, water.center_z + water.half_extent_z};
    ray_span interval;
    if (!intersect_box(ray.origin, ray.direction, low, high, interval) || interval.enter > ray.max_metres)
        return {};

    const auto& [plane, origin, direction, limit] = ray;
    const float distance = interval.enter;
    const vec3 point{origin.x + direction.x * distance, origin.y + direction.y * distance,
                     origin.z + direction.z * distance};
    const auto tile_x = [&](float world) { return world_to_tile_x(scope, world, tile_size); };
    const auto tile_z = [&](float world) { return world_to_tile_z(scope, world, tile_size); };

    // Prepared rectangles have lattice edges. Rounding restores the edge before clamping its inclusive hit.
    const auto min_x = truncate_i32(std::nearbyint(tile_x(low.x)));
    const auto max_x = wrap_add(truncate_i32(std::nearbyint(tile_x(high.x))), -1);
    const auto min_z = truncate_i32(std::nearbyint(tile_z(high.z)));
    const auto max_z = wrap_add(truncate_i32(std::nearbyint(tile_z(low.z))), -1);
    if (max_x < min_x || max_z < min_z)
        return {};
    const auto x = std::clamp(truncate_i32(std::floor(tile_x(point.x))), min_x, max_x);
    const auto z = std::clamp(truncate_i32(std::floor(tile_z(point.z))), min_z, max_z);
    return {true, {x, z, plane}, point, distance};
}

ray_hit nearest_water(const fp::FpScope& scope, const ray_request& ray, float tile_size,
                      std::span<const khaoz_tiles_pick_water> water) noexcept {
    if (ray.direction.y == 0.F)
        return {};
    ray_hit best{};
    for (const auto& rectangle : water) {
        const auto hit = water_hit(scope, ray, tile_size, rectangle);
        if (hit.found && (!best.found || std::tie(hit.distance_metres, hit.tile.x, hit.tile.z) <
                                             std::tie(best.distance_metres, best.tile.x, best.tile.z)))
            best = hit;
    }
    return best;
}

} // namespace

ray_hit pick_surface(const fp::FpScope& scope, const product_view& view, std::int32_t reach, const ray_request& request,
                     const scene_pick_inputs& inputs, product_outcome& outcome) {
    const float squared = dot(scope, request.direction, request.direction);
    if (!(request.max_metres >= 0.F) || !(squared >= 1e-12F) || !std::isfinite(squared) || !finite(request.origin))
        return {};
    const ray_request ray{request.plane, request.origin, normalize(scope, request.direction), request.max_metres};
    auto best = ground_hit(scope, view, ray, outcome, &inputs);
    if (outcome.failed())
        return {};
    const auto water = nearest_water(scope, ray, view.geometry.tile_size, inputs.water);
    if (water.found && (!best.found || water.distance_metres < best.distance_metres))
        best = water;
    const auto deck = walk_ray_first(scope, view, reach, ray, outcome, &inputs);
    if (outcome.failed())
        return {};
    return deck.found && (!best.found || deck.distance_metres <= best.distance_metres) ? deck : best;
}

} // namespace khaoz::worlddata::tiles
