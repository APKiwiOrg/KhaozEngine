#pragma once

#include "map_random_rows.hpp"

#include <cstddef>
#include <map>
#include <string_view>

namespace map_random {

using counters = std::map<std::string_view, std::size_t>;

void count_rows(const row& document, counters& counts);

} // namespace map_random
