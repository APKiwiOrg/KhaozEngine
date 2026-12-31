#include "collider_rows.hpp"

#include "collider_hash.hpp"
#include "collision_object_marks.hpp"
#include "common/fp_scope.hpp"
#include "corner_rectangle.hpp"
#include "ground_lattice.hpp"
#include "ground_triangles.hpp"
#include "physics_rows.hpp"
#include "walk_extents.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <optional>
#include <span>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr float infinity = std::numeric_limits<float>::infinity();
constexpr quat identity_turn{0.0F, 0.0F, 0.0F, 1.0F};
constexpr std::int32_t base_plane = 0;
constexpr std::size_t lattice = std::size_t{region_edge} + 1;

class bounds_accumulator {
  public:
    void add(vec3 position) noexcept {
        min_ = {minimum_f32(position.x, min_.x), minimum_f32(position.y, min_.y), minimum_f32(position.z, min_.z)};
        max_ = {maximum_f32(position.x, max_.x), maximum_f32(position.y, max_.y), maximum_f32(position.z, max_.z)};
    }

    [[nodiscard]] collider_bounds widened() const noexcept {
        const auto widen = [](vec3 value, float direction) {
            return vec3{std::nextafter(value.x, direction), std::nextafter(value.y, direction),
                        std::nextafter(value.z, direction)};
        };
        return {widen(min_, -infinity), widen(max_, infinity)};
    }

  private:
    vec3 min_{infinity, infinity, infinity}, max_{-infinity, -infinity, -infinity};
};

vec3 translated(vec3 point, vec3 centre) noexcept {
    return {point.x + centre.x, point.y + centre.y, point.z + centre.z};
}

collider_bounds box_bounds(const static_collider& row) noexcept {
    bounds_accumulator bounds;
    const auto& half = row.half_extents;
    for (const float x : {-half.x, half.x})
        for (const float y : {-half.y, half.y})
            for (const float z : {-half.z, half.z})
                bounds.add(translated(rotate_collider_point({x, y, z}, row.orientation), row.centre));
    return bounds.widened();
}

void append_box(collider_list& out, static_collider_kind kind, region_coord region, tile_coord tile, std::int64_t id,
                vec3 centre, vec3 half, const quat& orientation) {
    auto& row = out.rows.emplace_back(static_collider{kind, region, id, tile, centre, half, orientation, {}, 0});
    row.bounds = box_bounds(row);
}

vec3 world_position(const fp::FpScope& scope, float x, float y, float z, float size) {
    return {tile_to_world_x(scope, x, size), y, tile_to_world_z(scope, z, size)};
}

struct box_plane {
    float x, z, half_x, half_z;
};

struct vertical_span {
    float bottom, top;
};

void append_axis_box(const fp::FpScope& scope, collider_list& out, static_collider_kind kind, region_coord region,
                     tile_coord tile, std::int64_t object_id, box_plane footprint, vertical_span height, float size) {
    const auto centre = world_position(scope, footprint.x, (height.bottom + height.top) * 0.5F, footprint.z, size);
    const vec3 half{footprint.half_x, (height.top - height.bottom) * 0.5F, footprint.half_z};
    append_box(out, kind, region, tile, object_id, centre, half, identity_turn);
}

using region_objects = std::vector<listed_physics_object>;

struct collider_region {
    region_coord coord;
    region_objects objects;
};

void append_ground(const fp::FpScope& scope, const version& world, const product_view& view, collider_list& result,
                   region_coord region, product_outcome& outcome) {
    auto mesh = build_ground_mesh(scope, world, region, base_plane, outcome);
    if (outcome.failed() || mesh.indices.empty())
        return;
    const auto origin = region_origin(view, region);
    const auto centre =
        world_position(scope, static_cast<float>(origin.x), 0.0F, static_cast<float>(origin.z), origin.metres_per_tile);
    bounds_accumulator bounds;
    for (const auto point : mesh.positions)
        bounds.add(translated(rotate_collider_point(point, identity_turn), centre));
    for (std::size_t index = 0; index < mesh.indices.size(); index += 3)
        std::swap(mesh.indices[index + 1], mesh.indices[index + 2]);
    result.rows.push_back({static_collider_kind::ground,
                           region,
                           0,
                           {},
                           centre,
                           {},
                           identity_turn,
                           bounds.widened(),
                           result.meshes.size()});
    result.meshes.push_back(std::move(mesh));
}

class placed_rows {
  public:
    placed_rows(const fp::FpScope& scope, const product_view& view, collider_list& destination,
                product_outcome& outcome)
        : scope_(scope), view_(view), destination_(destination), outcome_(outcome), loaded_(view) {}

    [[nodiscard]] bool failed() const noexcept { return outcome_.failed() || destination_.missing_height.has_value(); }

    void walls(region_coord region, const listed_physics_object& row, float thickness) {
        const auto object = borrowed(row.object);
        const auto& archetype = *row.archetype;
        if (archetype.collision != collision_kind::wall && archetype.collision != collision_kind::wall_corner)
            return;
        const auto turn = static_cast<std::uint32_t>(object.rotation) % collision_marks::walls.size();
        wall(region, {archetype, object}, collision_marks::walls[turn], thickness);
        if (archetype.collision == collision_kind::wall_corner && !failed())
            wall(region, {archetype, object}, collision_marks::walls[(turn + 1) % collision_marks::walls.size()],
                 thickness);
    }

    void object(region_coord region, const listed_physics_object& row) {
        const auto placed = placement{*row.archetype, borrowed(row.object)};
        const auto& [archetype, value] = placed;
        if (collides_by_boxes(archetype)) {
            std::vector<sourced_box> boxes;
            row_tally box_rows(boxes);
            add_placed_boxes(scope_, view_, loaded_, placed, {region, base_plane, row.slot, 0, value.id}, box_rows,
                             outcome_);
            for (const auto& box : boxes)
                add_placed(region, static_collider_kind::object, value, box.placed);
        } else if (archetype.collision == collision_kind::solid || archetype.collision == collision_kind::diagonal) {
            const auto area = archetype.collision == collision_kind::solid ? footprint(archetype, value)
                                                                           : tile_rect{value.x, value.z, 1, 1};
            const auto x1 = rect_x1(area, region, outcome_);
            const auto z1 = rect_z1(area, region, outcome_);
            const auto size = view_.geometry.tile_size;
            const float width = static_cast<float>(area.width), height = static_cast<float>(area.height);
            const box_plane plan{static_cast<float>(area.x) + width * 0.5F, static_cast<float>(area.z) + height * 0.5F,
                                 width * size * 0.5F, height * size * 0.5F};
            append_span(region, static_collider_kind::object, placed, plan, {base_plane, area.x, x1, area.z, z1});
        }
    }

    void decks(region_coord region, const listed_physics_object& row, float thickness) {
        const auto object = borrowed(row.object);
        std::vector<sourced_deck> decks;
        row_tally deck_rows(decks);
        add_physics_decks(scope_, view_, {*row.archetype, object}, {region, base_plane, row.slot, 0}, thickness,
                          deck_rows, outcome_);
        for (const auto& deck : decks)
            append_box(destination_, static_collider_kind::walk_surface, region, {object.x, object.z, base_plane},
                       object.id, deck.centre, deck.half_extents, deck.orientation);
    }

  private:
    void add_placed(region_coord region, static_collider_kind kind, object_ref source, const placed_box& box) {
        append_box(destination_, kind, region, {source.x, source.z, base_plane}, source.id, box.centre,
                   box.half_extents, box.orientation);
    }

    void append_span(region_coord region, static_collider_kind kind, const placement& placed, box_plane plan,
                     corner_range corners) {
        if (failed())
            return;
        const auto ground = static_cast<float>(lowest_corner(scope_, view_, corners, outcome_).height_cm) * 0.01F;
        if (failed())
            return;
        if (!placed.archetype.collision_height) {
            destination_.missing_height =
                missing_collider_height{placed.archetype.collision, text_ref(placed.archetype.id), placed.object};
            return;
        }
        const auto standing = anchor(scope_, view_, placed, outcome_).y;
        if (failed())
            return;
        const vertical_span sky{minimum_f32(ground, standing), standing + *placed.archetype.collision_height};
        const auto& source = placed.object;
        append_axis_box(scope_, destination_, kind, region, {source.x, source.z, base_plane}, source.id, plan, sky,
                        view_.geometry.tile_size);
    }

    void wall(region_coord region, const placement& placed, const collision_marks::mirrored_bit& facing,
              float thickness) {
        const auto& source = placed.object;
        const bool x_edge = facing.dx != 0;
        const auto edge_x = wrap_add(source.x, facing.dx > 0 ? 1 : 0);
        const auto edge_z = wrap_add(source.z, facing.dz > 0 ? 1 : 0);
        const float tile_half = view_.geometry.tile_size * 0.5F, wall_half = thickness * 0.5F;
        const box_plane plan{static_cast<float>(source.x) + (x_edge ? (facing.dx > 0 ? 1.0F : 0.0F) : 0.5F),
                             static_cast<float>(source.z) + (x_edge ? 0.5F : (facing.dz > 0 ? 1.0F : 0.0F)),
                             x_edge ? wall_half : tile_half, x_edge ? tile_half : wall_half};
        append_span(region, static_collider_kind::wall, placed, plan,
                    {base_plane, edge_x, wrap_add(edge_x, x_edge ? 0 : 1), edge_z, wrap_add(edge_z, x_edge ? 1 : 0)});
    }

    const fp::FpScope& scope_;
    const product_view& view_;
    collider_list& destination_;
    product_outcome& outcome_;
    loaded_corners loaded_;
};

void append_blocked(const fp::FpScope& scope, const product_view& view, collider_list& out, region_coord region,
                    float height, product_outcome& outcome) {
    const auto origin = region_origin(view, region);
    if (!far_edge(origin.x, region_edge) || !far_edge(origin.z, region_edge))
        return;
    const auto* body = view.resident(region_of(origin.x, origin.z));
    std::array<std::int16_t, lattice * lattice> corners;
    bool read = false;
    for (std::int32_t z = 0; z < region_edge && !outcome.failed(); ++z)
        for (std::int32_t x = 0; x < region_edge; ++x) {
            if (body && !ground_blocked(*body, base_plane, z * region_edge + x, outcome))
                continue;
            if (!read) {
                read_corner_rectangle(scope, view, {origin.x, origin.z, base_plane}, lattice, corners, outcome);
                read = true;
            }
            if (outcome.failed())
                return;
            const auto at = static_cast<std::size_t>(z) * lattice + static_cast<std::size_t>(x);
            const auto [low, high] =
                std::minmax({corners[at], corners[at + 1], corners[at + lattice], corners[at + lattice + 1]});
            const tile_coord tile{origin.x + x, origin.z + z, base_plane};
            const float half = origin.metres_per_tile * 0.5F;
            append_axis_box(scope, out, static_collider_kind::blocked, region, tile, 0,
                            {static_cast<float>(tile.x) + 0.5F, static_cast<float>(tile.z) + 0.5F, half, half},
                            {static_cast<float>(low) * 0.01F, static_cast<float>(high) * 0.01F + height},
                            origin.metres_per_tile);
        }
}

} // namespace

collider_list_size count_colliders(const version& world) {
    const auto view = product_view_of(world, product_need::catalog);
    collider_list_size size{view.order.size(), 0};
    for (const auto region : view.order) {
        const auto origin = region_origin(view, region);
        const auto* home = view.resident(region_of(origin.x, origin.z));
        size.points += std::uint64_t{3} * count_drawn_region(home).triangles;
        if (far_edge(origin.x, region_edge) && far_edge(origin.z, region_edge)) {
            for (std::int32_t index = 0; index < region_edge * region_edge; ++index) {
                product_outcome ignored;
                if (!home || ground_blocked(*home, base_plane, index, ignored) || ignored.failed())
                    ++size.rows;
            }
        }
        const auto& body = *view.resident(region);
        for (std::size_t slot = 0; slot < object_count(body); ++slot) {
            const auto object = borrowed(object_in(body, slot));
            if (object.plane != base_plane)
                continue;
            const auto* archetype = find_archetype(*view.catalog, object.archetype_id);
            if (!archetype || archetype->is_roof)
                continue;
            switch (archetype->collision) {
            case collision_kind::wall:
                ++size.rows;
                break;
            case collision_kind::wall_corner:
                size.rows += 2;
                break;
            case collision_kind::solid:
            case collision_kind::diagonal: {
                const auto& boxes = archetype->collision_boxes;
                size.rows += boxes ? std::max(std::size_t{1}, boxes->size()) : 1U;
                break;
            }
            default:
                break;
            }
            size.rows += slots_of(*archetype).size();
        }
    }
    return size;
}

collider_list build_colliders(const fp::FpScope& scope, const version& world, collider_options options,
                              product_outcome& outcome) {
    collider_list result;
    const auto view = product_view_of(world, product_need::catalog);
    std::vector<collider_region> regions;
    regions.reserve(view.order.size());
    for (const auto region : view.order)
        regions.push_back({region, list_physics_objects(view, *view.resident(region), base_plane, outcome)});
    if (outcome.failed())
        return {};
    std::ranges::sort(regions, {},
                      [](const collider_region& region) { return std::pair(region.coord.rz, region.coord.rx); });
    for (const auto& region : regions) {
        append_ground(scope, world, view, result, region.coord, outcome);
        if (outcome.failed())
            return {};
    }
    placed_rows rows(scope, view, result, outcome);
    const auto each_object = [&](auto append) {
        for (const auto& region : regions)
            for (const auto& object : region.objects) {
                append(region.coord, object);
                if (rows.failed())
                    return false;
            }
        return true;
    };
    if (!each_object([&](auto region, const auto& object) { rows.walls(region, object, options.wall_thickness); }))
        return result;
    for (const auto& region : regions) {
        append_blocked(scope, view, result, region.coord, options.blocked_height, outcome);
        if (outcome.failed())
            return {};
    }
    if (!each_object([&](auto region, const auto& object) { rows.object(region, object); }) ||
        !each_object([&](auto region, const auto& object) { rows.decks(region, object, options.deck_thickness); }))
        return result;
    collider_hash digest;
    for (const auto& row : result.rows)
        digest.add(row, row.kind == static_collider_kind::ground ? &result.meshes[row.mesh] : nullptr);
    result.hash = digest.finish();
    return result;
}

} // namespace khaoz::worlddata::tiles
