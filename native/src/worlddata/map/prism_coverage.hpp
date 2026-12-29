#pragma once

#include "roof_evaluation.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] std::optional<space_refusal>
validate_prism_coverage(const fp::FpScope& fp, const membership_preparation& preparation,
                        roof_preparation_counts& counts, std::size_t available, membership_byte_refusal& bytes,
                        scene_acquisition_admission* shared);

} // namespace khaoz::worlddata::map
