#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/manifest_rows.hpp"

#include <charconv>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <system_error>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::worlddata::tiles::trace;

void add_metadata_error(manifest_frame& rows, khaoz_status status, const refusal_detail& r) {
    auto header = r;
    if (r.cause == manifest_cause::foliage)
        header.plane_count.reset();
    add_refusal(rows, status, header);
    if (r.reason == KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED) {
        CHECK(r.cause == manifest_cause::json);
        return;
    }
    if (r.cause == manifest_cause::none && !r.rx)
        return;
    rows.number(112, field_type::u8, std::optional(static_cast<std::uint8_t>(r.cause)));
    rows.number(113, field_type::u32, r.inner_reason);
    rows.text(114, r.param_name);
    const auto text = [&](std::uint32_t id, const std::optional<std::string>& value) {
        if (value)
            rows.text(id, value);
    };
    const auto number = [&](std::uint32_t id, const auto& value, field_type type = field_type::i32) {
        if (value)
            rows.number(id, type, value);
    };
    text(115, r.layer_id);
    number(116, r.layer_index);
    number(117, r.plane);
    number(118, r.plane_count);
    number(119, r.origin_x, field_type::f32);
    number(120, r.origin_z, field_type::f32);
    number(121, r.cell_size, field_type::f32);
    number(122, r.width);
    number(123, r.height);
    number(124, r.sample_count, field_type::i64);
    number(125, r.maximum_sample_count);
    number(126, r.actual_count);
    number(127, r.expected_count);
    number(128, r.foliage_expected_count, field_type::i64);
    number(129, r.spacing, field_type::f32);
    number(130, r.scale_min, field_type::f32);
    number(131, r.scale_max, field_type::f32);
    number(132, r.root_offset, field_type::f32);
    number(133, r.door_clearance, field_type::f32);
    number(134, r.edge_fade, field_type::f32);
    number(135, r.archetype_count);
    text(136, r.archetype_id);
    number(137, r.archetype_index);
    number(138, r.weight, field_type::f32);
    number(139, r.total_weight, field_type::f32);
    number(140, r.material_id, field_type::u16);
    text(141, r.mesh_root);
    number(142, r.minimum, field_type::f32);
    number(143, r.maximum, field_type::f32);
    text(144, r.waiver_tag);
    text(145, r.rule_name);
    number(146, r.rule_index);
    number(147, r.tolerance, field_type::f32);
    number(148, r.tag_count);
    number(149, r.tag_index);
    number(150, r.rx);
    number(151, r.rz);
    number(152, r.rule_count);
    text(153, r.tag);
}

void check_marker_encodings(std::string_view rows) {
    const auto field = unhex("110000000b0105000000537061776e");
    const auto offset = rows.find(field);
    REQUIRE(offset != std::string_view::npos);
    const auto replace_name = [&](std::string_view hex) {
        std::string edited(rows);
        edited.replace(offset, field.size(), unhex(hex));
        return edited;
    };

    manifest copy;
    const auto distinct = replace_name("1100000010010a00000053007000610077006e00");
    REQUIRE(decode_manifest_rows(distinct, copy));
    CHECK(encode_manifest_rows(copy) == distinct);
    CHECK(copy.find_marker("Spawn").has_value());
    CHECK(copy.find_marker(u"spawn").has_value());
    CHECK_FALSE(copy.find_marker(u"SPAWN").has_value());
    CHECK_FALSE(decode_manifest_rows(replace_name("1100000010010a00000073007000610077006e00"), copy));

    REQUIRE(decode_manifest_rows(replace_name("1100000010010c000000e900346c00d800dc00004100"), copy));
    const std::string key = "\xc3\xa9\xe6\xb0\xb4\xf0\x90\x80\x80";
    CHECK_FALSE(copy.find_marker(key).has_value());
    CHECK(copy.find_marker(key + '\0' + 'A').has_value());

    REQUIRE(decode_manifest_rows(replace_name("1100000010010200000000d8"), copy));
    CHECK(copy.find_marker(std::u16string(1, static_cast<char16_t>(0xd800U))).has_value());
    CHECK_FALSE(copy.find_marker("\xef\xbf\xbd").has_value());
}

} // namespace

namespace khaoz::worlddata::tiles::trace {

std::string replay_metadata(const khaoz::fp::FpScope& scope, std::uint32_t step, std::string text,
                            std::string_view expected) {
    row_reader reader(std::as_bytes(std::span(expected)));
    const auto wanted = read_frame(reader);
    reader.end();
    REQUIRE(wanted.step == step);
    manifest value;
    refusal_detail refusal;
    const auto status = parse_manifest(scope, {manifest_input_tag::original, text, "world.json"}, value, refusal);
    text.clear();
    std::string actual;
    if (status == KHAOZ_OK) {
        CHECK_FALSE(refusal.reason.has_value());
        write_little(actual, step);
        const auto bytes = encode_manifest_rows(value);
        actual += bytes;
        manifest detached;
        REQUIRE(decode_manifest_rows(bytes, detached));
        CHECK(encode_manifest_rows(detached) == bytes);
        CHECK_FALSE(decode_manifest_rows(std::string_view(bytes).substr(0, bytes.size() - 1), detached));
        if (step == 4001) {
            check_marker_encodings(expected.substr(sizeof(step)));
            auto copy = value.find_marker("spawn");
            if (!copy || !copy->tags)
                FAIL("Missing indexed marker tags");
            else
                copy->tags->clear();
            const auto original = value.find_marker("spawn");
            const bool intact = original && original->tags && original->tags->size() == 2;
            CHECK(intact);
            CHECK_FALSE(value.find_marker("SPAWN").has_value());
            REQUIRE(value.find_region(-2, 3) != nullptr);
            CHECK_FALSE(value.find_region(-2, 3)->hash.has_value());
            CHECK(value.find_region(0, 1) == nullptr);
        }
    } else {
        CHECK(file_text(value.source_name).empty());
        manifest_frame rows;
        add_metadata_error(rows, status, refusal);
        actual = rows.encode(step);
    }
    if (const auto diff = first_difference(wanted, std::as_bytes(std::span(actual)))) {
        const auto show = [](const std::optional<field>& entry) {
            return entry ? std::to_string(entry->id) + "/" + field_bits(entry->bytes) : std::string("absent");
        };
        FAIL_CHECK("Metadata step ", step, " at ordinal ", diff->ordinal, " expected ", show(diff->expected), " got ",
                   show(diff->actual));
    }
    return actual;
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

TEST_CASE("IndexedMetadataMatchesFrozenRows" * doctest::test_suite("tiles_metadata")) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto get = [](json::node object, std::string_view key) {
        return object.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope& scope, json::node root) {
        const auto common = get(root, "common");
        std::uint32_t next = 4001;
        common.for_each_element([&](std::size_t, json::node entry) {
            if (get(entry, "opcode").number_text() != "5")
                return;
            const auto step = next++;
            CAPTURE(step);
            REQUIRE(get(entry, "step").number_text() == std::to_string(step));
            const auto sides = get(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            REQUIRE(sides.at(0).string() == "managed");
            REQUIRE(sides.at(1).string() == "native-metadata");
            replay_metadata(scope, step, unhex(get(entry, "input").string()), unhex(get(entry, "expected").string()));
        });
        CHECK(next == 4070);
    }));
}

TEST_CASE("LiveTextPreservesUnpairedCodeUnitsAndStrictScalarText" * doctest::test_suite("tiles_metadata")) {
    manifest image;
    image.display_name = "\xef\xbf\xbd";
    const auto scalar = encode_manifest_rows(image);
    const auto field = unhex("030000000b0103000000efbfbd");
    const auto offset = scalar.find(field);
    REQUIRE(offset != std::string::npos);
    const auto replace_display = [&](std::string_view hex) {
        auto rows = scalar;
        rows.replace(offset, field.size(), unhex(hex));
        return rows;
    };

    manifest copy;
    REQUIRE(decode_manifest_rows(scalar, copy));
    CHECK(encode_manifest_rows(copy) == scalar);
    CHECK_FALSE(decode_manifest_rows(replace_display("0300000010010100000000"), copy));
    CHECK_FALSE(decode_manifest_rows(replace_display("030000000b0103000000eda080"), copy));
    auto raw = replace_display("0300000010010200000000d8");
    REQUIRE(decode_manifest_rows(raw, copy));
    raw.assign(raw.size(), '\0');
    const auto& units = std::get<std::u16string>(required_row(copy.display_name));
    REQUIRE(units.size() == 1);
    CHECK(static_cast<std::uint16_t>(units.front()) == 0xd800U);
    CHECK(encode_manifest_rows(copy) == replace_display("0300000010010200000000d8"));
}

TEST_CASE("LiveKeepAndClearAreDistinctWithoutPayload" * doctest::test_suite("tiles_metadata")) {
    manifest image;
    image.foliage_action = block_action::keep;
    image.clearance_action = block_action::clear;
    manifest copy;
    REQUIRE(decode_manifest_rows(encode_manifest_rows(image), copy));
    CHECK(copy.foliage_action == block_action::keep);
    CHECK(copy.clearance_action == block_action::clear);
    CHECK_FALSE(copy.foliage_layers.has_value());
    CHECK_FALSE(copy.clearance.has_value());
}

} // namespace
