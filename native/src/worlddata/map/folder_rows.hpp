#pragma once

#include "../common/sha256.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// The lists of a things piece, in the order in which it holds them.
enum class thing_list : std::uint8_t {
    area,
    placement,
    instance,
    transfer,
    attachment,
    transform,
    light,
    marker,
    spawn,
    player_spawn,
    roof,
    roof_link,
    roof_group,
    storey,
    surface,
    water,
    plant_owner,
    plant_mask
};

inline constexpr std::array<std::string_view, 18> thing_list_names{
    "area",        "placement", "instance", "transfer",  "attachment", "transform", "light", "marker",     "spawn",
    "playerSpawn", "roof",      "roofLink", "roofGroup", "storey",     "surface",   "water", "plantOwner", "plantMask"};

struct square_plant_chunk {
    std::int32_t layer;
    std::int32_t x;
    std::int32_t z;
    digest256 density;
};

/// The rows of one square in the order of its pieces, each the exact bytes of a checked line.
struct square_rows {
    std::array<std::vector<std::string_view>, thing_list_names.size()> things;
    std::vector<std::string_view> patches;
    std::vector<square_plant_chunk> chunks;

    [[nodiscard]] const std::vector<std::string_view>& of(thing_list list) const noexcept {
        return things[static_cast<std::size_t>(list)];
    }
};

} // namespace khaoz::worlddata::map
