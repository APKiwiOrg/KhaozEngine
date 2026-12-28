#include "map_patch_trace.hpp"
#include "map_trace_environment.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <fstream>
#include <functional>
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

/// The rows of one group. With KE_MAP_PATCH_OUTPUT set they also go to a file there, for a diff with C#'s.
std::string rows_of(std::string_view group, unsigned count,
                    const std::function<std::string(unsigned, std::uint32_t)>& input, bool valid_group) {
    std::string results;
    auto seed = group_seed;
    for (unsigned i = 0; i < count; ++i) {
        seed = next(seed);
        const auto result = evaluate(input(i, seed), valid_group);
        if (valid_group)
            REQUIRE(result.starts_with("ok|"));
        results.append(result).push_back('\n');
    }
    if (const auto folder = map_trace::environment("KE_MAP_PATCH_OUTPUT")) {
        std::ofstream output(std::string(*folder).append("/").append(group).append(".rows"), std::ios::binary);
        output << results;
        REQUIRE(output.good());
    }
    return results;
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

    TEST_CASE("seeded valid and damaged patches match managed group digests" * doctest::test_suite("map_patch_seeds")) {
        auto file = fixture({"patch-groups.tsv", "group\tseed\tcount\tsha256"});
        const auto check = [&](std::string_view group, unsigned count,
                               const std::function<std::string(unsigned, std::uint32_t)>& input, bool valid_group) {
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
            CHECK(hash(rows_of(group, count, input, valid_group)) == expected);
        };
        check(
            "dimensions", 4096, [](unsigned i, auto seed) { return valid({i % 64 + 1, i / 64 + 1}, seed, {}); }, true);
        check("rich", 12000, [](unsigned, auto seed) { return rich(seed); }, true);
        check("members", 25000, [](unsigned, auto seed) { return damaged_members(seed); }, false);
        constexpr std::array<std::string_view, 5> kinds = {"flip", "remove", "move", "repeat", "cut"};
        for (unsigned kind = 0; kind < kinds.size(); ++kind) {
            const auto count = kinds[kind] == "cut" ? 200U : 10000U;
            check(
                std::string("bytes-").append(kinds[kind]), count,
                [&](unsigned, auto seed) { return damaged_bytes(static_cast<map_trace::byte_damage>(kind), seed); },
                false);
        }
        CHECK(file.peek() == std::char_traits<char>::eof());
    }
}
