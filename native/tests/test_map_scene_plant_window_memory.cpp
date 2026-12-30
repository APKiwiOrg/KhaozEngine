#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_plant_columns.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/plant_chunk_summary.hpp"
#include "worlddata/map/scene_plant_window.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <optional>
#include <ostream>
#include <string>

namespace {
using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;

bool out_of_memory(const scene_plant_window_failure* failed) {
    return failed && failed->detail && failed->detail->reason == refusal_reason::out_of_memory;
}

} // namespace

TEST_CASE("a plant window that runs out of memory in its capture or a chunk leaves nothing behind" *
          doctest::test_suite("map_scene_plant_window_allocations")) {
    const auto opened = open_map::from_file("fixtures/map/maps/shore/whole.json");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto assets = verify_assets(source(*map.lease().picture().root, "shore"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    const auto generation = std::get<std::shared_ptr<const scene_generation>>(captured);
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope scope{{{}, {1, 0}, {2, 1}, {}, {}, roles, {}, {}}, {1, -4, 0, 2, 4, 1}, scene_channels::all};
    const auto capture = [&] { return scene_plant_window::capture(map, generation, scope); };
    {
        auto warm = capture();
        REQUIRE(std::holds_alternative<std::unique_ptr<scene_plant_window>>(warm));
        auto& window = *std::get<std::unique_ptr<scene_plant_window>>(warm);
        REQUIRE_FALSE(window.chunks().empty());
        while (window.made() < window.chunks().size())
            REQUIRE(window.generate_next() == nullptr);
    }
    std::size_t call = 0;
    std::optional<std::size_t> first_leak;
    std::ptrdiff_t left_over = 0;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto before = counted::live_allocations();
                                      bool refused = false;
                                      {
                                          const auto result = capture();
                                          refused = out_of_memory(std::get_if<scene_plant_window_failure>(&result));
                                      }
                                      if (!first_leak && counted::live_allocations() != before) {
                                          first_leak = call;
                                          left_over = counted::live_allocations() - before;
                                      }
                                      ++call;
                                      return refused;
                                  });
    CAPTURE(left_over);
    CHECK(first_leak.value_or(call) == call);

    const auto made_of = [](const scene_plant_window& window) {
        std::string text;
        for (std::size_t chunk = 0; chunk < window.made(); ++chunk)
            text += window.rows(chunk).digest +
                    map_plant_columns::column_digest(plant_status::complete, window.rows(chunk).columns);
        return text;
    };
    std::unique_ptr<scene_plant_window> window;
    const auto open = [&] {
        window.reset();
        auto result = capture();
        REQUIRE(std::holds_alternative<std::unique_ptr<scene_plant_window>>(result));
        window = std::get<std::unique_ptr<scene_plant_window>>(std::move(result));
    };
    open();
    while (window->made() < window->chunks().size())
        REQUIRE(window->generate_next() == nullptr);
    const auto whole = made_of(*window);
    window.reset();
    const auto baseline = counted::live_allocations();
    // A cache of the ground may fail and leave the rows as they are, so a call may also succeed with a failure.
    std::size_t refusals = 0;
    for (std::size_t allowed = 0;; ++allowed) {
        CAPTURE(allowed);
        REQUIRE(allowed < 20'000);
        open();
        const scene_plant_window_failure* refused = nullptr;
        counted::fail_allocation_after(allowed);
        while (refused == nullptr && window->made() < window->chunks().size())
            refused = window->generate_next();
        const bool failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        if (refused != nullptr) {
            REQUIRE(failed);
            REQUIRE(out_of_memory(refused));
            const auto counts = window->admitted();
            REQUIRE(window->made() == 0);
            REQUIRE(counts.retained_bytes + counts.transient_bytes == 0);
            ++refusals;
        } else {
            REQUIRE(made_of(*window) == whole);
        }
        if (!failed)
            break;
    }
    CHECK(refusals > 0);
    window.reset();
    CHECK(counted::live_allocations() == baseline);
}

TEST_CASE("a chunk summary that runs out of memory says so and leaves nothing behind" *
          doctest::test_suite("map_scene_plant_window_allocations")) {
    plant_columns columns;
    columns.models = {"a model with a name past the small buffer"};
    columns.model_indices = {0};
    columns.ranks = {0.5F};
    columns.positions = {{1, 2, 3}};
    columns.transforms = {{{{{1, 0, 0, 0}, {0, 1, 0, 0}, {0, 0, 1, 0}, {1, 2, 3, 1}}}}};
    const std::array extents{plant_model_extent{columns.models.front(), {}, {1, 1, 1}, 1, 0}};
    bool leaked = false;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto before = counted::live_allocations();
                                          bool refused = false;
                                          {
                                              const auto result =
                                                  summarize_plant_chunk(columns, "layer", {}, extents, {});
                                              refused = result.status == plant_status::capacity_exceeded;
                                          }
                                          leaked = leaked || counted::live_allocations() != before;
                                          return refused;
                                      });
    CHECK_FALSE(leaked);
}
