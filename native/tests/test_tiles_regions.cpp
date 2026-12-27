#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_region_draft.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/region_read.hpp"
#include "worlddata/tiles/region_rows.hpp"

#include <cstdint>
#include <fstream>
#include <iterator>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::worlddata::tiles::trace;

std::string refusal_frame(std::uint32_t step, const refusal_detail& r, khaoz_status status) {
    manifest_frame rows;
    add_refusal(rows, status, r);
    rows.number(112, field_type::u8, std::optional(static_cast<std::uint8_t>(r.cause)));
    rows.signed_word(150, r.rx);
    rows.signed_word(151, r.rz);
    rows.text(154, r.actual_hash);
    rows.text(155, r.expected_hash);
    rows.signed_word(156, r.actual_rx);
    rows.signed_word(157, r.actual_rz);
    rows.signed_word(158, r.actual_plane_count);
    rows.signed_word(159, r.expected_plane_count);
    rows.number(160, field_type::i64, r.object_id);
    rows.text(161, r.archetype_id);
    rows.text(162, r.marker_name);
    rows.signed_word(163, r.tile_x);
    rows.signed_word(164, r.tile_z);
    rows.signed_word(165, r.tile_plane);
    rows.signed_word(166, r.plane);
    rows.text(167, r.layer_name);
    rows.signed_word(168, r.actual_byte_count);
    rows.signed_word(169, r.expected_byte_count);
    return rows.encode(step);
}

} // namespace

namespace khaoz::worlddata::tiles::trace {

std::string replay_region(const khaoz::fp::FpScope& scope, std::uint32_t step, std::string input,
                          std::string_view expected) {
    row_reader reader(std::as_bytes(std::span(expected)));
    const auto wanted = read_frame(reader);
    reader.end();
    REQUIRE(wanted.step == step);
    row_reader data(std::as_bytes(std::span(input)));
    const auto header = data.block();
    const auto bytes = std::string_view(input).substr(sizeof(std::uint32_t) + header.size());
    manifest index;
    refusal_detail refusal;
    const manifest_input file{manifest_input_tag::original, std::string_view(input).substr(4, header.size()),
                              "world.json"};
    REQUIRE(parse_manifest(scope, file, index, refusal) == KHAOZ_OK);
    REQUIRE(index.known.size() == 1);
    const auto& [rx, rz] = index.known.begin()->first;
    const auto* entry = index.find_region(rx, rz);
    REQUIRE(entry != nullptr);
    region_block region;
    const auto source = "regions/r_" + std::to_string(rx) + "_" + std::to_string(rz) + ".json";
    const region_input raw{bytes, source, {rx, rz}};
    if (step == 5002 || step == 5003) {
        const region_input mismatched{bytes, source, {0, 0}};
        CHECK(parse_region(scope, mismatched, *entry, index.plane_count, region, refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK_FALSE(refusal.reason.has_value());
        CHECK_FALSE(refusal.actual_hash.has_value());
        CHECK_FALSE(refusal.field.has_value());
        CHECK(region.planes.empty());
    }
    const auto status = parse_region(scope, raw, *entry, index.plane_count, region, refusal);
    if (step == 5001) {
        REQUIRE(status == KHAOZ_OK);
        REQUIRE(region.planes.size() == 3);
        const auto& p = region.planes.front();
        CHECK(required_row(p.heights).at(0) == -32768);
        CHECK(required_row(p.underlay).at(4095) == 32768);
        CHECK_FALSE(region.planes[1].heights.has_value());
        CHECK(required_row(region.planes[2].heights).at(0) == 0);
    }
    if (step == 5002)
        CHECK(refusal.reason.value_or(KHAOZ_TILES_REASON_REGION_MISSING) == KHAOZ_TILES_REASON_REGION_HASH_MISMATCH);
    if (step == 5003)
        CHECK(refusal.reason.value_or(KHAOZ_TILES_REASON_REGION_MISSING) == KHAOZ_TILES_REASON_REGION_JSON_MALFORMED);
    input.clear();
    index = {};
    std::string actual;
    if (status == KHAOZ_OK) {
        CHECK_FALSE(refusal.reason.has_value());
        write_little(actual, step);
        auto rows = encode_region_rows(region);
        actual += rows;
        region_block detached;
        std::uint64_t revision = 1;
        REQUIRE(decode_region_rows(rows, detached, revision));
        CHECK(revision == 0);
        rows.pop_back();
        CHECK_FALSE(decode_region_rows(rows, detached, revision));
        rows.clear();
        CHECK(encode_region_rows(detached) == expected.substr(sizeof(step)));
    } else {
        CHECK(region.planes.empty());
        CHECK(object_count(region) == 0);
        CHECK(marker_count(region) == 0);
        actual = refusal_frame(step, refusal, status);
    }
    if (const auto diff = first_difference(wanted, std::as_bytes(std::span(actual)))) {
        const auto describe = [](const std::optional<field>& value) {
            return value ? std::to_string(value->id) + "/" + field_bits(value->bytes) : std::string("absent");
        };
        FAIL_CHECK("Region step ", step, " ordinal ", diff->ordinal, " expected ", describe(diff->expected), " got ",
                   describe(diff->actual));
    }
    return actual;
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

TEST_CASE("RawRegionMatchesFrozenRows" * doctest::test_suite("tiles_regions")) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto get = [](json::node object, std::string_view key) {
        return object.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope& scope, json::node root) {
        std::uint32_t next = 5001;
        get(root, "common").for_each_element([&](std::size_t, json::node entry) {
            if (get(entry, "opcode").number_text() != "6")
                return;
            const auto step = next++;
            CAPTURE(step);
            REQUIRE(get(entry, "step").number_text() == std::to_string(step));
            const auto sides = get(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            REQUIRE(sides.at(0).string() == "managed");
            REQUIRE(sides.at(1).string() == "native-region");
            replay_region(scope, step, unhex(get(entry, "input").string()), unhex(get(entry, "expected").string()));
        });
        CHECK(next == 5106);
    }));
}

TEST_CASE("RegionRevisionAndPartialCoverageSurviveReadback" * doctest::test_suite("tiles_regions")) {
    document doc;
    constexpr block_key key{1, 2, -1, 0, 0};
    khaoz::test::region_draft draft;
    draft.coord = {-1, 0};
    auto& plane = draft.planes.emplace_back();
    plane.coverage = 1;
    plane.overlay.emplace(1, 42);
    draft.markers_covered = false;
    draft.markers.emplace_back(manifest_marker{std::string("hidden"), 0, 0, 0, std::nullopt});
    auto& obj = draft.objects.emplace_back();
    obj.rotation = -9;
    const std::u16string raw_text(1, static_cast<char16_t>(0xd800U));
    obj.archetype_id = raw_text;
    doc.draft<region_block>(key, change_cause::edit) = khaoz::test::store_region(std::move(draft));
    const auto first = doc.publish();
    doc.draft<region_block>({1, 2, 0, 0, 0}, change_cause::edit);
    const auto second = doc.publish();
    const auto* held = dynamic_cast<const region_block*>(second->find(key));
    REQUIRE(held != nullptr);
    auto rows = encode_region_rows(*held);
    region_block decoded;
    std::uint64_t revision = 0;
    REQUIRE(decode_region_rows(rows, decoded, revision));
    CHECK(revision == first->generation());
    CHECK(revision != second->generation());
    REQUIRE(decoded.generation() == 0);
    REQUIRE(decoded.planes.size() == 1);
    CHECK(decoded.planes[0].coverage == 1);
    CHECK_FALSE(decoded.planes[0].heights.has_value());
    CHECK_FALSE(decoded.planes[0].overlay.has_value());
    CHECK_FALSE(decoded.markers_covered);
    CHECK(marker_count(decoded) == 0);
    const auto object = object_in(decoded, 0);
    CHECK((object && borrowed(object).rotation == -9));
    CHECK((object && same_text(borrowed(object).archetype_id, text_ref(manifest_text(raw_text)))));
    decoded.planes[0].coverage = 64;
    CHECK_THROWS_AS(static_cast<void>(encode_region_rows(decoded)), invalid_manifest_row);
}

} // namespace
