#pragma once

#include "scene_acquisition_admission.hpp"
#include "water_connectivity.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] water_aperture_result compile_water_aperture(const fp::FpScope& scope, const map_effective_view& view,
                                                           const water_aperture& aperture,
                                                           scene_acquisition_admission::workspace* work = nullptr);

} // namespace khaoz::worlddata::map
