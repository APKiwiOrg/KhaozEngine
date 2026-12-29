#include "goal_cells.hpp"

#include <algorithm>
#include <cmath>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

struct interval {
    double lower, upper;
};

std::pair<int, int> cell_span(interval range, const layer& grid, int cells) noexcept {
    const float size = grid.grid.cell_size;
    const double low = std::max(0.0, std::floor(range.lower / size - 0.5) - 1.0);
    const double high = std::min(cells - 1.0, std::ceil(range.upper / size - 0.5) + 1.0);
    if (!(low <= high))
        return {1, 0};
    return {static_cast<int>(low), static_cast<int>(high)};
}

} // namespace

goal_box goal_bounds(const layer& layer, khaoz_nav_vector anchor, float extent) noexcept {
    const auto& grid = layer.grid;
    const double cos = grid.box_yaw_cosine;
    const double sin = grid.box_yaw_sine;
    const double dx = static_cast<double>(anchor.x) - grid.origin_x;
    const double dz = static_cast<double>(anchor.z) - grid.origin_z;
    const double local_x = dx * cos + dz * sin;
    const double local_z = -dx * sin + dz * cos;
    const double reach = extent * (std::abs(cos) + std::abs(sin));
    const auto [x0, x1] = cell_span({local_x - reach, local_x + reach}, layer, grid.width);
    const auto [z0, z1] = cell_span({local_z - reach, local_z + reach}, layer, grid.height);
    return {x0, x1, z0, z1};
}

} // namespace khaoz::worlddata::nav
