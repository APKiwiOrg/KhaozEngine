#pragma once

#include "exact_value.hpp"
#include "wide_magnitude.hpp"

#include <limits>

namespace khaoz::worlddata::map {

struct wide_rational_storage {
    wide_detail::mutable_words result;
    wide_detail::mutable_words scratch;

    static constexpr std::size_t result_limbs(std::size_t longest_operand_part) noexcept {
        constexpr auto max = std::numeric_limits<std::size_t>::max();
        return longest_operand_part > (max - 1) / 4 ? max : 4 * longest_operand_part + 1;
    }

    static constexpr std::size_t scratch_limbs(std::size_t longest_operand_part, bool compare_only = false) noexcept {
        constexpr auto max = std::numeric_limits<std::size_t>::max();
        const std::size_t factor = compare_only ? 4 : 30;
        const std::size_t extra = compare_only ? 0 : 6;
        return longest_operand_part > (max - extra) / factor ? max : factor * longest_operand_part + extra;
    }
};

struct wide_fraction_parts {
    int sign;
    wide_detail::words numerator;
    wide_detail::words denominator;
};

class wide_rational {
  public:
    static wide_rational from(exact_value value) noexcept;
    static wide_rational from(std::int64_t value) noexcept;
    static exact_status from_double(double value, wide_rational_storage storage, wide_rational& out) noexcept;
    static exact_status make(wide_fraction_parts parts, wide_rational_storage storage, wide_rational& out) noexcept;

    int sign() const noexcept { return sign_; }
    // The view ends when the value is assigned or destroyed.
    wide_fraction_parts parts() const& noexcept { return {sign_, numerator_.view(), denominator_.view()}; }
    wide_fraction_parts parts() const&& = delete;

    exact_status add(const wide_rational& other, wide_rational_storage storage, wide_rational& out) const noexcept;
    exact_status subtract(const wide_rational& other, wide_rational_storage storage, wide_rational& out) const noexcept;
    exact_status multiply(const wide_rational& other, wide_rational_storage storage, wide_rational& out) const noexcept;
    exact_status divide_by(const wide_rational& other, wide_rational_storage storage,
                           wide_rational& out) const noexcept;

    [[nodiscard]] exact_status copy_to(wide_detail::mutable_words storage, wide_rational& out) const noexcept;
    wide_rational negate() const noexcept;
    wide_rational absolute() const noexcept;
    exact_status compare(const wide_rational& other, wide_detail::mutable_words scratch, int& order) const noexcept;
    bool operator==(const wide_rational& other) const noexcept;
    exact_status minimum(const wide_rational& other, wide_detail::mutable_words scratch,
                         wide_rational& out) const noexcept;
    exact_status maximum(const wide_rational& other, wide_detail::mutable_words scratch,
                         wide_rational& out) const noexcept;
    exact_status try_narrow(exact_value& out) const noexcept;
    double to_double(const fp::FpScope&) const noexcept;

  private:
    class part {
      public:
        explicit part(std::uint64_t value = 0) noexcept : small_(value), length_(value != 0) {}

        static part borrowed(wide_detail::words value) noexcept;
        bool is_inline() const noexcept { return length_ <= 1; }
        std::uint64_t small() const noexcept { return small_; }
        wide_detail::words view() const noexcept { return {is_inline() ? &small_ : large_, length_}; }

      private:
        union {
            std::uint64_t small_;
            const std::uint64_t* large_;
        };
        std::size_t length_;
    };

    struct inline_fraction {
        int sign;
        std::uint64_t numerator;
        std::uint64_t denominator;
    };

    static wide_rational short_fraction(inline_fraction parts) noexcept;
    static exact_status publish(wide_fraction_parts parts, wide_detail::mutable_words result,
                                wide_rational& out) noexcept;
    static exact_status reduce_short(int sign, uint128 numerator, uint128 denominator,
                                     wide_detail::mutable_words result, wide_rational& out) noexcept;
    static exact_status reduce(wide_fraction_parts parts, wide_detail::scratch& scratch, wide_rational_storage storage,
                               wide_rational& out) noexcept;

    bool is_inline() const noexcept { return numerator_.is_inline() && denominator_.is_inline(); }
    exact_status sum(const wide_rational& other, bool subtract, wide_rational_storage storage,
                     wide_rational& out) const noexcept;
    exact_status product_with(const wide_rational& other, bool divide, wide_rational_storage storage,
                              wide_rational& out) const noexcept;

    part numerator_;
    part denominator_{1};
    int sign_{};
};

struct wide_xz {
    wide_rational x;
    wide_rational z;

    static wide_xz from(exact_xz point) noexcept;
    exact_status compare(const wide_xz& other, wide_detail::mutable_words scratch, int& order) const noexcept;
    bool operator==(const wide_xz&) const noexcept = default;
    exact_status try_narrow(exact_xz& out) const noexcept;
};

struct wide_point {
    wide_rational x;
    wide_rational y;
    wide_rational z;

    static wide_point from(exact_point point) noexcept;
    wide_xz xz() const noexcept { return {x, z}; }
    bool operator==(const wide_point&) const noexcept = default;
};

} // namespace khaoz::worlddata::map
