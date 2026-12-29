#pragma once

#include "membership_occupied.hpp"

#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

[[nodiscard]] std::optional<std::vector<membership_occupied_part>>
water_column_parts(std::span<const membership_occupied_part> raw);

} // namespace khaoz::worlddata::map
