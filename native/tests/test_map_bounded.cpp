#include "common/fp_scope.hpp"
#include "worlddata/map/bounded_exact.hpp"
#include "worlddata/map/exact_affine.hpp"
#include "worlddata/map/ground_query.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <limits>
#include <utility>

using namespace khaoz::worlddata::map;

namespace {

constexpr std::int64_t power_of_two(int exponent) {
    return static_cast<std::int64_t>(std::uint64_t{1} << static_cast<unsigned>(exponent));
}

exact_value ratio(std::int64_t numerator, std::int64_t denominator = 1) {
    exact_value value;
    REQUIRE(exact_value::make(numerator, denominator, value) == exact_status::ok);
    return value;
}

exact_point vertex(std::int64_t x, std::int64_t y, std::int64_t z) { return {ratio(x), ratio(y, 100), ratio(z)}; }

std::uint64_t next(std::uint64_t& state) noexcept {
    state ^= state >> 12U;
    state ^= state << 25U;
    state ^= state >> 27U;
    return state * 2685821657736338717ULL;
}

struct ground_sample {
    std::array<exact_point, 3> corners;
    exact_xz point;
    surface_role role;
};

ground_sample sample_ground(int i, std::uint64_t& seed) {
    struct band {
        int first_coordinate_bit, coordinate_range, point_bits, first_height_bit, height_range;
        bool different_height_scales;
    };
    constexpr std::array bands{
        band{2, 28, 12, 1, 12, false},  band{1, 20, 40, 1, 14, false}, band{48, 13, 40, 28, 33, false},
        band{13, 22, 24, 42, 19, true}, band{4, 30, 30, 1, 15, false},
    };
    const auto& band = bands[static_cast<std::size_t>(i) % bands.size()];
    const auto sample_int = [&](int range) { return static_cast<int>(next(seed) % static_cast<std::uint64_t>(range)); };
    const auto signed_bits = [&](int width) {
        const auto raw = next(seed);
        const auto value = static_cast<std::int64_t>(raw & ((std::uint64_t{1} << static_cast<unsigned>(width)) - 1));
        return (raw >> 63U) == 0 ? value : -value;
    };
    const auto positive_bits = [&](int width) {
        return static_cast<std::int64_t>((next(seed) & ((std::uint64_t{1} << static_cast<unsigned>(width)) - 1)) + 1);
    };
    const auto x_width = band.first_coordinate_bit + sample_int(band.coordinate_range);
    const auto z_width = band.first_coordinate_bit + sample_int(band.coordinate_range);
    const auto x = signed_bits(x_width), z = signed_bits(z_width);
    const auto dx = positive_bits(x_width), dz = positive_bits(z_width);
    const auto skew = signed_bits(x_width) / 4;
    const auto max_point_bits = std::min(band.point_bits, std::max(0, 59 - std::max(x_width, z_width)));
    const auto exponent = i % 7 == 0 ? max_point_bits : sample_int(max_point_bits + 1);
    const auto denominator = power_of_two(exponent);
    const auto select = [&](std::int64_t size) {
        return static_cast<std::int64_t>(next(seed) % static_cast<std::uint64_t>(size));
    };
    auto u = select(denominator + 1), v = select(denominator - u + 1);
    switch (i % 11) {
    case 0:
        u = 0;
        v = 0;
        break;
    case 1:
        v = denominator - u;
        break;
    case 2:
        u = -1;
        v = select(denominator + 1);
        break;
    case 3:
        u = denominator + 1 + select(denominator);
        v = select(denominator + 1);
        break;
    case 4:
        u = 1;
        v = select(denominator);
        break;
    default:
        break;
    }
    const auto height = [&](std::size_t corner) {
        constexpr std::array<std::int64_t, 3> different{3, 7, 25};
        const auto value = signed_bits(band.first_height_bit + sample_int(band.height_range));
        const auto scale = band.different_height_scales ? different[corner] : (i % 6 == 0 ? 1 : 100);
        return ratio(value, i % 13 == 0 ? -scale : scale);
    };
    const auto projected_dz = i % 10 == 4 ? 0 : dz;
    std::array corners{
        exact_point{ratio(x), height(0), ratio(z)},
        exact_point{ratio(x + dx), height(1), ratio(z)},
        exact_point{ratio(x + skew), height(2), ratio(z + projected_dz)},
    };
    std::rotate(corners.begin(), corners.begin() + sample_int(3), corners.end());
    const auto role = i % 2 == 0 ? surface_role::support_floor : surface_role::ceiling;
    if (role == surface_role::support_floor)
        std::swap(corners[1], corners[2]);
    return {corners,
            {ratio(x * denominator + dx * u + skew * v, denominator),
             ratio(z * denominator + projected_dz * v, denominator)},
            role};
}

bounded_exact::face_result compare_face(const khaoz::fp::FpScope& scope, const exact_point& a, const exact_point& b,
                                        const exact_point& c, exact_xz point, surface_role role) {
    const auto expected = ground_face_reference(scope, a, b, c, point, role);
    const auto actual = bounded_exact::face(a, b, c, point, role == surface_role::ceiling ? -1 : 1, 100);
    if (actual.status != bounded_exact::face_status::fallback) {
        if (expected.status == answer_status::hit) {
            CHECK(actual.status == bounded_exact::face_status::hit);
            CHECK(actual.height == expected.height);
        } else if (expected.status == answer_status::none) {
            CHECK(actual.status == bounded_exact::face_status::outside);
        } else {
            CHECK(actual.status == bounded_exact::face_status::not_representable);
        }
    }
    return actual;
}

exact_status wide_affine_value(const exact_affine& affine, exact_xz point, exact_value& out) noexcept {
    const auto a = affine.coefficient(0);
    const auto b = affine.coefficient(1);
    const auto c = affine.coefficient(2);
    const auto d = affine.coefficient(3);
    const auto dx = wide_integer{point.x.denominator()};
    const auto dz = wide_integer{point.z.denominator()};
    const auto common_denominator = dx * dz;
    const auto numerator = (a * wide_integer{point.x.numerator()}) * dz + (b * wide_integer{point.z.numerator()}) * dx +
                           c * common_denominator;
    const auto denominator = d * common_denominator;
    out = {};
    if (numerator.sign() == 0)
        return exact_status::ok;
    const auto common = wide_integer::gcd(numerator, denominator);
    std::int64_t n = 0, result_d = 0;
    if (!wide_integer::divide_exact(numerator, common).try_int64(n) ||
        !wide_integer::divide_exact(denominator, common).try_int64(result_d))
        return exact_status::overflow;
    return exact_value::make(n, result_d, out);
}

} // namespace

TEST_CASE("bounded ground retains the exact answer on both roads" * doctest::test_suite("map_ground")) {
    const khaoz::fp::FpScope scope;
    std::uint64_t seed = 0x6e4dbeef94750827;
    constexpr int cases = 200000;
    int bounded = 0;
    for (int i = 0; i < cases; ++i) {
        const auto sample = sample_ground(i, seed);
        CAPTURE(i);
        const auto& [a, b, c] = sample.corners;
        const auto result = compare_face(scope, a, b, c, sample.point, sample.role);
        if (result.status != bounded_exact::face_status::fallback)
            ++bounded;
    }
    MESSAGE("bounded ground rows ", bounded, ", wide ground rows ", cases - bounded);
    CHECK(bounded >= cases / 5);
    CHECK(cases - bounded >= cases / 5);
}

TEST_CASE("bounded ground preserves sign and the 126-bit eligibility boundary" * doctest::test_suite("map_ground")) {
    const khaoz::fp::FpScope scope;
    const auto origin = vertex(0, 0, 0);
    const auto edge = vertex(0, 100, power_of_two(60));
    const exact_xz point{ratio(1), ratio(1)};
    const auto last_bounded = vertex(power_of_two(59), 100, 0);
    const auto first_wide = vertex(power_of_two(60), 100, 0);
    REQUIRE(compare_face(scope, origin, last_bounded, edge, point, surface_role::ceiling).status ==
            bounded_exact::face_status::hit);
    CHECK(compare_face(scope, origin, first_wide, edge, point, surface_role::ceiling).status ==
          bounded_exact::face_status::fallback);
    const auto odd_x = vertex((power_of_two(59)) + 1, 100, 0);
    const auto odd_z = vertex(0, 100, (power_of_two(59)) + 3);
    REQUIRE(compare_face(scope, origin, odd_x, odd_z, point, surface_role::ceiling).status ==
            bounded_exact::face_status::not_representable);
    CHECK(compare_face(scope, origin, last_bounded, edge, {ratio(1, 3), ratio(1)}, surface_role::ceiling).status ==
          bounded_exact::face_status::fallback);
}

TEST_CASE("bounded affine sides and values match the filtered and wide roads" * doctest::test_suite("map_numbers")) {
    const khaoz::fp::FpScope scope;
    constexpr std::array boundary_coefficients{power_of_two(60), std::int64_t{}, std::int64_t{}, std::int64_t{1}};
    const auto z = ratio(1, power_of_two(14));
    int128 numerator, denominator;
    CHECK(bounded_exact::affine(boundary_coefficients, {ratio(power_of_two(47)), z}, false, numerator, denominator));
    CHECK_FALSE(
        bounded_exact::affine(boundary_coefficients, {ratio(power_of_two(48)), z}, false, numerator, denominator));

    std::uint64_t seed = 0xf29180651851b716;
    for (int i = 0; i < 200000; ++i) {
        const auto coefficient_bits = (i % 3 == 0) ? 58 : 25;
        const auto coordinate_bits = (i % 3 == 0) ? 45 : 20;
        const auto pick = [&](int width) {
            const auto raw = next(seed);
            if (i % 17 == 0)
                return std::int64_t{};
            const auto magnitude =
                static_cast<std::int64_t>(raw & ((std::uint64_t{1} << static_cast<unsigned>(width)) - 1));
            return (raw >> 63U) == 0 ? magnitude : -magnitude;
        };
        const std::array coefficients{wide_integer{pick(coefficient_bits)}, wide_integer{pick(coefficient_bits)},
                                      wide_integer{pick(coefficient_bits)}, wide_integer{(i % 2 == 0) ? 5 : -3}};
        std::array<std::byte, exact_affine::storage_bytes> storage{};
        exact_affine affine;
        REQUIRE(exact_affine::make(coefficients, storage, affine) == exact_status::ok);
        const auto x_denominator = power_of_two(((i % 5 == 0) ? 24 : 2));
        const auto z_denominator = power_of_two(((i % 7 == 0) ? 26 : 3));
        const exact_xz point{ratio(pick(coordinate_bits), x_denominator),
                             ratio(pick(coordinate_bits), (i % 2 == 0) ? z_denominator : -z_denominator)};
        CAPTURE(i);
        CHECK(affine.side(scope, point) == affine.sign(scope, point).sign);
        exact_value expected, actual;
        const auto status = wide_affine_value(affine, point, expected);
        CHECK(affine.try_value(point, actual) == status);
        if (status == exact_status::ok)
            CHECK(actual == expected);
    }
}
