#include "failing_allocations.hpp"
#include "nav_answer_judge.hpp"
#include "nav_grid_fixture.hpp"
#include "nav_search_fixture.hpp"
#include "nav_world_fixture.hpp"
#include "worlddata/nav/path_world_store.hpp"
#include "worlddata/nav/route_query.hpp"

#include <new>

using namespace khaoz::worlddata::nav;

TEST_SUITE("nav_search_allocations") {

    TEST_CASE("warmed searches allocate nothing and reuse the same workspace after abandonment and a different map") {
        nav_test::search_map long_input(150, 1);
        for (int x = 0; x < 149; ++x)
            long_input.exits[0][long_input.index(x, 0)] = 1;
        long_input.links = {{0, 0, 0, 0, 2, 0, 5.0F, 0, KHAOZ_NAV_LINK_HOP, 0, {}}};
        const auto long_map = long_input.make();
        nav_test::search_map other_input(2, 1);
        other_input.exits[0][0] = 1;
        other_input.links = {{0, 0, 0, 0, 1, 0, 0.5F, 0, KHAOZ_NAV_LINK_HOP, 0, {}}};
        const auto other_map = other_input.make();
        search_workspace workspace;
        ground_search search(workspace);
        const auto long_request = nav_test::question(long_map, {0, 0, 0}, {0, 149, 0});
        const auto first = nav_test::run(search, long_map, long_request);
        REQUIRE(first.status == search_status::complete);
        const auto capacity = workspace.storage_bytes();
        const auto before = khaoz::test::scalar_allocations();
        const auto second = nav_test::run(search, long_map, long_request);
        const auto after = khaoz::test::scalar_allocations();
        CHECK(second.price == 149.0);
        CHECK(after == before);
        CHECK(workspace.storage_bytes() == capacity);

        search.begin(long_map, long_request);
        search.run(300);
        REQUIRE(search.result().state == search_state::work_limit);
        const auto alternate = nav_test::question(other_map, {0, 0, 0}, {0, 1, 0});
        const auto result = nav_test::run(search, other_map, alternate);
        CHECK(result.status == search_status::complete);
        CHECK(result.price == 0.5);
        REQUIRE(result.route.size() == 2);
        CHECK(result.route.back().incoming == incoming_edge::hop);
        CHECK(workspace.storage_bytes() == capacity);

        const auto short_request = nav_test::question(long_map, {0, 0, 0}, {0, 17, 0});
        const auto short_result = nav_test::run(search, long_map, short_request);
        CHECK(short_result.price == 17.0);
        CHECK(workspace.storage_bytes() == capacity);
    }

    TEST_CASE("a second equal batch allocates nothing through admission, search, slices and straightening") {
        nav_test::route_map ground(20, 12);
        for (int z = 0; z < 9; ++z)
            ground.close(9, z);
        nav_test::token map, dry;
        map.value = ground.create();
        ground.mark(3, 10, 4);
        REQUIRE(khaoz_nav_map_exclude(map.value, 4, &dry.value) == KHAOZ_OK);
        const nav_test::search_token first, second;
        std::array<khaoz_nav_cell, 9> cells{};
        uint32_t needed = 0;
        REQUIRE(khaoz_nav_list_cells(map.value, ground.feet(16, 2), 1.1F, cells.data(), 9, &needed) == KHAOZ_OK);
        REQUIRE(needed == 9);

        auto chosen = nav_test::point_question(map.value, second.value, ground.feet(2, 2), {});
        chosen.goal.kind = KHAOZ_NAV_GOAL_CELLS;
        chosen.goal.cell_count = needed;
        auto reach = nav_test::point_question(dry.value, first.value, ground.feet(2, 2), ground.feet(16, 3));
        reach.goal.kind = KHAOZ_NAV_GOAL_REACH_POINT;
        reach.goal.target = reach.goal.anchor;
        reach.goal.extent = 2.0F;
        reach.goal.range = 1.0F;
        reach.goal.body_radius = nav_test::body_radius;
        reach.goal.body_half_height = 0.9F;
        auto sliced = nav_test::point_question(map.value, first.value, ground.feet(2, 2), ground.feet(17, 9));
        sliced.work_limit = 500;
        auto resumed = sliced;
        resumed.resume = 1;
        resumed.work_limit = 0;
        const std::array questions{reach, chosen, sliced, resumed};

        std::array<khaoz_nav_answer, 4> answers{};
        std::array<khaoz_nav_waypoint, 256> waypoints{};
        auto batch = nav_test::batch_of(questions.data(), answers.data(), 4, waypoints.data(), 256);
        batch.cells = cells.data();
        batch.cell_count = needed;
        REQUIRE(khaoz_nav_find_paths(&batch) == KHAOZ_OK);
        REQUIRE(answers[0].state == KHAOZ_NAV_STATE_READY);
        REQUIRE(answers[1].state == KHAOZ_NAV_STATE_READY);
        REQUIRE(answers[2].state == KHAOZ_NAV_STATE_WORK_LIMIT);
        REQUIRE(answers[3].state == KHAOZ_NAV_STATE_READY);
        CHECK(answers[3].straightened == 1);
        const auto total = batch.waypoints_needed;

        const auto before = khaoz::test::scalar_allocations();
        const auto status = khaoz_nav_find_paths(&batch);
        const auto after = khaoz::test::scalar_allocations();
        CHECK(status == KHAOZ_OK);
        CHECK(after == before);
        CHECK(batch.waypoints_needed == total);
    }

    TEST_CASE("a second equal batch on a plain map allocates nothing through snaps, sight, search and pull") {
        nav_test::grid_map ground;
        ground.add(20, 12, {}, 3.0F);
        ground.add(20, 12, {0.5F, 1.0F, 0.0F, 0.3F});
        for (int z = 0; z < 9; ++z)
            ground.close(9, z);
        ground.join({0, 16, 3}, {1, 4, 4}, 2.0F, KHAOZ_NAV_LINK_DROP);
        const nav_test::grid_world world(ground);
        const nav_test::search_token other;
        const auto lower = world.view.hold()->owner->layers[1].feet(15, 9);
        auto across = world.to({2.5F, 3.0F, 2.5F}, lower, {2.0F, 0.4F});
        auto blocked = world.to({9.4F, 3.0F, 5.5F}, {12.2F, 3.0F, 6.1F}, {3.0F, 0.4F});
        auto sliced = across;
        sliced.search = other.value;
        sliced.work_limit = 90;
        auto resumed = sliced;
        resumed.resume = 1;
        resumed.work_limit = 0;
        const std::array questions{across, blocked, sliced, resumed};
        std::array<khaoz_nav_answer, 4> answers{};
        std::array<khaoz_nav_waypoint, 256> waypoints{};
        auto batch = nav_test::batch_of(questions.data(), answers.data(), 4, waypoints.data(), 256);
        REQUIRE(khaoz_nav_find_paths(&batch) == KHAOZ_OK);
        REQUIRE(answers[0].status == KHAOZ_NAV_STATUS_COMPLETE);
        REQUIRE(answers[0].straightened == 1);
        REQUIRE(answers[2].state == KHAOZ_NAV_STATE_WORK_LIMIT);
        REQUIRE(answers[3].state == KHAOZ_NAV_STATE_READY);

        const auto before = khaoz::test::scalar_allocations();
        const auto status = khaoz_nav_find_paths(&batch);
        const auto after = khaoz::test::scalar_allocations();
        CHECK(status == KHAOZ_OK);
        CHECK(after == before);
    }

    TEST_CASE("over blocks a second equal batch allocates nothing, and neither do starts, lines, heights and levels") {
        nav_test::level_map map(80, 12);
        map.fill(0, 0.0F);
        for (int z = 0; z < 9; ++z)
            map.at({0, 62, z}) = nav_test::gap;
        const nav_test::loaded_world loaded(map);
        const nav_test::world_token world(loaded.pieces);
        const nav_test::search_token search;
        const std::array ends{loaded.feet({0, 2, 2}), loaded.feet({0, 76, 3})};
        auto entire = nav_test::point_question(world.value(), search.value, ends[0], ends[1]);
        entire.radius = static_cast<float>(loaded.held.whole.bodies[0]->owner->body.radius);
        auto sliced = entire;
        sliced.work_limit = 500;
        auto resumed = entire;
        resumed.resume = 1;
        // A body that hangs over the gap first goes back.
        auto hanging = entire;
        hanging.start = loaded.feet({0, 62, 4});
        const auto stand = loaded.feet({0, 61, 4});
        hanging.start = {(hanging.start.x + stand.x) / 2.0F, stand.y, stand.z};
        const std::array questions{entire, sliced, resumed, hanging};
        std::array<khaoz_nav_answer, 4> answers{};
        std::array<khaoz_nav_waypoint, 256> waypoints{};
        std::array<khaoz_nav_waypoint_stand, 256> stands{};
        auto batch = nav_test::batch_of(questions.data(), answers.data(), 4, waypoints.data(), 256);
        REQUIRE(khaoz_nav_find_paths_on_stands(&batch, stands.data()) == KHAOZ_OK);
        REQUIRE(answers[0].status == KHAOZ_NAV_STATUS_COMPLETE);
        REQUIRE(answers[0].straightened == 1);
        REQUIRE(answers[1].state == KHAOZ_NAV_STATE_WORK_LIMIT);
        REQUIRE(answers[2].state == KHAOZ_NAV_STATE_READY);
        REQUIRE(answers[3].status == KHAOZ_NAV_STATUS_COMPLETE);

        std::array<khaoz_nav_cell, 2> cells{};
        std::array<uint8_t, 2> verdicts{};
        const khaoz_nav_segment line{ends[0], ends[1]};
        const khaoz_nav_segment to_the_stand{hanging.start, stand};
        const std::array points{khaoz_nav_rest_point{ends[0].x + 0.05F, ends[0].z, {2, 2, 0}},
                                khaoz_nav_rest_point{ends[1].x, ends[1].z + 0.05F, {76, 3, 0}}};
        std::array<khaoz_nav_rest, 2> rests{};
        const khaoz_nav_leg_body follower{{2, 2, 0}, 0.0F, 0.0F, {{76, 3, 0}, 0}, ends[1], 0, {}};
        std::array<khaoz_nav_stand, 2> under{};
        std::array<khaoz_nav_world_verdict, 2> levels{};
        const auto before = khaoz::test::scalar_allocations();
        const std::array statuses{
            khaoz_nav_find_paths_on_stands(&batch, stands.data()),
            khaoz_nav_find_starts(world.value(), ends.data(), 2, 0.0F, 0.0F, cells.data(), verdicts.data()),
            khaoz_nav_check_segments(world.value(), KHAOZ_NAV_SEGMENT_WALK, &line, 1, verdicts.data()),
            khaoz_nav_check_segments(world.value(), KHAOZ_NAV_SEGMENT_BACK, &to_the_stand, 1, verdicts.data()),
            khaoz_nav_rest_heights(world.value(), points.data(), 2, rests.data()),
            khaoz_nav_find_rests(world.value(), ends.data(), 2, rests.data(), verdicts.data()),
            khaoz_nav_world_stands_under(world.value(), ends.data(), 2, under.data(), levels.data()),
            khaoz_nav_world_check_levels(world.value(), &follower, 1, levels.data())};
        const auto after = khaoz::test::scalar_allocations();
        CHECK(std::ranges::count(statuses, KHAOZ_OK) == 8);
        CHECK(after == before);
        CHECK(rests[1].state == KHAOZ_NAV_REST_FOUND);
        CHECK(levels[0].verdict == KHAOZ_NAV_VERDICT_YES);
    }

    TEST_CASE("a count that ran out of memory loses no hold for the next one") {
        nav_test::level_map map(200, 5);
        map.fill(0, 0.0F);
        const nav_test::loaded_world loaded(map);
        const std::array removed{block_place{1, 0}, block_place{2, 0}};
        std::shared_ptr<world_budget> budget;
        std::vector<std::shared_ptr<world_hold>> routes;
        const auto prepare = [&] {
            routes.clear();
            budget = std::make_shared<world_budget>(default_old_block_bytes);
            const auto store = std::make_shared<path_world_store>(budget, loaded.world);
            const auto search = std::make_shared<route_query>();
            const auto before = store->select(0, 0, search);
            REQUIRE(store->change({}, removed));
            for (const auto place : removed) {
                const int x = place.x * block_side + 3;
                const auto end = loaded.feet({0, x + 5, 2});
                const std::array leg{raw_waypoint{{0, x + 5, 2}, end.x, end.z, incoming_edge::walk}};
                routes.push_back(store->keep_route(*before.pin, loaded.feet({0, x, 2}), leg));
            }
        };
        const auto count = [&] {
            bool failed = false;
            old_block_counts total;
            try {
                total = budget->counts();
            } catch (const std::bad_alloc&) {
                failed = true;
                total = budget->counts();
            }
            CHECK(total.routes == 2);
            CHECK(total.blocks == 2);
            return failed;
        };
        khaoz::test::fail_each_allocation(prepare, count);
    }
}
