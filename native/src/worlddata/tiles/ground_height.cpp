#include "ground_height.hpp"

#include "common/fp_scope.hpp"
#include "ground_triangles.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>

namespace khaoz::worlddata::tiles {
namespace {

/// East and north of a tile's southwest corner, in tiles.
struct plan_point {
    float x, z;
};

/// Indexed by lattice_point.
constexpr std::array<plan_point, 8> lattice_plan{
    {{0.0F, 0.0F}, {1.0F, 0.0F}, {0.0F, 1.0F}, {1.0F, 1.0F}, {0.5F, 0.0F}, {1.0F, 0.5F}, {0.5F, 1.0F}, {0.0F, 0.5F}}};

struct vertex_weights {
    float a, b, c;
};

vertex_weights weigh(plan_point point, const ground_triangle& triangle) {
    const auto plan = [](const ground_vertex& vertex) {
        return lattice_plan.at(static_cast<std::size_t>(vertex.label));
    };
    const auto a = plan(triangle.a), b = plan(triangle.b), c = plan(triangle.c);
    const plan_point ab{b.x - a.x, b.z - a.z}, ac{c.x - a.x, c.z - a.z}, ap{point.x - a.x, point.z - a.z};
    const float determinant = ab.x * ac.z - ac.x * ab.z;
    const float weight_b = (ap.x * ac.z - ac.x * ap.z) / determinant;
    const float weight_c = (ab.x * ap.z - ap.x * ab.z) / determinant;
    return {1.0F - weight_b - weight_c, weight_b, weight_c};
}

/// Rounding can carry the sum past the vertices, so it is held between the lowest and the highest one.
float height_on(const ground_triangle& triangle, vertex_weights weights) noexcept {
    const float a = triangle.a.local_metres.y, b = triangle.b.local_metres.y, c = triangle.c.local_metres.y;
    const float height = a + weights.b * (b - a) + weights.c * (c - a);
    return std::clamp(height, minimum_f32(a, minimum_f32(b, c)), maximum_f32(a, maximum_f32(b, c)));
}

/// Takes the triangle whose least weight is highest. A tie keeps the earlier one.
height_result height_under(plan_point point, std::span<const ground_triangle> triangles) {
    const ground_triangle* drawn = nullptr;
    vertex_weights weights{};
    float highest = -std::numeric_limits<float>::infinity();
    for (const auto& triangle : triangles) {
        const auto candidate = weigh(point, triangle);
        const float least = minimum_f32(candidate.a, minimum_f32(candidate.b, candidate.c));
        if (least <= highest)
            continue;
        drawn = &triangle;
        weights = candidate;
        highest = least;
    }
    return drawn != nullptr ? height_result{true, height_on(*drawn, weights)} : height_result{};
}

/// False for NaN. The upper bound is the first float past the signed range.
bool has_tile(float position) noexcept { return position >= -0x1p31F && position < 0x1p31F; }

} // namespace

height_result sample_ground(const fp::FpScope& scope, const version& snapshot, height_request request,
                            product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::world);
    const float tile_x = world_to_tile_x(scope, request.world_x, view.geometry.tile_size);
    const float tile_z = world_to_tile_z(scope, request.world_z, view.geometry.tile_size);
    product_outcome missed;
    if (!check_plane(view, request.plane, missed) || !has_tile(tile_x) || !has_tile(tile_z))
        return {};

    const tile_coord tile{truncate_i32(std::floor(tile_x)), truncate_i32(std::floor(tile_z)), request.plane};
    const plan_point point{tile_x - static_cast<float>(tile.x), tile_z - static_cast<float>(tile.z)};
    std::array<ground_triangle, 4> triangles{};
    const auto cell =
        describe_ground(scope, view, tile, false, {tile.x, tile.z, view.geometry.tile_size}, triangles, outcome);
    return height_under(point, std::span(triangles).first(cell.triangle_count));
}

} // namespace khaoz::worlddata::tiles
