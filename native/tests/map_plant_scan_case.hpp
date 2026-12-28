#pragma once

#include "worlddata/map/plant_scan.hpp"

#include <array>
#include <optional>
#include <vector>

namespace map_plant_tests {

namespace map = khaoz::worlddata::map;

enum class scan_theme : std::uint8_t { plain, area, far_away, refusals };

inline constexpr std::array<std::string_view, 4> scan_theme_names{"plain", "area", "far", "refusals"};

/// One chunk with its raster, as the managed driver makes it from the same seed.
class scan_case {
  public:
    scan_case(scan_theme of, int index);
    scan_case(const scan_case&) = delete;

    map::plant_chunk_view view{{.blockers = 0, .masks = 0}};
    std::optional<map::plant_rect> area;

  private:
    map::foliage::layer layer_{};
    std::vector<map::foliage::density> samples_;
    std::vector<const map::foliage::density*> resident_;
};

} // namespace map_plant_tests
