#include "map_root_trace.hpp"
#include "map_trace_environment.hpp"
#include "map_water_cases.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/water_block.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <filesystem>
#include <fstream>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

std::string hash(std::string_view value) { return hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(value)))); }

std::string water_digest(const water_block& water) {
    constexpr char domain[] = "kemap/water-set/1";
    const khaoz::fp::FpScope scope;
    std::string bytes(domain, sizeof(domain));
    form_writer writer(scope, bytes, member_order::written);
    water.write(writer);
    return hash(bytes);
}

std::string answer(std::string_view bytes, root_form form) {
    const auto result = read_map_root(bytes, {.form = form, .feature_types = {}});
    if (const auto* error = std::get_if<refusal>(&result))
        return map_root_trace::refusal_row(*error);
    const auto& root = **std::get_if<std::shared_ptr<const map_root>>(&result);
    const auto* water = root.water();
    const auto digest = water != nullptr ? water_digest(*water) : "-";
    return std::string("D|")
        .append(digest)
        .append("|")
        .append(std::get<std::string>(root.manifest_digest()))
        .append("|")
        .append(std::get<std::string>(root.native_digest()));
}

std::ifstream open_fixture(const char* filename) {
    std::ifstream file(std::filesystem::path("fixtures/map") / filename, std::ios::binary);
    REQUIRE(file.is_open());
    return file;
}

std::string directed() {
    auto source = open_fixture("water-base.tsv");
    std::string basis;
    REQUIRE(static_cast<bool>(std::getline(source, basis)));
    auto cases = open_fixture("water-directed.tsv");
    std::string rows;
    for (std::string line; std::getline(cases, line);) {
        std::vector<std::string_view> cells;
        std::string_view text(line);
        if (text.ends_with('\r'))
            text.remove_suffix(1);
        while (true) {
            const auto tab = text.find('\t');
            cells.push_back(text.substr(0, tab));
            if (tab == std::string_view::npos)
                break;
            text.remove_prefix(tab + 1);
        }
        auto input = basis;
        for (std::size_t i = 1; i < cells.size(); i += 2) {
            const auto at = input.find(cells[i]);
            CAPTURE(cells.front());
            REQUIRE(at != std::string::npos);
            const auto replacement = i + 1 < cells.size() ? cells[i + 1] : std::string_view{};
            input.replace(at, cells[i].size(), replacement);
        }
        rows.append("document\t")
            .append(cells.front())
            .append("\t")
            .append(answer(input, root_form::document))
            .append("\n");
        rows.append("manifest\t")
            .append(cells.front())
            .append("\t")
            .append(answer(input, root_form::manifest))
            .append("\n");
    }
    REQUIRE_FALSE(rows.empty());
    return rows;
}

void compare(const char* filename, const std::string& actual) {
    auto file = open_fixture(filename);
    std::istringstream received(actual);
    std::size_t line = 0;
    for (std::string expected, found; std::getline(file, expected);) {
        ++line;
        CAPTURE(line);
        REQUIRE(static_cast<bool>(std::getline(received, found)));
        if (expected.ends_with('\r'))
            expected.pop_back();
        CHECK(found == expected);
    }
    REQUIRE(line > 0);
    CHECK(received.peek() == std::char_traits<char>::eof());
}

void trace(root_form form, std::string_view kind, std::string& groups, std::string& rows) {
    const bool valid = kind == "valid";
    const std::uint32_t count = kind == "member" ? 2000 : 1000;
    const auto prefix = form == root_form::manifest ? "manifest" : "document";
    const auto group = std::string(prefix).append("/").append(kind);
    std::uint32_t accepted = 0;
    std::string all;
    for (std::uint32_t index = 0; index < count; ++index) {
        const auto result = answer(map_water_cases::input(kind, index), form);
        if (result.starts_with("D|"))
            ++accepted;
        const auto line = std::to_string(index).append("\t").append(result).append("\n");
        all.append(line);
        if (index % (valid ? 29 : 97) == 0)
            rows.append(group).append("\t").append(line);
    }
    if (valid)
        CHECK(accepted == count);
    groups.append(group)
        .append("\t")
        .append(std::to_string(count))
        .append("\t")
        .append(std::to_string(accepted))
        .append("\t")
        .append(hash(all))
        .append("\n");
    if (const auto dump = map_trace::environment("KE_WATER_TRACE")) {
        const auto name = std::string(prefix).append("-").append(kind).append(".native");
        std::ofstream file(std::filesystem::path(*dump) / name, std::ios::binary);
        file << all;
    }
}

} // namespace

TEST_SUITE_BEGIN("map_water");

TEST_CASE("water normal form and both root digests match the managed trace" * doctest::test_suite("map_water_seeds")) {
    std::string groups;
    std::string rows;
    for (const auto form : {root_form::document, root_form::manifest})
        for (const auto kind : {"valid", "member", "byte"})
            trace(form, kind, groups, rows);
    compare("water-groups.tsv", groups);
    compare("water-rows.tsv", rows);
}

TEST_CASE("water boundary and first refusal rows match the managed trace") {
    const auto rows = directed();
    if (const auto dump = map_trace::environment("KE_WATER_TRACE")) {
        std::ofstream file(std::filesystem::path(*dump) / "water-directed.native", std::ios::binary);
        file << rows;
    }
    compare("water-directed-answers.tsv", rows);
}

TEST_CASE("the retained media and bodies preserve authored order") {
    constexpr std::string_view domain = R"({"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},
        "heightUnitMetres":{"numerator":1,"denominator":2},"rowDirection":"PositiveZ","datum":"WorldY0"},
        "rects":[],"rings":[]})";
    const auto input =
        std::string(R"({"formatVersion":9,"water":{"media":[{"key":"z","kind":"Water","wadeSpeedScale":1},
            {"key":"a","kind":"Water","wadeSpeedScale":1}],"bodies":[
            {"id":"z","surfaceY":1,"medium":"z","renderMaterial":"mat","covers":[],"domain":)")
            .append(domain)
            .append(R"(},{"id":"a","surfaceY":1,"medium":"a","renderMaterial":"mat","covers":[],"domain":)")
            .append(domain)
            .append("}]}}");
    const auto result = read_map_root(input);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(result));
    const auto* water = std::get<std::shared_ptr<const map_root>>(result)->water();
    REQUIRE(water != nullptr);
    REQUIRE(water->media().size() == 2);
    REQUIRE(water->bodies().size() == 2);
    CHECK(water->media()[0].key == "z");
    CHECK(water->media()[1].key == "a");
    CHECK(water->bodies()[0].id == "z");
    CHECK(water->bodies()[1].id == "a");
}

TEST_SUITE_END();
