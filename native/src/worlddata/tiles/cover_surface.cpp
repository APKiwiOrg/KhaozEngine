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

vec3 corner_normal(const fp::FpScope& scope, const product_view& view, tile_coord corner, product_outcome& outcome) {
    const auto height = [&](std::int32_t east, std::int32_t north) {
        const tile_coord at{wrap_add(corner.x, east), wrap_add(corner.z, north), corner.plane};
        return legacy_corner(scope, view, at, outcome).height_metres;
    };
    const float rise_east = height(1, 0) - height(-1, 0), rise_north = height(0, 1) - height(0, -1);
    const float span = 2.0F * view.geometry.tile_size;
    return normalize(scope, {-rise_east / span, 1.0F, rise_north / span});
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

/// The drawn surface of one tile, which also has ground where nothing is drawn.
class tile_ground {
  public:
    struct point {
        float height;
        vec3 normal;
        bool overlay;
    };

    tile_ground(const fp::FpScope& scope, const product_view& view, tile_coord tile, product_outcome& outcome)
        : scope_(scope), view_(view), tile_(tile), shape_(read_tile_shape(scope, view, tile, outcome)) {
        const bool plain = tile_value(view, tile, overlay_layer, outcome) == 0;
        count_ = triangulate({plain ? tile_cut::Full : shape_.authored.shape, shape_.authored.raw_rotation},
                             shape_.split_sw_ne, triangles_);
    }

    /// Takes the first triangle that holds the point, give or take a rounding step. A point past the last tile has
    /// none.
    [[nodiscard]] point at(plan_point local, bool smooth, product_outcome& outcome) const {
        constexpr float tolerance = -1e-5F;
        for (const auto& triangle : std::span(triangles_).first(count_)) {
            const auto weights = weigh(local, triangle);
            if (!(weights.a >= tolerance && weights.b >= tolerance && weights.c >= tolerance))
                continue;
            const float height = height_at(triangle.a) * weights.a + height_at(triangle.b) * weights.b +
                                 height_at(triangle.c) * weights.c;
            return {height, smooth ? blended_normal(triangle, weights, outcome) : face_normal(triangle),
                    triangle.overlay};
        }
        product_outcome uncovered;
        uncovered.kind = KHAOZ_TILES_OUTCOME_INVALID_OPERATION;
        fail(outcome, uncovered);
        return {};
    }

  private:
    [[nodiscard]] float height_at(lattice_point label) const {
        const auto [first, second] = ends_of(label);
        const float height = shape_.corners.at(static_cast<std::size_t>(first)).height_metres;
        return first == second ? height
                               : (height + shape_.corners.at(static_cast<std::size_t>(second)).height_metres) * 0.5F;
    }

    [[nodiscard]] vec3 normal_at(lattice_point label, product_outcome& outcome) const {
        const auto [first, second] = ends_of(label);
        const auto normal = corner_normal(scope_, view_, corner_tile(tile_, first), outcome);
        return first == second
                   ? normal
                   : normalize_or_up(scope_,
                                     sum(normal, corner_normal(scope_, view_, corner_tile(tile_, second), outcome)));
    }

    [[nodiscard]] vec3 blended_normal(const lattice_triangle& triangle, const triangle_weights& weights,
                                      product_outcome& outcome) const {
        return normalize_or_up(scope_, sum(sum(scaled(normal_at(triangle.a, outcome), weights.a),
                                               scaled(normal_at(triangle.b, outcome), weights.b)),
                                           scaled(normal_at(triangle.c, outcome), weights.c)));
    }

    /// Points up, because the triangles wind counterclockwise.
    [[nodiscard]] vec3 face_normal(const lattice_triangle& triangle) const {
        const auto place = [&](lattice_point label) {
            const auto plan = plan_of(label);
            const float size = view_.geometry.tile_size;
            return vec3{plan.x * size, height_at(label), -plan.z * size};
        };
        const auto a = place(triangle.a);
        return normalize_or_up(scope_,
                               cross(scope_, difference(place(triangle.b), a), difference(place(triangle.c), a)));
    }

    const fp::FpScope& scope_;
    const product_view& view_;
    tile_coord tile_;
    tile_shape shape_;
    triangle_slots triangles_{};
    std::uint32_t count_ = 0;
};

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
verdict judge(const product_view& view, const cover_surface& surface, tile_coord tile, bool overlaid,
              product_outcome& outcome) {
    const auto& layer = surface.layer;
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
    if (layer.exclude_solid_objects && surface.exclusions.solid.holds(tile))
        return {cover_rejection::solid, visible};
    if (layer.exclude_indoors && surface.exclusions.roofed.holds(tile))
        return {cover_rejection::roof, visible};
    return {cover_rejection::none, visible};
}

/// A neighbour counts by its middle.
bool is_allowed(const fp::FpScope& scope, const product_view& view, const cover_surface& surface, tile_coord tile,
                product_outcome& outcome) {
    const bool overlaid =
        tile_value(view, tile, overlay_layer, outcome) != 0 && overlay_covers(scope, view, tile, {0.5F, 0.5F}, outcome);
    return judge(view, surface, tile, overlaid, outcome).reason == cover_rejection::none;
}

float door_factor(const cover_surface& surface, planar_point at) {
    const bool near = std::ranges::any_of(surface.exclusions.doors, [&](planar_point door) {
        const float x = at.x - door.x, z = at.z - door.z;
        return std::sqrt(x * x + z * z) < surface.layer.door_clearance;
    });
    return near ? 0.0F : 1.0F;
}

float edge_factor(const fp::FpScope& scope, const product_view& view, const cover_surface& surface, tile_coord tile,
                  plan_point local, product_outcome& outcome) {
    struct side {
        std::int32_t east, north;
        float tiles;
    };
    const std::array<side, 4> sides{
        {{-1, 0, local.x}, {1, 0, 1.0F - local.x}, {0, -1, local.z}, {0, 1, 1.0F - local.z}}};
    float factor = 1.0F;
    if (surface.layer.edge_fade <= 0.0F)
        return factor;
    for (const auto& [east, north, tiles] : sides) {
        const float share = tiles * view.geometry.tile_size / surface.layer.edge_fade;
        // A side at the fade distance or behind it changes nothing, so its tile needs no look.
        if (share < 1.0F &&
            !is_allowed(scope, view, surface, {wrap_add(tile.x, east), wrap_add(tile.z, north), tile.plane}, outcome))
            factor = minimum_f32(factor, share);
    }
    return factor;
}

} // namespace

cover_sample sample_cover(const fp::FpScope& scope, const product_view& view, const cover_surface& surface,
                          planar_point at, product_outcome& outcome) {
    const auto cell = cell_under(scope, view.geometry, {at.x, at.z, surface.layer.plane});
    const tile_coord tile{cell.west, cell.south, surface.layer.plane};
    const plan_point local{cell.tile_x - static_cast<float>(tile.x), cell.tile_z - static_cast<float>(tile.z)};
    const auto ground = tile_ground(scope, view, tile, outcome).at(local, surface.smooth_normals, outcome);
    cover_sample sample{ground.height, ground.normal, 0.0F, cover_rejection::zero_raster, 0};
    if (const float density = raster_density(surface.layer, at); density > 0.0F) {
        const auto found = judge(view, surface, tile, ground.overlay, outcome);
        sample.reason = found.reason;
        sample.visible_material = found.visible_material;
        if (found.reason == cover_rejection::none) {
            const float door = door_factor(surface, at), edge = edge_factor(scope, view, surface, tile, local, outcome);
            sample.density = std::clamp(density * door * edge, 0.0F, 1.0F);
            if (door == 0.0F)
                sample.reason = cover_rejection::door;
            else if (edge == 0.0F)
                sample.reason = cover_rejection::edge_fade;
        }
    }
    return outcome.failed() ? cover_sample{} : sample;
}

} // namespace khaoz::worlddata::tiles
