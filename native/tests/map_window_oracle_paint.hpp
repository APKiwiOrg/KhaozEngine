#pragma once

#include "map_window_oracle.hpp"

#include <optional>
#include <span>

namespace map_window_oracle {

[[nodiscard]] std::optional<comparison> compare_paint(const scoped_scene& narrow, const scoped_scene& whole,
                                                      const scene_box& window, std::span<const patch_key_view> outside,
                                                      terrain_cut_count& cut);

} // namespace map_window_oracle
