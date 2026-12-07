#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"

#include <cfenv>

TEST_SUITE("physics_world") {

    TEST_CASE("FpScopeLeavesCanonicalEnvironmentUntouched") {
        const khaoz::test::RestoreFpEnvironment restore;
        REQUIRE(std::fesetenv(FE_DFL_ENV) == 0);
        REQUIRE(std::feraiseexcept(FE_INVALID) == 0);
        const int caller_exceptions = std::fetestexcept(FE_ALL_EXCEPT);
        REQUIRE((static_cast<unsigned int>(caller_exceptions) & static_cast<unsigned int>(FE_INVALID)) != 0u);
        {
            const khaoz::fp::FpScope scope;
            CHECK(std::fetestexcept(FE_ALL_EXCEPT) == 0);
            khaoz::test::check_solver_fp(khaoz::test::observe_fp());
        }
        CHECK(std::fetestexcept(FE_ALL_EXCEPT) == caller_exceptions);
        khaoz::test::check_solver_fp(khaoz::test::observe_fp());
    }
}
