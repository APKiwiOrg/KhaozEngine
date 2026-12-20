#pragma once

#include "worlddata/tiles/region.hpp"

#include <optional>
#include <span>
#include <string_view>

namespace khaoz::worlddata::tiles {

struct live_region_view {
    region_coord coord;
    std::optional<std::string_view> rows;
    std::optional<std::string_view> canonical;
};

struct live_view {
    std::optional<std::string_view> header;
    block_action catalog_action = block_action::keep;
    std::optional<std::string_view> catalog;
    bool all_residents = false;
    std::span<const live_region_view> regions;
};

} // namespace khaoz::worlddata::tiles
