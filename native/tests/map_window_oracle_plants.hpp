#pragma once

#include "map_window_oracle.hpp"

#include <optional>

namespace map_window_oracle {

[[nodiscard]] std::optional<comparison> compare_plants(const open_map& map,
                                                       const std::shared_ptr<const scene_generation>& source,
                                                       const window_case& window, compared_content& compared);

} // namespace map_window_oracle
