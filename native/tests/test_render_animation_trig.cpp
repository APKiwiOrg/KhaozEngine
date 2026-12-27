#include "render/animation/slerp_trig.hpp"
#include "render_animation_trig_probe.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>

namespace {

using khaoz::render::animation::lanes::processor_has_fused_multiply_add;
using khaoz::render::animation::slerp_trig::arc_cosine_last;
using khaoz::render::animation::slerp_trig::sine_last;
namespace probe = khaoz::render::animation::trig_probe;

void check_trig_bits() {
    constexpr std::array<std::uint32_t, 12> sine_inputs{
        0,           1,           0x007fffffU, 0x00800000U, 0x80000000U,   0x7fc12345U,
        0x3a1285ffU, 0x3fa7832aU, 0x3fc90fdaU, sine_last,   sine_last + 1, 0x7f800000U,
    };
    for (std::size_t offset = 0; offset < sine_inputs.size(); offset += 4) {
        std::array<float, 4> input{};
        for (std::size_t lane = 0; lane < input.size(); ++lane)
            input[lane] = std::bit_cast<float>(sine_inputs[offset + lane]);
        std::array<float, 4> actual{};
        probe::sine(input.data(), actual.data());
        for (std::size_t lane = 0; lane < actual.size(); ++lane) {
            CAPTURE(sine_inputs[offset + lane]);
            std::array<float, 4> repeated{};
            repeated.fill(input[lane]);
            std::array<float, 4> alone{};
            probe::sine(repeated.data(), alone.data());
            const auto bits = std::bit_cast<std::uint32_t>(actual[lane]);
            CHECK(bits == std::bit_cast<std::uint32_t>(alone[0]));
            CHECK(bits == std::bit_cast<std::uint32_t>(cr_sinf(input[lane])));
        }
    }

    constexpr std::array<std::uint32_t, 12> acos_inputs{
        0,           1,           0x80000000U, 0x328885a3U,     0x39826222U,         0x3effffffU,
        0x3f000000U, 0x3f000001U, 0x3f7fffffU, arc_cosine_last, arc_cosine_last + 1, 0x7fc12345U,
    };
    for (const std::uint32_t bits : acos_inputs) {
        CAPTURE(bits);
        const float input = std::bit_cast<float>(bits);
        CHECK(std::bit_cast<std::uint32_t>(probe::arc_cosine(input)) == std::bit_cast<std::uint32_t>(cr_acosf(input)));
    }
}

} // namespace

TEST_SUITE("RenderAnimation") {
    TEST_CASE("SlerpTrigKeepsThePortableBitsAtRoundingAndDomainEdges") {
        if (processor_has_fused_multiply_add())
            check_trig_bits();
    }
}
