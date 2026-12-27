#pragma once

#include "khaoz/khaoz_tiles.h"
#include "region.hpp"

#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Adds the planes of a table with a share of each layer. A stale token answers only when nothing in the table is
/// invalid.
[[nodiscard]] khaoz_status share_planes(std::span<const khaoz_tiles_shared_plane> table,
                                        std::vector<region_plane>& planes);

} // namespace khaoz::worlddata::tiles
