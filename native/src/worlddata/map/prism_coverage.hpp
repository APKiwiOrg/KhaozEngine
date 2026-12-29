#pragma once

#include "roof_evaluation.hpp"

#include <exception>

namespace khaoz::worlddata::map {

struct prism_compilation_error final : std::exception {
    explicit prism_compilation_error(const membership_prepare_failure& value) noexcept : detail(value) {}

    membership_prepare_failure detail;
};

[[nodiscard]] std::optional<space_refusal>
validate_prism_coverage(const fp::FpScope& fp, const membership_preparation& preparation,
                        roof_preparation_counts& counts, std::size_t available, membership_byte_refusal& bytes,
                        membership_face_allowance& faces, scene_acquisition_admission* scene = nullptr);

} // namespace khaoz::worlddata::map
