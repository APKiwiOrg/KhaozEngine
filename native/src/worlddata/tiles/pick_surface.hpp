#pragma once

#include "ground_ray.hpp"
#include "pick_inputs.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] ray_hit pick_surface(const fp::FpScope& scope, const product_view& view, std::int32_t reach,
                                   const ray_request& request, const scene_pick_inputs& inputs,
                                   product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
