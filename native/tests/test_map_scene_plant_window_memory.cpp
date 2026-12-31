#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_plant_columns.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/plant_chunk_summary.hpp"
#include "worlddata/map/window_plants.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <memory>
#include <ostream>
#include <string>

namespace {
using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;

struct plant_run {
    plant_run(const open_map& map, const std::shared_ptr<const scene_generation>& generation, const scene_scope& scope)
        : window(map, generation, scope, {}, products) {}

    window_plants plants;
    std::array<window_product*, 1> products{&plants};
    window_preparation window;
};

std::string text_of(const window_plant_rows& rows) {
    std::string text = rows.snapshot;
    for (const auto& chunk : rows.chunks)
        text += chunk->digest + map_plant_columns::column_digest(plant_status::complete, chunk->columns);
    return text;
}

} // namespace

TEST_CASE("a plant window that runs out of memory or ends early at any piece leaves nothing behind" *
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
    std::string whole;
    std::size_t pieces = 0;
    {
        plant_run warm(map, generation, scope);
        while (warm.window.advance() == window_state::working)
            ++pieces;
        REQUIRE(warm.plants.rows() != nullptr);
        REQUIRE_FALSE(warm.plants.rows()->chunks.empty());
        whole = text_of(*warm.plants.rows());
    }
    for (std::size_t made = 0; made <= pieces; ++made) {
        CAPTURE(made);
        window_plants plants;
        const std::array<window_product*, 1> products{&plants};
        const auto baseline = counted::live_allocations();
        {
            window_preparation window(map, generation, scope, {}, products);
            for (std::size_t piece = 0; piece < made; ++piece)
                REQUIRE(window.advance() == window_state::working);
        }
        CHECK(counted::live_allocations() == baseline);
    }
    // A cache of the ground may fail and leave the rows as they are, so a window may also be whole after a failure.
    std::size_t refusals = 0;
    for (std::size_t allowed = 0;; ++allowed) {
        CAPTURE(allowed);
        REQUIRE(allowed < 20'000);
        const auto baseline = counted::live_allocations();
        bool failed = false;
        {
            counted::fail_allocation_after(allowed);
            plant_run run(map, generation, scope);
            while (run.window.advance() == window_state::working) {
            }
            failed = !counted::allocation_failure_pending();
            counted::cancel_allocation_failure();
            if (run.window.state() == window_state::refused) {
                REQUIRE(failed);
                const auto& failure = run.window.failure();
                REQUIRE(failure.has_value());
                REQUIRE((failure && failure->detail && failure->detail->reason == refusal_reason::out_of_memory));
                const auto counts = run.window.admitted();
                REQUIRE(counts.retained_bytes + counts.transient_bytes == 0);
                REQUIRE(run.plants.rows() == nullptr);
                ++refusals;
            } else {
                REQUIRE(text_of(*run.plants.rows()) == whole);
            }
        }
        REQUIRE(counted::live_allocations() == baseline);
        if (!failed)
            break;
    }
    CHECK(refusals > 0);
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
