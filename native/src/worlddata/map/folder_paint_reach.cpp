#include "folder_paint_reach.hpp"

#include "answer_errors.hpp"
#include "exact_value.hpp"
#include "folder_areas.hpp"
#include "prefab_records.hpp"
#include "search_margin.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

std::string_view painted_floor_of(const prefab_surface& surface) noexcept {
    return surface.role == "PaintOverride" ? surface.paint_target_surface_id.value_or("") : std::string_view{};
}

double cell_metres(const fp::FpScope& scope, lattice_unit cell) {
    exact_value value;
    require(exact_value::make(cell.numerator, cell.denominator, value));
    return value.to_double(scope);
}

double painted_cell_metres(const fp::FpScope& scope, const paint_dependency& target) {
    return cell_metres(scope, target.cell) * (target.pose ? target.pose->scale : 1.0);
}

searched_floor floor_search_distance(const fp::FpScope& scope, lattice_unit cell,
                                     std::span<const lattice_address> corners,
                                     const std::optional<effective_transform>& pose) {
    double far = 0;
    if (pose)
        for (const auto corner : corners)
            far = std::max(far, farthest_cell({corner.x, corner.z, corner.x, corner.z}));
    return {cell_metres(scope, cell), pose ? pose->scale : 1, far};
}

scene_box widen_floor_search(const fp::FpScope& scope, scene_box box, searched_floor floor,
                             double painted_cell) noexcept {
    if (painted_cell > floor.cell_metres * floor.scale) {
        floor.cell_metres = painted_cell;
        floor.scale = 1;
    }
    const auto reach = search_reach(scope, floor);
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    box.min_x = std::nextafter(box.min_x - reach, -infinity);
    box.min_z = std::nextafter(box.min_z - reach, -infinity);
    box.max_x = std::nextafter(box.max_x + reach, infinity);
    box.max_z = std::nextafter(box.max_z + reach, infinity);
    return box;
}

paint_search paint_search_of(const fp::FpScope& scope, const prefab_surface_child& surface,
                             const effective_transform& pose, const scene_box& box) {
    const auto& authored = surface.surface.frame;
    const lattice_frame frame{authored.cell_unit, authored.height_unit,
                              authored.row_direction == "NegativeZ" ? row_direction::negative_z
                                                                    : row_direction::positive_z};
    double far = 0;
    for (const auto& patch : surface.patches) {
        const auto corners = points_of(patch.data(), frame, pose);
        const auto &first = corners.points.front(), &last = corners.points.back();
        far = std::max(far, farthest_cell({first.x, first.z, last.x, last.z}));
    }
    return {box,
            {cell_metres(scope, frame.cell_unit_metres), pose.scale, far, search_margin::posed_paint_cells},
            is_turned(pose)};
}

} // namespace khaoz::worlddata::map
