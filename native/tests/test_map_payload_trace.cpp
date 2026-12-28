#include "worlddata/map/prefab_asset.hpp"
#include "worlddata/map/support_payload.hpp"
#include "worlddata/map/typed_payload.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>
#include <type_traits>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

std::vector<std::string_view> split(std::string_view row, char separator) {
    std::vector<std::string_view> fields;
    for (auto end = row.find(separator); end != std::string_view::npos; end = row.find(separator)) {
        fields.push_back(row.substr(0, end));
        row.remove_prefix(end + 1);
    }
    fields.push_back(row);
    return fields;
}

std::string binary(std::string_view hex) {
    REQUIRE(hex.size() % 2 == 0);
    std::string result(hex.size() / 2, '\0');
    for (std::size_t i = 0; i < result.size(); ++i) {
        unsigned int value{};
        const auto* begin = hex.data() + 2 * i;
        const auto parsed = std::from_chars(begin, begin + 2, value, 16);
        REQUIRE(parsed.ec == std::errc{});
        REQUIRE(parsed.ptr == begin + 2);
        result[i] = static_cast<char>(value);
    }
    return result;
}

std::string patch_text(const refusal_key& key) {
    return std::string(key.surface_id.view())
        .append(",")
        .append(std::to_string(key.slot_x))
        .append(",")
        .append(std::to_string(key.slot_z));
}

void fields_match(const refusal& error, const std::vector<std::string_view>& expected) {
    REQUIRE(expected.size() == 36);
    CHECK(std::to_string(static_cast<std::uint16_t>(error.reason)) == expected[1]);

    const auto text = [&](std::size_t at, refusal_field field, refusal_text actual) {
        CAPTURE(at);
        CHECK((error.has(field) ? actual.view() : "-") == expected[at]);
    };
    const auto integer = [&](std::size_t at, refusal_field field, std::int64_t actual) {
        CAPTURE(at);
        CHECK((error.has(field) ? std::to_string(actual) : "-") == expected[at]);
    };
    text(2, refusal_field::field_path, error.field_path());
    text(3, refusal_field::resource_id, error.resource_id());
    text(4, refusal_field::expected_schema, error.expected_schema());
    text(5, refusal_field::entity_id, error.entity_id());
    text(6, refusal_field::budget, error.budget());
    integer(7, refusal_field::limit, error.limit());
    integer(8, refusal_field::actual_byte_count, error.actual_byte_count());
    text(9, refusal_field::operation, error.operation());
    text(10, refusal_field::child_key_kind, error.child_key_kind());
    text(11, refusal_field::child_key, error.child_key());
    text(12, refusal_field::child_kind, error.child_kind());
    text(13, refusal_field::subject_kind, error.subject_kind());
    text(14, refusal_field::record_id, error.record_id());
    text(15, refusal_field::surface_id, error.surface_id());
    integer(16, refusal_field::index, error.index());
    integer(17, refusal_field::actual_version, error.actual_version());
    integer(18, refusal_field::actual_integer, error.actual_integer());
    text(19, refusal_field::enum_type, error.enum_type());
    text(20, refusal_field::actual_text, error.actual_text());
    CHECK((error.has(refusal_field::patch) ? patch_text(error.patch()) : "-") == expected[21]);
    CHECK((error.has(refusal_field::expected_patch) ? patch_text(error.expected_patch()) : "-") == expected[22]);
    integer(23, refusal_field::width, error.width());
    integer(24, refusal_field::depth, error.depth());
    integer(25, refusal_field::actual_count, error.actual_count());
    if (expected[2] == "-") {
        integer(26, refusal_field::line_number, error.line_number());
        integer(27, refusal_field::byte_position_in_line, error.byte_position_in_line());
    }
    const auto number = [&](std::size_t at, refusal_field field, double actual) {
        CAPTURE(at);
        if (!error.has(field)) {
            CHECK(expected[at] == "-");
            return;
        }
        std::uint64_t bits{};
        const auto parsed = std::from_chars(expected[at].data(), expected[at].data() + expected[at].size(), bits, 16);
        REQUIRE(parsed.ec == std::errc{});
        CHECK(std::bit_cast<std::uint64_t>(actual) == bits);
    };
    number(28, refusal_field::actual_number, error.actual_number());
    number(29, refusal_field::minimum_number, error.minimum_number());
    std::string versions;
    for (std::size_t i = 0; i < error.supported_versions().size(); ++i) {
        if (i != 0)
            versions.push_back(',');
        versions.append(std::to_string(error.supported_versions()[i]));
    }
    CHECK((error.has(refusal_field::supported_versions) ? versions : "-") == expected[30]);
    text(31, refusal_field::reference_path, error.reference_path());
    integer(32, refusal_field::reference_scope, error.reference_scope());
    text(33, refusal_field::expected_child_kind, error.expected_child_kind());
    integer(34, refusal_field::expected_count, error.expected_count());
    CHECK((error.has(refusal_field::actual_anchor) ? patch_text(error.actual_anchor()) : "-") == expected[35]);
}

template <typename Record>
void answer_matches(const payload_result<Record>& result, const std::vector<std::string_view>& expected) {
    if (expected[0] == "ok") {
        const auto* typed = std::get_if<std::unique_ptr<const payload_file<Record>>>(&result);
        if (const auto* error = std::get_if<refusal>(&result)) {
            CAPTURE(static_cast<std::uint16_t>(error->reason));
            CAPTURE(error->field_path().view());
            FAIL_CHECK("the reader refused an accepted payload");
            return;
        }
        REQUIRE(typed != nullptr);
        if constexpr (std::is_same_v<Record, prefab_asset>)
            CHECK((*typed)->data().versioned_id == expected[1]);
        const auto canonical = binary(expected[2]);
        CHECK((*typed)->canonical() == canonical);
    } else if (expected[0] == "opaque") {
        CHECK(std::holds_alternative<opaque_payload>(result));
    } else {
        const auto* error = std::get_if<refusal>(&result);
        CHECK(error != nullptr);
        if (error != nullptr)
            fields_match(*error, expected);
    }
}

void check_rows(std::string_view wanted) {
    std::ifstream fixture("fixtures/map/payload-cases.tsv");
    REQUIRE(fixture.is_open());
    std::size_t count = 0;
    for (std::string text; std::getline(fixture, text);) {
        const auto fields = split(text, '\t');
        REQUIRE(fields.size() == 8);
        const auto [group, kind, name, id, mode, maximum, encoded, answer] =
            std::array{fields[0], fields[1], fields[2], fields[3], fields[4], fields[5], fields[6], fields[7]};
        if (group != wanted)
            continue;
        CAPTURE(group);
        CAPTURE(kind);
        CAPTURE(name);
        const auto bytes = binary(encoded);
        const auto expected = split(answer, '|');
        auto limits = prefab_wire::limits{};
        if (maximum != "-")
            REQUIRE(parse_integer(maximum, limits.payload_bytes));
        const auto claim = mode == "detect" ? payload_claim::detect : payload_claim::require;
        if (kind == "Prefab")
            answer_matches(read_prefab_asset({bytes, id}, limits), expected);
        else if (kind == "Light")
            answer_matches(read_light_payload({bytes, id}, claim, limits), expected);
        else {
            REQUIRE(kind == "Support");
            answer_matches(read_support_payload({bytes, id}, claim, limits), expected);
        }
        ++count;
    }
    CHECK(count > 0);
}

} // namespace

TEST_CASE("directed prefab and leaf envelopes match the managed reader" * doctest::test_suite("map_payloads")) {
    check_rows("directed");
}

TEST_CASE("seeded prefab and leaf envelopes match the managed reader" * doctest::test_suite("map_payload_seeds")) {
    check_rows("seeds");
}
