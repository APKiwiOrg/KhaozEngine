#include "map_trace_environment.hpp"
#include "worlddata/map/effective_bound_slots.hpp"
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
    asked_bounds asked;
    const auto keys = collect_native_bound_slots(window, input.facts, reserved, surface, asked);
    const auto seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
    REQUIRE(keys.size() == 1);
    const patch_key_view expected{"lower", -1, -2};
    CHECK(keys.front() == expected);
    if (measure)
        std::cout << "footprints=2000 cells=8192000 seconds=" << seconds << '\n';
}

TEST_CASE("a window asks each room and each moved floor once in all its rounds" *
          doctest::test_suite("map_acquisition")) {
    full_footprints input(1, {"lattice", 0, 0});
    effective_surface lattice{}, lower{};
    lattice.ground.id = "lattice";
    lower.ground.id = "lower";
    for (auto* floor : {&lattice, &lower}) {
        floor->ground.frame = {{{1, 1}, {1, 1}, row_direction::positive_z}, 0};
        floor->pose = space_pose{0, 0, 0, 0, 1};
        input.facts.add_surface(*floor);
    }
    space_scope window{};
    window.minimum = {20.25F, 20.25F};
    window.maximum = {20.75F, 20.75F};
    const auto surface = [&](std::string_view id) -> const effective_surface& {
        return id == "lattice" ? lattice : lower;
    };
    asked_bounds asked;
    surface_page_budget checks(8);
    const auto slots = [&] {
        return collect_effective_bound_slots(window, input.facts, acquisition_keys{}, surface, checks, asked);
    };
    CHECK(slots() == std::vector<patch_key_view>{{"lattice", 0, 0}, {"lower", 0, 0}});
    // Each of the 4,096 cells and both floors.
    for (int round = 0; round < 8; ++round) {
        CHECK(checks.metadata() == 4098);
        CHECK(slots().empty());
    }
}
