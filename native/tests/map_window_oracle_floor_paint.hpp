#pragma once

#include "map_window_oracle.hpp"

#include "worlddata/map/terrain_canonical.hpp"

#include <optional>
#include <span>
#include <string>

namespace map_window_oracle {

struct painted_ground {
    std::span<const terrain_canonical_face* const> narrow;
    std::span<const terrain_canonical_face* const> whole;
};

/// A ground face in the window that lies under a raw paint floor of the map and lacks its material in an answer.
[[nodiscard]] std::optional<std::string> compare_floor_paint(const scoped_scene& whole, const space_scope& scope,
                                                             const painted_ground& ground, compared_content& compared);

} // namespace map_window_oracle
