#pragma once

#include "region.hpp"

#include <vector>

namespace khaoz::worlddata::tiles {

struct region_object {
    std::int64_t id = 0;
    nullable_manifest_text archetype_id = std::string{};
    std::int32_t x = 0, z = 0, plane = 0, rotation = 0;
    std::optional<manifest_text_rows> tags;
};

struct region_draft {
    region_coord coord;
    std::vector<region_plane> planes;
    bool objects_covered = true;
    bool markers_covered = true;
    std::vector<region_object> objects;
    std::vector<manifest_marker> markers;
};

/// Throws invalid_manifest_row for a malformed text and std::length_error for a list that no block can hold.
[[nodiscard]] region_block store_region(region_draft draft);

} // namespace khaoz::worlddata::tiles
