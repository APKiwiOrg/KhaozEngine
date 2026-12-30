#include "nav_grid_fixture.hpp"
#include "worlddata/nav/search_bound.hpp"

#include <array>
#include <cmath>
#include <limits>

using namespace khaoz::worlddata::nav;
using nav_test::ask;
using nav_test::check_route;
using nav_test::grid_map;
using nav_test::grid_world;

namespace {

constexpr auto walk = KHAOZ_NAV_WAYPOINT_WALK;
constexpr auto hop = KHAOZ_NAV_WAYPOINT_HOP;
constexpr auto drop = KHAOZ_NAV_WAYPOINT_DROP;
constexpr auto complete = KHAOZ_NAV_STATUS_COMPLETE;
constexpr auto partial = KHAOZ_NAV_STATUS_PARTIAL;
constexpr auto unreachable = KHAOZ_NAV_STATUS_UNREACHABLE;

// A goal that takes every cell of its square, for a body that reaches as far as that.
khaoz_nav_question to_region(khaoz_nav_question question, khaoz_nav_vector target, float range) {
    question.goal = {};
    question.goal.kind = KHAOZ_NAV_GOAL_REACH_POINT;
    question.goal.anchor = question.goal.target = target;
    question.goal.body_radius = 0.1F;
    question.goal.body_half_height = 0.1F;
    question.goal.range = range;
    question.goal.extent = range + 0.1F;
    return question;
}

} // namespace

TEST_SUITE("nav_grids") {

    TEST_CASE("a snap takes the first ring with an open cell, its nearest centre and the earlier cell of a tie") {
        grid_map map;
        map.add(9, 9);
        for (int z = 2; z <= 6; ++z)
            for (int x = 2; x <= 6; ++x)
                map.close(x, z);
        const auto cell_at = [&](khaoz_nav_vector feet, float snap_radius) {
            const auto start = grid_world(map).start(feet, snap_radius);
            return std::array{start.cell.x, start.cell.z};
        };
        const std::array none{-1, -1};
        // All sixteen cells of the second ring are closed, so nothing below three cells finds one.
        CHECK(cell_at({4.5F, 0.0F, 4.5F}, 2.0F) == none);
        CHECK(cell_at({4.5F, 0.0F, 4.5F}, 2.1F) == std::array{4, 1});
        // Four cells tie from the middle. Z decides, then X.
        map.set(3, 4, 100);
        map.set(5, 4, 100);
        CHECK(cell_at({4.5F, 0.0F, 4.5F}, 1.0F) == std::array{3, 4});
        map.set(4, 5, 100);
        map.set(4, 3, 100);
        CHECK(cell_at({4.5F, 0.0F, 4.5F}, 1.0F) == std::array{4, 3});
        CHECK(cell_at({4.6F, 0.0F, 4.5F}, 1.0F) == std::array{5, 4});
        // A corner of the first ring wins over a nearer centre of the second one.
        grid_map corner;
        corner.add(9, 9);
        for (int z = 3; z <= 5; ++z)
            for (int x = 3; x <= 5; ++x)
                corner.close(x, z);
        corner.set(5, 5, 100);
        const auto start = grid_world(corner).start({4.01F, 0.0F, 4.01F}, 3.0F);
        CHECK(start.cell.x == 5);
        CHECK(start.cell.z == 5);
    }

    TEST_CASE("a snap measures the body and reads its radius like the managed cast") {
        grid_map map;
        map.add(5, 1);
        map.close(1, 0);
        map.set(2, 0, 1);
        const grid_world world(map);
        const khaoz_nav_vector closed{1.6F, 0.0F, 0.5F};
        CHECK(world.start(closed, 1.0F).cell.x == 2);
        CHECK(world.start(closed, 1.0F, 0.5F).cell.x == 2);
        CHECK(world.start(closed, 1.0F, 0.51F).cell.x == 0);
        CHECK(world.start(closed, 1.0F, -3.0F).cell.x == 2);
        const auto nan = std::numeric_limits<float>::quiet_NaN();
        CHECK_FALSE(world.start(closed, 1.0F, nan).found);
        // No radius is less than a cell below zero, and it still looks at the point's own cell.
        const khaoz_nav_vector open{3.5F, 0.0F, 0.5F};
        CHECK(world.start(open, -0.5F).cell.x == 3);
        CHECK(world.start(open, nan).cell.x == 3);
        CHECK_FALSE(world.start(open, -1.0F).found);
        CHECK_FALSE(world.start({nan, 0.0F, 0.5F}, 3.0F).found);
    }

    TEST_CASE("a snap without an end stops where the cells leave the range of an int") {
        grid_map map;
        map.add(3, 3);
        const grid_world world(map);
        const auto infinity = std::numeric_limits<float>::infinity();
        CHECK_FALSE(world.start({2147483520.0F, 0.0F, 0.5F}, infinity).found);
        CHECK_FALSE(world.start({-2147483520.0F, 0.0F, 0.5F}, infinity).found);
        CHECK_FALSE(world.start({infinity, 0.0F, 0.5F}, infinity).found);
        CHECK_FALSE(world.start({-infinity, 0.0F, 0.5F}, infinity).found);
        const auto left = world.start({-50.5F, 0.0F, 1.5F}, infinity);
        CHECK(std::array{left.cell.x, left.cell.z} == std::array{0, 1});
        CHECK(world.start({-50.5F, 0.0F, 1.5F}, 51.0F).found);
        CHECK_FALSE(world.start({-50.5F, 0.0F, 1.5F}, 50.0F).found);
    }

    TEST_CASE("a snap looks at each cell of the grid once at most, however far it may go") {
        grid_map map;
        map.add(3, 3);
        for (int z = 0; z < 3; ++z)
            for (int x = 0; x < 3; ++x)
                map.close(x, z);
        const grid_world world(map);
        const auto infinity = std::numeric_limits<float>::infinity();
        const khaoz_nav_vector middle{1.5F, 0.0F, 1.5F};
        const khaoz_nav_vector beside{-20.5F, 0.0F, 9.5F};
        const auto cells = [&](khaoz_nav_vector from, float snap_radius) {
            const auto answer = ask(world.to(from, middle, {snap_radius})).answer;
            CHECK(answer.status == unreachable);
            return answer.work_spent / 2;
        };
        CHECK(cells(middle, 0.0F) == 1);
        CHECK(cells(middle, 1.0F) == 9);
        CHECK(cells(middle, infinity) == 9);
        CHECK(cells(beside, 20.0F) == 0);
        CHECK(cells(beside, 21.0F) == 3);
        CHECK(cells(beside, infinity) == 9);
    }

    TEST_CASE("a snap down a long narrow grid passes the rows that no side of a ring touches") {
        // Half a million million such rows lie between the ends. Looking at each would never end.
        constexpr int rows = 1'000'000;
        grid_map map;
        map.add(1, rows);
        for (int z = 0; z < rows - 1; ++z)
            map.close(0, z);
        const auto start = grid_world(map).start({0.5F, 0.0F, 0.5F}, std::numeric_limits<float>::infinity());
        CHECK(start.cell.z == rows - 1);
    }

    TEST_CASE("a goal in sight is one waypoint without a search and keeps its place only in its own cell") {
        grid_map map;
        map.add(8, 5);
        map.close(6, 2);
        const grid_world world(map);
        const auto seen = ask(world.to({0.9F, 0.0F, 0.1F}, {4.25F, 0.0F, 3.75F}));
        check_route(seen, complete, {{4.25F, 3.75F, 0, walk}});
        CHECK(seen.answer.expanded_cells == 0);
        CHECK(seen.answer.raw_waypoint_count == 1);
        // From the centre of the start cell.
        CHECK(seen.answer.price == std::sqrt(3.75 * 3.75 + 3.25 * 3.25));
        const auto snapped = ask(world.to({0.5F, 0.0F, 2.5F}, {6.2F, 0.0F, 2.6F}, {1.0F}));
        check_route(snapped, complete, {{5.5F, 2.5F, 0, walk}});
        CHECK(ask(world.to({0.5F, 0.0F, 2.5F}, {6.2F, 0.0F, 2.6F})).answer.status == unreachable);
    }

    TEST_CASE("a line through a corner asks the cell along X and never the two at its ends") {
        for (const bool along_x : {true, false}) {
            CAPTURE(along_x);
            grid_map map;
            map.add(3, 3);
            if (along_x)
                map.close(2, 1);
            else
                map.close(1, 2);
            const auto answer = ask(grid_world(map).to({1.5F, 0.0F, 1.5F}, {2.5F, 0.0F, 2.5F}));
            CHECK(answer.answer.status == complete);
            CHECK((answer.answer.expanded_cells == 0) == !along_x);
        }
    }

    TEST_CASE("a diagonal step measures the body in both cells beside it") {
        for (const bool along_x : {true, false}) {
            CAPTURE(along_x);
            grid_map map;
            map.add(2, 2);
            map.set(along_x ? 1 : 0, along_x ? 0 : 1, 1);
            const grid_world world(map);
            auto question = to_region(world.to({0.5F, 0.0F, 0.5F}, {}), {1.5F, 0.0F, 1.5F}, 0.0F);
            question.radius = 0.4F;
            CHECK(ask(question).answer.price == static_cast<double>(std::sqrt(2.0F)));
            question.radius = 0.6F;
            const auto around = ask(question);
            CHECK(around.answer.price == 2.0);
            CHECK(around.route.front().x == (along_x ? 0.5F : 1.5F));
        }
    }

    TEST_CASE("a link is taken only when the body fits where it lands") {
        grid_map map;
        map.add(7, 1);
        for (int x = 1; x <= 5; ++x)
            map.close(x, 0);
        map.set(6, 0, 1);
        map.join({0, 0, 0}, {0, 6, 0}, 4.0F, KHAOZ_NAV_LINK_HOP);
        const grid_world world(map);
        const khaoz_nav_vector from{0.5F, 0.0F, 0.5F};
        auto question = to_region(world.to(from, {}), {6.5F, 0.0F, 0.5F}, 0.0F);
        check_route(ask(question), complete, {{0.5F, 0.5F, 0, walk}, {6.5F, 0.5F, 0, hop}});
        question.walk_only = 1;
        CHECK(ask(question).answer.status == unreachable);
        question.walk_only = 0;
        question.radius = 0.6F;
        CHECK(ask(question).answer.status == unreachable);
    }

    TEST_CASE("the pull keeps the farthest cell in sight and moves only the end of a finished route") {
        grid_map map;
        map.add(7, 7);
        for (int z = 0; z < 5; ++z)
            map.close(3, z);
        const grid_world world(map);
        const auto whole = ask(world.to({0.5F, 0.0F, 0.5F}, {6.3F, 0.0F, 0.2F}));
        check_route(whole, complete, {{2.5F, 5.5F, 0, walk}, {4.5F, 5.5F, 0, walk}, {6.3F, 0.2F, 0, walk}});
        CHECK(whole.answer.raw_waypoint_count > whole.route.size());
        CHECK(whole.answer.straightened == 1);
        for (int z = 5; z < 7; ++z)
            map.close(3, z);
        const grid_world walled(map);
        const auto nearest = ask(walled.to({0.5F, 0.0F, 6.5F}, {6.3F, 0.0F, 3.2F}));
        CHECK(nearest.answer.status == partial);
        CHECK(nearest.route.back().x == 2.5F);
        CHECK(nearest.route.back().z == 3.5F);
    }

    TEST_CASE("the pull never passes a stair, a hop or a drop, and marks each landing") {
        for (const auto kind : {KHAOZ_NAV_LINK_STAIR, KHAOZ_NAV_LINK_HOP, KHAOZ_NAV_LINK_DROP}) {
            CAPTURE(kind);
            grid_map map;
            map.add(9, 1, {}, 3.0F);
            map.add(9, 1);
            map.join({0, 4, 0}, {1, 5, 0}, 4.0F, kind);
            const grid_world world(map);
            const uint32_t landing = kind == KHAOZ_NAV_LINK_HOP ? hop : kind == KHAOZ_NAV_LINK_DROP ? drop : walk;
            check_route(ask(world.to({0.5F, 3.0F, 0.5F}, {8.75F, 0.0F, 0.5F})), complete,
                        {{4.5F, 0.5F, 0, walk}, {5.5F, 0.5F, 1, landing}, {8.75F, 0.5F, 1, walk}});
            // The goal beside a drop's landing makes up for the waypoint that the pull took.
            const auto beside = ask(world.to({2.5F, 3.0F, 0.5F}, {5.75F, 0.0F, 0.5F}));
            CHECK(beside.answer.straightened == 1);
            CHECK(ask(world.to({3.5F, 3.0F, 0.5F}, {5.75F, 0.0F, 0.5F})).answer.straightened == 0);
        }
    }

    TEST_CASE("a goal in the cell of a landing moves a stair and a hop and follows a drop") {
        grid_map map;
        map.add(6, 1, {}, 3.0F);
        map.add(6, 1);
        const khaoz_nav_vector from{4.5F, 3.0F, 0.5F};
        const khaoz_nav_vector beside{5.75F, 0.0F, 0.5F};
        map.join({0, 4, 0}, {1, 5, 0}, 4.0F, KHAOZ_NAV_LINK_HOP);
        check_route(ask(grid_world(map).to(from, beside)), complete, {{5.75F, 0.5F, 1, hop}});
        map.links.clear();
        map.join({0, 4, 0}, {1, 5, 0}, 4.0F, KHAOZ_NAV_LINK_DROP);
        const grid_world world(map);
        check_route(ask(world.to(from, beside)), complete,
                    {{4.5F, 0.5F, 0, walk}, {5.5F, 0.5F, 1, drop}, {5.75F, 0.5F, 1, walk}});
        check_route(ask(world.to(from, {5.5F, 0.0F, 0.5F})), complete, {{4.5F, 0.5F, 0, walk}, {5.5F, 0.5F, 1, drop}});
    }

    TEST_CASE("a route within one cell ends at the exact goal without a line of sight") {
        grid_map map;
        map.add(6, 1);
        // The bound is below one, so nothing goes straight.
        map.join({0, 0, 0}, {0, 5, 0}, 1.0F, KHAOZ_NAV_LINK_HOP);
        const auto answer = ask(grid_world(map).to({2.1F, 0.0F, 0.5F}, {2.9F, 0.0F, 0.4F}));
        check_route(answer, complete, {{2.9F, 0.4F, 0, walk}});
        CHECK(answer.answer.expanded_cells == 1);
        CHECK(answer.answer.price == 0.0);
    }

    TEST_CASE("the price bound takes the next lower double of a cheap link and counts one on a closed cell") {
        grid_map map;
        map.add(8, 1);
        const auto scale = [&] { return grid_world(map).view.hold()->owner->bound->scale(); };
        CHECK(scale() == 1.0);
        map.join({0, 0, 0}, {0, 3, 0}, 1.0F, KHAOZ_NAV_LINK_HOP);
        CHECK(scale() == std::nextafter(1.0 / 3.0, 0.0));
        map.close(7, 0);
        map.join({0, 0, 0}, {0, 7, 0}, 1.0F, KHAOZ_NAV_LINK_HOP);
        CHECK(scale() == std::nextafter(1.0 / 7.0, 0.0));
        map.join({0, 0, 0}, {0, 1, 0}, std::numeric_limits<float>::infinity(), KHAOZ_NAV_LINK_HOP);
        CHECK(scale() == 0.0);
        CHECK(ask(grid_world(map).to({0.5F, 0.0F, 0.5F}, {5.5F, 0.0F, 0.5F})).answer.price == 3.0);
    }

    TEST_CASE("layers of different frames walk at their own price under one bound in the world") {
        grid_map map;
        map.add(6, 1, {1.0F, 0.0F, 0.0F, 0.0F}, 3.0F);
        map.add(6, 1, {0.5F, 6.0F, 0.0F, 0.0F});
        map.join({0, 5, 0}, {1, 0, 0}, 1.0F, KHAOZ_NAV_LINK_STAIR);
        const grid_world world(map);
        const auto& bound = *world.view.hold()->owner->bound;
        CHECK_FALSE(bound.shared_frame());
        CHECK(bound.walking(0).orthogonal == 1.0F);
        CHECK(bound.walking(1).orthogonal == 0.5F);
        const auto answer = ask(world.to({0.5F, 3.0F, 0.5F}, {8.75F, 0.0F, 0.25F}));
        check_route(answer, complete, {{5.5F, 0.5F, 0, walk}, {6.25F, 0.25F, 1, walk}, {8.75F, 0.25F, 1, walk}});
        CHECK(answer.answer.price == 5.0 + 1.0 + 5 * 0.5);
        // Each region cell is as near as the edge of the square, so the first one in the way ends the search.
        const auto region = ask(to_region(world.to({0.5F, 3.0F, 0.5F}, {}), {8.25F, 0.0F, 0.25F}, 0.6F));
        CHECK(region.answer.status == complete);
        CHECK(region.route.back().x == 7.75F);
        CHECK(region.answer.price == 5.0 + 1.0 + 3 * 0.5);
        // The estimate takes each layer's own centres, so the way back along a row opens nothing beside it.
        grid_map apart;
        apart.add(1, 1, {}, 3.0F);
        apart.add(12, 9, {0.5F, 100.0F, 0.0F, 0.0F});
        const auto back =
            ask(to_region(grid_world(apart).to({105.75F, 0.0F, 2.25F}, {}), {100.25F, 0.0F, 2.25F}, 0.0F));
        CHECK(back.answer.status == complete);
        CHECK(back.answer.expanded_cells == 12);
        // Rounded centres of a turned layer lie farther apart than a step costs.
        map.add(12, 12, {0.3F, 50.0F, 20.0F, 0.6F}, 6.0F);
        CHECK(grid_world(map).view.hold()->owner->bound->scale() < 1.0);
    }

    TEST_CASE("a guarded map keeps its exits, its radius and raw routes from the cell of each end") {
        grid_map map;
        map.add(5, 1);
        map.radius = 0.25;
        map.decide(1);
        const grid_world world(map);
        const auto route = ask(world.to({0.9F, 0.0F, 0.5F}, {3.1F, 0.0F, 0.5F}, {3.0F, 0.25F}));
        check_route(route, complete, {{1.5F, 0.5F, 0, walk}, {2.5F, 0.5F, 0, walk}, {3.5F, 0.5F, 0, walk}});
        CHECK(ask(world.to({3.5F, 0.0F, 0.5F}, {0.5F, 0.0F, 0.5F}, {3.0F, 0.25F})).answer.status == unreachable);
        CHECK(ask(world.to({0.5F, 0.0F, 0.5F}, {3.5F, 0.0F, 0.5F}, {3.0F, 0.3F})).answer.reason ==
              KHAOZ_NAV_REASON_RADIUS);
        // The graph accepts the blocked cell, which stays closed all the same, and no snap leaves it.
        map.close(2, 0);
        const grid_world closed(map);
        CHECK(ask(closed.to({2.5F, 0.0F, 0.5F}, {3.5F, 0.0F, 0.5F}, {3.0F, 0.25F})).answer.status == unreachable);
        CHECK(ask(closed.to({0.5F, 0.0F, 0.5F}, {3.5F, 0.0F, 0.5F}, {3.0F, 0.25F})).answer.status == partial);
    }

    TEST_CASE("guarded layers may lie in different frames") {
        grid_map map;
        map.add(2, 1);
        map.add(2, 1, {0.5F, 2.0F, 0.0F, 0.0F});
        map.decide(1);
        map.join({0, 1, 0}, {1, 0, 0}, 0.25F, KHAOZ_NAV_LINK_STAIR);
        const auto answer = ask(grid_world(map).to({0.5F, 0.0F, 0.5F}, {2.75F, 0.0F, 0.25F}));
        CHECK(answer.answer.price == 1.75);
        check_route(answer, complete, {{1.5F, 0.5F, 0, walk}, {2.25F, 0.25F, 1, walk}, {2.75F, 0.25F, 1, walk}});
    }

    TEST_CASE("chosen cells cost the walk over their square and must be open cells in it") {
        grid_map map;
        map.add(6, 3);
        map.close(3, 1);
        const grid_world world(map);
        auto question = world.to({0.5F, 0.0F, 1.5F}, {4.5F, 0.0F, 1.5F});
        question.goal.kind = KHAOZ_NAV_GOAL_CELLS;
        question.goal.extent = 1.0F;
        const auto choose = [&](std::vector<khaoz_nav_cell> cells) {
            question.goal.cell_count = static_cast<uint32_t>(cells.size());
            nav_test::reply result;
            result.route.resize(16);
            auto batch = nav_test::batch_of(&question, &result.answer, 1, result.route.data(), 16);
            batch.cells = cells.data();
            batch.cell_count = static_cast<uint32_t>(cells.size());
            REQUIRE(khaoz_nav_find_paths(&batch) == KHAOZ_OK);
            result.route.resize(result.answer.waypoint_count);
            return result;
        };
        const auto found = choose({{0, 5, 1, {}}, {0, 4, 2, {}}});
        CHECK(found.answer.status == complete);
        CHECK(found.route.back().x == 4.5F);
        CHECK(found.route.back().z == 2.5F);
        const auto none = choose({});
        CHECK(none.answer.status == unreachable);
        // One snap, one box and the twelve cells of the padded square.
        CHECK(none.answer.work_spent == 2 + 2 + 12 * 4);
        CHECK(choose({{0, 3, 1, {}}}).answer.reason == KHAOZ_NAV_REASON_CELLS);
        CHECK(choose({{0, 5, 1, {}}, {0, 5, 1, {}}}).answer.reason == KHAOZ_NAV_REASON_CELLS);
        CHECK(choose({{0, 1, 1, {}}}).answer.reason == KHAOZ_NAV_REASON_CELLS);
    }

    TEST_CASE("a start that rounds into another cell is searched from there, also from a closed one") {
        constexpr float origin = 16'777'216.0F;
        grid_map map;
        map.add(7, 1, {1.0F, origin, 0.0F, 0.0F});
        for (const int x : {0, 2, 4, 5})
            map.close(x, 0);
        // The centre of cell 1 rounds into the closed cell 2, and cell 3 is still its neighbour.
        const grid_world world(map);
        CHECK(world.start({origin + 2.0F, 0.0F, 0.5F}, 3.0F).cell.x == 2);
        const auto answer =
            ask(to_region(world.to({origin + 2.0F, 0.0F, 0.5F}, {}, {3.0F}), {origin + 6.0F, 0.0F, 0.5F}, 0.0F));
        check_route(answer, partial, {{origin + 4.0F, 0.5F, 0, walk}});
        // Past the end of its row the index of the cell names the first one of the next row.
        grid_map wrapped;
        wrapped.add(2, 2, {1.0F, origin, 0.0F, 0.0F});
        wrapped.close(0, 0);
        const grid_world rows(wrapped);
        CHECK(rows.start({origin + 2.0F, 0.0F, 0.5F}, 1.0F).cell.x == 2);
        const auto next_row =
            ask(to_region(rows.to({origin + 2.0F, 0.0F, 0.5F}, {}, {1.0F}), {origin, 0.0F, 1.5F}, 0.0F));
        CHECK(next_row.answer.status == complete);
        CHECK(next_row.answer.expanded_cells == 1);
        // Past the last row it names nothing.
        const auto nowhere =
            ask(to_region(rows.to({origin + 2.0F, 0.0F, 1.5F}, {}, {1.0F}), {origin, 0.0F, 1.5F}, 0.0F));
        CHECK(nowhere.answer.status == unreachable);
    }

    TEST_CASE("a height that is not a number keeps every distance to it unordered") {
        for (const bool at_start : {true, false}) {
            CAPTURE(at_start);
            grid_map map;
            const int width = at_start ? 3 : 4;
            map.add(width, 1);
            map.close(width - 2, 0);
            map.grids[0].heights[at_start ? 0 : 1] = std::numeric_limits<float>::quiet_NaN();
            const grid_world world(map);
            const auto end = static_cast<float>(width) - 0.5F;
            for (const auto& question : {world.to({0.5F, 0.0F, 0.5F}, {end, 0.0F, 0.5F}),
                                         to_region(world.to({0.5F, 0.0F, 0.5F}, {}), {end, 0.0F, 0.5F}, 0.0F)}) {
                const auto answer = ask(question);
                CHECK(answer.answer.status == unreachable);
                CHECK(answer.answer.certified == 0);
                CHECK(answer.answer.expanded_cells == static_cast<uint32_t>(width - 2));
            }
        }
    }

    TEST_CASE("a corner that no step passes still joins two parts for the proof") {
        grid_map map;
        map.add(4, 2);
        map.close(0, 1);
        map.close(1, 0);
        map.close(2, 0);
        map.close(2, 1);
        // Cells (0, 0) and (1, 1) touch at a closed corner. Nothing walks there, but the labels join them.
        const auto answer = ask(grid_world(map).to({0.5F, 0.0F, 0.5F}, {3.5F, 0.0F, 0.5F}));
        CHECK(answer.answer.status == unreachable);
        CHECK(answer.answer.certified == 0);
        CHECK(answer.answer.expanded_cells == 1);
    }

    TEST_CASE("a question stops at any limit within one step and ends with the same answer") {
        grid_map map;
        map.add(12, 9, {}, 2.0F);
        map.add(12, 9);
        for (int z = 1; z < 9; ++z)
            map.close(4, z);
        map.join({0, 10, 8}, {1, 9, 4}, 1.5F, KHAOZ_NAV_LINK_DROP);
        const grid_world world(map);
        const auto point = world.to({3.5F, 2.0F, 8.5F}, {1.25F, 0.0F, 7.75F}, {2.0F, 0.4F});
        const auto seen = world.to({5.5F, 0.0F, 0.5F}, {11.5F, 0.0F, 8.5F});
        const auto snapped = world.to({-0.6F, 2.0F, 6.5F}, {8.5F, 2.0F, 2.5F}, {4.0F});
        for (const auto& question : {point, seen, snapped, to_region(point, {2.0F, 0.0F, 7.0F}, 1.0F)}) {
            const auto whole = ask(question);
            CAPTURE(question.start.x);
            CAPTURE(static_cast<int>(question.goal.kind));
            CAPTURE(whole.answer.expanded_cells);
            REQUIRE(whole.answer.status == complete);
            for (const uint32_t limit : {1u, 7u, 64u}) {
                CAPTURE(limit);
                auto sliced = question;
                sliced.work_limit = limit;
                uint64_t spent = 0;
                auto part = ask(sliced);
                sliced.resume = 1;
                for (;; part = ask(sliced)) {
                    CHECK(part.answer.work_spent <= std::max(limit, 7u));
                    spent += part.answer.work_spent;
                    if (part.answer.state != KHAOZ_NAV_STATE_WORK_LIMIT)
                        break;
                    REQUIRE(part.answer.work_spent != 0);
                }
                CHECK(spent == whole.answer.work_spent);
                CHECK(nav_test::same_answer(part, whole));
            }
        }
    }

    TEST_CASE("a map without columns refuses what only columns can answer") {
        grid_map map;
        map.add(4, 4);
        const grid_world world(map);
        const khaoz_nav_vector feet{0.5F, 0.0F, 0.5F};
        auto question = world.to(feet, {3.5F, 0.0F, 3.5F});
        question.straighten = 1;
        CHECK(ask(question).answer.reason == KHAOZ_NAV_REASON_MAP);
        khaoz_worldstore_token dry = 0;
        CHECK(khaoz_nav_map_exclude(world.view.value, 1, &dry) == KHAOZ_ERROR_UNSUPPORTED);
        // Chosen cells need their square, which bounds the price between frames.
        question.straighten = 0;
        question.goal.kind = KHAOZ_NAV_GOAL_CELLS;
        question.goal.extent = -1.0F;
        CHECK(ask(question).answer.reason == KHAOZ_NAV_REASON_GOAL);
        map.grids[0].heights.clear();
        const grid_world flat(map);
        CHECK(ask(to_region(flat.to(feet, {}), {3.5F, 0.0F, 3.5F}, 0.0F)).answer.reason == KHAOZ_NAV_REASON_GOAL);
        check_route(ask(flat.to(feet, {3.5F, 9.0F, 3.5F})), complete, {{3.5F, 3.5F, 0, walk}});
        // One layer with a graph and one without fit no kind of map.
        grid_map mixed;
        mixed.add(2, 2);
        mixed.decide(0);
        mixed.add(2, 2);
        khaoz_worldstore_token none = 0;
        CHECK(mixed.create(none) == KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
