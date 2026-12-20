#include "tiles_manifest_frame.hpp"

#include "abi/utf8.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/catalog_schema.hpp"

#include <cstdint>
#include <fstream>
#include <iterator>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::worlddata::tiles::trace;

std::string schema_frame(std::uint32_t step, const schema_report& report, khaoz_status status) {
    manifest_frame rows;
    const auto& refusal = report.refusal;
    rows.number(101, field_type::u32, std::optional(status));
    rows.number(102, field_type::u32,
                refusal.reason ? std::optional(static_cast<std::uint32_t>(*refusal.reason)) : std::nullopt);
    rows.text(103, refusal.source_name);
    rows.text(104, refusal.field);
    if (refusal.untyped != refusal_detail::untyped_failure::none)
        rows.number(111, field_type::u8, std::optional(static_cast<std::uint8_t>(refusal.untyped)));
    rows.number(112, field_type::u8, std::optional(static_cast<std::uint8_t>(refusal.cause)));
    const auto count = [&](std::uint32_t id, std::size_t size) {
        const bool mismatch = refusal.reason == KHAOZ_TILES_REASON_CATALOG_SCHEMA_MISMATCH;
        rows.number(id, field_type::u32, mismatch ? std::optional(static_cast<std::uint32_t>(size)) : std::nullopt);
    };
    count(170, report.fields.size());
    for (const auto& path : report.fields)
        rows.text(171, path);
    count(172, report.findings.size());
    for (const auto& finding : report.findings) {
        rows.text(173, finding.instance_location);
        rows.text(174, finding.keyword);
        rows.text(175, finding.property_name);
    }
    return rows.encode(step);
}

void replay_schema(const khaoz::fp::FpScope& scope, std::uint32_t step, std::string input, std::string_view expected) {
    if (!khaoz::abi::valid_utf8(input))
        throw std::invalid_argument("A catalog schema fixture must contain strict UTF-8.");
    row_reader reader(std::as_bytes(std::span(expected)));
    const auto wanted = read_frame(reader);
    reader.end();
    REQUIRE(wanted.step == step);
    schema_report report;
    const auto status = validate_catalog_schema(scope, std::as_bytes(std::span(input)), {"catalog.json"}, report);
    input.clear();
    if (step == 6001) {
        CHECK(status == KHAOZ_OK);
        CHECK(report.findings.empty());
    }
    if (step == 6002) {
        CHECK(report.fields == std::vector<std::string>{"/materials/0/kind"});
        REQUIRE(report.findings.size() == 2);
        CHECK(report.findings[0].keyword == "type");
        CHECK(report.findings[1].keyword == "enum");
    }
    const auto actual = schema_frame(step, report, status);
    if (const auto diff = first_difference(wanted, std::as_bytes(std::span(actual)))) {
        const auto describe = [](const std::optional<field>& value) {
            return value ? std::to_string(value->id) + "/" + field_bits(value->bytes) : std::string("absent");
        };
        FAIL_CHECK("Schema step ", step, " ordinal ", diff->ordinal, " expected ", describe(diff->expected), " got ",
                   describe(diff->actual));
    }
}

TEST_CASE("CatalogSchemaMatchesFrozenRows" * doctest::test_suite("tiles_schema")) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto get = [](json::node object, std::string_view key) {
        return object.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope& scope, json::node root) {
        std::uint32_t next = 6001;
        get(root, "pending").for_each_element([&](std::size_t, json::node entry) {
            if (get(entry, "opcode").number_text() != "7")
                return;
            const auto step = next++;
            CAPTURE(step);
            REQUIRE(get(entry, "step").number_text() == std::to_string(step));
            const auto sides = get(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            sides.for_each_element([](std::size_t index, json::node side) {
                REQUIRE(side.string() == (index == 0 ? "managed" : "native-schema"));
            });
            auto input = unhex(get(entry, "input").string());
            const auto expected = unhex(get(entry, "expected").string());
            if (step == 6116) {
                CHECK(input == "{\"$schema\":\"\xef\xbf\xbd\"}");
                CHECK_THROWS_AS(replay_schema(scope, step, unhex("7b2224736368656d61223a22ff227d"), expected),
                                std::invalid_argument);
            }
            replay_schema(scope, step, std::move(input), expected);
        });
        CHECK(next == 6128);
    }));
}

} // namespace
