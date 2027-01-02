#pragma once

#include "map_window_oracle.hpp"

#include <optional>
#include <string>

namespace map_window_oracle {

[[nodiscard]] std::optional<comparison> compare_observations(const scoped_scene& narrow, const scoped_scene& whole,
                                                             const scene_scope& scope, compared_content& compared);

} // namespace map_window_oracle
