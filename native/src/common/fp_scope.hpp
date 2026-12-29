#pragma once

#include <cfenv>
#include <cstdint>

#if defined(__x86_64__) || defined(_M_X64)
#include <xmmintrin.h>
#endif

namespace khaoz::fp {

class FpScope {
  public:
    FpScope() noexcept : control_(control()) {
        std::fegetenv(&environment_);
        set_solver_mode();
    }

    ~FpScope() {
        std::fesetenv(&environment_);
        set_control(control_);
    }

    FpScope(const FpScope&) = delete;
    FpScope& operator=(const FpScope&) = delete;

    static void set_solver_mode() noexcept {
        std::fenv_t discarded;
        std::feholdexcept(&discarded);
        std::fesetround(FE_TONEAREST);
#if defined(__aarch64__)
        constexpr uint64_t clear_mask = (uint64_t{1} << 24u) | (uint64_t{1} << 19u) | 3u;
#elif defined(__x86_64__) || defined(_M_X64)
        constexpr uint64_t clear_mask = (uint64_t{1} << 15u) | (uint64_t{1} << 6u);
#endif
        const uint64_t current = control();
        if ((current & clear_mask) != 0) {
            set_control(current & ~clear_mask);
        }
    }

    // Without the exception flags and masks, which share the x64 register and change no result.
    [[nodiscard]] static uint64_t arithmetic_controls() noexcept {
#if defined(__x86_64__) || defined(_M_X64)
        constexpr uint64_t arithmetic = (uint64_t{7} << 13u) | (uint64_t{1} << 6u);
        return control() & arithmetic;
#else
        return control();
#endif
    }

  private:
    static uint64_t control() noexcept {
#if defined(__aarch64__)
        uint64_t result;
        asm volatile("mrs %0, fpcr" : "=r"(result));
        return result;
#elif defined(__x86_64__) || defined(_M_X64)
        return _mm_getcsr();
#else
#error Unsupported native FP architecture
#endif
    }

    static void set_control(uint64_t value) noexcept {
#if defined(__aarch64__)
        asm volatile("msr fpcr, %0" : : "r"(value));
#elif defined(__x86_64__) || defined(_M_X64)
        _mm_setcsr(uint32_t(value));
#endif
    }

    uint64_t control_;
    std::fenv_t environment_{};
};

} // namespace khaoz::fp
