#pragma once

#include "map.hpp"

#include <cmath>

namespace khaoz::worlddata::nav {

struct goal_box {
    int x0, x1, z0, z1;
};

[[nodiscard]] goal_box goal_bounds(const cell_grid& grid, khaoz_nav_vector anchor, float extent) noexcept;

/// Whether feet lie in the square of half side extent around an anchor.
[[nodiscard]] inline bool in_square(khaoz_nav_vector feet, khaoz_nav_vector anchor, float extent) noexcept {
    return std::abs(static_cast<double>(feet.x) - anchor.x) <= extent &&
           std::abs(static_cast<double>(feet.z) - anchor.z) <= extent;
}

/// Visits the open cells of a ground whose feet lie in the square around an anchor.
template <class Ground, class Visit>
void visit_goal_cells(const Ground& ground, khaoz_nav_vector anchor, float extent, Visit visit) {
    for (int32_t sheet = 0; sheet < ground.sheet_count(); ++sheet) {
        const auto bounds = ground.region(sheet, anchor, extent);
        for (int z = bounds.z0; z <= bounds.z1; ++z)
            for (int x = bounds.x0; x <= bounds.x1; ++x)
                ground.for_open({sheet, x, z}, [&](node cell, khaoz_nav_vector feet) {
                    if (in_square(feet, anchor, extent))
                        visit(khaoz_nav_cell{cell.layer, cell.x, cell.z, feet});
                });
    }
}
} // namespace khaoz::worlddata::nav
