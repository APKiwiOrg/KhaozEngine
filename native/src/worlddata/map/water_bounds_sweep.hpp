#pragma once

#include "water_polygon.hpp"
#include "water_work.hpp"

#include <cstddef>
#include <functional>
#include <memory_resource>
#include <span>

namespace khaoz::worlddata::map {

using water_bound_pair_visitor = std::function<bool(std::size_t, std::size_t)>;

/// Visits open overlaps in reference order until the visitor accepts a pair.
[[nodiscard]] bool visit_water_bound_pairs(std::span<const water_geometry::bounds> pieces, water_pair_budget& pairs,
                                           std::pmr::memory_resource& memory, const water_bound_pair_visitor& visit,
                                           scene_acquisition_admission::workspace* work = nullptr);

} // namespace khaoz::worlddata::map
