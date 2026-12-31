#pragma once

#include <khaoz/khaoz_tiles.h>

#include "manifest_text.hpp"
#include "tile_math.hpp"

#include <cstdint>
#include <span>

namespace khaoz::worlddata::tiles {

struct scene_pick_inputs {
    std::span<const khaoz_tiles_pick_region> regions;
    std::span<const khaoz_tiles_pick_water> water;
    const khaoz_tiles_pick_cut* cut;
    std::span<const khaoz_tiles_pick_text_range> cut_archetypes;
    std::span<const std::uint16_t> cut_units;

    [[nodiscard]] const khaoz_tiles_pick_region* region(region_coord key) const noexcept;
    [[nodiscard]] bool cuts(const text_ref& archetype) const;
};

} // namespace khaoz::worlddata::tiles
