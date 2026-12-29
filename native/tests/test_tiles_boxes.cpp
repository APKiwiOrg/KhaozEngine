#include "worlddata/tiles/collision_boxes.hpp"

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
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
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

using box_values = std::array<float, 13>;

box_values values_of(const placed_box& box) noexcept {
    return {box.centre.x,       box.centre.y,      box.centre.z,     box.half_extents.x, box.half_extents.y,
            box.half_extents.z, box.bottom,        box.top,          box.yaw_degrees,    box.orientation.x,
            box.orientation.y,  box.orientation.z, box.orientation.w};
}

/// The boxes of a region, with a count that has to agree with them.
std::vector<sourced_box> counted_boxes(const fp::FpScope& scope, const version& world, region_coord region,
                                       std::int32_t plane, product_outcome& outcome) {
    auto boxes = read_placed_boxes(scope, world, region, plane, outcome);
    std::uint64_t count = 0;
    product_outcome counted;
    count_placed_boxes(scope, world, region, plane, count, counted);
    CHECK((counted == outcome));
    CHECK((outcome.failed() || count == boxes.size()));
    return boxes;
}

} // namespace
} // namespace khaoz::worlddata::tiles

namespace khaoz::worlddata::tiles::trace {
namespace {

/// A placement world, then the collision kind and the box list of each archetype.
test::product_input read_box_world(row_reader& input) {
    auto world = read_placement_world(input);
    read_box_lists(input, world);
    return world;
}

void add_box(manifest_frame& rows, const std::optional<box_source>& source, const std::optional<placed_box>& placed) {
    const auto word = [&](std::uint32_t id, auto member) {
        rows.signed_word(id, source ? std::optional(member(*source)) : std::nullopt);
    };
    const auto slot = [&](std::uint32_t id, std::uint32_t box_source::* member) {
        rows.number(id, field_type::u32, source ? std::optional((*source).*member) : std::nullopt);
    };
    word(3, [](const box_source& row) { return row.region.rx; });
    word(4, [](const box_source& row) { return row.region.rz; });
    word(5, [](const box_source& row) { return row.plane; });
    slot(6, &box_source::object_slot);
    slot(7, &box_source::box_slot);
    rows.number(8, field_type::i64, source ? std::optional(source->object_id) : std::nullopt);
    std::uint32_t id = 9;
    for (const float value : values_of(placed.value_or(placed_box{})))
        rows.number(id++, field_type::f32, placed ? std::optional(value) : std::nullopt);
}

/// One supplied box, or one that is named by its region and slots.
void one_box(const fp::FpScope& scope, const version& world, row_reader& input, bool attached, manifest_frame& rows) {
    product_outcome outcome;
    std::optional<box_source> source;
    std::optional<placed_box> placed;
    if (attached) {
        const region_coord region{integer(input), integer(input)};
        const auto object_slot = input.word(), box_slot = input.word();
        const auto view = product_view_of(world, product_need::catalog);
        const auto [owner, box] = find_box(view, region, object_slot, box_slot, outcome);
        if (box) {
            const auto object = borrowed(owner.object);
            placed = place_box(scope, world, {*owner.archetype, object}, *box, outcome);
            if (placed)
                source = {region, object.plane, object_slot, box_slot, object.id};
        }
    } else {
        const auto archetype = read_archetype(input);
        const auto object = read_object(input);
        placed = place_box(scope, world, {archetype, test::object_view_of(object)}, read_box(input), outcome);
    }
    if (add_failure(rows, outcome))
        return;
    rows.present_row(2, placed.has_value());
    add_box(rows, source, placed);
}

void box_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto mode = input.word();
    if (mode != 2)
        return one_box(scope, world, input, mode == 1, rows);
    const region_coord region{integer(input), integer(input)};
    const auto plane = integer(input);
    product_outcome outcome;
    const auto boxes = counted_boxes(scope, world, region, plane, outcome);
    if (add_failure(rows, outcome))
        return;
    rows.number(1, field_type::u32, std::optional(static_cast<std::uint32_t>(boxes.size())));
    for (const auto& [source, placed] : boxes)
        add_box(rows, source, placed);
}

} // namespace

void replay_boxes(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 2);
    REQUIRE(inventory_member(step.entry, "operation").string() == "place-boxes");
    replay_worlds(step, input, {ground_world_bytes + 4, read_box_world, box_rows}, sink);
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

constexpr std::size_t tiles_per_region = 4096;
constexpr float infinite = std::numeric_limits<float>::infinity(),
                not_a_number = std::numeric_limits<float>::quiet_NaN(),
                smallest = std::numeric_limits<float>::denorm_min();
constexpr region_coord home{0, 0};

using slots = std::vector<std::optional<catalog_box>>;
using turn_bits = std::array<std::uint32_t, 4>;
constexpr turn_bits identity{0, 0, 0, 0x3f800000U};

turn_bits bits(const quat& turn) {
    return {std::bit_cast<std::uint32_t>(turn.x), std::bit_cast<std::uint32_t>(turn.y),
            std::bit_cast<std::uint32_t>(turn.z), std::bit_cast<std::uint32_t>(turn.w)};
}

struct raised_corner {
    std::size_t x, z;
    std::int16_t height_cm;
};

/// Ground at one height on the first plane, but for some corners. The others have no heights of their own.
test::region_draft level(region_coord coord, std::int16_t height_cm, const std::vector<raised_corner>& corners = {},
                         std::size_t planes = 1) {
    auto body = test::empty_region(coord, planes);
    body.planes.front().heights.emplace(tiles_per_region, height_cm);
    for (const auto& corner : corners)
        test::set_tile(body.planes.front().heights, corner.z * 64 + corner.x, corner.height_cm);
    return body;
}

/// The last height is the northeast corner of tile (0, 0).
test::region_draft cut(region_coord coord, std::size_t planes = 1) {
    auto body = test::empty_region(coord, planes);
    body.planes.front().heights.emplace(66, std::int16_t{100});
    return body;
}

region_object numbered(std::int64_t id, region_object object) {
    object.id = id;
    return object;
}

catalog_archetype boxed(manifest_text key, collision_kind kind, std::optional<slots> boxes) {
    catalog_archetype row;
    row.id = key;
    row.key = std::move(key);
    row.source_name = std::string("boxes");
    row.collision = kind;
    row.collision_boxes = std::move(boxes);
    return row;
}

/// Two metres each way in x and half a metre in z, up to one metre.
catalog_box wide(float min_y, float yaw = 0.0F) { return {-2.0F, 2.0F, min_y, 1.0F, -0.5F, 0.5F, yaw}; }
catalog_box reversed() { return {1.0F, -1.0F, 0.25F, 1.0F, -0.5F, 0.5F, 0.0F}; }

struct placed_answer {
    std::optional<placed_box> box;
    product_outcome outcome;
};

struct supplied {
    tile_coord tile{10, 20, 0};
    std::int32_t rotation = 0;
    float offset = 0.0F;
};

placed_answer ask(const test::product_publication& world, const supplied& at, const catalog_box& box) {
    const khaoz::fp::FpScope scope;
    catalog_archetype archetype;
    archetype.yaw_offset_degrees = at.offset;
    placed_answer answer;
    answer.box =
        place_box(scope, *world.snapshot,
                  {archetype, test::object_view_of(stored_object("post", at.tile, at.rotation))}, box, answer.outcome);
    return answer;
}

struct listed_answer {
    std::vector<sourced_box> boxes;
    product_outcome outcome;
};

listed_answer list(const test::product_publication& world, region_coord region, std::int32_t plane = 0) {
    const khaoz::fp::FpScope scope;
    listed_answer answer;
    answer.boxes = counted_boxes(scope, *world.snapshot, region, plane, answer.outcome);
    return answer;
}

std::vector<box_source> sources_of(const listed_answer& answer) {
    std::vector<box_source> sources;
    sources.reserve(answer.boxes.size());
    for (const auto& row : answer.boxes)
        sources.push_back(row.source);
    return sources;
}

/// Its top rounds down, so the exports need their own rounding mode.
catalog_box low(float min_y, float yaw = 0.0F) { return {-2.0F, 2.0F, min_y, 0.3F, -0.5F, 0.5F, yaw}; }

/// One post with a raised box and a box on the ground.
test::product_input post_world(float yaw = 0.0F) {
    auto input = catalog_world({level(home, 100)},
                               {boxed("post", collision_kind::solid, slots{low(0.25F, yaw), std::nullopt, low(0.0F)})});
    input.residents.front().objects = {stored_object("post", {5, 6, 0}, 1)};
    input.residents.push_back(level({4, 0}, 100));
    input.residents.back().objects = {numbered(77, stored_object("post", {260, 6, 0}, 1))};
    return input;
}

/// The raised first box of the object that region (4, 0) lists, or its last one, which reaches the ground.
khaoz_tiles_placed_box post_record(std::uint32_t box_slot = 0) {
    const double bottom = box_slot == 0 ? 1.25 : 1.0, top = 1.0 + double{0.3F};
    khaoz_tiles_placed_box record{};
    record.object_id = 77;
    record.region = {4, 0};
    record.box_slot = box_slot;
    record.centre = {260.5F, static_cast<float>((bottom + top) * 0.5), -6.5F};
    record.half_extents = {0.5F, static_cast<float>((top - bottom) * 0.5), 2.0F};
    record.bottom = static_cast<float>(bottom);
    record.top = 1.3F;
    record.orientation[3] = 1.0F;
    record.found = 1;
    return record;
}

/// The same box without a source.
khaoz_tiles_placed_box supplied_record() {
    auto record = post_record();
    record.object_id = 0;
    record.region = {};
    return record;
}

khaoz_tiles_box_request request_of(khaoz_tiles_placement_mode mode) {
    khaoz_tiles_box_request request{};
    request.byte_size = static_cast<std::uint32_t>(sizeof(request));
    request.abi_version = khaoz_native_abi_version();
    request.mode = static_cast<std::uint8_t>(mode);
    return request;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the object slot before the box slot, as in the request.
khaoz_tiles_box_request attached_request(region_coord region, std::uint32_t object_slot, std::uint32_t box_slot) {
    auto request = request_of(KHAOZ_TILES_PLACEMENT_ATTACHED);
    request.region = {region.rx, region.rz};
    request.object_slot = object_slot;
    request.box_slot = box_slot;
    return request;
}

/// The placement and the first box of the object that region (4, 0) lists.
khaoz_tiles_box_request supplied_request(std::int32_t plane = 0) {
    auto request = request_of(KHAOZ_TILES_PLACEMENT_SUPPLIED);
    request.anchor_tile = {260, 6, plane};
    request.size_x = request.size_z = 1;
    request.rotation = 1;
    request.box = {-2.0F, 2.0F, 0.25F, 0.3F, -0.5F, 0.5F, 0.0F};
    return request;
}

struct box_call {
    static constexpr std::size_t context = 0, input = 64, box = 192, outcome = 320, refusal = 384, bytes = 512;
    static constexpr std::array sizes{sizeof(khaoz_tiles_placed_box), sizeof(khaoz_tiles_product_outcome),
                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{box, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, input_place = input;

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_place_box(lease, place_in<khaoz_tiles_read_context>(storage, context_place),
                                     place_in<khaoz_tiles_box_request>(storage, input_place),
                                     place_in<khaoz_tiles_placed_box>(storage, records[0]),
                                     place_in<khaoz_tiles_product_outcome>(storage, records[1]),
                                     place_in<khaoz_tiles_refusal>(storage, records[2]));
    }
};

struct list_call {
    static constexpr std::uint32_t room = 2;
    static constexpr std::size_t context = 0, input = 64, boxes = 96, counts = 312, outcome = 360, refusal = 408,
                                 bytes = 512;
    static constexpr std::array sizes{sizeof(khaoz_tiles_box_counts), sizeof(khaoz_tiles_product_outcome),
                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{counts, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, input_place = input, boxes_place = boxes;

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_read_placed_boxes(lease, place_in<khaoz_tiles_read_context>(storage, context_place), {4, 0},
                                             0, place_in<khaoz_tiles_box_buffers>(storage, input_place),
                                             place_in<khaoz_tiles_box_counts>(storage, records[0]),
                                             place_in<khaoz_tiles_product_outcome>(storage, records[1]),
                                             place_in<khaoz_tiles_refusal>(storage, records[2]));
    }
};

struct box_list {
    khaoz_status status;
    std::vector<khaoz_tiles_placed_box> boxes;
    khaoz_tiles_box_counts counts;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;

    /// Whether the array still holds its canaries after the given number of boxes.
    [[nodiscard]] bool untouched(std::size_t filled = 0) const {
        return std::ranges::all_of(std::as_bytes(std::span(boxes).subspan(filled)),
                                   [](std::byte value) { return value == std::byte{test::canary}; });
    }
};

box_list read_boxes(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context, region_coord region,
                    std::uint32_t room) {
    box_list read;
    read.boxes.resize(room);
    for (auto& box : read.boxes)
        test::dirty(box);
    test::dirty(read.counts, read.outcome, read.refusal);
    const khaoz_tiles_box_buffers buffers{read.boxes.data(), room, 0};
    read.status = test::with_hostile_fp([&] {
        return khaoz_tiles_read_placed_boxes(lease, &context, {region.rx, region.rz}, 0, &buffers, &read.counts,
                                             &read.outcome, &read.refusal);
    });
    return read;
}

} // namespace

TEST_SUITE("tiles_boxes") {
    TEST_CASE("RaisedBoxSkipsGroundLowering") {
        auto input = catalog_world(
            {level(home, 200, {{13, 10, 50}})},
            {boxed("post", collision_kind::solid, slots{wide(0.25F, 90.0F), std::nullopt, wide(0.25F), wide(0.0F)})});
        input.residents.front().objects = {stored_object("post", {10, 10, 0})};
        test::product_document document;
        const auto found = list(document.publish(input), home);
        REQUIRE_FALSE(found.outcome.failed());
        REQUIRE(!found.boxes.empty());

        const auto& quarter = found.boxes.front().placed;
        CHECK((quarter.half_extents.x == 0.5F && quarter.half_extents.z == 2.0F));
        CHECK((bits(quarter.orientation) == identity && quarter.yaw_degrees == 0.0F && quarter.bottom == 2.25F));

        CHECK((sources_of(found) ==
               std::vector<box_source>{{home, 0, 0, 0, -9}, {home, 0, 0, 2, -9}, {home, 0, 0, 3, -9}}));
        REQUIRE(found.boxes.size() == 3);
        CHECK(found.boxes.at(1).placed.bottom == 2.25F);
        CHECK((values_of(found.boxes.at(2).placed) ==
               box_values{10.5F, 1.75F, -10.5F, 2.0F, 1.25F, 0.5F, 0.5F, 3.0F, 0.0F, 0.0F, 0.0F, 0.0F, 1.0F}));
    }

    TEST_CASE("BoxesThatAFloatCannotHoldPlaceNothing") {
        struct limited {
            std::string_view name;
            catalog_box box;
            bool fits;
            float offset = 0.0F;
        };
        const std::vector<limited> cases{
            {"two infinite sides", {-infinite, infinite, 0.5F, 1.0F, -0.5F, 0.5F, 0.0F}, false},
            {"the smallest halves", {-smallest, smallest, 0.5F, 1.0F, -0.5F, 0.5F, 0.0F}, true},
            {"wide and straight", {-3.35e38F, 3.35e38F, 0.5F, 1.0F, -1e38F, 1e38F, 0.0F}, true},
            {"a turn past the largest float", {-0.5F, 0.5F, 0.0F, 1.0F, -0.5F, 0.5F, 3e38F}, false, 3e38F},
        };
        test::product_document document;
        const auto world = document.publish(catalog_world({level(home, 100)}));
        for (const auto& [name, box, fits, offset] : cases) {
            CAPTURE(name);
            const auto [placed, outcome] = ask(world, {{10, 20, 0}, 0, offset}, box);
            CHECK_FALSE(outcome.failed());
            CHECK(placed.has_value() == fits);
        }
    }

    TEST_CASE("OnlyAnOrderedBoxReadsTheGround") {
        constexpr tile_coord readable{0, 0, 0}, unreadable{1, 0, 0}, outside{0, 0, 2};
        test::product_document document;
        const auto world = document.publish_drafted(catalog_world({cut(home, 2)}));
        const auto places_nothing = [&](const supplied& at, const catalog_box& box) {
            const auto [placed, outcome] = ask(world, at, box);
            CHECK((!placed && !outcome.failed()));
        };
        const auto fails = [&](const supplied& at, const catalog_box& box, const product_outcome& wanted) {
            const auto [placed, outcome] = ask(world, at, box);
            CHECK_FALSE(placed);
            CHECK((outcome == wanted));
        };
        const product_outcome short_heights{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                                            KHAOZ_TILES_PARAMETER_NONE,
                                            KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS,
                                            home,
                                            0,
                                            66};
        const product_outcome bad_plane{KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE,
                                        KHAOZ_TILES_PARAMETER_PLANE,
                                        KHAOZ_TILES_OUTCOME_FIELD_NONE,
                                        std::nullopt,
                                        2,
                                        std::nullopt};
        std::vector<catalog_box> refused{reversed()};
        const auto spoiled = [&](float catalog_box::* member, float value) {
            refused.push_back(wide(0.25F));
            refused.back().*member = value;
        };
        spoiled(&catalog_box::min_x, 2.0F);
        spoiled(&catalog_box::max_y, 0.25F);
        spoiled(&catalog_box::max_z, not_a_number);
        spoiled(&catalog_box::min_y, infinite);
        spoiled(&catalog_box::yaw_degrees, infinite);
        spoiled(&catalog_box::yaw_degrees, not_a_number);
        for (std::size_t i = 0; i < refused.size(); ++i) {
            CAPTURE(i);
            places_nothing({unreadable}, refused.at(i));
            places_nothing({outside}, refused.at(i));
        }

        // An infinite side is in order, so its box fails at the first read that the others skip.
        auto endless = wide(0.25F);
        endless.max_x = infinite;
        places_nothing({readable}, endless);
        fails({unreadable}, endless, short_heights);
        fails({outside}, endless, bad_plane);
        fails({readable}, wide(-infinite), short_heights);

        CHECK(ask(world, {readable}, wide(0.25F)).box);
        fails({unreadable}, wide(0.25F), short_heights);
        fails({outside}, wide(0.25F), bad_plane);
        fails({readable}, wide(0.0F), short_heights);
    }

    TEST_CASE("KindsRoofsAndSlotsDecideTheList") {
        constexpr region_coord broken{2, 0}, holed{4, 0};
        const auto list_of = [](const char* key, collision_kind kind) { return boxed(key, kind, slots{wide(0.25F)}); };
        auto roof = list_of("roof", collision_kind::solid);
        roof.is_roof = true;
        const std::vector archetypes{boxed("post", collision_kind::solid,
                                           slots{std::nullopt, wide(0.25F), reversed(), wide(-0.25F), std::nullopt}),
                                     boxed("gate", collision_kind::diagonal, slots{reversed(), wide(0.25F)}),
                                     list_of("wall", collision_kind::wall),
                                     list_of("corner", collision_kind::wall_corner),
                                     list_of("none", collision_kind::none),
                                     roof,
                                     boxed("empty", collision_kind::solid, slots{}),
                                     boxed("bare", collision_kind::solid, std::nullopt)};
        std::vector<bool> kinds;
        kinds.reserve(archetypes.size());
        for (const auto& archetype : archetypes)
            kinds.push_back(collides_by_boxes(archetype));
        CHECK((kinds == std::vector{true, true, false, false, false, false, false, false}));

        auto input = catalog_world({level(home, 100, {}, 2), cut(broken, 2), level(holed, 100, {}, 2)}, archetypes);
        auto& objects = input.residents.front().objects;
        for (const auto* key : {"wall", "post", "corner", "none", "roof", "empty", "bare", "elm", "gate", "post"})
            objects.emplace_back(numbered(5, stored_object(std::string(key), {10, 20, 0})));
        objects.emplace_back(stored_object("post", {10, 20, 1}));
        input.residents.at(1).objects = {stored_object("post", {128, 0, 0}), stored_object("post", {129, 0, 0})};
        input.residents.at(2).objects = {stored_object("post", {260, 6, 0}), test::unresolved_object(),
                                         stored_object("wall", {260, 6, 2}), stored_object("post", {260, 6, 2})};
        test::product_document document;
        const auto world = document.publish_drafted(input);

        CHECK(
            (sources_of(list(world, home)) ==
             std::vector<box_source>{
                 {home, 0, 1, 1, 5}, {home, 0, 1, 3, 5}, {home, 0, 8, 1, 5}, {home, 0, 9, 1, 5}, {home, 0, 9, 3, 5}}));
        CHECK(
            (sources_of(list(world, home, 1)) == std::vector<box_source>{{home, 1, 10, 1, -9}, {home, 1, 10, 3, -9}}));
        for (const auto& [region, plane] :
             {std::pair{region_coord{9, 9}, 0}, std::pair{home, 2}, std::pair{home, -1}}) {
            CAPTURE(plane);
            const auto none = list(world, region, plane);
            CHECK((none.boxes.empty() && !none.outcome.failed()));
        }

        const auto short_heights = list(world, broken);
        CHECK(short_heights.boxes.empty());
        CHECK((short_heights.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && short_heights.outcome.index == 66U));
        const auto slot_failure = [&](khaoz_tiles_outcome_kind kind, khaoz_tiles_outcome_field field,
                                      std::uint32_t index) {
            return product_outcome{kind, KHAOZ_TILES_PARAMETER_NONE, field, holed, std::nullopt, index};
        };
        input.residents.at(2).objects.at(1) = stored_object("elm", {260, 6, 2});
        CHECK(list(document.publish_drafted(input), holed, 2).outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE);

        const auto view = product_view_of(*world.snapshot, product_need::catalog);
        const auto find = [&](region_coord region, std::uint32_t object_slot, std::uint32_t box_slot) {
            product_outcome outcome;
            const auto found = find_box(view, region, object_slot, box_slot, outcome);
            return std::pair{found, outcome};
        };
        const auto roofed = find(home, 4, 0).first;
        CHECK((roofed.owner.archetype->is_roof && roofed.box && roofed.box->min_y == 0.25F));
        CHECK((find(home, 1, 0).first.box == nullptr && !find(home, 1, 0).second.failed()));
        CHECK((find(home, 7, 9).first.owner.archetype == nullptr && !find(home, 7, 9).second.failed()));
        CHECK((find({9, 9}, 0, 0).first.owner.object == nullptr && !find({9, 9}, 0, 0).second.failed()));
        CHECK((find(holed, 4, 0).second ==
               slot_failure(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, 4)));
        CHECK((find(holed, 0, 5).second ==
               slot_failure(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES, 5)));
        CHECK(find(home, 5, 0).second.field == KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES);
        CHECK(find(home, 6, 0).second.field == KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES);
    }

    TEST_CASE("BoxExportKeepsMissFailureRefusalAndTransportApart") {
        test::product_document document;
        auto world = document.publish(post_world());
        auto context = world.context;
        const auto held = world.lease.token;
        khaoz_tiles_placed_box box{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto ask_on = [&](khaoz_worldstore_token lease, const khaoz_tiles_box_request& request) {
            test::dirty(box, outcome, refusal);
            return test::with_hostile_fp(
                [&] { return khaoz_tiles_place_box(lease, &context, &request, &box, &outcome, &refusal); });
        };
        const auto place_now = [&](const khaoz_tiles_box_request& request) { return ask_on(held, request); };

        CHECK(place_now(attached_request({4, 0}, 0, 0)) == KHAOZ_OK);
        CHECK(same_bytes(box, post_record()));
        CHECK((all_zero(outcome) && all_zero(refusal)));
        CHECK(place_now(supplied_request()) == KHAOZ_OK);
        CHECK((same_bytes(box, supplied_record()) && all_zero(outcome) && all_zero(refusal)));

        const auto misses = [&](const khaoz_tiles_box_request& request) {
            CHECK(place_now(request) == KHAOZ_OK);
            CHECK((all_zero(box) && all_zero(outcome) && all_zero(refusal)));
        };
        misses(attached_request({4, 0}, 0, 1));
        misses(attached_request({9, 9}, 5, 7));
        auto empty = supplied_request(3);
        empty.box.max_x = -2.0F;
        misses(empty);

        const auto fails = [&](const khaoz_tiles_box_request& request, khaoz_tiles_outcome_kind kind) {
            CHECK(place_now(request) == KHAOZ_OK);
            CHECK(outcome.kind == kind);
            CHECK((all_zero(box) && all_zero(refusal)));
        };
        fails(attached_request({4, 0}, 0, 3), KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES && outcome.index == 3 && outcome.rx == 4));
        for (const std::uint32_t slot : {0x80000000U, 0xffffffffU}) {
            CAPTURE(slot);
            fails(attached_request({4, 0}, slot, slot - 1), KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
            CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_OBJECTS && std::int64_t{outcome.index} == slot));
            fails(attached_request({4, 0}, 0, slot), KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
            CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES && std::int64_t{outcome.index} == slot));
        }
        fails(supplied_request(3), KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);

        // Only the attached lookup depends on the catalog.
        ++context.expected_binding;
        CHECK(place_now(supplied_request()) == KHAOZ_OK);
        CHECK((same_bytes(box, supplied_record()) && all_zero(refusal)));
        CHECK(place_now(attached_request({4, 0}, 0, 0)) == KHAOZ_OK);
        CHECK((refusal.reason == KHAOZ_TILES_WRONG_BINDING && all_zero(box) && all_zero(outcome)));
        --context.expected_binding;
        ++context.expected_lineage;
        CHECK(place_now(supplied_request()) == KHAOZ_OK);
        CHECK((refusal.reason == KHAOZ_TILES_WRONG_LINEAGE && all_zero(box) && all_zero(outcome)));
        --context.expected_lineage;

        // The held lease keeps its own box after an edit turns it.
        const auto edited = document.publish(post_world(90.0F));
        CHECK(place_now(attached_request({4, 0}, 0, 0)) == KHAOZ_OK);
        CHECK(same_bytes(box, post_record()));
        context = edited.context;
        CHECK(ask_on(edited.lease.token, attached_request({4, 0}, 0, 0)) == KHAOZ_OK);
        CHECK((box.half_extents.x == 2.0F && box.half_extents.z == 0.5F));
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(place_now(supplied_request()) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK((all_zero(box) && all_zero(outcome) && all_zero(refusal)));
    }

    TEST_CASE("ListExportFillsEveryBoxOrNone") {
        auto input = post_world();
        auto& first = input.residents.front();
        first.planes.front().heights.emplace(66, std::int16_t{100});
        first.objects = {stored_object("post", {0, 0, 0}), stored_object("post", {1, 0, 0})};
        test::product_document document;
        auto world = document.publish_drafted(input);
        auto context = world.context;
        const auto lease = world.lease.token;
        constexpr region_coord posts{4, 0};
        for (const std::uint32_t room : {0U, 1U}) {
            CAPTURE(room);
            const auto read = read_boxes(lease, context, posts, room);
            CHECK(read.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK((read.counts.boxes_required == 2 && read.counts.boxes_written == 0));
            CHECK((read.untouched() && all_zero(read.outcome) && all_zero(read.refusal)));
        }
        const auto wide_enough = read_boxes(lease, context, posts, 3);
        CHECK(wide_enough.status == KHAOZ_OK);
        CHECK((wide_enough.counts.boxes_required == 2 && wide_enough.counts.boxes_written == 2));
        CHECK(same_bytes(wide_enough.boxes.at(0), post_record()));
        CHECK(same_bytes(wide_enough.boxes.at(1), post_record(2)));
        CHECK((wide_enough.untouched(2) && all_zero(wide_enough.outcome) && all_zero(wide_enough.refusal)));

        const auto absent_region = read_boxes(lease, context, {9, 9}, 0);
        CHECK(absent_region.status == KHAOZ_OK);
        CHECK((all_zero(absent_region.counts) && all_zero(absent_region.outcome) && all_zero(absent_region.refusal)));
        const auto failed = read_boxes(lease, context, home, 4);
        CHECK(failed.status == KHAOZ_OK);
        CHECK((failed.outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
               failed.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && failed.outcome.index == 66));
        CHECK((failed.untouched() && all_zero(failed.counts) && all_zero(failed.refusal)));

        const auto refused = [&](khaoz_status status) {
            const auto read = read_boxes(lease, context, posts, 2);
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

    TEST_CASE("ACountTakesOnlyPlacedBoxesAndEndsPast32Bits") {
        constexpr region_coord broken{4, 0};
        constexpr std::uint64_t most = std::numeric_limits<std::uint32_t>::max();
        constexpr std::size_t slot_count = 4000;
        const catalog_box ground_box{-0.25F, 0.25F, 0.0F, 1.0F, -0.25F, 0.25F, 0.0F};
        slots boxes(slot_count);
        for (std::size_t slot = 1; slot < slot_count; slot += 4)
            boxes.at(slot) = slot % 8 == 1 ? ground_box : reversed();
        auto input =
            catalog_world({level(home, 100), level(broken, 100)}, {boxed("pier", collision_kind::solid, boxes)});
        for (const std::int32_t x : {5, 9, 13})
            input.residents.front().objects.emplace_back(stored_object("pier", {x, 5, 0}));
        auto& short_body = input.residents.back();
        short_body.planes.front().heights.emplace(66, std::int16_t{100});
        short_body.objects = {stored_object("pier", {256, 0, 0}), stored_object("pier", {257, 0, 0})};
        test::product_document document;
        const auto world = document.publish_drafted(input);

        constexpr std::uint64_t placed = 3 * slot_count / 8;
        CHECK(list(world, home).boxes.size() == placed);
        const auto sized = read_boxes(world.lease.token, world.context, home, 0);
        CHECK((sized.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY && sized.counts.boxes_required == placed));
        const auto unsized = read_boxes(world.lease.token, world.context, broken, 0);
        CHECK((unsized.status == KHAOZ_OK && all_zero(unsized.counts)));
        CHECK((unsized.outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE &&
               unsized.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && unsized.outcome.index == 66));

        struct count_case {
            region_coord region;
            std::uint64_t from, to;
        };
        for (const auto& [region, from, to] :
             {count_case{home, most - placed, most}, count_case{home, most - placed + 1, most + 1},
              count_case{home, most - 1, most + 1}, count_case{broken, most, most + 1}}) {
            CAPTURE(from);
            auto count = from;
            product_outcome outcome;
            count_placed_boxes(khaoz::fp::FpScope{}, *world.snapshot, region, 0, count, outcome);
            CHECK_FALSE(outcome.failed());
            CHECK(count == to);
        }
    }

    TEST_CASE("BoxExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = box_call;
        test::product_document document;
        auto world = document.publish(post_world());
        auto request = attached_request({4, 0}, 0, 0);
        const auto run = [&](const box_call& tried, khaoz_status status) {
            check_storage(world, tried, status, [&](test::arena& storage, bool result) {
                if (!result)
                    return storage.put(at::input, request);
                auto placed = post_record();
                if (request.mode == KHAOZ_TILES_PLACEMENT_SUPPLIED)
                    placed = supplied_record();
                storage.put(at::box, placed);
            });
        };
        run({"apart"}, KHAOZ_OK);
        for (const auto& tried : refused_calls<box_call>(
                 {at::context + sizeof(khaoz_tiles_read_context) - 8, at::input + sizeof(khaoz_tiles_box_request) - 4}))
            run(tried, KHAOZ_ERROR_INVALID_ARGUMENT);

        const auto spoil = [&](std::string_view name, auto change, khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT) {
            const auto saved = request;
            change(request);
            run({name}, status);
            request = saved;
        };
        using asked = khaoz_tiles_box_request;
        spoil("short request", [](asked& value) { --value.byte_size; });
        spoil("other ABI version", [](asked& value) { ++value.abi_version; }, KHAOZ_ERROR_UNSUPPORTED);
        spoil("unknown mode", [](asked& value) { value.mode = 2; });
        spoil("reserved byte", [](asked& value) { value.reserved[2] = 1; });
        spoil("attached with a tile", [](asked& value) { value.anchor_tile.plane = 1; });
        spoil("attached with a size", [](asked& value) { value.size_x = 1; });
        spoil("attached with a rotation", [](asked& value) { value.rotation = 1; });
        spoil("attached with an offset", [](asked& value) { value.yaw_offset_degrees = not_a_number; });
        spoil("attached with a bound", [](asked& value) { value.box.min_x = -1.0F; });
        spoil("attached with a box yaw", [](asked& value) { value.box.yaw_degrees = 90.0F; });
        request = supplied_request();
        run({"supplied"}, KHAOZ_OK);
        spoil("supplied with a region", [](asked& value) { value.region.rx = 4; });
        spoil("supplied with an object slot", [](asked& value) { value.object_slot = 1; });
        spoil("supplied with a box slot", [](asked& value) { value.box_slot = 1; });
        --world.context.byte_size;
        run({"short context"}, KHAOZ_ERROR_INVALID_ARGUMENT);
    }

    TEST_CASE("ListExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = list_call;
        constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context),
                              input_end = at::input + sizeof(khaoz_tiles_box_buffers),
                              boxes_end = at::boxes + at::room * sizeof(khaoz_tiles_placed_box);
        test::product_document document;
        const auto world = document.publish(post_world());
        std::uint32_t reserved = 0;
        const auto run = [&](const list_call& tried, khaoz_status status) {
            CAPTURE(tried.boxes_place);
            check_storage(world, tried, status, [&](test::arena& storage, bool result) {
                if (!result)
                    return storage.put(
                        at::input, khaoz_tiles_box_buffers{place_in<khaoz_tiles_placed_box>(storage, tried.boxes_place),
                                                           at::room, reserved});
                storage.put(at::boxes, post_record());
                storage.put(at::boxes + sizeof(khaoz_tiles_placed_box), post_record(2));
                storage.put(at::counts, khaoz_tiles_box_counts{2, 2});
            });
        };
        run({"apart"}, KHAOZ_OK);
        auto refused = refused_calls<list_call>({context_end - 8, input_end - 8, boxes_end - 8});
        for (const auto place : {context_end - 8, input_end - 8, at::boxes + 4, absent})
            refused.emplace_back().boxes_place = place;
        for (const auto& tried : refused)
            run(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
        reserved = 1;
        run({"reserved word"}, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
