#include "nav_route_fixture.hpp"

#include <array>
#include <functional>
#include <thread>

using namespace khaoz::worlddata::nav;
using nav_test::ask;
using nav_test::reply;
using nav_test::route_map;
using nav_test::search_token;

namespace {

// Open ground with a wall from the top, so a route has a corner that straightening keeps.
route_map walled_map() {
    route_map ground(14, 12);
    for (int z = 0; z < 9; ++z)
        ground.close(6, z);
    return ground;
}

struct world {
    route_map ground{walled_map()};
    nav_test::token view;
    search_token search;

    world() { view.value = ground.create(); }

    [[nodiscard]] khaoz_nav_question to(int x, int z) const {
        return nav_test::point_question(view.value, search.value, ground.feet(2, 2), ground.feet(x, z));
    }
};

std::vector<khaoz_nav_waypoint> part(const std::vector<khaoz_nav_waypoint>& waypoints, const khaoz_nav_answer& answer) {
    const auto first = waypoints.begin() + answer.first_waypoint;
    return {first, first + answer.waypoint_count};
}

} // namespace

TEST_SUITE("nav_route") {

    TEST_CASE("one batch runs several searches and one search answers its questions in turn") {
        world scene;
        const search_token other;
        auto second = scene.to(11, 2);
        second.search = other.value;
        auto third = scene.to(2, 9);
        std::array<khaoz_nav_cell, 2> cells{};
        uint32_t needed = 0;
        REQUIRE(khaoz_nav_list_cells(scene.view.value, scene.ground.feet(9, 2), 0.1F, cells.data(), 1, &needed) ==
                KHAOZ_OK);
        REQUIRE(khaoz_nav_list_cells(scene.view.value, scene.ground.feet(11, 10), 0.1F, cells.data() + 1, 1, &needed) ==
                KHAOZ_OK);
        auto chosen = scene.to(0, 0);
        chosen.goal.kind = KHAOZ_NAV_GOAL_CELLS;
        chosen.goal.anchor = {};
        chosen.goal.cell_count = 2;
        const std::array questions{scene.to(11, 2), second, third, chosen};

        std::array<khaoz_nav_answer, 4> answers{};
        std::vector<khaoz_nav_waypoint> waypoints(256);
        auto batch = nav_test::batch_of(questions.data(), answers.data(), 4, waypoints.data(), 256);
        batch.cells = cells.data();
        batch.cell_count = 2;
        REQUIRE(khaoz_nav_find_paths(&batch) == KHAOZ_OK);

        uint32_t next = 0;
        for (const auto& answer : answers) {
            REQUIRE(answer.state == KHAOZ_NAV_STATE_READY);
            CHECK(answer.status == KHAOZ_NAV_STATUS_COMPLETE);
            CHECK(answer.first_waypoint == next);
            next += answer.waypoint_count;
        }
        CHECK(batch.waypoints_needed == next);
        CHECK(answers[0].straightened == 1);
        CHECK(answers[0].waypoint_count < answers[0].raw_waypoint_count);
        CHECK(nav_test::same_route(part(waypoints, answers[0]), ask(scene.to(11, 2)).route));
        CHECK(nav_test::same_route(part(waypoints, answers[0]), part(waypoints, answers[1])));
        CHECK(nav_test::same_route(part(waypoints, answers[2]), ask(scene.to(2, 9)).route));
        // The first chosen cell is nearer in a straight line, the second nearer to walk.
        CHECK(waypoints[next - 1].x == cells[1].feet.x);
        CHECK(waypoints[next - 1].z == cells[1].feet.z);
    }

    TEST_CASE("a refused question names its rule and leaves its neighbours and its search alone") {
        world scene;
        route_map bare = walled_map();
        bare.starts.clear();
        bare.columns.clear();
        nav_test::token without_columns;
        {
            const auto floor = bare.surfaces.front().front();
            const khaoz_nav_layer layer{bare.width,
                                        bare.height,
                                        1.0F,
                                        0.0F,
                                        0.0F,
                                        0.0F,
                                        floor,
                                        floor,
                                        1.0F,
                                        0.0F,
                                        1.0,
                                        0.0,
                                        bare.clearance.front().data(),
                                        bare.surfaces.front().data(),
                                        nullptr,
                                        nullptr,
                                        nullptr};
            khaoz_nav_map_desc input{};
            input.byte_size = sizeof(input);
            input.abi_version = khaoz_native_abi_version();
            input.layers = &layer;
            input.layer_count = 1;
            input.body = {nav_test::body_radius, 1.8, 0.5, 0.4, 0, 0, 0, {}};
            REQUIRE(khaoz_nav_map_create(&input, &without_columns.value) == KHAOZ_OK);
        }
        route_map skewed(14, 12, {0.0F, 3.0F});
        skewed.origins[1] = 0.5F;
        nav_test::token mixed_frames;
        mixed_frames.value = skewed.create();
        route_map flat(14, 12, {0.0F, 3.0F});
        flat.heightless = 1;
        nav_test::token without_heights;
        without_heights.value = flat.create();
        std::array<khaoz_nav_cell, 2> cells{{{0, 9, 2, {}}, {0, 6, 2, {}}}};

        struct refused {
            khaoz_nav_reason reason;
            std::function<void(khaoz_nav_question&)> broken;
            bool met_by_the_search{};
        };
        const std::vector<refused> cases{
            {KHAOZ_NAV_REASON_VIEW, [](auto& q) { q.view = 0; }},
            {KHAOZ_NAV_REASON_SEARCH, [&](auto& q) { q.search = scene.view.value; }},
            {KHAOZ_NAV_REASON_MAP, [&](auto& q) { q.view = without_columns.value; }},
            {KHAOZ_NAV_REASON_MAP, [&](auto& q) { q.view = mixed_frames.value; }},
            {KHAOZ_NAV_REASON_QUESTION, [](auto& q) { q.walk_only = 2; }},
            {KHAOZ_NAV_REASON_QUESTION, [](auto& q) { q.reserved = 1; }},
            {KHAOZ_NAV_REASON_RADIUS, [](auto& q) { q.radius = 0.3F; }},
            {KHAOZ_NAV_REASON_GOAL, [](auto& q) { q.goal.kind = 5; }},
            {KHAOZ_NAV_REASON_GOAL,
             [](auto& q) {
                 q.goal.kind = KHAOZ_NAV_GOAL_REACH_POINT;
                 q.goal.body_radius = 0.25F;
                 q.goal.body_half_height = 0.9F;
                 q.goal.range = -1.0F;
             }},
            {KHAOZ_NAV_REASON_CELLS,
             [](auto& q) {
                 q.goal.kind = KHAOZ_NAV_GOAL_CELLS;
                 q.goal.first_cell = 1;
                 q.goal.cell_count = 2;
             }},
            // The second cell is closed, which the search meets.
            {KHAOZ_NAV_REASON_CELLS,
             [](auto& q) {
                 q.goal.kind = KHAOZ_NAV_GOAL_CELLS;
                 q.goal.cell_count = 2;
             },
             true},
            {KHAOZ_NAV_REASON_GOAL,
             [&](auto& q) {
                 q.view = without_heights.value;
                 q.goal.kind = KHAOZ_NAV_GOAL_REACH_POINT;
                 q.goal.target = q.goal.anchor;
                 q.goal.extent = 1.0F;
                 q.goal.range = 1.0F;
                 q.goal.body_radius = 0.25F;
                 q.goal.body_half_height = 0.9F;
             },
             true},
            {KHAOZ_NAV_REASON_NOTHING_TO_RESUME, [](auto& q) { q.resume = 1; }},
        };
        const auto good = ask(scene.to(11, 2));
        REQUIRE(good.answer.state == KHAOZ_NAV_STATE_READY);
        const search_token own, held;
        for (std::size_t i = 0; i < cases.size(); ++i) {
            CAPTURE(i);
            auto bad = scene.to(11, 2);
            bad.search = own.value;
            cases[i].broken(bad);
            const std::array questions{scene.to(11, 2), bad, scene.to(11, 2)};
            std::array<khaoz_nav_answer, 3> answers{};
            std::vector<khaoz_nav_waypoint> waypoints(256);
            auto batch = nav_test::batch_of(questions.data(), answers.data(), 3, waypoints.data(), 256);
            batch.cells = cells.data();
            batch.cell_count = 2;
            REQUIRE(khaoz_nav_find_paths(&batch) == KHAOZ_OK);
            CHECK(answers[1].state == KHAOZ_NAV_STATE_REFUSED);
            CHECK(answers[1].reason == static_cast<uint32_t>(cases[i].reason));
            CHECK(answers[1].waypoint_count == 0);
            CHECK(batch.waypoints_needed == 2 * good.answer.waypoint_count);
            for (const std::size_t neighbour : {std::size_t{0}, std::size_t{2}}) {
                REQUIRE(answers[neighbour].state == KHAOZ_NAV_STATE_READY);
                CHECK(nav_test::same_route(part(waypoints, answers[neighbour]), good.route));
            }

            // A refused start on a search that holds a question does not take the question from it.
            if (bad.resume != 0 || cases[i].reason == KHAOZ_NAV_REASON_SEARCH || cases[i].met_by_the_search)
                continue;
            auto stopped = scene.to(11, 2);
            stopped.search = held.value;
            stopped.work_limit = 1;
            REQUIRE(ask(stopped).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
            bad.search = held.value;
            REQUIRE(ask(bad).answer.state == KHAOZ_NAV_STATE_REFUSED);
            stopped.resume = 1;
            stopped.work_limit = 0;
            CHECK(nav_test::same_answer(ask(stopped), good));
        }
    }

    TEST_CASE("a route that does not fit waits in its search while its neighbours are written") {
        world scene;
        const search_token long_search;
        const auto first = ask(scene.to(2, 4));
        auto longest = scene.to(11, 2);
        longest.search = long_search.value;
        const auto second = ask(longest);
        const auto third = ask(scene.to(2, 6));
        REQUIRE(second.route.size() > third.route.size());

        const std::array questions{scene.to(2, 4), longest, scene.to(2, 6)};
        std::array<khaoz_nav_answer, 3> answers{};
        const auto capacity = static_cast<uint32_t>(first.route.size() + third.route.size());
        std::vector<khaoz_nav_waypoint> waypoints(capacity);
        auto batch = nav_test::batch_of(questions.data(), answers.data(), 3, waypoints.data(), capacity);
        REQUIRE(khaoz_nav_find_paths(&batch) == KHAOZ_OK);
        CHECK(batch.waypoints_needed == capacity + second.route.size());
        REQUIRE(answers[1].state == KHAOZ_NAV_STATE_ROUTE_ROOM);
        CHECK(answers[1].waypoint_count == second.route.size());
        CHECK(answers[1].price == second.answer.price);
        REQUIRE(answers[2].state == KHAOZ_NAV_STATE_READY);
        CHECK(answers[2].first_waypoint == first.route.size());
        CHECK(nav_test::same_route(part(waypoints, answers[2]), third.route));

        // A resume does not read the goal.
        longest.goal.reserved[0] = 1;
        longest.resume = 1;
        const auto still_short = ask(longest, static_cast<uint32_t>(second.route.size()) - 1);
        CHECK(still_short.answer.state == KHAOZ_NAV_STATE_ROUTE_ROOM);
        const auto resumed = ask(longest, static_cast<uint32_t>(second.route.size()));
        CHECK(resumed.answer.work_spent == 0);
        CHECK(nav_test::same_answer(resumed, second));
        CHECK(ask(longest).answer.reason == KHAOZ_NAV_REASON_NOTHING_TO_RESUME);
    }

    TEST_CASE("a new start gives up a stopped question") {
        world scene;
        const auto expected = ask(scene.to(2, 9));
        auto stopped = scene.to(11, 2);
        stopped.work_limit = 200;
        REQUIRE(ask(stopped).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
        CHECK(nav_test::same_answer(ask(scene.to(2, 9)), expected));
        stopped.resume = 1;
        CHECK(ask(stopped).answer.reason == KHAOZ_NAV_REASON_NOTHING_TO_RESUME);
    }

    TEST_CASE("a stopped search keeps its released view and outlives no release of its own") {
        route_map ground = walled_map();
        ground.mark(6, 10, 4);
        khaoz_worldstore_token map = ground.create();
        khaoz_worldstore_token dry = 0;
        REQUIRE(khaoz_nav_map_exclude(map, 4, &dry) == KHAOZ_OK);
        khaoz_worldstore_token search = 0;
        REQUIRE(khaoz_nav_search_create(&search) == KHAOZ_OK);
        auto question = nav_test::point_question(dry, search, ground.feet(2, 2), ground.feet(11, 2));
        const auto expected = ask(question);
        question.work_limit = 40;
        REQUIRE(ask(question).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
        REQUIRE(khaoz_nav_map_release(map) == KHAOZ_OK);
        REQUIRE(khaoz_nav_map_release(dry) == KHAOZ_OK);
        question.resume = 1;
        question.work_limit = 0;
        CHECK(nav_test::same_answer(ask(question), expected));
        question.resume = 0;
        CHECK(ask(question).answer.reason == KHAOZ_NAV_REASON_VIEW);

        REQUIRE(khaoz_nav_search_release(search) == KHAOZ_OK);
        question.resume = 1;
        CHECK(ask(question).answer.reason == KHAOZ_NAV_REASON_SEARCH);
        CHECK(khaoz_nav_search_release(search) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("a search in use is refused and never waited for") {
        world scene;
        const auto expected = ask(scene.to(11, 2));
        const auto question = scene.to(11, 2);
        {
            const auto query = scene.search.hold();
            REQUIRE(query->claim());
            reply refused;
            std::thread([&] { refused = ask(question); }).join();
            query->unclaim();
            CHECK(refused.answer.state == KHAOZ_NAV_STATE_REFUSED);
            CHECK(refused.answer.reason == KHAOZ_NAV_REASON_SEARCH_BUSY);
        }
        CHECK(nav_test::same_answer(ask(question), expected));

        std::array<std::vector<reply>, 2> replies;
        std::array<std::thread, 2> callers;
        for (std::size_t i = 0; i < callers.size(); ++i)
            callers[i] = std::thread([&, i] {
                for (int round = 0; round < 20; ++round)
                    replies[i].push_back(ask(question));
            });
        for (auto& caller : callers)
            caller.join();
        for (const auto& caller : replies)
            for (const auto& answered : caller) {
                if (answered.answer.state == KHAOZ_NAV_STATE_REFUSED)
                    CHECK(answered.answer.reason == KHAOZ_NAV_REASON_SEARCH_BUSY);
                else
                    CHECK(nav_test::same_answer(answered, expected));
            }
    }

    TEST_CASE("two threads with a search each answer on one view") {
        world scene;
        const search_token second;
        const std::array expected{ask(scene.to(11, 2)), ask(scene.to(2, 9))};
        std::array questions{scene.to(11, 2), scene.to(2, 9)};
        questions[1].search = second.value;
        std::array<std::vector<reply>, 2> replies;
        std::array<std::thread, 2> callers;
        for (std::size_t i = 0; i < callers.size(); ++i)
            callers[i] = std::thread([&, i] {
                for (int round = 0; round < 10; ++round)
                    replies[i].push_back(ask(questions[i]));
            });
        for (auto& caller : callers)
            caller.join();
        for (std::size_t i = 0; i < replies.size(); ++i)
            for (const auto& answered : replies[i])
                CHECK(nav_test::same_answer(answered, expected[i]));
    }

    TEST_CASE("a batch that cannot be read is refused whole and writes nothing") {
        world scene;
        const auto question = scene.to(11, 2);
        khaoz_nav_answer answer{};
        answer.reason = 77;
        std::array<khaoz_nav_waypoint, 64> waypoints{};
        const auto whole = nav_test::batch_of(&question, &answer, 1, waypoints.data(), 64);
        const auto refused = [&](auto broken, khaoz_status expected) {
            auto batch = whole;
            broken(batch);
            batch.waypoints_needed = 55;
            CHECK(khaoz_nav_find_paths(&batch) == expected);
            CHECK(batch.waypoints_needed == 55);
            CHECK(answer.reason == 77);
        };
        CHECK(khaoz_nav_find_paths(nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        refused([](auto& batch) { batch.byte_size -= 1; }, KHAOZ_ERROR_INVALID_ARGUMENT);
        refused([](auto& batch) { batch.abi_version += 1; }, KHAOZ_ERROR_UNSUPPORTED);
        refused([](auto& batch) { batch.questions = nullptr; }, KHAOZ_ERROR_INVALID_ARGUMENT);
        refused([](auto& batch) { batch.waypoints = nullptr; }, KHAOZ_ERROR_INVALID_ARGUMENT);
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The overlap of two outputs is the case.
        auto* const inside_the_answer = reinterpret_cast<khaoz_nav_waypoint*>(&answer);
        refused([&](auto& batch) { batch.waypoints = inside_the_answer; }, KHAOZ_ERROR_INVALID_ARGUMENT);
        auto batch = whole;
        CHECK(khaoz_nav_find_paths(&batch) == KHAOZ_OK);
        CHECK(answer.state == KHAOZ_NAV_STATE_READY);
    }

    TEST_CASE("side lines stay inside their cells, so a corridor one cell wide straightens to its end") {
        route_map ground(6, 11);
        for (int z = 0; z < 11; ++z) {
            ground.close(1, z);
            ground.close(3, z);
        }
        nav_test::token view;
        view.value = ground.create();
        const search_token search;
        const auto answered =
            ask(nav_test::point_question(view.value, search.value, ground.feet(2, 1), ground.feet(2, 9)));
        REQUIRE(answered.answer.state == KHAOZ_NAV_STATE_READY);
        CHECK(answered.answer.raw_waypoint_count > 1);
        REQUIRE(answered.route.size() == 1);
        CHECK(answered.route.front().z == ground.feet(2, 9).z);
    }

    TEST_CASE("a hop keeps its take off and its landing where the ground between them is walkable") {
        route_map ground(6, 11);
        ground.links = {{0, 2, 3, 0, 2, 5, 0.5F, 0, KHAOZ_NAV_LINK_HOP, 0, {}}};
        nav_test::token view;
        view.value = ground.create();
        const search_token search;
        const auto answered =
            ask(nav_test::point_question(view.value, search.value, ground.feet(2, 1), ground.feet(2, 9)));
        REQUIRE(answered.route.size() == 3);
        CHECK(answered.route[0].z == ground.feet(2, 3).z);
        CHECK(answered.route[0].kind == KHAOZ_NAV_WAYPOINT_WALK);
        CHECK(answered.route[1].z == ground.feet(2, 5).z);
        CHECK(answered.route[1].kind == KHAOZ_NAV_WAYPOINT_HOP);
        CHECK(answered.route[2].z == ground.feet(2, 9).z);
    }

    TEST_CASE("a point goal is admitted like its start") {
        world scene;
        auto question = scene.to(11, 2);
        question.goal.anchor.y = 5.0F;
        const auto answered = ask(question);
        REQUIRE(answered.answer.state == KHAOZ_NAV_STATE_READY);
        CHECK(answered.answer.status == KHAOZ_NAV_STATUS_UNREACHABLE);
        CHECK(answered.answer.expanded_cells == 0);
        CHECK(answered.route.empty());
    }

    TEST_CASE("a start cell is the one a search starts from and admission is the body's footprint and layer") {
        route_map ground(6, 6, {0.0F, 3.0F});
        ground.close(2, 2, 0);
        ground.close(4, 4, 0);
        ground.close(4, 4, 1);
        ground.mark(3, 1, 4);
        nav_test::token map, dry;
        map.value = ground.create();
        REQUIRE(khaoz_nav_map_exclude(map.value, 4, &dry.value) == KHAOZ_OK);

        struct start {
            khaoz_nav_vector feet;
            int32_t layer, x, z;
            uint8_t admitted;
        };
        const std::array starts{
            start{ground.feet(1, 1, 0), 0, 1, 1, 1},
            start{ground.feet(1, 1, 1), 1, 1, 1, 1},
            // Between the layers the nearer one starts the search, and the body stands on neither.
            start{{1.5F, 1.4F, 1.5F}, 0, 1, 1, 0},
            start{{1.5F, 1.6F, 1.5F}, 1, 1, 1, 0},
            // The footprint leaves the capture.
            start{{0.1F, 0.0F, 1.5F}, 0, 0, 1, 0},
            start{{-1.0F, 0.0F, -1.0F}, -1, -1, -1, 0},
            // A closed cell leaves the search to the open layer above it, too far to stand on.
            start{{2.5F, 0.0F, 2.5F}, 1, 2, 2, 0},
            start{{4.5F, 0.0F, 4.5F}, -1, -1, -1, 0},
        };
        for (std::size_t i = 0; i < starts.size(); ++i) {
            CAPTURE(i);
            khaoz_nav_cell cell{};
            uint8_t admitted = 9;
            REQUIRE(khaoz_nav_find_starts(map.value, &starts[i].feet, 1, 0.0F, 0.0F, &cell, &admitted) == KHAOZ_OK);
            CHECK(cell.layer == starts[i].layer);
            CHECK(cell.x == starts[i].x);
            CHECK(cell.z == starts[i].z);
            CHECK(admitted == starts[i].admitted);
        }

        const std::array feet{ground.feet(3, 1), ground.feet(1, 1)};
        std::array<khaoz_nav_cell, 2> cells{};
        std::array<uint8_t, 2> admitted{};
        REQUIRE(khaoz_nav_find_starts(map.value, feet.data(), 2, 0.0F, 0.0F, cells.data(), admitted.data()) ==
                KHAOZ_OK);
        CHECK(cells[0].x == 3);
        CHECK(admitted[0] == 1);
        CHECK(cells[0].feet.x == 3.5F);
        REQUIRE(khaoz_nav_find_starts(dry.value, feet.data(), 2, 0.0F, 0.0F, cells.data(), admitted.data()) ==
                KHAOZ_OK);
        CHECK(cells[0].layer == -1);
        CHECK(admitted[0] == 0);
        CHECK(cells[1].x == 1);
        CHECK(admitted[1] == 1);
    }
}
