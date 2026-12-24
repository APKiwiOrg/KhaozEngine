#pragma once

#include "khaoz/khaoz_tiles.h"
#include "region.hpp"

#include <memory>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Finds the buffer of a living token. The caller then holds it, whatever another thread releases.
[[nodiscard]] khaoz_status acquire_layer(khaoz_worldstore_token token, std::shared_ptr<const layer_buffer>& value);

/// Adds the planes of a table with a share of each layer. A stale token answers only when nothing in the table is
/// invalid.
[[nodiscard]] khaoz_status share_planes(std::span<const khaoz_tiles_shared_plane> table,
                                        std::vector<region_plane>& planes);

} // namespace khaoz::worlddata::tiles
