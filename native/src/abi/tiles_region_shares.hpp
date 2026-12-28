#pragma once

#include "worlddata/tiles/region.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] khaoz_status share_file_region(const region_block& region, std::span<khaoz_tiles_shared_plane> planes,
                                             khaoz_tiles_shared_region& shared);

} // namespace khaoz::worlddata::tiles
