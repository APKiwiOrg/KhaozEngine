#pragma once

#include "map_window_oracle.hpp"
#include "worlddata/map/effective_source_input.hpp"

#include <iosfwd>

namespace map_window_oracle {

void check_footprint_bounds(std::ostream& errors, const map_effective_view& view, const effective_source_input* whole,
                            std::string_view id, const space_footprint& footprint, const map_effective_view* all);

} // namespace map_window_oracle
