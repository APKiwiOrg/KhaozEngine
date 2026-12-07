#pragma once

#include <doctest/doctest.h>

#include <bit>
#include <cfenv>
#include <cstdint>
#include <limits>

namespace khaoz::test {

class RestoreFpEnvironment {
  public:
    RestoreFpEnvironment() { REQUIRE(std::fegetenv(&original_) == 0); }
    ~RestoreFpEnvironment() { std::fesetenv(&original_); }

    RestoreFpEnvironment(const RestoreFpEnvironment&) = delete;
    RestoreFpEnvironment& operator=(const RestoreFpEnvironment&) = delete;

  private:
    std::fenv_t original_{};
};

struct FpObservation {
    int rounding;
    uint32_t midpoint;
    uint32_t subnormal_output;
    uint32_t subnormal_input;
};

inline FpObservation observe_fp() noexcept {
    const volatile float one = 1.0f;
    const volatile float half_ulp = 0x1p-24f;
    const volatile float minimum_normal = std::numeric_limits<float>::min();
    const volatile float near_half = 0x1.000002p-1f;
    const volatile float minimum_subnormal = std::numeric_limits<float>::denorm_min();
    const volatile float normal_scale = 0x1p23f;
    return {std::fegetround(), std::bit_cast<uint32_t>(one + half_ulp),
            std::bit_cast<uint32_t>(minimum_normal * near_half),
            std::bit_cast<uint32_t>(minimum_subnormal * normal_scale)};
}

inline void check_solver_fp(const FpObservation& state) {
    CHECK(state.rounding == FE_TONEAREST);
    CHECK(state.midpoint == 0x3f800000u);
    CHECK(state.subnormal_output == 0x00400000u);
    CHECK(state.subnormal_input == 0x00800000u);
}

} // namespace khaoz::test
