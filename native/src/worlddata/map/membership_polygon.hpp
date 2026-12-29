#pragma once

#include "exact_affine.hpp"
#include "membership_coordinates.hpp"

#include <cstdint>
#include <span>

namespace khaoz::worlddata::map {

struct membership_polygon_edge {
    exact_affine equation;
    std::int8_t turn = 0;
    bool owns = false;
};

enum class membership_polygon_kind : std::uint8_t { ring, cell };

class membership_polygon {
  public:
    /// The vertex, edge and coefficient storage must outlive the polygon.
    [[nodiscard]] static exact_status prepare(const fp::FpScope& scope, membership_polygon_kind kind,
                                              std::span<const exact_xz> vertices,
                                              std::span<membership_polygon_edge> edges,
                                              std::span<std::byte> coefficients, membership_polygon& out) noexcept;

    [[nodiscard]] const membership_rect& bounds() const noexcept { return bounds_; }
    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point) const noexcept;

  private:
    [[nodiscard]] bool contains_cell(const fp::FpScope& scope, exact_xz point) const noexcept;
    [[nodiscard]] bool contains_ring(const fp::FpScope& scope, exact_xz point) const noexcept;

    membership_rect bounds_;
    std::span<const exact_xz> vertices_;
    std::span<const membership_polygon_edge> edges_;
    membership_polygon_kind kind_ = membership_polygon_kind::ring;
};

[[nodiscard]] bool membership_owns_edge(exact_xz from, exact_xz to) noexcept;

} // namespace khaoz::worlddata::map
