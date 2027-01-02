#include "nav_answer_judge.hpp"
#include "nav_world_fixture.hpp"

#include <array>
#include <cmath>
#include <limits>

using nav_test::answer_judge;
using nav_test::level_map;
using nav_test::nav::direction;
using nav_test::nav::node;

namespace {

namespace nav = nav_test::nav;

constexpr std::array<direction, 4> beside_and_on_borders{{{0, 0}, {58, 58}, {58, 0}, {-70, 250}}};

/// A small map, its path world and the judge of both.
struct judged_world {
    nav_test::loaded_world loaded;
    answer_judge judge;

    explicit judged_world(const level_map& map, direction first = {0, 0})
        : loaded(map, first), judge(loaded.held.token.value, loaded.held.whole, loaded.pieces) {}

    /// A point of the map in metres from the corner of its first column.
    [[nodiscard]] khaoz_nav_vector at(float x, float z, float y = 0.0F) const {
        const auto& extent = loaded.world->extent();
        return {extent.min_x + x, y, extent.min_z + z};
    }
    [[nodiscard]] bool allowed(khaoz_nav_segment segment, uint32_t rule, uint32_t areas = 0) {
        CHECK(judge.compare(std::array{segment}, areas, rule) == 0);
        uint8_t answer = 7;
        REQUIRE(khaoz_nav_check_segments(world(areas), rule, &segment, 1, &answer) == KHAOZ_OK);
        return answer == 1;
    }
    [[nodiscard]] khaoz_worldstore_token world(uint32_t areas = 0) {
        if (!token)
            token.emplace(loaded.pieces);
        return token->view(areas);
    }
    [[nodiscard]] bool stands(khaoz_nav_vector feet, uint32_t areas = 0) {
        std::size_t tied = 0;
        CHECK(judge.compare_starts(std::array{feet}, areas, tied) == 0);
        khaoz_nav_cell cell{};
        uint8_t admitted = 7;
        REQUIRE(khaoz_nav_find_starts(world(areas), &feet, 1, 0.0F, 0.0F, &cell, &admitted) == KHAOZ_OK);
        return admitted == 1;
    }
    [[nodiscard]] khaoz_nav_question question(node from, node to, khaoz_worldstore_token search) {
        auto result = nav_test::point_question(world(), search, loaded.feet(from), loaded.feet(to));
        result.radius = static_cast<float>(judge.map().body.radius);
        return result;
    }

  private:
    std::optional<nav_test::world_token> token;
};

level_map open_ground(int width, int height) {
    level_map map(width, height);
    map.fill(0, 0.0F);
    return map;
}

} // namespace

TEST_SUITE("nav_world_route") {

    TEST_CASE("a body on the border of blocks stands on the columns of every block that it touches") {
        // Column (6, 6) is empty and the first one beyond a border, or beyond a corner of four blocks.
        auto map = open_ground(12, 12);
        map.at({0, 6, 6}) = nav_test::gap;
        map.areas[{6, 2}] = 4;
        for (const auto first : beside_and_on_borders) {
            CAPTURE(first.x);
            judged_world world(map, first);
            CHECK(world.stands(world.at(1.125F, 1.125F)));
            CHECK_FALSE(world.stands(world.at(1.375F, 1.375F)));
            // On the border itself, and on both sides of where the body just reaches the hole.
            CHECK(world.stands(world.at(1.5F, 1.125F)));
            CHECK_FALSE(world.stands(world.at(1.5F, 1.375F)));
            CHECK_FALSE(world.stands(world.at(1.3125F, 1.625F)));
            CHECK(world.stands(world.at(1.28125F, 1.625F)));
            CHECK(world.stands(world.at(1.375F, 0.625F)));
            CHECK_FALSE(world.stands(world.at(1.375F, 0.625F), 4));
            // The edge of the path world ends a footprint, although no column is missing.
            CHECK_FALSE(world.stands(world.at(0.125F, 1.125F)));
        }
        map.radius = 0.0;
        judged_world point(map, {58, 58});
        CHECK(point.stands(point.at(1.375F, 1.375F)));
        CHECK_FALSE(point.stands(point.at(1.5F, 1.5F)));
        map.radius = 0.6;
        judged_world wide(map, {58, 58});
        CHECK_FALSE(wide.stands(wide.at(1.125F, 1.125F)));
        // A cell with a height that no surface of its column has. The footprint reads the surface, which is out of
        // reach.
        auto baked = open_ground(12, 12);
        baked.replaced[{6, 6}] = {{3.0F, std::numeric_limits<float>::infinity(), 0}};
        judged_world raised(baked, {58, 58});
        CHECK_FALSE(raised.stands(raised.at(1.375F, 1.375F)));
        CHECK(raised.stands(raised.at(1.125F, 1.375F)));
    }

    TEST_CASE("a line ignores an unavailable block outside its exact footprint") {
        auto flat = open_ground(66, 66);
        flat.radius = 0.0;
        const nav_test::loaded_world loaded(flat);
        const std::array blocks{loaded.pieces.blocks.at({0, 0}), loaded.pieces.blocks.at({0, 1}),
                                loaded.pieces.blocks.at({1, 1})};
        const auto partial = nav::path_world::create(nav_test::identity_of(loaded.pieces))->with(blocks);
        const nav::world_ground ground({partial, 0, 0});
        const khaoz_nav_segment line{{15.8125F, 0.0F, 15.9375F}, {16.0625F, 0.0F, 16.1875F}};
        for (const bool walk : {false, true}) {
            ground.ask_again();
            nav::segment_request request(ground, line, walk);
            request.advance();
            CHECK_FALSE(ground.waits());
            CHECK(request.accepted());
        }
    }

    TEST_CASE("a footprint spends its block limit only on the blocks it touches") {
        const nav_test::loaded_world loaded(open_ground(70, 70));
        const std::array removed{nav::block_place{1, 0}};
        const auto without_corner = loaded.world->with({}, removed);
        const khaoz_nav_vector feet{15.8125F, 0.0F, 16.1875F};
        for (const bool walk : {false, true}) {
            for (const auto& list : {loaded.world, without_corner}) {
                CAPTURE(walk);
                CAPTURE(list == loaded.world);
                nav::block_reads reads;
                reads.begin(3, false);
                const nav::world_ground ground({list, 0, 0, &reads});
                nav::segment_request request(ground, {feet, feet}, walk);
                request.advance();
                CHECK_FALSE(ground.waits());
                CHECK(request.accepted());
            }
        }
    }

    TEST_CASE("a straight line runs along a border and through a corner of blocks as over one map") {
        auto map = open_ground(14, 14);
        map.at({0, 6, 10}) = nav_test::gap;
        for (const auto first : beside_and_on_borders) {
            CAPTURE(first.x);
            judged_world world(map, first);
            for (const auto rule : {uint32_t{KHAOZ_NAV_SEGMENT_FOOTPRINT}, uint32_t{KHAOZ_NAV_SEGMENT_WALK}}) {
                CAPTURE(rule);
                // The line lies on the border between column 5 and 6, and the hole on one side of it.
                CHECK(world.allowed({world.at(1.5F, 0.4F), world.at(1.5F, 2.25F)}, rule));
                CHECK_FALSE(world.allowed({world.at(1.5F, 0.4F), world.at(1.5F, 2.4F)}, rule));
                CHECK(world.allowed({world.at(1.25F, 0.4F), world.at(1.25F, 3.0F)}, rule));
                CHECK(world.allowed({world.at(0.75F, 0.75F), world.at(2.25F, 2.25F)}, rule));
                CHECK(world.allowed({world.at(2.25F, 0.75F), world.at(0.75F, 2.25F)}, rule));
            }
        }
    }

    TEST_CASE("a line crosses a diagonal whose sides lie on another level, which no route does") {
        level_map map(4, 4, 2);
        map.fill(0, 0.0F);
        for (const auto& [x, z] : {std::pair{2, 1}, std::pair{1, 2}}) {
            map.at({0, x, z}) = nav_test::gap;
            map.at({1, x, z}) = 0.0F;
        }
        for (const auto first : {direction{0, 0}, direction{62, 62}, direction{-2, 62}}) {
            CAPTURE(first.x);
            judged_world world(map, first);
            const auto from = world.loaded.feet({0, 1, 1});
            const auto to = world.loaded.feet({0, 2, 2});
            CHECK(world.allowed({from, to}, KHAOZ_NAV_SEGMENT_WALK));
            CHECK(world.allowed({to, from}, KHAOZ_NAV_SEGMENT_WALK));
            // Beside the corner the line enters the other level, and no step leads there.
            const khaoz_nav_vector aside{to.x + 0.05F, to.y, to.z};
            CHECK(world.allowed({from, aside}, KHAOZ_NAV_SEGMENT_FOOTPRINT));
            CHECK_FALSE(world.allowed({from, aside}, KHAOZ_NAV_SEGMENT_WALK));
        }
    }

    TEST_CASE("a line takes a stair between two levels only from one end to the other") {
        level_map map(9, 5, 2);
        for (int z = 0; z < 5; ++z)
            for (int x = 0; x < 9; ++x)
                map.at({static_cast<std::size_t>(x > 4), x, z}) = x > 4 ? 0.25F : 0.0F;
        map.stair({0, 4, 2}, {1, 5, 2});
        for (const auto first : {direction{0, 0}, direction{59, 62}}) {
            judged_world world(map, first);
            const auto feet = [&](int32_t level, int x, int z = 2) { return world.loaded.feet({level, x, z}); };
            CHECK(world.allowed({feet(0, 4), feet(1, 5)}, KHAOZ_NAV_SEGMENT_WALK));
            CHECK(world.allowed({feet(1, 5), feet(0, 4)}, KHAOZ_NAV_SEGMENT_WALK));
            CHECK_FALSE(world.allowed({feet(0, 4, 1), feet(1, 5, 1)}, KHAOZ_NAV_SEGMENT_WALK));
            CHECK_FALSE(world.allowed({feet(0, 3), feet(1, 5)}, KHAOZ_NAV_SEGMENT_WALK));
            CHECK(world.allowed({feet(0, 3), feet(1, 5)}, KHAOZ_NAV_SEGMENT_FOOTPRINT));
        }
        // Two floors so close that a footprint takes both. The line stays on the one where it began.
        level_map close(9, 5, 2);
        close.fill(0, 0.0F);
        close.fill(1, 0.3F);
        judged_world world(close, {59, 62});
        CHECK(world.allowed({world.loaded.feet({1, 2, 2}), world.loaded.feet({1, 6, 2})}, KHAOZ_NAV_SEGMENT_WALK));
        const khaoz_nav_segment across{world.loaded.feet({0, 2, 2}), world.loaded.feet({1, 6, 2})};
        CHECK(world.allowed(across, KHAOZ_NAV_SEGMENT_FOOTPRINT));
        CHECK_FALSE(world.allowed(across, KHAOZ_NAV_SEGMENT_WALK));
    }

    TEST_CASE("a straightened route goes over a corner of blocks and says its stands") {
        // A wall from the top with a cellar under its other side, so the ranks differ along one line.
        level_map map(24, 20, 2);
        map.fill(0, 0.0F);
        for (int z = 0; z < 12; ++z)
            map.at({0, 11, z}) = nav_test::gap;
        for (int z = 0; z < 20; ++z)
            for (int x = 14; x < 24; ++x)
                map.at({1, x, z}) = -3.0F;
        for (const auto first : {direction{0, 0}, direction{52, 51}, direction{-12, 243}}) {
            CAPTURE(first.x);
            judged_world world(map, first);
            const auto found = world.judge.compare({world.loaded.question({0, 4, 4}, {0, 20, 4}), 0, true, 0});
            CHECK_FALSE(found.answer);
            const auto& blocks = world.judge.blocks();
            REQUIRE(blocks.answer.state == KHAOZ_NAV_STATE_READY);
            CHECK(blocks.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
            CHECK(blocks.answer.straightened == 1);
            CHECK(blocks.route.size() < 16);
            REQUIRE(!blocks.route.empty());
            CHECK(blocks.route.back().layer == 1);
            for (std::size_t i = 0; i < blocks.stands.size(); ++i) {
                const auto& [stand, new_level] = blocks.stands[i];
                const auto place = world.loaded.world->centers().at(stand.x, stand.z);
                CHECK(place.x == blocks.route[i].x);
                CHECK(place.z == blocks.route[i].z);
                CHECK(stand.rank == static_cast<uint32_t>(stand.x - first.x >= 14));
                CHECK(new_level == 0);
            }
            // In slices of one unit the answer is the same.
            CHECK_FALSE(world.judge.compare({world.loaded.question({0, 4, 4}, {0, 20, 4}), 0, true, 1}).answer);
        }
    }

    TEST_CASE("both ends of a stair to another level and of a drop stay, and the landing says so") {
        auto map = nav_test::footbridge();
        // The deck is one column wide, and a body that stands on it has to be narrower.
        map.radius = 0.1;
        for (const auto first : {direction{0, 0}, direction{62, 60}}) {
            judged_world world(map, first);
            const auto down = world.judge.compare({world.loaded.question({1, 11, 4}, {0, 11, 4}), 0, true, 0});
            CHECK_FALSE(down.answer);
            REQUIRE(world.judge.blocks().answer.status == KHAOZ_NAV_STATUS_COMPLETE);
            const auto& stands = world.judge.blocks().stands;
            REQUIRE(std::ranges::count(stands, 1U, &khaoz_nav_waypoint_stand::new_level) == 1);
            const auto landing = std::ranges::find(stands, 1U, &khaoz_nav_waypoint_stand::new_level);
            REQUIRE(landing != stands.begin());
            CHECK(landing->stand.rank == 0);
            // The foot of the ramp has nothing below it, so the rank alone does not show the change.
            CHECK((landing - 1)->stand.rank == 0);
            CHECK(std::abs(landing->stand.x - (landing - 1)->stand.x) == 1);
        }
        level_map cliff(40, 5);
        for (int z = 0; z < 5; ++z)
            for (int x = 0; x < 40; ++x)
                cliff.at({0, x, z}) = x < 20 ? 3.0F : 0.0F;
        cliff.link(KHAOZ_NAV_LINK_DROP, {0, 17, 2}, {0, 22, 2});
        judged_world world(cliff, {44, 62});
        CHECK_FALSE(world.judge.compare({world.loaded.question({0, 2, 2}, {0, 37, 2}), 0, true, 0}).answer);
        const auto& [answer, route, stands] = world.judge.blocks();
        REQUIRE(route.size() == 3);
        CHECK(route[1].kind == KHAOZ_NAV_WAYPOINT_DROP);
        CHECK(stands[0].stand.x == 44 + 17);
        CHECK(stands[1].stand.x == 44 + 22);
        CHECK(stands[1].new_level == 1);
        CHECK(stands[2].new_level == 0);
    }

    TEST_CASE("one search answers a map and a path world in turn, and a stopped question goes with a new one") {
        judged_world world(open_ground(30, 8), {50, 60});
        const nav_test::search_token search;
        auto over_blocks = world.question({0, 3, 3}, {0, 26, 4}, search.value);
        auto over_map = over_blocks;
        over_map.view = world.loaded.held.token.value;
        const auto expected = nav_test::ask(over_blocks);
        const auto expected_map = nav_test::ask(over_map);
        REQUIRE(expected.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        CHECK(nav_test::same_answer(expected, expected_map));
        over_blocks.work_limit = 300;
        REQUIRE(nav_test::ask(over_blocks).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
        CHECK(nav_test::same_answer(nav_test::ask(over_map), expected_map));
        over_blocks.resume = 1;
        CHECK(nav_test::ask(over_blocks).answer.reason == KHAOZ_NAV_REASON_NOTHING_TO_RESUME);
        over_map.work_limit = 300;
        REQUIRE(nav_test::ask(over_map).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
        over_blocks.resume = 0;
        over_blocks.work_limit = 0;
        CHECK(nav_test::same_answer(nav_test::ask(over_blocks), expected));
        over_blocks.radius = 0.3F;
        CHECK(nav_test::ask(over_blocks).answer.reason == KHAOZ_NAV_REASON_RADIUS);
    }

    TEST_CASE("a question over blocks costs the work of one over a map of one layer") {
        // The map has more cells than are compared with a goal before a search.
        judged_world world(open_ground(200, 170), {50, 60});
        const nav_test::search_token search;
        for (const node to : {node{0, 6, 5}, node{0, 90, 70}}) {
            auto over_blocks = world.question({0, 3, 3}, to, search.value);
            auto over_map = over_blocks;
            over_map.view = world.loaded.held.token.value;
            const auto expected = nav_test::ask(over_map);
            REQUIRE(expected.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
            CHECK(nav_test::ask(over_blocks).answer.work_spent == expected.answer.work_spent);
        }
    }

    TEST_CASE("cells and columns are listed over a border by their places in the path world") {
        level_map map(12, 6, 2);
        map.fill(0, 0.0F);
        map.at({0, 5, 2}) = nav_test::gap;
        map.at({1, 6, 2}) = 3.0F;
        map.areas[{6, 2}] = 4;
        judged_world world(map, {-6, 62});
        const auto anchor = world.at(1.5F, 0.625F, 0.0F);
        std::array<khaoz_nav_cell, 8> cells{};
        uint32_t needed = 0;
        REQUIRE(khaoz_nav_list_cells(world.world(), anchor, 0.2F, cells.data(), 8, &needed) == KHAOZ_OK);
        REQUIRE(needed == 2);
        CHECK(cells[0].x == 0);
        CHECK(cells[0].z == 64);
        CHECK(cells[0].layer == 0);
        CHECK(cells[1].layer == 1);
        CHECK(cells[1].feet.y == 3.0F);
        REQUIRE(khaoz_nav_list_cells(world.world(4), anchor, 0.2F, cells.data(), 8, &needed) == KHAOZ_OK);
        CHECK(needed == 0);
        std::array<uint32_t, 4> starts{};
        std::array<khaoz_nav_surface, 4> surfaces{};
        REQUIRE(khaoz_nav_read_columns(world.world(), -2, 64, 3, 1, starts.data(), surfaces.data(), 4, &needed) ==
                KHAOZ_OK);
        CHECK(starts == std::array<uint32_t, 4>{0, 1, 1, 3});
        CHECK(surfaces[2].height == 3.0F);
        CHECK(surfaces[1].headroom == 3.0F);
        CHECK(surfaces[1].areas == 4);
        CHECK(khaoz_nav_read_columns(world.world(), -7, 64, 3, 1, starts.data(), surfaces.data(), 4, &needed) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_nav_read_columns(world.world(), 4, 64, 3, 1, starts.data(), surfaces.data(), 4, &needed) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
    }

    TEST_CASE("a hop reports a level change even when both stands have the same rank") {
        auto map = open_ground(15, 5);
        for (int z = 0; z < 5; ++z)
            for (int x = 6; x < 9; ++x)
                map.at({0, x, z}) = nav_test::gap;
        map.link(KHAOZ_NAV_LINK_HOP, {0, 5, 2}, {0, 9, 2});
        judged_world world(map, {56, 60});
        CHECK_FALSE(world.judge.compare({world.loaded.question({0, 2, 2}, {0, 12, 2}), 0, true, 0}).answer);
        const auto& [answer, route, stands] = world.judge.blocks();
        REQUIRE(answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        const auto landing = std::ranges::find(route, uint32_t{KHAOZ_NAV_WAYPOINT_HOP}, &khaoz_nav_waypoint::kind);
        REQUIRE(landing != route.end());
        const auto index = static_cast<std::size_t>(landing - route.begin());
        CHECK(stands[index].stand.rank == 0);
        CHECK(stands[index].new_level == 1);
    }
}
