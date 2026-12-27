#include "map_patch_trace.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <fstream>
#include <ostream>
#include <sstream>

using namespace map_patch_tests;

namespace {

struct fixture_file {
    std::string_view name;
    std::string_view header;
};

std::ifstream fixture(fixture_file description) {
    std::ifstream file(std::string("fixtures/map/").append(description.name), std::ios::binary);
    REQUIRE(file.is_open());
    std::string row;
    REQUIRE(static_cast<bool>(std::getline(file, row)));
    if (row.ends_with('\r'))
        row.pop_back();
    REQUIRE(row == description.header);
    return file;
}

bool line(std::ifstream& file, std::string& row) {
    if (!std::getline(file, row))
        return false;
    if (row.ends_with('\r'))
        row.pop_back();
    return true;
}

std::array<std::string, 9> record_templates() {
    constexpr std::array<std::string_view, 9> names = {"record-seam",   "record-chain",   "record-strip",
                                                       "record-portal", "record-opening", "record-link",
                                                       "record-space",  "record-prism",   "record-footprint"};
    constexpr std::string_view token = R"("records":[)";
    std::array<std::string, names.size()> templates;
    for (const auto& item : directed()) {
        const auto at = std::find(names.begin(), names.end(), item.name);
        if (at == names.end())
            continue;
        REQUIRE(item.wire.ends_with("]}"));
        const auto record = item.wire.find(token);
        REQUIRE(record != std::string::npos);
        const auto begin = record + token.size();
        templates[static_cast<std::size_t>(at - names.begin())] = item.wire.substr(begin, item.wire.size() - begin - 2);
    }
    for (const auto& record : templates)
        REQUIRE_FALSE(record.empty());
    return templates;
}

} // namespace

TEST_SUITE("map_patch") {

    TEST_CASE("directed patch results match managed bytes, digests, refusal identifiers and findings") {
        const auto inputs = directed();
        REQUIRE(inputs.size() >= 300);
        auto file = fixture({"patch-cases.tsv", "case\tresult"});
        for (const auto& input : inputs) {
            CAPTURE(input.name);
            std::string expected;
            REQUIRE(line(file, expected));
            const auto actual = input.name + '\t' + evaluate(input.wire, true);
            CHECK(actual == expected);
        }
        CHECK(file.peek() == std::char_traits<char>::eof());
    }

    TEST_CASE("seeded valid and damaged patches match managed group digests") {
        const auto records = record_templates();
        auto file = fixture({"patch-groups.tsv", "group\tseed\tcount\tsha256"});
        const auto check = [&](std::string_view group, unsigned count, const auto& input, bool valid_group) {
            CAPTURE(group);
            std::string line_text;
            REQUIRE(line(file, line_text));
            std::istringstream row(line_text);
            std::string name, expected;
            std::uint32_t seed = 0;
            unsigned cases = 0;
            REQUIRE(static_cast<bool>(row >> name >> seed >> cases >> expected));
            REQUIRE(name == group);
            REQUIRE(cases == count);
            REQUIRE(seed == group_seed);
            std::string results;
            for (unsigned i = 0; i < cases; ++i) {
                seed = next(seed);
                auto result = evaluate(input(i, seed), valid_group);
                if (valid_group)
                    REQUIRE(result.starts_with("ok|"));
                results.append(result).push_back('\n');
            }
            CHECK(hash(results) == expected);
        };
        check(
            "dimensions", 4096, [](unsigned i, auto seed) { return valid({i % 64 + 1, i / 64 + 1}, seed, {}); }, true);
        check(
            "records", 16000,
            [&](unsigned i, auto seed) {
                return valid({i % 4 + 1, i / 4 % 4 + 1}, seed, records[static_cast<std::size_t>(i) % records.size()]);
            },
            true);
        for (unsigned rule = 0; rule < 10; ++rule)
            check(
                "damaged-" + std::to_string(rule), 20000,
                [&](unsigned, auto seed) { return damaged(static_cast<mutation_rule>(rule), seed); }, false);
        CHECK(file.peek() == std::char_traits<char>::eof());
    }
}
