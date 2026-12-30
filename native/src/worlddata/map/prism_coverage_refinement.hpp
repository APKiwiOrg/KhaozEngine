#pragma once

#include "prism_coverage_bound.hpp"

namespace khaoz::worlddata::map::prism_coverage {

struct refinement_input {
    cell_polygon cell;
    std::span<const surface_triangle> lower;
    std::optional<std::span<const surface_triangle>> upper;
};

struct refined_piece {
    polygon points;
    vertical_bounds vertical;
};

struct refined_footprint {
    std::vector<refined_piece> pieces;
    bool complete_lower;
    bool complete_upper;
};

[[nodiscard]] refined_footprint refine(arithmetic& math, const refinement_input& input,
                                       const space_refinement_limits& limits, std::pmr::memory_resource& scratch);

} // namespace khaoz::worlddata::map::prism_coverage
