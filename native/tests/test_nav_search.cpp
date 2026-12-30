#include "nav_search_fixture.hpp"

#include <algorithm>
#include <array>
#include <barrier>
#include <thread>

using namespace khaoz::worlddata::nav;
using nav_test::search_map;

TEST_SUITE("nav_search") {

    TEST_CASE("a directed tie takes the earlier exit and diagonal companions can refuse an admitted exit") {
        search_map input(2, 2);
        input.exits[0] = {5, 4, 1, 0};
        input.layers[0].exits = input.exits[0].data();
        const auto map = input.make();
        search_workspace workspace;
        ground_search search(workspace);
        const auto forward = nav_test::question(map, {0, 0, 0}, {0, 1, 1});
        auto result = nav_test::run(search, map, forward);
        REQUIRE(result.route.size() == 2);
        CHECK(result.route.front().cell == node{0, 1, 0});
        const auto back = nav_test::question(map, {0, 1, 1}, {0, 0, 0});
        CHECK(nav_test::run(search, map, back).status == search_status::unreachable);

        input.clearance[0][1] = 0;
        input.exits[0][0] = 16;
        input.exits[0][1] = 0;
        input.exits[0][2] = 0;
        const auto blocked = input.make();
        CHECK(nav_test::run(search, blocked, forward).status == search_status::unreachable);
    }

    TEST_CASE("the expansion limit counts a goal only when the queue may pop it") {
        search_map input(3, 1);
        input.exits[0][0] = 1;
        input.exits[0][1] = 1;
        const auto map = input.make();
        search_workspace workspace;
        ground_search search(workspace);
        auto request = nav_test::question(map, {0, 0, 0}, {0, 2, 0});
        constexpr std::array expected{search_status::unreachable, search_status::partial, search_status::complete};
        for (const auto limit : {0u, 2u, 3u}) {
            request.cell_limit = limit;
            search.begin(map, request);
            search_work work{};
            search.run(0, &work);
            const auto result = search.result();
            CHECK(result.status == expected[limit == 0 ? 0 : limit - 1]);
            CHECK(result.expanded == limit);
            CHECK(work[static_cast<std::size_t>(search_phase::pop)] == 4u * limit);
        }
    }

    TEST_CASE("the largest limit follows a corridor longer than a short index can count") {
        constexpr int width = 512, height = 140;
        search_map input(width, height);
        const auto at = [](int step) {
            const int z = step / width, x = step % width;
            return node{0, z % 2 == 0 ? x : width - 1 - x, z};
        };
        for (int step = 0; step < width * height; ++step) {
            const auto cell = at(step);
            const bool turns = step % width == width - 1;
            input.exits[0][input.index(cell.x, cell.z)] = turns ? 4 : cell.z % 2 == 0 ? 1 : 2;
        }
        const auto last = at(width * height - 1);
        input.exits[0][input.index(last.x, last.z)] = 0;
        const auto map = input.make();
        search_workspace workspace;
        ground_search search(workspace);
        const auto result =
            nav_test::run(search, map, nav_test::question(map, at(0), last, std::numeric_limits<uint32_t>::max()));
        CHECK(result.status == search_status::complete);
        CHECK(result.expanded == width * height);
        CHECK(result.price == width * height - 1);
        REQUIRE(result.route.size() == width * height - 1);
        CHECK(std::ranges::all_of(
            result.route, [&, step = 0](const raw_waypoint& point) mutable { return point.cell == at(++step); }));
    }

    TEST_CASE("a goal center that rounds outside the grid still gives the way to the closest cell") {
        constexpr float far_out = 8'388'608.0F;
        search_map input(2, 1);
        input.exits[0][0] = 1;
        input.layers[0].origin_x = far_out;
        const auto map = input.make();
        search_workspace workspace;
        ground_search search(workspace);
        auto request = nav_test::question(map, {0, 0, 0}, {0, 1, 0});
        request.goal.anchor.x = far_out + 1.0F;
        const auto result = nav_test::run(search, map, request);
        CHECK(result.status == search_status::partial);
        CHECK(result.expanded == 2);
        REQUIRE(result.route.size() == 1);
        CHECK(result.route.front().cell == node{0, 1, 0});
    }

    TEST_CASE("a goal that rounds to a negative cell is priced from there") {
        search_map input(3, 7);
        input.baked = false;
        input.exits[0][input.index(2, 4)] = 6;
        auto& layer = input.layers[0];
        layer.origin_x = 16'777'216.0F;
        layer.cell_yaw_cosine = layer.cell_yaw_sine = 0.70710677F;
        layer.box_yaw_cosine = layer.box_yaw_sine = 0.7071067811865476;
        const auto map = input.make();
        search_workspace workspace;
        ground_search search(workspace);
        auto request = nav_test::question(map, {0, 2, 4}, {0, 0, 0}, 2);
        request.goal.anchor = {16'777'212.0F, 0.0F, 4.5F};
        const auto result = nav_test::run(search, map, request);
        CHECK(result.expanded == 2);
        CHECK(result.status == search_status::unreachable);
    }

    TEST_CASE("a running search holds its map and a finished or refused one lets it go") {
        search_map input(3, 1);
        input.exits[0][0] = 1;
        input.exits[0][1] = 1;
        search_workspace workspace;
        ground_search search(workspace);
        auto map = input.make();
        const std::weak_ptr held = map.owner;
        const auto request = nav_test::question(map, {0, 0, 0}, {0, 2, 0});
        search.begin(map, request);
        search.run(1);
        map = {};
        CHECK_FALSE(held.expired());
        search.run();
        CHECK(held.expired());
        CHECK(search.result().status == search_status::complete);
        CHECK(search.result().route.size() == 2);

        auto other = input.make();
        const std::weak_ptr refused = other.owner;
        auto wrong = request;
        wrong.goal.kind = goal_kind::box;
        wrong.goal.body_radius = 1.0F;
        wrong.goal.body_half_height = 1.0F;
        wrong.goal.half_extents = {0.0F, 1.0F, 1.0F};
        search.begin(other, wrong);
        other = {};
        CHECK(refused.expired());
        CHECK(search.result().state == search_state::invalid_goal);
    }

    TEST_CASE("cheap links constrain the shared-frame bound and join weak components") {
        search_map input(12, 1);
        for (int x = 0; x < 4; ++x)
            input.exits[0][input.index(x, 0)] = 1;
        input.links = {{0, 0, 0, 0, 11, 0, 0.5F, 0, KHAOZ_NAV_LINK_HOP, 0, {}},
                       {0, 11, 0, 0, 4, 0, 0.5F, 0, KHAOZ_NAV_LINK_STAIR, 0, {}}};
        const auto map = input.make();
        search_workspace workspace;
        ground_search search(workspace);
        const auto request = nav_test::question(map, {0, 0, 0}, {0, 4, 0});
        const auto result = nav_test::run(search, map, request);
        REQUIRE(result.route.size() == 3);
        CHECK(result.price == 1.0);
        CHECK(result.route.front().cell == node{0, 0, 0});
        CHECK(result.route[1].incoming == incoming_edge::hop);
        CHECK(result.route[2].incoming == incoming_edge::stair);
        input.exits[0][0] = 0;
        const auto linked = input.make();
        const auto linked_result = nav_test::run(search, linked, request);
        CHECK(linked_result.status == search_status::complete);
        CHECK_FALSE(linked_result.certified);
    }

    TEST_CASE("a caller cell set is validated and resumes at every quota") {
        search_map input(4, 1);
        input.exits[0][0] = 1;
        input.exits[0][1] = 1;
        input.exits[0][2] = 1;
        const auto map = input.make();
        search_workspace workspace;
        ground_search search(workspace);
        auto request = nav_test::question(map, {0, 0, 0}, {0, 3, 0});
        const auto point = nav_test::run(search, map, request);
        REQUIRE(point.status == search_status::complete);
        request.goal.kind = goal_kind::cells;
        std::array cells{node{0, 3, 0}, node{0, 2, 0}};
        request.goal.cells = cells;
        search_work unlimited{};
        search.begin(map, request);
        search.run(0, &unlimited);
        REQUIRE(search.result().status == search_status::complete);
        const double price = search.result().price;
        for (const auto quota : {1u, 7u, 193u}) {
            search_work sliced{};
            search.begin(map, request);
            while (search.result().state == search_state::work_limit) {
                const auto spent = search.run(quota, &sliced);
                REQUIRE(spent != 0);
                CHECK(spent <= std::max(quota, 6u));
            }
            CHECK(sliced == unlimited);
            const auto result = search.result();
            REQUIRE(result.route.size() == 2);
            CHECK(result.route.back().cell == cells[1]);
            CHECK(result.price == price);
        }
        cells[1] = cells[0];
        CHECK(nav_test::run(search, map, request).state == search_state::invalid_goal);
        cells[1] = node{0, 4, 0};
        CHECK(nav_test::run(search, map, request).state == search_state::invalid_goal);
        input.exits[0][2] = 0;
        input.clearance[0][3] = 0;
        cells[1] = node{0, 2, 0};
        CHECK(nav_test::run(search, input.make(), request).state == search_state::invalid_goal);
    }

    TEST_CASE("different layer frames have a typed search refusal") {
        search_map input(1, 1, 2);
        input.layers[1].origin_x = 1.0F;
        const auto map = input.make();
        const auto request = nav_test::question(map, {0, 0, 0}, {1, 0, 0});
        search_workspace workspace;
        ground_search search(workspace);
        CHECK(nav_test::run(search, map, request).state == search_state::unsupported_frame);
    }

    TEST_CASE("two workspaces can search one shared map at the same time") {
        search_map input(80, 1);
        for (int x = 0; x < 79; ++x)
            input.exits[0][input.index(x, 0)] = 1;
        const auto map = input.make();
        std::array<search_status, 2> status{};
        std::array<double, 2> prices{};
        std::barrier ready(2);
        const auto search_to = [&](std::size_t index, int x) {
            search_workspace workspace;
            ground_search search(workspace);
            search.begin(map, nav_test::question(map, {0, 0, 0}, {0, x, 0}));
            ready.arrive_and_wait();
            search.run();
            ready.arrive_and_wait();
            const auto result = search.result();
            status[index] = result.status;
            prices[index] = result.price;
        };
        {
            const std::jthread first(search_to, 0, 79);
            const std::jthread second(search_to, 1, 45);
        }
        CHECK(status == std::array{search_status::complete, search_status::complete});
        CHECK(prices == std::array{79.0, 45.0});
    }
}
