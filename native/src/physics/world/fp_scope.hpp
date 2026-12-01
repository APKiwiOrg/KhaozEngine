#pragma once

#include <cfenv>
#include <cstdint>

#if defined(__x86_64__) || defined(_M_X64)
#include <xmmintrin.h>
#endif

namespace khaoz::physics {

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
        set_control(control() & ~((uint64_t{1} << 24u) | (uint64_t{1} << 19u) | 3u));
#elif defined(__x86_64__) || defined(_M_X64)
        set_control(control() & ~((uint64_t{1} << 15u) | (uint64_t{1} << 6u)));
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
#error Unsupported native physics FP architecture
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

} // namespace khaoz::physics
