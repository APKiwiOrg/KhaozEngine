#pragma once

#include "map_json_damage.hpp"

#include <cstdint>

namespace map_foliage_cases {

[[nodiscard]] map_trace::tree rich(std::uint32_t seed, bool stored);

} // namespace map_foliage_cases
