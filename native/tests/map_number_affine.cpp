#include "map_number_cases.hpp"

#include <doctest/doctest.h>

namespace map_number_tests {
namespace {

void write(const wide_integer& value, std::span<std::int64_t> out) {
    out[0] = value.sign();
    std::array<std::byte, wide_integer::storage_bytes> bytes;
    const auto count = static_cast<std::size_t>((value.bit_length() + 7) / 8);
    value.write(std::span(bytes).first(count));
    for (std::size_t i = 0; i < count; ++i) {
        auto& word = out[1 + i / 8];
        word = std::bit_cast<std::int64_t>(std::bit_cast<std::uint64_t>(word) |
                                           (std::to_integer<std::uint64_t>(bytes[i]) << ((i % 8) * 8)));
    }
}

std::array<exact_point, 3> triangle(const inputs& in) {
    exact_value one, two;
    exact_value::make(1, 1, one);
    exact_value::make(2, 1, two);
    const exact_point a{{}, in.first(), {}}, b{one, in.second(), {}}, c{{}, in.third(), two};
    switch (in.step % 8) {
    case 1:
        return {a, c, b};
    case 2:
        return {exact_point{}, {one, one, {}}, {two, {}, {}}};
    case 3:
        return {exact_point{}, {one, one, one}, {two, two, two}};
    default:
        return {a, b, c};
    }
}

exact_status coefficients(const inputs& in, std::span<std::byte> storage, exact_affine& affine) {
    if (in.step % 8 == 0)
        return exact_affine::make({wide_integer{}, wide_integer{}, wide_integer{in.c}, wide_integer{in.dc}}, storage,
                                  affine);
    auto scale = wide_integer{1};
    scale.shift_left(in.step % 141);
    return exact_affine::make({wide_integer{in.a} * scale, wide_integer{in.b} * (scale + wide_integer{1}),
                               wide_integer{in.c}, wide_integer{in.dc} * scale},
                              storage, affine);
}

} // namespace

bool evaluate_affine(const khaoz::fp::FpScope& scope, std::string_view op, const inputs& in,
                     std::span<std::int64_t> out) {
    if (op != "orientation" && op != "edge" && op != "plane" && op != "sign" && op != "try-value" &&
        op != "value-double")
        return false;
    const auto a = in.first(), b = in.second(), c = in.third();
    exact_value one, near;
    exact_value::make(1, 1, one);
    exact_value::make(a.numerator() == INT64_MAX ? a.numerator() - 1 : a.numerator() + 1, a.denominator(), near);
    const auto start = exact_xz{a, b}, end = exact_xz{a, b == one ? exact_value{} : one};
    const exact_xz point{in.step % 3 == 0 ? a : in.step % 3 == 1 ? near : c, c};
    if (op == "orientation") {
        const auto answer = in.step % 4 == 3 ? exact_affine::orientation(scope, start, {b, c}, {c, a})
                                             : exact_affine::orientation(scope, start, end, point);
        out[1] = answer.exact;
        out[2] = answer.sign;
        return true;
    }
    std::array<std::byte, exact_affine::storage_bytes> storage;
    exact_affine affine;
    exact_status status;
    if (op == "edge")
        status = exact_affine::edge(start, {b, c}, storage, affine);
    else if (op == "plane")
        status = exact_affine::plane(triangle(in), storage, affine);
    else if (op == "sign" && in.step % 4 != 3)
        status = exact_affine::edge(start, end, storage, affine);
    else
        status = coefficients(in, storage, affine);
    if (status != exact_status::ok) {
        out[0] = static_cast<std::int64_t>(status);
        return true;
    }
    if (op == "edge" || op == "plane") {
        out[2] = affine.direction();
        for (std::size_t i = 0; i < 4; ++i)
            write(affine.coefficient(i), out.subspan(3 + i * 31, 31));
        out[127] = affine.coefficient(0).compare(affine.coefficient(1));
    } else if (op == "sign") {
        const auto answer = affine.sign(scope, point);
        CHECK(affine.side(scope, point) == answer.sign);
        out[1] = answer.exact;
        out[2] = answer.sign;
    } else if (op == "try-value") {
        exact_value result;
        out[0] = static_cast<std::int64_t>(affine.try_value(point, result));
        if (out[0] == 0) {
            out[2] = result.numerator();
            out[3] = result.denominator();
        }
    } else {
        out[2] = std::bit_cast<std::int64_t>(affine.value_double(scope, point));
    }
    return true;
}

bool evaluate_wide(const khaoz::fp::FpScope& scope, std::string_view op, const inputs& in,
                   std::span<std::int64_t> out) {
    constexpr std::array shifts{0, 1, 31, 32, 63, 64, 65, 989, 1013, 1901, 1950};
    auto a = wide_integer{in.a}, b = wide_integer{in.b};
    a.shift_left(shifts[static_cast<std::size_t>(in.step) % shifts.size()]);
    b.shift_left(in.step % 71);
    wide_integer result;
    if (op == "wide-add")
        result = a + b;
    else if (op == "wide-multiply")
        result = a * b;
    else if (op == "wide-inspect") {
        out[2] = a.bit_length();
        out[3] = a.trailing_zeros();
        out[4] = a.try_int64(out[5]);
        out[6] = std::bit_cast<std::int64_t>(a.to_double(scope));
        out[7] = a.compare_magnitude(b);
        a.shift_right(in.step % 129);
        result = a;
    } else if (op == "wide-capacity") {
        result = wide_integer{1};
        result.shift_left(wide_integer::predicate_bits - 1);
    } else {
        return false;
    }
    write(result, out.subspan(8));
    return true;
}

} // namespace map_number_tests
