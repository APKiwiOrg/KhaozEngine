#pragma once

#include "map_window_oracle.hpp"

#include <cstdint>
#include <optional>
#include <string_view>

namespace map_window_oracle {

enum class wall_ground : std::uint8_t { none, other_floor, floor_of_its_lines };

/// The ground that touches the box of a wall or of stairs in the whole map, or nothing when the place cannot be told.
[[nodiscard]] std::optional<wall_ground> ground_at_record(const map_effective_view& whole_map, std::string_view id);

inline constexpr std::string_view of_a_placed_building = " of a placed building";

[[nodiscard]] bool unread_wall_is_unreferenced(const map_effective_view& view, patch_key_view wall_patch);

} // namespace map_window_oracle
