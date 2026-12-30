#include "khaoz/khaoz_tiles.h"
#include "worlddata/tiles/live_map.hpp"

#include <array>
#include <cstdint>
#include <limits>
#include <ostream>

#include <doctest/doctest.h>

namespace {

constexpr std::uint32_t region_cells = 4096;
constexpr std::int32_t radius = 8;
constexpr std::uint32_t window_cells = (2 * radius + 1) * (2 * radius + 1);

/// A live map with one open region at the origin.
class open_map {
  public:
    open_map() {
        void* data = nullptr;
        REQUIRE(khaoz_tiles_map_create(1, &token_, &view_) == KHAOZ_OK);
        REQUIRE(khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_SHORTS, region_cells, nullptr, nullptr, 0, &block_, &data) ==
                KHAOZ_OK);
        const khaoz_tiles_map_region_block row{{0, 0}, block_};
        REQUIRE(khaoz_tiles_map_set_regions(token_, &row, 1) == KHAOZ_OK);
    }
    ~open_map() {
        khaoz_tiles_map_release(token_);
        khaoz_tiles_block_release(block_);
    }
    open_map(const open_map&) = delete;
    open_map& operator=(const open_map&) = delete;

    [[nodiscard]] const void* view() const noexcept { return view_; }

  private:
    khaoz_worldstore_token token_ = 0, block_ = 0;
    const void* view_ = nullptr;
};

/// A question about the one tile footprint at (5, 5) for a one tile body that starts four tiles west of it.
struct asked {
    khaoz_tiles_reach_call call{};
    khaoz_tiles_reach_answer answer{};
    khaoz_tiles_path_needs needs{};
    std::array<khaoz_tiles_tile_coord, 8> anchors{}, steps{};
    std::array<std::int32_t, window_cells> distances{}, queue{};
    std::array<std::int32_t, 8> goals{};
    std::array<std::uint8_t, window_cells> parents{};

    explicit asked(khaoz_tiles_reach_kind kind) {
        call.byte_size = sizeof(call);
        call.abi_version = khaoz_native_abi_version();
        call.question = {{1, 5, 0}, 5, 5, 1, 1, 0, 1, radius, static_cast<std::uint8_t>(kind), 0, {}};
    }

    void lend() noexcept {
        call.anchors = anchors.data();
        call.anchor_capacity = static_cast<std::uint32_t>(anchors.size());
        call.steps = steps.data();
        call.step_capacity = static_cast<std::uint32_t>(steps.size());
        call.scratch = {distances.data(), parents.data(), queue.data(), goals.data(), window_cells, 8, 0, 0};
    }

    [[nodiscard]] khaoz_status ask(const open_map& map) {
        return khaoz_tiles_find_reach(map.view(), &call, &answer, &needs);
    }
};

} // namespace

TEST_SUITE("tiles_reach") {

    TEST_CASE("Short buffers report every need, and a call with them answers") {
        const open_map map;
        asked list(KHAOZ_TILES_REACH_ANCHORS);
        CHECK(list.ask(map) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(list.needs.goals == 4);
        list.lend();
        REQUIRE(list.ask(map) == KHAOZ_OK);
        REQUIRE(list.answer.anchor_count == 4);
        const std::array<std::array<std::int32_t, 2>, 4> order{{{4, 5}, {6, 5}, {5, 4}, {5, 6}}};
        for (std::size_t i = 0; i < order.size(); ++i) {
            CHECK(list.anchors[i].x == order[i][0]);
            CHECK(list.anchors[i].z == order[i][1]);
        }

        asked nearest(KHAOZ_TILES_REACH_NEAREST);
        CHECK(nearest.ask(map) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(nearest.needs.goals == 4);
        CHECK(nearest.needs.cells == window_cells);
        CHECK(nearest.answer.found == 0);
        nearest.lend();
        REQUIRE(nearest.ask(map) == KHAOZ_OK);
        CHECK(nearest.answer.found == 1);
        CHECK(nearest.answer.anchor.x == 4);
        CHECK(nearest.answer.step_count == 3);
        CHECK(nearest.answer.searches == 1);
    }

    TEST_CASE("A refused argument and a footprint past an int answer before the target is read") {
        const open_map map;
        asked no_body(KHAOZ_TILES_REACH_CONTAINS);
        no_body.call.question.agent_size = 0;
        REQUIRE(no_body.ask(map) == KHAOZ_OK);
        CHECK(no_body.answer.outcome.parameter == KHAOZ_TILES_PARAMETER_AGENT_SIZE);

        asked no_window(KHAOZ_TILES_REACH_NEAREST);
        no_window.call.question.radius = 0;
        no_window.call.question.from.plane = 1;
        REQUIRE(no_window.ask(map) == KHAOZ_OK);
        CHECK(no_window.answer.outcome.parameter == KHAOZ_TILES_PARAMETER_MAX_RADIUS);

        asked past(KHAOZ_TILES_REACH_ANCHORS);
        past.call.question.x = std::numeric_limits<std::int32_t>::max();
        REQUIRE(past.ask(map) == KHAOZ_OK);
        CHECK(past.answer.far_edge == 1);
        CHECK(past.answer.anchor_count == 0);
        past.call.question.kind = KHAOZ_TILES_REACH_NEAREST;
        past.call.question.from.plane = 1;
        REQUIRE(past.ask(map) == KHAOZ_OK);
        CHECK(past.answer.far_edge == 0);
    }

    TEST_CASE("Shared buffers and reserved bytes refuse the call") {
        const open_map map;
        asked shared(KHAOZ_TILES_REACH_NEAREST);
        shared.lend();
        shared.call.steps = shared.anchors.data();
        CHECK(shared.ask(map) == KHAOZ_ERROR_INVALID_ARGUMENT);

        asked reserved(KHAOZ_TILES_REACH_CONTAINS);
        reserved.call.question.reserved[1] = 1;
        CHECK(reserved.ask(map) == KHAOZ_ERROR_INVALID_ARGUMENT);
        reserved.call.question.reserved[1] = 0;
        CHECK(reserved.ask(map) == KHAOZ_OK);
    }
}
