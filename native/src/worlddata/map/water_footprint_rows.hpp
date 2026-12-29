#pragma once

#include "ground_lattice.hpp"
#include "membership_coordinates.hpp"

#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct water_footprint_rect {
    const space_footprint* first;
    ground_frame frame;
    lattice_rect cells;
    membership_rect world;
    std::string_view footprint_id{};
};

[[nodiscard]] lattice_result<std::vector<water_footprint_rect>>
merge_water_footprint_rows(const ground_frame& frame, std::span<const space_footprint* const> rows);

[[nodiscard]] lattice_result<membership_rect> water_patch_extent(const ground_frame& frame, patch_key_view patch);

} // namespace khaoz::worlddata::map
