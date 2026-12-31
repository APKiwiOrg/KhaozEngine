#pragma once

#include "map_random_rows.hpp"

namespace map_random {

void cover_exterior(row& document, int min_x, int min_z, int max_x, int max_z);
[[nodiscard]] row ground_strip(const row& sample);

} // namespace map_random
