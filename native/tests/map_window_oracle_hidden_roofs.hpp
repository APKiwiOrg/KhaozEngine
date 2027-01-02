#pragma once

#include "map_window_oracle.hpp"

#include <cstddef>
#include <optional>
#include <set>
#include <string>

namespace map_window_oracle {

struct hidden_roofs_seen {
    std::size_t in_window{};
    std::size_t from_beside{};
    std::size_t drawn_cells{};
    std::set<std::string> visible_from_beside;
    std::set<std::string> undrawn_cells;
};

/// What a window that holds a linked roof says to somebody in, at and beside the roof's rooms, against the whole map.
[[nodiscard]] std::optional<comparison> compare_hidden_roofs(const open_map& map, const scoped_scene& narrow,
                                                             const scoped_scene& whole, const scene_scope& scope,
                                                             hidden_roofs_seen& seen);

} // namespace map_window_oracle
