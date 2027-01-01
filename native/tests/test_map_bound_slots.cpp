#include "map_trace_environment.hpp"
#include "worlddata/map/native_bound_slots.hpp"
#include "worlddata/map/patch_storage.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
#include <cstdint>
#include <iostream>
#include <memory>
#include <numeric>
#include <ostream>
#include <string>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

class full_footprints {
  public:
    explicit full_footprints(std::size_t count, patch_key_view lattice) : names(count) {
        std::iota(cells.begin(), cells.end(), 0);
        rows.reserve(count);
        for (std::size_t index = 0; index < count; ++index) {
            names[index] = std::to_string(index);
            rows.push_back({names[index], space_footprint{{"space", lattice},
                                                          lattice,
                                                          cells,
                                                          {bound_kind::support_floor, "lower", {}},
                                                          {bound_kind::open_top, {}, {}}}});
        }
        surface_patch_view view{};
        view.key = lattice;
        view.records = rows;
        facts.read({{std::string(lattice.surface_id), lattice.slot_x, lattice.slot_z},
                    surface_patch_status::present,
                    std::make_shared<surface_patch>(patch_storage::retain_view(view)),
                    {},
                    {}},
                   true);
        for (const auto& row : rows)
            facts.give({row.id, lattice});
    }

    acquisition_facts facts;

  private:
    std::array<std::int32_t, 4096> cells{};
    std::vector<std::string> names;
    std::vector<topology_record> rows;
};

} // namespace

TEST_CASE("full mirrored footprints contribute only bounds that touch the window interior" *
          doctest::test_suite("map_acquisition")) {
    const bool measure = map_trace::environment("KE_MEASURE_BOUND_FOOTPRINTS").has_value();
    const full_footprints input(measure ? 2000U : 1U, {"lattice", -1, 1});
    effective_surface lattice{}, lower{};
    lattice.ground.frame = {{{3, 2}, {1, 1}, row_direction::negative_z}, 0};
    lower.ground.id = "lower";
    lower.ground.frame = {{{1, 1}, {1, 1}, row_direction::positive_z}, 0};
    space_scope window{};
    window.minimum = {-1.5F, -97.5F};
    window.maximum = {0.F, -96.F};
    const acquisition_keys reserved;
    const auto surface = [&](std::string_view id) -> const effective_surface& {
        return id == "lattice" ? lattice : lower;
    };
    const auto started = std::chrono::steady_clock::now();
    const auto keys = collect_native_bound_slots(window, input.facts, reserved, surface);
    const auto seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
    REQUIRE(keys.size() == 1);
    const patch_key_view expected{"lower", -1, -2};
    CHECK(keys.front() == expected);
    if (measure)
        std::cout << "footprints=2000 cells=8192000 seconds=" << seconds << '\n';
}
