#pragma once

#include "map.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {

struct goal_box {
    int x0, x1, z0, z1;
};

[[nodiscard]] goal_box goal_bounds(const cell_grid& grid, khaoz_nav_vector anchor, float extent) noexcept;

template <class Visitor> void visit_goal_cells(const view& view, khaoz_nav_vector anchor, float extent, Visitor visit) {
    const auto radius = static_cast<float>(view.owner->body.radius);
    for (std::size_t index = 0; index < view.owner->layers.size(); ++index) {
        const auto& grid = view.owner->layers[index];
        const auto bounds = goal_bounds(grid, anchor, extent);
        for (int z = bounds.z0; z <= bounds.z1; ++z)
            for (int x = bounds.x0; x <= bounds.x1;) {
                const auto* page = grid.page_at(x, z);
                const int remaining = page_side - x % page_side;
                const int end = x + std::min(remaining, bounds.x1 - x + 1);
                if (page) {
                    const auto refusals = view.refusals_at(*page);
                    for (int at = x; at < end; ++at) {
                        const auto offset = page::offset(at, z);
                        const auto& cell = page->cells[offset];
                        if (!cell.accepted || (grid.plain && !cell.passable(grid.grid.cell_size, radius)) ||
                            refusals.at(offset).cell)
                            continue;
                        const auto feet = grid.feet(at, z, cell);
                        if (std::abs(static_cast<double>(feet.x) - anchor.x) <= extent &&
                            std::abs(static_cast<double>(feet.z) - anchor.z) <= extent)
                            visit(khaoz_nav_cell{static_cast<int32_t>(index), at, z, feet});
                    }
                }
                x = end;
            }
    }
}
} // namespace khaoz::worlddata::nav
