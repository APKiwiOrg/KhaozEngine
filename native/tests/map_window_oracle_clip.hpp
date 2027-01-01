#pragma once

#include "worlddata/map/terrain_window.hpp"

#include <cstddef>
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

struct terrain_cut_area {
    double expected_drawable{};
    double material_hidden{};
    double drawn{};
    std::size_t triangles{};
    bool expects_triangles{};
    std::size_t soft_patches{};
    std::optional<std::string> coverage_problem{};
    double used_position_roundoff{};
};

[[nodiscard]] terrain_cut_area measure_terrain_cut(rendered_window answer,
                                                   const khaoz::worlddata::map::space_scope& window);

[[nodiscard]] bool has_ground_area(const khaoz::worlddata::map::terrain_window_input& view,
                                   const khaoz::worlddata::map::terrain_face_key& key);

[[nodiscard]] bool has_ground_contact(const khaoz::worlddata::map::terrain_window_input& view,
                                      const khaoz::worlddata::map::terrain_face_key& key);

[[nodiscard]] std::optional<std::string>
inside_material_area_difference(rendered_windows answers, const khaoz::worlddata::map::space_scope& window);

} // namespace map_window_oracle
