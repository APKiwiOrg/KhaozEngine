#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/map_tile_content.hpp"
#include "worlddata/map/prefab_child_codec.hpp"
#include "worlddata/map/prefab_inventory_count.hpp"
#include "worlddata/map/verified_assets.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace map_prefab_inventory_trace;

std::int64_t number(std::string_view input) {
    std::int64_t value = 0;
    REQUIRE(parse_integer(input, value));
    return value;
}

std::string refusal_text_row(const refusal& error) {
    using enum refusal_field;
    const auto str = [&](refusal_field field, const refusal_text& value) {
        return error.has(field) ? value.view() : "-";
    };
    const auto num = [&](refusal_field field, std::int64_t value) {
        return error.has(field) ? std::to_string(value) : std::string("-");
    };
    std::string output = "E";
    const std::array values{std::to_string(static_cast<std::uint16_t>(error.reason)),
                            std::string(str(operation, error.operation())),
                            std::string(str(budget, error.budget())),
                            num(actual_count, error.actual_count()),
                            num(actual_byte_count, error.actual_byte_count()),
                            num(limit, error.limit()),
                            std::string(str(asset_id, error.asset_id())),
                            std::string(str(resource_id, error.resource_id())),
                            std::string(str(subject_kind, error.subject_kind())),
                            num(expected_resource_kind, error.expected_resource_kind()),
                            std::string(str(expected_schema, error.expected_schema())),
                            std::string(str(field_path, error.field_path())),
                            std::string(str(document_id, error.document_id()))};
    for (const auto& value : values)
        output.append("|").append(value);
    return output;
}

std::string render(const prefab_inventory_number& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        return refusal_text_row(*error);
    return std::to_string(std::get<std::int64_t>(result));
}

std::string render(const prefab_inventory_result& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        return refusal_text_row(*error);
    const auto& count = std::get<prefab_expansion_work>(result);
    std::string output;
    for (const auto& field : inventory::budget_fields) {
        if (!output.empty())
            output.push_back(',');
        output += std::to_string(count.*field.value);
    }
    return output;
}

void compare_count(const std::array<std::string_view, 5>& row) {
    const auto parsed = read_map_root(row[2]);
    if (const auto* error = std::get_if<refusal>(&parsed))
        FAIL(refusal_text_row(*error));
    const auto& root = *std::get<std::shared_ptr<const map_root>>(parsed);
    const auto verified = verify_assets(source(root, row[1]));
    if (row[0] == "malformed-support-before-malformed-light") {
        const auto* error = std::get_if<refusal>(&verified);
        REQUIRE(error != nullptr);
        CHECK(refusal_text_row(*error) == row[4]);
        return;
    }
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto& assets = std::get<std::shared_ptr<const verified_assets>>(verified);
    const auto lists_result = read_map_document_lists(root);
    REQUIRE(std::holds_alternative<map_tile_lists>(lists_result));
    const auto& lists = std::get<map_tile_lists>(lists_result);
    std::vector<prefab_inventory_placement> placements;
    if (lists.placements) {
        for (const auto& placement : *lists.placements) {
            REQUIRE(placement.has_value());
            if (placement)
                placements.push_back({lists.view(placement->id).value_or(std::string_view{}),
                                      lists.view(placement->asset_id).value_or(std::string_view{}),
                                      placement->support_binding.has_value()});
        }
    }
    prefab_expansion_limits limits;
    constexpr auto size = inventory::budget_fields.size();
    const auto limits_text = columns<size>(row[3], ',');
    for (std::size_t index = 0; index < size; ++index)
        limits.maximum.*inventory::budget_fields[index].value = number(limits_text[index]);
    CHECK(render(count_prefab_inventory({root, *assets, placements}, limits)) == row[4]);

    if (row[0] == "scene-river") {
        for (const auto& field : inventory::budget_fields) {
            auto negative = limits;
            negative.maximum.*field.value = -1;
            const auto refused = count_prefab_inventory({root, *assets, placements}, negative);
            REQUIRE(std::holds_alternative<refusal>(refused));
            const auto& error = std::get<refusal>(refused);
            CHECK(error.reason == refusal_reason::authored_value_mismatch);
            CHECK(error.budget().view() == field.name);
            CHECK(error.actual_count() == -1);
        }
    }
}

void compare_inventories(const char* path) {
    std::ifstream input(path);
    REQUIRE(input.good());
    std::string line;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto row = columns<5>(line, '\t');
        CAPTURE(row[0]);
        if (row[0] == "product") {
            const auto args = columns<3>(row[2], ',');
            CHECK(render(add_prefab_inventory_product(number(args[0]), number(args[1]), number(args[2]))) == row[4]);
        } else {
            compare_count(row);
        }
    }
}

} // namespace

TEST_CASE("prefab preflight checkpoints and totals match the managed inventory" *
          doctest::test_suite("map_prefab_inventory")) {
    compare_inventories("fixtures/map/prefab-inventory.tsv");
}

TEST_CASE("repeated prefabs and mutated instances preserve managed first failures" *
          doctest::test_suite("map_prefab_inventory_seeds")) {
    compare_inventories("fixtures/map/prefab-inventory-seeds.tsv");
}

TEST_CASE("prefab child sizes match canonical output across child kinds" *
          doctest::test_suite("map_prefab_inventory")) {
    std::ifstream input("fixtures/map/prefab-inventory-child.tsv");
    REQUIRE(input.good());
    const khaoz::fp::FpScope scope;
    std::string line;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto row = columns<3>(line, '\t');
        CAPTURE(row[0]);
        prefab_wire::texts strings;
        prefab_wire::dto_reading reading{scope, strings};
        const auto json = json_value::document(row[1]);
        prefab_wire::preflight(json);
        prefab_wire::converter<prefab_child>::require(json, "$");
        const auto child = prefab_wire::converter<prefab_child>::read(reading, json, "$");
        CHECK(render(measure_prefab_child(child)) == row[2]);
    }
}
