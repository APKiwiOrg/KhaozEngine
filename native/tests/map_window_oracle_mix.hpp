#pragma once

#include "map_window_oracle_maps.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <utility>
#include <vector>

namespace map_window_oracle {

struct ingredient_borders {
    map_kind kind;
    std::vector<map_border> borders;
};

struct mixed_map {
    std::string document;
    std::vector<ingredient_borders> ingredients;
    bool separated_water = false;
};

[[nodiscard]] mixed_map make_mixed_map(std::uint32_t seed, std::optional<std::pair<map_kind, map_kind>> pair = {});
void append_window_fixture(std::string& document, std::string fixture, std::string_view prefix);

} // namespace map_window_oracle
