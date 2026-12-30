#pragma once

#include "wide_rational.hpp"

#include <cstdint>

namespace khaoz::worlddata::map {

[[nodiscard]] std::int64_t water_cell_floor(const wide_rational& value);
[[nodiscard]] std::int64_t water_cell_ceiling(const wide_rational& value);

} // namespace khaoz::worlddata::map
