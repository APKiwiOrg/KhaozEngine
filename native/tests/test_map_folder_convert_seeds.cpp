#include "map_folder_checks.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_writing.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <map>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

std::string add_rows(std::string_view source, const canonical_object& additions) {
    const canonical_object document(source);
    std::string result("{");
    for (const auto& member : document.members()) {
        if (result.size() > 1)
            result.append(",");
        result.append("\"").append(member.name).append("\":");
        if (const auto added = additions.find(member.name)) {
            result.append(member.value.substr(0, member.value.size() - 1));
            if (member.value != "[]" && *added != "[]")
                result.append(",");
            result.append(added->substr(1));
        } else {
            result.append(member.value);
        }
    }
    return result.append("}");
}

std::string replace_plant_rows(std::string source, const canonical_object& replacements) {
    for (const auto& member : replacements.members()) {
        const canonical_object root(source);
        const canonical_object foliage(root.at("foliage"));
        const auto layers = canonical_items(foliage.at("layers"));
        REQUIRE_FALSE(layers.empty());
        const canonical_object bank(layers.front());
        REQUIRE(bank.at("id") == R"("bank")");
        const auto field_name = std::string("\"").append(member.name).append("\":");
        const auto original = std::string(field_name).append(bank.at(member.name));
        const auto replacement = std::string(field_name).append(member.value);
        source = changed(source, {original, replacement});
    }
    return source;
}

void check_seed(std::string_view input, std::map<std::string_view, std::string_view>& expected) {
    const auto fields = split(input, '\t');
    REQUIRE(fields.size() == 3);
    const auto base = fields[0], seed = fields[1];
    CAPTURE(base);
    CAPTURE(seed);
    const auto source = std::filesystem::path("fixtures/map/maps") / base;
    const auto whole = canonical_line(read_bytes(source / "whole.json"));
    const auto tiled = canonical_line(read_bytes(source / "tiled/map.json"));
    const auto ordered = changed(whole, {value_of(whole, "surfaces"), value_of(tiled, "surfaces")});
    const canonical_object additions(fields[2]);
    auto rebuilt = add_rows(ordered, additions);
    if (base == "yard" && seed == "28") {
        rebuilt = changed(rebuilt, {R"("numericId":"117")", R"("numericId":"8796093022209")"});
        rebuilt =
            changed(rebuilt, {R"("numericIdHighWaterMark":"117")", R"("numericIdHighWaterMark":"8796093022209")"});
    }
    if (const auto plant_rows = additions.find("foliageRows"))
        rebuilt = replace_plant_rows(std::move(rebuilt), canonical_object(*plant_rows));
    const auto map = open_map::from_memory(rebuilt);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(map));
    const auto assets = models_of(base);
    folder_budget budget;
    const auto actual = convert_folder(*std::get<std::unique_ptr<open_map>>(map), assets, budget);
    if (const auto* failed = std::get_if<convert_failure>(&actual)) {
        CAPTURE(static_cast<int>(failed->fault));
        CAPTURE(failed->kind.view());
        CAPTURE(failed->name());
        const auto detail = failed->writer ? describe(*failed->writer) : "conversion refused";
        FAIL_CHECK(detail);
        return;
    }
    const auto& files = std::get<converted_folder>(actual).files;
    for (const auto& file : files) {
        const auto path = folder_path(file.name).value_or("");
        CAPTURE(path);
        const auto found = expected.find(path);
        CHECK(found != expected.end());
        if (found != expected.end()) {
            CHECK(khaoz::worlddata::tiles::digest_hex(file_ref_of(file.text).sha256) == found->second);
            expected.erase(found);
        }
    }
    CHECK(expected.empty());
}

} // namespace

TEST_SUITE_BEGIN("map_folder_convert_seeds");

TEST_CASE("seeded format 9 maps agree with the independent folder conversion") {
    const auto text = read_bytes("fixtures/map/format-10-conversion-seeds.tsv");
    std::string_view input;
    std::map<std::string_view, std::string_view> expected;
    for (const auto row : split(text, '\n')) {
        const auto fields = split(row, '\t');
        if (fields.size() == 3) {
            if (!input.empty())
                check_seed(input, expected);
            input = row;
            expected.clear();
        } else {
            REQUIRE(fields.size() == 2);
            REQUIRE(expected.emplace(fields[0], fields[1]).second);
        }
    }
    REQUIRE_FALSE(input.empty());
    check_seed(input, expected);
}

TEST_SUITE_END();
