#pragma once

#include "exact_affine.hpp"

#include <array>
#include <optional>
#include <span>

namespace khaoz::worlddata::map {

class membership_triangle {
  public:
    /// Coefficients that exceed the inline representation borrow the caller's storage.
    [[nodiscard]] static exact_status prepare(const fp::FpScope& scope, const std::array<exact_point, 3>& points,
                                              std::span<std::byte> coefficients, membership_triangle& out) noexcept;

    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point, bool half_open = false) const noexcept;
    [[nodiscard]] exact_status height(const fp::FpScope& scope, exact_xz point,
                                      std::optional<exact_value>& out) const noexcept;
    [[nodiscard]] double value_double(const fp::FpScope& scope, exact_xz point) const noexcept {
        return height_.value_double(scope, point);
    }
    [[nodiscard]] int direction() const noexcept { return height_.direction(); }
    /// How much of the storage given to prepare the coefficients took, from its front.
    [[nodiscard]] std::size_t stored_bytes() const noexcept;

  private:
    std::array<exact_affine, 3> edges_;
    exact_affine height_;
    int orientation_ = 0;
    unsigned owned_edges_ = 0;
};

[[nodiscard]] exact_status membership_height(const fp::FpScope& scope, std::span<const membership_triangle> triangles,
                                             exact_xz point, std::optional<exact_value>& out) noexcept;
[[nodiscard]] int membership_direction(const fp::FpScope& scope, std::span<const membership_triangle> triangles,
                                       exact_xz point) noexcept;

} // namespace khaoz::worlddata::map
