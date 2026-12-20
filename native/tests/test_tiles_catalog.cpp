#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/manifest.hpp"

#include <cstdint>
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

std::string catalog_failure(std::uint32_t step, const refusal_detail& r, khaoz_status status) {
    if (!r.reason || r.reason == KHAOZ_TILES_REASON_CATALOG_SCHEMA_MISMATCH ||
        r.reason == KHAOZ_TILES_REASON_CATALOG_JSON_MALFORMED)
        return schema_frame(step, {r, r.schema_fields, r.schema_findings}, status);
    manifest_frame rows;
    rows.number(101, field_type::u32, std::optional(status));
    rows.number(102, field_type::u32, std::optional(static_cast<std::uint32_t>(*r.reason)));
    rows.text(103, r.source_name);
    rows.text(104, r.field);
    rows.number(112, field_type::u8, std::optional(static_cast<std::uint8_t>(r.cause)));
    rows.text(176, r.first_source_name);
    rows.number(177, field_type::u16, r.material_id);
    rows.text(178, r.material_name);
    rows.text(179, r.archetype_id);
    rows.signed_word(180, r.collision_kind);
    rows.signed_word(181, r.surface_index);
    rows.signed_word(182, r.collision_box_index);
    rows.number(183, field_type::f32, r.value);
    rows.text(184, r.min_field);
    rows.text(185, r.max_field);
    rows.number(186, field_type::f32, r.minimum);
    rows.number(187, field_type::f32, r.maximum);
    rows.number(188, field_type::u16, r.companion_material_id);
    rows.text(189, r.companion_material_name);
    rows.number(190, field_type::f32, r.from_degrees);
    rows.number(191, field_type::f32, r.to_degrees);
    rows.number(192, field_type::boolean, r.from_is_default);
    rows.number(193, field_type::boolean, r.to_is_default);
    return rows.encode(step);
}

} // namespace

namespace khaoz::worlddata::tiles::trace {

std::string replay_catalog(const khaoz::fp::FpScope& scope, std::uint32_t step, std::string input,
                           std::string_view expected) {
    row_reader reader(std::as_bytes(std::span(expected)));
    const auto wanted = read_frame(reader);
    reader.end();
    REQUIRE(wanted.step == step);
    row_reader payload(std::as_bytes(std::span(input)));
    const auto length = payload.word();
    REQUIRE(input.size() >= 5);
    REQUIRE(length <= input.size() - 5);
    const bool file = input[4] != 0;
    catalog_block merged;
    refusal_detail refusal;
    const auto append = [&](const catalog_source& input_source) {
        REQUIRE(khaoz::abi::valid_utf8(input_source.text));
        catalog_block source;
        const auto status = parse_catalog(scope, input_source, source, refusal);
        return status == KHAOZ_OK ? merge_source(merged, source, refusal) : status;
    };
    if (length != 0)
        REQUIRE(append({std::string_view(input).substr(5, length), "catalog-a.json", file}) == KHAOZ_OK);
    const auto before = encode_catalog_rows(merged);
    const auto status = append({std::string_view(input).substr(5 + length), "catalog-b.json", file});
    input.clear();
    if (step == 6201) {
        REQUIRE(status == KHAOZ_OK);
        REQUIRE(merged.rows().materials.size() == 3);
        CHECK(merged.rows().materials[0].key == 9);
        CHECK(merged.rows().materials[2].key == 1);
        CHECK(merged.rows().archetype_index.size() == 4);
    }
    if (step == 6202) {
        CHECK(refusal.reason == KHAOZ_TILES_REASON_CATALOG_MATERIAL_DUPLICATE);
        CHECK(refusal.first_source_name == "catalog-a.json");
        CHECK_FALSE(merged.rows().material_index.contains(4));
    }
    if (step == 6203)
        CHECK(refusal.reason == KHAOZ_TILES_REASON_STEEP_COMPANION_MISSING);
    if (step == 6206)
        CHECK(refusal.reason == KHAOZ_TILES_REASON_STEEP_COSINES_COLLAPSED);
    if (step == 6208)
        CHECK(refusal.field == "$.materials[0].texture");
    std::string actual;
    if (status == KHAOZ_OK) {
        write_little(actual, step);
        actual += encode_catalog_rows(merged);
    } else {
        CHECK(encode_catalog_rows(merged) == before);
        actual = catalog_failure(step, refusal, status);
    }
    if (const auto diff = first_difference(wanted, std::as_bytes(std::span(actual)))) {
        const auto describe = [](const std::optional<field>& value) {
            return value ? std::to_string(value->id) + "/" + field_bits(value->bytes) : std::string("absent");
        };
        FAIL_CHECK("Catalog step ", step, " ordinal ", diff->ordinal, " expected ", describe(diff->expected), " got ",
                   describe(diff->actual));
    } else if (status == KHAOZ_OK) {
        catalog_block decoded;
        REQUIRE(decode_catalog_rows(expected.substr(4), decoded));
        CHECK(encode_catalog_rows(decoded) == expected.substr(4));
        CHECK_FALSE(decode_catalog_rows(expected.substr(4, expected.size() - 5), decoded));
    }
    return actual;
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

TEST_CASE("CatalogSourcesMatchFrozenRows" * doctest::test_suite("tiles_catalog")) {
    replay_catalog_steps(catalog_phase::typed, replay_catalog);
}

TEST_CASE("EffectiveCatalogRowsPreserveEditedIdsAndNestedAbsence" * doctest::test_suite("tiles_catalog")) {
    catalog_data edited;
    auto& a = edited.archetypes.emplace_back();
    a.key = std::u16string{0xd800};
    a.id = std::string("edited");
    a.collision = static_cast<collision_kind>(-257);
    a.walk_surfaces.emplace().emplace_back();
    a.collision_boxes.emplace();
    auto& m = edited.materials.emplace_back();
    m.key = 2;
    m.id = 9;
    m.kind = static_cast<material_kind>(65537);
    m.tiling = static_cast<anti_tiling>(-511);
    catalog_block copy;
    const auto bytes = encode_catalog_rows(edited);
    REQUIRE(decode_catalog_rows(bytes, copy));
    CHECK(copy.rows().material_index.contains(2));
    CHECK(copy.rows().materials[0].id == 9);
    CHECK(static_cast<std::int32_t>(copy.rows().materials[0].kind) == 65537);
    CHECK(static_cast<std::int32_t>(copy.rows().materials[0].tiling) == -511);
    REQUIRE(copy.rows().archetypes.size() == 1);
    const auto& decoded = copy.rows().archetypes.front();
    CHECK(static_cast<std::int32_t>(decoded.collision) == -257);
    CHECK(copy.rows().archetype_index.contains(std::u16string{0xd800}));
    CHECK(file_text(decoded.id) == "edited");
    REQUIRE(decoded.walk_surfaces.has_value());
    const auto& surfaces = required_row(decoded.walk_surfaces);
    REQUIRE(surfaces.size() == 1);
    CHECK_FALSE(surfaces.front().has_value());
    REQUIRE(decoded.collision_boxes.has_value());
    CHECK(required_row(decoded.collision_boxes).empty());
    CHECK(encode_catalog_rows(copy) == bytes);
    refusal_detail refusal;
    catalog_block target;
    CHECK(merge_source(target, copy, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
}

} // namespace
