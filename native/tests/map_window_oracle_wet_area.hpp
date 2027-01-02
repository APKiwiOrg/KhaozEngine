#pragma once

#include "map_window_oracle.hpp"

#include "worlddata/map/water_body.hpp"
#include "worlddata/map/water_scoped.hpp"

#include <optional>
#include <span>
#include <string>
#include <string_view>

namespace map_window_oracle {

/// A body of the map with a view that holds every patch.
struct authored_water {
    const map_effective_view& view;
    const water_body_input& input;
    const water_work_limits& limits;
};

struct returned_water {
    std::string_view side;
    const water_scoped_result& answer;
};

/// Where the raw water of a body and the cells returned for it wet another area inside the window.
[[nodiscard]] std::optional<std::string>
wet_area_difference(const authored_water& raw, std::span<const returned_water> answers, const scene_box& window);

} // namespace map_window_oracle
