#include "nav_world_calls.hpp"
#include "nav_route_fixture.hpp"

#include <array>

namespace nav_test {

void use_navigation(const navigation_calls& calls, bool own_budget, left_behind leaves) {
    const loaded_world loaded(strip());
    const world_input input(loaded.pieces);
    const auto blocks = input.blocks(loaded.pieces, {0, 0}, 0b0111, calls.read_blocks);
    khaoz_worldstore_token budget = 0, world = 0, drop = 0;
    if (own_budget)
        REQUIRE(calls.create_budget(KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES, &budget) == KHAOZ_OK);
    auto desc = input.desc;
    desc.budget = budget;
    desc.blocks = &blocks;
    desc.block_count = 1;
    khaoz_nav_refusal refusal{};
    REQUIRE(calls.create_world(&desc, &world, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    REQUIRE(calls.release_blocks(blocks) == KHAOZ_OK);
    REQUIRE(calls.drain(budget) == KHAOZ_OK);

    // The first search finishes with a route, and the second one stops at its first step.
    std::array<khaoz_worldstore_token, 2> searches{};
    std::array<khaoz_nav_waypoint, 256> waypoints{};
    khaoz_nav_world_answer answer{};
    khaoz_worldstore_token route = 0;
    for (auto& search : searches) {
        REQUIRE(calls.create_search(&search) == KHAOZ_OK);
        khaoz_nav_world_question asked{};
        asked.byte_size = sizeof(asked);
        asked.abi_version = khaoz_native_abi_version();
        asked.question = point_question(world, search, loaded.feet({0, 2, 2}), loaded.feet({0, 136, 2}));
        asked.question.radius = 0.2F;
        asked.question.work_limit = route == 0 ? 0 : 1;
        asked.waypoints = waypoints.data();
        asked.waypoint_capacity = static_cast<uint32_t>(waypoints.size());
        asked.keep_route = 1;
        REQUIRE(calls.find_path(&asked, &answer) == KHAOZ_OK);
        CHECK(answer.answer.state == (route == 0 ? KHAOZ_NAV_STATE_READY : KHAOZ_NAV_STATE_WORK_LIMIT));
        if (route == 0)
            route = answer.route;
    }
    REQUIRE(route != 0);
    const khaoz_nav_block_place removed{1, 0};
    REQUIRE(calls.hold_drop(route, &removed, 1, &drop) == KHAOZ_OK);
    REQUIRE(calls.change_world(world, nullptr, 0, &removed, 1, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    khaoz_nav_old_blocks counts{};
    REQUIRE(calls.counts(budget, &counts) == KHAOZ_OK);
    CHECK(counts.blocks == 1);
    CHECK(counts.searches == 1);
    CHECK(counts.routes == 1);
    CHECK(counts.drops == 1);
    if (leaves == left_behind::holds)
        return;

    REQUIRE(calls.release_drop(drop) == KHAOZ_OK);
    REQUIRE(calls.release_route(route) == KHAOZ_OK);
    for (const auto search : searches)
        REQUIRE(calls.release_search(search) == KHAOZ_OK);
    REQUIRE(calls.release_world(world) == KHAOZ_OK);
    REQUIRE(calls.counts(budget, &counts) == KHAOZ_OK);
    CHECK(counts.deferred_bytes > 0);
    CHECK(counts.bytes == 0);
    if (leaves == left_behind::waiting_storage)
        return;

    REQUIRE(calls.drain(budget) == KHAOZ_OK);
    REQUIRE(calls.counts(budget, &counts) == KHAOZ_OK);
    CHECK(counts.deferred_bytes == 0);
    if (own_budget)
        CHECK(calls.release_budget(budget) == KHAOZ_OK);
}

} // namespace nav_test
