#pragma once

#include "map_window_oracle.hpp"

#include <cstdint>
#include <string_view>

namespace map_window_oracle {

enum class paint_owner_kind : std::uint8_t { unknown, building, unpacked };

[[nodiscard]] paint_owner_kind outside_paint_owner(const scoped_scene& whole, std::string_view paint,
                                                   const space_scope& scope);

} // namespace map_window_oracle
