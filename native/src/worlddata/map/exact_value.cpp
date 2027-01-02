#include "exact_value.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {

exact_status exact_value::bounded(uint128 numerator, uint128 denominator, bool negative, exact_value& out) noexcept {
    const auto limit = static_cast<std::uint64_t>(INT64_MAX) + negative;
    if (numerator.high != 0 || numerator.low > limit || denominator.high != 0 || denominator.low > INT64_MAX)
        return exact_status::overflow;
    const auto bits = negative ? std::uint64_t{0} - numerator.low : numerator.low;
    out.numerator_ = std::bit_cast<std::int64_t>(bits);
    out.denominator_ = static_cast<std::int64_t>(denominator.low);
    return exact_status::ok;
}

exact_status exact_value::normalize(int128 numerator, int128 denominator, exact_value& out) noexcept {
    out = {};
    if (!denominator.bits)
        return exact_status::zero_denominator;
    if (!numerator.bits)
        return exact_status::ok;
    auto n = numerator.absolute(), d = denominator.absolute();
    if (d != uint128::from(1)) {
        const auto common = gcd(n, d);
        if (common != uint128::from(1)) {
            n = divide(n, common).quotient;
            d = divide(d, common).quotient;
        }
    }
    return bounded(n, d, numerator.negative() != denominator.negative(), out);
}

exact_status exact_value::make(std::int64_t numerator, std::int64_t denominator, exact_value& out) noexcept {
    if (denominator == 1) {
        out = {};
        out.numerator_ = numerator;
        return exact_status::ok;
    }
    return normalize(int128{numerator}, int128{denominator}, out);
}

exact_status exact_value::rational_product(std::int64_t a, std::int64_t b, int128 denominator, exact_value& out,
                                           bool negate) noexcept {
    if (denominator <= int128{}) {
        out = {};
        return exact_status::invalid_denominator;
    }
    // Two signed 64-bit factors keep the magnitude at or below 2^126.
    const auto numerator = signed_product(a, b);
    return normalize(negate ? -numerator : numerator, denominator, out);
}

exact_status exact_value::add(exact_value other, exact_value& out) const noexcept {
    if (denominator_ == other.denominator_)
        return normalize(int128{numerator_} + int128{other.numerator_}, int128{denominator_}, out);
    return normalize(signed_product(numerator_, other.denominator_) + signed_product(other.numerator_, denominator_),
                     signed_product(denominator_, other.denominator_), out);
}

exact_status exact_value::subtract(exact_value other, exact_value& out) const noexcept {
    if (denominator_ == other.denominator_)
        return normalize(int128{numerator_} - int128{other.numerator_}, int128{denominator_}, out);
    return normalize(signed_product(numerator_, other.denominator_) - signed_product(other.numerator_, denominator_),
                     signed_product(denominator_, other.denominator_), out);
}

namespace {

struct cross_pair {
    std::uint64_t numerator;
    std::uint64_t opposite_denominator;

    std::uint64_t common() const noexcept {
        if (numerator == 1 || opposite_denominator == 1)
            return 1;
        return gcd(uint128::from(numerator), uint128::from(opposite_denominator)).low;
    }
};

struct reduced_products {
    uint128 numerator;
    uint128 denominator;
};

reduced_products cross_cancel(cross_pair a, cross_pair b) noexcept {
    const auto common_a = a.common(), common_b = b.common();
    return {product(a.numerator / common_a, b.numerator / common_b),
            product(a.opposite_denominator / common_a, b.opposite_denominator / common_b)};
}

} // namespace

exact_status exact_value::multiply(exact_value other, exact_value& out) const noexcept {
    if (numerator_ == 0 || other.numerator_ == 0) {
        out = {};
        return exact_status::ok;
    }
    const auto [numerator, denominator] =
        cross_cancel({magnitude(numerator_), static_cast<std::uint64_t>(other.denominator_)},
                     {magnitude(other.numerator_), static_cast<std::uint64_t>(denominator_)});
    const bool negative = (numerator_ < 0) != (other.numerator_ < 0);
    out = {};
    return bounded(numerator, denominator, negative, out);
}

exact_status exact_value::divide_by(exact_value other, exact_value& out) const noexcept {
    if (other.numerator_ == 0) {
        out = {};
        return exact_status::zero_denominator;
    }
    if (numerator_ == 0) {
        out = {};
        return exact_status::ok;
    }
    const auto [numerator, denominator] =
        cross_cancel({magnitude(numerator_), magnitude(other.numerator_)},
                     {static_cast<std::uint64_t>(other.denominator_), static_cast<std::uint64_t>(denominator_)});
    const bool negative = (numerator_ < 0) != (other.numerator_ < 0);
    out = {};
    return bounded(numerator, denominator, negative, out);
}

exact_status exact_value::divide_by_positive(std::int32_t divisor, exact_value& out) const noexcept {
    return rational_product(numerator_, 1, signed_product(denominator_, divisor), out);
}

exact_status exact_value::negate(exact_value& out) const noexcept {
    return normalize(-int128{numerator_}, int128{denominator_}, out);
}

exact_status exact_value::whole_quotient(exact_value divisor, bool upper, std::int64_t& out) const noexcept {
    out = 0;
    if (divisor.numerator_ == 0)
        return exact_status::zero_denominator;
    const bool negative = (numerator_ < 0) != (divisor.numerator_ < 0);
    auto [whole, rest] = divide(product(magnitude(numerator_), static_cast<std::uint64_t>(divisor.denominator_)),
                                product(static_cast<std::uint64_t>(denominator_), magnitude(divisor.numerator_)));
    if (rest != uint128{} && negative != upper)
        whole = whole + uint128::from(1);
    exact_value rounded;
    const auto status = bounded(whole, uint128::from(1), negative, rounded);
    out = rounded.numerator_;
    return status;
}

exact_status exact_value::floor_of_quotient(exact_value divisor, std::int64_t& out) const noexcept {
    return whole_quotient(divisor, false, out);
}

exact_status exact_value::ceiling_of_quotient(exact_value divisor, std::int64_t& out) const noexcept {
    return whole_quotient(divisor, true, out);
}

std::int64_t exact_value::floor() const noexcept { return numerator_ / denominator_ - (numerator_ % denominator_ < 0); }

std::int64_t exact_value::ceiling() const noexcept {
    return numerator_ / denominator_ + (numerator_ % denominator_ > 0);
}

double exact_value::to_double(const fp::FpScope&) const noexcept {
    return static_cast<double>(numerator_) / static_cast<double>(denominator_);
}

float exact_value::to_single() const noexcept {
    if (numerator_ == 0)
        return 0;
    const auto n = uint128::from(magnitude(numerator_));
    const auto d = uint128::from(static_cast<std::uint64_t>(denominator_));
    int exponent = n.bit_length() - d.bit_length();
    if (exponent >= 0 ? n < (d << exponent) : (n << -exponent) < d)
        --exponent;
    const int shift = 23 - exponent;
    const auto scaled_n = shift >= 0 ? n << shift : n;
    const auto scaled_d = shift < 0 ? d << -shift : d;
    const auto [quotient, remainder] = divide(scaled_n, scaled_d);
    auto significand = quotient.low;
    const auto doubled = remainder << 1U;
    if (doubled > scaled_d || (doubled == scaled_d && (significand & 1U) != 0))
        ++significand;
    if (significand == (1U << 24U)) {
        significand >>= 1U;
        ++exponent;
    }
    const auto bits = (numerator_ < 0 ? 0x80000000U : 0U) | (static_cast<std::uint32_t>(exponent + 127) << 23U) |
                      (static_cast<std::uint32_t>(significand) & 0x7fffffU);
    return std::bit_cast<float>(bits);
}

exact_status exact_value::from_single(float value, exact_value& out) noexcept {
    out = {};
    const auto bits = std::bit_cast<std::uint32_t>(value);
    const auto encoded = static_cast<int>((bits >> 23U) & 255U);
    if (encoded == 255)
        return exact_status::not_finite;
    const auto significand = (bits & 0x7fffffU) | (encoded == 0 ? 0U : 0x800000U);
    if (significand == 0)
        return exact_status::ok;
    const int zero_bits = std::countr_zero(significand);
    const int exponent = (encoded == 0 ? -149 : encoded - 150) + zero_bits;
    if (exponent < -62 || exponent > 63)
        return exact_status::overflow;
    const auto n = uint128::from(significand >> static_cast<unsigned>(zero_bits));
    const auto one = uint128::from(1);
    return bounded(exponent >= 0 ? n << exponent : n, exponent < 0 ? one << -exponent : one, (bits >> 31U) != 0, out);
}

std::strong_ordering exact_value::operator<=>(const exact_value& other) const noexcept {
    if (denominator_ == other.denominator_)
        return numerator_ <=> other.numerator_;
    return signed_product(numerator_, other.denominator_) <=> signed_product(other.numerator_, denominator_);
}

std::strong_ordering exact_xz::operator<=>(const exact_xz& other) const noexcept {
    const auto row = z <=> other.z;
    return row == 0 ? x <=> other.x : row;
}

exact_status world(exact_value cell_unit, bool negative_z, lattice_address address, exact_xz& out) noexcept {
    const auto [x, z, denominator] = address;
    out = {};
    if (denominator < 1 || denominator > 64)
        return exact_status::invalid_denominator;
    exact_xz point;
    const auto d = signed_product(denominator, cell_unit.denominator());
    const auto x_status = exact_value::rational_product(x, cell_unit.numerator(), d, point.x);
    if (x_status != exact_status::ok)
        return x_status;
    const auto z_status = exact_value::rational_product(z, cell_unit.numerator(), d, point.z, negative_z);
    if (z_status == exact_status::ok)
        out = point;
    return z_status;
}

} // namespace khaoz::worlddata::map
