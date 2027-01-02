#include "nav_edge_scenes.hpp"

using nav_test::back;
using nav_test::baked;
using nav_test::come_back;
using nav_test::edge_world;
using nav_test::gap;
using nav_test::ledge_where;
using nav_test::level_map;
using nav_test::no;
using nav_test::nav::node;

namespace {

node place_or_none(std::optional<node> place) { return place.value_or(node{-1, -1, -1}); }

/// Takes the stands of a row of columns on the ledge away.
void hide_row(level_map& map, int z) {
    for (int x = 0; x < map.width; ++x)
        if (!std::isnan(map.at({1, x, z})))
            nav_test::hide(map, x, z);
}

/// A ledge with its edge at column 6, each of whose columns has a height of its own, over a floor at zero, and a body
/// for steep slopes.
template <class Height> level_map ledge_of(Height height, float cell = 0.25F) {
    auto map = ledge_where([](int x, int) { return x >= 6; });
    map.cell = cell;
    map.reach = 0.9;
    for (int z = 0; z < map.height; ++z)
        for (int x = 6; x < map.width; ++x)
            map.at({1, x, z}) = height(x, z);
    return map;
}

} // namespace

TEST_SUITE("nav_way_back") {

    TEST_CASE("past a low edge a body goes back to the ground that carries it, though the floor lies nearer") {
        for (const float cell : {0.25F, 0.5F, 1.0F})
            for (const float high : {0.41F, 0.5F, 0.7F, 1.1F}) {
                CAPTURE(cell);
                CAPTURE(high);
                const edge_world world(baked(ledge_of([&](int, int) { return high; }, cell)));
                for (const float beyond : {0.01F, 0.1F, 0.19F}) {
                    const auto feet = world.at(6.0F * cell - beyond, 4.45F * cell, high);
                    const auto place = place_or_none(world.place(feet));
                    CHECK(place.layer == 1);
                    CHECK(place.z == 4);
                    come_back(world, feet);
                }
                // A body sinks a little over the edge before it falls.
                CHECK(place_or_none(world.place(world.at(6.0F * cell - 0.15F, 4.45F * cell, high - 0.005F))).layer ==
                      1);
            }
    }

    TEST_CASE("without a stand on the ground that carries it a body does not go to the one below") {
        for (const float high : {0.45F, 0.9F}) {
            auto map = baked(ledge_of([&](int, int) { return high; }));
            REQUIRE(edge_world(map).place(edge_world(map).at(1.4F, 1.11F, high)));
            for (int z = 0; z < map.height; ++z)
                hide_row(map, z);
            const edge_world world(map);
            CHECK(world.ask(world.at(1.4F, 1.11F, high)).verdict == no);
        }
    }

    TEST_CASE("a step higher across the ledge only counts when the level of the body has no stand") {
        // The face of the step takes the stands beside it on the lower side.
        auto map = baked(ledge_of([](int, int z) { return z < 4 ? 2.0F : 2.4F; }));
        hide_row(map, 3);
        const edge_world world(map);
        for (const float z : {0.85F, 0.93F, 0.99F}) {
            const auto feet = world.at(1.45F, z, 2.0F);
            CHECK(world.place(feet) == node{1, 7, 2});
            come_back(world, feet);
        }
        // Behind the edge the line leads through a cell with room by its columns, which only the face keeps from a
        // stand.
        auto wide = ledge_of([](int, int z) { return z < 7 ? 2.5F : 2.88F; });
        wide.radius = 0.3;
        wide.reach = 0.7;
        const edge_world behind(nav_test::baked_beside_faces(wide));
        CHECK(behind.place(behind.at(1.85F, 1.57F, 2.5F)) == node{1, 7, 5});
        for (int z = 0; z < 3; ++z)
            hide_row(map, z);
        const edge_world higher(map);
        CHECK(higher.place(higher.at(1.45F, 0.99F, 2.0F)) == node{1, 7, 4});
        // A body that hangs over the edge cannot climb as high.
        CHECK(higher.ask(higher.at(1.45F, 0.99F, 1.98F)).verdict == no);
    }

    TEST_CASE("a steep ramp that ends at an edge leads a body back down it and along it") {
        // Down from its top, over a floor that is near or far below.
        for (const float top : {0.6F, 1.0F, 3.0F}) {
            CAPTURE(top);
            const auto slope = [&](int x, int) {
                return std::max(0.05F, top - 0.29F * (static_cast<float>(x) - 5.5F));
            };
            const edge_world world(baked(ledge_of(slope)));
            for (const float beyond : {0.02F, 0.1F, 0.18F}) {
                const auto place = place_or_none(world.place(world.at(1.5F - beyond, 1.11F, top - 0.02F)));
                CHECK(place.layer == 1);
                CHECK(place.z == 4);
            }
        }
        // Along its side the stand beside the body counts, whether its column lies a little higher or lower.
        const edge_world side(baked(ledge_of([](int, int z) { return 1.0F + 0.29F * static_cast<float>(z); })));
        for (const float z : {1.02F, 1.125F, 1.24F}) {
            const auto feet = side.at(1.45F, z, 1.0F + 0.29F * (z * 4.0F - 0.5F));
            CHECK(side.place(feet) == node{1, 7, 4});
        }
    }

    TEST_CASE("the floor under a rim has room by its columns and no stand, and the way back leads on over it") {
        auto map = baked(ledge_of([](int x, int) { return x == 6 ? 0.36F : 0.1F; }, 0.5F));
        for (int z = 0; z < map.height; ++z)
            nav_test::hide(map, 5, z, 0);
        const edge_world world(map);
        // The rim itself lies higher than the middle of its column.
        for (const float beyond : {0.05F, 0.15F})
            CHECK(world.place(world.at(3.0F - beyond, 2.2F, 0.58F)) == node{1, 6, 4});
    }

    TEST_CASE("beside a wall a low edge leads back like a high one") {
        for (const float high : {0.45F, 0.6F, 2.5F}) {
            CAPTURE(high);
            auto map = ledge_of([&](int, int) { return high; });
            for (int x = 0; x < map.width; ++x)
                for (int z = 0; z < 3; ++z) {
                    map.at({0, x, z}) = map.at({1, x, z}) = nav_test::gap;
                    map.closed[{x, z}] = {{5.0F, std::numeric_limits<float>::infinity(), 0}};
                }
            const edge_world world(baked(map));
            for (const float x : {1.4F, 1.55F, 1.72F}) {
                const auto place = place_or_none(world.place(world.at(x, 0.9F, high)));
                CHECK(place.layer == 1);
                CHECK(place.z == 4);
            }
            // Farther from the edge the wall is no matter of the edge any more.
            CHECK(world.ask(world.at(2.05F, 0.9F, high)).verdict == no);
        }
    }

    TEST_CASE("on a steep slope a body that only a wall refuses stays where it is") {
        // The next column lies more than a step lower, and the one after it below the reach of the feet.
        struct example {
            float cell;
            double radius, reach;
            int hidden; // rows beside the wall without a stand
        };
        // The wall takes two rows of stands from the wide body, so the walks that show the slope begin two columns
        // away.
        for (const auto& [cell, radius, reach, hidden] :
             {example{0.5F, 0.3, 0.73, 1}, example{1.0F, 0.3, 0.73, 1}, example{0.5F, 0.8, 1.9, 2}})
            for (const float rise : {0.42F, 0.45F, 0.7F})
                for (const bool across : {false, true}) {
                    CAPTURE(cell);
                    CAPTURE(radius);
                    CAPTURE(rise);
                    CAPTURE(across);
                    const auto height = [&](float x, float z) { return rise * (across ? z : x); };
                    level_map map(14, 14);
                    map.cell = cell;
                    map.radius = radius;
                    map.reach = reach;
                    map.climb = 1.0;
                    for (int z = 0; z < map.height; ++z)
                        for (int x = 0; x < map.width; ++x)
                            map.at({0, x, z}) = height(static_cast<float>(x), static_cast<float>(z));
                    for (int x = 0; x < map.width; ++x)
                        for (int z = 0; z < 5; ++z) {
                            map.at({0, x, z}) = nav_test::gap;
                            map.closed[{x, z}] = {{40.0F, std::numeric_limits<float>::infinity(), 0}};
                        }
                    for (int z = 5; z < 5 + hidden; ++z)
                        for (int x = 0; x < map.width; ++x)
                            nav_test::hide(map, x, z, 0);
                    const edge_world world(map);
                    for (const float along : {0.2F, 0.5F, 0.8F})
                        for (const float aside : {0.05F, 0.4F, 0.9F}) {
                            const auto feet = world.at((6.0F + along) * cell, (5.0F + aside) * cell,
                                                       height(5.5F + along, 4.5F + aside));
                            CHECK(world.ask(feet).verdict == no);
                        }
                }
    }

    TEST_CASE("a thin wall on a slope beside an edge ends the way as on level ground") {
        auto map = ledge_of([](int, int z) { return 1.0F + 0.3F * static_cast<float>(z); });
        const edge_world open(baked(map));
        map = baked(map);
        for (int z = 0; z < map.height; ++z)
            if (!std::isnan(map.at({1, 7, z})))
                nav_test::hide(map, 7, z);
        const edge_world world(map);
        const auto feet = world.at(1.45F, 1.125F, 2.2F);
        CHECK(open.place(feet) == node{1, 7, 4});
        CHECK(world.ask(feet).verdict == no);
    }

    TEST_CASE("the ground that carries a body is the one it hangs on") {
        // A body that has sunk far over a low edge lies nearer to the floor below.
        auto low = ledge_of([](int, int) { return 0.42F; });
        low.radius = 0.3;
        low = baked(low);
        // Its face takes the stands beside it on the floor.
        for (int z = 0; z < low.height; ++z)
            if (!std::isnan(low.at({0, 5, z})))
                nav_test::hide(low, 5, z, 0);
        const edge_world sunk(low);
        const auto place = place_or_none(sunk.place(sunk.at(1.42F, 1.11F, 0.16F)));
        CHECK(place.layer == 1);
        // A block beside it that is too high to climb carries nobody whose feet rest a little over a slope.
        const edge_world beside(baked(ledge_of([](int, int z) { return z < 3 ? 1.41F : 1.0F; })));
        CHECK(beside.place(beside.at(1.45F, 0.85F, 1.02F)) == node{1, 7, 3});
    }

    TEST_CASE("over a gap a body only goes to a part of the same level that it touches") {
        const auto parted = [](float right, int first) {
            auto map = ledge_of([&](int x, int) { return x >= first ? right : gap; });
            for (int z = 0; z < map.height; ++z)
                for (int x = 0; x < map.width; ++x)
                    map.at({0, x, z}) = x <= 4 ? 1.0F : gap;
            map = baked(map);
            for (int z = 0; z < map.height; ++z)
                for (int x = 0; x <= 4; ++x)
                    if (!std::isnan(map.at({0, x, z})))
                        nav_test::hide(map, x, z, 0);
            return map;
        };
        // The body hangs on the left part, which has no stand.
        const edge_world near(parted(1.0F, 6)), lower(parted(0.55F, 6)), farther(parted(1.0F, 7));
        const auto feet = near.at(1.4F, 1.11F, 1.0F);
        CHECK(near.place(feet) == node{1, 7, 4});
        // Just behind the edge its cell has no stand yet, and the gap has no column at all.
        CHECK(near.place(near.at(1.72F, 1.11F, 1.0F)) == node{1, 7, 4});
        CHECK(lower.ask(feet).verdict == no);
        CHECK(farther.ask(feet).verdict == no);
    }

    TEST_CASE("at an inner corner over a low floor both sides are one ground") {
        auto map = ledge_where([](int x, int z) { return x >= 6 || z >= 5; });
        map.reach = 0.9;
        for (float& floor : map.levels[1])
            if (!std::isnan(floor))
                floor = 0.6F;
        map = baked(map);
        for (int z = 5; z < map.height; ++z)
            for (int x = 0; x < map.width; ++x)
                if (!std::isnan(map.at({1, x, z})))
                    nav_test::hide(map, x, z);
        // The nearer side carries the body, and the way leads over the other one.
        const edge_world world(map);
        CHECK(world.place(world.at(1.45F, 1.22F, 0.6F)) == node{1, 7, 4});
    }

    TEST_CASE(
        "beside a crease of the edge a body turns to another place only where that lies nearer, and comes to an end") {
        // The higher part of a ledge carries the body, and its step back can end on the other part. Outside the ground
        // lies a step below the higher part and deeper below the other one, or an edge below both.
        struct ledges {
            float cell, high, low, below; // below: the ground outside of the higher part, zero outside of the other one
        };
        constexpr int side = 14;
        int turned = 0, refused = 0;
        for (const unsigned turn : {0U, 1U, 2U, 3U, 4U, 5U, 6U, 7U})
            for (const auto& [cell, high, low, below] :
                 {ledges{0.25F, 0.46F, 0.44F, 0.08F}, ledges{0.25F, 0.73F, 0.37F, 0.0F},
                  ledges{0.5F, 0.52F, 0.42F, 0.14F}}) {
                CAPTURE(turn);
                CAPTURE(high);
                const auto lies = [&](auto x, auto z, auto last) {
                    if ((turn & 1U) != 0)
                        x = last - x;
                    if ((turn & 2U) != 0)
                        z = last - z;
                    return (turn & 4U) != 0 ? std::pair{z, x} : std::pair{x, z};
                };
                const auto height = [&](int x, int z) { return x >= 6 ? (z < 6 ? high : low) : z < 6 ? below : 0.0F; };
                level_map map(side, side, 2);
                map.cell = cell;
                map.radius = 0.3;
                map.reach = 0.9;
                for (int z = 0; z < side; ++z)
                    for (int x = 0; x < side; ++x) {
                        const auto [to_x, to_z] = lies(x, z, side - 1);
                        map.at({x >= 6 ? std::size_t{1} : std::size_t{0}, to_x, to_z}) = height(x, z);
                    }
                const edge_world world(nav_test::baked_beside_faces(map));
                // The live body rests on the highest ground that it touches and can step onto.
                const auto rests = [&](khaoz_nav_vector feet) {
                    const auto origin = world.at(0.0F, 0.0F, 0.0F);
                    float top = 0.0F;
                    for (int z = 0; z < side; ++z)
                        for (int x = 0; x < side; ++x) {
                            const auto [to_x, to_z] = lies(x, z, side - 1);
                            const auto beyond = [&](float from, int column) {
                                return std::max(
                                    std::abs(from - (static_cast<float>(column) + 0.5F) * cell) - cell / 2.0F, 0.0F);
                            };
                            if (std::hypot(beyond(feet.x - origin.x, to_x), beyond(feet.z - origin.z, to_z)) < 0.3F &&
                                height(x, z) <= feet.y - origin.y + 0.4F)
                                top = std::max(top, height(x, z));
                        }
                    return origin.y + top;
                };
                for (const float beyond : {0.03F, 0.05F, 0.19F})
                    for (const float beside : {0.03F, 0.09F, 0.3F}) {
                        CAPTURE(beyond);
                        CAPTURE(beside);
                        const auto [x, z] =
                            lies(6.0F * cell - beyond, 6.0F * cell + beside, static_cast<float>(side) * cell);
                        auto feet = world.at(x, z, high);
                        auto place = world.ask(feet);
                        for (int steps = 0; place.verdict == back; ++steps) {
                            REQUIRE(steps < 40);
                            const float dx = place.feet.x - feet.x, dz = place.feet.z - feet.z;
                            const float away = std::hypot(dx, dz), part = std::min(1.0F, 0.067F / away);
                            khaoz_nav_vector next{feet.x + dx * part, feet.y, feet.z + dz * part};
                            next.y = rests(next);
                            const auto then = world.ask(next);
                            const bool allowed = world.allows(nav_test::back_rule, feet, next);
                            if (then.verdict == back && !(then.cell == place.cell)) {
                                const float left = std::hypot(then.feet.x - next.x, then.feet.z - next.z);
                                CHECK(allowed == (left < away - 0.01F));
                                ++(allowed ? turned : refused);
                            }
                            if (!allowed)
                                break;
                            feet = next;
                            place = then;
                        }
                    }
            }
        CHECK(turned > 0);
        CHECK(refused > 0);
    }

    TEST_CASE("a step back goes down no more than a step, though steps around the corner join the floor to the ledge") {
        // The front ledge lies a step below the one that carries the body, and the floor a step below that.
        level_map map(14, 14, 2);
        map.radius = 0.3;
        for (int z = 0; z < map.height; ++z)
            for (int x = 0; x < map.width; ++x)
                map.at({x < 6 ? std::size_t{0} : std::size_t{1}, x, z}) = x < 6 ? 0.0F : z < 6 ? 0.5F : 0.25F;
        const edge_world world(baked(map));
        for (const float beyond : {0.05F, 0.15F, 0.25F})
            for (const float beside : {0.03F, 0.08F, 0.13F}) {
                CAPTURE(beyond);
                CAPTURE(beside);
                const auto feet = world.at(1.5F - beyond, 1.5F + beside, 0.5F);
                const auto place = world.ask(feet);
                REQUIRE(place.verdict == back);
                REQUIRE(feet.y - place.feet.y > 0.45F);
                for (const float part : {0.5F, 1.0F}) {
                    CAPTURE(part);
                    const float x = feet.x + (place.feet.x - feet.x) * part,
                                z = feet.z + (place.feet.z - feet.z) * part;
                    CHECK(world.allows(nav_test::back_rule, feet, {x, feet.y, z}));
                    CHECK_FALSE(world.allows(nav_test::back_rule, feet, {x, place.feet.y, z}));
                }
            }
        // Just a step down it may go.
        level_map low(14, 14, 2);
        low.radius = 0.3;
        for (int z = 0; z < low.height; ++z)
            for (int x = 0; x < low.width; ++x)
                low.at({x < 6 ? std::size_t{0} : std::size_t{1}, x, z}) = x < 6 ? 0.0F : z < 6 ? 2.5F : 2.12F;
        const edge_world step(baked(low));
        const auto feet = step.at(1.45F, 1.65F);
        const auto place = step.ask(feet);
        REQUIRE(place.verdict == back);
        REQUIRE(feet.y - place.feet.y > 0.37F);
        CHECK(step.allows(nav_test::back_rule, feet, place.feet));
    }

    TEST_CASE("a body more than a step above all ground stands on something else and has no way back") {
        level_map floor(14, 9);
        floor.fill(0, 0.0F);
        const edge_world flat(baked(floor));
        const edge_world ledge(baked(nav_test::straight_ledge()));
        for (const float above : {0.0F, 0.39F, 0.45F, 0.6F}) {
            CAPTURE(above);
            const bool carried = above < 0.4F;
            CHECK(flat.ask(flat.at(1.53F, 1.11F, above)).verdict == (carried ? nav_test::yes : no));
            CHECK(ledge.ask(ledge.at(1.45F, 1.11F, nav_test::ledge_height + above)).verdict == (carried ? back : no));
        }
    }
}
