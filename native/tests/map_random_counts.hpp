#pragma once

#include "map_random_rows.hpp"
#include "worlddata/map/surface_records.hpp"

#include <cstddef>
#include <map>
#include <string_view>

namespace map_random {

using counters = std::map<std::string_view, std::size_t>;

void count_rows(const row& document, counters& counts);

/// Every kind that the windows of format 9 have to show, at zero. What none of them shows could change without anyone
/// seeing it.
[[nodiscard]] counters nothing_shown();

/// Counts a record that a window shows as a room, a wall or a link.
void count_shown(const khaoz::worlddata::map::topology_record& record, counters& shown);

} // namespace map_random
