#pragma once

#include "wide_rational.hpp"

#include <cstdint>
#include <memory_resource>
#include <vector>

namespace khaoz::worlddata::map {

/// Retains only published limbs from one water preparation part.
class water_exact_storage {
  public:
    explicit water_exact_storage(std::pmr::memory_resource& upstream) : retained_(&upstream), scratch_(&upstream) {}
    [[nodiscard]] wide_rational keep(const wide_rational& value);
    [[nodiscard]] wide_xz keep(const wide_xz& point);
    [[nodiscard]] wide_point keep(const wide_point& point);
    [[nodiscard]] wide_rational from_double(double value);

  private:
    std::pmr::monotonic_buffer_resource retained_;
    std::pmr::vector<std::uint64_t> scratch_;
};

[[nodiscard]] exact_xz water_drawing_point(const fp::FpScope& scope, const wide_xz& point);

} // namespace khaoz::worlddata::map
