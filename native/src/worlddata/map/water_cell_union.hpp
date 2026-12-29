#pragma once

#include "posed_surface.hpp"
#include "water_work.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct water_region;

[[nodiscard]] std::vector<surface_triangle>
union_water_cell(const fp::FpScope& scope, std::span<const surface_triangle> input, float surface_y,
                 water_pair_budget& pairs, std::int32_t vertex_allowance,
                 scene_acquisition_admission::workspace* workspace = nullptr);

[[nodiscard]] std::vector<surface_triangle> union_water_cell(const fp::FpScope& scope,
                                                             std::span<const water_region* const> rows, float surface_y,
                                                             water_pair_budget& pairs, std::int32_t vertex_allowance,
                                                             scene_acquisition_admission::workspace& workspace);

} // namespace khaoz::worlddata::map
