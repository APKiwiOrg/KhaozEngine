#pragma once

#include "map_expansion_input.hpp"
#include "map_root.hpp"

namespace khaoz::worlddata::map::check {

/// Gives each patch of the map itself, from its pages or out of the one file.
template <typename Visit> void each_patch(const map_expansion_input& input, const Visit& visit) {
    if (input.patches)
        for (const auto& row : input.patches->rows)
            visit(*row.patch);
    else
        for (const auto& patch : input.lease.picture().root->patches())
            visit(patch);
}

/// Gives the lists of each tile, or of the one file.
template <typename Visit> void each_tile(const map_expansion_input& input, const Visit& visit) {
    if (input.whole)
        visit(*input.whole);
    for (const auto& tile : input.tiles)
        visit(tile->lists);
}

} // namespace khaoz::worlddata::map::check
