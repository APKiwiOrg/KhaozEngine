#pragma once

#include "map_tile_content.hpp"

#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct map_tile_grid {
    float tile_size;
    float sculpt_cell_size;

    [[nodiscard]] map_tile_coord coord_of(float x, float z) const noexcept;
    [[nodiscard]] map_tile_coord owner_of_sculpt(map_tile_coord coord) const noexcept;
};

using map_tile_findings = std::vector<refusal>;
using map_tile_validation = std::variant<map_tile_findings, refusal>;

/// The first finding is the refusal. A failure to complete validation has no findings.
[[nodiscard]] map_tile_validation validate_map_tile(const map_tile_content& content, map_tile_grid grid,
                                                    std::string_view source, std::string_view file) noexcept;

} // namespace khaoz::worlddata::map
