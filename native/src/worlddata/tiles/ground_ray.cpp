#include "ground_ray.hpp"

#include "common/fp_scope.hpp"
#include "ground_triangles.hpp"
#include "pick_inputs.hpp"
#include "vector_math.hpp"

#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <optional>
#include <span>

namespace khaoz::worlddata::tiles {
namespace {

constexpr float unreachable = std::numeric_limits<float>::infinity();
constexpr std::int32_t most_tiles = 100'000;
/// Lets a ray hit just outside a triangle, so rounding cannot open a gap along a shared edge.
constexpr float edge_slack = 1e-5F;

struct unit_ray {
    vec3 origin, direction;
};

/// One axis of the march, in tiles. Distances are measured along the ray.
struct axis_march {
    std::int32_t tile, step;
    float next_crossing, spacing;
};

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the position before the direction, as in a ray.
axis_march start_march(float position, float direction) noexcept {
    const bool ahead = direction > 0.0F;
    axis_march axis{truncate_i32(std::floor(position)), ahead ? 1 : -1, unreachable, unreachable};
    if (std::abs(direction) < 1e-9F)
        return axis;
    axis.spacing = std::abs(1.0F / direction);
    const float to_edge =
        ahead ? static_cast<float>(wrap_add(axis.tile, 1)) - position : position - static_cast<float>(axis.tile);
    axis.next_crossing = to_edge * axis.spacing;
    return axis;
}

/// Enters the next tile and returns the distance of the crossing.
float cross_edge(axis_march& axis) noexcept {
    const float crossing = axis.next_crossing;
    axis.tile = wrap_add(axis.tile, axis.step);
    axis.next_crossing += axis.spacing;
    return crossing;
}

vec3 offset(const vec3& from, const vec3& to) noexcept { return {to.x - from.x, to.y - from.y, to.z - from.z}; }

/// Moller-Trumbore for either face. NaN passes the edge tests, as in the managed code, and the last test stops it.
std::optional<float> meet(const fp::FpScope& scope, const unit_ray& ray, const ground_triangle& triangle) noexcept {
    const vec3& corner = triangle.a.local_metres;
    const vec3 to_b = offset(corner, triangle.b.local_metres), to_c = offset(corner, triangle.c.local_metres);
    const vec3 across = cross(scope, ray.direction, to_c);
    const float determinant = dot(scope, to_b, across);
    if (std::abs(determinant) < 1e-9F)
        return std::nullopt;
    const float inverse = 1.0F / determinant;
    const vec3 to_origin = offset(corner, ray.origin);
    const float weight_b = dot(scope, to_origin, across) * inverse;
    if (weight_b < -edge_slack || weight_b > 1.0F + edge_slack)
        return std::nullopt;
    const vec3 around = cross(scope, to_origin, to_b);
    const float weight_c = dot(scope, ray.direction, around) * inverse;
    if (weight_c < -edge_slack || weight_b + weight_c > 1.0F + edge_slack)
        return std::nullopt;
    const float distance = dot(scope, to_c, around) * inverse;
    return distance >= 0.0F ? std::optional(distance) : std::nullopt;
}

ray_hit hit_tile(const fp::FpScope& scope, const product_view& view, const unit_ray& ray, tile_coord tile,
                 float max_metres, bool include_no_draw, product_outcome& outcome) {
    // The managed pick measures every vertex from tile (0, 0), which rounds differently far away.
    const tile_origin world{0, 0, view.geometry.tile_size};
    std::array<ground_triangle, 4> triangles{};
    const auto cell = describe_ground(scope, view, tile, include_no_draw, world, triangles, outcome);
    float nearest = unreachable;
    for (const auto& triangle : std::span(triangles).first(cell.triangle_count))
        if (const auto distance = meet(scope, ray, triangle); distance && *distance < nearest)
            nearest = *distance;
    if (std::isinf(nearest) || nearest > max_metres)
        return {};
    const auto& [origin, direction] = ray;
    return {true,
            tile,
            {origin.x + direction.x * nearest, origin.y + direction.y * nearest, origin.z + direction.z * nearest},
            nearest};
}

} // namespace

ray_hit raycast_ground(const fp::FpScope& scope, const version& snapshot, const ray_request& request,
                       product_outcome& outcome) {
    return ground_hit(scope, product_view_of(snapshot, product_need::world), request, outcome);
}

ray_hit ground_hit(const fp::FpScope& scope, const product_view& view, const ray_request& request,
                   product_outcome& outcome, const scene_pick_inputs* inputs) {
    if (dot(scope, request.direction, request.direction) < 1e-12F)
        return {};
    const unit_ray ray{request.origin, normalize(scope, request.direction)};
    const float tile_size = view.geometry.tile_size;
    const float along_x = world_to_tile_x(scope, ray.direction.x, tile_size);
    const float along_z = world_to_tile_z(scope, ray.direction.z, tile_size);
    const bool vertical = std::abs(along_x) < 1e-6F && std::abs(along_z) < 1e-6F;
    auto x = start_march(world_to_tile_x(scope, ray.origin.x, tile_size), along_x);
    auto z = start_march(world_to_tile_z(scope, ray.origin.z, tile_size), along_z);

    float travelled = 0.0F;
    for (std::int32_t visited = 0; travelled <= request.max_metres && visited < most_tiles; ++visited) {
        const tile_coord tile{x.tile, z.tile, request.plane};
        const auto* region = inputs ? inputs->region(region_of(tile.x, tile.z)) : nullptr;
        const auto hit = !inputs || (region && region->has_ground_mesh != 0)
                             ? hit_tile(scope, view, ray, tile, request.max_metres, inputs == nullptr, outcome)
                             : ray_hit{};
        if (hit.found || vertical || outcome.failed())
            return hit;
        travelled = cross_edge(x.next_crossing < z.next_crossing ? x : z);
    }
    return {};
}

} // namespace khaoz::worlddata::tiles
