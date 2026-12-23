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

} // namespace
} // namespace khaoz::worlddata::tiles

namespace khaoz::worlddata::tiles::trace {
namespace {

catalog_box read_box(row_reader& input) {
    catalog_box box;
    for (auto* value : {&box.min_x, &box.max_x, &box.min_y, &box.max_y, &box.min_z, &box.max_z, &box.yaw_degrees})
        *value = single(input);
    return box;
}

/// A placement world, then the collision kind and the box list of each archetype. A length of -1 is no list.
test::product_input read_box_world(row_reader& input) {
    auto world = read_placement_world(input);
    if (!world.catalog)
        return world;
    for (auto& archetype : world.catalog->archetypes) {
        archetype.collision = static_cast<collision_kind>(integer(input));
        if (auto left = integer(input); left >= 0)
            for (auto& boxes = archetype.collision_boxes.emplace(); left > 0; --left)
                boxes.push_back(input.word() != 0 ? std::optional(read_box(input)) : std::nullopt);
    }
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
        if (box)
            placed = place_box(scope, world, {*owner.archetype, *owner.object}, *box, outcome);
        if (placed)
            source = {region, owner.object->plane, object_slot, box_slot, owner.object->id};
    } else {
        const auto archetype = read_archetype(input);
        const auto object = read_object(input);
        placed = place_box(scope, world, {archetype, object}, read_box(input), outcome);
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
    const auto boxes = read_placed_boxes(scope, world, region, plane, outcome);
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
using test::all_zero;

constexpr std::size_t tiles_per_region = 4096;
constexpr float infinite = std::numeric_limits<float>::infinity(),
                not_a_number = std::numeric_limits<float>::quiet_NaN(), largest = std::numeric_limits<float>::max(),
                smallest = std::numeric_limits<float>::denorm_min();
/// The offsets of two frozen witnesses, whose half yaws have known sines and cosines.
constexpr float first_witness = -53.3690071105957F, second_witness = 106.7380142211914F;
constexpr region_coord home{0, 0};

using slots = std::vector<std::optional<catalog_box>>;
using turn_bits = std::array<std::uint32_t, 4>;
constexpr turn_bits identity{0, 0, 0, 0x3f800000U};
constexpr turn_bits first_turn{0, 0x3ee5ed78U, 0, 0x3f64bbf3U},
    second_turn{0x80000000U, 0xbf4d704dU, 0x80000000U, 0x3f18bea6U};

turn_bits bits(const quat& turn) {
    return {std::bit_cast<std::uint32_t>(turn.x), std::bit_cast<std::uint32_t>(turn.y),
            std::bit_cast<std::uint32_t>(turn.z), std::bit_cast<std::uint32_t>(turn.w)};
}

struct raised_corner {
    std::size_t x, z;
    std::int16_t height_cm;
};

/// Ground at one height on the first plane, but for some corners. The others have no heights of their own.
region_block level(region_coord coord, std::int16_t height_cm, const std::vector<raised_corner>& corners = {},
                   std::size_t planes = 1) {
    auto body = test::empty_region(coord, planes);
    auto& heights = body.planes.front().heights.emplace(tiles_per_region, height_cm);
    for (const auto& corner : corners)
        heights.at(corner.z * 64 + corner.x) = corner.height_cm;
    return body;
}

/// The last height is the northeast corner of tile (0, 0).
region_block cut(region_coord coord, std::size_t planes = 1) {
    auto body = test::empty_region(coord, planes);
    body.planes.front().heights.emplace(66, std::int16_t{100});
    return body;
}

region_object stored_object(manifest_text key, tile_coord tile, std::int32_t rotation = 0) {
    region_object object;
    object.id = -9;
    object.archetype_id = std::move(key);
    object.x = tile.x;
    object.z = tile.z;
    object.plane = tile.plane;
    object.rotation = rotation;
    return object;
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
/// A quarter of a metre each way in x and three metres in z, from the base up.
catalog_box thin(float yaw = 0.0F) { return {-0.25F, 0.25F, 0.0F, 1.0F, -3.0F, 3.0F, yaw}; }
catalog_box reversed() { return {1.0F, -1.0F, 0.25F, 1.0F, -0.5F, 0.5F, 0.0F}; }

test::product_input world_of(std::vector<region_block> residents, std::vector<catalog_archetype> archetypes = {}) {
    auto input = test::empty_world(static_cast<std::int32_t>(residents.front().planes.size()));
    input.residents = std::move(residents);
    input.catalog.emplace().archetypes = std::move(archetypes);
    return input;
}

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
    answer.box = place_box(scope, *world.snapshot, {archetype, stored_object("post", at.tile, at.rotation)}, box,
                           answer.outcome);
    return answer;
}

placed_box required_box(const placed_answer& answer) {
    CHECK_FALSE(answer.outcome.failed());
    REQUIRE(answer.box.has_value());
    return required_row(answer.box);
}

struct listed_answer {
    std::vector<sourced_box> boxes;
    product_outcome outcome;
};

listed_answer list(const test::product_publication& world, region_coord region, std::int32_t plane = 0) {
    const khaoz::fp::FpScope scope;
    listed_answer answer;
    answer.boxes = read_placed_boxes(scope, *world.snapshot, region, plane, answer.outcome);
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

/// One post with a raised box, an empty slot and a box on the ground.
test::product_input post_world(float yaw = 0.0F) {
    auto input = world_of({level(home, 100)},
                          {boxed("post", collision_kind::solid, slots{low(0.25F, yaw), std::nullopt, low(0.0F)})});
    input.residents.front().objects = {stored_object("post", {5, 6, 0}, 1), std::nullopt};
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

template <class T> bool same_bytes(const T& left, const T& right) {
    return std::ranges::equal(std::as_bytes(std::span(&left, 1)), std::as_bytes(std::span(&right, 1)));
}

khaoz_tiles_box_request request_of(khaoz_tiles_placement_mode mode) {
    khaoz_tiles_box_request request{};
    request.byte_size = static_cast<std::uint32_t>(sizeof(request));
    request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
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

/// Offsets into one arena for the inputs, the array and the records of a call.
constexpr std::size_t absent = std::numeric_limits<std::size_t>::max();

template <class T> T* place_in(test::arena& storage, std::size_t offset) {
    return offset == absent ? nullptr : storage.at<T>(offset);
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

/// Every call with one missing or misaligned argument, one record on a shared place, or two records on one place.
template <class Call> std::vector<Call> refused_calls(std::initializer_list<std::size_t> shared) {
    std::vector<Call> calls(2);
    calls.front().context_place = absent;
    calls.back().input_place = absent;
    for (std::size_t i = 0; i < Call{}.records.size(); ++i) {
        const auto moved = [&](std::size_t place) {
            auto& call = calls.emplace_back();
            call.records.at(i) = place;
            call.clears.at(i) = false;
        };
        for (const auto place : shared)
            moved(place);
        moved(absent);
        moved(Call{}.records.at(i) + 2);
        for (std::size_t other = 0; other < i; ++other) {
            moved(Call{}.records.at(other));
            calls.back().clears.at(other) = false;
        }
    }
    return calls;
}

/// Runs a call over one arena. A refused one clears the records that share no bytes and changes nothing else.
template <class Call, class Fill>
void check_storage(const test::product_publication& world, const Call& tried, khaoz_status status, Fill fill) {
    CAPTURE(tried.name);
    CAPTURE(tried.records[0]);
    CAPTURE(tried.records[1]);
    CAPTURE(tried.records[2]);
    test::arena storage(Call::bytes);
    storage.put(Call::context, world.context);
    fill(storage, false);
    auto wanted = storage;
    for (std::size_t i = 0; i < tried.records.size(); ++i)
        if (tried.clears.at(i))
            wanted.clear(tried.records.at(i), Call::sizes.at(i));
    CHECK(tried.call(world.lease.token, storage) == status);
    if (status == KHAOZ_OK)
        fill(wanted, true);
    CHECK((storage.bytes() == wanted.bytes()));
}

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
        auto input = world_of(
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

    TEST_CASE("LoweringCoversTheTurnedPlanAndItsSeams") {
        struct lowered {
            std::string_view name;
            supplied at;
            catalog_box box;
            float bottom, half_x, half_z;
        };
        const auto metres = [](int centimetres) { return static_cast<float>(centimetres) * 0.01F; };
        constexpr tile_coord slope{10, 10, 0}, ridge{20, 10, 0}, turned{30, 30, 0}, seam{62, 30, 0};
        const std::vector<lowered> cases{
            {"raised by the smallest float", {slope}, wide(smallest), 2.0F, 2.0F, 0.5F},
            {"on the base", {slope}, wide(0.0F), 0.5F, 2.0F, 0.5F},
            {"on a negative zero", {slope}, wide(-0.0F), 0.5F, 2.0F, 0.5F},
            {"sunk less than the ground falls", {slope}, wide(-0.25F), 0.5F, 2.0F, 0.5F},
            {"sunk past the ground", {slope}, wide(-3.0F), -1.0F, 2.0F, 0.5F},
            {"long towards the low corner", {ridge}, thin(), metres(40), 0.25F, 3.0F},
            {"turned away by its own yaw", {ridge}, thin(90.0F), 2.0F, 3.0F, 0.25F},
            {"turned away by the object", {ridge, 1}, thin(), 2.0F, 3.0F, 0.25F},
            {"turned back", {ridge, 1}, thin(90.0F), metres(40), 0.25F, 3.0F},
            {"low corner under the turned bounds alone", {turned, 0, first_witness}, thin(), metres(60), 0.25F, 3.0F},
            {"base height of a missing region", {seam}, wide(0.0F), 0.0F, 2.0F, 0.5F},
            {"the same on a lifted plane", {{62, 30, 1}}, wide(0.0F), 3.0F, 2.0F, 0.5F},
            {"seam of a missing region",
             {{64, 20, 0}},
             {-0.5F, 0.5F, 0.0F, 1.0F, -0.5F, 0.5F, 0.0F},
             metres(-30),
             0.5F,
             0.5F},
        };
        test::product_document document;
        const auto world =
            document.publish(world_of({level(home, 200, {{13, 10, 50}, {20, 13, 40}, {33, 33, 60}, {63, 21, -30}}, 2),
                                       level({2, 0}, 300, {}, 2)}));
        for (const auto& [name, at, box, bottom, half_x, half_z] : cases) {
            CAPTURE(name);
            const auto placed = required_box(ask(world, at, box));
            CHECK(placed.bottom == bottom);
            CHECK((placed.half_extents.x == half_x && placed.half_extents.z == half_z));
        }
    }

    TEST_CASE("DoubleSumDecidesTheQuarterAndFloatSumTheTurn") {
        struct summed {
            supplied at;
            float yaw, degrees;
            turn_bits orientation;
            bool swapped;
        };
        constexpr tile_coord tile{10, 20, 0};
        constexpr turn_bits half_turn{0x80000000U, 0xbf800000U, 0x80000000U, 0xb33bbd2eU};
        constexpr std::array cases{
            summed{{tile, 2}, 0.0F, 0.0F, identity, false},
            // 180.000001 degrees, which the float sum rounds to 180.
            summed{{tile, 2}, 1e-6F, 180.0F, half_turn, false},
            // No whole count of quarters, but its yaw rounds to zero.
            summed{{tile, 0}, smallest, 0.0F, identity, false},
            // 33554610 degrees, which the float sum rounds to 33554608.
            summed{{tile, 372829}, 0.0F, 0.0F, identity, true},
            summed{{tile, 372828}, 90.0F, 0.0F, identity, true},
            // The offset vanishes in the first sum. Added to the box yaw first, it would move the last bit.
            summed{{tile, 1, 3e-6F}, 16.738016F, second_witness, second_turn, false},
            summed{{tile, 0, first_witness}, 0.0F, first_witness, first_turn, false},
        };
        test::product_document document;
        const auto world = document.publish(world_of({level(home, 100)}));
        for (const auto& [at, yaw, degrees, orientation, swapped] : cases) {
            CAPTURE(at.rotation);
            CAPTURE(at.offset);
            CAPTURE(yaw);
            const auto placed = required_box(ask(world, at, {-1.0F, 2.0F, 0.25F, 1.0F, -0.5F, 0.5F, yaw}));
            CHECK(placed.yaw_degrees == degrees);
            CHECK((bits(placed.orientation) == orientation));
            CHECK(placed.half_extents.x == (swapped ? 0.5F : 1.5F));
            CHECK(placed.half_extents.z == (swapped ? 1.5F : 0.5F));
        }

        // The centre turns with the object alone, in double until the end.
        const double cosine = std::bit_cast<float>(0x3f18bea6U), sine = std::bit_cast<float>(0x3f4d704dU);
        const auto turned =
            required_box(ask(world, {tile, 0, first_witness}, {-1.0F, 2.0F, 0.25F, 1.0F, 0.0F, 0.5F, -first_witness}));
        CHECK(turned.centre.x == static_cast<float>(10.5 + 0.5 * cosine + 0.25 * sine));
        CHECK(turned.centre.z == static_cast<float>(-20.5 + 0.25 * cosine - 0.5 * sine));
    }

    TEST_CASE("BoxesThatAFloatCannotHoldPlaceNothing") {
        struct limited {
            std::string_view name;
            catalog_box box;
            bool fits;
            float offset = 0.0F;
        };
        const float below = std::bit_cast<float>(std::bit_cast<std::uint32_t>(largest) - 1U);
        const float next = std::bit_cast<float>(std::bit_cast<std::uint32_t>(0.5F) + 1U);
        const auto along = [](float min_x, float max_x) {
            return catalog_box{min_x, max_x, 0.5F, 1.0F, -0.5F, 0.5F, 0.0F};
        };
        const auto tall = [](float min_y, float max_y) {
            return catalog_box{-0.5F, 0.5F, min_y, max_y, -0.5F, 0.5F, 0.0F};
        };
        const auto broad = [](float half, float yaw) {
            return catalog_box{-half, half, 0.5F, 1.0F, -1e38F, 1e38F, yaw};
        };
        const std::vector<limited> cases{
            {"one float below the largest", along(-below, below), true},
            {"the largest, which widens to infinity", along(-largest, largest), false},
            {"a midpoint past a float sum", along(3e38F, 3.4e38F), true},
            {"an infinite side", along(-0.5F, infinite), false},
            {"two infinite sides", along(-infinite, infinite), false},
            {"the smallest float, whose half is zero", along(0.0F, smallest), false},
            {"the smallest halves", along(-smallest, smallest), true},
            {"no bottom", tall(-infinite, 1.0F), false},
            {"no top", tall(0.5F, infinite), false},
            {"a height that the ground rounds away", tall(0.5F, next), false},
            {"a height that survives", tall(0.5F, 0.5000002F), true},
            {"wide and straight", broad(3.35e38F, 0.0F), true},
            {"wide and turned", broad(3e38F, first_witness), true},
            // The corners fit, but the first product of the managed rotation does not.
            {"wide and turned past the first product", broad(3.35e38F, first_witness), false},
            {"a turn past the largest float", {-0.5F, 0.5F, 0.0F, 1.0F, -0.5F, 0.5F, 3e38F}, false, 3e38F},
        };
        test::product_document document;
        const auto world = document.publish(world_of({level(home, 100)}));
        for (const auto& [name, box, fits, offset] : cases) {
            CAPTURE(name);
            const auto [placed, outcome] = ask(world, {{10, 20, 0}, 0, offset}, box);
            CHECK_FALSE(outcome.failed());
            CHECK(placed.has_value() == fits);
        }
        const auto far = required_box(ask(world, {}, along(3e38F, 3.4e38F)));
        CHECK(far.centre.x == static_cast<float>((double{3e38F} + double{3.4e38F}) * 0.5));
    }

    TEST_CASE("OnlyAnOrderedBoxReadsTheGround") {
        constexpr tile_coord readable{0, 0, 0}, unreadable{1, 0, 0}, outside{0, 0, 2};
        test::product_document document;
        const auto world = document.publish(world_of({cut(home, 2)}));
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

        auto input = world_of({level(home, 100, {}, 2), cut(broken, 2), level(holed, 100, {}, 2)}, archetypes);
        auto& objects = input.residents.front().objects;
        for (const auto* key : {"wall", "post", "corner", "none", "roof", "empty", "bare", "elm", "gate", "post"})
            objects.emplace_back(numbered(5, stored_object(std::string(key), {10, 20, 0})));
        objects.emplace_back(stored_object("post", {10, 20, 1}));
        input.residents.at(1).objects = {stored_object("post", {128, 0, 0}), stored_object("post", {129, 0, 0}),
                                         std::nullopt};
        input.residents.at(2).objects = {stored_object("post", {260, 6, 0}), std::nullopt,
                                         stored_object("wall", {260, 6, 2}), stored_object("post", {260, 6, 2})};
        test::product_document document;
        const auto world = document.publish(input);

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
        CHECK((short_heights.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && short_heights.outcome.index == 66));
        const auto slot_failure = [&](khaoz_tiles_outcome_kind kind, khaoz_tiles_outcome_field field,
                                      std::int32_t index) {
            return product_outcome{kind, KHAOZ_TILES_PARAMETER_NONE, field, holed, std::nullopt, index};
        };
        const auto null_object = slot_failure(KHAOZ_TILES_OUTCOME_NULL_REFERENCE, KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, 1);
        for (const std::int32_t plane : {0, 1, 2}) {
            CAPTURE(plane);
            const auto stopped = list(world, holed, plane);
            CHECK(stopped.boxes.empty());
            CHECK((stopped.outcome == null_object));
        }
        input.residents.at(2).objects.at(1) = stored_object("elm", {260, 6, 2});
        CHECK(list(document.publish(input), holed, 2).outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE);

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
        CHECK((find(holed, 1, 0).second == null_object));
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
        fails(attached_request({0, 0}, 1, 0), KHAOZ_TILES_OUTCOME_NULL_REFERENCE);
        fails(attached_request({4, 0}, 0, 3), KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES && outcome.index == 3 && outcome.rx == 4));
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
        test::product_document document;
        auto world = document.publish(post_world());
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
        CHECK((failed.outcome.kind == KHAOZ_TILES_OUTCOME_NULL_REFERENCE && failed.outcome.index == 1));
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
