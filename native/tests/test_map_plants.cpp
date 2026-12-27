#include "map_plant_scan_case.hpp"

#include "map_ground_trace.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

constexpr int scan_cases = 150;

void compare(std::string_view name, const std::vector<std::string>& rows) {
    std::ifstream file("fixtures/map/" + std::string(name), std::ios::binary);
    REQUIRE(file.is_open());
    std::string expected;
    for (const auto& row : rows) {
        REQUIRE(std::getline(file, expected));
        if (expected.ends_with('\r'))
            expected.pop_back();
        CHECK(row == expected);
    }
    CHECK(!std::getline(file, expected));
}

/// Every differing row can be found by comparing this file with the one of the managed driver.
std::ofstream details(std::string_view name) {
    std::ofstream file;
    if (const auto* dump = std::getenv("KE_MAP_PLANTS_DUMP"))
        file.open(std::filesystem::path(dump) / name, std::ios::binary);
    return file;
}

} // namespace

TEST_SUITE("map_plants") {

    TEST_CASE("candidates of a chunk match the managed scan") {
        const khaoz::fp::FpScope scope;
        std::vector<std::string> rows{"theme\tcase\tstatus\tclipped\toff\ton\tunavailable\tsha256"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        auto dump = details("scan.native.tsv");
        for (std::size_t theme = 0; theme < map_plant_tests::scan_theme_names.size(); ++theme) {
            const auto name = map_plant_tests::scan_theme_names[theme];
            map_ground_tests::group group;
            long long candidates = 0;
            for (int index = 0; index < scan_cases; ++index) {
                const map_plant_tests::scan_case made(static_cast<map_plant_tests::scan_theme>(theme), index);
                map_ground_tests::words words;
                std::array<int, 4> counts{};
                auto begun = map::plant_scan::of(scope, made.view, made.area);
                const auto* refused = std::get_if<map::plant_status>(&begun);
                const auto status = refused ? static_cast<int>(*refused) : 0;
                words.add(status);
                group.tally(10 + status);
                if (auto* scan = std::get_if<map::plant_scan>(&begun)) {
                    map::plant_candidate candidate{};
                    while (scan->next(scope, candidate)) {
                        const auto at = candidate.at;
                        const auto place = static_cast<int>(candidate.place);
                        std::int64_t density = -1;
                        if (candidate.place == map::plant_candidate_place::on_raster) {
                            const auto value = map::plant_raster_density(scope, made.view, at.world_x, at.world_z);
                            if (value)
                                density = std::bit_cast<std::uint32_t>(*value);
                            else
                                ++counts[3];
                        }
                        ++counts[static_cast<std::size_t>(place)];
                        group.tally(place);
                        words.add(at.x);
                        words.add(at.z);
                        words.add(at.world_x);
                        words.add(at.world_z);
                        words.add(place);
                        words.add(density);
                        ++candidates;
                        if (dump.is_open())
                            dump << name << '\t' << index << '\t' << at.x << '\t' << at.z << '\t'
                                 << std::bit_cast<std::uint32_t>(at.world_x) << '\t'
                                 << std::bit_cast<std::uint32_t>(at.world_z) << '\t' << place << '\t' << density
                                 << '\n';
                    }
                }
                const auto digest = words.digest();
                group.add(digest);
                auto row = std::string(name) + "\t" + std::to_string(index) + "\t" + std::to_string(status);
                for (const auto count : counts)
                    row.append("\t").append(std::to_string(count));
                rows.push_back(row.append("\t").append(digest));
            }
            groups.push_back(group.row(name, candidates));
        }
        compare("plant-scan-cases.tsv", rows);
        compare("plant-scan-groups.tsv", groups);
    }

} // TEST_SUITE
