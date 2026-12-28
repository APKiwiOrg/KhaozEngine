#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/map/membership_ring.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <fstream>
#include <memory_resource>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

constexpr std::array<std::string_view, 3> ring_themes{"quad", "random", "comb"};
constexpr std::array<std::string_view, 4> fault_names{"simple", "flat", "crosses", "budget"};

/// The ring of the managed driver from the same seed.
std::vector<map::exact_xz> trace_ring(int theme, int index) {
    map_ground_tests::random_source dice(0x72696e6773ULL + static_cast<std::uint64_t>(theme), index);
    std::vector<std::pair<int, int>> points;
    if (theme < 2) {
        const int count = theme == 0 ? 4 : 5 + dice.below(6), side = theme == 0 ? 4 : 9;
        for (int i = 0; i < count; ++i) {
            const int x = dice.below(side);
            points.emplace_back(x, dice.below(side));
        }
    } else {
        const int teeth = 4 + dice.below(20);
        for (int i = 0; i < teeth; ++i)
            points.emplace_back(2 * i, 12 + dice.below(12));
        for (int i = teeth - 1; i >= 0; --i)
            points.emplace_back(2 * i, dice.below(12));
        if (dice.below(4) != 0) {
            const auto moved = static_cast<std::size_t>(dice.below(static_cast<int>(points.size())));
            const int x = dice.below(2 * teeth);
            points[moved] = {x, dice.below(24)};
        }
        if (dice.below(2) == 0)
            for (auto& [x, z] : points)
                std::swap(x, z);
    }
    std::vector<map::exact_xz> ring(points.size());
    for (std::size_t i = 0; i < points.size(); ++i) {
        REQUIRE(map::exact_value::make(points[i].first, 1, ring[i].x) == map::exact_status::ok);
        REQUIRE(map::exact_value::make(points[i].second, 1, ring[i].z) == map::exact_status::ok);
    }
    return ring;
}

} // namespace

TEST_SUITE("map_spaces") {

    TEST_CASE("ring faults and pair charges match the managed sweep") {
        const khaoz::fp::FpScope scope;
        std::ifstream from("fixtures/map/space-ring-charges.tsv", std::ios::binary);
        REQUIRE(from.is_open());
        std::string expected;
        REQUIRE(std::getline(from, expected));
        for (std::size_t theme = 0; theme < ring_themes.size(); ++theme)
            for (int index = 0; index < 160; ++index) {
                const auto ring = trace_ring(static_cast<int>(theme), index);
                const auto check = [&](std::size_t limit) {
                    map::ring_pair_budget pairs{limit};
                    // A ring of four has to stay within its own storage.
                    auto& memory =
                        ring.size() == 4 ? *std::pmr::null_memory_resource() : *std::pmr::new_delete_resource();
                    const auto fault = map::check_ring(scope, ring, pairs, memory);
                    return std::pair{fault_names[static_cast<std::size_t>(fault)], pairs.charged};
                };
                const auto [fault, charged] = check(map::ring_pair_budget::maximum);
                const auto [below, spent] = charged == 0 ? std::pair{fault, charged} : check(charged - 1);
                REQUIRE(std::getline(from, expected));
                if (expected.ends_with('\r'))
                    expected.pop_back();
                CHECK(std::string(ring_themes[theme]) + "\t" + std::to_string(index) + "\t" + std::string(fault) +
                          "\t" + std::to_string(charged) + "\t" + std::string(below) + "\t" + std::to_string(spent) ==
                      expected);
            }
        CHECK(!std::getline(from, expected));
    }
}
