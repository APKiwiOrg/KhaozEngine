#include "worlddata/tiles/materials_channel.hpp"
#include "worlddata/tiles/water_channel.hpp"

#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "tiles_channel_frames.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_ground_checks.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

std::uint8_t flag(bool value) { return value ? 1 : 0; }

struct scalar_ids {
    std::uint32_t value, present;
};
using scalar_names = std::array<std::string_view, 2>;

template <class Visit>
void scalar_fields(optional_scalar scalar, scalar_ids ids, const scalar_names& names, const Visit& visit) {
    visit(ids.value, field_type::f32, names[0], scalar.value);
    visit(ids.present, field_type::boolean, names[1], flag(scalar.present));
}

template <class Visit>
void material_fields(const materials_channel& channel, const material_row& row, const Visit& visit) {
    const auto text = [&](std::uint32_t id, std::string_view name, text_range range) {
        visit(id, field_type::raw_utf16le, name, text_of(channel.text_utf16le, range));
    };
    visit(70, field_type::u16, "key", row.key);
    visit(71, field_type::u16, "id", row.id);
    visit(72, field_type::i32, "kind", static_cast<std::int32_t>(row.kind));
    text(73, "name", row.name);
    text(74, "color", row.color);
    text(75, "texture", row.texture);
    text(76, "normal_texture", row.normal_texture);
    text(77, "roughness_texture", row.roughness_texture);
    text(78, "height_texture", row.height_texture);
    text(79, "source_name", row.source_name);
    visit(80, field_type::boolean, "is_file", flag(row.is_file));
    scalar_fields(row.texture_repeats_per_metre, {81, 82},
                  {"texture_repeats_per_metre.value", "texture_repeats_per_metre.present"}, visit);
    scalar_fields(row.height_blend_sharpness, {83, 84},
                  {"height_blend_sharpness.value", "height_blend_sharpness.present"}, visit);
    visit(85, field_type::boolean, "has_feather", flag(row.has_feather));
    scalar_fields(row.feather_width_metres, {86, 87}, {"feather_width_metres.value", "feather_width_metres.present"},
                  visit);
    scalar_fields(row.feather_breakup, {88, 89}, {"feather_breakup.value", "feather_breakup.present"}, visit);
    visit(90, field_type::i32, "tiling", static_cast<std::int32_t>(row.tiling));
    visit(91, field_type::boolean, "has_steep", flag(row.has_steep));
    visit(92, field_type::u16, "steep_material_key", row.steep_material_key);
    scalar_fields(row.steep_from_degrees, {93, 94}, {"steep_from_degrees.value", "steep_from_degrees.present"}, visit);
    scalar_fields(row.steep_to_degrees, {95, 96}, {"steep_to_degrees.value", "steep_to_degrees.present"}, visit);
}

template <class Visit> void origin_fields(const tile_origin& origin, const Visit& visit) {
    visit(4, field_type::i32, "origin.x", origin.x);
    visit(5, field_type::i32, "origin.z", origin.z);
    visit(6, field_type::f32, "metres_per_tile", origin.metres_per_tile);
}

template <class Visit> void body_fields(const water_body& body, const Visit& visit) {
    visit(60, field_type::f32, "surface_y_metres", body.surface_y_metres);
    visit(61, field_type::u32, "rectangle_offset", body.rectangle_offset);
    visit(62, field_type::u32, "rectangle_count", body.rectangle_count);
}

template <class Visit> void rectangle_fields(const water_rectangle& rectangle, const Visit& visit) {
    visit(63, field_type::i32, "x", rectangle.x);
    visit(64, field_type::i32, "z", rectangle.z);
    visit(65, field_type::i32, "width", rectangle.width);
    visit(66, field_type::i32, "height", rectangle.height);
}

/// UTF-8 for well-formed text and raw units for any other, as the managed writer sends them.
manifest_text as_sent(std::u16string_view units) {
    std::string bytes;
    for (std::size_t i = 0; i < units.size(); ++i) {
        std::uint32_t point = units[i];
        if (point >= 0xd800 && point < 0xe000) {
            const std::uint32_t low = i + 1 < units.size() ? std::uint32_t{units[++i]} : 0U;
            if (point >= 0xdc00 || low < 0xdc00 || low >= 0xe000)
                return std::u16string(units);
            point = 0x10000 + ((point - 0xd800) << 10U) + (low - 0xdc00);
        }
        unsigned trailing = 0;
        for (const std::uint32_t limit : {0x80U, 0x800U, 0x10000U})
            trailing += point >= limit ? 1U : 0U;
        constexpr std::array<std::uint32_t, 4> leads{0, 0xc0, 0xe0, 0xf0};
        bytes.push_back(static_cast<char>(leads.at(trailing) | (point >> (6U * trailing))));
        for (auto left = trailing; left-- > 0;)
            bytes.push_back(static_cast<char>(0x80U | ((point >> (6U * left)) & 0x3fU)));
    }
    return bytes;
}

nullable_manifest_text read_optional_text(row_reader& input) {
    if (input.word() == 0)
        return std::nullopt;
    std::u16string units;
    for (auto left = input.count(4); left > 0; --left)
        units.push_back(static_cast<char16_t>(input.word()));
    return as_sent(units);
}

std::optional<float> read_optional_scalar(row_reader& input) {
    return input.word() != 0 ? std::optional(single(input)) : std::nullopt;
}

/// The fields of a material row in their declared order, each optional one behind its flag.
catalog_material read_material(row_reader& input) {
    catalog_material row;
    row.key = static_cast<std::uint16_t>(input.word());
    row.id = static_cast<std::uint16_t>(input.word());
    row.kind = static_cast<material_kind>(integer(input));
    for (auto* text :
         {&row.name, &row.color, &row.texture, &row.normal_texture, &row.roughness_texture, &row.height_texture})
        *text = read_optional_text(input);
    row.source_name = required_row(read_optional_text(input));
    row.is_file = input.word() != 0;
    row.tiles_per_metre = read_optional_scalar(input);
    row.height_blend_sharpness = read_optional_scalar(input);
    const bool feather = input.word() != 0;
    const auto width = read_optional_scalar(input), breakup = read_optional_scalar(input);
    if (feather)
        row.feather = catalog_feather{width, breakup};
    row.tiling = static_cast<anti_tiling>(integer(input));
    const bool steep = input.word() != 0;
    const auto companion = static_cast<std::uint16_t>(input.word());
    const auto from = read_optional_scalar(input), to = read_optional_scalar(input);
    if (steep)
        row.steep = catalog_steep{companion, from, to};
    return row;
}

test::product_input read_material_world(row_reader& input) {
    auto world = test::empty_world();
    auto& materials = world.catalog.emplace().materials;
    for (auto left = input.count(88); left > 0; --left)
        materials.push_back(read_material(input));
    return world;
}

/// A world of the cell steps, then its materials as key, id and kind, then its unloaded regions.
test::product_input read_water_world(row_reader& input) {
    auto world = read_ground_world(input);
    auto& materials = world.catalog.emplace().materials;
    for (auto left = input.count(12); left > 0; --left) {
        auto& row = materials.emplace_back();
        row.key = static_cast<std::uint16_t>(input.word());
        row.id = static_cast<std::uint16_t>(input.word());
        row.kind = static_cast<material_kind>(integer(input));
        row.source_name = std::string("water");
    }
    auto& unloaded = world.header.regions.emplace();
    for (auto left = input.count(8); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        unloaded.emplace_back(manifest_region{rx, rz, std::string("AbC")});
    }
    return world;
}

/// Adds rows to the frame and to the text table of their kind.
class answer_rows {
  public:
    answer_rows(manifest_frame& rows, std::uint32_t answer) : rows_(rows), answer_(answer) {}

    void count(std::uint32_t id, std::size_t rows) {
        rows_.number(id, field_type::u32, std::optional(static_cast<std::uint32_t>(rows)));
    }

    template <class Fields> void add(text_table& table, Fields fields) {
        fields(field_frame{rows_});
        table.add([&](const auto& visit) {
            visit(0, field_type::u32, "answer", answer_);
            fields(visit);
        });
    }

  private:
    manifest_frame& rows_;
    std::uint32_t answer_;
};

using held_worlds = std::vector<std::shared_ptr<const version>>;

void answer_materials(const tile_command& step, const held_worlds& worlds, manifest_frame& rows) {
    text_table table(step.input.step, "materials");
    std::uint32_t answer = 0;
    for (const auto& world : worlds) {
        const auto channel =
            build_materials_channel(product_view_of(*world, product_need::catalog), world->generation());
        REQUIRE(channel);
        CHECK(channel->generation == world->generation());
        answer_rows out(rows, answer++);
        out.count(1, channel->materials.size());
        for (const auto& row : channel->materials)
            out.add(table, [&](const auto& visit) { material_fields(*channel, row, visit); });
    }
}

void answer_water(const tile_command& step, const held_worlds& worlds, byte_span asked, manifest_frame& rows) {
    text_table origins(step.input.step, "origins"), bodies(step.input.step, "bodies"),
        rectangles(step.input.step, "rectangles");
    std::uint32_t answer = 0;
    for (const auto& world : worlds)
        for (row_reader queries(asked); !queries.remaining().empty();) {
            const auto rx = integer(queries), rz = integer(queries), plane = integer(queries);
            product_outcome outcome;
            const auto channel = build_water_channel(step.scope, product_view_of(*world, product_need::catalog),
                                                     world->generation(), {rx, rz}, plane, outcome);
            REQUIRE_FALSE(outcome.failed());
            REQUIRE(channel);
            CHECK(channel->generation == world->generation());
            answer_rows out(rows, answer++);
            out.count(1, channel->bodies.size());
            out.count(2, channel->rectangles.size());
            out.add(origins, [&](const auto& visit) { origin_fields(channel->origin, visit); });
            for (const auto& body : channel->bodies)
                out.add(bodies, [&](const auto& visit) { body_fields(body, visit); });
            for (const auto& rectangle : channel->rectangles)
                out.add(rectangles, [&](const auto& visit) { rectangle_fields(rectangle, visit); });
        }
}

} // namespace

void replay_catalog_channels(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE((operation == 3 || operation == 4));
    const bool water = operation == 4;
    REQUIRE(inventory_member(step.entry, "operation").string() == (water ? "build-water" : "build-materials"));

    test::product_document document;
    held_worlds worlds(input.count(4));
    for (auto& world : worlds)
        world = document.publish(water ? read_water_world(input) : read_material_world(input)).snapshot;
    manifest_frame rows;
    if (water)
        answer_water(step, worlds, input.remaining(), rows);
    else {
        input.end();
        answer_materials(step, worlds, rows);
    }
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using khaoz::worlddata::version;
using test::tile_index;

/// The one tile of a region that is wet, and the one whose corner is 80 cm higher.
struct ground_marks {
    std::optional<std::size_t> wet{}, raised{};
};

/// Level ground of one metre over the materials of world_catalog.
region_block marked_ground(region_coord coord, const ground_marks& marks = {}) {
    constexpr std::size_t tile_count = 4096;
    auto body = test::empty_region(coord);
    auto& plane = body.planes.front();
    auto& heights = plane.heights.emplace(tile_count, std::int16_t{100});
    auto& underlay = plane.underlay.emplace(tile_count, std::uint16_t{9});
    if (marks.raised)
        heights.at(*marks.raised) = 180;
    if (marks.wet)
        underlay.at(*marks.wet) = 4;
    return body;
}

std::shared_ptr<const water_channel> read_water(const version& world, region_coord region, product_outcome& outcome,
                                                std::int32_t plane = 0) {
    const khaoz::fp::FpScope scope;
    return build_water_channel(scope, product_view_of(world, product_need::catalog), 7, region, plane, outcome);
}

std::shared_ptr<const materials_channel> read_materials(const version& world) {
    return build_materials_channel(product_view_of(world, product_need::catalog), 7);
}

} // namespace

TEST_SUITE("tiles_catalog_channels") {
    TEST_CASE("PresentEmptyTextIsNotAbsent") {
        auto input = test::empty_world();
        auto& materials = input.catalog.emplace().materials;
        auto& first = materials.emplace_back();
        first.key = 2;
        first.source_name = std::string("base");
        first.name = std::string("a");
        first.color = std::string{};
        first.texture = std::u16string{};
        auto& last = materials.emplace_back();
        last.key = 3;
        last.name = std::nullopt;
        last.color = std::string{};
        test::product_document document;
        const auto channel = read_materials(*document.publish(input).snapshot);
        REQUIRE(channel);
        REQUIRE(channel->materials.size() == 2);

        const auto text = [&](text_range range) { return trace::text_of(channel->text_utf16le, range); };
        const auto& mixed = channel->materials[0];
        const auto& bare = channel->materials[1];
        const auto empty = std::optional(std::string{});
        CHECK((text(mixed.name) == std::string("a\0", 2)));
        CHECK((text(mixed.color) == empty));
        CHECK((text(mixed.texture) == empty));
        CHECK_FALSE(text(mixed.normal_texture));
        CHECK_FALSE(text(bare.name));
        CHECK((text(bare.color) == empty));
        CHECK((text(bare.source_name) == empty));
        CHECK_FALSE(text(bare.height_texture));
    }

    TEST_CASE("TheRimComesFromTheNorthwestRegion") {
        auto input = test::empty_world();
        input.catalog = test::world_catalog();
        input.residents = {marked_ground({3, 0}, {.wet = tile_index(0, 63)}),
                           marked_ground({2, 1}, {.raised = tile_index(63, 0)}), marked_ground({4, 0}),
                           marked_ground({4, 1}), marked_ground({2, 0})};
        test::product_document document;
        const auto world = document.publish(input);
        product_outcome outcome;
        const auto channel = read_water(*world.snapshot, {3, 0}, outcome);
        REQUIRE(channel);
        REQUIRE(channel->bodies.size() == 1);
        CHECK(channel->bodies.front().surface_y_metres == 180 * 0.01F - 0.02F);
    }

    TEST_CASE("AFailedReadLeavesNoWater") {
        auto input = test::empty_world();
        input.catalog = test::world_catalog();
        auto& body = input.residents.emplace_back(marked_ground({0, 0}, {.wet = 0}));
        body.planes.front().heights.emplace(1, std::int16_t{100});
        test::product_document document;
        const auto world = document.publish(input);

        product_outcome heights, planes;
        CHECK_FALSE(read_water(*world.snapshot, {0, 0}, heights));
        CHECK(heights.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS);
        CHECK(heights.index == 1U);
        CHECK_FALSE(read_water(*world.snapshot, {0, 0}, planes, 1));
        CHECK(planes.parameter == KHAOZ_TILES_PARAMETER_PLANE);
    }

    TEST_CASE("AChannelOwnsItsRowsAndNoVersion") {
        std::weak_ptr<const version> world;
        std::shared_ptr<const water_channel> water;
        std::shared_ptr<const materials_channel> materials;
        {
            auto input = test::empty_world();
            input.catalog = test::world_catalog();
            input.residents = {marked_ground({1, 0}, {.wet = tile_index(5, 6)})};
            test::product_document document;
            const auto published = document.publish(input);
            world = published.snapshot;
            product_outcome outcome;
            water = read_water(*published.snapshot, {1, 0}, outcome);
            materials = read_materials(*published.snapshot);
        }
        CHECK(world.expired());
        REQUIRE(water);
        CHECK(water->generation == 7);
        REQUIRE(water->bodies.size() == 1);
        CHECK(water->bodies.front().rectangle_count == 1);
        REQUIRE(water->rectangles.size() == 1);
        CHECK(water->rectangles.front().x == 69);
        REQUIRE(materials);
        CHECK(materials->generation == 7);
        REQUIRE(materials->materials.size() == 2);
        CHECK((trace::text_of(materials->text_utf16le, materials->materials[1].source_name) ==
               trace::little_endian(u"fixture")));
    }
}
