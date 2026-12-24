#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/manifest.hpp"

#include <array>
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

void add_header(manifest_frame& rows, const manifest& m) {
    rows.number(1, field_type::u32, std::optional(static_cast<std::uint32_t>(m.format_version)));
    rows.text(2, file_text(m.id));
    rows.text(3, file_text(m.display_name));
    rows.number(4, field_type::f32, std::optional(m.tile_size));
    rows.signed_word(5, m.plane_count);
    rows.number(6, field_type::f32, std::optional(m.plane_height));
    rows.number(7, field_type::i64, std::optional(m.next_object_id));
    rows.count(8, m.catalog_paths);
    rows.count(9, m.regions);
    rows.count(10, m.markers);
    if (m.catalog_paths)
        for (const auto& path : *m.catalog_paths)
            rows.text(11, file_text(path));
    if (m.regions)
        for (const auto& region : *m.regions) {
            rows.present_row(12, region.has_value());
            if (!region)
                continue;
            rows.signed_word(13, region->rx);
            rows.signed_word(14, region->rz);
            rows.text(15, file_text(region->hash));
        }
    if (m.markers)
        for (const auto& marker : *m.markers) {
            rows.present_row(16, marker.has_value());
            if (!marker)
                continue;
            rows.text(17, file_text(marker->name));
            rows.signed_word(18, marker->x);
            rows.signed_word(19, marker->z);
            rows.signed_word(20, marker->plane);
            rows.count(21, marker->tags);
            if (marker->tags)
                for (const auto& tag : *marker->tags)
                    rows.text(22, file_text(tag));
        }
}

} // namespace

namespace khaoz::worlddata::tiles::trace {

std::string replay_header(const khaoz::fp::FpScope& scope, std::uint32_t step, manifest_input input,
                          std::string_view expected) {
    manifest decoded;
    refusal_detail detail;
    const auto status = parse_manifest_header(scope, input, decoded, detail);
    manifest_frame rows;
    if (status == KHAOZ_OK) {
        REQUIRE(file_text(decoded.source_name) == input.source_name);
        add_header(rows, decoded);
        if (input.tag == manifest_input_tag::migrated_original) {
            rows.number(201, field_type::u8, std::optional(static_cast<std::uint8_t>(input.tag)));
            rows.text(202, input.utf8);
            rows.text(203, file_text(decoded.source_name));
        }
    } else {
        add_refusal(rows, status, detail);
    }
    row_reader reader(std::as_bytes(std::span(expected)));
    const auto want = read_frame(reader);
    reader.end();
    const auto bytes = rows.encode(step);
    const auto mismatch = first_difference(want, std::as_bytes(std::span(bytes)));
    if (mismatch) {
        const auto describe = [](const std::optional<field>& field) {
            return field ? std::to_string(field->id) + "/" + std::to_string(static_cast<unsigned>(field->type)) + "/" +
                               std::to_string(field->present) + "/" + field_bits(field->bytes)
                         : std::string("absent");
        };
        FAIL_CHECK("Manifest step ", step, " at ordinal ", mismatch->ordinal, " expected ",
                   describe(mismatch->expected), " got ", describe(mismatch->actual));
    }
    return bytes;
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

TEST_CASE("ManifestHeaderMatchesFrozenOriginalAndMigratedRows" * doctest::test_suite("tiles_manifest")) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto find = [](json::node object, std::string_view key) {
        return object.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope& scope, json::node root) {
        const auto common = find(root, "common");
        REQUIRE(common.kind() == json::value_kind::array);
        std::uint32_t next = 2001;
        constexpr std::array migrations{3001U, 3005U, 3006U};
        std::size_t migrated = 0;
        common.for_each_element([&](std::size_t, json::node entry) {
            const auto text = find(entry, "nativeInput");
            if (text.kind() == json::value_kind::missing)
                return;
            REQUIRE(text.kind() == json::value_kind::string);
            const auto sides = find(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            REQUIRE(sides.at(0).string() == "managed");
            REQUIRE(sides.at(1).string() == "native-header");
            const auto step_text = find(entry, "step").number_text();
            std::uint32_t step{};
            const auto result = std::from_chars(step_text.data(), step_text.data() + step_text.size(), step);
            REQUIRE(result.ec == std::errc{});
            const auto tag = find(entry, "opcode").number_text() == "4" ? manifest_input_tag::migrated_original
                                                                        : manifest_input_tag::original;
            if (tag == manifest_input_tag::original) {
                REQUIRE(step == next++);
            } else {
                REQUIRE(step == migrations.at(migrated));
                ++migrated;
            }
            const auto expected = unhex(find(entry, "expected").string());
            replay_header(scope, step, {tag, text.string(), "world.json"}, expected);
        });
        CHECK(next == 2043);
        CHECK(migrated == migrations.size());
    }));
}

TEST_CASE("OriginalRootUsesInvariantOrdinalCasingAcrossHostUnicodeVersions" * doctest::test_suite("tiles_manifest")) {
    const khaoz::fp::FpScope scope;
    manifest decoded;
    refusal_detail detail;
    const auto read = [&](std::string_view text) {
        return parse_manifest_header(scope, {manifest_input_tag::original, text, "world.json"}, decoded, detail);
    };
    constexpr std::string_view distinct = R"({"formatVersion":1,"id":"ok","\uA7CE":0,"\uA7CF":1})";
    constexpr std::string_view same = R"({"formatVersion":1,"id":"ok","\u1C89":0,"\u1C8A":1})";
    CHECK(read(distinct) == KHAOZ_OK);
    CHECK(read(same) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(detail.untyped == refusal_detail::untyped_failure::duplicate_root_key);
    CHECK_FALSE(detail.reason.has_value());
}

TEST_CASE("ManifestFileReaderRefusesTrustedLiveInput" * doctest::test_suite("tiles_manifest")) {
    const khaoz::fp::FpScope scope;
    manifest decoded;
    refusal_detail detail;
    const auto input =
        manifest_input{manifest_input_tag::trusted_live, R"({"formatVersion":1,"id":"live"})", "world.json"};
    CHECK(parse_manifest_header(scope, input, decoded, detail) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK_FALSE(detail.reason.has_value());
    CHECK(file_text(decoded.source_name).empty());
}

} // namespace
