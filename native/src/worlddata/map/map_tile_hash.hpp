#pragma once

#include "map_tile_content.hpp"

namespace khaoz::worlddata::map {

using map_hash_result = std::variant<std::string, refusal>;

template <typename Row> using map_tile_row_refs = std::vector<const std::optional<Row>*>;

struct map_tile_selection {
    map_tile_row_refs<map_tile_placement> placements;
    map_tile_row_refs<map_tile_spawn> spawns;
    map_tile_row_refs<map_tile_player_spawn> player_spawns;
    std::vector<const map_tile_sculpt*> sculpt;
};

[[nodiscard]] map_hash_result hash_map_tile(const map_tile_lists& lists, map_tile_selection selected) noexcept;
[[nodiscard]] map_hash_result hash_map_tile(const map_tile_lists& lists) noexcept;

[[nodiscard]] std::optional<refusal> verify_map_tile_hash(const map_tile_content& tile, std::string_view hash,
                                                          std::string_view source, std::string_view path) noexcept;

} // namespace khaoz::worlddata::map
