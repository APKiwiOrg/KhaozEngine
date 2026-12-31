#pragma once

#include <atomic>
#include <cfenv>
#include <cstdint>

#if defined(__x86_64__) || defined(_M_X64)
#include <xmmintrin.h>
#endif

// Some backends move arithmetic across an inlined control or status read.
#if defined(__GNUC__) && !defined(__clang__)
#define KHAOZ_FP_REGISTER_BOUNDARY [[gnu::noipa]]
#elif defined(_M_X64)
#define KHAOZ_FP_REGISTER_BOUNDARY __declspec(noinline)
#elif defined(__x86_64__)
#define KHAOZ_FP_REGISTER_BOUNDARY [[gnu::noinline]]
#else
#define KHAOZ_FP_REGISTER_BOUNDARY
#endif

namespace khaoz::fp {

class FpScope {
  public:
    FpScope() noexcept {
        const auto solver = solver_control(control_);
        if (solver != control_)
            set_control(solver);
    }

    ~FpScope() {
#if defined(__aarch64__)
        if (status() != status_)
            set_status(status_);
        if (solver_control(control_) != control_)
            set_control(control_);
#else
        if (control() != control_)
            set_control(control_);
#endif
    }

    FpScope(const FpScope&) = delete;
    FpScope& operator=(const FpScope&) = delete;

    static void set_solver_mode() noexcept {
        std::fenv_t discarded;
        std::feholdexcept(&discarded);
        std::fesetround(FE_TONEAREST);
        const uint64_t current = control();
        if (const auto solver = solver_control(current); solver != current)
            set_control(solver);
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
    [[nodiscard]] static constexpr uint64_t solver_control(uint64_t value) noexcept {
#if defined(__aarch64__)
        constexpr uint64_t rounding_and_flush = (uint64_t{7} << 22u) | (uint64_t{1} << 19u) | 3u;
        constexpr uint64_t trap_enables = uint64_t{0x9f} << 8u;
        return value & ~(rounding_and_flush | trap_enables);
#else
        constexpr uint64_t rounding_and_flush = (uint64_t{7} << 13u) | (uint64_t{1} << 6u);
        constexpr uint64_t trap_masks = uint64_t{0x3f} << 7u;
        return (value & ~rounding_and_flush) | trap_masks;
#endif
    }

    KHAOZ_FP_REGISTER_BOUNDARY static uint64_t control() noexcept {
#if defined(__aarch64__)
        uint64_t result;
        asm volatile("mrs %0, fpcr" : "=r"(result) : : "memory");
        return result;
#elif defined(__x86_64__) || defined(_M_X64)
        std::atomic_signal_fence(std::memory_order_seq_cst);
        return _mm_getcsr();
#else
#error Unsupported native FP architecture
#endif
    }

    KHAOZ_FP_REGISTER_BOUNDARY static void set_control(uint64_t value) noexcept {
#if defined(__aarch64__)
        asm volatile("msr fpcr, %0" : : "r"(value) : "memory");
#elif defined(__x86_64__) || defined(_M_X64)
        _mm_setcsr(static_cast<uint32_t>(value));
        std::atomic_signal_fence(std::memory_order_seq_cst);
#endif
    }

#if defined(__aarch64__)
    [[nodiscard]] KHAOZ_FP_REGISTER_BOUNDARY static uint64_t status() noexcept {
        uint64_t result;
        asm volatile("mrs %0, fpsr" : "=r"(result) : : "memory");
        return result;
    }

    KHAOZ_FP_REGISTER_BOUNDARY static void set_status(uint64_t value) noexcept {
        asm volatile("msr fpsr, %0" : : "r"(value) : "memory");
    }
#endif

    uint64_t control_ = control();
#if defined(__aarch64__)
    uint64_t status_ = status();
#endif
};

} // namespace khaoz::fp

#undef KHAOZ_FP_REGISTER_BOUNDARY
