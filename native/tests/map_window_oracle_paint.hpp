#pragma once

#include "map_window_oracle.hpp"
#include "worlddata/map/terrain_canonical.hpp"

#include <optional>
#include <span>

namespace map_window_oracle {

[[nodiscard]] std::optional<comparison> compare_paint(const scoped_scene& narrow, const scoped_scene& whole,
                                                      const scene_box& window, std::span<const patch_key_view> outside,
                                                      terrain_cut_count& cut,
                                                      std::span<const terrain_canonical_face> walls);

} // namespace map_window_oracle
