#pragma once

#include "membership_bound_context.hpp"
#include "scene_acquisition_admission.hpp"

namespace khaoz::worlddata::map {

/// Charges every compile of a bound context to the scene.
[[nodiscard]] membership_context_preparation
scene_bound_preparation(scene_acquisition_admission::workspace* scene) noexcept;

} // namespace khaoz::worlddata::map
