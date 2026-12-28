#include "common/fp_scope.hpp"
#include "counted_allocations.hpp"
#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/membership_cold_query.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <new>
#include <ostream>
#include <span>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;
namespace counted = khaoz::test;

map::exact_point centre(const map_space_tests::prepared_fixture& fixture) {
    map::exact_value height;
    REQUIRE(map::exact_value::make(3, 2, height) == map::exact_status::ok);
    return {fixture.centres[0].x, height, fixture.centres[0].z};
}

// The fixture leaves its scope empty, which would refuse every question.
void open_scope(map_space_tests::prepared_fixture& fixture) {
    fixture.view.scope.minimum = {-1e6F, -1e6F};
    fixture.view.scope.maximum = {1e6F, 1e6F};
}

} // namespace

TEST_SUITE("map_space_allocations") {

    TEST_CASE("counting a point's faces from a shared context takes no memory once the tally is warm") {
        map_space_tests::prepared_fixture fixture(2);
        open_scope(fixture);
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        const auto world = centre(fixture);
        const auto first =
            map::query_cold_membership(cold, map::cold_presentation(fp, fixture.view.scope, world), world);
        REQUIRE(first.prepared);
        map::membership_cold_plan plan;
        REQUIRE(!map::plan_cold_membership(fp, cold, {world.x, world.z}, {}, &map::filled(first.prepared), plan));
        const auto& demands = plan.demands;
        REQUIRE(!demands.empty());
        map::membership_face_tally tally;
        CHECK(!map::count_membership_point_faces(map::filled(first.prepared), demands, 4096, tally));
        const auto before = counted::scalar_allocations();
        CHECK(!map::count_membership_point_faces(map::filled(first.prepared), demands, 4096, tally));
        CHECK(counted::scalar_allocations() == before);
        CHECK(map::count_membership_point_faces(map::filled(first.prepared), demands, 0, tally).has_value());
    }

    TEST_CASE("counting an unheld cell ignores a bad neighbour in its acquired patch") {
        map_space_tests::prepared_fixture fixture(2, "crowded-then-bad");
        open_scope(fixture);
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        const auto point = centre(fixture);
        const auto frame = map::cold_presentation(fp, fixture.view.scope, point);
        const auto first = map::query_cold_membership(cold, frame, point);
        REQUIRE(first.prepared);
        const auto& context = map::filled(first.prepared);
        const auto unheld = fixture.view.reads.size() - 1;
        REQUIRE(context.validated(unheld) == nullptr);
        const map::membership_bound_request demand{{unheld, 0}, {}};
        const std::span extra{&demand, 1};
        map::membership_face_tally tally;
        CHECK(!map::count_membership_point_faces(context, extra, 258, tally));
        const auto exhausted = map::count_membership_point_faces(context, extra, 257, tally);
        REQUIRE(exhausted);
        const auto& failure = map::filled(exhausted);
        CHECK(failure.status == map::membership_status::capacity_exceeded);
        REQUIRE(failure.reason);
        CHECK(map::filled(failure.reason).detail.reason == map::refusal_reason::work_capacity_exceeded);
    }

    TEST_CASE("an appended column row clears old borrows and reuses its path storage") {
        map::membership_cold_column column;
        auto& previous = column.append();
        previous.space = "room";
        previous.owner = "owner";
        previous.floor = {"floor", "prism-lower", "floor-digest"};
        previous.ceiling = {"ceiling", "prism-upper", "ceiling-digest"};
        previous.authored_parent = map::record_ref{"parent", {"floor", 0, 0}};
        previous.path.push_back("parent");
        previous.portal = true;
        column.clear();

        const auto before = counted::scalar_allocations();
        auto& next = column.append();
        const bool empty_path = next.path.empty();
        next.path.push_back("next");
        const auto after = counted::scalar_allocations();
        CHECK(empty_path);
        CHECK(after == before);
        CHECK(next.space.empty());
        CHECK(next.owner.empty());
        CHECK(next.floor.digest.empty());
        CHECK(next.floor.owner.empty());
        CHECK(next.floor.role.empty());
        CHECK(next.ceiling.digest.empty());
        CHECK(next.ceiling.owner.empty());
        CHECK(next.ceiling.role.empty());
        CHECK(!next.authored_parent);
        CHECK(!next.portal);
    }

    TEST_CASE("planning a question over a shared context takes no memory once the plan is warm") {
        map_space_tests::prepared_fixture fixture(2);
        open_scope(fixture);
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        const auto world = centre(fixture);
        const auto first =
            map::query_cold_membership(cold, map::cold_presentation(fp, fixture.view.scope, world), world);
        REQUIRE(first.prepared);
        const map::exact_xz portal = fixture.portal_points[2];
        map::membership_cold_plan plan;
        REQUIRE(!map::plan_cold_membership(fp, cold, portal, {}, &map::filled(first.prepared), plan));
        REQUIRE(!plan.chains.empty());
        const auto before = counted::scalar_allocations();
        REQUIRE(!map::plan_cold_membership(fp, cold, portal, {}, &map::filled(first.prepared), plan));
        CHECK(counted::scalar_allocations() == before);
    }

    TEST_CASE("a view makes each boundary once and hands out the one it keeps") {
        map_space_tests::prepared_fixture fixture(2);
        open_scope(fixture);
        const map::membership_cold_view cold(fixture.view);
        const auto first = cold.boundary("floor", "canonical-floor");
        const auto before = counted::scalar_allocations();
        const auto again = cold.boundary("floor", "canonical-floor");
        CHECK(counted::scalar_allocations() == before);
        const auto& kept = std::get<map::membership_boundary_identity>(first);
        CHECK(!kept.digest.empty());
        CHECK(std::get<map::membership_boundary_identity>(again).digest.data() == kept.digest.data());
    }

    TEST_CASE("a question takes room for its own parts, not for every footprint of the view") {
        map_space_tests::prepared_fixture fixture(6, "far-footprints");
        open_scope(fixture);
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        const auto world = centre(fixture);
        const auto frame = map::cold_presentation(fp, fixture.view.scope, world);
        const auto first = map::query_cold_membership(cold, frame, world);
        REQUIRE(first.prepared);
        counted::reset_peak_bytes();
        const auto before = counted::live_bytes();
        const auto answer = map::query_cold_membership(cold, frame, world, {}, &map::filled(first.prepared));
        CHECK(answer.observation.status == first.observation.status);
        CHECK(answer.observation.status == map::membership_status::resolved);
        CHECK(counted::peak_bytes() - before < 512 * 1024);
    }

    TEST_CASE("a view compiles a room's rings once") {
        map_space_tests::prepared_fixture fixture(6);
        open_scope(fixture);
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        REQUIRE(!cold.prisms().empty());
        const auto& first = cold.prism_rings(fp, *cold.prisms().front());
        const auto before = counted::scalar_allocations();
        const auto& again = cold.prism_rings(fp, *cold.prisms().front());
        CHECK(counted::scalar_allocations() == before);
        CHECK(&again == &first);
    }

    TEST_CASE("a posed prism refusal survives retry after every allocation fails in turn") {
        map_space_tests::prepared_fixture fixture(6, "pose-room");
        open_scope(fixture);
        std::vector<map::space_record_read> records(fixture.view.records.begin(), fixture.view.records.end());
        const auto prism =
            std::ranges::find_if(records, [](const auto& row) { return row.reference.id == "room-prism"; });
        REQUIRE(prism != records.end());
        prism->pose = map::space_pose{1'001'000, 0, 0, 0, 1};
        fixture.view.records = records;

        const khaoz::fp::FpScope scope;
        const auto point = centre(fixture);
        const auto frame = map::cold_presentation(scope, fixture.view.scope, point);
        const map::membership_cold_view fresh(fixture.view);
        const auto begin = counted::scalar_allocations();
        const auto reference = map::query_cold_membership(fresh, frame, point);
        const auto allocations = counted::scalar_allocations() - begin;
        CHECK(reference.observation.status == map::membership_status::not_representable);
        REQUIRE(reference.observation.refusal);
        const auto& detail = map::filled(reference.observation.refusal).detail;
        REQUIRE(detail.reason == map::refusal_reason::value_outside_range);
        REQUIRE(detail.operation().view() == "Freeze");
        for (std::size_t allowed = 0; allowed < allocations; ++allowed) {
            CAPTURE(allowed);
            const map::membership_cold_view reused(fixture.view);
            counted::fail_allocation_after(allowed);
            const auto interrupted = map::query_cold_membership(reused, frame, point);
            counted::cancel_allocation_failure();
            if (interrupted.observation.status == map::membership_status::capacity_exceeded) {
                REQUIRE(interrupted.observation.refusal);
                CHECK(map::filled(interrupted.observation.refusal).detail.reason == map::refusal_reason::out_of_memory);
            }
            const auto retried = map::query_cold_membership(reused, frame, point);
            CHECK(retried.observation.status == reference.observation.status);
            REQUIRE(retried.observation.refusal);
            const auto& actual = map::filled(retried.observation.refusal).detail;
            CHECK(actual.reason == detail.reason);
            CHECK(actual.actual_number() == detail.actual_number());
            CHECK(actual.operation().view() == detail.operation().view());
        }
    }

    TEST_CASE("the preflight of a posed ring takes no memory") {
        const map_space_tests::prepared_fixture fixture(6, "concave-room");
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        const auto& prism = std::get<map::prism_domain>(cold.prisms().front()->value);
        const map::resource_pose pose({0.25, 0, 0.5, 0, 1});
        const auto before = counted::scalar_allocations();
        const auto refused = map::check_prism_domain(fp, prism.footprint, &pose);
        CHECK(counted::scalar_allocations() == before);
        CHECK_FALSE(refused);
    }

    TEST_CASE("a point workspace can answer again after any part allocation fails") {
        map_space_tests::prepared_fixture small_fixture(2);
        map_space_tests::prepared_fixture large_fixture(6, "nested-room");
        open_scope(small_fixture);
        open_scope(large_fixture);
        const map::membership_cold_view small_view(small_fixture.view);
        const map::membership_cold_view large_view(large_fixture.view);
        const khaoz::fp::FpScope fp;
        const auto small = centre(small_fixture);
        const auto large = centre(large_fixture);
        const auto small_frame = map::cold_presentation(fp, small_fixture.view.scope, small);
        const auto large_frame = map::cold_presentation(fp, large_fixture.view.scope, large);
        const auto small_answer = map::query_cold_membership(small_view, small_frame, small);
        const auto large_answer = map::query_cold_membership(large_view, large_frame, large);
        REQUIRE(small_answer.prepared);
        REQUIRE(large_answer.prepared);
        const auto retry = [](const auto& view, auto frame, auto point, const auto& expected, auto& scratch) {
            map::membership_cold_result actual;
            map::query_cold_membership(view, frame, point, {}, &map::filled(expected.prepared), false, false, scratch,
                                       actual);
            CHECK(actual.observation.status == expected.observation.status);
            CHECK(actual.observation.space == expected.observation.space);
            REQUIRE(actual.observation.selected.has_value() == expected.observation.selected.has_value());
            if (actual.observation.selected) {
                const auto& original = map::filled(expected.observation.selected);
                CHECK(actual.observation.selected->lower == original.lower);
                CHECK(actual.observation.selected->upper == original.upper);
            }
        };
        map::membership_cold_scratch measured;
        retry(small_view, small_frame, small, small_answer, measured);
        const auto small_parts = measured.work.raw.size();
        retry(large_view, large_frame, large, large_answer, measured);
        const auto large_parts = measured.work.raw.size();
        REQUIRE(large_parts > small_parts);
        for (std::size_t allowed = 0; allowed < 4; ++allowed) {
            CAPTURE(allowed);
            for (bool same_size : {false, true}) {
                CAPTURE(same_size);
                map::membership_cold_scratch scratch;
                scratch.work.reserve(small_parts, large_view.prisms().size());
                counted::fail_allocation_after(allowed);
                bool failed = false;
                try {
                    scratch.work.reserve(large_parts, large_view.prisms().size());
                } catch (const std::bad_alloc&) {
                    failed = true;
                }
                counted::cancel_allocation_failure();
                REQUIRE(failed);
                REQUIRE(scratch.work.raw.size() == small_parts);
                if (same_size)
                    retry(large_view, large_frame, large, large_answer, scratch);
                else
                    retry(small_view, small_frame, small, small_answer, scratch);
            }
        }
    }

    TEST_CASE("a warm question over a shared context takes no memory") {
        struct scene {
            int seed;
            const char* fault;
            std::size_t centre;
        };
        for (const auto [seed, fault, centre_at] :
             {scene{2, "", 0}, scene{6, "", 0}, scene{6, "nested-room", 0}, scene{1, "", 1}}) {
            map_space_tests::prepared_fixture fixture(seed, fault);
            open_scope(fixture);
            const map::membership_cold_view cold(fixture.view);
            const khaoz::fp::FpScope fp;
            map::membership_cold_scratch scratch;
            map::membership_cold_result single, column;
            for (const auto at : {fixture.centres[centre_at], fixture.portal_points[2]}) {
                auto world = centre(fixture);
                world.x = at.x;
                world.z = at.z;
                const auto frame = map::cold_presentation(fp, fixture.view.scope, world);
                const auto first = map::query_cold_membership(cold, frame, world);
                const auto whole = map::query_cold_membership(cold, frame, {}, {}, nullptr, true);
                REQUIRE(first.prepared);
                REQUIRE(whole.prepared);
                const auto ask = [&] {
                    map::query_cold_membership(cold, frame, world, {}, &map::filled(first.prepared), false, true,
                                               scratch, single);
                    map::query_cold_membership(cold, frame, {}, {}, &map::filled(whole.prepared), true, false, scratch,
                                               column);
                };
                ask();
                const auto before = counted::scalar_allocations();
                // Enough asks for anything that only grows to reach its next size.
                for (int repeat = 0; repeat < 64; ++repeat)
                    ask();
                const auto taken = counted::scalar_allocations() - before;
                INFO("seed " << seed << " " << fault);
                CHECK(taken == 0);
                CHECK(single.observation.status == first.observation.status);
                CHECK(single.observation.space == first.observation.space);
                CHECK(column.observation.status == whole.observation.status);
                CHECK(column.column.size() == whole.column.size());
            }
        }
    }

    TEST_CASE("warm room paths survive outside answers refusals and shorter columns without allocations") {
        map_space_tests::prepared_fixture fixture(6, "nested-room");
        open_scope(fixture);
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        const auto point = centre(fixture);
        const auto frame = map::cold_presentation(fp, fixture.view.scope, point);
        const auto first = map::query_cold_membership(cold, frame, point);
        REQUIRE(first.prepared);
        REQUIRE(first.observation.selected);
        const auto& original = map::filled(first.observation.selected);
        REQUIRE(!original.path.empty());
        const auto& shared = map::filled(first.prepared);
        auto above = point;
        REQUIRE(map::exact_value::make(5, 1, above.y) == map::exact_status::ok);
        const map::membership_bound_request invalid{{fixture.view.reads.size(), 0}, {}};
        map::membership_cold_scratch scratch;
        map::membership_cold_result answer;
        const auto ask_room = [&] {
            map::query_cold_membership(cold, frame, point, {}, &shared, false, false, scratch, answer);
        };
        ask_room();
        for (const bool refuse : {false, true}) {
            CAPTURE(refuse);
            const auto before = counted::scalar_allocations();
            const auto extra = refuse ? std::span{&invalid, 1} : std::span<const map::membership_bound_request>{};
            map::query_cold_membership(cold, frame, refuse ? point : above, extra, &shared, false, false, scratch,
                                       answer);
            const auto status = answer.observation.status;
            const auto hidden = !answer.observation.selected;
            ask_room();
            const auto after = counted::scalar_allocations();
            CHECK(status == (refuse ? map::membership_status::invalid : map::membership_status::outside));
            CHECK(hidden);
            CHECK(after == before);
            REQUIRE(answer.observation.selected);
            CHECK(map::filled(answer.observation.selected).path == original.path);
        }

        const auto next = fixture.centres[1];
        const map::exact_point short_point{next.x, point.y, next.z};
        const auto short_frame = map::cold_presentation(fp, fixture.view.scope, short_point);
        const auto short_column = map::query_cold_membership(cold, short_frame, short_point, {}, nullptr, true);
        const auto long_column = map::query_cold_membership(cold, frame, point, {}, nullptr, true);
        REQUIRE(short_column.prepared);
        REQUIRE(long_column.prepared);
        REQUIRE(!short_column.column.empty());
        REQUIRE(long_column.column.size() > short_column.column.size());
        const auto ask_long = [&] {
            map::query_cold_membership(cold, frame, point, {}, &map::filled(long_column.prepared), true, false, scratch,
                                       answer);
        };
        ask_long();
        const auto before = counted::scalar_allocations();
        map::query_cold_membership(cold, short_frame, short_point, {}, &map::filled(short_column.prepared), true, false,
                                   scratch, answer);
        const auto short_size = answer.column.size();
        ask_long();
        const auto after = counted::scalar_allocations();
        CHECK(short_size == short_column.column.size());
        CHECK(answer.column.size() == long_column.column.size());
        CHECK(after == before);
    }

} // TEST_SUITE
