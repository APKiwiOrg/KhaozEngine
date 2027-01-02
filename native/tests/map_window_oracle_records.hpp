#pragma once

#include "map_window_oracle.hpp"
#include "worlddata/map/effective_source_input.hpp"

#include <array>
#include <iosfwd>

namespace map_window_oracle {

inline constexpr std::array oracle_roles{surface_role::support_floor, surface_role::ceiling,
                                         surface_role::paint_override};

void check_closed(std::ostream& errors, const scene_acquisition_result& answer, const effective_source_input* atlas);
void check_roles(std::ostream& errors, const scene_acquisition_result& all, const scene_acquisition_result& filtered,
                 surface_role role, const effective_source_input* atlas);

} // namespace map_window_oracle
