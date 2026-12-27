#pragma once

#include "region.hpp"

#include <vector>

namespace khaoz::worlddata::tiles {

struct region_draft {
    region_coord coord;
    std::vector<region_plane> planes;
    bool objects_covered = true;
    bool markers_covered = true;
    std::vector<region_object> objects;
    std::vector<manifest_marker> markers;
};

[[nodiscard]] region_block store_region(region_draft draft);

} // namespace khaoz::worlddata::tiles
