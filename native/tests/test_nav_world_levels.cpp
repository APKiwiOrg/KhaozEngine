#include "nav_level_world.hpp"
#include "nav_world_calls.hpp"

#include <array>
#include <cmath>
#include <limits>
#include <optional>

namespace nav = nav_test::nav;

using nav_test::gap;
using nav_test::kept_route;
using nav_test::lacks;
using nav_test::level_map;
using nav_test::level_world;
using nav_test::map_leg;
using nav_test::no;
using nav_test::places;
using nav_test::storeys;
using nav_test::yes;
using nav_test::nav::node;

TEST_SUITE("nav_world_levels") {

    TEST_CASE("under, on and beside a footbridge a body is on the level that its feet are on") {
        const auto map = nav_test::footbridge();
        const map_leg deck{node{1, 3, 4}, {1, 20, 4}};
        const map_leg below{node{0, 11, 1}, {0, 11, 7}};
        for (const auto first : places) {
            CAPTURE(first.x);
            const level_world world(map, first);
            CHECK(world.on(deck, world.at(2.80F, 3.0F, 1.125F)) == yes);
            CHECK(world.on(deck, world.at(2.80F, 0.0F, 1.125F)) == no);
            CHECK(world.on(below, world.at(2.80F, 0.0F, 1.125F)) == yes);
            CHECK(world.on(below, world.at(2.80F, 3.0F, 1.125F)) == no);
            // On the ramps the rank is the one of the ground beside them.
            CHECK(world.on(deck, world.at(1.13F, 1.125F, 1.1F)) == yes);
            CHECK(world.on(deck, world.at(1.13F, 0.0F, 0.9F)) == no);
            CHECK(world.on(below, world.at(1.13F, 0.0F, 0.9F)) == yes);
            // At its foot the ramp is one step above the ground, which goes on beside it.
            const map_leg foot{node{1, 5, 4}, {1, 2, 4}};
            CHECK(world.on(foot, world.at(0.63F, 0.375F, 1.1F)) == yes);
            CHECK(world.on(foot, world.at(0.63F, 0.0F, 0.9F)) == no);
            CHECK(world.on(foot, world.at(0.63F, 0.0F, 0.6F)) == no);
        }
    }

    TEST_CASE("beside a wall the last level on the way counts when its height fits") {
        auto map = storeys();
        for (int x = 0; x < map.width; ++x)
            for (int z = 5; z < map.height; ++z)
                for (const std::size_t level : {0U, 1U})
                    map.at({level, x, z}) = gap;
        const map_leg below{node{0, 2, 4}, {0, 18, 4}};
        const map_leg above{node{1, 2, 4}, {1, 18, 4}};
        for (const auto first : places) {
            CAPTURE(first.x);
            const level_world world(map, first);
            const auto beside_wall = [&](float height) { return world.at(2.6F, height, 1.3F); };
            CHECK(world.on(below, beside_wall(0.0F)) == yes);
            CHECK(world.on(above, beside_wall(0.0F)) == no);
            // The bands of both layers hold every height, so today the first one takes the body.
            CHECK(world.only_new(above, beside_wall(3.0F)) == yes);
            CHECK(world.only_new(above, beside_wall(3.39F)) == yes);
            CHECK(world.only_new(below, beside_wall(3.0F)) == no);
            CHECK(world.on(above, beside_wall(3.41F)) == no);
            CHECK(world.on(above, beside_wall(1.5F)) == no);
        }
    }

    TEST_CASE("over the edge of a deck the feet decide between its height and the ground under it") {
        auto map = storeys();
        for (int x = 0; x < map.width; ++x)
            for (int z = 5; z < map.height; ++z)
                map.at({1, x, z}) = gap;
        const map_leg deck{node{1, 2, 4}, {1, 18, 4}};
        for (const auto first : places) {
            CAPTURE(first.x);
            const level_world world(map, first);
            CHECK(world.only_new(deck, world.at(2.6F, 3.0F, 1.3F)) == yes);
            CHECK(world.on(deck, world.at(2.6F, 0.0F, 1.3F)) == no);
            CHECK(world.on(deck, world.at(2.6F, 2.5F, 1.3F)) == no);
        }
    }

    TEST_CASE("a body is under a deck that lies just its height over it, where floats make that a little less") {
        auto map = storeys();
        map.fill(0, 2.0F);
        map.fill(1, 2.8F);
        map.body_height = 0.8;
        map.at({0, 10, 5}) = gap;
        map.closed[{10, 5}] = {{2.0F, 0.8F, 0}};
        const level_world world(map);
        CHECK(world.ask({node{1, 2, 4}, {1, 18, 4}}, world.at(2.625F, 2.0F, 1.375F)).verdict == no);
    }

    TEST_CASE("a level ends at a hole, whatever stands behind it, and beside another level") {
        const map_leg deck{node{1, 2, 4}, {1, 18, 4}};
        for (const float other : {2.65F, 3.0F, 3.3F, 3.39F}) {
            CAPTURE(other);
            auto map = storeys();
            map.levels.emplace_back(map.cells(), gap);
            for (int x = 0; x < map.width; ++x)
                for (int z = 5; z < map.height; ++z) {
                    map.at({1, x, z}) = gap;
                    map.at({2, x, z}) = z > 5 ? other : gap;
                }
            for (const auto first : places) {
                CAPTURE(first.x);
                const level_world world(map, first);
                // A rail of one column lies between two decks.
                CHECK(world.only_new(deck, world.at(2.6F, 3.0F, 1.3F)) == yes);
                CHECK(world.on(deck, world.at(2.6F, other, 1.6F)) == no);
                CHECK(world.on(deck, world.at(2.6F, other, 1.85F)) == no);
                CHECK(world.on(deck, world.at(2.6F, 0.0F, 1.6F)) == no);
            }
        }
        // A strip of its own level lies beside the ground, a step higher.
        level_map strip(24, 9, 2);
        strip.fill(0, 0.0F);
        for (int x = 0; x < strip.width; ++x) {
            strip.at({0, x, 4}) = gap;
            strip.at({1, x, 4}) = 0.3F;
            strip.at({0, x, 6}) = gap;
        }
        const map_leg along{node{1, 2, 4}, {1, 18, 4}};
        for (const auto first : places) {
            CAPTURE(first.x);
            const level_world world(strip, first);
            CHECK(world.on(along, world.at(2.6F, 0.3F, 1.1F)) == yes);
            CHECK(world.on(along, world.at(2.6F, 0.0F, 1.3F)) == no);
            CHECK(world.on(along, world.at(2.6F, 0.0F, 1.6F)) == no);
            CHECK(world.on(along, world.at(2.6F, 0.0F, 1.8F)) == no);
            // The feet are nearer to the height of the strip, but the ground beside it had taken over before.
            CHECK(world.only_new(along, world.at(2.6F, 0.2F, 1.3F)) == yes);
            CHECK(world.on(along, world.at(2.6F, 0.2F, 1.8F)) == no);
        }
        // The ground slopes through the height of the strip just at the feet, so the tie goes to it, rounding or not.
        for (const float rise : {0.1F, 0.2F, 0.3F})
            for (const float part : {0.1F, 0.2F, 0.3F, 0.4F}) {
                CAPTURE(rise);
                CAPTURE(part);
                auto slope = strip;
                for (int x = 0; x < slope.width; ++x)
                    for (int z = 5; z < slope.height; ++z)
                        slope.at({0, x, z}) = 0.3F - part * rise + (z > 5 ? rise : 0.0F);
                for (const auto first : places) {
                    CAPTURE(first.x);
                    const level_world world(slope, first);
                    CHECK(world.ask(along, world.at(2.625F, 0.3F, (5.5F + part) * 0.25F)).verdict == no);
                }
            }
        // The floor of a deck splits in two. A low body fits between the parts, and to a high one they are one floor.
        for (const double body_height : {0.4, 0.5, 1.8}) {
            CAPTURE(body_height);
            auto split = storeys();
            split.body_height = body_height;
            split.at({1, 10, 6}) = gap;
            split.closed[{10, 6}] = {{2.75F, 0.5F, 0}, {3.25F, std::numeric_limits<float>::infinity(), 0}};
            const level_world world(split);
            const auto right = body_height > 1.0 ? yes : no;
            CHECK(world.ask(deck, world.at(2.625F, 3.25F, 1.625F)).verdict == right);
            CHECK(world.ask(deck, world.at(2.625F, 2.75F, 1.625F)).verdict == right);
        }
    }

    TEST_CASE("over one level alone a low and a large body are on it in the whole column where a leg ends") {
        auto map = nav_test::footbridge();
        for (int x = 0; x < map.width; ++x)
            for (int z = 6; z < map.height; ++z)
                map.at({0, x, z}) = 0.2F * static_cast<float>(x) + 0.2F * static_cast<float>(z - 6);
        // From the first of these the corner between them lies one and a half steps down.
        map.at({0, 16, 1}) = 1.17F;
        map.at({0, 17, 1}) = 0.78F;
        map.at({0, 17, 2}) = 0.39F;
        map.lift = 0.03F;
        const std::array ends{map_leg{node{0, 1, 4}, {1, 2, 4}, true}, map_leg{node{1, 2, 4}, {0, 1, 4}, true},
                              map_leg{node{1, 5, 4}, {1, 4, 4}},       map_leg{node{1, 3, 4}, {1, 4, 4}},
                              map_leg{node{1, 9, 4}, {1, 12, 4}},      map_leg{node{0, 5, 7}, {0, 10, 7}},
                              map_leg{node{0, 12, 7}, {0, 10, 7}},     map_leg{node{0, 11, 7}, {0, 10, 7}},
                              map_leg{node{0, 17, 1}, {0, 16, 1}}};
        for (const auto& [radius, size] : {std::pair{0.2, 0.4}, {0.2, 0.5}, {0.25, 1.8}, {1.2, 4.0}}) {
            CAPTURE(size);
            map.radius = radius;
            map.body_height = size;
            const level_world world(map);
            for (const auto& leg : ends)
                for (const float x : {-0.12F, 0.0F, 0.12F})
                    for (const float z : {-0.12F, 0.0F, 0.12F}) {
                        const auto place = world.at((static_cast<float>(leg.to.x) + 0.5F) * map.cell + x, 0.0F,
                                                    (static_cast<float>(leg.to.z) + 0.5F) * map.cell + z);
                        const khaoz_nav_rest_point point{place.x, place.z, world.stand(leg.to)};
                        khaoz_nav_rest rest{};
                        REQUIRE(khaoz_nav_rest_heights(world.token(), &point, 1, &rest) == KHAOZ_OK);
                        if (rest.state != KHAOZ_NAV_REST_FOUND)
                            continue;
                        CAPTURE(leg.to.x);
                        CAPTURE(x);
                        CAPTURE(z);
                        CAPTURE(rest.height);
                        CHECK(world.ask(leg, {place.x, rest.height, place.z}).verdict == yes);
                    }
        }
    }

    TEST_CASE("two levels that change their ranks on the way are not mixed up") {
        level_map map(24, 5, 2);
        for (int z = 0; z < map.height; ++z)
            for (int x = 0; x < map.width; ++x) {
                map.at({0, x, z}) = 2.0F;
                map.at({1, x, z}) = x < 10 ? 0.0F : x < 14 ? gap : 4.0F;
            }
        for (const auto first : places) {
            CAPTURE(first.x);
            const level_world world(map, first);
            for (const auto& leg : {map_leg{node{0, 2, 2}, {0, 20, 2}}, map_leg{node{0, 20, 2}, {0, 2, 2}},
                                    map_leg{std::nullopt, {0, 2, 2}}, map_leg{std::nullopt, {0, 20, 2}}}) {
                CHECK(world.on(leg, world.at(1.4F, 2.0F, 0.6F)) == yes);
                CHECK(world.on(leg, world.at(1.4F, 0.0F, 0.6F)) == no);
                CHECK(world.on(leg, world.at(4.6F, 2.0F, 0.6F)) == yes);
                CHECK(world.on(leg, world.at(4.6F, 4.0F, 0.6F)) == no);
            }
        }
    }

    TEST_CASE("beyond the edge the last height counts, and feet or stands that are nowhere are on no level") {
        const level_world world(storeys(), {53, 60});
        const map_leg below{node{0, 2, 4}, {0, 18, 4}};
        const map_leg above{node{1, 2, 4}, {1, 18, 4}};
        CHECK(world.ask(above, world.at(2.6F, 3.1F, -0.4F)).verdict == yes);
        CHECK(world.ask(above, world.at(2.6F, 0.0F, -0.4F)).verdict == no);
        CHECK(world.ask(below, world.at(1.0e30F, 0.1F, -1.0e30F)).verdict == yes);
        constexpr float nowhere = std::numeric_limits<float>::quiet_NaN();
        CHECK(world.ask(below, world.at(nowhere, 0.0F, 1.0F)).verdict == no);
        CHECK(world.ask(below, world.at(1.0F, nowhere, 1.0F)).verdict == no);
        auto unplaced = world.body(map_leg{std::nullopt, {0, 18, 4}}, world.at(2.6F, 0.0F, 1.3F));
        khaoz_nav_world_verdict verdict{};
        REQUIRE(khaoz_nav_world_check_levels(world.token(), &unplaced, 1, &verdict) == KHAOZ_OK);
        CHECK(verdict.verdict == yes);
        unplaced.begin_x = nowhere;
        REQUIRE(khaoz_nav_world_check_levels(world.token(), &unplaced, 1, &verdict) == KHAOZ_OK);
        CHECK(verdict.verdict == no);
        // A route of an older list can name a stand that is gone.
        auto gone = world.body(below, world.at(2.6F, 0.0F, 1.3F));
        gone.to.stand.rank = 2;
        gone.from.rank = KHAOZ_NAV_NO_RANK;
        REQUIRE(khaoz_nav_world_check_levels(world.token(), &gone, 1, &verdict) == KHAOZ_OK);
        CHECK(verdict.verdict == no);
        gone.to.stand.rank = KHAOZ_NAV_NO_RANK;
        REQUIRE(khaoz_nav_world_check_levels(world.token(), &gone, 1, &verdict) == KHAOZ_OK);
        CHECK(verdict.verdict == no);
    }

    TEST_CASE("a missing block on the way is named and never spoils the next body") {
        const level_world world(storeys(140, 9));
        const map_leg leg{node{1, 4, 4}, {1, 135, 4}};
        const map_leg changing{node{1, 4, 4}, {1, 135, 4}, true};
        world.change(std::array{khaoz_nav_block_place{1, 0}});
        const std::array asked{
            world.body(leg, world.at(20.0F, 3.0F, 1.1F)), world.body(leg, world.at(2.0F, 3.0F, 1.1F)),
            world.body(changing, world.at(2.0F, 3.0F, 1.1F)), world.body(leg, world.at(33.0F, 0.0F, 1.1F))};
        std::array<khaoz_nav_world_verdict, 4> verdicts{};
        REQUIRE(khaoz_nav_world_check_levels(world.token(), asked.data(), 4, verdicts.data()) == KHAOZ_OK);
        // From the nearer waypoint the way stays within its block. Where the level changes, only the end counts.
        const std::array expected{lacks, yes, lacks, no};
        for (std::size_t i = 0; i < expected.size(); ++i) {
            CAPTURE(i);
            CHECK(verdicts.at(i).verdict == expected.at(i));
            CHECK(verdicts.at(i).need.present == (expected.at(i) == lacks ? 1U : 0U));
            CHECK(verdicts.at(i).need.block.x == (expected.at(i) == lacks ? 1 : 0));
        }
        const std::array feet{world.at(20.0F, 3.0F, 1.1F), world.at(2.0F, 3.0F, 1.1F)};
        std::array<khaoz_nav_stand, 2> stands{};
        REQUIRE(khaoz_nav_world_stands_under(world.token(), feet.data(), 2, stands.data(), verdicts.data()) ==
                KHAOZ_OK);
        CHECK(verdicts[0].verdict == lacks);
        CHECK(verdicts[0].need.block.x == 1);
        CHECK(stands[0].rank == KHAOZ_NAV_NO_RANK);
        CHECK(verdicts[1].verdict == yes);
        CHECK(stands[1].rank == 1);
    }

    TEST_CASE("a way that has all its blocks says yes, whatever another way lacks") {
        // The corner of four blocks lies between the columns 63 and 64.
        const level_world world(storeys(12, 12), {59, 59});
        const map_leg leg{node{1, 1, 1}, {1, 4, 4}};
        const auto feet = world.at(1.625F, 3.0F, 1.375F);
        const auto under = world.at(1.625F, 0.0F, 1.375F);
        CHECK(world.on(leg, feet) == yes);
        world.change(std::array{khaoz_nav_block_place{1, 0}});
        CHECK(world.ask(leg, feet).verdict == yes);
        const auto unknown = world.ask(leg, under);
        CHECK(unknown.verdict == lacks);
        CHECK(unknown.need.block.x == 1);
        CHECK(unknown.need.block.z == 0);
        world.change(std::array{khaoz_nav_block_place{0, 1}});
        CHECK(world.ask(leg, feet).verdict == lacks);
    }

    TEST_CASE("a column of a block that the world does not have is empty") {
        auto map = storeys();
        for (const std::size_t level : {0U, 1U})
            for (int z = 0; z < map.height; ++z)
                for (int x = 6; x < map.width; ++x)
                    map.at({level, x, z}) = gap;
        // The columns without a stand lie in the next square.
        const level_world whole(map, {250, 0});
        auto pieces = whole.loaded().pieces;
        REQUIRE(pieces.files.size() == 2);
        pieces.files.erase(std::prev(pieces.files.end()));
        const nav_test::world_token world(pieces);
        const map_leg deck{std::nullopt, {1, 4, 4}};
        for (const auto& [height, expected] : {std::pair{3.0F, yes}, std::pair{1.5F, no}}) {
            CAPTURE(height);
            const auto asked = whole.body(deck, whole.at(1.7F, height, 1.1F));
            khaoz_nav_world_verdict verdict{};
            REQUIRE(khaoz_nav_world_check_levels(world.value(), &asked, 1, &verdict) == KHAOZ_OK);
            CHECK(verdict.verdict == expected);
            khaoz_nav_stand under{};
            REQUIRE(khaoz_nav_world_stands_under(world.value(), &asked.feet, 1, &under, &verdict) == KHAOZ_OK);
            CHECK(verdict.verdict == no);
        }
    }

    TEST_CASE("over the blocks of a current route a body on a walking leg never lacks one") {
        level_map map(200, 200);
        map.fill(0, 0.0F);
        // Two walls make the route turn, so that its legs cross borders at an angle.
        for (int z = 0; z < 150; ++z)
            map.at({0, 70, z}) = gap;
        for (int z = 60; z < 200; ++z)
            map.at({0, 120, z}) = gap;
        const level_world world(map);
        const auto from = world.at(3.11F, 0.0F, 15.9F);
        const auto to = world.loaded().feet({0, 180, 90});
        std::vector<khaoz_nav_block_place> spare;
        for (int z = 0; z < 4; ++z)
            for (int x = 0; x < 4; ++x) {
                const nav_test::world_token other(world.loaded().pieces);
                const kept_route route(other.value(), from, to, map.radius);
                const khaoz_nav_block_place place{x, z};
                khaoz_nav_refusal refusal{};
                REQUIRE(khaoz_nav_world_change(other.value(), nullptr, 0, &place, 1, &refusal) == KHAOZ_OK);
                if (route.current())
                    spare.push_back(place);
            }
        const kept_route route(world.token(), from, to, map.radius);
        REQUIRE(route.count() > 2);
        REQUIRE(!spare.empty());
        world.change(spare);
        REQUIRE(route.current());
        const auto centers = world.loaded().world->centers();
        std::vector<khaoz_nav_leg_body> on_leg, astray;
        auto begin = nav::ground_point{from.x, from.z};
        for (uint32_t i = 0; i < route.count(); ++i) {
            const auto& way = route.stands.at(i);
            const auto end = centers.at(way.stand.x, way.stand.z);
            const double length =
                std::hypot(static_cast<double>(end.x) - begin.x, static_cast<double>(end.z) - begin.z);
            for (int part = 0; part <= 400; ++part)
                for (const double aside : {-0.999, -0.5, 0.0, 0.5, 0.999, 60.0}) {
                    const double along = part / 400.0;
                    const double off = aside * map.radius / length;
                    const khaoz_nav_vector feet{
                        static_cast<float>(begin.x + along * (end.x - begin.x) - off * (end.z - begin.z)), 0.0F,
                        static_cast<float>(begin.z + along * (end.z - begin.z) + off * (end.x - begin.x))};
                    (aside < 1.0 ? on_leg : astray).push_back({route.before(i), from.x, from.z, way, feet});
                }
            begin = end;
        }
        const auto lacking = [&](const std::vector<khaoz_nav_leg_body>& bodies) {
            std::vector<khaoz_nav_world_verdict> verdicts(bodies.size());
            REQUIRE(khaoz_nav_world_check_levels(world.token(), bodies.data(), static_cast<uint32_t>(bodies.size()),
                                                 verdicts.data()) == KHAOZ_OK);
            return std::ranges::count(verdicts, lacks, &khaoz_nav_world_verdict::verdict);
        };
        CHECK(lacking(on_leg) == 0);
        CHECK(lacking(astray) > 0);
    }

    TEST_CASE("while a body falls the blocks of its drop answer, whatever replaces them") {
        level_map cliff(40, 5, 2);
        for (int z = 0; z < 5; ++z)
            for (int x = 0; x < 40; ++x)
                cliff.at({x < 20 ? 1U : 0U, x, z}) = x < 20 ? 3.0F : 0.0F;
        cliff.link(KHAOZ_NAV_LINK_DROP, {1, 17, 2}, {0, 22, 2});
        cliff.radius = 0.1;
        // The takeoff and the landing lie in two blocks of one square.
        const level_world world(cliff, {44, 20});
        auto dug = cliff;
        dug.levels.emplace_back(dug.cells(), gap);
        for (int z = 0; z < 5; ++z)
            for (int x = 20; x < 40; ++x)
                dug.at({2, x, z}) = -4.0F;
        const nav_test::loaded_world after(dug, {44, 20});

        const kept_route route(world.token(), world.loaded().feet({1, 2, 2}), world.loaded().feet({0, 37, 2}), 0.1);
        REQUIRE(route.count() == 3);
        REQUIRE(route.waypoints[1].kind == KHAOZ_NAV_WAYPOINT_DROP);
        const std::array dropping{khaoz_nav_block_place{0, 0}, khaoz_nav_block_place{1, 0}};
        khaoz_worldstore_token drop = 0, landing_only = 0;
        REQUIRE(khaoz_nav_drop_hold(route.answer.route, dropping.data(), 2, &drop) == KHAOZ_OK);
        REQUIRE(khaoz_nav_drop_hold(route.answer.route, &dropping[1], 1, &landing_only) == KHAOZ_OK);

        const std::array falling{
            khaoz_nav_leg_body{route.before(1), 0.0F, 0.0F, route.stands[1], world.at(4.5F, 3.0F, 0.6F)},
            khaoz_nav_leg_body{route.before(1), 0.0F, 0.0F, route.stands[1], world.at(5.3F, 1.7F, 0.6F)},
            khaoz_nav_leg_body{route.before(1), 0.0F, 0.0F, route.stands[1], world.at(5.6F, 0.0F, 0.6F)}};
        const auto ask = [&](khaoz_worldstore_token token) {
            std::array<khaoz_nav_world_verdict, 3> verdicts{};
            REQUIRE(khaoz_nav_world_check_levels(token, falling.data(), 3, verdicts.data()) == KHAOZ_OK);
            return std::array{verdicts[0].verdict, verdicts[1].verdict, verdicts[2].verdict};
        };
        const std::array expected{no, yes, yes};
        CHECK(ask(world.token()) == expected);
        CHECK(ask(drop) == expected);

        // Somebody digs a cellar under the landing while the body is in the air, so its floor has another rank.
        khaoz_nav_refusal refusal{};
        const nav_test::world_input dug_input(after.pieces);
        std::vector<khaoz_worldstore_token> blocks;
        blocks.reserve(after.pieces.files.size());
        for (const auto& [square, file] : after.pieces.files)
            blocks.push_back(dug_input.blocks(after.pieces, square, 0xffffU));
        REQUIRE(khaoz_nav_world_change(world.token(), blocks.data(), static_cast<uint32_t>(blocks.size()), nullptr, 0,
                                       &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        CHECK_FALSE(route.current());
        CHECK(ask(drop) == expected);
        CHECK(ask(world.token()) == std::array{no, no, no});
        khaoz_nav_stand under{};
        khaoz_nav_world_verdict found{};
        REQUIRE(khaoz_nav_world_stands_under(drop, &falling[2].feet, 1, &under, &found) == KHAOZ_OK);
        CHECK(under.rank == route.stands[1].stand.rank);
        REQUIRE(khaoz_nav_world_stands_under(world.token(), &falling[2].feet, 1, &under, &found) == KHAOZ_OK);
        CHECK(under.rank == route.stands[1].stand.rank + 1);

        // A block that the drop does not hold is missing, also when the newest list has it.
        CHECK(ask(landing_only) == std::array{lacks, yes, yes});
        for (const auto token : blocks)
            CHECK(khaoz_nav_blocks_release(token) == KHAOZ_OK);
        CHECK(khaoz_nav_drop_release(drop) == KHAOZ_OK);
        CHECK(khaoz_nav_drop_release(landing_only) == KHAOZ_OK);
        khaoz_nav_world_verdict verdict{};
        CHECK(khaoz_nav_world_check_levels(drop, falling.data(), 1, &verdict) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_nav_world_check_levels(route.answer.route, falling.data(), 1, &verdict) == KHAOZ_ERROR_WRONG_KIND);
    }

    TEST_CASE("a drop answers for the body whose route it is") {
        level_map cliff(40, 5, 3);
        for (int z = 0; z < 5; ++z)
            for (int x = 0; x < 40; ++x) {
                cliff.at({x < 20 ? 1U : 0U, x, z}) = x < 20 ? 3.0F : 0.0F;
                cliff.at({2, x, z}) = x < 20 ? gap : -4.0F;
            }
        cliff.link(KHAOZ_NAV_LINK_DROP, {1, 17, 2}, {0, 22, 2});
        cliff.radius = 0.1;
        const nav_test::held_map small(cliff);
        // The second body is too tall for the cellar, so the ground is its lowest stand.
        for (int z = 0; z < 5; ++z)
            for (int x = 20; x < 40; ++x) {
                cliff.at({2, x, z}) = gap;
                cliff.closed[{x, z}] = {{-4.0F, std::numeric_limits<float>::infinity(), 0}};
            }
        const nav_test::held_map tall(cliff);
        const auto pieces = nav_test::cut_and_read({{small.whole.bodies[0], tall.whole.bodies[0]}, {}, {}, {}, {}});
        const nav_test::world_token world(pieces);
        const auto landing = tall.whole.bodies[0]->owner->layers[0].feet(22, 2);
        for (const uint32_t body : {0U, 1U}) {
            CAPTURE(body);
            khaoz_worldstore_token view = 0, drop = 0;
            REQUIRE(khaoz_nav_world_view(world.value(), body, 0, &view) == KHAOZ_OK);
            const kept_route route(view, tall.whole.bodies[0]->owner->layers[1].feet(2, 2), landing, 0.1);
            const khaoz_nav_block_place place{0, 0};
            REQUIRE(khaoz_nav_drop_hold(route.answer.route, &place, 1, &drop) == KHAOZ_OK);
            khaoz_nav_stand under{};
            khaoz_nav_world_verdict found{};
            REQUIRE(khaoz_nav_world_stands_under(drop, &landing, 1, &under, &found) == KHAOZ_OK);
            CHECK(under.rank == (body == 0 ? 1U : 0U));
            CHECK(khaoz_nav_drop_release(drop) == KHAOZ_OK);
            CHECK(khaoz_nav_world_release(view) == KHAOZ_OK);
        }
    }

    TEST_CASE("the stand under a body is the one that it rests on") {
        auto map = nav_test::footbridge();
        map.closed[{11, 4}] = {{1.5F, std::numeric_limits<float>::infinity(), 0}};
        for (const auto first : places) {
            CAPTURE(first.x);
            const level_world world(map, first);
            std::vector<khaoz_nav_vector> feet;
            for (int z = -1; z < 2 * map.height + 1; ++z)
                for (int x = -1; x < 2 * map.width + 1; ++x)
                    for (const float height : {-1.0F, 0.0F, 0.2F, 1.4F, 1.5F, 1.6F, 3.0F, 8.0F})
                        feet.push_back(
                            world.at(static_cast<float>(x) * 0.125F, height, static_cast<float>(z) * 0.125F));
            const auto count = static_cast<uint32_t>(feet.size());
            std::vector<khaoz_nav_rest> rests(count);
            std::vector<uint8_t> admitted(count);
            std::vector<khaoz_nav_stand> stands(count);
            std::vector<khaoz_nav_world_verdict> found(count);
            REQUIRE(khaoz_nav_find_rests(world.token(), feet.data(), count, rests.data(), admitted.data()) == KHAOZ_OK);
            REQUIRE(khaoz_nav_world_stands_under(world.token(), feet.data(), count, stands.data(), found.data()) ==
                    KHAOZ_OK);
            std::size_t different = 0, standing = 0;
            for (std::size_t i = 0; i < count; ++i) {
                const bool rests_there = rests[i].state == KHAOZ_NAV_REST_FOUND;
                standing += static_cast<std::size_t>(rests_there);
                different += static_cast<std::size_t>(
                    rests_there != (found[i].verdict == yes) || rests[i].stand.rank != stands[i].rank ||
                    (rests_there && (rests[i].stand.x != stands[i].x || rests[i].stand.z != stands[i].z)));
            }
            CHECK(different == 0);
            CHECK(standing > count / 2);
            CHECK(standing < count);
        }
    }

    TEST_CASE("rows that a call reads must lie apart from those that it writes") {
        const level_world world(storeys());
        std::array<khaoz_nav_leg_body, 2> bodies{};
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The overlap of input and output is the case.
        auto* over_a_body = reinterpret_cast<khaoz_nav_world_verdict*>(&bodies[1]);
        CHECK(khaoz_nav_world_check_levels(world.token(), bodies.data(), 2, over_a_body) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        std::array<khaoz_nav_world_verdict, 2> verdicts{};
        const khaoz_nav_vector feet{};
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The overlap of two outputs is the case.
        auto* over_a_verdict = reinterpret_cast<khaoz_nav_stand*>(verdicts.data());
        CHECK(khaoz_nav_world_stands_under(world.token(), &feet, 1, over_a_verdict, verdicts.data()) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_nav_world_check_levels(world.token(), nullptr, 0, nullptr) == KHAOZ_OK);
    }

    TEST_CASE("a from rank that no column can have is refused, and no row is written") {
        const level_world world(storeys());
        const map_leg deck{std::nullopt, {1, 18, 4}};
        std::array bodies{world.body(deck, world.at(2.6F, 3.0F, 1.1F)), world.body(deck, world.at(2.6F, 3.0F, 1.1F))};
        std::array<khaoz_nav_world_verdict, 2> verdicts{};
        verdicts[0].verdict = 7;
        for (const uint32_t rank : {KHAOZ_NAV_NO_RANK + 1U, std::numeric_limits<uint32_t>::max()}) {
            bodies[1].from.rank = rank;
            CHECK(khaoz_nav_world_check_levels(world.token(), bodies.data(), 2, verdicts.data()) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(verdicts[0].verdict == 7);
        }
    }
}
