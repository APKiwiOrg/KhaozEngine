#include "exact_affine.hpp"

#include "bounded_exact.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <cstdlib>

namespace khaoz::worlddata::map {

exact_status exact_affine::make(const std::array<wide_integer, 4>& coefficients, std::span<std::byte> storage,
                                exact_affine& out) noexcept {
    out = {};
    if (coefficients[3].sign() == 0)
        return exact_status::zero_denominator;
    const auto negative = coefficients[3].sign() < 0;
    wide_integer common;
    for (const auto& value : coefficients)
        common = wide_integer::gcd(common, value);
    exact_affine prepared;
    std::size_t used = 0;
    for (std::size_t i = 0; i < coefficients.size(); ++i) {
        const auto oriented = negative ? -coefficients[i] : coefficients[i];
        const auto value = wide_integer::divide_exact(oriented, common);
        if (value.bit_length() > wide_integer::coefficient_bits)
            return exact_status::overflow;
        auto& token = prepared.coefficients_[i];
        token.sign = value.sign();
        if (value.try_int64(token.inline_value))
            continue;
        const auto bytes = static_cast<std::size_t>((value.bit_length() + 7) / 8);
        if (bytes > storage.size() - used)
            return exact_status::capacity;
        value.write(storage.subspan(used, bytes));
        token.offset = static_cast<std::uint16_t>(used);
        token.length = static_cast<std::uint16_t>(bytes);
        used += bytes;
    }
    prepared.storage_ = storage.first(used);
    out = prepared;
    return exact_status::ok;
}

wide_integer exact_affine::coefficient(std::size_t index) const noexcept {
    if (index >= coefficients_.size())
        std::abort();
    return coefficients_[index].load(storage_);
}

int exact_affine::direction() const noexcept {
    return coefficients_[0].sign != 0 ? coefficients_[0].sign : coefficients_[1].sign;
}

std::optional<exact_value> exact_affine::constant() const noexcept {
    if (direction() != 0 || coefficients_[2].length != 0 || coefficients_[3].length != 0)
        return std::nullopt;
    exact_value result;
    exact_value::make(coefficients_[2].inline_value, coefficients_[3].inline_value, result);
    return result;
}

int exact_affine::filter(const fp::FpScope& scope, exact_xz point) const noexcept {
    const auto x = coefficients_[0].interval(scope, storage_).multiply(scope, exact_interval::point(scope, point.x));
    const auto z = coefficients_[1].interval(scope, storage_).multiply(scope, exact_interval::point(scope, point.z));
    return x.add(scope, z).add(scope, coefficients_[2].interval(scope, storage_)).strict_sign();
}

wide_integer exact_affine::evaluate_numerator(exact_xz point, const wide_integer& denominator) const noexcept {
    const auto x = coefficient(0) * wide_integer{point.x.numerator()} * wide_integer{point.z.denominator()};
    const auto z = coefficient(1) * wide_integer{point.z.numerator()} * wide_integer{point.x.denominator()};
    return x + z + coefficient(2) * denominator;
}

bool exact_affine::bounded_value(exact_xz point, bool with_denominator, int128& numerator,
                                 int128& denominator) const noexcept {
    if (!std::all_of(coefficients_.begin(), coefficients_.end(), [](const auto& token) { return token.length == 0; }))
        return false;
    const std::array values{coefficients_[0].inline_value, coefficients_[1].inline_value, coefficients_[2].inline_value,
                            coefficients_[3].inline_value};
    return bounded_exact::affine(values, point, with_denominator, numerator, denominator);
}

int exact_affine::side(const fp::FpScope& scope, exact_xz point) const noexcept {
    int128 numerator, denominator;
    if (bounded_value(point, false, numerator, denominator))
        return bounded_exact::sign(numerator);
    return sign(scope, point).sign;
}

predicate_sign exact_affine::sign(const fp::FpScope& scope, exact_xz point) const noexcept {
    if (const auto filtered = filter(scope, point); filtered != 0)
        return {filtered, false};
    const auto denominator = wide_integer{point.x.denominator()} * wide_integer{point.z.denominator()};
    return {evaluate_numerator(point, denominator).sign(), true};
}

exact_status exact_affine::try_value(exact_xz point, exact_value& out) const noexcept {
    if (const auto value = constant()) {
        out = *value;
        return exact_status::ok;
    }
    int128 numerator, divisor;
    if (bounded_value(point, true, numerator, divisor))
        return bounded_exact::reduce(numerator, divisor, out);
    const auto denominator = wide_integer{point.x.denominator()} * wide_integer{point.z.denominator()};
    const auto n = evaluate_numerator(point, denominator);
    const auto d = coefficient(3) * denominator;
    std::int64_t small_n = 0, small_d = 0;
    if (n.try_int64(small_n) && d.try_int64(small_d))
        return exact_value::make(small_n, small_d, out);
    out = {};
    if (n.sign() == 0)
        return exact_status::ok;
    const auto common = wide_integer::gcd(n, d);
    if (n.bit_length() - common.bit_length() > 63 || d.bit_length() - common.bit_length() > 63 ||
        !wide_integer::divide_exact(n, common).try_int64(small_n) ||
        !wide_integer::divide_exact(d, common).try_int64(small_d))
        return exact_status::overflow;
    return exact_value::make(small_n, small_d, out);
}

double exact_affine::value_double(const fp::FpScope& scope, exact_xz point) const noexcept {
    const auto denominator = wide_integer{point.x.denominator()} * wide_integer{point.z.denominator()};
    const auto n = evaluate_numerator(point, denominator);
    if (n.sign() == 0)
        return 0;
    const auto d = coefficient(3) * denominator;
    const auto common = wide_integer::gcd(n, d);
    return wide_integer::divide_exact(n, common).to_double(scope) /
           wide_integer::divide_exact(d, common).to_double(scope);
}

} // namespace khaoz::worlddata::map
