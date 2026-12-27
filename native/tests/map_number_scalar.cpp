#include "map_number_cases.hpp"

#include <doctest/doctest.h>

#include <ostream>

namespace map_number_tests {
namespace {

void write(exact_value value, std::span<std::int64_t> out) {
    out[2] = value.numerator();
    out[3] = value.denominator();
}

void write128(uint128 value, std::span<std::int64_t> out) {
    out[0] = std::bit_cast<std::int64_t>(value.low);
    out[1] = std::bit_cast<std::int64_t>(value.high);
}

void portable(const inputs& in, std::span<std::int64_t> out) {
    const auto a = static_cast<std::uint64_t>(in.a), b = static_cast<std::uint64_t>(in.b);
    const auto p = portable_product(a, b);
    const auto dividend = uint128{static_cast<std::uint64_t>(in.c), a};
    const auto divisor = in.step % 2 == 0 ? uint128::from(b | 1U) : uint128{static_cast<std::uint64_t>(in.da), b};
    const auto [q, r] = portable_divide(dividend, divisor);
    const auto g = gcd(p, divisor);
    write128(p, out.subspan(2));
    write128(q, out.subspan(4));
    write128(r, out.subspan(6));
    write128(g, out.subspan(8));
    write128(dividend << (in.step % 129), out.subspan(10));
    write128(dividend >> (in.step % 129), out.subspan(12));
}

int order(std::strong_ordering ordering) noexcept { return (ordering > 0) - (ordering < 0); }

} // namespace

void evaluate(const khaoz::fp::FpScope& scope, std::string_view op, const inputs& in, std::span<std::int64_t> out) {
    if (op.starts_with("wide-")) {
        REQUIRE(evaluate_wide(scope, op, in, out));
        return;
    }
    if (evaluate_affine(scope, op, in, out))
        return;

    const auto a = in.first(), b = in.second();
    auto status = exact_status::ok;
    exact_value value;
    if (op == "make")
        status = exact_value::make(in.a, in.raw_denominator(), value);
    else if (op == "add" || op == "coord-add")
        status = a.add(b, value);
    else if (op == "subtract" || op == "coord-subtract")
        status = a.subtract(b, value);
    else if (op == "multiply")
        status = a.multiply(b, value);
    else if (op == "divide")
        status = a.divide_by(b, value);
    else if (op == "negate")
        status = a.negate(value);
    else if (op == "single" || op == "coord-single")
        status = exact_value::from_single(std::bit_cast<float>(in.bits), value);
    else if (op == "coord-rational")
        status = exact_value::rational_product(in.a, in.b, signed_product(in.raw_denominator(), in.db), value);
    else if (op == "coord-divide")
        status = a.divide_by_positive(in.divisor(), value);
    else {
        if (op == "compare")
            out[2] = order(a <=> b);
        else if (op == "floor")
            out[2] = a.floor();
        else if (op == "ceiling")
            out[2] = a.ceiling();
        else if (op == "to-single")
            out[2] = std::bit_cast<std::uint32_t>(a.to_single());
        else if (op == "to-double")
            out[2] = std::bit_cast<std::int64_t>(a.to_double(scope));
        else if (op == "world") {
            exact_value unit;
            exact_value::make(13, 17, unit);
            exact_xz point;
            const auto result = world(unit, in.step % 2 == 0, {in.a, in.b, in.divisor()}, point);
            out[0] = static_cast<std::int64_t>(result);
            if (result == exact_status::ok) {
                write(point.x, out);
                write(point.z, out.subspan(2));
            }
        } else if (op == "point") {
            const exact_point point{a, b, in.third()};
            auto other = point;
            const auto change = [](exact_value& part) {
                if (part.sign() == 0)
                    exact_value::make(1, 1, part);
                else
                    part = {};
            };
            switch (in.step % 4) {
            case 1:
                change(other.x);
                break;
            case 2:
                change(other.y);
                break;
            case 3:
                change(other.z);
                break;
            default:
                break;
            }
            out[2] = point == other;
        } else if (op == "xz-order")
            out[2] = order(exact_xz{a, b} <=> exact_xz{in.third(), in.step % 2 == 0 ? b : a});
        else {
            REQUIRE(op == "portable");
            portable(in, out);
        }
        return;
    }
    out[0] = static_cast<std::int64_t>(status);
    if (status == exact_status::ok)
        write(value, out);
}

} // namespace map_number_tests
