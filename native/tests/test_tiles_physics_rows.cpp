#include "worlddata/tiles/physics_rows.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_storage_checks.hpp"
#include "tiles_walk_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles {
namespace {

/// The rows of a region, with a count that has to agree with them.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the plane before the thickness, as in the kernel.
authored_rows counted_rows(const fp::FpScope& scope, const version& world, region_coord region, std::int32_t plane,
                           float thickness, product_outcome& outcome) {
    auto rows = physics_rows(scope, world, region, plane, thickness, outcome);
    authored_sizes sizes;
    product_outcome counted;
    count_physics_rows(scope, world, region, plane, thickness, sizes, counted);
    CHECK((counted == outcome));
    CHECK((outcome.failed() || (sizes.boxes == rows.boxes.size() && sizes.decks == rows.decks.size())));
    return rows;
}

} // namespace
} // namespace khaoz::worlddata::tiles

namespace khaoz::worlddata::tiles::trace {
namespace {

/// A walk world, then the collision kind and the box list of each archetype.
test::product_input read_authored_world(row_reader& input) {
    auto world = read_walk_world(input);
    read_box_lists(input, world);
    return world;
}

/// The part slot of a deck is its surface slot.
template <class Shape>
void add_row(manifest_frame& rows, khaoz_tiles_collider_kind kind, const box_source& part, const Shape& shape) {
    rows.number(3, field_type::u8, std::optional(static_cast<std::uint8_t>(kind)));
    rows.signed_word(4, part.region.rx);
    rows.signed_word(5, part.region.rz);
    rows.signed_word(6, part.plane);
    rows.number(7, field_type::u32, std::optional(part.object_slot));
    rows.number(8, field_type::u32, std::optional(part.box_slot));
    rows.number(9, field_type::i64, std::optional(part.object_id));
    const vec3 &centre = shape.centre, &half = shape.half_extents;
    const quat& turn = shape.orientation;
    std::uint32_t id = 10;
    for (const float value : {centre.x, centre.y, centre.z, half.x, half.y, half.z, turn.x, turn.y, turn.z, turn.w})
        rows.number(id++, field_type::f32, std::optional(value));
}

void authored(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const region_coord region{integer(input), integer(input)};
    const auto plane = integer(input);
    const float thickness = single(input);
    product_outcome outcome;
    const auto found = counted_rows(scope, world, region, plane, thickness, outcome);
    if (add_failure(rows, outcome))
        return;
    rows.number(1, field_type::u32, std::optional(static_cast<std::uint32_t>(found.boxes.size())));
    rows.number(2, field_type::u32, std::optional(static_cast<std::uint32_t>(found.decks.size())));
    for (const auto& [part, box] : found.boxes)
        add_row(rows, KHAOZ_TILES_COLLIDER_OBJECT, part, box);
    for (const auto& deck : found.decks) {
        const auto& [owner, on, object_slot, surface_slot] = deck.source;
        add_row(rows, KHAOZ_TILES_COLLIDER_WALK_SURFACE, {owner, on, object_slot, surface_slot, deck.object_id}, deck);
    }
}

} // namespace

void replay_physics_rows(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 3);
    REQUIRE(inventory_member(step.entry, "operation").string() == "read-physics-rows");
    replay_worlds(step, input, {ground_world_bytes + 4, read_authored_world, authored}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::absent;
using test::all_zero;
using test::catalog_world;
using test::check_storage;
using test::place_in;
using test::refused_calls;
using test::same_bytes;
using test::stored_object;
using test::walk::deck;
using test::walk::level;
using test::walk::walkable;

constexpr region_coord home{0, 0}, broken{2, 0};

/// The same archetype as a solid with one raised box.
catalog_archetype boxed(catalog_archetype row) {
    row.collision = collision_kind::solid;
    row.collision_boxes.emplace().emplace_back(catalog_box{-0.5F, 0.5F, 0.25F, 1.0F, -0.5F, 0.5F, 0.0F});
    return row;
}

region_object numbered(std::int64_t id, const char* key, tile_coord tile, std::int32_t rotation = 0) {
    auto object = stored_object(std::string(key), tile, rotation);
    object.id = id;
    return object;
}

struct projection {
    authored_rows rows;
    product_outcome outcome;
};

projection project(const test::product_publication& world, region_coord region, std::int32_t plane = 0) {
    const khaoz::fp::FpScope scope;
    projection found;
    found.rows = counted_rows(scope, *world.snapshot, region, plane, 0.25F, found.outcome);
    return found;
}

/// A post with a box and a deck in the home region, and a region whose object slot is empty.
test::product_input post_world() {
    return catalog_world({level(home, 100, {numbered(77, "post", {5, 6, 0}, 1)}), level(broken, 100, {std::nullopt})},
                         {boxed(walkable("post", {2, 1}, test::walk::slots{std::nullopt, deck(0.3F)}))});
}

constexpr float hung_thickness = 0.1F;

/// The rows of the post for that thickness, whose top and centre round.
std::array<khaoz_tiles_authored_row, 2> post_rows() {
    khaoz_tiles_authored_row box{};
    box.object_id = 77;
    box.centre = {5.5F, 1.625F, -7.0F};
    box.half_extents = {0.5F, 0.375F, 0.5F};
    box.orientation[3] = 1.0F;
    box.kind = KHAOZ_TILES_COLLIDER_OBJECT;
    auto hung = box;
    hung.part_slot = 1;
    hung.centre.y = static_cast<float>(double{1.3F} - double{0.05F});
    hung.half_extents = {0.5F, 0.05F, 1.0F};
    hung.kind = KHAOZ_TILES_COLLIDER_WALK_SURFACE;
    return {box, hung};
}

struct authored_call {
    static constexpr std::uint32_t room = 1;
    static constexpr std::size_t context = 0, input = 64, boxes = 96, decks = 176, counts = 320, outcome = 400,
                                 refusal = 480, bytes = 640;
    static constexpr std::array sizes{sizeof(khaoz_tiles_authored_counts), sizeof(khaoz_tiles_product_outcome),
                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{counts, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, input_place = input, boxes_place = boxes, decks_place = decks;

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_read_physics_rows(lease, place_in<khaoz_tiles_read_context>(storage, context_place), {0, 0},
                                             0, hung_thickness,
                                             place_in<khaoz_tiles_authored_buffers>(storage, input_place),
                                             place_in<khaoz_tiles_authored_counts>(storage, records[0]),
                                             place_in<khaoz_tiles_product_outcome>(storage, records[1]),
                                             place_in<khaoz_tiles_refusal>(storage, records[2]));
    }
};

struct authored_room {
    std::uint32_t boxes, decks;
};

struct authored_read {
    khaoz_status status;
    std::vector<khaoz_tiles_authored_row> boxes, decks;
    khaoz_tiles_authored_counts counts;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;

    /// Whether both arrays still hold their canaries after the given number of rows in each.
    [[nodiscard]] bool untouched(std::size_t filled = 0) const {
        const auto canary = [](std::byte value) { return value == std::byte{test::canary}; };
        return std::ranges::all_of(std::as_bytes(std::span(boxes).subspan(filled)), canary) &&
               std::ranges::all_of(std::as_bytes(std::span(decks).subspan(filled)), canary);
    }
};

authored_read read_rows(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context, region_coord region,
                        authored_room room) {
    authored_read read;
    read.boxes.resize(room.boxes);
    read.decks.resize(room.decks);
    for (auto* rows : {&read.boxes, &read.decks})
        for (auto& row : *rows)
            test::dirty(row);
    test::dirty(read.counts, read.outcome, read.refusal);
    const khaoz_tiles_authored_buffers buffers{read.boxes.data(), read.decks.data(), room.boxes, room.decks};
    read.status = test::with_hostile_fp([&] {
        return khaoz_tiles_read_physics_rows(lease, &context, {region.rx, region.rz}, 0, hung_thickness, &buffers,
                                             &read.counts, &read.outcome, &read.refusal);
    });
    return read;
}

} // namespace

TEST_SUITE("tiles_physics_rows") {
    TEST_CASE("BoxesOfEveryObjectFailBeforeTheFirstDeck") {
        constexpr region_coord remote{4, 0};
        const auto cut = [](region_coord coord, std::vector<std::optional<region_object>> objects) {
            auto body = level(coord, 100, std::move(objects), 2);
            body.planes.front().heights.emplace(66, std::int16_t{100});
            return body;
        };
        // The heights end at corner 1 1, so both objects at x 1 of their region read past the end.
        auto input = catalog_world(
            {cut(home, {numbered(1, "ramp", {1, 0, 0}), numbered(2, "post", {257, 0, 0}),
                        numbered(3, "ramp", {0, 0, 1}), numbered(4, "ramp", {0, 0, 2})}),
             cut(remote, {numbered(5, "post", {256, 0, 0}), numbered(6, "ramp", {257, 0, 0})}),
             level(broken, 100, {numbered(7, "post", {130, 5, 0}), std::nullopt}, 2)},
            {boxed(walkable("post", {1, 1}, std::nullopt)), walkable("ramp", {1, 1}, test::walk::slots{std::nullopt})});
        test::product_document document;
        const auto world = document.publish(input);
        const auto fails = [](const projection& found, const product_outcome& wanted) {
            CHECK((found.rows.boxes.empty() && found.rows.decks.empty()));
            CHECK((found.outcome == wanted));
        };
        const auto past_the_end = [](region_coord region) {
            return product_outcome{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                                   KHAOZ_TILES_PARAMETER_NONE,
                                   KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS,
                                   region,
                                   0,
                                   66};
        };
        // The deck comes first in the order of the objects, and the box in the order of the passes.
        fails(project(world, home), past_the_end(remote));
        fails(project(world, remote), past_the_end(remote));
        input.residents.front().objects.at(1) = numbered(2, "elm", {257, 0, 0});
        fails(project(document.publish(input), home), past_the_end(home));

        const auto lifted = project(world, home, 1);
        CHECK((!lifted.outcome.failed() && lifted.rows.boxes.empty() && lifted.rows.decks.empty()));
        CHECK(project(world, home, 2).outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE);
        for (const std::int32_t plane : {0, 1, 2}) {
            CAPTURE(plane);
            fails(project(world, broken, plane), {KHAOZ_TILES_OUTCOME_NULL_REFERENCE, KHAOZ_TILES_PARAMETER_NONE,
                                                  KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, broken, std::nullopt, 1});
        }
    }

    TEST_CASE("PhysicsExportFillsBothArraysOrNeither") {
        test::product_document document;
        auto world = document.publish(post_world());
        auto context = world.context;
        const auto lease = world.lease.token;
        for (const auto room : {authored_room{0, 0}, authored_room{0, 1}, authored_room{1, 0}}) {
            CAPTURE(room.boxes);
            CAPTURE(room.decks);
            const auto read = read_rows(lease, context, home, room);
            CHECK(read.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(same_bytes(read.counts, khaoz_tiles_authored_counts{0, 1, 0, 1}));
            CHECK((read.untouched() && all_zero(read.outcome) && all_zero(read.refusal)));
        }
        const auto wide = read_rows(lease, context, home, {2, 3});
        CHECK(wide.status == KHAOZ_OK);
        CHECK(same_bytes(wide.counts, khaoz_tiles_authored_counts{1, 1, 1, 1}));
        const auto wanted = post_rows();
        CHECK((same_bytes(wide.boxes.front(), wanted[0]) && same_bytes(wide.decks.front(), wanted[1])));
        CHECK((wide.untouched(1) && all_zero(wide.outcome) && all_zero(wide.refusal)));

        const auto absent_region = read_rows(lease, context, {9, 9}, {0, 0});
        CHECK(absent_region.status == KHAOZ_OK);
        CHECK((all_zero(absent_region.counts) && all_zero(absent_region.outcome) && all_zero(absent_region.refusal)));
        const auto failed = read_rows(lease, context, broken, {1, 1});
        CHECK(failed.status == KHAOZ_OK);
        CHECK((failed.outcome.kind == KHAOZ_TILES_OUTCOME_NULL_REFERENCE && failed.outcome.rx == broken.rx));
        CHECK((failed.untouched() && all_zero(failed.counts) && all_zero(failed.refusal)));

        const auto refused = [&](khaoz_status status) {
            const auto read = read_rows(lease, context, home, {1, 1});
            CHECK(read.status == status);
            CHECK((read.untouched() && all_zero(read.counts) && all_zero(read.outcome)));
            return read.refusal;
        };
        ++context.expected_binding;
        CHECK(refused(KHAOZ_OK).reason == KHAOZ_TILES_WRONG_BINDING);
        --context.expected_binding;
        --context.byte_size;
        CHECK(all_zero(refused(KHAOZ_ERROR_INVALID_ARGUMENT)));
        ++context.byte_size;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(all_zero(refused(KHAOZ_ERROR_STALE_HANDLE)));
    }

    TEST_CASE("ACountTakesOnlyPlacedPartsAndEndsPast32Bits") {
        constexpr std::uint64_t most = std::numeric_limits<std::uint32_t>::max();
        constexpr std::size_t slot_count = 4000;
        test::walk::slots surfaces(slot_count);
        for (std::size_t slot = 1; slot < slot_count; slot += 4)
            surfaces.at(slot) = deck(0.5F);
        auto pier = boxed(walkable("pier", {1, 1}, surfaces));
        const auto box = required_row(pier.collision_boxes).front();
        auto& boxes = pier.collision_boxes.emplace(slot_count);
        for (std::size_t slot = 1; slot < slot_count; slot += 8)
            boxes.at(slot) = box;
        const auto cut = [] {
            // The heights end at corner 1 1, so an object at x 1 reads past the end.
            auto body = level(broken, 100, {numbered(1, "pier", {128, 0, 0}), numbered(2, "ramp", {129, 0, 0})});
            body.planes.front().heights.emplace(66, std::int16_t{100});
            return body;
        }();
        test::product_document document;
        const auto world = document.publish(
            catalog_world({level(home, 100, {numbered(1, "pier", {5, 5, 0}), numbered(2, "pier", {9, 5, 0})}), cut},
                          {pier, walkable("ramp", {1, 1}, test::walk::slots{std::nullopt})}));

        constexpr std::uint32_t placed = 2 * slot_count / 8, hung = 2 * slot_count / 4;
        const auto rows = project(world, home).rows;
        CHECK((rows.boxes.size() == placed && rows.decks.size() == hung));
        const auto sized = read_rows(world.lease.token, world.context, home, {placed, 0});
        CHECK(sized.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK((same_bytes(sized.counts, khaoz_tiles_authored_counts{0, placed, 0, hung}) && sized.untouched()));
        const auto unsized = read_rows(world.lease.token, world.context, broken, {0, 0});
        CHECK((unsized.status == KHAOZ_OK && all_zero(unsized.counts)));
        CHECK(unsized.outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);

        struct count_case {
            std::string_view name;
            region_coord region;
            authored_sizes from, to;
        };
        constexpr std::array cases{
            count_case{"the last counts that fit", home, {most - placed, most - hung}, {most, most}},
            count_case{"boxes end the count before a deck", home, {most - 1, 0}, {most + 1, 0}},
            count_case{"decks end the count", home, {0, most - 1}, {placed, most + 1}},
            count_case{"decks end it before a height that fails", broken, {0, most}, {placed / 2, most + 1}},
        };
        for (const auto& [name, region, from, to] : cases) {
            CAPTURE(name);
            auto sizes = from;
            product_outcome outcome;
            count_physics_rows(khaoz::fp::FpScope{}, *world.snapshot, region, 0, 0.25F, sizes, outcome);
            CHECK_FALSE(outcome.failed());
            CHECK(sizes.boxes == to.boxes);
            CHECK(sizes.decks == to.decks);
        }
    }

    TEST_CASE("PhysicsExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = authored_call;
        constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context),
                              input_end = at::input + sizeof(khaoz_tiles_authored_buffers),
                              boxes_end = at::boxes + sizeof(khaoz_tiles_authored_row),
                              decks_end = at::decks + sizeof(khaoz_tiles_authored_row);
        test::product_document document;
        const auto world = document.publish(post_world());
        const auto run = [&](const authored_call& tried, khaoz_status status) {
            CAPTURE(tried.boxes_place);
            CAPTURE(tried.decks_place);
            check_storage(world, tried, status, [&](test::arena& storage, bool result) {
                if (!result)
                    return storage.put(at::input, khaoz_tiles_authored_buffers{
                                                      place_in<khaoz_tiles_authored_row>(storage, tried.boxes_place),
                                                      place_in<khaoz_tiles_authored_row>(storage, tried.decks_place),
                                                      at::room, at::room});
                const auto [box, hung] = post_rows();
                storage.put(at::boxes, box);
                storage.put(at::decks, hung);
                storage.put(at::counts, khaoz_tiles_authored_counts{1, 1, 1, 1});
            });
        };
        run({"apart"}, KHAOZ_OK);
        auto refused = refused_calls<authored_call>({context_end - 8, input_end - 8, boxes_end - 8, decks_end - 8});
        for (const auto place : {context_end - 8, input_end - 8, at::boxes + 4, absent})
            refused.emplace_back().boxes_place = place;
        for (const auto place : {context_end - 8, input_end - 8, boxes_end - 8, at::decks + 4, absent})
            refused.emplace_back().decks_place = place;
        for (const auto& tried : refused)
            run(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
