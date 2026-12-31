#include "worlddata/tiles/whole_number.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <limits>
#include <ostream>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata::tiles;

std::int32_t saturated(float value) {
    if (std::isnan(value))
        return 0;
    const double wide = value;
    return wide > std::numeric_limits<std::int32_t>::max()   ? std::numeric_limits<std::int32_t>::max()
           : wide < std::numeric_limits<std::int32_t>::min() ? std::numeric_limits<std::int32_t>::min()
                                                             : static_cast<std::int32_t>(value);
}

void compare_rounding(float value) {
    const std::array expected{saturated(std::floor(value)), saturated(std::ceil(value)),
                              saturated(std::nearbyint(value)), saturated(std::trunc(value))};
    const std::array actual{floor_i32(value), ceil_i32(value), nearest_i32(value), truncate_i32(value)};
    if (actual != expected) {
        CAPTURE(std::bit_cast<std::uint32_t>(value));
        REQUIRE(actual[0] == expected[0]);
        REQUIRE(actual[1] == expected[1]);
        REQUIRE(actual[2] == expected[2]);
        REQUIRE(actual[3] == expected[3]);
    }
}

} // namespace

TEST_SUITE("tiles_whole_number") {
    TEST_CASE("WholeNumberConversionsMatchTheSaturatedLibraryResults") {
        const khaoz::fp::FpScope scope;
        constexpr float infinity = std::numeric_limits<float>::infinity();
        constexpr float subnormal = std::numeric_limits<float>::denorm_min();
        constexpr float nan = std::numeric_limits<float>::quiet_NaN();
        for (const float boundary : {0.0F, 0.5F, 1.5F, 2.5F, 0x1p23F, 0x1p24F, 0x1p31F}) {
            for (const float value : {boundary, -boundary}) {
                compare_rounding(std::nextafter(value, -infinity));
                compare_rounding(value);
                compare_rounding(std::nextafter(value, infinity));
            }
        }
        for (const float value : {subnormal, -subnormal, infinity, -infinity, nan, -nan})
            compare_rounding(value);
        constexpr std::uint64_t stride = 4093;
        for (std::uint64_t bits = 0; bits <= std::numeric_limits<std::uint32_t>::max(); bits += stride)
            compare_rounding(std::bit_cast<float>(static_cast<std::uint32_t>(bits)));
    }
}
