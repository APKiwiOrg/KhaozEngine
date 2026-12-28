#pragma once

#include "worlddata/map/map_tile_content.hpp"

#include <array>
#include <cstdint>
#include <string>
#include <vector>

namespace map_tile_cases {

struct wide_tile {
    khaoz::worlddata::map::map_tile_coord coord;
    std::array<std::string, 4> rows;
};

struct wide_world {
    int size;
    std::vector<wide_tile> tiles;
};

[[nodiscard]] wide_world wide(unsigned count, bool duplicate);
[[nodiscard]] std::string whole(const wide_world& world);
[[nodiscard]] std::string tile_text(const wide_tile& tile);
[[nodiscard]] std::string globals(int size);
[[nodiscard]] std::string rich_tile(std::uint32_t seed);

} // namespace map_tile_cases
