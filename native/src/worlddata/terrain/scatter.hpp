#pragma once

#include "field.hpp"

namespace khaoz::worlddata::terrain {

using placement = khaoz_terrain_placement;
using scatter_desc = khaoz_terrain_scatter_desc;
using companion_desc = khaoz_terrain_companion_desc;

khaoz_status scatter(const fp::FpScope& scope, const version& snapshot, const scatter_desc& desc,
                     std::span<placement> dst, khaoz_worldstore_change_counts& counts);
khaoz_status scatter(const fp::FpScope& scope, const version& snapshot, const companion_desc& desc,
                     std::span<placement> dst, khaoz_worldstore_change_counts& counts);

} // namespace khaoz::worlddata::terrain
