#include "wide_rational.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

namespace {

constexpr auto significand_mask = (std::uint64_t{1} << 52U) - 1;

double component_to_double(wide_detail::words value) noexcept {
    if (value.empty())
        return 0;
    if (value.size() > 16)
        return std::numeric_limits<double>::infinity();
    const auto bits = (value.size() - 1) * 64 + static_cast<unsigned>(64 - std::countl_zero(value.back()));
    if (bits <= 53)
        return static_cast<double>(value.front());
    const auto shift = bits - 53;
    const auto limb = shift / 64, offset = shift % 64;
    auto leading = value[limb] >> offset;
    if (offset != 0 && limb + 1 < value.size())
        leading |= value[limb + 1] << (64U - offset);
    return std::scalbn(static_cast<double>(leading), static_cast<int>(shift));
}

} // namespace

exact_status wide_rational::from_double(double value, wide_rational_storage storage, wide_rational& out) noexcept {
    const auto bits = std::bit_cast<std::uint64_t>(value);
    const auto encoded = static_cast<int>((bits >> 52U) & 2047U);
    if (encoded == 2047)
        return exact_status::not_finite;
    auto significand = (bits & significand_mask) | (encoded == 0 ? 0 : std::uint64_t{1} << 52U);
    if (significand == 0) {
        out = {};
        return exact_status::ok;
    }
    const auto zeros = std::countr_zero(significand);
    significand >>= static_cast<unsigned>(zeros);
    const int exponent = (encoded == 0 ? -1074 : encoded - 1075) + zeros;
    const auto sign = (bits >> 63U) == 0 ? 1 : -1;
    if (exponent == 0) {
        out = short_fraction({sign, significand, 1});
        return exact_status::ok;
    }
    const auto shift = static_cast<unsigned>(exponent < 0 ? -exponent : exponent);
    const auto low = exponent < 0 ? std::uint64_t{1} : significand;
    const auto bit_count = shift + 64U - static_cast<unsigned>(std::countl_zero(low));
    if (bit_count <= 64) {
        out =
            exponent < 0 ? short_fraction({sign, significand, low << shift}) : short_fraction({sign, low << shift, 1});
        return exact_status::ok;
    }
    std::array<std::uint64_t, 17> shifted{};
    const auto offset = shift % 64;
    const auto limb = shift / 64;
    shifted[limb] = low << offset;
    if (bit_count > (limb + 1) * 64)
        shifted[limb + 1] = low >> (64U - offset);
    const auto words = std::span(shifted).first((bit_count + 63) / 64);
    const wide_detail::words unshifted{&significand, 1};
    return publish(exponent < 0 ? wide_fraction_parts{sign, unshifted, words}
                                : wide_fraction_parts{sign, words, wide_detail::unit},
                   storage.result, out);
}

double wide_rational::to_double(const fp::FpScope&) const noexcept {
    const auto part = parts();
    const auto numerator = component_to_double(part.numerator);
    return (part.sign < 0 ? -numerator : numerator) / component_to_double(part.denominator);
}

} // namespace khaoz::worlddata::map
