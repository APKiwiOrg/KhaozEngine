#pragma once

#include "worlddata/map/exact_affine.hpp"

#include <string_view>

namespace map_number_tests {

using namespace khaoz::worlddata::map;

struct number_fixture {
    const khaoz::fp::FpScope scope;
};

struct inputs {
    std::int64_t a;
    std::int64_t da;
    std::int64_t b;
    std::int64_t db;
    std::int64_t c;
    std::int64_t dc;
    std::uint32_t bits;
    int step;

    int divisor() const noexcept { return step % 67 - 2; }
    std::int64_t raw_denominator() const noexcept;
    exact_value first() const noexcept;
    exact_value second() const noexcept;
    exact_value third() const noexcept;
};

inputs generate(std::string_view kind, std::uint64_t seed, int index);
int width(std::string_view op) noexcept;
void evaluate(const khaoz::fp::FpScope& scope, std::string_view op, const inputs& in, std::span<std::int64_t> out);
bool evaluate_affine(const khaoz::fp::FpScope& scope, std::string_view op, const inputs& in,
                     std::span<std::int64_t> out);
bool evaluate_wide(const khaoz::fp::FpScope& scope, std::string_view op, const inputs& in, std::span<std::int64_t> out);

} // namespace map_number_tests
