#include "counted_allocations.hpp"
#include "map_allocation_sweep.hpp"
#include "map_plant_reviewed_case.hpp"
#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/plant_clearance.hpp"
#include "worlddata/map/plant_instances.hpp"
#include "worlddata/map/plant_pose_geometry.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <memory>
#include <new>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;
using map_space_tests::sweep_allocations;
using map_space_tests::swept_answer;

swept_answer read_plant(map::plant_status status, const std::optional<map::refusal_reason>& refusal) {
    return {std::to_string(static_cast<int>(status)), refusal == std::optional{map::refusal_reason::out_of_memory},
            status == map::plant_status::capacity_exceeded};
}

} // namespace

TEST_SUITE("map_plant_allocations") {

    TEST_CASE("initial allocation failure during edge fade leaves the cardinal answer retryable") {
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

    TEST_CASE("every plant question names a failed allocation and answers whole the next time") {
        const khaoz::fp::FpScope scope;
        for (const std::string_view name : {"plain", "posed-floor", "room-without-alias", "opening-after-budget"}) {
            INFO(name);
            const map_plant_tests::reviewed_case fixture(name);
            sweep_allocations([&] { return &fixture.view; },
                              [&](const map::plant_chunk_view& of) {
                                  // The cell proof is optional and its memory may be refused without a word.
                                  return map::plant_ground::prepare(scope, of, false);
                              },
                              [](const std::variant<map::plant_ground, map::plant_failure>& prepared) {
                                  const auto* failure = std::get_if<map::plant_failure>(&prepared);
                                  return failure == nullptr ? read_plant(map::plant_status::complete, {})
                                                            : read_plant(failure->status, failure->refusal);
                              },
                              map_space_tests::sweep_buffers::optional);
        }
    }

    TEST_CASE("a sample and its clearance name missing memory and the same worker answers next") {
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("edge-of-fade");
        constexpr float x = 4.25F, z = 4.25F;
        struct prepared_edge {
            map::plant_ground ground;
            std::optional<map::plant_clearance> clearance;
            map::plant_worker worker;
        };
        sweep_allocations(
            [&] {
                // The ground keeps the cells it has decided, so every question starts from a new one.
                auto prepared = map::plant_ground::prepare(scope, fixture.view);
                REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
                auto made = std::make_unique<prepared_edge>(std::get<map::plant_ground>(std::move(prepared)));
                auto clearance = map::plant_clearance::prepare(scope, made->ground);
                REQUIRE(std::holds_alternative<map::plant_clearance>(clearance));
                made->clearance.emplace(std::get<map::plant_clearance>(std::move(clearance)));
                return made;
            },
            [&](prepared_edge& of) {
                const auto point = of.ground.sample(scope, x, z, of.worker);
                return map::filled(of.clearance).evaluate(scope, point, x, z, of.worker);
            },
            [](const map::plant_surface_point& answer) {
                auto read = read_plant(answer.status, answer.refusal);
                read.text.append(";").append(std::to_string(static_cast<int>(answer.reason)));
                read.text.append(";").append(std::to_string(answer.density));
                return read;
            });
    }

    TEST_CASE("a chunk that grows plants names missing memory up to its last instance") {
        const khaoz::fp::FpScope scope;
        for (const std::string_view name : {"plain", "edge-of-fade"})
            for (const bool cached : {false, true}) {
                INFO(name << " " << cached);
                const map_plant_tests::reviewed_case fixture(name);
                auto layer = *fixture.view.layer;
                layer.models = {{"tuft", 1.0F}, {"fern", 1.0F}};
                layer.scale_min = layer.scale_max = 1.0F;
                auto chunk = fixture.view;
                chunk.layer = &layer;
                map::plant_instance_options options;
                options.cache_cells = cached;
                const auto whole = map::plant_instances(scope, chunk, {}, options);
                REQUIRE(whole.models.size() == 2);
                REQUIRE(whole.instances.size() > 2);
                sweep_allocations(
                    [&] { return &chunk; },
                    [&](const map::plant_chunk_view& of) { return map::plant_instances(scope, of, {}, options); },
                    [](const map::plant_batch& batch) {
                        auto read = read_plant(batch.status, batch.refusal);
                        for (const auto& instance : batch.instances)
                            read.text.append(";").append(std::to_string(instance.position.x));
                        for (const auto& model : batch.models)
                            read.text.append(";").append(model);
                        return read;
                    },
                    cached ? map_space_tests::sweep_buffers::optional : map_space_tests::sweep_buffers::needed);
            }
    }

    TEST_CASE("a cell centre out of range is no centre, but missing memory is no answer") {
        const khaoz::fp::FpScope scope;
        const map_space_tests::prepared_fixture fixture(2);
        auto surface = *fixture.view.surface("floor");
        surface.pose = map::space_pose{0, 2e6, 0, 0, 1};
        const map::plant_grid_coordinates grid(scope, surface, 1.0F);
        sweep_allocations([&] { return &grid; },
                          [&](const map::plant_grid_coordinates& of) {
                              try {
                                  return read_plant(of.centre(scope, {0, 0}) ? map::plant_status::complete
                                                                             : map::plant_status::not_representable,
                                                    {});
                              } catch (const std::bad_alloc&) {
                                  const auto failure = map::plant_allocation_failure();
                                  return read_plant(failure.status, failure.refusal);
                              }
                          },
                          [](const swept_answer& answer) { return answer; });
    }

    TEST_CASE("a chunk on a frame without a range names the memory it did not find") {
        const khaoz::fp::FpScope scope;
        map_space_tests::prepared_fixture fixture(2);
        const auto surfaces = map_space_tests::with_datum(fixture.view, "floor");
        fixture.view.surfaces = surfaces;
        map::foliage::layer layer{};
        layer.support = {map::foliage::support_kind::surface, "floor"};
        map::plant_chunk_view chunk{{.blockers = 0, .masks = 0}};
        chunk.effective = &fixture.view;
        chunk.layer = &layer;
        const auto at = fixture.portal_points.front();
        sweep_allocations(
            [&] { return &chunk; },
            [&](const map::plant_chunk_view& of) { return map::plant_space::prepare(scope, of, at, at, 4096); },
            [](const std::variant<map::plant_space, map::plant_failure>& made) {
                const auto* failure = std::get_if<map::plant_failure>(&made);
                return failure == nullptr ? swept_answer{"prepared", false, false}
                                          : read_plant(failure->status, failure->refusal);
            });
    }
}
