#pragma once

#include "exact_value.hpp"
#include "wide_integer.hpp"

#include <array>
#include <optional>

namespace khaoz::worlddata::map {

struct exact_interval {
    double low;
    double high;

    static exact_interval uncertain() noexcept;
    static exact_interval integer(const fp::FpScope&, std::int64_t value) noexcept;
    static exact_interval point(const fp::FpScope&, exact_value value) noexcept;

    exact_interval add(const fp::FpScope&, exact_interval other) const noexcept;
    exact_interval multiply(const fp::FpScope&, exact_interval other) const noexcept;
    exact_interval negate() const noexcept { return {-high, -low}; }
    int strict_sign() const noexcept { return (low > 0) - (high < 0); }
};

struct predicate_sign {
    int sign;
    bool exact;
};

class exact_affine {
  public:
    static constexpr std::size_t storage_bytes = std::size_t{4} * ((wide_integer::coefficient_bits + 7) / 8);

    static exact_status make(const std::array<wide_integer, 4>& coefficients, std::span<std::byte> storage,
                             exact_affine& out) noexcept;
    static exact_status edge(exact_xz a, exact_xz b, std::span<std::byte> storage, exact_affine& out) noexcept;
    static exact_status plane(const std::array<exact_point, 3>& triangle, std::span<std::byte> storage,
                              exact_affine& out) noexcept;
    static predicate_sign orientation(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c) noexcept;

    int filter(const fp::FpScope& scope, exact_xz point) const noexcept;
    predicate_sign sign(const fp::FpScope& scope, exact_xz point) const noexcept;
    exact_status try_value(exact_xz point, exact_value& out) const noexcept;
    double value_double(const fp::FpScope& scope, exact_xz point) const noexcept;
    wide_integer coefficient(std::size_t index) const noexcept;
    int direction() const noexcept;

  private:
    struct coefficient_token {
        std::int64_t inline_value{};
        std::uint16_t offset{};
        std::uint16_t length{};
        int sign{};

        wide_integer load(std::span<const std::byte> storage) const noexcept;
        exact_interval interval(const fp::FpScope& scope, std::span<const std::byte> storage) const noexcept;
    };

    std::optional<exact_value> constant() const noexcept;
    wide_integer evaluate_numerator(exact_xz point, const wide_integer& denominator) const noexcept;

    std::array<coefficient_token, 4> coefficients_{{{}, {}, {}, {1, 0, 0, 1}}};
    std::span<const std::byte> storage_;
};

} // namespace khaoz::worlddata::map
