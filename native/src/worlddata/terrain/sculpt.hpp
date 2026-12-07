#pragma once

#include "khaoz/khaoz_terrain.h"
#include "noise.hpp"
#include "worlddata/store/version.hpp"

#include <array>
#include <span>

namespace khaoz::worlddata {
class document;
}

namespace khaoz::worlddata::terrain {

using tile_coord = khaoz_terrain_tile_coord;
using sculpt_tile = khaoz_terrain_sculpt_tile;
using sculpt_patch_desc = khaoz_terrain_sculpt_patch_desc;

inline constexpr block_key sculpt_metadata_key{1, 1, 0, 0, 0};

constexpr block_key sculpt_tile_key(tile_coord coord) noexcept { return {1, 2, coord.tile_x, coord.tile_z, 0}; }

struct sculpt_corners {
    float d00 = 0.0f;
    float d10 = 0.0f;
    float d01 = 0.0f;
    float d11 = 0.0f;
};

struct sculpt_patch {
    float cell_size;
    std::span<const tile_coord> removals;
    std::span<const sculpt_tile> upserts;
};

void draft_sculpt(document& owner, const sculpt_patch& patch);
float sculpt_cell_size(const version& snapshot);
std::array<block_key, 4> sculpt_input_tiles(point position, float cell_size) noexcept;
float sample_sculpt(const fp::FpScope& scope, const version& snapshot, point position, float cell_size);
float interpolate_sculpt(const fp::FpScope& scope, point fraction, sculpt_corners corners) noexcept;

} // namespace khaoz::worlddata::terrain
