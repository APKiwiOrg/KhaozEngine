#pragma once

#include "exact_value.hpp"
#include "water_work.hpp"

#include <array>
#include <cstddef>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

using water_ear = std::array<std::size_t, 3>;

/// The original corner indices of a counterclockwise ring's triangles, in ear-clip order.
[[nodiscard]] std::optional<std::vector<water_ear>>
water_ears(const fp::FpScope& scope, std::span<const exact_xz> corners, water_pair_budget& budget);

} // namespace khaoz::worlddata::map
