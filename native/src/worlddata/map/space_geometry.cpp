#include "space_geometry.hpp"

#include "exact_affine.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

patch_key_view patch_for_cell(std::string_view surface, lattice_cell cell) noexcept {
    return {surface, floor_slot(cell.x), floor_slot(cell.z)};
}

space_geometry_result<std::array<exact_xz, 4>> authored_cell(const effective_surface& surface, patch_key_view key,
                                                             std::int32_t slot) noexcept {
    if (surface.pose)
        return posed_geometry::not_built;
    const auto x = signed_product(key.slot_x, slot_cells_per_side);
    const auto z = signed_product(key.slot_z, slot_cells_per_side);
    const auto column = x + int128{slot % slot_cells_per_side};
    const auto row = z + int128{slot / slot_cells_per_side};
    if (!fits_int64(x) || !fits_int64(z) || !fits_int64(column) || !fits_int64(row) ||
        !fits_int64(column + int128{1}) || !fits_int64(row + int128{1}))
        return exact_status::overflow;

    const auto grid_x = low_int64(column), grid_z = low_int64(row);
    const std::array<lattice_address, 4> addresses{
        lattice_address{grid_x, grid_z, 1},
        {grid_x + 1, grid_z, 1},
        {grid_x + 1, grid_z + 1, 1},
        {grid_x, grid_z + 1, 1},
    };
    std::array<exact_xz, 4> vertices;
    for (std::size_t i = 0; i < vertices.size(); ++i) {
        const auto status = frame_world(surface.ground.frame, addresses[i], vertices[i]);
        if (status != exact_status::ok)
            return status;
    }
    return vertices;
}

space_geometry_result<std::optional<std::int32_t>>
footprint_cell(const map_effective_view& view, const space_footprint& footprint, exact_xz point) noexcept {
    const auto* surface = view.surface(footprint.lattice.surface_id);
    if (surface == nullptr)
        return refusal(refusal_reason::reference_missing).surface_id(footprint.lattice.surface_id);
    if (surface->pose)
        return posed_geometry::not_built;
    lattice_cell cell;
    if (const auto status = cell_under(surface->ground.frame, point, cell); status != exact_status::ok)
        return status;
    const auto slot = slot_cell(cell.x, cell.z);
    if (patch_for_cell(footprint.lattice.surface_id, cell) == footprint.lattice &&
        std::ranges::find(footprint.slot_cells, slot) != footprint.slot_cells.end())
        return std::optional{slot};
    return std::optional<std::int32_t>{};
}

bool between(exact_value point, exact_value a, exact_value b) noexcept {
    return std::min(a, b) <= point && point <= std::max(a, b);
}

bool on_segment(const fp::FpScope& scope, exact_xz point, exact_xz a, exact_xz b) noexcept {
    return a != b && between(point.x, a.x, b.x) && between(point.z, a.z, b.z) &&
           exact_affine::orientation(scope, a, b, point).sign == 0;
}

} // namespace khaoz::worlddata::map
