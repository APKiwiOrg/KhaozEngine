#pragma once

#include "posed_surface.hpp"
#include "water_exact.hpp"
#include "water_work.hpp"

#include <span>
#include <vector>

namespace khaoz::worlddata::map {

[[nodiscard]] std::vector<wide_xz> clean_water_ring(std::span<const wide_xz> ring);

/// Emits ordered up-facing fan triangles after the whole fan has been charged.
[[nodiscard]] std::vector<surface_triangle> water_region_fan(const fp::FpScope& scope, std::span<const wide_xz> cleaned,
                                                             exact_value level, bool effective,
                                                             water_work_meter& meter);

} // namespace khaoz::worlddata::map
