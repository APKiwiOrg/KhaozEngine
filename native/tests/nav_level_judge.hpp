#pragma once

#include "nav_world_judge.hpp"

#include <cmath>
#include <limits>

namespace nav_test {

/// The layer that the managed NavSpace.LayerAt gives a body, and whether only the height bands of the layers said so.
struct whole_layer {
    int32_t layer;
    bool by_band;
};

[[nodiscard]] inline whole_layer layer_at(const nav::map& map, khaoz_nav_vector feet) {
    if (map.layers.size() == 1)
        return {0, false};
    int32_t best = -1;
    float nearest = std::numeric_limits<float>::infinity();
    const auto closer = [&](std::size_t layer, float height) {
        if (const float distance = std::abs(feet.y - height); distance < nearest) {
            nearest = distance;
            best = static_cast<int32_t>(layer);
        }
    };
    for (std::size_t i = 0; i < map.layers.size(); ++i) {
        const auto column = map.layers[i].cell_of(feet.x, feet.z);
        const auto cell = column ? map.layers[i].cell(column->x, column->z) : nav::cell_state{};
        if (cell.clearance != 0)
            closer(i, cell.resting);
    }
    if (best >= 0)
        return {best, false};
    for (std::size_t i = 0; i < map.layers.size(); ++i)
        if (const auto& grid = map.layers[i].grid; feet.y >= grid.y_min && feet.y <= grid.y_max)
            return {static_cast<int32_t>(i), true};
    for (std::size_t i = 0; i < map.layers.size(); ++i)
        if (const auto& grid = map.layers[i].grid; std::isfinite(grid.y_min) && std::isfinite(grid.y_max))
            closer(i, (grid.y_min + grid.y_max) * 0.5F);
    return {best >= 0 ? best : 0, true};
}

} // namespace nav_test
