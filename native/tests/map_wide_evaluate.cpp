#include "map_wide_cases.hpp"

#include <doctest/doctest.h>

#include <ostream>

namespace map_wide_tests {
namespace {

exact_value bounded(const sample& input) {
    exact_value out;
    REQUIRE(exact_value::make(std::bit_cast<std::int64_t>(input.a.numerator.low),
                              static_cast<std::int64_t>(input.b.denominator.low % 63) + 1, out) == exact_status::ok);
    return out;
}

std::int64_t double_bits(const khaoz::fp::FpScope& scope, const wide_rational& value) {
    const auto bits = std::bit_cast<std::uint64_t>(value.to_double(scope));
    constexpr auto positive_nan = std::uint64_t{0x7ff8000000000000};
    constexpr auto infinity = std::uint64_t{0x7ff0000000000000};
    const bool is_nan = (bits & 0x7fffffffffffffffULL) > infinity;
    if (!is_nan)
        return std::bit_cast<std::int64_t>(bits);
#if defined(__aarch64__) || defined(_M_ARM64)
    CHECK(bits == positive_nan);
#else
    CHECK(bits == 0xfff8000000000000ULL);
#endif
    return static_cast<std::int64_t>(positive_nan);
}

answer point(const sample& input) {
    const auto x = bounded(input);
    exact_value y;
    exact_value::make(input.index + 1, 3, y);
    const auto value = wide_point::from({x, y, {}});
    auto other = value;
    if (input.index % 2 != 0)
        other.y = {};
    CHECK(value.x == wide_rational::from(x));
    CHECK(value.z == wide_rational{});
    CHECK(value.xz() == wide_xz{value.x, value.z});
    return {exact_status::ok, value == other, value.y, {}};
}

} // namespace

answer evaluate(const khaoz::fp::FpScope& scope, std::string_view op, const sample& input, const wide_rational& a,
                const wide_rational& b, workspace& memory) {
    answer out;
    if (op == "make")
        out.value = a;
    else if (op == "add")
        out.status = a.add(b, memory.output(), out.value);
    else if (op == "subtract")
        out.status = a.subtract(b, memory.output(), out.value);
    else if (op == "multiply")
        out.status = a.multiply(b, memory.output(), out.value);
    else if (op == "divide")
        out.status = a.divide_by(b, memory.output(), out.value);
    else if (op == "negate")
        out.value = a.negate();
    else if (op == "abs")
        out.value = a.absolute();
    else if (op == "compare") {
        int order = 0;
        out.status = a.compare(b, memory.scratch, order);
        out.scalar = order;
    } else if (op == "equals")
        out.scalar = a == b;
    else if (op == "min")
        out.status = a.minimum(b, memory.scratch, out.value);
    else if (op == "max")
        out.status = a.maximum(b, memory.scratch, out.value);
    else if (op == "sign")
        out.scalar = a.sign();
    else if (op == "narrow") {
        exact_value narrowed;
        out.status = a.try_narrow(narrowed);
        out.value = wide_rational::from(narrowed);
    } else if (op == "to-double")
        out.scalar = double_bits(scope, a);
    else if (op == "from-bounded")
        out.value = wide_rational::from(bounded(input));
    else if (op == "from-long")
        out.value = wide_rational::from(std::bit_cast<std::int64_t>(input.a.numerator.low));
    else if (op == "from-double" || op == "double-roundtrip") {
        wide_rational result;
        out.status = wide_rational::from_double(std::bit_cast<double>(input.binary64), memory.output(), result);
        if (op == "from-double")
            out.value = result;
        else if (out.status == exact_status::ok)
            out.scalar = double_bits(scope, result);
    } else if (op == "xz-order") {
        int order = 0;
        out.status = wide_xz{a, b}.compare({b, input.index % 2 == 0 ? b : a}, memory.scratch, order);
        out.scalar = order;
    } else if (op == "xz-narrow") {
        exact_xz narrowed;
        out.status = wide_xz{a, b}.try_narrow(narrowed);
        out.value = wide_rational::from(narrowed.x);
        out.second = wide_rational::from(narrowed.z);
    } else {
        REQUIRE(op == "point");
        return point(input);
    }
    return out;
}

} // namespace map_wide_tests
