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

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <memory>
#include <new>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;
using map_space_tests::sweep_allocations;
using map_space_tests::swept_answer;

swept_answer read_plant(map::plant_status status, const std::optional<map::refusal_reason>& refusal) {
    const auto reason = refusal ? std::to_string(static_cast<int>(*refusal)) : "-";
    return {std::to_string(static_cast<int>(status)) + ";" + reason, refusal == map::refusal_reason::out_of_memory,
            status == map::plant_status::capacity_exceeded};
}

namespace counted = khaoz::test;

bool same_float(float a, float b) { return std::bit_cast<std::uint32_t>(a) == std::bit_cast<std::uint32_t>(b); }

bool same_vector(map::float3 a, map::float3 b) {
    return same_float(a.x, b.x) && same_float(a.y, b.y) && same_float(a.z, b.z);
}

bool same_point(const map::plant_surface_point& a, const map::plant_surface_point& b) {
    if (a.face.has_value() != b.face.has_value())
        return false;
    if (a.face) {
        const auto& left = map::filled(a.face);
        const auto& right = map::filled(b.face);
        if (left.patch != right.patch || left.slot_cell != right.slot_cell || left.parent != right.parent ||
            left.child != right.child)
            return false;
    }
    return a.status == b.status && a.reason == b.reason && a.refusal == b.refusal && a.owner == b.owner &&
           a.space == b.space && same_float(a.height, b.height) && same_vector(a.normal, b.normal) &&
           same_float(a.density, b.density) && a.material == b.material;
}

bool same_instance(const map::plant_instance& a, const map::plant_instance& b) {
    for (std::size_t i = 0; i < a.transform.rows.size(); ++i)
        if (!std::ranges::equal(a.transform.rows[i], b.transform.rows[i], same_float))
            return false;
    return same_vector(a.position, b.position) && same_float(a.rank, b.rank) && a.x == b.x && a.z == b.z &&
           a.support == b.support && a.model == b.model;
}

swept_answer check_point(const map::plant_surface_point& answer, const map::plant_surface_point& reference) {
    auto read = read_plant(answer.status, answer.refusal);
    if (!read.out_of_memory)
        CHECK(same_point(answer, reference));
    return read;
}

swept_answer check_batch(const map::plant_batch& batch, const map::plant_batch& reference) {
    const auto read = read_plant(batch.status, batch.refusal);
    if (batch.status != map::plant_status::complete) {
        CHECK(batch.instances.empty());
        CHECK(batch.models.empty());
        CHECK(batch.supports.empty());
    }
    if (!read.out_of_memory) {
        CHECK(batch.status == reference.status);
        CHECK(batch.refusal == reference.refusal);
        CHECK(batch.models == reference.models);
        CHECK(batch.supports == reference.supports);
        CHECK(std::ranges::equal(batch.instances, reference.instances, same_instance));
    }
    return read;
}

using prepared_ground = std::variant<map::plant_ground, map::plant_failure>;

map::plant_surface_point sample(const khaoz::fp::FpScope& scope, const prepared_ground& ground,
                                map::plant_cell_metrics* metrics = nullptr) {
    map::plant_worker worker;
    worker.cell_metrics = metrics;
    return std::get<map::plant_ground>(ground).sample(scope, 4.25F, 4.25F, worker);
}

bool used_proof(const map::plant_cell_metrics& metrics) {
    return std::ranges::any_of(metrics.checks, [](auto checks) { return checks != 0; });
}

} // namespace

TEST_SUITE("map_plant_allocations") {

    TEST_CASE("a failed door lookup allocation falls back to exact clearance") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("plain");
        auto layer = *fixture.view.layer;
        layer.door_clearance = 0.75F;
        layer.rules = {{"door", "house", {}, map::foliage::clearance_kind::door, {-1, -1, 1, 1}}};
        auto blocker = fixture.view.blockers.front();
        constexpr float x = 4.25F, z = 4.25F;
        blocker.owner.pose.x = x;
        blocker.owner.pose.z = z;
        fixture.view.layer = &layer;
        fixture.view.blockers = {&blocker, 1};
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        const auto exact = map::plant_clearance::prepare(scope, ground, {.cache_answers = false});
        const auto indexed = map::plant_clearance::prepare(scope, ground);
        REQUIRE(std::holds_alternative<map::plant_clearance>(exact));
        REQUIRE(std::holds_alternative<map::plant_clearance>(indexed));
        map::plant_worker exact_worker;
        map::plant_worker indexed_worker;
        const auto point = ground.sample(scope, x, z, exact_worker);
        const auto expected = std::get<map::plant_clearance>(exact).evaluate(scope, point, x, z, exact_worker);
        REQUIRE(expected.reason == map::plant_reason::door);

        counted::fail_allocation_after(0);
        const auto actual = std::get<map::plant_clearance>(indexed).evaluate(scope, point, x, z, indexed_worker);
        const bool interrupted = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        REQUIRE(interrupted);
        CHECK(same_point(actual, expected));
    }

    TEST_CASE("initial allocation failure during edge fade leaves the cardinal answer retryable") {
        namespace allocation = khaoz::test;
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("edge-of-fade");
        auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        auto actual = map::plant_clearance::prepare(scope, ground);
        auto uncached = map::plant_ground::prepare(scope, fixture.view, false);
        REQUIRE(std::holds_alternative<map::plant_ground>(uncached));
        auto reference = map::plant_clearance::prepare(scope, std::get<map::plant_ground>(uncached));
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
        map::plant_worker fresh_worker;
        const auto expected = fresh.evaluate(scope, sample(scope, uncached), x, z, fresh_worker);
        REQUIRE(expected.status == map::plant_status::complete);
        CHECK(same_point(retried, expected));
    }

    TEST_CASE("a mask target allocation failure leaves the own-cell answer retryable") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case made("plain");
        auto layer = *made.view.layer;
        layer.rules.clear();
        layer.masks.push_back({"mask",
                               {},
                               {map::foliage::support_kind::surface, "floor"},
                               map::foliage::clearance_kind::solid,
                               {-2.0F, -2.0F, -1.0F, -1.0F}});
        const std::array<std::optional<map::plant_owner>, 1> owners{made.view.blockers.front().owner};
        made.view.layer = &layer;
        made.view.mask_owners = owners;
        made.view.masks_inspected = 1;
        const auto prepared = map::plant_ground::prepare(scope, made.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        const auto cleared = map::plant_clearance::prepare(scope, ground);
        REQUIRE(std::holds_alternative<map::plant_clearance>(cleared));
        const auto& clearance = std::get<map::plant_clearance>(cleared);
        map::plant_worker worker;
        constexpr float x = 4.25F, z = 4.25F;
        const auto point = ground.sample(scope, x, z, worker);
        REQUIRE(point.reason == map::plant_reason::accepted);

        counted::fail_allocation_after(0);
        const auto failed = clearance.evaluate(scope, point, x, z, worker);
        counted::cancel_allocation_failure();
        CHECK(failed.status == map::plant_status::capacity_exceeded);
        CHECK(failed.refusal == map::refusal_reason::out_of_memory);
        CHECK(clearance.evaluate(scope, point, x, z, worker).reason == map::plant_reason::solid);
    }

    TEST_CASE("a failed clearance table allocation leaves each floor's answers exact") {
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("two-floors");
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        const auto start = counted::scalar_allocations();
        const auto exact = map::plant_clearance::prepare(scope, ground, {.cache_answers = false});
        const auto required = counted::scalar_allocations() - start;
        REQUIRE(std::holds_alternative<map::plant_clearance>(exact));

        counted::fail_allocation_after(required);
        const auto fallback = map::plant_clearance::prepare(scope, ground);
        const bool interrupted = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        REQUIRE(interrupted);
        REQUIRE(std::holds_alternative<map::plant_clearance>(fallback));
        const auto& reference = std::get<map::plant_clearance>(exact);
        const auto& clearance = std::get<map::plant_clearance>(fallback);

        map::plant_worker exact_worker, fallback_worker;
        constexpr float z = 4.25F;
        for (const float x : {4.25F, 5.25F, 4.75F, 5.75F}) {
            CAPTURE(x);
            const auto point = ground.sample(scope, x, z, exact_worker);
            REQUIRE(point.reason == map::plant_reason::accepted);
            const auto expected = reference.evaluate(scope, point, x, z, exact_worker);
            REQUIRE(expected.status == map::plant_status::complete);
            CHECK(same_point(clearance.evaluate(scope, point, x, z, fallback_worker), expected));
        }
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
        auto uncached = map::plant_ground::prepare(scope, fixture.view, false);
        REQUIRE(std::holds_alternative<map::plant_ground>(uncached));
        const auto reference = sample(scope, uncached);
        CHECK(same_point(retried, reference));
        CHECK(same_point(reused, reference));
    }

    TEST_CASE("every plant question names a failed allocation and answers whole the next time") {
        const khaoz::fp::FpScope scope;
        for (const std::string_view name : {"plain", "posed-floor", "room-without-alias", "opening-after-budget"}) {
            INFO(name);
            const map_plant_tests::reviewed_case fixture(name);
            const auto reference = map::plant_ground::prepare(scope, fixture.view, false);
            sweep_allocations(
                [&] { return &fixture.view; },
                [&](const map::plant_chunk_view& of) { return map::plant_ground::prepare(scope, of, false); },
                [&](const prepared_ground& prepared) {
                    if (const auto* failure = std::get_if<map::plant_failure>(&prepared)) {
                        const auto read = read_plant(failure->status, failure->refusal);
                        if (!read.out_of_memory) {
                            REQUIRE(std::holds_alternative<map::plant_failure>(reference));
                            CHECK(failure->refusal == std::get<map::plant_failure>(reference).refusal);
                        }
                        return read;
                    }
                    REQUIRE(std::holds_alternative<map::plant_ground>(reference));
                    CHECK(same_point(sample(scope, prepared), sample(scope, reference)));
                    return read_plant(map::plant_status::complete, {});
                });
        }
    }

    TEST_CASE("the cell proof and cache can each fall back to the uncached ground") {
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("plain");
        const auto start = counted::scalar_allocations();
        const auto uncached = map::plant_ground::prepare(scope, fixture.view, false);
        const auto required = counted::scalar_allocations() - start;
        REQUIRE(std::holds_alternative<map::plant_ground>(uncached));
        const auto expected = sample(scope, uncached);
        const auto begin = counted::scalar_allocations();
        const auto cached = map::plant_ground::prepare(scope, fixture.view);
        const auto allocations = counted::scalar_allocations() - begin;
        REQUIRE(std::holds_alternative<map::plant_ground>(cached));
        map::plant_cell_metrics baseline;
        CHECK(same_point(sample(scope, cached, &baseline), expected));
        REQUIRE(used_proof(baseline));
        // Proof construction and the array of decisions are the final phase of ground preparation.
        REQUIRE(allocations >= required + 2);
        for (auto allowed = required; allowed < allocations; ++allowed) {
            CAPTURE(allowed);
            counted::fail_allocation_after(allowed);
            const auto prepared = map::plant_ground::prepare(scope, fixture.view);
            const bool interrupted = !counted::allocation_failure_pending();
            counted::cancel_allocation_failure();
            REQUIRE(interrupted);
            REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
            map::plant_cell_metrics fallback;
            CHECK(same_point(sample(scope, prepared, &fallback), expected));
            CHECK_FALSE(used_proof(fallback));
        }
    }

    TEST_CASE("a sample and its clearance name missing memory and the same worker answers next") {
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("edge-of-fade");
        constexpr float x = 4.25F, z = 4.25F;
        const auto reference = map::plant_ground::prepare(scope, fixture.view, false);
        REQUIRE(std::holds_alternative<map::plant_ground>(reference));
        const auto clearance_reference = map::plant_clearance::prepare(scope, std::get<map::plant_ground>(reference));
        REQUIRE(std::holds_alternative<map::plant_clearance>(clearance_reference));
        map::plant_worker reference_worker;
        const auto expected = std::get<map::plant_clearance>(clearance_reference)
                                  .evaluate(scope, sample(scope, reference), x, z, reference_worker);
        REQUIRE(expected.status == map::plant_status::complete);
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
            [&](const map::plant_surface_point& answer) { return check_point(answer, expected); });
    }

    TEST_CASE("a chunk that grows plants names missing memory up to its last instance") {
        const khaoz::fp::FpScope scope;
        for (const std::string_view name : {"plain", "edge-of-fade"}) {
            INFO(name);
            const map_plant_tests::reviewed_case fixture(name);
            auto layer = *fixture.view.layer;
            layer.models = {{"tuft", 1.0F}, {"fern", 1.0F}};
            layer.scale_min = layer.scale_max = 1.0F;
            if (name == "plain") {
                layer.cell_size = 0.375F;
                layer.spacing = 3.0F;
            }
            auto chunk = fixture.view;
            chunk.layer = &layer;
            map::plant_cell_metrics metrics;
            const auto uncached = [&](const map::plant_chunk_view& of) {
                metrics = {};
                return map::plant_instances(scope, of, {}, {.cache_cells = false, .cell_metrics = &metrics});
            };
            const auto whole = uncached(chunk);
            REQUIRE(whole.status == map::plant_status::complete);
            REQUIRE(whole.models.size() == 2);
            REQUIRE(whole.instances.size() > 2);
            const auto read = [&](const map::plant_batch& batch) { return check_batch(batch, whole); };
            sweep_allocations([&] { return &chunk; }, uncached, read,
                              [&] { return metrics.uncached_clearance_queries != 0; });
            const auto cached = [&](const map::plant_chunk_view& of) {
                metrics = {};
                return map::plant_instances(scope, of, {}, {.cell_metrics = &metrics});
            };
            const auto baseline = cached(chunk);
            REQUIRE(used_proof(metrics));
            REQUIRE(metrics.uncached_clearance_queries == 0);
            CHECK_FALSE(read(baseline).out_of_memory);
            std::size_t fallbacks = 0, clearance_fallbacks = 0;
            sweep_allocations([&] { return &chunk; }, cached, read,
                              [&] {
                                  if (metrics.uncached_clearance_queries != 0) {
                                      ++clearance_fallbacks;
                                      return true;
                                  }
                                  if (metrics.questions == 0 || used_proof(metrics))
                                      return false;
                                  ++fallbacks;
                                  return true;
                              });
            CHECK(fallbacks >= 2);
            CHECK(clearance_fallbacks != 0);
        }
    }

    TEST_CASE("a posed centre outside the world is unavailable, with missing memory still retryable") {
        const khaoz::fp::FpScope scope;
        const map_space_tests::prepared_fixture fixture(2);
        auto surface = *fixture.view.surface("floor");
        surface.pose = map::space_pose{0, 2e6, 0, 0, 1};
        const map::plant_grid_coordinates grid(scope, surface, 1.0F);
        const auto centre = grid.centre(scope, {0, 0});
        REQUIRE(std::holds_alternative<map::plant_status>(centre));
        CHECK(std::get<map::plant_status>(centre) == map::plant_status::unavailable);
        sweep_allocations([&] { return &grid; },
                          [&](const map::plant_grid_coordinates& of) {
                              try {
                                  const auto found = of.centre(scope, {0, 0});
                                  const auto* status = std::get_if<map::plant_status>(&found);
                                  return read_plant(status == nullptr ? map::plant_status::complete : *status, {});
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
        const auto prepared = map::plant_space::prepare(scope, chunk, at, at, 4096);
        REQUIRE(std::holds_alternative<map::plant_failure>(prepared));
        const auto& refused = std::get<map::plant_failure>(prepared);
        REQUIRE(refused.status == map::plant_status::not_representable);
        CHECK_FALSE(refused.refusal);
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
