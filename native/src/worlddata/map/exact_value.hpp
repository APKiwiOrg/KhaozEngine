#pragma once

#include "int128.hpp"
#include "lattice_address.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {

enum class exact_status : std::uint8_t { ok, overflow, zero_denominator, not_finite, invalid_denominator, capacity };

class exact_value {
  public:
    constexpr exact_value() = default;

    static exact_status make(std::int64_t numerator, std::int64_t denominator, exact_value& out) noexcept;
    static exact_status from_single(float value, exact_value& out) noexcept;
    static exact_status rational_product(std::int64_t a, std::int64_t b, int128 denominator, exact_value& out,
                                         bool negate = false) noexcept;

    constexpr std::int64_t numerator() const noexcept { return numerator_; }
    constexpr std::int64_t denominator() const noexcept { return denominator_; }
    constexpr int sign() const noexcept { return (numerator_ > 0) - (numerator_ < 0); }

    exact_status add(exact_value other, exact_value& out) const noexcept;
    exact_status subtract(exact_value other, exact_value& out) const noexcept;
    exact_status multiply(exact_value other, exact_value& out) const noexcept;
    exact_status divide_by(exact_value other, exact_value& out) const noexcept;
    exact_status divide_by_positive(std::int32_t divisor, exact_value& out) const noexcept;
    exact_status negate(exact_value& out) const noexcept;
    /// The quotient rounded to a whole number. Only that number has to fit, and not the fraction of divide_by.
    exact_status floor_of_quotient(exact_value divisor, std::int64_t& out) const noexcept;
    exact_status ceiling_of_quotient(exact_value divisor, std::int64_t& out) const noexcept;
    std::int64_t floor() const noexcept;
    std::int64_t ceiling() const noexcept;
    float to_single() const noexcept;
    double to_double(const fp::FpScope&) const noexcept;

    std::strong_ordering operator<=>(const exact_value& other) const noexcept;
    constexpr bool operator==(const exact_value&) const noexcept = default;

  private:
    friend class bounded_exact;
    static exact_status normalize(int128 numerator, int128 denominator, exact_value& out) noexcept;
    static exact_status bounded(uint128 numerator, uint128 denominator, bool negative, exact_value& out) noexcept;
    exact_status whole_quotient(exact_value divisor, bool upper, std::int64_t& out) const noexcept;

    std::int64_t numerator_{};
    std::int64_t denominator_{1};
};

struct exact_point {
    exact_value x;
    exact_value y;
    exact_value z;

    bool operator==(const exact_point&) const noexcept = default;
};

struct exact_xz {
    exact_value x;
    exact_value z;

    std::strong_ordering operator<=>(const exact_xz& other) const noexcept;
    bool operator==(const exact_xz&) const noexcept = default;
};

// MapMembershipCoordinates.World negates inside the product, which only MapMembershipPreflight needs.
exact_status world(exact_value cell_unit, bool negative_z, lattice_address address, exact_xz& out) noexcept;

} // namespace khaoz::worlddata::map
