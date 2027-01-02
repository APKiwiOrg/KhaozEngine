#pragma once

#include "map_window_oracle.hpp"
#include "map_window_oracle_clip.hpp"

#include <optional>
#include <span>
#include <string>

namespace map_window_oracle {

struct paint_cut_equivalence {
    std::optional<std::string> difference;
    bool rounded_plain = false;
    paint_roundoff used{};
};

[[nodiscard]] paint_cut_equivalence compare_cut_mesh(rendered_windows answers,
                                                     const khaoz::worlddata::map::space_scope& window,
                                                     std::span<const khaoz::worlddata::map::terrain_face_key> affected);

} // namespace map_window_oracle
