#pragma once

#include "map_window_oracle.hpp"

#include "worlddata/map/water_region_builder.hpp"
#include "worlddata/map/water_scoped.hpp"

#include <optional>
#include <string>
#include <string_view>

namespace map_window_oracle {

struct returned_water {
    const water_scoped_result& answer;
    std::string_view body;
};

/// Where the raw regions of a body and the cells returned for it wet another area inside the window.
[[nodiscard]] std::optional<std::string> wet_area_difference(const water_region_geometry& raw,
                                                             const returned_water& returned, const scene_box& window);

} // namespace map_window_oracle
