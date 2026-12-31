#pragma once

#include <khaoz/khaoz_tiles.h>

#include "ray_box.hpp"

#include <optional>

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool pick_cut_contains(const fp::FpScope& scope, const khaoz_tiles_pick_cut& cut,
                                     const vec3& point) noexcept;

[[nodiscard]] std::optional<float> pick_first_uncut(const fp::FpScope& scope, const khaoz_tiles_pick_cut& cut,
                                                    const vec3& origin, const vec3& direction,
                                                    ray_span interval) noexcept;

} // namespace khaoz::worlddata::tiles
