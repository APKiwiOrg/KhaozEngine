#include "nav_level_map.hpp"
#include "worlddata/nav/block_walk.hpp"
#include "worlddata/nav/piece_refusal.hpp"

using nav_test::cut_and_read;
using nav_test::footbridge;
using nav_test::held_map;
using nav_test::level_map;
using nav_test::nav::block_place;
using nav_test::nav::direction;
using nav_test::nav::no_rank;

namespace {

namespace nav = nav_test::nav;

nav_test::cut_pieces round_trip(const nav_test::whole_map& map) {
    auto pieces = cut_and_read(map);
    const auto found = compare(map, pieces);
    CHECK(found.total() == 0);
    CHECK(found.compared_cells > 0);
    return pieces;
}

uint8_t same_layer(const nav::block& block, nav::stand_place at, std::size_t to) {
    const auto& body = block.bodies()[0];
    return body.same_layer(body.surface_of(at), at, to);
}

} // namespace

TEST_SUITE("nav_pieces") {

    TEST_CASE("a closed corner stays closed when its cells have the same rank in another layer") {
        level_map map(4, 4, 2);
        map.fill(0, 0.0F);
        // The cells beside the diagonal belong to the other layer at the same height, so both have rank zero.
        for (const auto& [x, z] : {std::pair{2, 1}, std::pair{1, 2}}) {
            map.at({0, x, z}) = nav_test::gap;
            map.at({1, x, z}) = 0.0F;
        }
        const held_map held(map);
        const auto pieces = round_trip(held.whole);
        const auto& block = *pieces.blocks.at({0, 0});
        const auto& body = block.bodies()[0];
        CHECK((unsigned{body.steps(body.surface_of({1, 1, 0}))} >> 4U & 1U) == 1);
        CHECK(same_layer(block, {1, 1, 0}, 4) == 0);
        CHECK(same_layer(block, {1, 1, 0}, 0) == no_rank);
        CHECK(same_layer(block, {1, 1, 0}, 2) == no_rank);
        CHECK(body.stand_count(2, 1) == 1);
    }

    TEST_CASE("a footbridge keeps its layer from the ramp over the deck, whatever block and square it crosses") {
        const auto map = footbridge();
        for (const direction first : {direction{0, 0}, direction{52, 60}, direction{-12, -4}}) {
            CAPTURE(first.x);
            const held_map held(map, first);
            const auto pieces = round_trip(held.whole);
            // The rank goes from zero on the ramp to one over the ground, in both directions.
            const auto at = [&](int x, int z) {
                const int wx = x + first.x;
                const int wz = z + first.z;
                const auto block = nav::block_at({0, 0}, wx, wz);
                return std::tuple(pieces.blocks.at(block), wx - block.x * nav::block_side,
                                  wz - block.z * nav::block_side);
            };
            const auto [low, low_x, low_z] = at(5, 4);
            const auto [high, high_x, high_z] = at(6, 4);
            CHECK(low->bodies()[0].stand_count(low_x, low_z) == 1);
            CHECK(high->bodies()[0].stand_count(high_x, high_z) == 2);
            CHECK(same_layer(*low, {low_x, low_z, 0}, 0) == 1);
            CHECK(same_layer(*high, {high_x, high_z, 1}, 1) == 0);
            CHECK(same_layer(*high, {high_x, high_z, 0}, 1) == no_rank);
        }
    }

    TEST_CASE("an edit reaches the neighbours through the digests that they relied on") {
        // Ground over the border of two squares. Above it two ledges meet there, too far apart in height for a step.
        level_map before(192, 8, 3);
        before.fill(0, 0.0F);
        for (int x = 0; x < 192; ++x)
            before.at({1, x, 7}) = x < 64 ? 4.0F : 5.0F;
        const direction first{192, 8};
        const auto squares = [&](const level_map& map) { return cut_and_read(held_map(map, first).whole).squares; };
        const auto relied = [](const nav::square_facts& facts, block_place place) {
            const auto at = std::ranges::find(facts.relied, place, &nav::relied_block::place);
            REQUIRE(at != facts.relied.end());
            return at->digest;
        };
        const auto old = squares(before);
        const block_place border{4, 0};
        REQUIRE(relied(old.at({0, 0}), border) == old.at({1, 0}).digests[0]);

        SUBCASE("a level that is added beside the border changes the block and what its neighbour relied on") {
            auto after = before;
            after.at({2, 70, 3}) = 3.0F;
            const auto now = squares(after);
            CHECK(now.at({1, 0}).digests[0] != old.at({1, 0}).digests[0]);
            CHECK(relied(now.at({0, 0}), border) == now.at({1, 0}).digests[0]);
            CHECK(relied(old.at({0, 0}), border) != now.at({1, 0}).digests[0]);
            // What a square relied on is in no digest of its own.
            CHECK(now.at({0, 0}).digests == old.at({0, 0}).digests);
        }

        SUBCASE("an edit far away that only moves a ledge to another layer changes the notes that lead out") {
            auto after = before;
            for (int x = 64; x < 192; ++x)
                std::swap(after.at({1, x, 7}), after.at({2, x, 7}));
            const auto now = squares(after);
            for (const int32_t x : {0, 1}) {
                const auto& a = old.at({x, 0});
                const auto& b = now.at({x, 0});
                for (std::size_t i = 0; i < a.blocks.size(); ++i) {
                    CHECK(a.blocks[i].ground.counts == b.blocks[i].ground.counts);
                    CHECK(a.blocks[i].bodies[0].stands == b.blocks[i].bodies[0].stands);
                    CHECK(a.blocks[i].bodies[0].steps == b.blocks[i].bodies[0].steps);
                }
            }
            CHECK(relied(old.at({0, 0}), border) != now.at({1, 0}).digests[0]);
            CHECK(now.at({0, 0}).digests[3] != old.at({0, 0}).digests[3]);
            CHECK(now.at({1, 0}).digests[0] != old.at({1, 0}).digests[0]);
            // The notes inside a square are no concern of another one.
            CHECK(now.at({1, 0}).digests[1] == old.at({1, 0}).digests[1]);
            CHECK(now.at({1, 0}).digests[1] != khaoz::worlddata::digest256{});
        }
    }

    TEST_CASE("a drop lands two squares away and names what lies between as relied on") {
        level_map map(600, 3);
        map.at({0, 1, 1}) = 9.0F;
        for (int x = 2; x < 600; ++x)
            map.at({0, x, 1}) = 0.5F;
        map.link(KHAOZ_NAV_LINK_DROP, {0, 1, 1}, {0, 590, 1});
        const held_map held(map, {4, 300});
        const auto pieces = round_trip(held.whole);
        const auto& source = pieces.squares.at({0, 1});
        const auto& body = pieces.blocks.at({0, 4})->bodies()[0];
        const auto links = body.links(body.surface_of({5, 45, 0}));
        REQUIRE(links.size() == 1);
        CHECK(links[0].dx == 589);
        CHECK(links[0].landing == 0.5F);
        for (int32_t x = 4; x <= 9; ++x)
            CHECK(std::ranges::find(source.relied, block_place{x, 4}, &nav::relied_block::place) !=
                  source.relied.end());
        // Nothing else leads out of the ledge, and the way there is open.
        const auto label = body.component(body.surface_of({5, 45, 0}));
        CHECK(std::ranges::count(body.outer_stands(), label, &nav::outer_stand::component) == 1);
    }

    TEST_CASE("a drop relies on the ground within twice the radius of its way") {
        // The bake proves the way down over twice the radius, which for a wide body is more than its feet can touch.
        level_map map(400, 130);
        map.radius = 0.75;
        map.fill(0, 0.0F);
        // The next row of blocks begins at 64.
        for (const int z : {57, 58, 59})
            map.at({0, 250, z}) = 9.0F;
        const held_map wide(map);
        const auto relies = [&](double radius, int z) {
            auto other = map;
            other.radius = radius;
            other.link(KHAOZ_NAV_LINK_DROP, {0, 250, z}, {0, 330, z});
            const held_map held(other);
            const nav_test::whole_map both{{held.whole.bodies[0], wide.whole.bodies[0]}, {}, {}, {}, {}};
            const auto facts = both.cut().square({0, 0}, 7);
            return std::ranges::find(facts.relied, block_place{5, 1}, &nav::relied_block::place) != facts.relied.end();
        };
        CHECK(relies(0.75, 58));
        CHECK_FALSE(relies(0.75, 57));
        // A narrow body takes only the margin of a stand from the wide one beside it, which is five columns.
        CHECK(relies(0.2, 59));
        CHECK_FALSE(relies(0.2, 58));
    }

    TEST_CASE("a swimming body keeps its own columns beside the ground that a walking one reads") {
        level_map walker(80, 6);
        walker.fill(0, 1.0F);
        std::vector<khaoz_nav_water> water;
        level_map swimmer = walker;
        for (int z = 0; z < 6; ++z)
            for (int x = 60; x < 70; ++x) {
                // A walker may not enter the deep bed, and one column has water over no ground at all.
                walker.at({0, x, z}) = nav_test::gap;
                if (x != 65)
                    walker.closed[{x, z}] = {{-3.0F, std::numeric_limits<float>::infinity(), 0}};
                swimmer.at({0, x, z}) = 0.875F;
                swimmer.replaced[{x, z}] = {{0.875F, std::numeric_limits<float>::infinity(), 4}};
                water.push_back({static_cast<uint32_t>(z * 80 + x), 1.25F, 4});
            }
        swimmer.closed = walker.closed;
        const held_map walks(walker, {0, 253});
        const held_map swims(swimmer, {0, 253});
        const auto ground = walker.capture(false);
        nav_test::whole_map both{
            {walks.whole.bodies[0], swims.whole.bodies[0]}, ground.columns, water, walks.whole.first, {}};
        const auto pieces = round_trip(both);
        const auto& wet = *pieces.blocks.at({0, 3});
        CHECK(wet.bodies()[0].own() == nav::own_columns::none);
        CHECK(wet.bodies()[1].own() == nav::own_columns::ground);
        CHECK(wet.water().size() == 12);
        const auto bed = wet.ground().column(60, 61);
        REQUIRE(bed.count == 1);
        CHECK(wet.ground().height(bed.first) == -3.0F);
        CHECK(wet.bodies()[1].columns().surface(wet.bodies()[1].surface_of({60, 61, 0})).areas == 4);
        CHECK(&wet.bodies()[0].columns() == &wet.ground());
    }

    TEST_CASE("more connected areas than labels share the last one and never the label of another area") {
        level_map map(64, 64);
        for (int z = 0; z < 64; z += 2)
            for (int x = 0; x < 64; x += 2)
                map.at({0, x, z}) = 0.0F;
        const auto pieces = round_trip(held_map(map).whole);
        const auto& body = pieces.blocks.at({0, 0})->bodies()[0];
        CHECK(body.component_count() == 1024);
        std::vector<std::size_t> cells(256);
        for (uint32_t i = 0; i < body.columns().size(); ++i)
            ++cells[body.component(i)];
        for (std::size_t label = 0; label < nav::block_body::crowded; ++label)
            CHECK(cells[label] == 1);
        CHECK(cells[nav::block_body::crowded] == 1024 - nav::block_body::crowded);
        CHECK(cells[255] == 0);
        CHECK(body.component_size(0) == 1);
        CHECK(body.component_size(nav::block_body::crowded) == cells[nav::block_body::crowded]);
    }

    TEST_CASE("a block of one open area keeps nine bytes for a surface and no label") {
        level_map map(192, 192);
        map.fill(0, 0.0F);
        const auto pieces = round_trip(held_map(map).whole);
        const auto& block = *pieces.blocks.at({1, 1});
        CHECK(block.bodies()[0].component_count() == 1);
        CHECK(block.bodies()[0].component_size(0) == nav::block_columns);
        // The height, the height at rest and the steps, and besides the stands around the block that it leads to.
        CHECK(block.storage_bytes() < nav::block_columns * 9 + 3072);
    }

    TEST_CASE("a window with every column that a square relied on writes the file of the whole world") {
        for (const bool turned : {false, true}) {
            CAPTURE(turned);
            const auto along = [turned](int far, int near) {
                return turned ? direction{near, far} : direction{far, near};
            };
            const auto size = along(760, 8);
            level_map world(size.x, size.z);
            world.fill(0, 0.0F);
            const auto at = [&](int far, int near) {
                const auto place = along(far, near);
                return nav_test::level_place{0, place.x, place.z};
            };
            world.at(at(500, 3)) = 3.0F;
            world.areas[{at(300, 4).x, at(300, 4).z}] = 4;
            // The drop leads out of the square, over the block beside it and into the next one.
            world.link(KHAOZ_NAV_LINK_DROP, at(500, 3), at(590, 3));
            const held_map whole(world);
            const auto square = along(1, 0);
            const auto file = nav::write_square(whole.whole.cut().square(square, 7));
            const nav::world_edge edge{0.0F, 0.0F, static_cast<float>(size.x) * world.cell,
                                       static_cast<float>(size.z) * world.cell};
            // The refusal that the window from one column to another gives, or none and then the same file.
            const auto refusal = [&](int from, int to, const nav::world_edge& end) {
                const held_map part(world.window(along(from, 0), along(to - from + 1, 8)), along(from, 0));
                auto window = part.whole;
                window.edge = end;
                try {
                    const auto same = nav::write_square(window.cut().square(square, 7)) == file;
                    CHECK(same);
                } catch (const nav::piece_refused& refused) {
                    CHECK(refused.detail.reason == KHAOZ_NAV_PIECE_REASON_FRAME);
                    CHECK((turned ? refused.detail.x : refused.detail.z) == 0);
                    return turned ? refused.detail.z : refused.detail.x;
                }
                return -1;
            };
            // Three columns are the reach of the body, beside the block before the square and the one with the landing.
            const int first = 192 - 3;
            const int last = 639 + 3;
            CHECK(refusal(first, last, edge) == -1);
            CHECK(refusal(first + 1, last, edge) == first);
            CHECK(refusal(first, last - 1, edge) == last);
            // A square that no column of the world reaches needs none of them.
            held_map part(world.window(along(first, 0), along(9, 8)), along(first, 0));
            part.whole.edge = edge;
            const auto beyond = along(-2, 0);
            CHECK(part.whole.cut().square(beyond, 7).relied.size() ==
                  whole.whole.cut().square(beyond, 7).relied.size());
        }
    }

    TEST_CASE("a map gives the same bytes whatever the order of its layers and links") {
        auto map = footbridge();
        map.link(KHAOZ_NAV_LINK_DROP, {1, 10, 4}, {0, 10, 5});
        map.link(KHAOZ_NAV_LINK_DROP, {1, 10, 4}, {0, 10, 3});
        map.link(KHAOZ_NAV_LINK_DROP, {1, 10, 4}, {0, 11, 5});
        map.link(KHAOZ_NAV_LINK_HOP, {1, 10, 4}, {0, 9, 5});
        const direction first{-12, -4};
        const held_map plain(map, first);
        const held_map turned(map, first, {1, 0});
        const auto once = cut_and_read(plain.whole).files;
        CHECK(once.size() == 4);
        CHECK(once == cut_and_read(plain.whole).files);
        CHECK(once == cut_and_read(turned.whole).files);
    }

    TEST_CASE("a map that the format cannot hold is refused with its reason and column") {
        level_map map(8, 4, 2);
        map.fill(0, 0.0F);
        map.at({1, 5, 2}) = 3.0F;
        const direction first{-3, 70};
        const auto refusal = [&](const nav_test::whole_map& whole) {
            try {
                static_cast<void>(whole.cut().square({0, 0}, 7));
            } catch (const nav::piece_refused& refused) {
                return refused.detail;
            }
            return khaoz_nav_refusal{};
        };
        REQUIRE(refusal(held_map(map, first).whole).present == 0);

        SUBCASE("a drop below its distance") {
            map.link(KHAOZ_NAV_LINK_DROP, {1, 5, 2}, {0, 7, 2});
            map.links.back().cost = 0.49F;
            const auto refused = refusal(held_map(map, first).whole);
            CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_PRICE);
            CHECK(refused.section == KHAOZ_NAV_PIECE_MAP);
            CHECK(refused.x == 2);
            CHECK(refused.z == 72);
        }
        SUBCASE("a drop that rises") {
            map.at({1, 5, 2}) = -3.0F;
            map.link(KHAOZ_NAV_LINK_DROP, {1, 5, 2}, {0, 7, 2});
            CHECK(refusal(held_map(map, first).whole).reason == KHAOZ_NAV_PIECE_REASON_PRICE);
        }
        SUBCASE("two layers at one height") {
            map.at({1, 5, 2}) = 0.0F;
            const auto refused = refusal(held_map(map, first).whole);
            CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_CELL);
            CHECK(refused.x == 2);
        }
        SUBCASE("a capture that ends before or after the path world") {
            auto whole = held_map(map, first);
            const auto rows = whole.whole.capture().rows;
            whole.whole.edge = {rows.min_x, rows.min_z, rows.max_x + 0.125F, rows.max_z};
            auto refused = refusal(whole.whole);
            CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_FRAME);
            CHECK(refused.x == first.x + 8);
            CHECK(refused.z == first.z);
            whole.whole.edge = {rows.min_x, rows.min_z, rows.max_x - 0.125F, rows.max_z};
            CHECK(refusal(whole.whole).reason == KHAOZ_NAV_PIECE_REASON_FRAME);
        }
        SUBCASE("a body whose footprint reaches farther than a link") {
            map.radius = 300.0;
            CHECK(refusal(held_map(map, first).whole).reason == KHAOZ_NAV_PIECE_REASON_BODY);
        }
        SUBCASE("more surfaces than a square may have") {
            level_map flat(256, 256);
            flat.fill(0, 0.0F);
            const held_map walks(flat);
            auto rows = flat.capture(false);
            rows.surfaces.clear();
            for (std::size_t column = 0; column < flat.cells(); ++column) {
                for (int level = 0; level < 9; ++level)
                    rows.surfaces.push_back({static_cast<float>(level), 1.0F, 0});
                rows.starts[column + 1] = static_cast<uint32_t>(rows.surfaces.size());
            }
            rows.columns.surfaces = rows.surfaces.data();
            const nav_test::whole_map whole{walks.whole.bodies, rows.columns, {}, {}, {}};
            const auto refused = refusal(whole);
            CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_COUNT);
            CHECK(refused.section == KHAOZ_NAV_PIECE_MAP);
            // Fourteen blocks have 516,096 of them, and the limit is 524,288.
            CHECK(refused.x == 128);
            CHECK(refused.z == 192);
        }
        SUBCASE("cells that round to another place than in the path world") {
            map.cell = 0.1F;
            const auto refused = refusal(held_map(map, first).whole);
            CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_FRAME);
        }
        SUBCASE("bodies over maps of different size") {
            const held_map wide(level_map(9, 4), first);
            const held_map narrow(map, first);
            const nav_test::whole_map both{{narrow.whole.bodies[0], wide.whole.bodies[0]}, {}, {}, first, {}};
            const auto refused = refusal(both);
            CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_FRAME);
            CHECK(refused.body == 1);
        }
    }
}
