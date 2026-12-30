#pragma once

#include "water_region_cells.hpp"

#include <functional>

namespace khaoz::worlddata::map {

struct water_sweep_effects {
    std::function<void(const water_region_face&, std::span<const wide_xz>, bool)> face;
    std::function<void(const wide_rational&)> legacy;
};

void sweep_water_bound(water_exact_storage& storage, std::span<const wide_xz> part, const water_region_cells& cells,
                       std::vector<water_polygon>& gaps, const water_sweep_effects& visit, water_work_meter& meter);

[[nodiscard]] std::vector<water_polygon> subtract_water_gaps(water_exact_storage& storage,
                                                             std::vector<water_polygon> polygons,
                                                             const std::vector<water_polygon>& holes,
                                                             water_pair_budget& pairs);

} // namespace khaoz::worlddata::map
