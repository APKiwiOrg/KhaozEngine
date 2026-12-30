#pragma once

#include "posed_surface.hpp"
#include "scene_acquisition_admission.hpp"
#include "space_effective_view.hpp"
#include "water_connectivity.hpp"

#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

using water_opening_result = std::variant<std::vector<surface_triangle>, water_relation_failure>;

[[nodiscard]] water_opening_result water_opening_plane(const fp::FpScope& scope, const map_effective_view& view,
                                                       record_ref reference, const horizontal_opening& opening,
                                                       scene_acquisition_admission::workspace* work);

} // namespace khaoz::worlddata::map
