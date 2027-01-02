#pragma once

#include "map_window_oracle.hpp"
#include "worlddata/map/support_selection.hpp"

#include <optional>
#include <string>

namespace map_window_oracle {

[[nodiscard]] bool same_seat(const support_result& left, const support_result& right);
[[nodiscard]] std::optional<std::string> compare_authored_seats(const scoped_scene& narrow, const scoped_scene& whole,
                                                                const scene_scope& scope);

} // namespace map_window_oracle
