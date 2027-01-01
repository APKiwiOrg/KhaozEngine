#pragma once

#include "map_window_oracle_maps.hpp"

#include <cstdint>
#include <string>
#include <vector>

namespace map_window_oracle {

struct ingredient_borders {
    map_kind kind;
    std::vector<map_border> borders;
};

struct mixed_map {
    std::string document;
    std::vector<ingredient_borders> ingredients;
};

[[nodiscard]] mixed_map make_mixed_map(std::uint32_t seed);

} // namespace map_window_oracle
