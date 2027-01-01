#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_leased_ground.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/patch_storage.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
#include <cstddef>
#include <iostream>
#include <memory>
#include <ostream>
#include <string>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
namespace allocations = khaoz::test;

struct trace_geometry {
    explicit trace_geometry(std::size_t count, bool dense) : surfaces{effective_surface{ground, {}, pose, {}, digest}} {
        constexpr std::int32_t full = 64;
        const std::int32_t side = dense ? full : 1;
        const auto width = static_cast<std::size_t>(side);
        const auto face_cells = width * width;
        const auto corners = (width + 1) * (width + 1);
        heights.resize(corners);
        cells.resize(face_cells);
        presence.resize((face_cells + 63U) / 64U, UINT64_MAX);
        retained.reserve(count);
        patches.reserve(count);
        for (std::size_t row = 0; row < count; ++row) {
            const surface_patch_view view{
                {"floor", static_cast<std::int64_t>(row), 0}, {0, 0, side, side}, heights, cells, presence, {}, {}, {}};
            retained.push_back(patch_storage::retain_view(view));
        }
        for (const auto& patch : retained)
            patches.push_back({&patch, digest});
    }

    [[nodiscard]] effective_source_input view() const noexcept { return {surfaces, patches, {}, digest}; }

    const std::string digest = std::string(64, 'a');
    const ground_surface ground{"floor", {{{1, 1}, {1, 100}, row_direction::positive_z}, 0}, 0, 0, 0};
    const space_pose pose{0.125, 0, 0, 0.177, 0.5};
    std::array<effective_surface, 1> surfaces;
    std::vector<surface_patch> retained;
    std::vector<effective_patch_input> patches;
    std::vector<std::int32_t> heights;
    std::vector<surface_cell> cells;
    std::vector<std::uint64_t> presence;
};

bool memory_failure(const refusal* error) noexcept { return error && error->reason == refusal_reason::out_of_memory; }

} // namespace

TEST_CASE("an interrupted effective acquisition releases facts and leaves the next window usable" *
          doctest::test_suite("map_effective_allocations")) {
    const auto data = std::make_shared<trace_geometry>(1, false);
    const auto built = effective_source::build(data->view(), data);
    const auto* source = std::get_if<effective_source>(&built);
    REQUIRE(source);
    constexpr std::array roles{surface_role::support_floor};
    space_scope scope{};
    scope.minimum = {-1, -1};
    scope.maximum = {2, 2};
    scope.roles = roles;
    const auto request = acquisition_request{scope};
    const auto warm = acquire_effective(*source, request);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(warm));
    std::ptrdiff_t live = 0;
    bool leaked = false;
    allocations::fail_each_allocation([&] { live = allocations::live_allocations(); },
                                      [&] {
                                          const bool failed = [&] {
                                              const auto result = effective_source::build(data->view(), data);
                                              return memory_failure(std::get_if<refusal>(&result));
                                          }();
                                          leaked = leaked || allocations::live_allocations() != live;
                                          return failed;
                                      });
    allocations::fail_each_allocation([&] { live = allocations::live_allocations(); },
                                      [&] {
                                          const bool failed = [&] {
                                              const auto result = acquire_effective(*source, request);
                                              return memory_failure(std::get_if<refusal>(&result));
                                          }();
                                          leaked = leaked || allocations::live_allocations() != live;
                                          return failed;
                                      });
    CHECK_FALSE(leaked);
    const auto next = acquire_effective(*source, request);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(next));
    const auto& view = std::get<std::shared_ptr<const scoped_acquisition>>(next)->view();
    CHECK(view.status == space_acquire_status::complete);
    REQUIRE(view.reads.size() >= 1);
    const auto* read = view.read({"floor", 0, 0});
    REQUIRE(read);
    CHECK(read->payload == &data->retained.front());
}

TEST_CASE("dense turned source admission borrows the validated patch payloads" *
          doctest::test_suite("map_effective_allocations")) {
    const bool measure = map_trace::environment("KE_MEASURE_EFFECTIVE_SOURCE").has_value();
    const auto data = std::make_shared<trace_geometry>(measure ? 336U : 1U, measure);
    const auto logical = data->retained.size() *
                         (data->heights.size() * sizeof(std::int32_t) + data->cells.size() * sizeof(surface_cell) +
                          data->presence.size() * sizeof(std::uint64_t));
    const auto baseline = allocations::live_bytes();
    allocations::reset_peak_bytes();
    const auto started = std::chrono::steady_clock::now();
    const auto result = effective_source::build(data->view(), data);
    const auto elapsed = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
    const auto peak = allocations::peak_bytes() - baseline;
    REQUIRE(std::holds_alternative<effective_source>(result));
    CHECK(std::get<effective_source>(result).has_surfaces());
    if (measure)
        std::cout << "logical decoded payload bytes=" << logical << " seconds=" << elapsed
                  << " additional peak heap=" << peak << '\n';
}

TEST_CASE("a composed session can reopen after an interrupted allocation" *
          doctest::test_suite("map_effective_allocations")) {
    const auto native = open_map::from_file("fixtures/map/maps/shore/whole.json");
    const auto* map = std::get_if<std::unique_ptr<open_map>>(&native);
    REQUIRE(map);
    const auto data = std::make_shared<trace_geometry>(1, false);
    const auto built = map_leased_ground::composed((*map)->lease(), data->view(), data);
    const auto* source = std::get_if<composed_source>(&built);
    REQUIRE(source);
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling};
    space_scope scope{};
    scope.minimum = {-1, -1};
    scope.maximum = {4, 4};
    scope.roles = roles;
    const auto request = acquisition_request{scope};
    const auto first = acquire_effective(*source, request);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(first));
    allocations::fail_each_allocation([] {},
                                      [&] {
                                          const auto interrupted = acquire_effective(*source, request);
                                          return memory_failure(std::get_if<refusal>(&interrupted));
                                      });
    const auto next = acquire_effective(*source, request);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(next));
    const auto& previous_view = std::get<std::shared_ptr<const scoped_acquisition>>(first)->view();
    const auto& new_view = std::get<std::shared_ptr<const scoped_acquisition>>(next)->view();
    CHECK(previous_view.status == space_acquire_status::complete);
    CHECK(new_view.witness.scoped_digest == previous_view.witness.scoped_digest);
}
