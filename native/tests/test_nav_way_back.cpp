#include "nav_edge_scenes.hpp"
#include "nav_world_calls.hpp"

using nav_test::back;
using nav_test::back_rule;
using nav_test::baked;
using nav_test::come_back;
using nav_test::edge_world;
using nav_test::gap;
using nav_test::ledge_height;
using nav_test::ledge_where;
using nav_test::level_map;
using nav_test::no;
using nav_test::straight_ledge;
using nav_test::walk_rule;
using nav_test::yes;
using nav_test::nav::direction;
using nav_test::nav::node;

namespace {

/// In one block, with the first stands beyond a border, and over corners of blocks and squares.
constexpr std::array<direction, 4> beside_borders{{{0, 0}, {57, 0}, {58, 60}, {-7, 252}}};

/// The route from near an edge has to be its stand and then the route from there.
nav_test::reply check_route(const edge_world& world, khaoz_nav_vector feet, khaoz_nav_vector goal,
                            bool straighten = true) {
    const nav_test::search_token search;
    nav_test::reply found;
    for (const bool pieces : {false, true}) {
        CAPTURE(pieces);
        auto question = world.question(pieces, search.value, feet, goal);
        question.straighten = static_cast<uint8_t>(straighten);
        found = nav_test::ask(question);
        question.start = world.ask(feet).feet;
        auto there = nav_test::ask(question);
        REQUIRE(there.answer.status != KHAOZ_NAV_STATUS_UNREACHABLE);
        REQUIRE_FALSE(found.route.empty());
        const auto& place = found.route.front();
        CHECK(place.x == question.start.x);
        CHECK(place.z == question.start.z);
        CHECK(place.kind == KHAOZ_NAV_WAYPOINT_WALK);
        // A route that leaves the stand over a link names it already.
        const bool named = there.route.front().x == place.x && there.route.front().z == place.z;
        if (!named) {
            there.route.insert(there.route.begin(), place);
            ++there.answer.raw_waypoint_count;
        }
        CHECK(nav_test::same_answer(found, there));
    }
    return found;
}

} // namespace

TEST_SUITE("nav_way_back") {

    TEST_CASE("from each millimetre near a straight edge a body goes back to the nearest stand behind it") {
        for (const auto first : beside_borders) {
            CAPTURE(first.x);
            const edge_world world(baked(straight_ledge()), first);
            for (int beyond = -255; beyond <= 330; ++beyond) {
                CAPTURE(beyond);
                const float aside = static_cast<float>((beyond + 255) * 37 % 249 + 1) / 1000.0F;
                const auto feet = world.at(1.5F - static_cast<float>(beyond) / 1000.0F, 1.0F + aside);
                const auto start = world.ask(feet);
                if (beyond == 325 || beyond == -250)
                    continue;
                // The first 5 cm behind one radius still lie in a cell whose middle is over the hole. The real edge can
                // lie half a column farther out than here.
                CHECK(start.verdict == (beyond < -250 ? yes : beyond > 325 ? no : back));
                if (start.verdict == back) {
                    CHECK(start.cell == node{1, 7, 4});
                    if (beyond % 20 == 0)
                        come_back(world, feet);
                }
            }
        }
    }

    TEST_CASE("the route from near an edge is the stand and the route from there, bit for bit") {
        auto map = baked(straight_ledge());
        map.link(KHAOZ_NAV_LINK_DROP, {1, 7, 6}, {0, 4, 6});
        for (const auto first : beside_borders) {
            CAPTURE(first.x);
            const edge_world world(map, first);
            for (const float x : {1.31F, 1.5F, 1.69F}) {
                const auto feet = world.at(x, 1.11F);
                CHECK(check_route(world, feet, world.at(2.875F, 1.875F)).answer.straightened == 1);
                check_route(world, feet, world.at(2.875F, 1.875F), false);
                // Over the drop, whose source is the stand of the last start.
                CHECK(check_route(world, feet, world.at(0.4F, 0.4F, 0.0F)).answer.status == KHAOZ_NAV_STATUS_COMPLETE);
                CHECK(check_route(world, world.at(x, 1.6F), world.at(0.4F, 0.4F, 0.0F)).route.size() == 3);
                // The stand itself is the goal.
                CHECK(check_route(world, feet, world.at(1.875F, 1.125F)).route.size() == 1);
            }
        }
    }

    TEST_CASE("a route from near an edge is the same in slices of any size") {
        const edge_world world(baked(straight_ledge()), {57, 0});
        const nav_test::search_token search;
        for (const bool pieces : {false, true}) {
            auto question = world.question(pieces, search.value, world.at(1.4F, 1.11F), world.at(2.875F, 1.875F));
            const auto whole = nav_test::ask(question);
            REQUIRE(whole.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
            for (const uint32_t limit : {1U, 7U, 40U, 300U}) {
                question.work_limit = limit;
                question.resume = 0;
                auto part = nav_test::ask(question);
                question.resume = 1;
                auto spent = part.answer.work_spent;
                while (part.answer.state == KHAOZ_NAV_STATE_WORK_LIMIT) {
                    part = nav_test::ask(question);
                    spent += part.answer.work_spent;
                }
                CHECK(nav_test::same_answer(part, whole));
                CHECK(spent == whole.answer.work_spent);
            }
        }
    }

    TEST_CASE("at a corner the nearest stand counts, and on a ledge the one that the body has under it") {
        const edge_world outer(baked(ledge_where([](int x, int z) { return x >= 6 && z >= 4; })));
        CHECK(outer.place(outer.at(1.38F, 0.88F)) == node{1, 7, 5});
        come_back(outer, outer.at(1.38F, 0.88F));
        // The real edges can lie half a column beyond the last column, along both axes at once.
        for (const auto& [x, z] : {std::pair{1.24F, 0.74F}, std::pair{1.18F, 0.87F}, std::pair{1.37F, 0.68F}}) {
            CHECK(outer.place(outer.at(x, z)) == node{1, 7, 5});
            come_back(outer, outer.at(x, z));
        }
        CHECK(outer.ask(outer.at(1.23F, 0.73F)).verdict == no);
        // The hole is a corner that reaches into the floor, and both sides of it lead back.
        const edge_world inner(baked(ledge_where([](int x, int z) { return x >= 6 || z >= 4; })));
        CHECK(inner.place(inner.at(1.4F, 0.95F)) == node{1, 5, 5});
        CHECK(inner.place(inner.at(1.45F, 0.9F)) == node{1, 7, 3});
        come_back(inner, inner.at(1.4F, 0.95F));

        // Two columns are too narrow for the body, and three have one row of stands for both edges.
        const edge_world narrow(baked(ledge_where([](int x, int) { return x == 6 || x == 7; })));
        const edge_world ridge(baked(ledge_where([](int x, int) { return x >= 6 && x <= 8; })));
        for (const float x : {1.35F, 1.6F, 1.75F, 1.95F, 2.1F})
            CHECK(narrow.ask(narrow.at(x, 1.11F)).verdict == no);
        for (const float x : {1.35F, 1.6F, 2.1F, 2.4F})
            CHECK(ridge.place(ridge.at(x, 1.11F)) == node{1, 7, 4});
    }

    TEST_CASE("nobody goes back over a gap that the body does not reach across") {
        const edge_world world(baked(ledge_where([](int x, int) { return x == 6 || x >= 8; })));
        CHECK(world.ask(world.at(1.7F, 1.11F)).verdict == no);
        // Here it touches both sides.
        CHECK(world.place(world.at(1.85F, 1.11F)) == node{1, 9, 4});
    }

    TEST_CASE("a wall ends the way, whether the columns show it or only the stands beside it") {
        auto shown = straight_ledge();
        for (int z = 0; z < shown.height; ++z) {
            shown.at({1, 7, z}) = gap;
            shown.closed[{7, z}] = {{5.0F, std::numeric_limits<float>::infinity(), 0}};
        }
        const edge_world thick(baked(shown));
        CHECK(thick.ask(thick.at(1.5F, 1.11F)).verdict == no);

        // One that is thinner than a column takes the stands within a radius away and shows in no column.
        auto behind = baked(straight_ledge());
        auto between = behind;
        for (int z = 0; z < behind.height; ++z) {
            if (!std::isnan(behind.at({1, 8, z})))
                nav_test::hide(behind, 8, z);
            if (!std::isnan(between.at({1, 7, z})))
                nav_test::hide(between, 7, z);
        }
        const edge_world own_side(behind);
        const edge_world no_side(between);
        for (const float x : {1.35F, 1.5F, 1.65F}) {
            CHECK(own_side.place(own_side.at(x, 1.11F)) == node{1, 7, 4});
            CHECK(no_side.ask(no_side.at(x, 1.11F)).verdict == no);
        }
        // Without a hole under it a body beside that wall stays refused, and so does one in a narrow gap.
        CHECK(own_side.ask(own_side.at(2.125F, 1.11F)).verdict == no);
        auto passage = ledge_where([](int, int) { return true; });
        for (int x = 0; x < passage.width; ++x)
            for (const int z : {3, 5}) {
                passage.at({1, x, z}) = gap;
                passage.closed[{x, z}] = {{5.0F, std::numeric_limits<float>::infinity(), 0}};
            }
        const edge_world gap_between(baked(passage));
        CHECK(gap_between.ask(gap_between.at(1.6F, 1.125F)).verdict == no);
    }

    TEST_CASE(
        "ground under an overhang that ends below the feet counts as none, and a wall over a room as one on rock") {
        constexpr float open = std::numeric_limits<float>::infinity();
        auto cliff = baked(straight_ledge());
        for (int z = 0; z < cliff.height; ++z)
            for (int x = 0; x < 6; ++x)
                cliff.replaced[{x, z}] = {{0.0F, 1.5F, 0}};
        const edge_world hollow(cliff);
        for (const float x : {1.35F, 1.5F, 1.65F})
            CHECK(hollow.place(hollow.at(x, 1.11F)) == node{1, 7, 4});

        // Something at the height of the body stands in its way, though it has no top to stand on.
        for (auto& [at, column] : cliff.replaced)
            column.front().headroom = ledge_height + 0.5F;
        const edge_world beam(cliff);
        CHECK(beam.ask(beam.at(1.5F, 1.11F)).verdict == no);

        // In the middle of an upper floor. The top of a low wall shows in its column, and a tall one leaves only the
        // room.
        for (const bool tall : {false, true}) {
            CAPTURE(tall);
            auto floor = ledge_where([](int x, int) { return x != 6; });
            for (int z = 0; z < floor.height; ++z) {
                floor.at({0, 6, z}) = gap;
                for (int x = 0; x < floor.width; ++x)
                    floor.replaced[{x, z}] = {{0.0F, ledge_height - 0.3F, 0}, {ledge_height, open, 0}};
                floor.replaced[{6, z}] = {{0.0F, ledge_height - 0.3F, 0}};
                if (!tall)
                    floor.replaced[{6, z}].push_back({5.0F, open, 0});
            }
            const edge_world rooms(baked(floor));
            for (const float from_wall : {0.01F, 0.06F, 0.12F}) {
                const auto left = rooms.at(1.5F - from_wall, 1.11F), right = rooms.at(1.75F + from_wall, 1.11F);
                CHECK(rooms.place(left) == (tall ? std::optional(node{1, 4, 4}) : std::nullopt));
                CHECK(rooms.place(right) == (tall ? std::optional(node{1, 8, 4}) : std::nullopt));
            }
        }
    }

    TEST_CASE("a body at an edge beside a wall goes back along it, though it already touches its column") {
        auto map = straight_ledge();
        for (int x = 0; x < map.width; ++x)
            for (int z = 0; z < 3; ++z) {
                map.at({0, x, z}) = map.at({1, x, z}) = gap;
                map.closed[{x, z}] = {{5.0F, std::numeric_limits<float>::infinity(), 0}};
            }
        const edge_world world(baked(map));
        for (int beyond = -190; beyond <= 190; beyond += 10)
            for (const float from_wall : {0.1F, 0.15F, 0.21F}) {
                const auto feet = world.at(1.5F - static_cast<float>(beyond) / 1000.0F, 0.75F + from_wall);
                CHECK(world.place(feet) == node{1, 7, 4});
                if (beyond % 50 == 0)
                    come_back(world, feet);
            }
        // Off the hole, but in a cell whose middle is too near to the wall. Farther from the edge that is no matter of
        // the edge any more.
        CHECK(world.place(world.at(1.8F, 0.96F)) == node{1, 7, 4});
        come_back(world, world.at(1.8F, 0.96F));
        CHECK(world.ask(world.at(2.05F, 0.96F)).verdict == no);
        // The map ends half a metre behind this body.
        const edge_world border(baked(straight_ledge()));
        for (const float x : {1.45F, 1.72F}) {
            CHECK(border.place(border.at(x, 2.0F)) == node{1, 7, 7});
            come_back(border, border.at(x, 2.0F));
        }
        // Not nearer to the wall than it is now, also where the line to the stand allows it.
        const auto feet = world.at(1.45F, 0.85F);
        CHECK(world.allows(back_rule, feet, world.at(1.5F, 0.86F)));
        CHECK_FALSE(world.allows(back_rule, feet, world.at(1.47F, 0.845F)));
    }

    TEST_CASE("a step that the bake does not know ends the way, though the columns show none of it") {
        // The way to the nearest stand leads over a hidden cell, and the one to the next stand leads past it.
        for (const bool parted : {false, true}) {
            level_map map(14, 9, 3);
            for (int z = 0; z < map.height; ++z)
                for (int x = 0; x < map.width; ++x)
                    if (z < 3)
                        map.closed[{x, z}] = {{5.0F, std::numeric_limits<float>::infinity(), 0}};
                    else if (x < 6)
                        map.at({0, x, z}) = 0.0F;
                    else
                        map.at({parted && x >= 9 ? std::size_t{2} : std::size_t{1}, x, z}) = ledge_height;
            auto bake = baked(map);
            nav_test::hide(bake, 7, 4);
            const edge_world world(bake);
            const auto found = world.place(world.at(1.69F, 0.85F));
            CAPTURE(parted);
            CHECK(found == (parted ? std::nullopt : std::optional(node{1, 9, 4})));
        }
    }

    TEST_CASE("a footprint that is asked about one way after another answers as a new one") {
        const nav_test::held_map held(baked(ledge_where([](int x, int z) { return x >= 6 && (z < 4 || x != 9); })));
        const nav_test::nav::map_columns columns(*held.whole.bodies[0]->owner);
        const auto run = [](auto& request) {
            while (request.next() != nav_test::nav::operation::done)
                request.step(64);
            return request.accepted();
        };
        nav_test::nav::footprint_request again(columns, {}, 0);
        int allowed = 0, refused = 0;
        // Each straight way follows a slanted one, whose limits for a row leave out columns of the straight one.
        for (int i = 0; i < 400; ++i) {
            const float x = 1.75F + static_cast<float>(i * 7 % 60) / 100.0F;
            const float z = 0.4F + static_cast<float>(i * 13 % 120) / 100.0F;
            const float end = i % 2 == 0 ? 0.4F + static_cast<float>(i * 29 % 120) / 100.0F : z;
            const khaoz_nav_segment way{{x, ledge_height, z}, {x + 1.1F, ledge_height, end}};
            nav_test::nav::footprint_request fresh(columns, way, 0);
            again.restart(way);
            const bool wanted = run(fresh);
            CHECK(run(again) == wanted);
            ++(wanted ? allowed : refused);
        }
        CHECK(allowed > 50);
        CHECK(refused > 50);
    }

    TEST_CASE("a closed door ends the way for the view that closes it") {
        auto map = baked(straight_ledge());
        for (int z = 0; z < map.height; ++z)
            map.areas[{7, z}] = 4;
        const edge_world world(map);
        const auto feet = world.at(1.5F, 1.11F);
        CHECK(world.place(feet) == node{1, 7, 4});
        nav_test::token closed;
        khaoz_worldstore_token pieces = 0;
        REQUIRE(khaoz_nav_map_exclude(world.map(), 4, &closed.value) == KHAOZ_OK);
        REQUIRE(khaoz_nav_world_view(world.world().token(), 0, 4, &pieces) == KHAOZ_OK);
        CHECK(world.ask(feet, closed.value, pieces).verdict == no);
        CHECK(khaoz_nav_world_release(pieces) == KHAOZ_OK);
    }

    TEST_CASE("the level of the body counts, also when it has sunk over the edge") {
        auto map = straight_ledge();
        map.levels.emplace_back(map.cells(), 5.5F);
        const edge_world storeys(baked(map));
        CHECK(storeys.place(storeys.at(1.45F, 1.11F)) == node{1, 7, 4});
        CHECK(storeys.place(storeys.at(1.35F, 1.11F, ledge_height - 0.09F)) == node{1, 7, 4});
        CHECK(storeys.ask(storeys.at(1.45F, 1.11F, ledge_height - 1.0F)).verdict == no);
        // Something that stands beside the ledge up to the body's head is no hole. The body keeps away from it.
        auto fence = straight_ledge();
        for (int z = 0; z < fence.height; ++z)
            for (const int x : {4, 5})
                fence.closed[{x, z}] = {{3.5F, std::numeric_limits<float>::infinity(), 0}};
        const edge_world fenced(baked(fence));
        CHECK(fenced.ask(fenced.at(1.6F, 1.11F)).verdict == no);

        // A drop of more than one step that is still within the reach of the footprint.
        auto low = straight_ledge();
        for (float& height : low.levels[1])
            height -= ledge_height - 0.45F;
        const edge_world kerb(baked(low));
        CHECK(kerb.ask(kerb.at(1.51F, 1.11F, 0.45F)).verdict == yes);
        CHECK(kerb.place(kerb.at(1.4F, 1.11F, 0.45F)) == node{1, 6, 4});
        come_back(kerb, kerb.at(1.4F, 1.11F, 0.45F));
        // The ground below is a stand too, and no way leads from there to the one on the kerb.
        CHECK(kerb.ask(kerb.at(1.42F, 1.11F, 0.0F)).verdict == yes);
        CHECK_FALSE(kerb.allows(back_rule, kerb.at(1.4F, 1.11F, 0.45F), kerb.at(1.42F, 1.11F, 0.0F)));

        // Two steps up from the ledge nobody goes back.
        auto raised = straight_ledge();
        for (int z = 0; z < raised.height; ++z)
            for (int x = 7; x < raised.width; ++x)
                raised.at({1, x, z}) = ledge_height + 0.45F;
        const edge_world step(baked(raised));
        CHECK(step.ask(step.at(1.5F, 1.11F)).verdict == no);
    }

    TEST_CASE("the rule for a step back allows nothing that leads away, along the edge or off a stand") {
        const edge_world world(baked(straight_ledge()));
        const auto feet = world.at(1.45F, 1.125F);
        const auto allows = [&](float x, float z) { return world.allows(back_rule, feet, world.at(x, z)); };
        CHECK(allows(1.45F, 1.125F));
        CHECK(allows(1.5F, 1.125F));
        CHECK(allows(1.5F, 1.13F));
        CHECK(allows(1.875F, 1.125F));
        CHECK_FALSE(allows(1.44F, 1.125F));
        CHECK_FALSE(allows(1.45F, 1.135F));
        CHECK_FALSE(allows(1.45F, 1.115F));
        CHECK_FALSE(allows(1.46F, 1.255F));
        CHECK_FALSE(allows(2.375F, 1.125F));
        // At most a quarter of the radius beside the line, whether the end is a stand or not.
        for (const float x : {1.5F, 1.8F}) {
            CHECK(allows(x, 1.17F));
            CHECK_FALSE(allows(x, 1.18F));
        }
        CHECK_FALSE(world.allows(back_rule, world.at(1.41F, 1.005F), world.at(1.4F, 1.12F)));
        CHECK_FALSE(world.allows(back_rule, world.at(1.75F, 1.125F), world.at(1.65F, 1.125F)));
        CHECK_FALSE(world.allows(back_rule, world.at(1.75F, 1.125F), world.at(1.8F, 1.125F)));
        CHECK_FALSE(world.allows(back_rule, world.at(0.5F, 1.125F, 0.0F), world.at(0.55F, 1.125F, 0.0F)));
        // A capsule can rest so high over its surface that its own ground seems to lie a step below and the next not.
        level_map lifted(14, 9);
        lifted.lift = 0.3F;
        for (int z = 0; z < lifted.height; ++z)
            for (int x = 0; x < lifted.width; ++x)
                lifted.at({0, x, z}) = x < 7 ? 0.0F : 0.1F;
        const edge_world resting(lifted);
        CHECK(resting.ask(resting.at(1.6F, 1.1F, 0.45F)).verdict == yes);
        CHECK_FALSE(resting.allows(back_rule, resting.at(1.6F, 1.1F, 0.45F), resting.at(1.65F, 1.1F, 0.45F)));
        for (const auto rule : {uint32_t{KHAOZ_NAV_SEGMENT_FOOTPRINT}, walk_rule})
            CHECK_FALSE(world.allows(rule, feet, world.at(1.5F, 1.125F)));
        const khaoz_nav_segment step{feet, feet};
        uint8_t answer = 7;
        CHECK(khaoz_nav_check_segments(world.map(), 3, &step, 1, &answer) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(answer == 7);
    }

    TEST_CASE("a route from near an edge holds and waits for every block that its start can depend on") {
        auto beside_a_wall = straight_ledge();
        for (int x = 0; x < beside_a_wall.width; ++x)
            for (int z = 0; z < 3; ++z) {
                beside_a_wall.at({0, x, z}) = beside_a_wall.at({1, x, z}) = gap;
                beside_a_wall.closed[{x, z}] = {{5.0F, std::numeric_limits<float>::infinity(), 0}};
            }
        struct example {
            level_map map;
            direction first;
            khaoz_nav_vector near, stands, goal;
            khaoz_nav_block_place other;
        };
        // The hole lies in the other block, and then the farthest stands do, which no leg of the route touches.
        const std::array<example, 2> examples{
            {{beside_a_wall, {58, 0}, {1.9F, 0, 0.96F}, {1.9F, 0, 1.125F}, {2.875F, 0, 1.625F}, {0, 0}},
             {straight_ledge(), {53, 0}, {1.7F, 0, 1.11F}, {1.9F, 0, 1.125F}, {2.125F, 0, 1.375F}, {1, 0}}}};
        for (const auto& [map, first, near_edge, on_a_stand, end, other] : examples) {
            CAPTURE(first.x);
            const edge_world world(baked(map), first);
            const auto token = world.world().token();
            const auto goal = world.at(end.x, end.z);
            const nav_test::kept_route near(token, world.at(near_edge.x, near_edge.z), goal, 0.2);
            const nav_test::kept_route ordinary(token, world.at(on_a_stand.x, on_a_stand.z), goal, 0.2);
            REQUIRE(world.ask(near.start).verdict == back);
            REQUIRE(world.ask(ordinary.start).verdict == yes);
            khaoz_nav_refusal refusal{};
            REQUIRE(khaoz_nav_world_change(token, nullptr, 0, &other, 1, &refusal) == KHAOZ_OK);
            REQUIRE(refusal.present == 0);
            CHECK_FALSE(near.current());
            CHECK(ordinary.current());

            for (const auto start : {near.start, ordinary.start}) {
                const nav_test::search_token search;
                std::array<khaoz_nav_waypoint, 64> waypoints{};
                khaoz_nav_world_question question{};
                question.byte_size = sizeof(question);
                question.abi_version = khaoz_native_abi_version();
                question.question = world.question(true, search.value, start, goal);
                question.waypoints = waypoints.data();
                question.waypoint_capacity = static_cast<uint32_t>(waypoints.size());
                khaoz_nav_world_answer answer{};
                REQUIRE(khaoz_nav_world_path(&question, &answer) == KHAOZ_OK);
                const bool waits = start.x == near.start.x && start.z == near.start.z;
                CHECK(answer.answer.state == (waits ? KHAOZ_NAV_STATE_MISSING_BLOCK : KHAOZ_NAV_STATE_READY));
                if (waits) {
                    CHECK(answer.missing.x == other.x);
                    CHECK(answer.missing.z == other.z);
                }
            }
        }
    }

    TEST_CASE("the block of the stand is waited for, and closed it is no ground and no hole") {
        // The edge lies in block 0 and its first stands in block 1.
        const auto map = baked(straight_ledge());
        const edge_world world(map, {57, 0});
        const auto feet = world.at(1.45F, 1.11F);
        const nav_test::search_token search, closing;
        khaoz_nav_world_question question{};
        std::array<khaoz_nav_waypoint, 64> waypoints{};
        question.byte_size = sizeof(question);
        question.abi_version = khaoz_native_abi_version();
        question.question = world.question(true, search.value, feet, world.at(2.875F, 1.875F));
        question.waypoints = waypoints.data();
        question.waypoint_capacity = static_cast<uint32_t>(waypoints.size());
        const auto ask = [&] {
            khaoz_nav_world_answer answer{};
            REQUIRE(khaoz_nav_world_path(&question, &answer) == KHAOZ_OK);
            return answer;
        };
        const auto whole = ask();
        REQUIRE(whole.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        const auto first = waypoints.front();
        const auto starts = [&] {
            khaoz_nav_cell cell{};
            khaoz_nav_world_verdict verdict{};
            REQUIRE(khaoz_nav_world_find_starts(world.world().token(), &feet, 1, &cell, &verdict) == KHAOZ_OK);
            return verdict;
        };
        const auto steps = [&] {
            const khaoz_nav_segment step{feet, world.at(1.5F, 1.11F)};
            khaoz_nav_world_verdict verdict{};
            REQUIRE(khaoz_nav_world_check_segments(world.world().token(), back_rule, &step, 1, &verdict) == KHAOZ_OK);
            return verdict;
        };
        CHECK(starts().verdict == back);
        CHECK(steps().verdict == yes);

        world.world().change(std::array{khaoz_nav_block_place{1, 0}});
        for (const auto& verdict : {starts(), steps()}) {
            CHECK(verdict.verdict == KHAOZ_NAV_VERDICT_BLOCK);
            CHECK(verdict.need.present == 1);
            CHECK(verdict.need.block.x == 1);
            CHECK(verdict.need.block.z == 0);
        }
        const auto waiting = ask();
        CHECK(waiting.answer.state == KHAOZ_NAV_STATE_MISSING_BLOCK);
        CHECK(waiting.missing.x == 1);
        question.question.search = closing.value;
        question.close_missing = 1;
        const auto closed = ask();
        CHECK(closed.answer.status == KHAOZ_NAV_STATUS_UNREACHABLE);
        CHECK(closed.used_closed == 1);

        // The body itself reaches into the block behind Z 1.25, which could hold anything while it is closed.
        const edge_world beside(map, {20, 59});
        beside.world().change(std::array{khaoz_nav_block_place{0, 1}});
        question.question.view = beside.world().token();
        question.question.start = beside.at(1.45F, 1.15F);
        question.question.goal.anchor = beside.at(2.875F, 0.625F);
        CHECK(ask().answer.status == KHAOZ_NAV_STATUS_UNREACHABLE);
        question.question.start = beside.at(1.45F, 1.0F);
        CHECK(ask().answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        question.question = world.question(true, search.value, feet, world.at(2.875F, 1.875F));

        const nav_test::world_input input(world.world().loaded().pieces);
        const auto blocks = input.blocks(world.world().loaded().pieces, {0, 0}, 0b0010);
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_change(world.world().token(), &blocks, 1, nullptr, 0, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        REQUIRE(khaoz_nav_blocks_release(blocks) == KHAOZ_OK);
        question.close_missing = 0;
        question.question.resume = 1;
        const auto resumed = ask();
        CHECK(resumed.answer.state == KHAOZ_NAV_STATE_READY);
        CHECK(resumed.answer.price == whole.answer.price);
        CHECK(resumed.answer.waypoint_count == whole.answer.waypoint_count);
        CHECK(waypoints.front().x == first.x);
        CHECK(waypoints.front().z == first.z);
        CHECK(starts().verdict == back);
    }
}
