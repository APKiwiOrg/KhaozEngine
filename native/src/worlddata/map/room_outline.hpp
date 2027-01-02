#pragma once

#include "membership_coordinates.hpp"
#include "surface_records.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {

class resource_pose;

/// Whether the inside of an outline lies in a window. A border that both only share does not count.
[[nodiscard]] bool outline_meets(const fp::FpScope& scope, const water_domain& outline, const resource_pose* pose,
                                 const membership_rect& window);

} // namespace khaoz::worlddata::map
