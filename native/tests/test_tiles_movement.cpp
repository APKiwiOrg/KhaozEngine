#include "worlddata/tiles/movement.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_map_payload.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <limits>
#include <optional>
#include <ostream>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr auto step_west = static_cast<std::uint8_t>(KHAOZ_TILES_DIRECTION_WEST),
               step_east = static_cast<std::uint8_t>(KHAOZ_TILES_DIRECTION_EAST),
               step_north = static_cast<std::uint8_t>(KHAOZ_TILES_DIRECTION_NORTH),
               step_northeast = static_cast<std::uint8_t>(KHAOZ_TILES_DIRECTION_NORTHEAST), past_last = std::uint8_t{8};

/// One step of a body, or its standing when there is no direction.
struct movement_query {
    tile_coord tile;
    std::optional<std::uint8_t> direction;
    std::int32_t size = 1;

    [[nodiscard]] bool settle(product_outcome& outcome) const {
        return direction ? check_step(*direction, size, outcome) : check_size(size, outcome);
    }
    [[nodiscard]] bool evaluate(const collision_map_view& map) const {
        return direction ? can_step(map, tile, *direction, size) : can_stand(map, tile, size);
    }
};

struct movement_answer {
    khaoz_status status;
    std::uint8_t result;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;
};

movement_answer ask(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                    const movement_query& query) {
    movement_answer answer;
    test::dirty(answer);
    const khaoz_tiles_tile_coord tile{query.tile.x, query.tile.z, query.tile.plane};
    answer.status = test::with_hostile_fp([&] {
        return query.direction ? khaoz_tiles_can_step(lease, &context, tile, *query.direction, query.size,
                                                      &answer.result, &answer.outcome, &answer.refusal)
                               : khaoz_tiles_can_stand(lease, &context, tile, query.size, &answer.result,
                                                       &answer.outcome, &answer.refusal);
    });
    return answer;
}

} // namespace

namespace khaoz::worlddata::tiles::trace {

void replay_movement(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    const bool steps = operation == 4;
    REQUIRE((steps || operation == 3));
    REQUIRE(inventory_member(step.entry, "operation").string() == (steps ? "can-step" : "can-stand"));

    const auto planes = integer(input);
    std::vector<movement_query> queries;
    for (auto count = input.word(); count != 0; --count) {
        movement_query query{read_tile(input), std::nullopt};
        if (steps)
            query.direction = static_cast<std::uint8_t>(input.word());
        query.size = integer(input);
        queries.push_back(query);
    }
    // Every version is asked after the last publication, so an earlier read has to survive the later ones.
    test::exported_map map;
    std::deque<test::product_publication> published;
    while (!input.remaining().empty()) {
        map.publish(read_patch(input, planes));
        published.emplace_back(map.token(), map.last());
    }

    manifest_frame evaluated, exported;
    for (const auto& version : published) {
        const auto view = map_view(*version.snapshot);
        for (const auto& query : queries) {
            product_outcome outcome;
            const bool allowed = query.settle(outcome) && query.evaluate(view);
            if (!add_failure(evaluated, outcome))
                evaluated.present_row(1, allowed);

            const auto answer = ask(version.lease.token, version.context, query);
            REQUIRE(answer.status == KHAOZ_OK);
            REQUIRE(test::all_zero(answer.refusal));
            outcome = {};
            outcome.kind = static_cast<khaoz_tiles_outcome_kind>(answer.outcome.kind);
            outcome.parameter = static_cast<khaoz_tiles_outcome_parameter>(answer.outcome.parameter);
            if (!add_failure(exported, outcome))
                exported.number(1, field_type::boolean, std::optional(answer.result));
        }
    }
    compare_frame(step.expected, exported.encode(step.input.step));
    sink.append(step, evaluated.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

constexpr region_coord west_region{-1, 0}, east_region{0, 0};
constexpr tile_coord near_tile{-1, 9, 0}, far_tile{0, 9, 0};

/// Two regions with one wall bit on the first column of the east one.
test::map_input seam(std::uint16_t far_flags) {
    return {{{west_region, test::flat(1)}, {east_region, test::flat(1, {{std::size_t{9} * 64, far_flags}})}},
            {west_region, east_region},
            1};
}

void check_answer(const movement_answer& answer, bool allowed) {
    CHECK(answer.status == KHAOZ_OK);
    CHECK(answer.result == (allowed ? 1 : 0));
    CHECK(test::all_zero(answer.outcome));
    CHECK(test::all_zero(answer.refusal));
}

void check_failed(const movement_answer& answer, khaoz_tiles_outcome_parameter parameter) {
    CHECK(answer.status == KHAOZ_OK);
    CHECK(answer.result == 0);
    auto rest = answer.outcome;
    CHECK(rest.kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
    CHECK(rest.parameter == parameter);
    rest.kind = rest.parameter = 0;
    CHECK(test::all_zero(rest));
    CHECK(test::all_zero(answer.refusal));
}

void check_refused(const movement_answer& answer, khaoz_tiles_admission_reason reason) {
    CHECK(answer.status == KHAOZ_OK);
    CHECK(answer.result == 0);
    CHECK(test::all_zero(answer.outcome));
    test::check_reason(answer.refusal, reason);
}

void check_transport(const movement_answer& answer, khaoz_status status) {
    CHECK(answer.status == status);
    CHECK(answer.result == 0);
    CHECK(test::all_zero(answer.outcome));
    CHECK(test::all_zero(answer.refusal));
}

/// Where each record of a call lies in one arena. The result is a single byte.
struct placement {
    static constexpr std::size_t absent = std::numeric_limits<std::size_t>::max();
    static constexpr std::size_t context = 0, result = 64, outcome = 128, refusal = 192, bytes = 256;
    static constexpr std::array<std::size_t, 3> sizes{1, sizeof(khaoz_tiles_product_outcome),
                                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{result, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t input = context;

    template <class T> static T* place(test::arena& storage, std::size_t offset) {
        return offset == absent ? nullptr : storage.at<T>(offset);
    }

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage, bool step) const {
        const auto* read = place<khaoz_tiles_read_context>(storage, input);
        auto* allowed = place<std::uint8_t>(storage, records[0]);
        auto* failure = place<khaoz_tiles_product_outcome>(storage, records[1]);
        auto* denial = place<khaoz_tiles_refusal>(storage, records[2]);
        const khaoz_tiles_tile_coord tile{near_tile.x, near_tile.z, near_tile.plane};
        return step ? khaoz_tiles_can_step(lease, read, tile, step_east, 1, allowed, failure, denial)
                    : khaoz_tiles_can_stand(lease, read, tile, 2, allowed, failure, denial);
    }
};

} // namespace

TEST_SUITE("tiles_movement") {
    TEST_CASE("DestinationWallStopsAnOtherwiseOpenStep") {
        test::exported_map walled, clear;
        walled.publish(seam(collision_flag::wall_w));
        clear.publish(seam(0));
        const auto walled_read = walled.current(), clear_read = clear.current();
        const std::vector<movement_query> crossings{{near_tile, step_east},
                                                    {far_tile, step_west},
                                                    {{-2, 9, 0}, step_east, 2},
                                                    {{-1, 8, 0}, step_northeast},
                                                    {near_tile, std::nullopt, 2}};
        for (const auto& query : crossings) {
            CAPTURE(query.tile.x);
            CAPTURE(query.tile.z);
            CHECK_FALSE(query.evaluate(map_view(*walled_read.snapshot)));
            CHECK(query.evaluate(map_view(*clear_read.snapshot)));
            check_answer(ask(walled_read.lease.token, walled_read.context, query), false);
            check_answer(ask(clear_read.lease.token, clear_read.context, query), true);
        }
        check_answer(ask(walled_read.lease.token, walled_read.context, {near_tile, step_north}), true);
    }

    TEST_CASE("MovementExportsKeepDenialFailureRefusalAndTransportApart") {
        test::exported_map map, other;
        test::product_document world;
        map.publish(seam(collision_flag::wall_w));
        other.publish(seam(0));
        auto own = map.current();
        const auto foreign = other.current();
        const auto tiles_read = world.publish(test::empty_world());
        REQUIRE(foreign.snapshot->generation() == own.snapshot->generation());

        const movement_query stand{near_tile, std::nullopt}, step{near_tile, step_east};
        constexpr tile_coord outside{64, 0, 0};
        check_answer(ask(own.lease.token, own.context, stand), true);
        check_answer(ask(own.lease.token, own.context, step), false);
        check_answer(ask(own.lease.token, own.context, {outside, std::nullopt}), false);

        for (const auto tile : {near_tile, outside, tile_coord{0, 0, -1}}) {
            CAPTURE(tile.x);
            CAPTURE(tile.plane);
            const auto ask_own = [&](const movement_query& query) { return ask(own.lease.token, own.context, query); };
            check_failed(ask_own({tile, std::nullopt, 0}), KHAOZ_TILES_PARAMETER_AGENT_SIZE);
            check_failed(ask_own({tile, step_east, 0}), KHAOZ_TILES_PARAMETER_AGENT_SIZE);
            check_failed(ask_own({tile, past_last, 0}), KHAOZ_TILES_PARAMETER_AGENT_SIZE);
            check_failed(ask_own({tile, past_last, 1}), KHAOZ_TILES_PARAMETER_D);
        }

        auto bound = own.context;
        bound.expected_binding = 1;
        auto newer = own.context;
        ++newer.abi_version;
        // The last query would fail its own checks, so admission has to answer first.
        for (const auto& query : {stand, step, movement_query{near_tile, past_last, 0}}) {
            CAPTURE(query.size);
            check_refused(ask(tiles_read.lease.token, tiles_read.context, query), KHAOZ_TILES_WRONG_FAMILY);
            check_refused(ask(tiles_read.lease.token, own.context, query), KHAOZ_TILES_WRONG_FAMILY);
            check_refused(ask(own.lease.token, foreign.context, query), KHAOZ_TILES_WRONG_LINEAGE);
            check_refused(ask(own.lease.token, bound, query), KHAOZ_TILES_WRONG_BINDING);
            check_transport(ask(own.lease.token, newer, query), KHAOZ_ERROR_UNSUPPORTED);
            check_transport(ask(map.token(), own.context, query), KHAOZ_ERROR_WRONG_KIND);
        }
        const auto released = own.lease.token;
        REQUIRE(own.lease.release() == KHAOZ_OK);
        check_transport(ask(released, own.context, stand), KHAOZ_ERROR_STALE_HANDLE);
        check_transport(ask(released, own.context, step), KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("MovementExportsLeaveSharedStorageAloneAndClearTheRest") {
        using at = placement;
        constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context);
        const std::vector<placement> refused{
            {"result in the context", {context_end - 1, at::outcome, at::refusal}, {false, true, true}},
            {"outcome in the context", {at::result, context_end - 4, at::refusal}, {true, false, true}},
            {"refusal in the context", {at::result, at::outcome, context_end - 8}, {true, true, false}},
            {"result in the outcome", {at::outcome + at::sizes[1] - 1, at::outcome, at::refusal}, {false, false, true}},
            {"result in the refusal", {at::refusal + at::sizes[2] - 1, at::outcome, at::refusal}, {false, true, false}},
            {"outcome in the refusal", {at::result, at::refusal + 24, at::refusal}, {true, false, false}},
            {"misaligned outcome", {at::result, at::outcome + 2, at::refusal}, {true, false, true}},
            {"misaligned refusal", {at::result, at::outcome, at::refusal + 4}, {true, true, false}},
            {"no result", {at::absent, at::outcome, at::refusal}, {false, true, true}},
            {"no outcome", {at::result, at::absent, at::refusal}, {true, false, true}},
            {"no refusal", {at::result, at::outcome, at::absent}, {true, true, false}},
            {"no context", {at::result, at::outcome, at::refusal}, {true, true, true}, at::absent},
        };
        test::exported_map map;
        map.publish(seam(0));
        const auto held = map.current();
        const auto check = [&](const placement& tried, const khaoz_tiles_read_context& sent, khaoz_status status) {
            CAPTURE(tried.name);
            for (const bool step : {false, true}) {
                CAPTURE(step);
                test::arena storage(at::bytes);
                storage.put(at::context, sent);
                auto wanted = storage;
                for (std::size_t i = 0; i < tried.records.size(); ++i)
                    if (tried.clears.at(i))
                        wanted.clear(tried.records.at(i), at::sizes.at(i));
                if (status == KHAOZ_OK)
                    wanted.put(at::result, std::uint8_t{1});
                CHECK(tried.call(held.lease.token, storage, step) == status);
                CHECK((storage.bytes() == wanted.bytes()));
            }
        };
        check({"apart"}, held.context, KHAOZ_OK);
        for (const auto& tried : refused)
            check(tried, held.context, KHAOZ_ERROR_INVALID_ARGUMENT);
        auto context = held.context;
        --context.byte_size;
        check({"short context"}, context, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
