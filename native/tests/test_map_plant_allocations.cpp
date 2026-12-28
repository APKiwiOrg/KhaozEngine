#include "counted_allocations.hpp"
#include "map_plant_reviewed_case.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <variant>

TEST_SUITE("map_plant_allocations") {

    TEST_CASE("initial allocation failure during edge fade leaves the cardinal answer retryable") {
        namespace map = khaoz::worlddata::map;
        namespace allocation = khaoz::test;
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("edge-of-fade");
        auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        auto actual = map::plant_clearance::prepare(scope, ground);
        auto reference = map::plant_clearance::prepare(scope, ground);
        REQUIRE(std::holds_alternative<map::plant_clearance>(actual));
        REQUIRE(std::holds_alternative<map::plant_clearance>(reference));
        const auto& clearance = std::get<map::plant_clearance>(actual);
        const auto& fresh = std::get<map::plant_clearance>(reference);
        constexpr float x = 4.25F, z = 4.25F;
        map::plant_worker worker;
        const auto point = ground.sample(scope, x, z, worker);
        REQUIRE(point.reason == map::plant_reason::accepted);

        allocation::fail_allocation_after(0);
        const auto failed = clearance.evaluate(scope, point, x, z, worker);
        allocation::cancel_allocation_failure();
        REQUIRE(failed.status == map::plant_status::capacity_exceeded);

        const auto retried = clearance.evaluate(scope, point, x, z, worker);
        const auto expected = fresh.evaluate(scope, point, x, z, worker);
        REQUIRE(expected.status == map::plant_status::complete);
        CHECK(retried.status == expected.status);
        CHECK(retried.reason == expected.reason);
        CHECK(retried.density == expected.density);
    }

    TEST_CASE("an allocation refusal does not become the proved cell decision") {
        namespace map = khaoz::worlddata::map;
        namespace allocation = khaoz::test;
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("plain");
        auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        constexpr float x = 4.25F, z = 4.25F;
        map::plant_cell_metrics metrics;
        map::plant_worker worker;
        worker.cell_metrics = &metrics;

        allocation::fail_allocation_after(0);
        const auto failed = ground.sample(scope, x, z, worker);
        allocation::cancel_allocation_failure();
        REQUIRE(failed.status == map::plant_status::capacity_exceeded);
        CHECK(metrics.checks[static_cast<std::size_t>(map::plant_cell_check::exact_result)] == 0);

        const auto retried = ground.sample(scope, x, z, worker);
        REQUIRE(retried.status == map::plant_status::complete);
        CHECK(metrics.checks[static_cast<std::size_t>(map::plant_cell_check::constant)] == 1);
        const auto reused = ground.sample(scope, x, z, worker);
        CHECK(metrics.hits == 1);
        CHECK(reused.status == retried.status);
        CHECK(reused.space == retried.space);
        CHECK(reused.face.has_value() == retried.face.has_value());
    }
}
