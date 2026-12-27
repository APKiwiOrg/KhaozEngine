#pragma once

#include "worlddata/map/wide_rational.hpp"

#include <array>
#include <string>
#include <string_view>
#include <vector>

namespace map_wide_tests {

using namespace khaoz::worlddata::map;

struct source_part {
    int bit;
    std::uint64_t low;
    int extra_bit{-1};
    bool below_power{};
};

struct source_fraction {
    int sign;
    source_part numerator;
    source_part denominator;
};

struct sample {
    source_fraction a;
    source_fraction b;
    std::uint64_t binary64;
    int index;
};

struct answer {
    exact_status status{};
    std::int64_t scalar{};
    wide_rational value;
    wide_rational second;

    void write(std::vector<std::byte>& bytes) const;
    std::string describe() const;
};

struct workspace {
    std::array<std::uint64_t, 4096> scratch;
    std::array<std::uint64_t, 512> a_storage;
    std::array<std::uint64_t, 512> b_storage;
    std::array<std::uint64_t, 512> results;

    wide_rational_storage output() noexcept { return {results, scratch}; }
};

sample generate(std::string_view kind, std::uint64_t seed, int index);
wide_rational read(source_fraction value, wide_rational_storage storage);
answer evaluate(const khaoz::fp::FpScope& scope, std::string_view op, const sample& input, const wide_rational& a,
                const wide_rational& b, workspace& memory);
std::string describe(const wide_rational& value);

} // namespace map_wide_tests
