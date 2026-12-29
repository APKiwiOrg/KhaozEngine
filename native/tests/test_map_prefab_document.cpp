#include "map_root_trace.hpp"
#include "worlddata/map/map_json.hpp"
#include "worlddata/map/prefab_document_rules.hpp"
#include "worlddata/map/prefab_set.hpp"

#include <doctest/doctest.h>

#include <fstream>
#include <ostream>
#include <string>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

std::string describe(const std::optional<prefab_child_refusal>& result) {
    if (!result)
        return "ok";
    if (const auto* single = std::get_if<refusal>(&*result))
        return map_root_trace::refusal_row(*single);
    const auto& findings = std::get<findings_refusal>(*result);
    REQUIRE_FALSE(findings.all.empty());
    CHECK(map_root_trace::refusal_row(findings.first) == map_root_trace::refusal_row(findings.all.front()));
    std::string row;
    for (const auto& finding : findings.all) {
        if (!row.empty())
            row.push_back('!');
        row += map_root_trace::refusal_row(finding);
    }
    return row;
}

void compare_structure(bool seeded) {
    std::ifstream input("fixtures/map/prefab-document.tsv");
    REQUIRE(input.good());
    std::string line;
    std::size_t rows = 0;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto begin = line.find('\t');
        const auto end = line.rfind('\t');
        REQUIRE(begin < end);
        if (std::string_view(line).starts_with("seed-") != seeded)
            continue;
        CAPTURE(line.substr(0, begin));
        const std::string_view input_row(line);
        const bool tiled = input_row.substr(0, begin) == "tiled-prism-missing-storey";
        const auto whole_end = tiled ? input_row.find('\t', begin + 1) : end;
        REQUIRE(whole_end != std::string_view::npos);
        const auto result = read_map_root(input_row.substr(begin + 1, whole_end - begin - 1));
        if (const auto* error = std::get_if<refusal>(&result))
            FAIL(map_root_trace::refusal_row(*error));
        const auto& root = *std::get<std::shared_ptr<const map_root>>(result);
        constexpr std::string_view canonical = "canonical-";
        if (input_row.starts_with(canonical)) {
            std::int64_t limit = 0;
            REQUIRE(parse_integer(input_row.substr(canonical.size(), begin - canonical.size()), limit));
            const auto* set = root.prefabs();
            REQUIRE(set != nullptr);
            try {
                if (set != nullptr)
                    set->check_copy_size(limit);
                CHECK(input_row.substr(end + 1) == "ok");
            } catch (const refusal_error& error) {
                CHECK(map_root_trace::refusal_row(error.detail) == input_row.substr(end + 1));
            }
        } else if (tiled) {
            std::vector<effective_authored_patch> patches;
            for (const auto& patch : root.patches())
                patches.push_back({&patch, {}});
            const auto manifest =
                read_map_root(input_row.substr(whole_end + 1, end - whole_end - 1), {root_form::manifest, {}});
            REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(manifest));
            const auto& document = *std::get<std::shared_ptr<const map_root>>(manifest);
            CHECK(describe(validate_prefab_document(document, {.patches = std::span{patches}})) ==
                  input_row.substr(end + 1));
        } else {
            CHECK(describe(validate_prefab_document(root)) == input_row.substr(end + 1));
        }
        ++rows;
    }
    CHECK(rows > 0);
}

} // namespace

TEST_CASE("authored prefab structural checks match the managed document" * doctest::test_suite("map_prefab_document")) {
    compare_structure(false);
}

TEST_CASE("damaged authored instances preserve the first managed refusal" *
          doctest::test_suite("map_prefab_document_seeds")) {
    compare_structure(true);
}
