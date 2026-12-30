#pragma once

#include "scene_acquisition_admission.hpp"
#include "wide_rational.hpp"

#include <cstdint>
#include <memory>
#include <memory_resource>

namespace khaoz::worlddata::map {

/// Retains only published limbs from one water preparation part.
class water_exact_storage {
  public:
    explicit water_exact_storage(std::pmr::memory_resource& upstream,
                                 scene_acquisition_admission::workspace* work = nullptr)
        : retained_(&upstream), work_(work) {}
    ~water_exact_storage();
    [[nodiscard]] static std::size_t limb_count(const wide_rational& value) noexcept;
    [[nodiscard]] wide_rational keep(const wide_rational& value);
    [[nodiscard]] wide_xz keep(const wide_xz& point);
    [[nodiscard]] wide_point keep(const wide_point& point);
    [[nodiscard]] wide_rational from_double(double value);

  private:
    std::pmr::monotonic_buffer_resource retained_;
    struct block {
        std::unique_ptr<block> previous;
        std::unique_ptr<std::uint64_t[]> limbs;
    };

    [[nodiscard]] std::span<std::uint64_t> allocate(std::size_t count);

    scene_acquisition_admission::workspace* work_;
    std::unique_ptr<block> block_;
    std::span<std::uint64_t> available_;
    std::uint64_t charged_ = 0;
};

[[nodiscard]] exact_xz water_drawing_point(const fp::FpScope& scope, const wide_xz& point);

} // namespace khaoz::worlddata::map
