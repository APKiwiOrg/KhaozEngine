#include "khaoz/khaoz_tiles.h"
#include "tiles_bake_fixture.hpp"
#include "worlddata/tiles/live_flags.hpp"
#include "worlddata/tiles/movement.hpp"
#include "worlddata/tiles/pathfinder.hpp"

#include <array>
#include <cstdint>
#include <latch>
#include <memory>
#include <ostream>
#include <span>
#include <thread>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata::tiles;

class map_owner {
  public:
    map_owner() { REQUIRE(khaoz_tiles_map_create(1, &token, &view) == KHAOZ_OK); }
    ~map_owner() {
        if (token)
            khaoz_tiles_map_release(token);
    }
    map_owner(const map_owner&) = delete;
    map_owner& operator=(const map_owner&) = delete;

    khaoz_worldstore_token token = 0;
    const void* view = nullptr;
};

class region_owner {
  public:
    explicit region_owner(std::uint32_t cells = plane_tiles) {
        REQUIRE(khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_SHORTS, cells, nullptr, nullptr, 0, &token, &data) ==
                KHAOZ_OK);
    }
    ~region_owner() { khaoz_tiles_block_release(token); }
    region_owner(const region_owner&) = delete;
    region_owner& operator=(const region_owner&) = delete;

    khaoz_worldstore_token token = 0;
    void* data = nullptr;
};

constexpr khaoz_tiles_tile_coord origin{0, 0, 0};

std::uint8_t can_stand(const map_owner& map, khaoz_tiles_tile_coord tile) {
    const khaoz_tiles_move_question query{tile, 1, KHAOZ_TILES_MOVE_STAND, 0, {}};
    std::uint8_t allowed = 255;
    REQUIRE(khaoz_tiles_map_can_move(map.view, &query, 1, &allowed) == KHAOZ_OK);
    return allowed;
}

constexpr std::uint32_t window_cells = 25;

struct window_memory {
    std::array<std::int32_t, window_cells> distance{}, queue{};
    std::array<std::uint8_t, window_cells> parent{};

    [[nodiscard]] khaoz_tiles_path_scratch scratch() noexcept {
        return {distance.data(), parent.data(), queue.data(), nullptr, window_cells, 0, 0, 0};
    }
};

} // namespace

TEST_SUITE("tiles_live_map") {

    TEST_CASE("A held region owns its flags after removal and release of the map") {
        map_owner map;
        region_owner region;
        const khaoz_tiles_map_region_block add{{0, 0}, region.token}, remove{{0, 0}, 0};
        std::shared_ptr<const native_block> shared;
        REQUIRE(acquire_block(region.token, shared) == KHAOZ_OK);
        REQUIRE(khaoz_tiles_map_set_regions(map.token, &add, 1) == KHAOZ_OK);
        auto* bits = static_cast<std::uint16_t*>(region.data);
        write_live_flag(bits[0], collision_flag::wall_w);
        REQUIRE(khaoz_tiles_map_set_regions(map.token, &remove, 1) == KHAOZ_OK);
        CHECK(can_stand(map, origin) == 0);
        const auto* held = static_cast<const std::uint16_t*>(shared->data());
        CHECK(read_live_flag(held[0]) == collision_flag::wall_w);
        REQUIRE(khaoz_tiles_map_release(map.token) == KHAOZ_OK);
        map.token = 0;
        CHECK(read_live_flag(held[0]) == collision_flag::wall_w);
    }

    TEST_CASE("A bad region leaves every row in a live map as it was") {
        map_owner map;
        region_owner region;
        const khaoz_tiles_map_region_block add{{0, 0}, region.token};
        REQUIRE(khaoz_tiles_map_set_regions(map.token, &add, 1) == KHAOZ_OK);

        region_owner bad(plane_tiles - 1);
        const std::array changes{khaoz_tiles_map_region_block{{0, 0}, 0},
                                 khaoz_tiles_map_region_block{{1, 0}, bad.token}};
        CHECK(khaoz_tiles_map_set_regions(map.token, changes.data(), static_cast<std::uint32_t>(changes.size())) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(can_stand(map, origin) == 1);
        CHECK(can_stand(map, {64, 0, 0}) == 0);
    }

    TEST_CASE("All move questions are admitted before writing any answers") {
        map_owner map;
        const std::array queries{khaoz_tiles_move_question{origin, 1, KHAOZ_TILES_MOVE_STAND, 0, {}},
                                 khaoz_tiles_move_question{origin, 1, KHAOZ_TILES_MOVE_STEP, 255, {}}};
        std::array<std::uint8_t, 2> answers{81, 12};
        const auto before = answers;
        CHECK(khaoz_tiles_map_can_move(map.view, queries.data(), static_cast<std::uint32_t>(queries.size()),
                                       answers.data()) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(answers == before);
    }

    TEST_CASE("A refused search leaves its neighbours running and a short step buffer can be retried") {
        map_owner map;
        region_owner region;
        const khaoz_tiles_map_region_block add{{0, 0}, region.token};
        REQUIRE(khaoz_tiles_map_set_regions(map.token, &add, 1) == KHAOZ_OK);
        const std::array goals{khaoz_tiles_tile_coord{1, 0, 2}, khaoz_tiles_tile_coord{2, 0, 3}};
        const std::array questions{khaoz_tiles_path_question{origin, 0, 0, 1, 1, 2, KHAOZ_TILES_PATH_SINGLE, {}},
                                   khaoz_tiles_path_question{origin, 0, 0, 1, 1, -1, KHAOZ_TILES_PATH_SINGLE, {}},
                                   khaoz_tiles_path_question{origin, 0, 1, 1, 1, 2, KHAOZ_TILES_PATH_SINGLE, {}}};
        std::array<khaoz_tiles_path_answer, 3> answers{};
        std::array<khaoz_tiles_tile_coord, 3> steps{};
        window_memory memory;
        khaoz_tiles_path_batch batch{sizeof(batch),
                                     khaoz_native_abi_version(),
                                     questions.data(),
                                     goals.data(),
                                     answers.data(),
                                     steps.data(),
                                     memory.scratch(),
                                     3,
                                     2,
                                     2,
                                     0};
        khaoz_tiles_path_needs needs{};
        REQUIRE(khaoz_tiles_find_paths(map.view, &batch, &needs) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(needs.steps == steps.size());
        for (const auto& answer : answers)
            CHECK(answer.step_count == 0);

        batch.step_capacity = static_cast<std::uint32_t>(steps.size());
        REQUIRE(khaoz_tiles_find_paths(map.view, &batch, &needs) == KHAOZ_OK);
        CHECK(answers[0].reached == 1);
        CHECK(answers[0].step_count == 1);
        CHECK(answers[1].outcome.parameter == static_cast<std::uint8_t>(KHAOZ_TILES_PARAMETER_MAX_RADIUS));
        CHECK(answers[2].first_step == 1);
        CHECK(answers[2].step_count == 2);
        CHECK(steps[2].x == 2);
        CHECK(steps[2].plane == 0);

        window_memory fresh;
        auto clean_batch = batch;
        std::array<khaoz_tiles_path_answer, 3> clean_answers{};
        std::array<khaoz_tiles_tile_coord, 3> clean_steps{};
        clean_batch.scratch = fresh.scratch();
        clean_batch.answers = clean_answers.data();
        clean_batch.steps = clean_steps.data();
        REQUIRE(khaoz_tiles_find_paths(map.view, &clean_batch, &needs) == KHAOZ_OK);
        for (std::size_t i = 0; i < answers.size(); ++i) {
            CHECK(answers[i].expanded_cells == clean_answers[i].expanded_cells);
            CHECK(answers[i].step_count == clean_answers[i].step_count);
            CHECK(answers[i].goal_index == clean_answers[i].goal_index);
            CHECK(answers[i].reached == clean_answers[i].reached);
            CHECK(steps[i].x == clean_steps[i].x);
            CHECK(steps[i].z == clean_steps[i].z);
        }
    }

    TEST_CASE("A held search reads one region table across removal and replacement") {
        live_map map(1);
        const auto region = std::make_shared<native_block>(KHAOZ_TILES_BLOCK_SHORTS, plane_tiles);
        const auto blocked = std::make_shared<native_block>(KHAOZ_TILES_BLOCK_SHORTS, plane_tiles);
        write_live_flag(static_cast<std::uint16_t*>(blocked->data())[1], blocked_flags);
        const live_map_change add{{0, 0}, region}, remove{{0, 0}, {}}, replace{{0, 0}, blocked};
        map.set_regions(std::span(&add, 1));

        std::latch reading(1), editing(1), edited(1);
        const khaoz_tiles_tile_coord goal{1, 0, 0};
        const khaoz_tiles_path_question question{origin, 0, 0, 1, 1, 2, KHAOZ_TILES_PATH_SINGLE, {}};
        const auto plan = plan_live_path(question, std::span(&goal, 1));
        bool old_reached = false, new_reached = true;
        std::jthread reader([&] {
            window_memory memory;
            auto scratch = memory.scratch();
            {
                const live_map::reading hold(map);
                reading.count_down();
                editing.wait();
                old_reached = find_live_path(hold, plan, scratch, {}).reached;
            }
            edited.wait();
            const live_map::reading hold(map);
            new_reached = find_live_path(hold, plan, scratch, {}).reached;
        });
        reading.wait();
        editing.count_down();
        map.set_regions(std::span(&remove, 1));
        map.set_regions(std::span(&replace, 1));
        edited.count_down();
        reader.join();

        CHECK(old_reached);
        CHECK_FALSE(new_reached);
    }

    TEST_CASE("An exchange waits for a held path and restores the live flag") {
        live_map map(1);
        const auto region = std::make_shared<native_block>(KHAOZ_TILES_BLOCK_SHORTS, plane_tiles);
        const live_map_change add{{0, 0}, region};
        map.set_regions(std::span(&add, 1));
        auto change = map.prepare({});
        live_flag_change flag{static_cast<std::uint16_t*>(region->data()) + 1, blocked_flags};
        const khaoz_tiles_tile_coord goal{1, 0, 0};
        const khaoz_tiles_path_question question{origin, 0, 0, 1, 1, 2, KHAOZ_TILES_PATH_SINGLE, {}};
        const auto plan = plan_live_path(question, std::span(&goal, 1));
        std::latch reading(1), exchanging(1);
        bool reached = false;
        std::jthread reader([&] {
            const live_map::reading hold(map);
            window_memory memory;
            auto scratch = memory.scratch();
            reading.count_down();
            exchanging.wait();
            reached = find_live_path(hold, plan, scratch, {}).reached;
        });
        reading.wait();
        exchanging.count_down();
        const bool published = map.exchange(change, std::span(&flag, 1));
        reader.join();
        CHECK(published);
        CHECK(reached);
        CHECK(read_live_flag(*flag.flag) == blocked_flags);
        CHECK(map.exchange(change, std::span(&flag, 1)));
        CHECK(read_live_flag(*flag.flag) == 0);
    }

    TEST_CASE("A staged rebake outlives its world and exchanges exactly twice") {
        map_owner map;
        region_owner region;
        const khaoz_tiles_map_region_block add{{0, 0}, region.token};
        REQUIRE(khaoz_tiles_map_set_regions(map.token, &add, 1) == KHAOZ_OK);
        khaoz_tiles_map_bake_edit edit{};
        {
            auto body = khaoz::test::soil({0, 0});
            khaoz::test::set_tile(body.planes.front().settings, 0, tile_setting::Blocked);
            khaoz::test::product_document document;
            const auto world = document.publish(khaoz::test::world_of({body}));
            const khaoz_tiles_map_rebake_area dirty{{0, 0, 1, 1}, 0};
            khaoz_tiles_product_outcome outcome{};
            khaoz_tiles_refusal refusal{};
            REQUIRE(khaoz_tiles_map_rebake(world.lease.token, &world.context, map.token, &dirty, 1, &edit, &outcome,
                                           &refusal) == KHAOZ_OK);
            CHECK(khaoz::test::all_zero(outcome));
            CHECK(khaoz::test::all_zero(refusal));
            REQUIRE(edit.token != 0);
            CHECK(khaoz_tiles_map_release_bake(edit.token) == KHAOZ_OK);
            CHECK(can_stand(map, origin) == 1);
            REQUIRE(khaoz_tiles_map_rebake(world.lease.token, &world.context, map.token, &dirty, 1, &edit, &outcome,
                                           &refusal) == KHAOZ_OK);
            REQUIRE(edit.token != 0);
        }
        CHECK(can_stand(map, origin) == 1);
        CHECK(khaoz_tiles_map_exchange_bake(edit.token) == KHAOZ_OK);
        CHECK(can_stand(map, origin) == 0);
        CHECK(khaoz_tiles_map_exchange_bake(edit.token) == KHAOZ_OK);
        CHECK(can_stand(map, origin) == 1);
        CHECK(khaoz_tiles_map_exchange_bake(edit.token) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(can_stand(map, origin) == 1);
        CHECK(khaoz_tiles_map_release_bake(edit.token) == KHAOZ_OK);
    }

    TEST_CASE("A rebake hands over only the flags that end up different") {
        map_owner map;
        region_owner kept, dropped;
        const std::array add{khaoz_tiles_map_region_block{{0, 0}, kept.token},
                             khaoz_tiles_map_region_block{{1, 0}, dropped.token}};
        REQUIRE(khaoz_tiles_map_set_regions(map.token, add.data(), static_cast<std::uint32_t>(add.size())) == KHAOZ_OK);
        const std::span kept_flags(static_cast<std::uint16_t*>(kept.data), plane_tiles);
        const std::span dropped_flags(static_cast<std::uint16_t*>(dropped.data), plane_tiles);
        // The solid stands on the last tile of its region and on the first one of a region that the world has not.
        khaoz::test::product_document document;
        const auto world = document.publish(khaoz::test::world_of(
            {khaoz::test::with_objects(khaoz::test::soil({0, 0}), {khaoz::test::oak({63, 0, 0})})}));
        khaoz_tiles_map_bake_edit edit{};
        const auto rebake = [&](std::span<const khaoz_tiles_map_rebake_area> areas) {
            khaoz_tiles_product_outcome outcome{};
            khaoz_tiles_refusal refusal{};
            REQUIRE(khaoz_tiles_map_rebake(world.lease.token, &world.context, map.token, areas.data(),
                                           static_cast<std::uint32_t>(areas.size()), &edit, &outcome,
                                           &refusal) == KHAOZ_OK);
            CHECK(khaoz::test::all_zero(outcome));
        };

        // The first area marks both tiles, and the second one takes the other region away with its mark. The flag that
        // a game set goes with the cleared ground, so the solid joins the cleared tile and not the stored one.
        constexpr std::uint16_t of_a_game = 0x4000;
        kept_flags[63] = of_a_game;
        const std::array both{khaoz_tiles_map_rebake_area{{61, 0, 2, 1}, 0},
                              khaoz_tiles_map_rebake_area{{66, 0, 1, 1}, 0}};
        rebake(both);
        REQUIRE(edit.token != 0);
        CHECK(edit.region_count == 1);
        CHECK(edit.changed_count == 2);
        CHECK(khaoz_tiles_map_exchange_bake(edit.token) == KHAOZ_OK);
        CHECK(kept_flags[63] == blocked_flags);
        CHECK(dropped_flags[0] == 0);
        CHECK(khaoz_tiles_map_exchange_bake(edit.token) == KHAOZ_OK);
        CHECK(kept_flags[63] == of_a_game);
        CHECK(khaoz_tiles_map_release_bake(edit.token) == KHAOZ_OK);

        // The ground clears each tile and the solid blocks it again, which leaves nothing to hand over.
        const std::array near{both.front()};
        rebake(near);
        REQUIRE(edit.token != 0);
        CHECK(khaoz_tiles_map_exchange_bake(edit.token) == KHAOZ_OK);
        CHECK(khaoz_tiles_map_release_bake(edit.token) == KHAOZ_OK);
        CHECK(dropped_flags[0] == blocked_flags);
        rebake(near);
        CHECK(edit.token == 0);
        CHECK(edit.changed_count == 0);
    }

    TEST_CASE("A rebake asks an object for its tiles only when its anchor can reach the area or an edge does not fit") {
        map_owner map;
        region_owner region;
        const std::array add{khaoz_tiles_map_region_block{{0, 0}, region.token}};
        REQUIRE(khaoz_tiles_map_set_regions(map.token, add.data(), 1) == KHAOZ_OK);
        const std::span flags(static_cast<std::uint16_t*>(region.data), plane_tiles);
        khaoz::test::product_document document;
        const auto rebake = [&](khaoz::worlddata::tiles::tile_coord oak, khaoz_tiles_map_bake_edit& edit,
                                khaoz::worlddata::tiles::tile_dimensions size = {2, 1}, std::int32_t rotation = 0) {
            auto input = khaoz::test::world_of(
                {khaoz::test::with_objects(khaoz::test::soil({0, 0}), {khaoz::test::oak(oak, rotation)})});
            input.catalog = khaoz::test::oak_catalog(size);
            const auto world = document.publish(input);
            const khaoz_tiles_map_rebake_area area{{22, 20, 1, 1}, 0};
            khaoz_tiles_product_outcome outcome{};
            khaoz_tiles_refusal refusal{};
            REQUIRE(khaoz_tiles_map_rebake(world.lease.token, &world.context, map.token, &area, 1, &edit, &outcome,
                                           &refusal) == KHAOZ_OK);
            return outcome.kind;
        };

        // The solid covers 20 and 21. Only 21 is cleared, by an area that leaves the anchor outside.
        khaoz_tiles_map_bake_edit edit{};
        CHECK(rebake({20, 20, 0}, edit) == KHAOZ_TILES_OUTCOME_NONE);
        REQUIRE(edit.token != 0);
        CHECK(khaoz_tiles_map_exchange_bake(edit.token) == KHAOZ_OK);
        CHECK(khaoz_tiles_map_release_bake(edit.token) == KHAOZ_OK);
        CHECK(flags[20 * region_edge + 21] == blocked_flags);

        for (const auto& [x, z] : {std::pair{INT32_MAX, 9}, std::pair{INT32_MAX - 2, 9}, std::pair{INT32_MIN, 9},
                                   std::pair{9, INT32_MAX}, std::pair{9, INT32_MIN}}) {
            CAPTURE(x);
            CAPTURE(z);
            CHECK(rebake({x, z, 0}, edit) == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
            CHECK(edit.token == 0);
        }
        for (const auto rotation : {0, 1}) {
            CAPTURE(rotation);
            CHECK(rebake({-5, 9, 0}, edit,
                         rotation == 0 ? tile_dimensions{INT32_MIN, 1} : tile_dimensions{1, INT32_MIN},
                         rotation) == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
            CHECK(edit.token == 0);
        }
    }
}
