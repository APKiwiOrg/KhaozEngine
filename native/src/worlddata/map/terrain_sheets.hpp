#pragma once

#include "terrain_outlines.hpp"

#include <cstddef>
#include <memory_resource>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_sheets {
    std::pmr::vector<terrain_sheet> nodes;
    std::pmr::vector<std::size_t> roots;

    [[nodiscard]] terrain_sheet representative(terrain_sheet sheet) const noexcept;
};

[[nodiscard]] terrain_sheets connect_terrain_sheets(const fp::FpScope& scope, const map_effective_view& view,
                                                    std::span<const terrain_coverage_view> partitions,
                                                    scene_acquisition_admission::workspace& admission,
                                                    std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map
