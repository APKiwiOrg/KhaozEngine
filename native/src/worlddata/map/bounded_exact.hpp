#pragma once

#include "exact_value.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>

namespace khaoz::worlddata::map {

class bounded_exact {
  public:
    enum class face_status : std::uint8_t { fallback, outside, hit, not_representable };

    struct face_result {
        face_status status;
        exact_value height;
    };

    static face_result face(const exact_point& a, const exact_point& b, const exact_point& c, exact_xz point,
                            // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
                            int outside, std::uint64_t height_unit_denominator) noexcept {
        axis x, z;
        if (!differences({a.x, b.x, c.x, point.x}, x) || !differences({a.z, b.z, c.z, point.z}, z))
            return {face_status::fallback, {}};

        heights y{};
        const bool flat = a.y == b.y && a.y == c.y;
        if (!flat && !height_scale({a.y, b.y, c.y}, height_unit_denominator, y))
            return {face_status::fallback, {}};

        // A difference of products needs one extra bit, and each three-term sum needs two more.
        const auto area_bits = x.bits + z.bits + 1;
        if (area_bits + 2 > capacity ||
            (!flat && (area_bits + y.bits + 3 > capacity || area_bits + bits(y.denominator) > capacity)))
            return {face_status::fallback, {}};

        const auto total = cross(x.b, z.b, x.c, z.c);
        if (!total.bits)
            return {face_status::fallback, {}};
        const auto towards_c = cross(x.b, z.b, x.p, z.p);
        if (sign(towards_c) == outside)
            return {face_status::outside, {}};
        const auto towards_b = cross(x.p, z.p, x.c, z.c);
        if (sign(towards_b) == outside || sign(total - towards_b - towards_c) == outside)
            return {face_status::outside, {}};
        if (flat)
            return {face_status::hit, a.y};

        const auto ya = a.y.numerator() * y.scale[0];
        const auto yb = b.y.numerator() * y.scale[1];
        const auto yc = c.y.numerator() * y.scale[2];
        const auto numerator = multiply(total, ya) + multiply(towards_b, yb - ya) + multiply(towards_c, yc - ya);
        const auto denominator = multiply(total, static_cast<std::int64_t>(y.denominator));
        exact_value value;
        if (reduce(numerator, denominator, value) != exact_status::ok)
            return {face_status::not_representable, {}};
        return {face_status::hit, value};
    }

    static bool affine(const std::array<std::int64_t, 4>& c, exact_xz point, bool include_denominator,
                       // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
                       int128& numerator, int128& denominator) noexcept {
        const auto xn = point.x.numerator(), xd = point.x.denominator();
        const auto zn = point.z.numerator(), zd = point.z.denominator();
        const auto x = bits(magnitude(xn)), z = bits(magnitude(zn));
        const auto x_den = bits(static_cast<std::uint64_t>(xd)), z_den = bits(static_cast<std::uint64_t>(zd));
        const auto left = bits(magnitude(c[0])) + x + z_den;
        const auto right = bits(magnitude(c[1])) + z + x_den;
        const auto constant = bits(magnitude(c[2])) + x_den + z_den;
        const auto weight = bits(magnitude(c[3])) + x_den + z_den;
        if (std::max({left, right, constant}) + 2 > capacity || (include_denominator && weight > capacity))
            return false;
        const auto common = signed_product(xd, zd);
        numerator =
            multiply(signed_product(c[0], xn), zd) + multiply(signed_product(c[1], zn), xd) + multiply(common, c[2]);
        if (include_denominator)
            denominator = multiply(common, c[3]);
        return true;
    }

    static int sign(int128 value) noexcept { return value.bits ? (value.negative() ? -1 : 1) : 0; }

    static exact_status reduce(int128 numerator, int128 denominator, exact_value& value) noexcept {
        value = {};
        if (!denominator.bits)
            return exact_status::zero_denominator;
        if (!numerator.bits)
            return exact_status::ok;

        auto n = numerator.absolute(), d = denominator.absolute();
        const auto shift = std::min(trailing_zeros(n), trailing_zeros(d));
        n = n >> shift;
        d = d >> shift;
        if (d != uint128::from(1)) {
            const auto common = gcd(n, d);
            if (common != uint128::from(1)) {
                n = divide(n, common).quotient;
                d = divide(d, common).quotient;
            }
        }
        return exact_value::bounded(n, d, numerator.negative() != denominator.negative(), value);
    }

  private:
    static constexpr int capacity = 126;
    static constexpr int coordinate_bits = 62;

    struct axis {
        std::int64_t b, c, p;
        int bits;
    };

    struct heights {
        std::array<std::int64_t, 3> scale;
        std::uint64_t denominator;
        int bits;
    };

    static constexpr int bits(std::uint64_t value) noexcept { return static_cast<int>(std::bit_width(value)); }

    static constexpr int trailing_zeros(uint128 value) noexcept {
        return value.low == 0 ? 64 + std::countr_zero(value.high) : std::countr_zero(value.low);
    }

    static bool differences(const std::array<exact_value, 4>& values, axis& out) noexcept {
        std::array<int, 4> exponent{};
        int common = 0;
        for (std::size_t i = 0; i < values.size(); ++i) {
            const auto denominator = static_cast<std::uint64_t>(values[i].denominator());
            if (!std::has_single_bit(denominator))
                return false;
            exponent[i] = std::countr_zero(denominator);
            common = std::max(common, exponent[i]);
        }
        std::array<std::int64_t, 4> scaled{};
        for (std::size_t i = 0; i < values.size(); ++i) {
            const auto absolute = magnitude(values[i].numerator());
            const auto shift = common - exponent[i];
            if (absolute != 0 && bits(absolute) + shift > coordinate_bits)
                return false;
            const auto scaled_abs = static_cast<std::int64_t>(absolute << static_cast<unsigned>(shift));
            scaled[i] = values[i].sign() < 0 ? -scaled_abs : scaled_abs;
        }
        out.b = scaled[1] - scaled[0];
        out.c = scaled[2] - scaled[0];
        out.p = scaled[3] - scaled[0];
        out.bits = std::max({bits(magnitude(out.b)), bits(magnitude(out.c)), bits(magnitude(out.p))});
        return true;
    }

    static bool height_scale(const std::array<exact_value, 3>& values, std::uint64_t unit_denominator,
                             heights& result) noexcept {
        const auto a = values[0].denominator(), b = values[1].denominator(), c = values[2].denominator();
        result.denominator = a == b && b == c ? static_cast<std::uint64_t>(a) : unit_denominator;
        if (result.denominator == 0 || result.denominator > INT64_MAX)
            return false;
        result.bits = 0;
        for (std::size_t i = 0; i < values.size(); ++i) {
            const auto d = static_cast<std::uint64_t>(values[i].denominator());
            if (result.denominator % d != 0)
                return false;
            const auto scale = result.denominator / d;
            result.scale[i] = static_cast<std::int64_t>(scale);
            result.bits = std::max(result.bits, bits(magnitude(values[i].numerator())) + bits(scale - 1));
        }
        return result.bits <= coordinate_bits;
    }

    static int128 cross(std::int64_t ax, std::int64_t az, std::int64_t bx, std::int64_t bz) noexcept {
        return signed_product(ax, bz) - signed_product(az, bx);
    }

    static int128 multiply(int128 a, std::int64_t b) noexcept {
        const auto n = a.absolute();
        const auto m = magnitude(b);
        auto result = product(n.low, m);
        result.high += n.high * m;
        return int128{a.negative() != (b < 0) ? -result : result};
    }
};

} // namespace khaoz::worlddata::map
