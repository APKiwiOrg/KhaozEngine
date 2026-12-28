#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/map/membership_prism.hpp"
#include "worlddata/map/membership_ring.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <fstream>
#include <limits>
#include <memory_resource>
#include <new>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

constexpr std::array<std::string_view, 4> ring_themes{"quad", "random", "comb", "long"};
constexpr std::array<std::string_view, 4> fault_names{"simple", "flat", "crosses", "budget"};

/// The corners of the managed driver's ring from the same seed.
std::vector<map::lattice_address> trace_ring(int theme, int index) {
    map_ground_tests::random_source dice(0x72696e6773ULL + static_cast<std::uint64_t>(theme), index);
    std::vector<std::pair<int, int>> points;
    if (theme < 2) {
        const int count = theme == 0 ? 4 : 5 + dice.below(6), side = theme == 0 ? 4 : 9;
        for (int i = 0; i < count; ++i) {
            const int x = dice.below(side);
            points.emplace_back(x, dice.below(side));
        }
    } else {
        const int teeth = theme == 2 ? 4 + dice.below(20) : 30 + dice.below(80);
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
    std::vector<map::lattice_address> ring;
    ring.reserve(points.size());
    for (const auto& [x, z] : points)
        ring.push_back({x, z, 1});
    return ring;
}

/// Hands out so many blocks, refuses the next one and tells that it did.
class refusing_memory final : public std::pmr::memory_resource {
  public:
    explicit refusing_memory(std::size_t allowed) noexcept : left_(allowed) {}

    std::size_t taken = 0;
    std::size_t live = 0;
    bool refused = false;

  private:
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (left_ == 0) {
            refused = true;
            throw std::bad_alloc{};
        }
        --left_;
        ++taken;
        ++live;
        return std::pmr::new_delete_resource()->allocate(bytes, alignment);
    }
    void do_deallocate(void* memory, std::size_t bytes, std::size_t alignment) override {
        --live;
        std::pmr::new_delete_resource()->deallocate(memory, bytes, alignment);
    }
    bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override { return this == &other; }

    std::size_t left_;
};

} // namespace

TEST_SUITE("map_spaces") {

    TEST_CASE("a ring gives up at each refused block of its own memory and leaves none behind") {
        const khaoz::fp::FpScope scope;
        const map::lattice_frame metres{{1, 1}, {1, 1}, map::row_direction::positive_z};
        constexpr std::array<std::pair<int, int>, 8> corners{
            {{0, 0}, {8, 0}, {8, 8}, {6, 8}, {6, 2}, {2, 2}, {2, 8}, {0, 8}}};
        std::vector<map::exact_xz> ring(corners.size());
        for (std::size_t i = 0; i < corners.size(); ++i)
            REQUIRE(map::frame_world({metres}, {corners[i].first, corners[i].second, 1}, ring[i]) ==
                    map::exact_status::ok);
        const auto check = [&](refusing_memory& memory) {
            map::ring_pair_budget pairs;
            return map::check_ring(scope, ring, pairs, memory);
        };
        refusing_memory whole(std::numeric_limits<std::size_t>::max());
        REQUIRE(check(whole) == map::ring_fault::none);
        REQUIRE(whole.taken > 1);
        CHECK(whole.live == 0);
        for (std::size_t allowed = 0; allowed < whole.taken; ++allowed) {
            CAPTURE(allowed);
            refusing_memory memory(allowed);
            CHECK_THROWS_AS(static_cast<void>(check(memory)), std::bad_alloc);
            CHECK(memory.refused);
            CHECK(memory.taken == allowed);
            CHECK(memory.live == 0);
        }
    }

    TEST_CASE("ring faults and pair charges match the managed sweep") {
        const khaoz::fp::FpScope scope;
        const map::lattice_frame metres{{1, 1}, {1, 1}, map::row_direction::positive_z};
        std::ifstream from("fixtures/map/space-ring-charges.tsv", std::ios::binary);
        REQUIRE(from.is_open());
        std::string expected;
        REQUIRE(std::getline(from, expected));
        for (std::size_t theme = 0; theme < ring_themes.size(); ++theme)
            for (int index = 0; index < 160; ++index) {
                const auto corners = trace_ring(static_cast<int>(theme), index);
                std::vector<map::exact_xz> ring(corners.size());
                for (std::size_t i = 0; i < corners.size(); ++i)
                    REQUIRE(map::frame_world({metres}, corners[i], ring[i]) == map::exact_status::ok);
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
                // The preflight has to find the same faults without the sweep and without a budget.
                const std::array rings{map::water_ring{corners}};
                const auto refused = map::check_prism_domain(scope, {metres, {}, rings});
                CHECK(refused.has_value() == (fault != fault_names.front()));
            }
        CHECK(!std::getline(from, expected));
    }
}
