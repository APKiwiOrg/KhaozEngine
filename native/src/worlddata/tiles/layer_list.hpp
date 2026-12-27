#pragma once

#include "region.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

struct layer_row {
    std::uint32_t field;
    unsigned bit;

    [[nodiscard]] bool covered_by(const region_plane& plane) const noexcept { return (plane.coverage & bit) != 0; }
};

/// Each layer with its field and its bit of the coverage, in the order of the rows.
template <class Visit> void each_layer(const Visit& visit) {
    visit(layer_row{6, 1}, &region_plane::heights);
    visit(layer_row{7, 2}, &region_plane::underlay);
    visit(layer_row{8, 4}, &region_plane::overlay);
    visit(layer_row{9, 8}, &region_plane::overlay_shape);
    visit(layer_row{10, 16}, &region_plane::overlay_rotation);
    visit(layer_row{11, 32}, &region_plane::settings);
}

} // namespace khaoz::worlddata::tiles
