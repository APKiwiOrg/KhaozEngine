#pragma once

#include <doctest/doctest.h>

#include <bit>
#include <cfenv>
#include <cstdint>
#include <limits>

#if defined(__x86_64__) || defined(_M_X64)
#include <xmmintrin.h>
#endif

namespace khaoz::test {

class RestoreFpEnvironment {
  public:
    RestoreFpEnvironment() { REQUIRE(std::fegetenv(&original_) == 0); }
    ~RestoreFpEnvironment() {
        std::fesetenv(&original_);
#if defined(__x86_64__) || defined(_M_X64)
        _mm_setcsr(mxcsr_);
#endif
    }

    RestoreFpEnvironment(const RestoreFpEnvironment&) = delete;
    RestoreFpEnvironment& operator=(const RestoreFpEnvironment&) = delete;

  private:
    std::fenv_t original_{};
#if defined(__x86_64__) || defined(_M_X64)
    std::uint32_t mxcsr_ = _mm_getcsr();
#endif
};

#if defined(__x86_64__) || defined(_M_X64) || (defined(__aarch64__) && (defined(__APPLE__) || defined(__GLIBC__)))
inline constexpr bool can_set_flush_mode = true;
#else
inline constexpr bool can_set_flush_mode = false;
#endif

inline void set_fp_rounding(int rounding) { REQUIRE(std::fesetround(rounding) == 0); }

inline void set_default_fp() { REQUIRE(std::fesetenv(FE_DFL_ENV) == 0); }

inline void set_upward_with_flush() {
    set_default_fp();
    set_fp_rounding(FE_UPWARD);
#if defined(__x86_64__) || defined(_M_X64)
    _mm_setcsr(_mm_getcsr() | std::uint32_t{0x8040U});
#elif defined(__aarch64__) && (defined(__APPLE__) || defined(__GLIBC__))
    std::fenv_t environment{};
    REQUIRE(std::fegetenv(&environment) == 0);
    environment.__fpcr |= (1U << 24U);
    REQUIRE(std::fesetenv(&environment) == 0);
#endif
}

inline int seed_fp_exceptions() {
    REQUIRE(std::feclearexcept(FE_ALL_EXCEPT) == 0);
    REQUIRE(std::feraiseexcept(FE_INVALID) == 0);
    return std::fetestexcept(FE_ALL_EXCEPT);
}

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
    const auto rounding = [] {
#if defined(__x86_64__) || defined(_M_X64)
        constexpr int modes[4]{FE_TONEAREST, FE_DOWNWARD, FE_UPWARD, FE_TOWARDZERO};
        return modes[(_mm_getcsr() >> 13u) & 3u];
#else
        return std::fegetround();
#endif
    }();
    return {rounding, std::bit_cast<uint32_t>(one + half_ulp), std::bit_cast<uint32_t>(minimum_normal * near_half),
            std::bit_cast<uint32_t>(minimum_subnormal * normal_scale)};
}

inline void check_fp_unchanged(const FpObservation& before, int exceptions) {
    CHECK(std::fetestexcept(FE_ALL_EXCEPT) == exceptions);
    const auto after = observe_fp();
    CHECK(after.rounding == before.rounding);
    CHECK(after.midpoint == before.midpoint);
    CHECK(after.subnormal_input == before.subnormal_input);
    CHECK(after.subnormal_output == before.subnormal_output);
}

/// Runs a call under upward rounding and flush to zero, which it has to leave as they were.
template <class Call> auto with_hostile_fp(Call call) {
    const RestoreFpEnvironment restore;
    set_upward_with_flush();
    const auto before = observe_fp();
    const auto exceptions = seed_fp_exceptions();
    const auto result = call();
    check_fp_unchanged(before, exceptions);
    return result;
}

inline void check_solver_fp(const FpObservation& state) {
    CHECK(state.rounding == FE_TONEAREST);
    CHECK(state.midpoint == 0x3f800000u);
    CHECK(state.subnormal_output == 0x00400000u);
    CHECK(state.subnormal_input == 0x00800000u);
}

} // namespace khaoz::test
