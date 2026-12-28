#include "space_geometry.hpp"

#include "exact_affine.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

std::optional<resource_pose> pose_for(const std::optional<space_pose>& value) noexcept {
    if (!value)
        return std::nullopt;
    const auto& p = *value;
    return resource_pose(effective_transform{p.x, p.y, p.z, p.yaw_radians, p.scale});
}

const resource_pose* pose_ptr(const std::optional<resource_pose>& pose) noexcept { return pose ? &*pose : nullptr; }

patch_key_view patch_for_cell(std::string_view surface, lattice_cell cell) noexcept {
    return {surface, floor_slot(cell.x), floor_slot(cell.z)};
}

lattice_result<cell_polygon> authored_cell(const fp::FpScope& scope, const effective_surface& surface,
                                           patch_key_view key, std::int32_t slot) noexcept {
    const auto pose = pose_for(surface.pose);
    return surface_cell_polygon(scope, surface.ground.frame, pose_ptr(pose), key, slot);
}

lattice_result<surface_cells> cells_at(const fp::FpScope& scope, const effective_surface& surface, exact_xz point,
                                       const map_effective_view* reads) noexcept {
    const auto pose = pose_for(surface.pose);
    return surface_cell_candidates(scope, surface.ground.frame, pose_ptr(pose), surface.ground.id, point, reads);
}

lattice_result<std::optional<std::int32_t>> footprint_cell(const fp::FpScope& scope, const map_effective_view& view,
                                                           const space_footprint& footprint, exact_xz point) noexcept {
    const auto* surface = view.surface(footprint.lattice.surface_id);
    if (surface == nullptr)
        return refusal(refusal_reason::reference_missing).surface_id(footprint.lattice.surface_id);
    auto candidates = cells_at(scope, *surface, point);
    if (auto* problem = std::get_if<refusal>(&candidates))
        return std::move(*problem);
    if (const auto* status = std::get_if<exact_status>(&candidates))
        return *status;
    const auto* cells = std::get_if<surface_cells>(&candidates);
    if (cells == nullptr)
        return exact_status::overflow;
    for (const auto cell : cells->data()) {
        const auto slot = slot_cell(cell.x, cell.z);
        if (patch_for_cell(footprint.lattice.surface_id, cell) == footprint.lattice &&
            std::ranges::find(footprint.slot_cells, slot) != footprint.slot_cells.end())
            return std::optional{slot};
    }
    return std::optional<std::int32_t>{};
}

lattice_result<exact_point> placed_point(const fp::FpScope& scope, const effective_surface& surface,
                                         exact_point local) noexcept {
    const auto pose = pose_for(surface.pose);
    return pose ? pose->point(scope, local) : lattice_result<exact_point>{local};
}

bool place_triangle(const fp::FpScope& scope, const resource_pose* pose, surface_triangle& triangle) noexcept {
    if (pose != nullptr)
        for (auto& vertex : triangle) {
            const auto placed = pose->point(scope, vertex);
            const auto* transformed = std::get_if<exact_point>(&placed);
            if (transformed == nullptr)
                return false;
            vertex = *transformed;
        }
    return true;
}

membership_rect polygon_extent(std::span<const exact_xz> vertices) noexcept {
    membership_rect extent{vertices.front(), vertices.front()};
    for (const auto vertex : vertices) {
        extent.minimum.x = std::min(extent.minimum.x, vertex.x);
        extent.minimum.z = std::min(extent.minimum.z, vertex.z);
        extent.maximum.x = std::max(extent.maximum.x, vertex.x);
        extent.maximum.z = std::max(extent.maximum.z, vertex.z);
    }
    return extent;
}

std::optional<lattice_cell> demand_coordinates(patch_key_view key, std::int32_t slot) noexcept {
    const auto x = signed_product(key.slot_x, slot_cells_per_side) + int128{slot % slot_cells_per_side};
    const auto z = signed_product(key.slot_z, slot_cells_per_side) + int128{slot / slot_cells_per_side};
    if (!fits_int64(x) || !fits_int64(z))
        return std::nullopt;
    return lattice_cell{low_int64(x), low_int64(z)};
}

namespace {

bool separates(const fp::FpScope& scope, const cell_polygon& source, std::span<const exact_xz> other) noexcept {
    for (std::size_t i = 0; i < source.size(); ++i) {
        const auto a = source[i], b = source[(i + 1) % source.size()];
        const auto inside = exact_affine::orientation(scope, a, b, source[(i + 2) % source.size()]).sign;
        if (inside != 0 && std::ranges::all_of(other, [&](exact_xz vertex) {
                return exact_affine::orientation(scope, a, b, vertex).sign == -inside;
            }))
            return true;
    }
    return false;
}

} // namespace

bool cells_touch(const fp::FpScope& scope, const cell_polygon& a, const cell_polygon& b) noexcept {
    return !separates(scope, a, b) && !separates(scope, b, a);
}

bool between(exact_value point, exact_value a, exact_value b) noexcept {
    return std::min(a, b) <= point && point <= std::max(a, b);
}

bool on_segment(const fp::FpScope& scope, exact_xz point, exact_xz a, exact_xz b) noexcept {
    return a != b && between(point.x, a.x, b.x) && between(point.z, a.z, b.z) &&
           exact_affine::orientation(scope, a, b, point).sign == 0;
}

} // namespace khaoz::worlddata::map
