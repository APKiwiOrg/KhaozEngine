#pragma once

#include "khaoz/khaoz_terrain.h"
#include "noise.hpp"

#include <span>

namespace khaoz::worlddata::terrain {

using lake = khaoz_terrain_lake;
using ridge = khaoz_terrain_ridge;
using flatten = khaoz_terrain_flatten;
using rim = khaoz_terrain_rim;
using rim_pass = khaoz_terrain_rim_pass;
using feature = khaoz_terrain_feature;

bool valid_feature(const feature& value, std::size_t pass_count) noexcept;
feature prepare_feature(const fp::FpScope& scope, feature value) noexcept;
float apply_feature(const fp::FpScope& scope, const feature& prepared, std::span<const rim_pass> passes, point position,
                    float height) noexcept;

} // namespace khaoz::worlddata::terrain
