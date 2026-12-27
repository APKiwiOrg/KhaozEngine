#include "common/fp_scope.hpp"
#include "worlddata/map/bounded_exact.hpp"
#include "worlddata/map/exact_affine.hpp"
#include "worlddata/map/ground_query.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <limits>
#include <utility>

using namespace khaoz::worlddata::map;

namespace {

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
    for (int i = 0; i < 200000; ++i) {
        const auto x = static_cast<std::int64_t>(next(seed) % 2000001) - 1000000;
        const auto z = static_cast<std::int64_t>(next(seed) % 2000001) - 1000000;
        const auto dx = static_cast<std::int64_t>(next(seed) % 8191) + 1;
        const auto dz = static_cast<std::int64_t>(next(seed) % 8191) + 1;
        const auto a = vertex(x, static_cast<std::int64_t>(next(seed) % 401) - 200, z);
        auto b = vertex(x + dx, static_cast<std::int64_t>(next(seed) % 401) - 200, z);
        auto c = vertex(x, static_cast<std::int64_t>(next(seed) % 401) - 200, z + dz);
        const auto role = (i & 1) == 0 ? surface_role::support_floor : surface_role::ceiling;
        if (role == surface_role::support_floor)
            std::swap(b, c);
        exact_xz point;
        switch (i % 5) {
        case 0:
            point = {a.x, a.z};
            break;
        case 1:
            point = {ratio(2 * x + dx, 2), ratio(2 * z + dz, 2)};
            break;
        case 2:
            point = {ratio(4 * x + dx, 4), ratio(4 * z + dz, 4)};
            break;
        case 3:
            point = {ratio(-4 * x + dx, -4), ratio(4 * z + dz, 4)};
            break;
        default:
            point = {ratio(x + dx), ratio(z)};
            break;
        }
        CAPTURE(i);
        const auto actual = compare_face(scope, a, b, c, point, role);
        REQUIRE(actual.status != bounded_exact::face_status::fallback);
    }
}

TEST_CASE("bounded ground preserves sign and the 126-bit eligibility boundary" * doctest::test_suite("map_ground")) {
    const khaoz::fp::FpScope scope;
    const auto origin = vertex(0, 0, 0);
    const auto edge = vertex(0, 100, std::int64_t{1} << 60U);
    const exact_xz point{ratio(1), ratio(1)};
    const auto last_bounded = vertex(std::int64_t{1} << 59U, 100, 0);
    const auto first_wide = vertex(std::int64_t{1} << 60U, 100, 0);
    CHECK(compare_face(scope, origin, last_bounded, edge, point, surface_role::ceiling).status ==
          bounded_exact::face_status::hit);
    CHECK(compare_face(scope, origin, first_wide, edge, point, surface_role::ceiling).status ==
          bounded_exact::face_status::fallback);
    const auto odd_x = vertex((std::int64_t{1} << 59U) + 1, 100, 0);
    const auto odd_z = vertex(0, 100, (std::int64_t{1} << 59U) + 3);
    CHECK(compare_face(scope, origin, odd_x, odd_z, point, surface_role::ceiling).status ==
          bounded_exact::face_status::not_representable);
    CHECK(compare_face(scope, origin, last_bounded, edge, {ratio(1, 3), ratio(1)}, surface_role::ceiling).status ==
          bounded_exact::face_status::fallback);
}

TEST_CASE("bounded affine sides and values match the filtered and wide roads" * doctest::test_suite("map_numbers")) {
    const khaoz::fp::FpScope scope;
    constexpr std::array boundary_coefficients{std::int64_t{1} << 60U, std::int64_t{}, std::int64_t{}, std::int64_t{1}};
    const auto z = ratio(1, std::int64_t{1} << 14U);
    int128 numerator, denominator;
    CHECK(bounded_exact::affine(boundary_coefficients, {ratio(std::int64_t{1} << 47U), z}, false, numerator,
                                denominator));
    CHECK_FALSE(bounded_exact::affine(boundary_coefficients, {ratio(std::int64_t{1} << 48U), z}, false, numerator,
                                      denominator));

    std::uint64_t seed = 0xf29180651851b716;
    for (int i = 0; i < 200000; ++i) {
        const auto coefficient_bits = (i % 3 == 0) ? 58 : 25;
        const auto coordinate_bits = (i % 3 == 0) ? 45 : 20;
        const auto pick = [&](int width) {
            const auto raw = next(seed);
            if (i % 17 == 0)
                return std::int64_t{};
            const auto magnitude = static_cast<std::int64_t>(raw & ((std::uint64_t{1} << width) - 1));
            return (raw >> 63U) == 0 ? magnitude : -magnitude;
        };
        const std::array coefficients{wide_integer{pick(coefficient_bits)}, wide_integer{pick(coefficient_bits)},
                                      wide_integer{pick(coefficient_bits)}, wide_integer{(i % 2 == 0) ? 5 : -3}};
        std::array<std::byte, exact_affine::storage_bytes> storage{};
        exact_affine affine;
        REQUIRE(exact_affine::make(coefficients, storage, affine) == exact_status::ok);
        const auto x_denominator = std::int64_t{1} << ((i % 5 == 0) ? 24 : 2);
        const auto z_denominator = std::int64_t{1} << ((i % 7 == 0) ? 26 : 3);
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
