#include "exact_affine.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {

namespace {

wide_integer common_denominator(std::span<const exact_value> values) noexcept {
    auto result = wide_integer{1};
    for (const auto& value : values) {
        const auto d = wide_integer{value.denominator()};
        result = wide_integer::divide_exact(result, wide_integer::gcd(result, d)) * d;
    }
    return result;
}

wide_integer scale(exact_value value, const wide_integer& denominator) noexcept {
    return wide_integer{value.numerator()} * wide_integer::divide_exact(denominator, wide_integer{value.denominator()});
}

} // namespace

exact_status exact_affine::edge(exact_xz a, exact_xz b, std::span<std::byte> storage, exact_affine& out) noexcept {
    const auto common = common_denominator(std::array{a.x, a.z, b.x, b.z});
    const auto ax = scale(a.x, common), az = scale(a.z, common);
    const auto dx = scale(b.x, common) - ax, dz = scale(b.z, common) - az;
    return make({-dz * common, dx * common, dz * ax - dx * az, wide_integer{1}}, storage, out);
}

exact_status exact_affine::plane(const std::array<exact_point, 3>& triangle, std::span<std::byte> storage,
                                 exact_affine& out) noexcept {
    const auto& [a, b, c] = triangle;
    const auto common = common_denominator(std::array{a.x, a.y, a.z, b.x, b.y, b.z, c.x, c.y, c.z});
    const auto ax = scale(a.x, common), ay = scale(a.y, common), az = scale(a.z, common);
    const auto bx = scale(b.x, common) - ax, by = scale(b.y, common) - ay, bz = scale(b.z, common) - az;
    const auto cx = scale(c.x, common) - ax, cy = scale(c.y, common) - ay, cz = scale(c.z, common) - az;
    const auto nx = by * cz - bz * cy, ny = bz * cx - bx * cz, nz = bx * cy - by * cx;
    return make({-nx * common, -nz * common, nx * ax + ny * ay + nz * az, ny * common}, storage, out);
}

predicate_sign exact_affine::orientation(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c) noexcept {
    const auto ax = exact_interval::point(scope, a.x).negate(), az = exact_interval::point(scope, a.z).negate();
    const auto bx = exact_interval::point(scope, b.x).add(scope, ax),
               bz = exact_interval::point(scope, b.z).add(scope, az);
    const auto cx = exact_interval::point(scope, c.x).add(scope, ax),
               cz = exact_interval::point(scope, c.z).add(scope, az);
    const auto determinant = bx.multiply(scope, cz).add(scope, bz.multiply(scope, cx).negate());
    if (const auto filtered = determinant.strict_sign(); filtered != 0)
        return {filtered, false};
    constexpr std::array<std::array<std::size_t, 2>, 6> terms{{{0, 3}, {2, 5}, {4, 1}, {1, 2}, {3, 4}, {5, 0}}};
    const std::array values{a.x, a.z, b.x, b.z, c.x, c.z};
    wide_integer total;
    for (std::size_t t = 0; t < terms.size(); ++t) {
        auto term = wide_integer{t < 3 ? 1 : -1};
        for (std::size_t i = 0; i < values.size(); ++i)
            term = term *
                   wide_integer{i == terms[t][0] || i == terms[t][1] ? values[i].numerator() : values[i].denominator()};
        total += term;
    }
    return {total.sign(), true};
}

} // namespace khaoz::worlddata::map
