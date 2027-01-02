#include "map_window_oracle_floor_paint.hpp"
#include "map_window_oracle_raw.hpp"

#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/space_geometry.hpp"
#include "worlddata/map/surface_scope.hpp"
#include "worlddata/map/water_polygon.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <memory_resource>
#include <set>
#include <string_view>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

struct paint_cell {
    std::string_view floor;
    std::string_view target;
    bool moved;
    cell_polygon corners;
    surface_cell material;
};

/// The floor under a paint floor of the map, or null for any other surface.
const effective_surface* painted_floor(const map_effective_view& raw, const effective_surface& surface) {
    const bool paints = static_cast<surface_role>(surface.ground.role) == surface_role::paint_override && !surface.pose;
    return paints && surface.paint_target ? raw.surface(*surface.paint_target) : nullptr;
}

/// Paint without a transform lies in the grid of its floor and moves with it.
std::vector<paint_cell> paint_cells(const khaoz::fp::FpScope& fp, const map_effective_view& raw) {
    std::vector<paint_cell> cells;
    for (const auto& read : raw.reads) {
        const auto* paint = raw.surface(read.key.surface_id);
        const auto* target = paint && read.payload ? painted_floor(raw, *paint) : nullptr;
        if (!target)
            continue;
        auto placed = *paint;
        placed.pose = target->pose;
        const auto patch = read.payload->data();
        const auto width = static_cast<std::size_t>(patch.rectangle.width);
        for (std::size_t at = 0; at < patch.cells.size(); ++at) {
            if ((patch.presence[at / 64] & (std::uint64_t{1} << (at % 64))) == 0)
                continue;
            const auto x = patch.rectangle.min_x + static_cast<std::int32_t>(at % width);
            const auto z = patch.rectangle.min_z + static_cast<std::int32_t>(at / width);
            const auto corners =
                authored_cell(fp, placed, patch.key, z * static_cast<std::int32_t>(slot_cells_per_side) + x);
            if (const auto* polygon = std::get_if<cell_polygon>(&corners))
                cells.push_back(
                    {paint->ground.id, target->ground.id, target->pose.has_value(), *polygon, patch.cells[at]});
        }
    }
    return cells;
}

std::vector<wide_xz> widened(std::span<const exact_xz> ring) {
    std::vector<wide_xz> points;
    points.reserve(ring.size());
    for (const auto point : ring)
        points.push_back(wide_xz::from(point));
    return points;
}

bool shows(const terrain_canonical_face& face, const surface_cell& material) {
    return face.paint.underlay == material.underlay && face.paint.overlay == material.overlay;
}

} // namespace

std::optional<std::string> compare_floor_paint(const scoped_scene& whole, const space_scope& scope,
                                               const painted_ground& ground, compared_content& compared) {
    const auto asks = [&](surface_role role) { return std::ranges::find(scope.roles, role) != scope.roles.end(); };
    membership_rect rectangle;
    if (!asks(surface_role::paint_override) || scope_rectangle(scope, rectangle) != exact_status::ok)
        return std::nullopt;
    const khaoz::fp::FpScope fp;
    const authored_topology raw(whole.product().context().source(), scope);
    const auto cells = paint_cells(fp, raw.view());
    if (cells.empty())
        return std::nullopt;
    const water_geometry::bounds window{wide_xz::from(rectangle.minimum), wide_xz::from(rectangle.maximum)};
    std::set<std::string_view> still;
    std::set<std::string_view> moved;
    const auto unpainted = [&](const terrain_canonical_face* face) -> const paint_cell* {
        if (!face->key.patch || face->role == terrain_face_role::wall)
            return nullptr;
        const std::array triangle{horizontal(face->triangle[0]), horizontal(face->triangle[1]),
                                  horizontal(face->triangle[2])};
        water_exact_storage storage(*std::pmr::new_delete_resource());
        auto visible = water_geometry::clip_to_rect(storage, widened(triangle), window);
        if (visible.empty())
            return nullptr;
        if (water_geometry::signed_area(storage, visible).sign() < 0)
            std::ranges::reverse(visible);
        const paint_cell* lacking = nullptr;
        for (const auto& cell : cells) {
            if (cell.target != face->key.patch->surface_id)
                continue;
            const auto corners = widened(cell.corners);
            if (water_geometry::clip_to_convex(storage, {visible, corners}).empty())
                continue;
            if (shows(*face, cell.material)) {
                (cell.moved ? moved : still).insert(cell.floor);
                return nullptr;
            }
            lacking = &cell;
        }
        return lacking;
    };
    std::string missing;
    for (const auto& [side, faces] : {std::pair{" narrow", ground.narrow}, std::pair{" whole", ground.whole}})
        for (const auto* face : faces)
            if (const auto* cell = unpainted(face)) {
                missing += side;
                missing += " lacks paint " + std::string(cell->floor) + " on " + std::string(cell->target);
                break;
            }
    if (!missing.empty())
        return missing;
    compared[compared_kind::still_paint] += still.size();
    compared[compared_kind::moved_paint] += moved.size();
    return std::nullopt;
}

} // namespace map_window_oracle
