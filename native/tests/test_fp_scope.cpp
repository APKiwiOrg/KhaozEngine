#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"

#include <cfenv>
#include <cmath>
#include <cstdint>

namespace {

void raise_division_flag() {
    const volatile float numerator = 1.0F;
    const volatile float denominator = 0.0F;
    CHECK(std::isinf(numerator / denominator));
    CHECK((std::fetestexcept(FE_ALL_EXCEPT) & FE_DIVBYZERO) != 0);
}

#if defined(__aarch64__) && (defined(__APPLE__) || defined(__GLIBC__))
[[nodiscard]] std::uint64_t arm_control() {
    std::fenv_t modes{};
    REQUIRE(std::fegetenv(&modes) == 0);
    return modes.__fpcr;
}

void add_arm_control(std::uint32_t flag) {
    std::fenv_t modes{};
    REQUIRE(std::fegetenv(&modes) == 0);
    modes.__fpcr |= flag;
    REQUIRE(std::fesetenv(&modes) == 0);
}
#endif

void check_rounding_scope(int rounding) {
    khaoz::test::set_fp_rounding(rounding);
    const auto caller = khaoz::test::observe_fp();
    REQUIRE(caller.rounding == rounding);
    const int caller_exceptions = khaoz::test::seed_fp_exceptions();
    {
        const khaoz::fp::FpScope scope;
        khaoz::test::check_solver_fp(khaoz::test::observe_fp());
    }
    khaoz::test::check_fp_unchanged(caller, caller_exceptions);
}

} // namespace

TEST_SUITE("physics_world") {

    TEST_CASE("FpScopeIsolatesRaisedFlagsAndPreservesCallerFlags") {
        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_default_fp();
        const int caller_exceptions = khaoz::test::seed_fp_exceptions();
        REQUIRE(caller_exceptions == FE_INVALID);
        {
            const khaoz::fp::FpScope scope;
            raise_division_flag();
            khaoz::test::check_solver_fp(khaoz::test::observe_fp());
        }
        CHECK(std::fetestexcept(FE_ALL_EXCEPT) == caller_exceptions);
        khaoz::test::check_solver_fp(khaoz::test::observe_fp());
    }

    TEST_CASE("FpScopeNormalizesAndRestoresEachArithmeticMode") {
        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_default_fp();
        SUBCASE("round up") { check_rounding_scope(FE_UPWARD); }
        SUBCASE("round down") { check_rounding_scope(FE_DOWNWARD); }
        SUBCASE("round toward zero") { check_rounding_scope(FE_TOWARDZERO); }
#if defined(__x86_64__) || defined(_M_X64) || (defined(__aarch64__) && (defined(__APPLE__) || defined(__GLIBC__)))
        SUBCASE("flush subnormal results") {
#if defined(__x86_64__) || defined(_M_X64)
            _mm_setcsr(_mm_getcsr() | (1U << 15U));
#else
            add_arm_control(1U << 24U);
#endif
            const auto caller = khaoz::test::observe_fp();
            REQUIRE(caller.subnormal_output == 0);
            const auto exceptions = khaoz::test::seed_fp_exceptions();
            {
                const khaoz::fp::FpScope scope;
                khaoz::test::check_solver_fp(khaoz::test::observe_fp());
            }
            khaoz::test::check_fp_unchanged(caller, exceptions);
        }
        SUBCASE("treat subnormal inputs as zero") {
#if defined(__x86_64__) || defined(_M_X64)
            constexpr auto input_flush = 1U << 6U;
            _mm_setcsr(_mm_getcsr() | input_flush);
            const auto control = [] { return _mm_getcsr(); };
#else
            constexpr auto input_flush = 1U;
            add_arm_control(input_flush);
            const auto control = [] { return arm_control(); };
#endif
            if ((control() & input_flush) != 0) {
                const auto caller = khaoz::test::observe_fp();
                REQUIRE(caller.subnormal_input == 0);
                const auto exceptions = khaoz::test::seed_fp_exceptions();
                {
                    const khaoz::fp::FpScope scope;
                    CHECK((control() & input_flush) == 0);
                    khaoz::test::check_solver_fp(khaoz::test::observe_fp());
                }
                CHECK((control() & input_flush) != 0);
                khaoz::test::check_fp_unchanged(caller, exceptions);
            }
        }
#endif
    }

#if defined(__x86_64__) || defined(_M_X64) || (defined(__aarch64__) && (defined(__APPLE__) || defined(__GLIBC__)))
    TEST_CASE("FpScopeMasksAndRestoresADivisionTrap") {
        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_default_fp();
        constexpr auto division_trap = 1U << 9U;
#if defined(__x86_64__) || defined(_M_X64)
        _mm_setcsr(_mm_getcsr() & ~division_trap);
        const auto trap_enabled = [] { return (_mm_getcsr() & division_trap) == 0; };
#else
        add_arm_control(division_trap);
        const auto trap_enabled = [] { return (arm_control() & division_trap) != 0; };
#endif
        const bool caller_traps = trap_enabled();
        {
            const khaoz::fp::FpScope scope;
            REQUIRE_FALSE(trap_enabled());
            raise_division_flag();
        }
        CHECK(trap_enabled() == caller_traps);
        CHECK(std::fetestexcept(FE_ALL_EXCEPT) == 0);
    }
#endif
}
