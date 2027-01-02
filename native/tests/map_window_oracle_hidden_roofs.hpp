#pragma once

#include "map_window_oracle.hpp"

#include <cstddef>
#include <optional>

namespace map_window_oracle {

struct hidden_roofs_seen {
    std::size_t in_window{};
    std::size_t from_beside{};
    bool kept_visible{};
};

/// What a window that holds a linked roof says to somebody in, at and beside the roof's rooms, against the whole map.
[[nodiscard]] std::optional<comparison> compare_hidden_roofs(const open_map& map, const scoped_scene& narrow,
                                                             const scoped_scene& whole, const scene_scope& scope,
                                                             hidden_roofs_seen& seen);

} // namespace map_window_oracle
