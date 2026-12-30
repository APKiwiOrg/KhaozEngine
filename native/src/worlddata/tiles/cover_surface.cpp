#include "cover_surface.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "ground_triangles.hpp"
#include "manifest.hpp"
#include "vector_math.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <span>

namespace khaoz::worlddata::tiles {
namespace {

using enum lattice_point;
using triangle_slots = std::array<lattice_triangle, 4>;

constexpr vec3 upward{0.0F, 1.0F, 0.0F};

vec3 sum(const vec3& left, const vec3& right) noexcept {
    return {left.x + right.x, left.y + right.y, left.z + right.z};
}

vec3 difference(const vec3& left, const vec3& right) noexcept {
    return {left.x - right.x, left.y - right.y, left.z - right.z};
}

vec3 scaled(const vec3& value, float factor) noexcept { return {value.x * factor, value.y * factor, value.z * factor}; }

vec3 normalize_or_up(const fp::FpScope& scope, const vec3& value) noexcept {
    return dot(scope, value, value) > 1e-12F ? normalize(scope, value) : upward;
}

plan_point plan_of(lattice_point point) { return lattice_plan.at(static_cast<std::size_t>(point)); }

float interpolate(float from, float to, float part) noexcept { return from + (to - from) * part; }

/// The raster ends with its last samples, not half a cell behind them.
float raster_density(const manifest_foliage& layer, planar_point at) {
    const float u = (at.x - layer.origin_x) / layer.cell_size, v = (at.z - layer.origin_z) / layer.cell_size;
    const auto last_x = layer.width - 1, last_z = layer.height - 1;
    if (u < 0.0F || v < 0.0F || u > static_cast<float>(last_x) || v > static_cast<float>(last_z))
        return 0.0F;
    const auto x0 = std::min(truncate_i32(std::floor(u)), last_x), z0 = std::min(truncate_i32(std::floor(v)), last_z);
    const auto x1 = std::min(x0 + 1, last_x), z1 = std::min(z0 + 1, last_z);
    const auto& density = required_row(layer.density);
    const auto stored = [&](std::int32_t x, std::int32_t z) {
        return static_cast<float>(
            std::to_integer<int>(density[static_cast<std::size_t>(std::int64_t{z} * layer.width + x)]));
    };
    const float along_x = u - static_cast<float>(x0), along_z = v - static_cast<float>(z0);
    const float south = interpolate(stored(x0, z0), stored(x1, z0), along_x);
    const float north = interpolate(stored(x0, z1), stored(x1, z1), along_x);
    return interpolate(south, north, along_z) / 255.0F;
}

struct triangle_weights {
    float a, b, c;
};

triangle_weights weigh(plan_point point, const lattice_triangle& triangle) {
    const auto a = plan_of(triangle.a), b = plan_of(triangle.b), c = plan_of(triangle.c);
    const float denominator = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
    const float weight_a = ((b.z - c.z) * (point.x - c.x) + (c.x - b.x) * (point.z - c.z)) / denominator;
    const float weight_b = ((c.z - a.z) * (point.x - c.x) + (a.x - c.x) * (point.z - c.z)) / denominator;
    return {weight_a, weight_b, 1.0F - weight_a - weight_b};
}

/// The height of a point of the lattice, from those of the corners.
float height_at(const std::array<float, 4>& corners, lattice_point label) {
    const auto [first, second] = ends_of(label);
    const float height = corners.at(static_cast<std::size_t>(first));
    return first == second ? height : (height + corners.at(static_cast<std::size_t>(second))) * 0.5F;
}

/// Points up, because the triangles wind counterclockwise.
vec3 face_normal(const fp::FpScope& scope, float tile_size, const std::array<float, 4>& corners,
                 const lattice_triangle& triangle) {
    const auto place = [&](lattice_point label) {
        const auto plan = plan_of(label);
        return vec3{plan.x * tile_size, height_at(corners, label), -plan.z * tile_size};
    };
    const auto a = place(triangle.a);
    return normalize_or_up(scope, cross(scope, difference(place(triangle.b), a), difference(place(triangle.c), a)));
}

/// The z of the managed two-dimensional cross product, from `from` to `to` and to the point.
float turn(plan_point from, plan_point to, plan_point point) noexcept {
    return (to.x - from.x) * (point.z - from.z) - (to.z - from.z) * (point.x - from.x);
}

/// The rule for a neighbour. It cuts the authored shape even where no overlay lies, and measures its edges another way
/// than the ground does.
bool overlay_covers(const fp::FpScope& scope, const product_view& view, tile_coord tile, plan_point point,
                    product_outcome& outcome) {
    constexpr float tolerance = -1e-6F;
    const auto shape = read_tile_shape(scope, view, tile, outcome);
    triangle_slots triangles{};
    const auto count = triangulate(shape.authored, shape.split_sw_ne, triangles);
    return std::ranges::any_of(std::span(triangles).first(count), [&](const lattice_triangle& triangle) {
        const auto a = plan_of(triangle.a), b = plan_of(triangle.b), c = plan_of(triangle.c);
        return triangle.overlay && turn(a, b, point) >= tolerance && turn(b, c, point) >= tolerance &&
               turn(c, a, point) >= tolerance;
    });
}

struct verdict {
    cover_rejection reason;
    std::uint16_t visible_material;
};

/// The rules for a whole tile. `overlaid` tells whether its overlay, if it has one, covers the point.
verdict judge(const product_view& view, const cover_source& source, tile_coord tile, bool overlaid,
              product_outcome& outcome) {
    const auto& layer = source.layer;
    if (!view.resident(region_of(tile.x, tile.z)))
        return {cover_rejection::absent_region, 0};
    const auto underlay = tile_value(view, tile, underlay_layer, outcome);
    if (underlay == 0)
        return {cover_rejection::void_underlay, 0};
    const auto overlay = tile_value(view, tile, overlay_layer, outcome);
    const auto visible = overlay != 0 && overlaid ? overlay : underlay;
    const auto& allowed = layer.allowed_underlays;
    if (!allowed.empty() && std::ranges::find(allowed, visible) == allowed.end())
        return {cover_rejection::underlay_not_allowed, visible};
    if (const auto* material = find_material(*view.catalog, visible);
        material && material->kind == material_kind::water)
        return {cover_rejection::water, visible};
    if (layer.exclude_indoors && (tile_value(view, tile, settings_layer, outcome) & tile_setting::Indoors) != 0)
        return {cover_rejection::indoors, visible};
    if (layer.exclude_solid_objects && source.exclusions.solid.holds(tile))
        return {cover_rejection::solid, visible};
    if (layer.exclude_indoors && source.exclusions.roofed.holds(tile))
        return {cover_rejection::roof, visible};
    return {cover_rejection::none, visible};
}

/// A neighbour counts by its middle.
bool is_allowed(const fp::FpScope& scope, const product_view& view, const cover_source& source, tile_coord tile,
                product_outcome& outcome) {
    const bool overlaid =
        tile_value(view, tile, overlay_layer, outcome) != 0 && overlay_covers(scope, view, tile, {0.5F, 0.5F}, outcome);
    return judge(view, source, tile, overlaid, outcome).reason == cover_rejection::none;
}

float door_factor(const fp::FpScope& scope, const cover_source& source, planar_point at) {
    const bool near = std::ranges::any_of(source.exclusions.doors, [&](planar_point door) {
        return planar_distance(scope, at, door) < source.layer.door_clearance;
    });
    return near ? 0.0F : 1.0F;
}

float edge_factor(const fp::FpScope& scope, const product_view& view, const cover_source& source, tile_coord tile,
                  plan_point local, product_outcome& outcome) {
    struct side {
        std::int32_t east, north;
        float tiles;
    };
    const std::array<side, 4> sides{
        {{-1, 0, local.x}, {1, 0, 1.0F - local.x}, {0, -1, local.z}, {0, 1, 1.0F - local.z}}};
    float factor = 1.0F;
    if (source.layer.edge_fade <= 0.0F)
        return factor;
    for (const auto& [east, north, tiles] : sides) {
        const float share = tiles * view.geometry.tile_size / source.layer.edge_fade;
        // A side at the fade distance or behind it changes nothing, so its tile needs no look.
        if (share < 1.0F &&
            !is_allowed(scope, view, source, {wrap_add(tile.x, east), wrap_add(tile.z, north), tile.plane}, outcome))
            factor = minimum_f32(factor, share);
    }
    return factor;
}

} // namespace

/// The drawn surface of a tile, which also has ground where nothing is drawn.
const cover_sampler::tile_ground& cover_sampler::ground_of(tile_coord tile, product_outcome& outcome) {
    return grounds_.at(tile, outcome, [&] {
        const auto shape = read_tile_shape(scope_, view_, tile, outcome);
        const bool plain = tile_value(view_, tile, overlay_layer, outcome) == 0;
        tile_ground ground{};
        std::ranges::transform(shape.corners, ground.metres.begin(), &corner_sample::height_metres);
        ground.count = triangulate({plain ? tile_cut::Full : shape.authored.shape, shape.authored.raw_rotation},
                                   shape.split_sw_ne, ground.triangles);
        return ground;
    });
}

vec3 cover_sampler::corner_normal(tile_coord corner, product_outcome& outcome) {
    return normals_.at(corner, outcome, [&] {
        const auto height = [&](std::int32_t east, std::int32_t north) {
            const tile_coord at{wrap_add(corner.x, east), wrap_add(corner.z, north), corner.plane};
            return legacy_corner(scope_, view_, at, outcome).height_metres;
        };
        const float rise_east = height(1, 0) - height(-1, 0), rise_north = height(0, 1) - height(0, -1);
        const float span = 2.0F * view_.geometry.tile_size;
        return normalize(scope_, {-rise_east / span, 1.0F, rise_north / span});
    });
}

vec3 cover_sampler::normal_at(tile_coord tile, lattice_point label, product_outcome& outcome) {
    const auto [first, second] = ends_of(label);
    const auto normal = corner_normal(corner_tile(tile, first), outcome);
    return first == second ? normal
                           : normalize_or_up(scope_, sum(normal, corner_normal(corner_tile(tile, second), outcome)));
}

/// Takes the first triangle that holds the point, give or take a rounding step. Outside the world there is none.
cover_sampler::ground_point cover_sampler::ground_at(tile_coord tile, plan_point local, bool smooth,
                                                     product_outcome& outcome) {
    constexpr float tolerance = -1e-5F;
    const auto& ground = ground_of(tile, outcome);
    for (const auto& triangle : std::span(ground.triangles).first(ground.count)) {
        const auto weights = weigh(local, triangle);
        if (!(weights.a >= tolerance && weights.b >= tolerance && weights.c >= tolerance))
            continue;
        const auto& corners = ground.metres;
        const float height = height_at(corners, triangle.a) * weights.a + height_at(corners, triangle.b) * weights.b +
                             height_at(corners, triangle.c) * weights.c;
        if (!smooth)
            return {height, face_normal(scope_, view_.geometry.tile_size, corners, triangle), triangle.overlay};
        // Each reads corners of its own, and the first one that fails names the refusal.
        const auto a = scaled(normal_at(tile, triangle.a, outcome), weights.a);
        const auto b = scaled(normal_at(tile, triangle.b, outcome), weights.b);
        const auto c = scaled(normal_at(tile, triangle.c, outcome), weights.c);
        return {height, normalize_or_up(scope_, sum(sum(a, b), c)), triangle.overlay};
    }
    product_outcome uncovered;
    uncovered.kind = KHAOZ_TILES_OUTCOME_INVALID_OPERATION;
    fail(outcome, uncovered);
    return {};
}

cover_sample cover_sampler::sample(const cover_source& source, planar_point at, product_outcome& outcome) {
    const auto cell = cell_under(scope_, view_.geometry, {at.x, at.z, source.layer.plane});
    const tile_coord tile{cell.west, cell.south, source.layer.plane};
    const plan_point local{cell.tile_x - static_cast<float>(tile.x), cell.tile_z - static_cast<float>(tile.z)};
    const auto ground = ground_at(tile, local, source.smooth_normals, outcome);
    cover_sample sample{ground.height, ground.normal, 0.0F, cover_rejection::zero_raster, 0};
    if (const float density = raster_density(source.layer, at); density > 0.0F) {
        const auto found = judge(view_, source, tile, ground.overlay, outcome);
        sample.reason = found.reason;
        sample.visible_material = found.visible_material;
        if (found.reason == cover_rejection::none) {
            const float door = door_factor(scope_, source, at),
                        edge = edge_factor(scope_, view_, source, tile, local, outcome);
            sample.density = std::clamp(density * door * edge, 0.0F, 1.0F);
            if (door == 0.0F)
                sample.reason = cover_rejection::door;
            else if (edge == 0.0F)
                sample.reason = cover_rejection::edge_fade;
        }
    }
    return outcome.failed() ? cover_sample{} : sample;
}

cover_sample sample_cover(const fp::FpScope& scope, const product_view& view, const cover_source& source,
                          planar_point at, product_outcome& outcome) {
    return cover_sampler(scope, view).sample(source, at, outcome);
}

} // namespace khaoz::worlddata::tiles
