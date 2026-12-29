#pragma once

#include "water_bounds_index.hpp"
#include "water_domain.hpp"

#include <memory_resource>
#include <optional>

namespace khaoz::worlddata::map {

class water_footprint_overlap {
  public:
    explicit water_footprint_overlap(water_domain_shape& body,
                                     scene_acquisition_admission::workspace* work = nullptr) noexcept
        : body_(body), work_(work) {}

    /// Tests one rectangular footprint piece.
    [[nodiscard]] bool meets(const fp::FpScope& scope, water_domain_shape& footprint, water_pair_budget& pairs,
                             std::pmr::memory_resource& memory);

  private:
    water_domain_shape& body_;
    scene_acquisition_admission::workspace* work_;
    std::optional<scene_acquisition_admission::workspace> index_work_;
    std::optional<water_bounds_index> index_;
};

} // namespace khaoz::worlddata::map
