#include "map_root_trace.hpp"
#include "worlddata/map/map_json.hpp"
#include "worlddata/map/map_tile_content.hpp"
#include "worlddata/map/numeric_ownership.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/typed_value.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <memory>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

std::vector<prefab_identity_placement> owners(const map_tile_lists& lists) {
    std::vector<prefab_identity_placement> result;
    if (lists.placements) {
        result.reserve(lists.placements->size());
        for (const auto& placement : *lists.placements) {
            if (placement)
                result.push_back({lists.view(placement->id).value_or(std::string_view{}), placement->numeric_id});
            else
                FAIL("ownership trace contains a null placement");
        }
    }
    return result;
}

std::int64_t integer(const json_value& value) {
    std::int64_t id = 0;
    REQUIRE(parse_integer(value.number(), id));
    return id;
}

numeric_ownership_result numbers(const map_root& root, std::span<prefab_identity_placement> placements,
                                 std::string_view options) {
    if (options == "-" || options == "indexed")
        return validate_numeric_ownership(root, placements);
    const auto input = json_value::document(options);
    const auto mark = member_named(input, "mark");
    REQUIRE(mark.has_value());
    const auto high_water = mark ? integer(*mark) : 0;
    const auto require_mark = member_named(input, "require");
    if (const auto changes = member_named(input, "placements"))
        changes->for_each_element([&](std::size_t index, const json_value& value) {
            REQUIRE(index < placements.size());
            placements[index].numeric_id = integer(value);
        });
    const auto* prefabs = root.prefabs();
    return validate_numeric_ownership(prefabs ? &prefabs->data() : nullptr, high_water, placements,
                                      !require_mark || require_mark->boolean());
}

std::string render_numbers(const numeric_ownership_result& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        return map_root_trace::refusal_row(*error);
    const auto& ownership = std::get<numeric_ownership>(result);
    auto text = std::to_string(ownership.maximum);
    if (ownership.findings) {
        const auto& findings = *ownership.findings;
        REQUIRE_FALSE(findings.all.empty());
        CHECK(map_root_trace::refusal_row(findings.first) == map_root_trace::refusal_row(findings.all.front()));
        for (const auto& finding : findings.all)
            text.append("!").append(map_root_trace::refusal_row(finding));
    }
    return text;
}

void compare_trace(const char* fixture) {
    std::ifstream file(fixture);
    REQUIRE(file.good());
    std::string row;
    std::size_t cases = 0;
    while (std::getline(file, row)) {
        if (!row.empty() && row.back() == '\r')
            row.pop_back();
        const std::string_view line(row);
        std::array<std::string_view, 5> cells{};
        std::size_t start = 0;
        for (std::size_t i = 0; i + 1 < cells.size(); ++i) {
            const auto end = line.find('\t', start);
            REQUIRE(end != std::string_view::npos);
            cells[i] = line.substr(start, end - start);
            start = end + 1;
        }
        cells.back() = line.substr(start);
        CAPTURE(cells[0]);
        const auto parsed = read_map_root(cells[1]);
        if (const auto* error = std::get_if<refusal>(&parsed))
            FAIL(map_root_trace::refusal_row(*error));
        const auto& root = *std::get<std::shared_ptr<const map_root>>(parsed);
        const auto lists = read_map_document_lists(root);
        if (const auto* error = std::get_if<refusal>(&lists))
            FAIL(map_root_trace::refusal_row(*error));
        auto placements = owners(std::get<map_tile_lists>(lists));
        constexpr std::array indexed{prefab_identity_record{"room", {"floor", 0, 0}}};
        const auto rows = cells[2] == "indexed" ? std::span<const prefab_identity_record>(indexed)
                                                : std::span<const prefab_identity_record>{};
        const auto identity = validate_prefab_identity(root, placements, rows);
        CHECK((identity ? map_root_trace::refusal_row(*identity) : "ok") == cells[3]);
        CHECK(render_numbers(numbers(root, placements, cells[2])) == cells[4]);
        ++cases;
    }
    CHECK(cases > 0);
}

} // namespace

TEST_CASE("prefab ownership and numeric findings match the managed registry" *
          doctest::test_suite("map_prefab_ownership")) {
    compare_trace("fixtures/map/prefab-ownership.tsv");
}

TEST_CASE("damaged prefab inventories preserve managed refusal and finding order" *
          doctest::test_suite("map_prefab_ownership_seeds")) {
    compare_trace("fixtures/map/prefab-ownership-seeds.tsv");
}
