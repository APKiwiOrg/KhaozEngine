#include "worlddata/tiles/placement.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

/// A key is one UTF-16 unit, 0 for empty text or -1 for null.
nullable_manifest_text read_key(row_reader& input) {
    const auto key = integer(input);
    if (key < 0)
        return std::nullopt;
    return key == 0 ? std::string{} : std::string(1, static_cast<char>(key));
}

catalog_archetype read_archetype(row_reader& input) {
    catalog_archetype row;
    row.id = read_key(input);
    row.key = required_row(row.id);
    row.source_name = std::string("placement");
    row.size_x = integer(input);
    row.size_z = integer(input);
    row.yaw_offset_degrees = single(input);
    row.is_roof = input.word() != 0;
    return row;
}

region_object read_object(row_reader& input) {
    region_object object;
    object.id = integer(input);
    object.archetype_id = read_key(input);
    object.x = integer(input);
    object.z = integer(input);
    object.plane = integer(input);
    object.rotation = integer(input);
    return object;
}

/// A ground world, its counted archetypes, then the counted object slots of each region.
test::product_input read_placement_world(row_reader& input) {
    auto world = read_ground_world(input);
    auto& archetypes = world.catalog.emplace().archetypes;
    for (auto left = input.count(20); left > 0; --left)
        archetypes.push_back(read_archetype(input));
    for (auto& body : world.residents)
        for (auto left = input.count(4); left > 0; --left) {
            auto& slot = body.objects.emplace_back();
            if (input.word() != 0)
                slot = read_object(input);
        }
    return world;
}

std::array<float, 28> values_of(const placement_pose& pose) {
    std::array<float, 28> values{pose.yaw_radians, pose.turn.cos, pose.turn.sin,       pose.anchor.x,
                                 pose.anchor.y,    pose.anchor.z, pose.local_anchor.x, pose.local_anchor.z};
    auto left = std::span(values).subspan(8);
    for (const auto& row : pose.local_to_world.rows) {
        std::ranges::copy(row, left.begin());
        left = left.subspan(row.size());
    }
    std::ranges::copy(std::array{pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w},
                      left.begin());
    return values;
}

struct region_slot {
    region_coord region;
    std::uint32_t slot;
};

void add_rows(manifest_frame& rows, const std::optional<region_slot>& source, const region_object& object,
              const catalog_archetype* archetype, const placement_pose& pose) {
    const auto when = [](bool present, auto value) { return present ? std::optional(value) : std::nullopt; };
    const bool attached = source.has_value(), resolved = archetype != nullptr;
    const auto [region, slot] = source.value_or(region_slot{});
    rows.present_row(1, resolved);
    rows.signed_word(2, when(attached, region.rx));
    rows.signed_word(3, when(attached, region.rz));
    rows.number(4, field_type::u32, when(attached, slot));
    rows.number(5, field_type::i64, when(attached, object.id));
    rows.signed_word(6, object.x);
    rows.signed_word(7, object.z);
    rows.signed_word(8, object.plane);
    rows.signed_word(9, object.rotation);
    rows.signed_word(10, when(resolved, pose.rotated_size.x));
    rows.signed_word(11, when(resolved, pose.rotated_size.z));
    rows.number(12, field_type::boolean,
                when(attached && resolved, static_cast<std::uint8_t>(resolved && archetype->is_roof ? 1 : 0)));
    std::uint32_t id = 13;
    for (const float value : values_of(pose))
        rows.number(id++, field_type::f32, when(resolved, value));
}

/// The renderer's function gets the same key, tile and turn, and has to answer with the values of the frozen pose.
void check_by_key(const fp::FpScope& scope, const version& world, const placement& placed, tile_origin origin,
                  const placement_pose& pose, bool readable) {
    const auto& [archetype, object] = placed;
    const auto key = required_row(ordinal_key(required_row(object.archetype_id)));
    const tile_coord tile{object.x, object.z, object.plane};
    if (!readable) {
        CHECK_THROWS_AS(static_cast<void>(place_object(scope, world, key, tile, object.rotation, origin)),
                        std::out_of_range);
        return;
    }
    const auto found = place_object(scope, world, key, tile, object.rotation, origin);
    const auto same = [](float left, float right) {
        return std::bit_cast<std::uint32_t>(left) == std::bit_cast<std::uint32_t>(right);
    };
    CHECK((found.resolved && found.roof == archetype.is_roof));
    CHECK((found.rotated_size_x == pose.rotated_size.x && found.rotated_size_z == pose.rotated_size.z));
    CHECK((same(found.anchor_local_x, pose.local_anchor.x) && same(found.anchor_local_z, pose.local_anchor.z)));
    CHECK((same(found.anchor_y, pose.anchor.y) && same(found.yaw_radians, pose.yaw_radians)));
}

tile_origin read_origin(row_reader& input, float tile_size) {
    const auto x = integer(input);
    return {x, integer(input), tile_size};
}

void attached_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto view = product_view_of(world, product_need::catalog);
    const auto rx = integer(input);
    const region_slot source{{rx, integer(input)}, input.word()};
    const auto origin = read_origin(input, view.geometry.tile_size);
    product_outcome outcome;
    const auto [object, archetype] = find_attached(view, source.region, source.slot, outcome);
    if (add_failure(rows, outcome))
        return;
    REQUIRE(object != nullptr);
    if (!archetype)
        return add_rows(rows, source, *object, nullptr, {});
    const placement placed{*archetype, *object};
    const auto pose = place(scope, world, placed, origin, outcome);
    check_by_key(scope, world, placed, origin, pose, !outcome.failed());
    if (!add_failure(rows, outcome))
        add_rows(rows, source, *object, archetype, pose);
}

void placement_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    if (input.word() != 0)
        return attached_rows(scope, world, input, rows);
    const auto archetype = read_archetype(input);
    const auto object = read_object(input);
    const auto origin = read_origin(input, product_view_of(world, product_need::world).geometry.tile_size);
    product_outcome outcome;
    const auto pose = place(scope, world, {archetype, object}, origin, outcome);
    if (!add_failure(rows, outcome))
        add_rows(rows, std::nullopt, object, &archetype, pose);
}

} // namespace

void replay_placement(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 1);
    REQUIRE(inventory_member(step.entry, "operation").string() == "place-object");
    replay_worlds(step, input, {ground_world_bytes + 4, read_placement_world, placement_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;

constexpr std::size_t tiles_per_region = 4096;
constexpr std::int32_t highest = std::numeric_limits<std::int32_t>::max(),
                       lowest = std::numeric_limits<std::int32_t>::min();
constexpr float infinite = std::numeric_limits<float>::infinity(),
                not_a_number = std::numeric_limits<float>::quiet_NaN();

std::uint32_t bits(float value) { return std::bit_cast<std::uint32_t>(value); }

using matrix_bits = std::array<std::uint32_t, 16>;
using turn_bits = std::array<std::uint32_t, 4>;
constexpr std::uint32_t one = 0x3f800000U;

matrix_bits bits(const mat4& matrix) {
    matrix_bits result{};
    auto next = result.begin();
    for (const auto& row : matrix.rows)
        next = std::ranges::transform(row, next, [](float value) { return bits(value); }).out;
    return result;
}

turn_bits bits(const quat& turn) { return {bits(turn.x), bits(turn.y), bits(turn.z), bits(turn.w)}; }

bool is_turn(const basis& turn, float cosine, float sine) {
    return bits(turn.cos) == bits(cosine) && bits(turn.sin) == bits(sine);
}

/// Ground at zero with raised corners, on two planes of which the second has no heights of its own.
region_block ground(region_coord coord, const std::vector<std::array<std::int16_t, 3>>& raised) {
    auto body = test::empty_region(coord, 2);
    auto& heights = body.planes.front().heights.emplace(tiles_per_region, std::int16_t{0});
    for (const auto& [x, z, height_cm] : raised)
        heights.at(static_cast<std::size_t>(z) * 64 + static_cast<std::size_t>(x)) = height_cm;
    return body;
}

region_object stored_object(const char* key, tile_coord tile, std::int32_t rotation) {
    region_object object;
    object.id = -7;
    object.archetype_id = std::string(key);
    object.x = tile.x;
    object.z = tile.z;
    object.plane = tile.plane;
    object.rotation = rotation;
    return object;
}

/// The fixture catalog, whose "oak" is two by one, with a three by four roof "gate" at an offset of 30 degrees.
catalog_data gated_catalog() {
    auto rows = test::world_catalog();
    auto& gate = rows.archetypes.emplace_back(rows.archetypes.front());
    gate.key = std::string("gate");
    gate.id = std::string("gate");
    gate.size_x = 3;
    gate.size_z = 4;
    gate.yaw_offset_degrees = 30.0F;
    gate.is_roof = true;
    return rows;
}

/// Tiles of two metres. An oak, an empty slot and an object of an unknown archetype stand on tile (10, 20).
test::product_input gated_world() {
    auto input = test::empty_world(2);
    input.header.tile_size = 2.0F;
    auto& body =
        input.residents.emplace_back(ground({0, 0}, {{11, 20, 300}, {11, 21, 100}, {12, 21, 700}, {12, 22, 500}}));
    body.objects = {stored_object("oak", {10, 20, 0}, 5), std::nullopt, stored_object("elm", {10, 20, 0}, 1),
                    stored_object("oak", {10, 20, 2}, 0)};
    input.catalog = gated_catalog();
    return input;
}

khaoz_tiles_placement_desc empty_desc() {
    khaoz_tiles_placement_desc desc{};
    desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
    desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    return desc;
}

khaoz_tiles_placement_desc attached_desc(region_coord region, std::uint32_t slot) {
    auto desc = empty_desc();
    desc.region = {region.rx, region.rz};
    desc.object_slot = slot;
    desc.origin_x = 8;
    desc.origin_z = 16;
    desc.mode = static_cast<std::uint8_t>(KHAOZ_TILES_PLACEMENT_ATTACHED);
    return desc;
}

/// One by two on tile (10, 20), turned once.
khaoz_tiles_placement_desc supplied_desc(std::int32_t plane = 0) {
    auto desc = empty_desc();
    desc.anchor_tile = {10, 20, plane};
    desc.size_x = 1;
    desc.size_z = 2;
    desc.rotation = 1;
    return desc;
}

/// Offsets into one arena for the inputs and the records of a call.
constexpr std::size_t absent = std::numeric_limits<std::size_t>::max();

template <class T> T* place_in(test::arena& storage, std::size_t offset) {
    return offset == absent ? nullptr : storage.at<T>(offset);
}

struct object_call {
    static constexpr std::size_t context = 0, desc = 64, row = 192, outcome = 384, refusal = 448, bytes = 512;
    static constexpr std::array sizes{sizeof(khaoz_tiles_placement_row), sizeof(khaoz_tiles_product_outcome),
                                      sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 3> records{row, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, desc_place = desc;

    [[nodiscard]] khaoz_status call(khaoz_worldstore_token lease, test::arena& storage) const {
        return khaoz_tiles_place_object(lease, place_in<khaoz_tiles_read_context>(storage, context_place),
                                        place_in<khaoz_tiles_placement_desc>(storage, desc_place),
                                        place_in<khaoz_tiles_placement_row>(storage, records[0]),
                                        place_in<khaoz_tiles_product_outcome>(storage, records[1]),
                                        place_in<khaoz_tiles_refusal>(storage, records[2]));
    }
};

struct yaw_call {
    static constexpr std::size_t desc = 0, radians = 32, refusal = 64, bytes = 128;
    static constexpr std::array sizes{sizeof(float), sizeof(khaoz_tiles_refusal)};

    std::string_view name;
    std::array<std::size_t, 2> records{radians, refusal};
    std::array<bool, 2> clears{true, true};
    std::size_t desc_place = desc;

    [[nodiscard]] khaoz_status call(test::arena& storage) const {
        return khaoz_tiles_yaw_radians(place_in<khaoz_tiles_yaw_desc>(storage, desc_place),
                                       place_in<float>(storage, records[0]),
                                       place_in<khaoz_tiles_refusal>(storage, records[1]));
    }
};

/// The storage a refused call leaves: every record that shares no bytes is clear and nothing else changed.
template <class Call> test::arena cleared(const test::arena& storage, const Call& tried) {
    auto wanted = storage;
    for (std::size_t i = 0; i < tried.records.size(); ++i)
        if (tried.clears.at(i))
            wanted.clear(tried.records.at(i), Call::sizes.at(i));
    return wanted;
}

} // namespace

TEST_SUITE("tiles_placement") {
    TEST_CASE("MatrixKeepsUnsnappedPortableYaw") {
        struct turned {
            std::int32_t rotation;
            float offset;
            std::uint32_t cosine, sine, minus_sine;
            turn_bits orientation;
        };
        constexpr turn_bits identity{0, 0, 0, one};
        constexpr std::array cases{
            turned{1, 0.0F, 0xb33bbd2eU, 0xbf800000U, one, identity},
            turned{2, 0.0F, 0xbf800000U, 0x33bbbd2eU, 0xb3bbbd2eU, identity},
            turned{0, -53.3690071105957F, 0x3f18bea6U, 0x3f4d704dU, 0xbf4d704dU, {0, 0x3ee5ed78U, 0, 0x3f64bbf3U}},
            turned{0,
                   106.7380142211914F,
                   0xbe937436U,
                   0xbf752758U,
                   0x3f752758U,
                   {0x80000000U, 0xbf4d704dU, 0x80000000U, 0x3f18bea6U}}};
        auto input = test::empty_world();
        input.residents = {ground({0, 0}, {{5, 8, 200}, {5, 9, 200}})};
        test::product_document document;
        const auto world = document.publish(input);
        const khaoz::fp::FpScope scope;
        catalog_archetype archetype;
        auto object = stored_object("post", {4, 8, 0}, 0);
        product_outcome outcome;
        const auto pose = [&] { return place(scope, *world.snapshot, {archetype, object}, {}, outcome); };
        const auto matrix = [](std::uint32_t cosine, std::uint32_t sine, std::uint32_t minus_sine) {
            return matrix_bits{cosine, 0, minus_sine, 0, 0,          one,        0,           0,
                               sine,   0, cosine,     0, bits(4.5F), bits(1.0F), bits(-8.5F), one};
        };

        const auto still = pose();
        CHECK((bits(still.local_to_world) == matrix(one, 0, 0)));
        CHECK((bits(still.orientation) == identity));
        for (const auto& [rotation, offset, cosine, sine, minus_sine, orientation] : cases) {
            CAPTURE(rotation);
            CAPTURE(offset);
            object.rotation = rotation;
            archetype.yaw_offset_degrees = offset;
            const auto found = pose();
            CHECK((bits(found.local_to_world) == matrix(cosine, sine, minus_sine)));
            CHECK((bits(found.orientation) == orientation));
            CHECK((bits(local_to_world(scope, *world.snapshot, {archetype, object}, outcome)) ==
                   bits(found.local_to_world)));
        }
        CHECK_FALSE(outcome.failed());
    }

    TEST_CASE("YawRoundsInFloatWhileTheBasisCountsQuartersInDouble") {
        const khaoz::fp::FpScope scope;
        const auto turn = [&](std::int32_t rotation, float offset) {
            return planar_basis(scope, static_cast<double>(rotation) * 90.0 + double{offset},
                                yaw_radians(scope, rotation, offset));
        };
        CHECK(is_turn(turn(4, 0.0F), 1.0F, 0.0F));
        CHECK(is_turn(turn(5, 0.0F), 0.0F, -1.0F));
        CHECK(is_turn(turn(-2, 0.0F), -1.0F, 0.0F));
        CHECK(is_turn(turn(-1, 0.0F), 0.0F, 1.0F));

        // The rotation loses its last bit as a float, so the yaw is zero for what is still one quarter.
        CHECK(bits(yaw_radians(scope, 16777217, -1509949440.0F)) == 0x80000000U);
        CHECK(is_turn(turn(16777217, -1509949440.0F), 0.0F, -1.0F));

        // An offset too small for the float sum still stops the snap.
        CHECK(bits(yaw_radians(scope, 2, 1e-6F)) == 0xc0490fdbU);
        CHECK(is_turn(turn(2, 1e-6F), -1.0F, std::bit_cast<float>(0x33bbbd2eU)));
        CHECK_FALSE(is_cardinal(turn(2, 1e-6F)));
        constexpr float least = std::numeric_limits<float>::denorm_min();
        CHECK(is_turn(turn(0, least), 1.0F, -0.0F));
        CHECK(is_cardinal(turn(0, least)));

        // One quarter turn count below the limit and the limit itself, with a yaw that is no quarter.
        const float half_cosine = std::bit_cast<float>(0x3f60a940U), half_sine = std::bit_cast<float>(0x3ef57744U);
        CHECK(is_turn(planar_basis(scope, 90.0 * 999999999999992.0, 0.5F), 1.0F, 0.0F));
        CHECK(is_turn(planar_basis(scope, 90.0 * 1e15, 0.5F), half_cosine, half_sine));
        CHECK(is_turn(planar_basis(scope, -90.0 * 1e15, 0.5F), half_cosine, half_sine));
        CHECK(std::isnan(planar_basis(scope, double{infinite}, infinite).cos));
    }

    TEST_CASE("MatrixProductKeepsZeroSignsAndCarriesInfinity") {
        const khaoz::fp::FpScope scope;
        const auto cosine = bits(-1.0F), sine = 0x33bbbd2eU, minus_sine = 0xb3bbbd2eU;
        const float half_turn = std::bit_cast<float>(0xc0490fdbU);
        CHECK((bits(rotate_then_translate(scope, half_turn, {3.0F, -2.0F, 5.0F})) ==
               matrix_bits{cosine, 0, minus_sine, 0, 0, one, 0, 0, sine, 0, cosine, 0, bits(3.0F), bits(-2.0F),
                           bits(5.0F), one}));
        // Each negative zero meets a positive one in the sum, so none of them survives.
        CHECK((bits(rotate_then_translate(scope, -0.0F, {-0.0F, -0.0F, -0.0F})) ==
               matrix_bits{one, 0, 0, 0, 0, one, 0, 0, 0, 0, one, 0, 0, 0, 0, one}));

        const auto spread = rotate_then_translate(scope, half_turn, {infinite, -2.0F, not_a_number});
        for (std::size_t row = 0; row < 3; ++row) {
            CAPTURE(row);
            CHECK(std::isnan(spread.rows.at(row).at(0)));
            CHECK(bits(spread.rows.at(row).at(1)) == (row == 1 ? one : 0U));
            CHECK(std::isnan(spread.rows.at(row).at(2)));
            CHECK(bits(spread.rows.at(row).at(3)) == 0U);
        }
        CHECK((spread.rows.at(3).at(0) == infinite && spread.rows.at(3).at(1) == -2.0F));
        CHECK((std::isnan(spread.rows.at(3).at(2)) && spread.rows.at(3).at(3) == 1.0F));
    }

    TEST_CASE("OverriddenArchetypeMovesTheAnchorAndItsHeight") {
        test::product_document document;
        const auto world = document.publish(gated_world());
        const khaoz::fp::FpScope scope;
        const auto at = [&](std::u16string_view key, tile_coord tile, std::int32_t rotation, tile_origin origin) {
            return place_object(scope, *world.snapshot, key, tile, rotation, origin);
        };
        constexpr tile_coord tile{10, 20, 0};
        constexpr tile_origin beside{8, 16, 2.0F};

        // One by two from (10, 20): the middle is (10.5, 21), halfway from 0 to 1 metre.
        const auto oak = at(u"oak", tile, 5, beside);
        CHECK((oak.resolved && !oak.roof));
        CHECK((oak.rotated_size_x == 1 && oak.rotated_size_z == 2));
        CHECK((oak.anchor_local_x == 5.0F && oak.anchor_local_z == -10.0F && oak.anchor_y == 0.5F));
        CHECK(bits(oak.yaw_radians) == bits(yaw_radians(scope, 5, 0.0F)));

        // Four by three from the same tile: the middle is (12, 21.5), halfway from 7 to 5 metres.
        const auto gate = at(u"gate", tile, 5, beside);
        CHECK((gate.resolved && gate.roof));
        CHECK((gate.rotated_size_x == 4 && gate.rotated_size_z == 3));
        CHECK((gate.anchor_local_x == 8.0F && gate.anchor_local_z == -11.0F && gate.anchor_y == 6.0F));
        CHECK(bits(gate.yaw_radians) == bits(yaw_radians(scope, 5, 30.0F)));

        for (const std::u16string_view key : {u"elm", u"Oak", u"oak ", u""}) {
            const auto missed = at(key, {10, 20, 9}, 5, beside);
            CHECK_FALSE((missed.resolved || missed.roof));
            CHECK((missed.rotated_size_x == 0 && missed.rotated_size_z == 0 && missed.anchor_local_x == 0.0F));
            CHECK((missed.anchor_local_z == 0.0F && missed.anchor_y == 0.0F && missed.yaw_radians == 0.0F));
        }

        // Far tiles keep half a tile next to their origin, and the signed limits do not wrap past each other.
        const auto distant = at(u"oak", {highest, lowest, 0}, 0, {highest, lowest, 2.0F});
        CHECK((distant.anchor_local_x == 2.0F && distant.anchor_local_z == -1.0F));
        const auto apart = at(u"oak", {highest, lowest, 0}, 0, {lowest, highest, 2.0F});
        CHECK((apart.anchor_local_x == 0x1p33F && apart.anchor_local_z == 0x1p33F));

        CHECK_THROWS_AS(static_cast<void>(at(u"oak", {10, 20, 2}, 0, beside)), std::out_of_range);
    }

    TEST_CASE("PlacementExportKeepsMissFailureRefusalAndTransportApart") {
        test::product_document document;
        auto input = gated_world();
        auto world = document.publish(input);
        auto context = world.context;
        const auto held = world.lease.token;
        khaoz_tiles_placement_row row{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto ask = [&](khaoz_worldstore_token lease, const khaoz_tiles_placement_desc& desc) {
            test::dirty(row, outcome, refusal);
            return test::with_hostile_fp(
                [&] { return khaoz_tiles_place_object(lease, &context, &desc, &row, &outcome, &refusal); });
        };
        const auto place_now = [&](const khaoz_tiles_placement_desc& desc) { return ask(held, desc); };

        CHECK(place_now(attached_desc({0, 0}, 0)) == KHAOZ_OK);
        CHECK((row.has_object == 1 && row.resolved == 1 && row.roof == 0 && row.reserved == 0));
        CHECK((row.object_id == -7 && row.object_slot == 0 && row.rotation == 5));
        CHECK((row.anchor_tile.x == 10 && row.anchor_tile.z == 20 && row.anchor_tile.plane == 0));
        CHECK((row.rotated_size_x == 1 && row.rotated_size_z == 2));
        CHECK((row.anchor.x == 21.0F && row.anchor.y == 0.5F && row.anchor.z == -42.0F));
        CHECK((row.anchor_local_x == 5.0F && row.anchor_local_z == -10.0F));
        CHECK((row.cos_yaw == 0.0F && row.sin_yaw == -1.0F && row.orientation[3] == 1.0F));
        CHECK((row.local_to_world[12] == 21.0F && row.local_to_world[13] == 0.5F && row.local_to_world[14] == -42.0F));
        CHECK((all_zero(outcome) && all_zero(refusal)));

        CHECK(place_now(supplied_desc()) == KHAOZ_OK);
        CHECK((row.has_object == 0 && row.resolved == 1 && row.object_id == 0 && row.rotation == 1));
        CHECK((row.rotated_size_x == 2 && row.rotated_size_z == 1));
        CHECK((row.anchor.x == 22.0F && row.anchor.y == 2.0F && row.anchor.z == -41.0F));
        CHECK((row.anchor_local_x == 22.0F && row.anchor_local_z == -41.0F));

        // An unknown archetype names its object. A region without storage names only the slot that was asked for.
        CHECK(place_now(attached_desc({0, 0}, 2)) == KHAOZ_OK);
        auto missed = khaoz_tiles_placement_row{};
        missed.object_id = -7;
        missed.object_slot = 2;
        missed.anchor_tile = {10, 20, 0};
        missed.rotation = 1;
        missed.has_object = 1;
        CHECK(std::ranges::equal(std::as_bytes(std::span(&row, 1)), std::as_bytes(std::span(&missed, 1))));
        CHECK((all_zero(outcome) && all_zero(refusal)));
        CHECK(place_now(attached_desc({3, -4}, 9)) == KHAOZ_OK);
        missed = {};
        missed.region = {3, -4};
        missed.object_slot = 9;
        CHECK(std::ranges::equal(std::as_bytes(std::span(&row, 1)), std::as_bytes(std::span(&missed, 1))));
        CHECK((all_zero(outcome) && all_zero(refusal)));

        const auto fails = [&](const khaoz_tiles_placement_desc& desc, khaoz_tiles_outcome_kind kind) {
            CHECK(place_now(desc) == KHAOZ_OK);
            CHECK(outcome.kind == kind);
            CHECK((all_zero(row) && all_zero(refusal)));
        };
        fails(attached_desc({0, 0}, 1), KHAOZ_TILES_OUTCOME_NULL_REFERENCE);
        CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_OBJECTS && outcome.index == 1));
        fails(attached_desc({0, 0}, 4), KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_OBJECTS && outcome.index == 4));
        fails(attached_desc({0, 0}, 3), KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
        CHECK((outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE && outcome.plane == 2));
        fails(supplied_desc(-1), KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);

        // Only the attached lookup depends on the catalog.
        ++context.expected_binding;
        CHECK(place_now(supplied_desc()) == KHAOZ_OK);
        CHECK((row.resolved == 1 && all_zero(refusal)));
        CHECK(place_now(attached_desc({0, 0}, 0)) == KHAOZ_OK);
        CHECK((refusal.reason == KHAOZ_TILES_WRONG_BINDING && all_zero(row) && all_zero(outcome)));
        --context.expected_binding;
        ++context.expected_lineage;
        CHECK(place_now(supplied_desc()) == KHAOZ_OK);
        CHECK((refusal.reason == KHAOZ_TILES_WRONG_LINEAGE && all_zero(row) && all_zero(outcome)));
        --context.expected_lineage;

        // The held lease keeps its own archetype after an edit replaces it.
        auto rows = gated_catalog();
        rows.archetypes.front().size_z = 5;
        input.catalog = rows;
        const auto edited = document.publish(input);
        CHECK(place_now(attached_desc({0, 0}, 0)) == KHAOZ_OK);
        CHECK(row.rotated_size_x == 1);
        context = edited.context;
        CHECK(ask(edited.lease.token, attached_desc({0, 0}, 0)) == KHAOZ_OK);
        CHECK(row.rotated_size_x == 5);
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(place_now(supplied_desc()) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK((all_zero(row) && all_zero(outcome) && all_zero(refusal)));
    }

    TEST_CASE("PlacementExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = object_call;
        constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context),
                              desc_end = at::desc + sizeof(khaoz_tiles_placement_desc);
        const std::vector<object_call> refused{
            {"row in the context", {context_end - 8, at::outcome, at::refusal}, {false, true, true}},
            {"outcome in the context", {at::row, context_end - 4, at::refusal}, {true, false, true}},
            {"refusal in the context", {at::row, at::outcome, context_end - 8}, {true, true, false}},
            {"row in the desc", {desc_end - 4, at::outcome, at::refusal}, {false, true, true}},
            {"outcome in the desc", {at::row, desc_end - 4, at::refusal}, {true, false, true}},
            {"refusal in the desc", {at::row, at::outcome, desc_end - 4}, {true, true, false}},
            {"outcome in the row", {at::row, at::outcome - 36, at::refusal}, {false, false, true}},
            {"refusal in the row", {at::row, at::outcome, at::row + 136}, {false, true, false}},
            {"outcome in the refusal", {at::row, at::refusal + 24, at::refusal}, {true, false, false}},
            {"misaligned row", {at::row + 4, at::outcome, at::refusal}, {false, true, true}},
            {"misaligned outcome", {at::row, at::outcome + 2, at::refusal}, {true, false, true}},
            {"misaligned refusal", {at::row, at::outcome, at::refusal + 4}, {true, true, false}},
            {"no row", {absent, at::outcome, at::refusal}, {false, true, true}},
            {"no outcome", {at::row, absent, at::refusal}, {true, false, true}},
            {"no refusal", {at::row, at::outcome, absent}, {true, true, false}},
            {"no context", {at::row, at::outcome, at::refusal}, {true, true, true}, absent},
            {"no desc", {at::row, at::outcome, at::refusal}, {true, true, true}, at::context, absent},
        };
        test::product_document document;
        const auto world = document.publish(gated_world());
        auto context = world.context;
        auto desc = attached_desc({0, 0}, 0);
        const auto run = [&](const object_call& tried, khaoz_status status) {
            CAPTURE(tried.name);
            test::arena storage(at::bytes);
            storage.put(at::context, context);
            storage.put(at::desc, desc);
            const auto wanted = cleared(storage, tried);
            CHECK(tried.call(world.lease.token, storage) == status);
            if (status == KHAOZ_OK) {
                CHECK(storage.at<khaoz_tiles_placement_row>(at::row)->resolved == 1);
                storage.clear(at::row, at::sizes[0]);
            }
            CHECK((storage.bytes() == wanted.bytes()));
        };
        run({"apart"}, KHAOZ_OK);
        for (const auto& tried : refused)
            run(tried, KHAOZ_ERROR_INVALID_ARGUMENT);

        const auto spoil = [&](std::string_view name, auto change, khaoz_status status) {
            const auto saved = desc;
            change(desc);
            run({name}, status);
            desc = saved;
        };
        using request = khaoz_tiles_placement_desc;
        constexpr auto invalid = KHAOZ_ERROR_INVALID_ARGUMENT;
        spoil("short desc", [](request& value) { --value.byte_size; }, invalid);
        spoil("other ABI version", [](request& value) { ++value.abi_version; }, KHAOZ_ERROR_UNSUPPORTED);
        spoil("unknown mode", [](request& value) { value.mode = 2; }, invalid);
        spoil("reserved byte", [](request& value) { value.reserved[2] = 1; }, invalid);
        spoil("attached with a tile", [](request& value) { value.anchor_tile.plane = 1; }, invalid);
        spoil("attached with a size", [](request& value) { value.size_z = 1; }, invalid);
        spoil("attached with a rotation", [](request& value) { value.rotation = 1; }, invalid);
        spoil("attached with an offset", [](request& value) { value.yaw_offset_degrees = not_a_number; }, invalid);
        desc = supplied_desc();
        run({"supplied"}, KHAOZ_OK);
        spoil("supplied with a region", [](request& value) { value.region.rz = 1; }, invalid);
        spoil("supplied with a slot", [](request& value) { value.object_slot = 1; }, invalid);
        --context.byte_size;
        run({"short context"}, invalid);
    }

    TEST_CASE("YawExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = yaw_call;
        const std::vector<yaw_call> refused{
            {"radians in the desc", {at::desc + 12, at::refusal}, {false, true}},
            {"refusal in the desc", {at::radians, at::desc + 8}, {false, false}},
            {"radians in the refusal", {at::refusal + 44, at::refusal}, {false, false}},
            {"misaligned radians", {at::radians + 2, at::refusal}, {false, true}},
            {"misaligned refusal", {at::radians, at::refusal + 4}, {true, false}},
            {"no radians", {absent, at::refusal}, {false, true}},
            {"no refusal", {at::radians, absent}, {true, false}},
            {"no desc", {at::radians, at::refusal}, {true, true}, absent},
        };
        khaoz_tiles_yaw_desc desc{static_cast<std::uint32_t>(sizeof(khaoz_tiles_yaw_desc)), KHAOZ_NATIVE_ABI_VERSION, 1,
                                  -143.369F};
        const auto run = [&](khaoz_status status, const yaw_call& tried, float radians = 0.0F) {
            CAPTURE(tried.name);
            test::arena storage(at::bytes);
            storage.put(at::desc, desc);
            auto wanted = cleared(storage, tried);
            if (status == KHAOZ_OK)
                wanted.put(at::radians, radians);
            CHECK(test::with_hostile_fp([&] { return tried.call(storage); }) == status);
            CHECK((storage.bytes() == wanted.bytes()));
        };
        const khaoz::fp::FpScope scope;
        run(KHAOZ_OK, {"apart"}, yaw_radians(scope, 1, -143.369F));
        for (const auto& tried : refused)
            run(KHAOZ_ERROR_INVALID_ARGUMENT, tried);
        ++desc.byte_size;
        run(KHAOZ_ERROR_INVALID_ARGUMENT, {"long desc"});
        --desc.byte_size;
        --desc.abi_version;
        run(KHAOZ_ERROR_UNSUPPORTED, {"other ABI version"});
    }
}
