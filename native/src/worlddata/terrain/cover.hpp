#pragma once

#include "field.hpp"

namespace khaoz::worlddata::terrain {

using cover_candidate = khaoz_terrain_candidate;
using cover_desc = khaoz_terrain_cover_desc;
using cover_surface = khaoz_terrain_cover_surface;
using cover_decision = khaoz_terrain_cover_decision;

struct cover_address {
    int32_t x;
    int32_t z;
    int32_t seed;
};

inline constexpr int32_t cover_channel_count = 7;

float cover_channel(const fp::FpScope& scope, cover_address address, uint32_t channel) noexcept;
cover_candidate make_cover_candidate(const fp::FpScope& scope, cover_address address, float spacing) noexcept;
khaoz_status decide_cover(const fp::FpScope& scope, const cover_desc& desc, const cover_candidate& candidate,
                          const cover_surface& surface, cover_decision& decision) noexcept;

} // namespace khaoz::worlddata::terrain
