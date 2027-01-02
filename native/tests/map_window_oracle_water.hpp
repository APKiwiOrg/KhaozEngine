#pragma once

#include "map_window_oracle.hpp"

#include <optional>

namespace map_window_oracle {

[[nodiscard]] std::optional<comparison> compare_water(const open_map& map, const scene_acquisition_result& narrow,
                                                      const scene_acquisition_result& whole, const scene_scope& scope,
                                                      compared_content& compared);

} // namespace map_window_oracle
