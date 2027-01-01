#include "nav_world_fixture.hpp"
#include "worlddata/nav/path_world_store.hpp"
#include "worlddata/nav/piece_refusal.hpp"
#include "worlddata/nav/route_query.hpp"

#include <array>
#include <latch>
#include <numeric>
#include <thread>

using nav_test::level_map;
using nav_test::loaded_world;
using nav_test::nav::block_place;
using nav_test::nav::direction;
using nav_test::nav::incoming_edge;
using nav_test::nav::node;
using nav_test::nav::search_state;
using nav_test::nav::search_status;

namespace {

namespace nav = nav_test::nav;

struct route_answer {
    nav::search_result found;
    std::vector<nav::raw_waypoint> route;
};

route_answer ask(const std::shared_ptr<const nav::path_world>& world, const nav::search_request& request,
                 uint32_t areas = 0) {
    nav::world_workspace workspace;
    nav::world_search search(workspace);
    search.begin({world, 0, areas}, request);
    search.run();
    const auto found = search.result();
    return {found, {found.route.begin(), found.route.end()}};
}

/// Every how many stands ask, and without which areas.
struct spread {
    int stride;
    uint32_t areas{};
};

/// Asks from some stands to others with both searches.
void expect_same_routes(const level_map& map, direction first, spread asked) {
    CAPTURE(first.x);
    CAPTURE(first.z);
    const loaded_world loaded(map, first);
    nav_test::world_judge judge(loaded.held.whole, loaded.world);
    std::vector<node> stands;
    for (std::size_t level = 0; level < map.levels.size(); ++level)
        for (int z = 0; z < map.height; ++z)
            for (int x = 0; x < map.width; ++x)
                if (judge.map().layers[level].cell(x, z).accepted)
                    stands.push_back({static_cast<int32_t>(level), x, z});
    std::size_t complete = 0;
    const auto step = static_cast<std::size_t>(asked.stride);
    for (std::size_t from = 0; from < stands.size(); from += step)
        for (std::size_t to = from % 3; to < stands.size(); to += step) {
            CAPTURE(from);
            CAPTURE(to);
            const auto found =
                judge.compare(loaded.question(stands[from], stands[to], to % 5 == 0 ? 12 : 4096), asked.areas);
            CHECK_FALSE(found.route);
            CHECK_FALSE(found.tied);
            // Where the whole map knows without a search that there is no way, the blocks may open cells to find out.
            const bool searched = judge.whole().certified && !judge.blocks().certified;
            CHECK((searched || !(found.expanded || found.certified)));
            complete += static_cast<std::size_t>(judge.blocks().status == search_status::complete);
        }
    CHECK(complete > 0);
}

auto inventory(const nav_test::cut_pieces& pieces) {
    std::vector<std::shared_ptr<const nav::block>> all;
    all.reserve(pieces.blocks.size());
    for (const auto& row : pieces.blocks)
        all.push_back(row.second);
    return all;
}

khaoz_nav_refusal refusal_of(const nav::path_world& world,
                             std::initializer_list<std::shared_ptr<const nav::block>> put) {
    try {
        static_cast<void>(world.with(std::span(put.begin(), put.size())));
    } catch (const nav::piece_refused& refused) {
        return refused.detail;
    }
    return {};
}

/// A search that goes on over newer lists, as a route question lets it.
class listed_search {
  public:
    listed_search(std::shared_ptr<const nav::path_world> list, const nav::search_request& question) {
        reads_.begin(question.block_limit, question.close_missing);
        search_.begin({std::move(list), 0, 0, &reads_}, question);
    }
    /// False when a block that it read is another one there or gone.
    [[nodiscard]] bool take_list(std::shared_ptr<const nav::path_world> next) {
        if (!reads_.compatible(*next))
            return false;
        reads_.take_list(*next);
        search_.rebind_list({std::move(next), 0, 0, &reads_});
        return true;
    }
    uint64_t run(uint64_t quota = 0, nav::search_work* work = nullptr) { return search_.run(quota, work); }
    [[nodiscard]] nav::search_result result() const noexcept { return search_.result(); }

  private:
    nav::block_reads reads_;
    nav::world_workspace workspace_;
    nav::world_search search_{workspace_};
};

} // namespace

TEST_SUITE("nav_world") {

    TEST_CASE("a route over the corner of four blocks keeps its cells wherever the corner lies") {
        level_map map(24, 20, 2);
        map.fill(0, 0.0F);
        for (int z = 0; z < 20; ++z)
            for (int x = 0; x < 24; ++x) {
                if ((x == 11 && (z < 8 || z > 11)) || (z == 5 && x > 3 && x < 20))
                    map.at({0, x, z}) = nav_test::gap;
                // A cellar under some columns moves the rank of the ground there.
                if ((x / 3 + z / 4) % 2 == 0)
                    map.at({1, x, z}) = -3.0F;
            }
        for (const auto first : {direction{52, 54}, direction{-12, -10}, direction{-76, 246}})
            expect_same_routes(map, first, {41});
        // Straight over the corner by a diagonal step, from a stand of rank one to one of rank zero.
        const loaded_world loaded(map, {52, 54});
        const auto answer = ask(loaded.world, loaded.question({0, 9, 7}, {0, 14, 12}));
        REQUIRE(answer.found.status == search_status::complete);
        const auto corner = std::ranges::adjacent_find(answer.route, [](const auto& a, const auto& b) {
            return a.cell.x == 63 && a.cell.z == 63 && b.cell.x == 64 && b.cell.z == 64;
        });
        REQUIRE(corner != answer.route.end());
        CHECK(corner->cell.layer == 0);
        CHECK((corner + 1)->cell.layer == 1);
        CHECK((corner + 1)->x == loaded.world->centers().at(64, 64).x);
    }

    TEST_CASE("a route takes a footbridge over the border of two blocks and not the ground below it") {
        const auto map = nav_test::footbridge();
        // The border lies at the foot of the ramp, where the deck begins, on the deck and beside the bridge.
        for (const auto first : {direction{62, 60}, direction{58, 0}, direction{52, 60}, direction{-6, 63}})
            expect_same_routes(map, first, {7});
        const loaded_world loaded(map, {52, 60});
        const auto over = ask(loaded.world, loaded.question({1, 9, 4}, {1, 17, 4}));
        REQUIRE(over.found.status == search_status::complete);
        CHECK(over.route.size() == 8);
        CHECK(std::ranges::all_of(over.route, [](const auto& step) { return step.cell.layer == 1; }));
        // The deck and the ground meet in no column, so the way down goes over the ramp.
        const auto down = ask(loaded.world, loaded.question({1, 11, 4}, {0, 11, 4}));
        REQUIRE(down.found.status == search_status::complete);
        CHECK(std::ranges::count(down.route, incoming_edge::stair, &nav::raw_waypoint::incoming) == 1);
    }

    TEST_CASE("a drop lands two squares away, and a question that only walks has no way there") {
        level_map map(600, 3);
        map.at({0, 1, 1}) = 9.0F;
        for (int x = 2; x < 600; ++x)
            map.at({0, x, 1}) = 0.5F;
        map.link(KHAOZ_NAV_LINK_DROP, {0, 1, 1}, {0, 590, 1});
        const loaded_world loaded(map, {4, 300});
        const auto answer = ask(loaded.world, loaded.question({0, 1, 1}, {0, 595, 1}));
        REQUIRE(answer.found.status == search_status::complete);
        REQUIRE(answer.route.size() == 7);
        CHECK(answer.route[1].cell == node{0, 594, 301});
        CHECK(answer.route[1].incoming == incoming_edge::drop);
        CHECK(answer.found.price == 589 * 0.25 + 8.5 + 5 * 0.25);
        auto walking = loaded.question({0, 1, 1}, {0, 595, 1});
        walking.walk_only = true;
        CHECK(ask(loaded.world, walking).found.status == search_status::unreachable);
    }

    TEST_CASE("a diagonal between two blocks is closed by a cell of another layer at the same rank") {
        level_map map(4, 4, 2);
        map.fill(0, 0.0F);
        for (const auto& [x, z] : {std::pair{2, 1}, std::pair{1, 2}}) {
            map.at({0, x, z}) = nav_test::gap;
            map.at({1, x, z}) = 0.0F;
        }
        for (const auto first : {direction{0, 0}, direction{62, 62}, direction{-2, 62}, direction{62, 0}}) {
            const loaded_world loaded(map, first);
            const auto answer = ask(loaded.world, loaded.question({0, 1, 1}, {0, 2, 2}));
            REQUIRE(answer.found.status == search_status::complete);
            CHECK(answer.route.size() == 6);
            expect_same_routes(map, first, {1});
        }
    }

    TEST_CASE("a diagonal needs the loaded blocks of both companion columns") {
        level_map map(12, 12);
        map.fill(0, 0.0F);
        const direction first{58, 58};
        const loaded_world loaded(map, first);
        const auto check_closed = [&](const auto& list, std::span<const block_place> missing,
                                      nav::search_request request) {
            const nav_test::held_map reference(nav_test::without_ground(map, first, missing), first);
            nav_test::world_judge judge(reference.whole, list);
            request.close_missing = true;
            CHECK_FALSE(judge.compare(request).route);
            CHECK(judge.blocks().used_closed);
        };
        for (const int x : {0, 1})
            for (const int z : {0, 1}) {
                CAPTURE(x);
                CAPTURE(z);
                const std::array missing{block_place{1 - x, z}, block_place{x, 1 - z}};
                const auto question =
                    loaded.question({0, x == 0 ? 3 : 8, z == 0 ? 3 : 8}, {0, x == 0 ? 8 : 3, z == 0 ? 8 : 3});
                const auto incomplete = loaded.world->with({}, missing);
                check_closed(incomplete, missing, question);
                const auto expected = ask(loaded.world, question);
                REQUIRE(expected.found.status == search_status::complete);
                for (const int arrives_first : {0, 1}) {
                    const auto first_block = missing[static_cast<std::size_t>(arrives_first)];
                    const std::array last_block{missing[static_cast<std::size_t>(1 - arrives_first)]};
                    CAPTURE(first_block.x);
                    CAPTURE(first_block.z);

                    listed_search search(incomplete, question);
                    search.run();
                    REQUIRE(search.result().state == search_state::missing_block);
                    CHECK(std::ranges::find(missing, search.result().missing) != missing.end());

                    const std::array added{loaded.pieces.blocks.at(first_block)};
                    const auto one_missing = incomplete->with(added);
                    REQUIRE(search.take_list(one_missing));
                    search.run();
                    REQUIRE(search.result().state == search_state::missing_block);
                    CHECK(search.result().missing == last_block[0]);
                    check_closed(one_missing, last_block, question);

                    REQUIRE(search.take_list(loaded.world));
                    search.run();
                    const auto finished = search.result();
                    REQUIRE(finished.status == search_status::complete);
                    CHECK(finished.price == expected.found.price);
                    CHECK(std::ranges::equal(finished.route, expected.route, {}, &nav::raw_waypoint::cell,
                                             &nav::raw_waypoint::cell));
                }
            }
    }

    TEST_CASE("a closed block has no ground for a stand, a step or a landing beside it") {
        level_map map(24, 24);
        map.fill(0, 0.0F);
        for (int x = 0; x < 9; ++x)
            map.at({0, x, 14}) = nav_test::gap;
        for (int z = 0; z < 4; ++z)
            for (int x = 0; x < 24; ++x)
                map.at({0, x, z}) = 3.0F;
        for (const int x : {2, 8, 10, 16})
            map.link(KHAOZ_NAV_LINK_DROP, {0, x, 3}, {0, x, 6});
        // The corner of four blocks lies in the middle of the map.
        const direction first{54, 54};
        const std::array squares{block_place{0, 0}, block_place{1, 0}, block_place{0, 1}, block_place{1, 1}};
        for (const double radius : {0.0, 0.2, 0.3, 0.38}) {
            CAPTURE(radius);
            map.radius = radius;
            const loaded_world loaded(map, first);
            std::size_t complete = 0;
            for (unsigned chosen = 1; chosen < 15; ++chosen) {
                CAPTURE(chosen);
                std::vector<block_place> missing;
                for (std::size_t i = 0; i < squares.size(); ++i)
                    if ((chosen >> i & 1U) != 0)
                        missing.push_back(squares.at(i));
                const nav_test::held_map reference(nav_test::without_ground(map, first, missing), first);
                nav_test::world_judge judge(reference.whole, loaded.world->with({}, missing));
                std::size_t relied = 0;
                for (int from = 0; from < 24 * 24; from += 71)
                    for (int to = from % 5; to < 24 * 24; to += 67) {
                        CAPTURE(from);
                        CAPTURE(to);
                        const node start{0, from % 24, from / 24};
                        const node goal{0, to % 24, to / 24};
                        if (std::isnan(map.at({0, start.x, start.z})) || std::isnan(map.at({0, goal.x, goal.z})))
                            continue;
                        auto request = loaded.question(start, goal);
                        request.close_missing = true;
                        const bool differs = judge.compare(request).route;
                        const auto touches = [&](block_place place, double radius) {
                            const auto apart = [&](int column, int block) {
                                return std::max({block * 64 - column - 0.5, column - block * 64 - 63.5, 0.0}) *
                                       map.cell;
                            };
                            return std::hypot(apart(goal.x + first.x, place.x), apart(goal.z + first.z, place.z)) <=
                                   radius;
                        };
                        const bool on_missing =
                            std::ranges::any_of(missing, [&](block_place p) { return touches(p, 0.0); });
                        const bool blocked_stand =
                            std::ranges::any_of(missing, [&](block_place p) { return touches(p, radius); }) &&
                            ask(loaded.world, request).found.status == search_status::complete;
                        CHECK((!differs ||
                               ((on_missing || blocked_stand) && judge.whole().status == search_status::unreachable &&
                                judge.blocks().status == search_status::partial)));
                        complete += static_cast<std::size_t>(judge.blocks().status == search_status::complete);
                        relied += static_cast<std::size_t>(judge.blocks().used_closed);
                    }
                CHECK(relied > 0);
            }
            CHECK(complete > 0);
        }
    }

    TEST_CASE("a goal on a closed block draws the search to the nearest ground that a body can reach") {
        level_map map(24, 24);
        map.fill(0, 0.0F);
        // A strip beside the closed block that nothing leads to.
        for (int z = 0; z < 24; ++z)
            map.at({0, 6, z}) = nav_test::gap;
        const direction first{54, 0};
        const std::array missing{block_place{1, 0}};
        const loaded_world loaded(map, first);
        const nav_test::held_map reference(nav_test::without_ground(map, first, missing), first);
        nav_test::world_judge judge(reference.whole, loaded.world->with({}, missing));
        for (const node start : {node{0, 1, 2}, node{0, 7, 20}, node{0, 2, 23}})
            // The last goal lies on the last loaded column, from where a body touches the closed block.
            for (const node goal : {node{0, 20, 4}, node{0, 11, 21}, node{0, 23, 23}, node{0, 9, 12}}) {
                CAPTURE(start.x);
                CAPTURE(goal.x);
                auto request = loaded.question(start, goal);
                const auto away = [&](khaoz_nav_vector feet) {
                    return std::hypot(feet.x - request.goal.anchor.x, feet.z - request.goal.anchor.z);
                };
                auto nearest = away(request.start);
                for (int cell = 0; cell < 24 * 24; ++cell) {
                    const node to{0, cell % 24, cell / 24};
                    if (std::isnan(map.at({0, to.x, to.z})))
                        continue;
                    static_cast<void>(judge.compare(loaded.question(start, to)));
                    if (judge.whole().status == search_status::complete)
                        nearest = std::min(nearest, away(loaded.feet(to)));
                }
                request.close_missing = true;
                for (const auto kind : {nav::goal_kind::point, nav::goal_kind::reach_point, nav::goal_kind::cells}) {
                    CAPTURE(static_cast<int>(kind));
                    if (goal.x == 9 && kind == nav::goal_kind::reach_point)
                        continue;
                    request.goal.kind = kind;
                    request.goal.target = request.goal.anchor;
                    request.goal.extent = request.goal.range = 0.5F;
                    request.goal.body_radius = request.goal.body_half_height = 0.2F;
                    static_cast<void>(judge.compare(request));
                    const auto& found = judge.blocks();
                    CHECK(found.used_closed);
                    REQUIRE(found.status == search_status::partial);
                    CHECK(away({found.route.back().x, 0.0F, found.route.back().z}) == nearest);
                }
            }
        // Without a closed block a goal in a gap has no way.
        nav_test::world_judge whole(loaded.held.whole, loaded.world);
        auto request = loaded.question({0, 1, 2}, {0, 6, 2});
        request.close_missing = true;
        CHECK_FALSE(whole.compare(request).route);
        CHECK(whole.blocks().status == search_status::unreachable);
    }

    TEST_CASE("a closed neighbour matters only when it covers the goal or prevents standing there") {
        level_map map(24, 24);
        map.fill(0, 0.0F);
        map.radius = 0.3;
        map.at({0, 9, 8}) = nav_test::gap;
        const loaded_world loaded(map, {54, 0});
        const std::array missing{block_place{1, 0}};
        const auto incomplete = loaded.world->with({}, missing);
        auto point = loaded.question({0, 3, 10}, {0, 9, 8});
        point.close_missing = true;

        CHECK(ask(incomplete, point).found.status == search_status::unreachable);

        point.goal.anchor = loaded.feet({0, 10, 12});
        CHECK(ask(incomplete, point).found.status == search_status::partial);

        auto region = point;
        region.goal.kind = nav::goal_kind::cells;
        region.goal.anchor = loaded.feet({0, 9, 12});
        region.goal.extent = map.cell * 0.75F;
        CHECK(ask(incomplete, region).found.status == search_status::unreachable);

        region.goal.extent = map.cell;
        CHECK(ask(incomplete, region).found.status == search_status::partial);

        // A question that waits needs the columns whose centres lie in the square, and not those around them.
        region.close_missing = false;
        region.goal.kind = nav::goal_kind::reach_point;
        region.goal.body_radius = region.goal.body_half_height = 0.2F;
        region.goal.anchor = region.goal.target = loaded.feet({0, 8, 12});
        region.goal.extent = region.goal.range = map.cell * 0.75F;
        CHECK(ask(incomplete, region).found.status == search_status::complete);
        region.goal.anchor = region.goal.target = loaded.feet({0, 9, 12});
        region.goal.extent = region.goal.range = map.cell;
        CHECK(ask(incomplete, region).found.state == search_state::missing_block);
    }

    TEST_CASE("a changed list knows as much about its rim as a new one") {
        level_map flat(256, 256);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        CHECK_FALSE(loaded.world->has_rim());
        const auto empty = nav::path_world::create(nav_test::identity_of(loaded.pieces));
        auto list = loaded.world;
        uint32_t state = 7;
        for (int step = 0; step < 24; ++step) {
            CAPTURE(step);
            std::vector<block_place> gone;
            std::vector<std::shared_ptr<const nav::block>> back;
            for (int i = 0; i < 3; ++i) {
                state = state * 1664525U + 1013904223U;
                const block_place place{static_cast<int32_t>(state >> 20U & 3U),
                                        static_cast<int32_t>(state >> 24U & 3U)};
                const auto edited = [&](block_place other) { return other == place; };
                if (std::ranges::any_of(gone, edited) ||
                    std::ranges::any_of(back, edited, [](const auto& facts) { return facts->place(); }))
                    continue;
                // The last one is put again when it is there already.
                if (list->stored(place) && i < 2)
                    gone.push_back(place);
                else
                    back.push_back(loaded.pieces.blocks.at(place));
            }
            list = list->with(back, gone);
            std::vector<std::shared_ptr<const nav::block>> resident;
            for (const auto& row : list->blocks())
                resident.push_back(row.facts);
            const auto made = empty->with(resident);
            CHECK(list->has_rim() == made->has_rim());
            CHECK(list->has_rim());
            CHECK(std::ranges::equal(list->blocks(), made->blocks(), {}, &nav::loaded_block::rim,
                                     &nav::loaded_block::rim));
        }
    }

    TEST_CASE("areas that only a third block joins are one, and a goal beyond them is refused without a search") {
        // Two strips that meet in the block in the middle, and an island.
        level_map map(200, 12);
        for (int x = 0; x < 200; ++x)
            for (const int z : {1, 9})
                map.at({0, x, z}) = 0.0F;
        for (int z = 1; z < 10; ++z)
            map.at({0, 100, z}) = 0.0F;
        for (int z = 3; z < 8; ++z)
            for (int x = 20; x < 40; ++x)
                map.at({0, x, z}) = 0.0F;
        const loaded_world loaded(map);
        nav_test::world_judge judge(loaded.held.whole, loaded.world);
        auto far = judge.compare(loaded.question({0, 2, 1}, {0, 2, 9}));
        CHECK_FALSE(far.route);
        CHECK(judge.blocks().status == search_status::complete);
        for (const auto& [from, to] :
             {std::pair{node{0, 25, 5}, node{0, 2, 1}}, std::pair{node{0, 190, 9}, node{0, 25, 5}}}) {
            far = judge.compare(loaded.question(from, to));
            CHECK_FALSE(far.route);
            CHECK_FALSE(far.certified);
            CHECK_FALSE(far.expanded);
        }
        // The island is nearer to no goal than its nearest cell, so from there the answer needs no search.
        const auto refused = judge.compare(loaded.question({0, 39, 7}, {0, 199, 9}));
        CHECK_FALSE(refused.route);
        CHECK(judge.blocks().certified);
        CHECK(judge.blocks().expanded == 0);
        CHECK(judge.blocks().status == search_status::unreachable);
    }

    TEST_CASE("areas that share the last label are searched, and the answer stays the same") {
        level_map map(80, 64);
        for (int z = 0; z < 64; z += 2)
            for (int x = 0; x < 80; x += 2)
                map.at({0, x, z}) = 0.0F;
        const loaded_world loaded(map);
        nav_test::world_judge judge(loaded.held.whole, loaded.world);
        // No other cell of the shared label lies nearer to the goal, so only the label keeps it from being refused.
        const auto found = judge.compare(loaded.question({0, 62, 62}, {0, 78, 62}));
        CHECK_FALSE(found.route);
        CHECK(judge.whole().certified);
        CHECK_FALSE(judge.blocks().certified);
        CHECK(judge.blocks().expanded == 1);
    }

    TEST_CASE("an area is gone through only where a search of it costs more, and the answer stays the same") {
        struct strip {
            direction size;
            uint32_t limit;
            bool gone_through;
        };
        // An island of four cells, one of 192 cells that a search may leave early, and strips over 64 and 65 blocks.
        for (const auto& [size, limit, gone_through] :
             {strip{{2, 2}, 9999, false}, strip{{24, 8}, 9999, true}, strip{{24, 8}, 50, false},
              strip{{24, 8}, 79, false}, strip{{4096, 1}, 9999, false}, strip{{4096, 2}, 9999, true},
              strip{{4160, 1}, 9999, false}, strip{{4160, 2}, 9999, false}}) {
            CAPTURE(size.x);
            CAPTURE(size.z);
            level_map map(size.x + 8, size.z);
            for (int z = 0; z < size.z; ++z)
                for (int x = 0; x < size.x; ++x)
                    map.at({0, x, z}) = 0.0F;
            map.at({0, size.x + 6, 0}) = 0.0F;
            const loaded_world loaded(map);
            nav_test::world_judge judge(loaded.held.whole, loaded.world);
            const auto found = judge.compare(loaded.question({0, size.x - 1, 0}, {0, size.x + 6, 0}, limit));
            CHECK_FALSE(found.route);
            CHECK(judge.whole().certified);
            CHECK(judge.blocks().certified == gone_through);
            const auto searched = std::min(limit, static_cast<uint32_t>(size.x * size.z));
            CHECK(judge.blocks().expanded == (gone_through ? 0U : searched));
            CHECK(judge.blocks().status == search_status::unreachable);
        }
    }

    TEST_CASE("columns beyond the edge and in a square that does not exist are empty, and a block may be missed") {
        level_map map(300, 40);
        map.fill(0, 1.0F);
        const direction first{-20, -20};
        const loaded_world loaded(map, first);
        expect_same_routes(map, first, {1999});
        const auto at = [&](float x, float z) {
            const auto origin = loaded.world->centers().at(0, 0);
            return khaoz_nav_vector{origin.x + x * map.cell, 1.0F, origin.z + z * map.cell};
        };
        nav::search_goal goal{};
        goal.anchor = at(-1, 0);
        for (const auto outside : {at(-20.6F, 0), at(280, 5), at(0, -21), at(3000, 5)})
            CHECK(ask(loaded.world, {outside, goal, 4096, false}).found.status == search_status::unreachable);
        CHECK(ask(loaded.world, {at(-20, -20), goal, 4096, false}).found.status == search_status::complete);

        // Without the square at (0, 0) the world ends at column 0, and the notes of its neighbours lead nowhere.
        auto identity = nav_test::identity_of(loaded.pieces);
        const std::array<std::shared_ptr<const nav::block>, 1> beside{loaded.pieces.blocks.at({-1, 0})};
        const auto some = nav::path_world::create(identity)->with(beside);
        std::erase(identity.squares, block_place{0, 0});
        const auto cut = nav::path_world::create(identity);
        const auto refused = refusal_of(*cut, {beside[0]});
        CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_REACH);
        CHECK(refused.x == 0);
        const auto start = at(-5, 5);
        goal.anchor = at(4, 5);
        CHECK(ask(cut, {goal.anchor, goal, 4096, false}).found.state == search_state::ready);
        CHECK(ask(cut, {goal.anchor, goal, 4096, false}).found.status == search_status::unreachable);
        // The square exists here, so the same column is missed by its block, as the start of a question and on the way.
        const auto missed = ask(some, {goal.anchor, goal, 4096, false});
        CHECK(missed.found.state == search_state::missing_block);
        CHECK(missed.found.missing == block_place{0, 0});
        goal.anchor = at(-3, 5);
        CHECK(ask(some, {start, goal, 4096, false}).found.status == search_status::complete);
        goal.kind = nav::goal_kind::reach_point;
        goal.target = at(-60, 5);
        goal.anchor = at(-20, 5);
        goal.extent = 0.0F;
        goal.body_radius = 0.2F;
        goal.body_half_height = 0.9F;
        CHECK(ask(some, {start, goal, 4096, false}).found.state == search_state::ready);
        const nav::search_request away{start, {}, 4096, false};
        auto far = away;
        far.goal.anchor = at(-1, 15);
        CHECK(ask(some, far).found.status == search_status::complete);
        far.goal.anchor = at(-20, -20);
        CHECK(ask(some, far).found.state == search_state::missing_block);
        CHECK(ask(some, far).found.missing == block_place{-1, -1});
    }

    TEST_CASE("of two stands at the same distance from a point the lower one is taken") {
        level_map map(6, 4, 2);
        map.fill(0, 3.0F);
        map.fill(1, 1.0F);
        const loaded_world loaded(map, {61, 0});
        auto request = loaded.question({0, 1, 1}, {0, 4, 1});
        request.start.y = 2.0F;
        request.goal.anchor.y = 2.0F;
        const auto answer = ask(loaded.world, request);
        REQUIRE(answer.found.status == search_status::complete);
        CHECK(answer.route.back().cell == node{0, 65, 1});
        nav_test::world_judge judge(loaded.held.whole, loaded.world);
        const auto found = judge.compare(request);
        CHECK(found.tied);
        CHECK_FALSE(found.route);
        request.start.y = request.goal.anchor.y = 2.001F;
        const auto nearer = ask(loaded.world, request);
        REQUIRE(nearer.found.status == search_status::complete);
        CHECK(nearer.route.back().cell == node{1, 65, 1});
    }

    TEST_CASE("a question without an area keeps away from it and from every footprint over an empty column") {
        level_map map(30, 12);
        map.fill(0, 0.0F);
        for (int z = 0; z < 9; ++z)
            map.areas[{14, z}] = 4;
        for (int z = 3; z < 12; ++z)
            map.areas[{20, z}] = 8;
        // Nothing lies here, and the cells beside it hold a body only as long as no area is left out.
        map.at({0, 17, 6}) = nav_test::gap;
        map.radius = 0.3;
        for (const auto first : {direction{0, 0}, direction{50, 58}, direction{-17, -6}})
            for (const uint32_t areas : {0U, 4U, 8U, 12U, 1U << 20U})
                expect_same_routes(map, first, {37, areas});
        const loaded_world loaded(map, {50, 58});
        const auto around = ask(loaded.world, loaded.question({0, 10, 5}, {0, 25, 5}), 4);
        REQUIRE(around.found.status == search_status::complete);
        CHECK(std::ranges::any_of(around.route, [](const auto& step) { return step.cell.z >= 58 + 9; }));
    }

    TEST_CASE("goals of a region and of chosen cells take every level of their columns") {
        level_map map(20, 12, 3);
        map.fill(0, 0.0F);
        map.fill(1, 3.0F);
        map.fill(2, 6.0F);
        map.stair({0, 3, 3}, {1, 4, 3});
        map.stair({1, 9, 3}, {2, 10, 3});
        for (const auto first : {direction{0, 0}, direction{57, 60}}) {
            const loaded_world loaded(map, first);
            nav_test::world_judge judge(loaded.held.whole, loaded.world);
            auto request = loaded.question({0, 1, 9}, {1, 14, 6});
            request.goal.kind = nav::goal_kind::reach_point;
            request.goal.target = request.goal.anchor;
            request.goal.extent = 1.0F;
            request.goal.range = 0.4F;
            request.goal.body_radius = 0.2F;
            request.goal.body_half_height = 0.9F;
            CHECK_FALSE(judge.compare(request).route);
            REQUIRE(judge.blocks().status == search_status::complete);
            CHECK(judge.blocks().route.back().cell.layer == 1);
            request.goal.kind = nav::goal_kind::cells;
            const std::array cells{node{2, 15, 6}, node{0, 15, 6}, node{2, 14, 6}};
            request.goal.cells = cells;
            CHECK_FALSE(judge.compare(request, 0, 7).route);
            REQUIRE(judge.blocks().status == search_status::complete);
            CHECK(judge.blocks().route.back().cell == node{0, 15 + first.x, 6 + first.z});
            const std::array twice{node{2, 15, 6}, node{0, 15, 6}, node{2, 15, 6}};
            request.goal.cells = twice;
            CHECK_FALSE(judge.compare(request).route);
            CHECK(judge.blocks().state == search_state::invalid_goal);
        }
    }

    TEST_CASE("a search keeps the list that it began on while newer ones come and go") {
        level_map open(90, 5);
        open.fill(0, 0.0F);
        auto walled = open;
        for (int z = 0; z < 5; ++z)
            walled.at({0, 70, z}) = nav_test::gap;
        const loaded_world before(open);
        const loaded_world after(walled);
        const auto request = before.question({0, 2, 2}, {0, 88, 2});
        const auto whole = ask(before.world, request);
        auto newest = before.world;
        nav::world_workspace workspace;
        nav::world_search search(workspace);
        search.begin({newest, 0, 0}, request);
        search.run(200);
        REQUIRE(search.result().state == search_state::work_limit);
        newest = newest->with(inventory(after.pieces));
        REQUIRE(newest->find({0, 0}));
        CHECK(newest->find({0, 0})->facts->source().hash == after.world->find({0, 0})->facts->source().hash);
        CHECK(ask(newest, request).found.status == search_status::partial);
        search.run();
        const auto found = search.result();
        CHECK(found.status == search_status::complete);
        CHECK(found.price == whole.found.price);
        CHECK(found.expanded == whole.found.expanded);
        CHECK(ask(before.world, request).found.price == whole.found.price);

        // A finished search lets its list go, and so does nobody else before.
        auto only = nav_test::load(before.pieces);
        const std::weak_ptr held = only;
        search.begin({only, 0, 0}, request);
        search.run(1);
        only.reset();
        CHECK_FALSE(held.expired());
        search.run();
        CHECK(held.expired());
        CHECK(search.result().status == search_status::complete);
    }

    TEST_CASE("a list refuses a block that does not belong to its world or whose neighbour has other stands") {
        level_map map(80, 6, 2);
        map.fill(0, 0.0F);
        for (int x = 60; x < 70; ++x)
            map.at({1, x, 3}) = 4.0F;
        const loaded_world loaded(map, {0, 0});
        const auto& blocks = loaded.pieces.blocks;
        const auto identity = nav_test::identity_of(loaded.pieces);
        const auto empty = nav::path_world::create(identity);
        CHECK(refusal_of(*empty, {blocks.at({0, 0}), blocks.at({1, 0})}).present == 0);

        SUBCASE("blocks of one square from different files") {
            auto lower = map;
            for (int x = 64; x < 70; ++x)
                lower.at({1, x, 3}) = nav_test::gap;
            const loaded_world other(lower);
            // Each piece fits alone, even though the ledge continues in only one file.
            CHECK(refusal_of(*empty, {other.pieces.blocks.at({1, 0})}).present == 0);
            const auto refused = refusal_of(*empty, {blocks.at({0, 0}), other.pieces.blocks.at({1, 0})});
            CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_REVISION);
            CHECK(refused.x == 64);
            CHECK(refused.z == 0);
            // Also when the block that leads there is the one that was in the list before.
            CHECK(refusal_of(*loaded.world, {other.pieces.blocks.at({1, 0})}).reason ==
                  KHAOZ_NAV_PIECE_REASON_REVISION);
        }
        SUBCASE("a ledge without a step over the border") {
            auto split = map;
            for (int x = 64; x < 70; ++x)
                split.at({1, x, 3}) = 5.0F;
            const loaded_world high(split);
            split = map;
            for (int x = 64; x < 70; ++x)
                split.at({1, x, 3}) = nav_test::gap;
            const loaded_world other(split);
            auto facts = other.pieces.squares.at({0, 0});
            facts.hash = high.pieces.squares.at({0, 0}).hash;
            const auto inconsistent = nav::make_blocks(facts, 0b0010);
            CHECK(refusal_of(*empty, {high.pieces.blocks.at({0, 0}), inconsistent.front()}).reason ==
                  KHAOZ_NAV_PIECE_REASON_REACH);
        }
        SUBCASE("a block named twice") {
            CHECK(refusal_of(*empty, {blocks.at({0, 0}), blocks.at({0, 0})}).reason == KHAOZ_NAV_PIECE_REASON_ORDER);
        }
        SUBCASE("another frame, other rules, another body or a square that is not in the list") {
            const auto reason = [&](const nav::world_identity& changed) {
                const auto refused = refusal_of(*nav::path_world::create(changed), {blocks.at({1, 0})});
                CHECK(refused.x == 64);
                return refused.reason;
            };
            auto other = identity;
            other.frame.edge.max_x = std::nextafter(other.frame.edge.max_x, 0.0F);
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_FRAME);
            other = identity;
            ++other.rules;
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_RULES);
            other = identity;
            other.bodies[0].source[31] ^= 1U;
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_BODY);
            other = identity;
            other.squares = {{1, 0}};
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_SQUARE);
        }
        SUBCASE("a world whose own numbers do not hold") {
            const auto reason = [](nav::world_identity changed) {
                try {
                    static_cast<void>(nav::path_world::create(std::move(changed)));
                } catch (const nav::piece_refused& refused) {
                    return refused.detail.reason;
                }
                return uint32_t{0};
            };
            CHECK(reason(identity) == KHAOZ_NAV_PIECE_REASON_NONE);
            auto other = identity;
            other.squares = {{1, 0}, {0, 0}};
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_ORDER);
            other.squares = {{nav::farthest_square, 0}};
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_SQUARE);
            other = identity;
            other.bodies.clear();
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_BODY);
            // An edge inside a column would name the wrong column for a point.
            other = identity;
            other.frame.edge.min_x = -0.125F;
            CHECK(reason(other) == KHAOZ_NAV_PIECE_REASON_FRAME);
        }
    }

    TEST_CASE("a new list looks again at the areas of the blocks beside the new one") {
        level_map joined(130, 3);
        joined.fill(0, 0.0F);
        auto parted = joined;
        for (int z = 0; z < 3; ++z)
            parted.at({0, 100, z}) = nav_test::gap;
        const loaded_world whole(joined);
        const loaded_world two(parted);
        const auto next = whole.world->with(inventory(two.pieces));
        const auto far = two.question({0, 99, 1}, {0, 101, 1});
        const auto answer = ask(next, far).found;
        CHECK(answer.status == search_status::unreachable);
        CHECK(answer.certified);
        CHECK(ask(two.world, far).found.certified);
        CHECK(ask(next->with(inventory(whole.pieces)), far).found.status == search_status::complete);
    }

    TEST_CASE("a reciprocal digest match leaves the newer square usable") {
        level_map flat(270, 5);
        flat.fill(0, 0.0F);
        auto edited = flat;
        edited.at({0, 260, 2}) = nav_test::gap;
        const loaded_world before(flat);
        const loaded_world after(edited);
        const std::array put{before.pieces.blocks.at({3, 0}), after.pieces.blocks.at({4, 0})};
        const auto mixed = nav::path_world::create(nav_test::identity_of(before.pieces))->with(put);
        CHECK(mixed->stored({3, 0}));
        CHECK_FALSE(mixed->find({3, 0}));
        CHECK(mixed->find({4, 0}));
        const std::array repaired{after.pieces.blocks.at({3, 0})};
        CHECK(mixed->with(repaired)->find({3, 0}));
    }

    TEST_CASE("a notes-only edit prevents files from different bakes from joining") {
        level_map ledges(192, 8, 3);
        ledges.fill(0, 0.0F);
        for (int x = 0; x < 192; ++x)
            ledges.at({1, x, 7}) = x < 64 ? 4.0F : 5.0F;
        auto edited = ledges;
        for (int x = 64; x < 192; ++x)
            std::swap(edited.at({1, x, 7}), edited.at({2, x, 7}));
        const loaded_world before(ledges, {192, 8});
        const loaded_world after(edited, {192, 8});
        const auto empty = nav::path_world::create(nav_test::identity_of(before.pieces));
        const std::array mixed{before.pieces.blocks.at({3, 0}), after.pieces.blocks.at({4, 0})};
        const auto list = empty->with(mixed);
        CHECK_FALSE(list->find({3, 0}));
        CHECK_FALSE(list->find({4, 0}));
        const auto refused = refusal_of(*empty, {before.pieces.blocks.at({5, 0}), after.pieces.blocks.at({4, 0})});
        CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_REVISION);
        CHECK(refused.x == 320);
    }

    TEST_CASE("lack of a loaded reciprocal witness makes both sides unavailable") {
        level_map flat(270, 5);
        flat.fill(0, 0.0F);
        auto edited = flat;
        edited.at({0, 260, 2}) = nav_test::gap;
        const loaded_world before(flat);
        const loaded_world after(edited);
        const std::array mixed{before.pieces.blocks.at({1, 0}), after.pieces.blocks.at({4, 0})};
        const auto list = nav::path_world::create(nav_test::identity_of(before.pieces))->with(mixed);
        CHECK_FALSE(list->find({1, 0}));
        CHECK_FALSE(list->find({4, 0}));
    }

    TEST_CASE("a search rebinds its cached patches and carries on at the same operation") {
        level_map flat(140, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        const auto request = loaded.question({0, 2, 2}, {0, 136, 2});
        const auto expected = ask(loaded.world, request);
        const std::array remove{block_place{1, 0}};
        const auto sparse = loaded.world->with({}, remove);
        listed_search search(sparse, request);
        search.run();
        REQUIRE(search.result().state == search_state::missing_block);
        CHECK(search.result().missing == remove[0]);
        const auto expanded_before = search.result().expanded;
        CHECK(expanded_before > 0);
        const std::array put{loaded.pieces.blocks.at({1, 0})};
        const auto next = sparse->with(put);
        REQUIRE(search.take_list(next));
        CHECK(search.result().expanded == expanded_before);
        search.run();
        const auto found = search.result();
        CHECK(found.state == search_state::ready);
        CHECK(found.status == expected.found.status);
        CHECK(found.expanded == expected.found.expanded);
        CHECK(found.price == expected.found.price);
        CHECK(std::ranges::equal(found.route, expected.route, {}, &nav::raw_waypoint::cell, &nav::raw_waypoint::cell));
    }

    TEST_CASE("taking a list tests read revisions and ignores an unread block") {
        level_map flat(270, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        const auto request = loaded.question({0, 2, 2}, {0, 52, 2});
        listed_search search(loaded.world, request);
        search.run(80);
        REQUIRE(search.result().state == search_state::work_limit);
        const std::array remove_far{block_place{4, 0}};
        const auto less = loaded.world->with({}, remove_far);
        REQUIRE(search.take_list(less));
        const std::array remove_read{block_place{0, 0}};
        CHECK_FALSE(search.take_list(less->with({}, remove_read)));
    }

    TEST_CASE("a link across a block border checks its landing height as well as its rank") {
        level_map cliff(72, 5);
        for (int z = 0; z < 5; ++z)
            for (int x = 0; x < 72; ++x)
                cliff.at({0, x, z}) = x < 64 ? 1.0F : 0.0F;
        cliff.link(KHAOZ_NAV_LINK_DROP, {0, 62, 2}, {0, 65, 2});
        const loaded_world loaded(cliff);
        const auto empty = nav::path_world::create(nav_test::identity_of(loaded.pieces));
        auto bad = loaded.pieces.squares.at({0, 0});
        REQUIRE(bad.blocks[0].bodies[0].links.size() == 1);
        bad.blocks[0].bodies[0].links[0].landing += 0.25F;
        const auto changed = nav::make_blocks(bad, 1);
        const auto refused = refusal_of(*empty, {changed.front(), loaded.pieces.blocks.at({1, 0})});
        CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_REACH);
        CHECK(refused.x == 65);
        CHECK(refused.z == 2);
    }

    TEST_CASE("one list can add, replace and remove blocks of a square together") {
        level_map flat(140, 5);
        flat.fill(0, 0.0F);
        auto revised = flat;
        revised.at({0, 12, 2}) = nav_test::gap;
        const loaded_world before(flat);
        const loaded_world after(revised);
        const std::array first{before.pieces.blocks.at({0, 0}), before.pieces.blocks.at({1, 0})};
        const auto old = nav::path_world::create(nav_test::identity_of(before.pieces))->with(first);
        const std::array put{after.pieces.blocks.at({0, 0}), after.pieces.blocks.at({2, 0})};
        const std::array remove{block_place{1, 0}};
        const auto next = old->with(put, remove);
        REQUIRE(next->find({0, 0}));
        CHECK(next->find({0, 0})->facts.get() == put[0].get());
        CHECK_FALSE(next->find({1, 0}));
        CHECK(next->find({2, 0}));
        REQUIRE(old->find({0, 0}));
        CHECK(old->find({0, 0})->facts.get() == first[0].get());
        CHECK(old->find({1, 0}));
        CHECK_FALSE(old->find({2, 0}));
    }

    TEST_CASE("a reader uses its list while a loader publishes another") {
        level_map flat(140, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        const auto budget = std::make_shared<nav::world_budget>(nav::default_old_block_bytes);
        const auto store = std::make_shared<nav::path_world_store>(budget, loaded.world);
        const auto asked = loaded.question({0, 2, 2}, {0, 137, 2});
        auto route = std::make_shared<nav::route_query>();
        route->begin(store->select(0, 0, route), {asked, {}, true});
        route->run(1);
        REQUIRE(route->state() == nav::route_state::running);

        const std::array remove{block_place{1, 0}};
        std::latch go{1};
        bool published = false;
        std::jthread writer([&] {
            go.wait();
            published = store->change({}, remove);
        });
        go.count_down();
        route->run(0);
        writer.join();
        CHECK(published);
        CHECK(route->result().status == search_status::complete);
        CHECK_FALSE(store->current()->find({1, 0}));
        CHECK(budget->counts().searches == 1);
        route->abandon();
        CHECK(budget->counts().bytes == 0);
    }

    TEST_CASE("a short world read alone keeps a replaced list and does not block a zero-byte budget") {
        level_map flat(90, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        const auto budget = std::make_shared<nav::world_budget>(0);
        const auto store = std::make_shared<nav::path_world_store>(budget, nav_test::load(loaded.pieces));
        auto before = store->select(0, 0);
        const std::weak_ptr replaced = before.owner;
        const std::array remove{block_place{1, 0}};
        bool published = false;
        std::jthread writer([&] { published = store->change({}, remove); });
        writer.join();

        REQUIRE(published);
        const khaoz_nav_segment line{loaded.feet({0, 61, 2}), loaded.feet({0, 70, 2})};
        const auto accepted = [&](const nav::world_view& view) {
            const nav::world_ground ground(view);
            nav::segment_request request(ground, line, true);
            request.advance();
            return std::pair(request.accepted(), ground.lacking());
        };
        CHECK(accepted(before) == std::pair(true, std::optional<block_place>()));
        CHECK(accepted(store->select(0, 0)) == std::pair(false, std::optional(remove[0])));
        CHECK(budget->counts().bytes == 0);
        before = {};
        CHECK(replaced.expired());
    }

    TEST_CASE("a route rebinds each slice without resetting admission or straightening") {
        level_map flat(70, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        const nav::route_question question{loaded.question({0, 61, 2}, {0, 66, 2}), {}, true};
        nav::ground_route<nav::world_ground> reference;
        reference.begin({loaded.world, 0, 0}, question);
        reference.run(0, nullptr);
        REQUIRE(reference.state() == nav::route_state::finished);
        REQUIRE(reference.result().straightened);

        nav::ground_route<nav::world_ground> sliced;
        auto list = loaded.world;
        sliced.begin({list, 0, 0}, question);
        unsigned steps = 0;
        while (sliced.state() == nav::route_state::running && steps++ < 1000) {
            list = list->with({});
            sliced.take_list({list, 0, 0}, false);
            sliced.run(1, nullptr);
        }
        REQUIRE(sliced.state() == nav::route_state::finished);
        CHECK(sliced.result().status == reference.result().status);
        CHECK(sliced.result().straightened);
        CHECK(sliced.result().price == reference.result().price);
        CHECK(std::ranges::equal(sliced.result().route, reference.result().route, {}, &nav::raw_waypoint::cell,
                                 &nav::raw_waypoint::cell));
    }

    TEST_CASE("a sliced proof over several blocks resumes when an unrelated block comes") {
        level_map map(260, 16);
        for (int z = 1; z < 13; ++z)
            for (int x = 2; x < 124; ++x)
                map.at({0, x, z}) = 0.0F;
        map.at({0, 126, 3}) = 0.0F;
        map.at({0, 129, 3}) = 0.0F;
        map.at({0, 194, 3}) = 0.0F;
        const loaded_world loaded(map);
        const std::array goals{node{0, 126, 3}, node{0, 129, 3}};
        auto question = loaded.question({0, 123, 3}, {0, 126, 3});
        question.goal.kind = nav::goal_kind::cells;
        question.goal.cells = goals;
        const std::array absent{block_place{3, 0}};

        nav::world_workspace reference_memory;
        nav::world_search reference(reference_memory);
        nav::search_work expected{};
        reference.begin({loaded.world, 0, 0}, question);
        const auto total = reference.run(0, &expected);
        REQUIRE(reference.result().certified);
        for (const auto phase : {nav::search_phase::certificate_label, nav::search_phase::area}) {
            CAPTURE(static_cast<int>(phase));
            auto incomplete = loaded.world->with({}, absent);
            nav::search_work work{};
            listed_search search(incomplete, question);
            const auto label = static_cast<std::size_t>(nav::search_phase::certificate_label);
            uint64_t spent = 0;
            const auto at_proof = [&] {
                return phase == nav::search_phase::certificate_label
                           ? work[label] != 0 && work[label] < expected[label]
                           : spent > std::accumulate(work.begin(), work.end(), uint64_t{0});
            };
            while (!at_proof() && search.result().state == search_state::work_limit)
                spent += search.run(1, &work);
            REQUIRE(at_proof());
            REQUIRE(search.result().state == search_state::work_limit);
            REQUIRE(search.take_list(loaded.world));
            incomplete.reset();
            spent += search.run(0, &work);
            CHECK(search.result().certified);
            CHECK(spent == total);
            CHECK(search.result().status == reference.result().status);
            CHECK(work == expected);
        }
    }

    TEST_CASE("a shared budget requests the oldest route before admitting another world's update") {
        level_map flat(90, 5);
        flat.fill(0, 0.0F);
        const loaded_world older(flat);
        const loaded_world newer(flat);
        const block_place place{1, 0};
        const auto& facts = *older.pieces.blocks.at(place);
        const auto& source = facts.source();
        const auto bytes = facts.storage_bytes() + sizeof(source) +
                           source.relied.capacity() * sizeof(nav::relied_block) +
                           source.bodies.capacity() * sizeof(nav::body_identity);
        const auto budget = std::make_shared<nav::world_budget>(bytes);
        const auto first = std::make_shared<nav::path_world_store>(budget, older.world);
        const auto second = std::make_shared<nav::path_world_store>(budget, newer.world);
        const auto selected_route = [&](const loaded_world& loaded, const nav::path_world_store& store) {
            const auto selected = store.select(0, 0, std::make_shared<nav::route_query>());
            const auto start = loaded.feet({0, 60, 2});
            const auto end = loaded.feet({0, 70, 2});
            const std::array path{nav::raw_waypoint{{0, 70, 2}, end.x, end.z, incoming_edge::walk}};
            return nav::route_hold(store.keep_route(*selected.pin, start, path));
        };
        auto oldest = selected_route(older, *first);
        auto latest = selected_route(newer, *second);
        const std::array remove{place};
        REQUIRE(first->change({}, remove));
        CHECK(budget->counts().routes == 1);
        CHECK_FALSE(second->change({}, remove));
        CHECK(latest.newest());
        CHECK_FALSE(oldest.newest());
        REQUIRE(second->change({}, remove));
        CHECK_FALSE(latest.newest());
        CHECK(budget->counts().bytes == 0);
    }

    TEST_CASE("shared search, route and drop references charge one old block in every release order") {
        level_map flat(90, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        const std::array remove{block_place{1, 0}};
        const auto budget = std::make_shared<nav::world_budget>(nav::default_old_block_bytes);
        const auto start = loaded.feet({0, 60, 2});
        const auto end = loaded.feet({0, 70, 2});
        const std::array path{nav::raw_waypoint{{0, 70, 2}, end.x, end.z, incoming_edge::walk}};
        std::array<unsigned, 3> order{0, 1, 2};
        do {
            const auto store = std::make_shared<nav::path_world_store>(budget, loaded.world);
            auto path_hold = std::make_unique<nav::route_hold>(
                store->keep_route(*store->select(0, 0, std::make_shared<nav::route_query>()).pin, start, path));
            auto drop = path_hold->drop(remove).value_or(nullptr);
            REQUIRE(drop.get());
            auto search = std::make_shared<nav::route_query>();
            search->begin(store->select(0, 0, search), {loaded.question({0, 60, 2}, {0, 70, 2}), {}, true});
            REQUIRE(store->change({}, remove));
            auto stats = budget->counts();
            CHECK(stats.searches == 1);
            CHECK(stats.routes == 1);
            CHECK(stats.drops == 1);
            CHECK(stats.blocks == 1);
            const auto bytes = stats.bytes;
            CHECK(bytes > 0);
            for (std::size_t i = 0; i < order.size(); ++i) {
                if (order[i] == 0)
                    search->abandon();
                else if (order[i] == 1)
                    path_hold.reset();
                else
                    drop.reset();
                stats = budget->counts();
                CHECK(stats.bytes == (i + 1 == order.size() ? 0 : bytes));
            }
        } while (std::ranges::next_permutation(order).found);
    }

    TEST_CASE("pressure marks a running search and waits until it yields its list") {
        level_map flat(90, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        enum class mark_at : uint8_t { before_last_run, after_last_run, after_unclaim };
        for (const auto timing : {mark_at::before_last_run, mark_at::after_last_run, mark_at::after_unclaim}) {
            CAPTURE(static_cast<int>(timing));
            const auto budget = std::make_shared<nav::world_budget>(0);
            const auto store = std::make_shared<nav::path_world_store>(budget, loaded.world);
            const auto search = std::make_shared<nav::route_query>();
            REQUIRE(search->claim());
            search->begin(store->select(0, 0, search), {loaded.question({0, 2, 2}, {0, 80, 2}), {}, false});
            search->run(1);

            if (timing == mark_at::after_unclaim)
                search->unclaim();
            const std::array remove{block_place{1, 0}};
            bool admitted = false;
            std::jthread writer([&] { admitted = store->change({}, remove); });
            writer.join();

            if (timing == mark_at::after_unclaim) {
                CHECK(admitted);
            } else {
                CHECK_FALSE(admitted);
                CHECK(store->current()->find(remove[0]));
                if (timing == mark_at::before_last_run)
                    CHECK(search->run(0) == 0);
                search->unclaim();
                REQUIRE(store->change({}, remove));
            }
            CHECK(search->state() == nav::route_state::changed);
            CHECK_FALSE(store->current()->find(remove[0]));
            CHECK(budget->counts().bytes == 0);
        }
    }

    TEST_CASE("a search whose closed route lost a block on the way holds no list") {
        // The body only touches the third block, so the search goes on without it after the step beside it.
        level_map map(140, 14);
        map.fill(0, 0.0F);
        for (int x = 0; x < 127; ++x)
            map.at({0, x, 6}) = nav_test::gap;
        const loaded_world loaded(map);
        auto question = loaded.question({0, 120, 3}, {0, 120, 9});
        question.close_missing = true;
        const std::array touched{block_place{2, 0}};
        bool lost = false;
        for (uint64_t before = 100; !lost; before += 100) {
            const auto budget = std::make_shared<nav::world_budget>(nav::default_old_block_bytes);
            const auto store = std::make_shared<nav::path_world_store>(budget, loaded.world);
            const auto search = std::make_shared<nav::route_query>();
            search->begin(store->select(0, 0, search), {question, {}, false});
            search->run(before);
            REQUIRE(search->state() == nav::route_state::running);
            REQUIRE(store->change({}, touched));
            search->take_list(store->select(0, 0, search), true);
            REQUIRE(search->state() == nav::route_state::running);
            search->run(0);
            lost = search->state() == nav::route_state::changed;

            const std::array read{block_place{1, 0}};
            REQUIRE(store->change({}, read));
            CHECK(budget->counts().searches == (lost ? 0 : 1));
        }
    }

    TEST_CASE("two worlds that start on one list count their distinct retired blocks") {
        level_map flat(90, 5);
        flat.fill(0, 0.0F);
        const loaded_world loaded(flat);
        const auto budget = std::make_shared<nav::world_budget>(nav::default_old_block_bytes);
        const auto first = std::make_shared<nav::path_world_store>(budget, loaded.world);
        const auto second = std::make_shared<nav::path_world_store>(budget, loaded.world);
        const auto first_search = std::make_shared<nav::route_query>();
        const auto second_search = std::make_shared<nav::route_query>();
        auto original = first->select(0, 0, first_search);
        auto separate = second->select(0, 0, second_search);

        const std::array remove_first{block_place{0, 0}};
        const std::array remove_second{block_place{1, 0}};
        REQUIRE(first->change({}, remove_first));
        REQUIRE(second->change({}, remove_second));
        const auto old_bytes = budget->counts().bytes;
        CHECK(budget->counts().blocks == 2);
        CHECK(budget->counts().searches == 2);

        const std::array reloaded{loaded.pieces.blocks.at(remove_first[0])};
        REQUIRE(first->change(reloaded, {}));
        CHECK(budget->counts().blocks == 1);
        auto later = first->select(0, 0, first_search);
        REQUIRE(first->change({}, remove_first));
        CHECK(budget->counts().searches == 3);
        CHECK(budget->counts().bytes == old_bytes);
        later = {};
        CHECK(budget->counts().bytes == old_bytes);
        original = {};
        CHECK(budget->counts().blocks == 1);
        separate = {};
        CHECK(budget->counts().bytes == 0);
    }
}
