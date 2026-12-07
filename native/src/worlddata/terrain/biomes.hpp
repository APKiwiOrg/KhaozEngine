#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_terrain.h"

#include <span>

namespace khaoz::worlddata::terrain {

using biome_band = khaoz_terrain_biome_band;
using biome_weights = khaoz_terrain_biome_weights;

struct biome_profile {
    std::span<const biome_band> bands;
    float blend;
};

struct biome_shape {
    float base_height = 0.0f;
    float hill_amplitude = 0.0f;
};

biome_shape shape_at(const fp::FpScope& scope, biome_profile profile, float z) noexcept;
biome_weights weights_at(const fp::FpScope& scope, biome_profile profile, float z) noexcept;

} // namespace khaoz::worlddata::terrain
