#pragma once

#include "water_connectivity.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] water_aperture_result compile_water_aperture(const fp::FpScope& scope, const map_effective_view& view,
                                                           const water_aperture& aperture);

} // namespace khaoz::worlddata::map
