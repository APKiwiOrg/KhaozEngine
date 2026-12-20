#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"

#include "abi/utf8.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/catalog_schema.hpp"

#include <cstdint>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {

std::string replay_schema(const khaoz::fp::FpScope& scope, std::uint32_t step, std::string input,
                          std::string_view expected) {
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
    return actual;
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::worlddata::tiles::trace;

TEST_CASE("CatalogSchemaMatchesFrozenRows" * doctest::test_suite("tiles_schema")) {
    replay_catalog_steps(catalog_phase::constraints, [](const khaoz::fp::FpScope& scope, std::uint32_t step,
                                                        std::string input, std::string_view expected) {
        if (step == 6116) {
            CHECK(input == "{\"$schema\":\"\xef\xbf\xbd\"}");
            CHECK_THROWS_AS(replay_schema(scope, step, unhex("7b2224736368656d61223a22ff227d"), expected),
                            std::invalid_argument);
        }
        replay_schema(scope, step, std::move(input), expected);
    });
}

} // namespace
