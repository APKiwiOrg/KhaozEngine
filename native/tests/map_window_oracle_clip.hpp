#pragma once

#include "worlddata/map/terrain_window.hpp"

#include <optional>
#include <string>

namespace map_window_oracle {

struct rendered_window {
    const khaoz::worlddata::map::terrain_window_input& input;
    const khaoz::worlddata::map::terrain_window_mesh& mesh;
};

struct rendered_windows {
    rendered_window narrow;
    rendered_window whole;
};

[[nodiscard]] bool has_ground_area(const khaoz::worlddata::map::terrain_window_input& view,
                                   khaoz::worlddata::map::patch_key_view patch);

[[nodiscard]] std::optional<std::string> inside_paint_difference(rendered_windows answers,
                                                                 const khaoz::worlddata::map::space_scope& window);

} // namespace map_window_oracle
