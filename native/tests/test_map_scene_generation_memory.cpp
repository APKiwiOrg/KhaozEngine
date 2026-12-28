#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/scene_demand.hpp"
#include "worlddata/map/scene_foliage_kernel.hpp"

#include <doctest/doctest.h>

namespace {
using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;
} // namespace

TEST_CASE("a refused capture drops its draft and the same map can be captured again" *
          doctest::test_suite("map_scene_generation_allocations")) {
    const auto opened = open_map::from_file("fixtures/map/maps/rooms/whole.json");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto lease = map.lease();
    const auto verified = verify_assets(source(*lease.picture().root, "rooms"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto assets = std::get<std::shared_ptr<const verified_assets>>(verified);
    const auto baseline = scene_generation::capture(map, assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(baseline));
    const auto& generation = *std::get<std::shared_ptr<const scene_generation>>(baseline);

    const auto sweep = [](auto call, auto refused) {
        bool clean = true;
        counted::fail_each_allocation([] {},
                                      [&] {
                                          const auto before = counted::live_bytes();
                                          const bool failed = refused(call());
                                          clean &= counted::live_bytes() == before;
                                          return failed;
                                      });
        CHECK(clean);
    };
    sweep([&] { return scene_generation::capture(map, assets); },
          [](const auto& result) {
              const auto* failure = std::get_if<scene_capture_failure>(&result);
              return failure && failure->status == scene_status::out_of_memory;
          });
    const auto after = scene_generation::capture(map, assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(after));
    CHECK(std::get<std::shared_ptr<const scene_generation>>(after)->digest() == generation.digest());
    scene_scope scope{};
    scope.surfaces.minimum = {-2, -2};
    scope.surfaces.maximum = {2, 2};
    scope.draw = {-2, -2, -2, 2, 2, 2};
    scope.channels = scene_channels::placements;
    const auto selected = std::get<std::shared_ptr<const scene_generation>>(after);
    const auto demand = [&] { return discover_scene(map, selected, scope); };
    const auto complete = demand();
    REQUIRE(complete.status == scene_status::ready);
    REQUIRE_FALSE(complete.required.empty());
    sweep(demand, [](const auto& result) { return result.status == scene_status::out_of_memory; });
    const auto repeated = demand();
    REQUIRE(repeated.status == scene_status::ready);
    CHECK(repeated.scope_digest == complete.scope_digest);
    CHECK(repeated.required.size() == complete.required.size());
}

TEST_CASE("an interrupted foliage index can be captured again from the same generation" *
          doctest::test_suite("map_scene_generation_allocations")) {
    const auto opened = open_map::from_file("fixtures/map/maps/shore/whole.json");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto verified = verify_assets(source(*map.lease().picture().root, "shore"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto assets = std::get<std::shared_ptr<const verified_assets>>(verified);
    const auto baseline = scene_generation::capture(map, assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(baseline));
    constexpr foliage_bounds bounds{0, 0, 4, 4};
    const auto& before = std::get<std::shared_ptr<const scene_generation>>(baseline)->foliage_metadata();
    const auto candidates = before.placement_candidates(bounds);
    REQUIRE(candidates > 0);

    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto live = counted::live_bytes();
                                      const auto failed = [&] {
                                          const auto result = scene_generation::capture(map, assets);
                                          const auto* failure = std::get_if<scene_capture_failure>(&result);
                                          return failure && failure->status == scene_status::out_of_memory;
                                      }();
                                      clean &= live == counted::live_bytes();
                                      return failed;
                                  });
    CHECK(clean);
    const auto retried = scene_generation::capture(map, assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(retried));
    const auto& after = std::get<std::shared_ptr<const scene_generation>>(retried)->foliage_metadata();
    CHECK(after.placement_candidates(bounds) == candidates);
}

TEST_CASE("an interrupted foliage kernel releases its draft and retries with the same pinned inputs" *
          doctest::test_suite("map_scene_generation_allocations")) {
    const auto opened = open_map::from_file("fixtures/map/maps/shore/whole.json");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto root = map.lease().picture().root;
    const auto assets = verify_assets(source(*root, "shore"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto verified = std::get<std::shared_ptr<const verified_assets>>(assets);
    const auto scene = scene_generation::capture(map, verified);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(scene));
    const auto generation = std::get<std::shared_ptr<const scene_generation>>(scene);
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope scope{{{}, {-2, -2}, {4, 4}, {}, {}, roles, {}, {}}, {-2, -4, -2, 4, 4, 4}, scene_channels::all};
    const auto planned = plan_scene_foliage(map, generation, scope);
    REQUIRE(std::holds_alternative<scene_foliage_window>(planned));
    const auto& window = std::get<scene_foliage_window>(planned);
    bool planning_clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto before = counted::live_bytes();
                                      const auto failed = [&] {
                                          const auto draft = plan_scene_foliage(map, generation, scope);
                                          const auto* failure = std::get_if<scene_foliage_window_failure>(&draft);
                                          return failure && failure->status == scene_status::out_of_memory;
                                      }();
                                      planning_clean &= counted::live_bytes() == before;
                                      return failed;
                                  });
    CHECK(planning_clean);
    const auto discovery = discover_scene(map, generation, window.dependency_scope, window.limits, window.demand(),
                                          scene_merge_mode::defer);
    REQUIRE(discovery.status == scene_status::ready);
    const auto foliage = std::make_shared<const scene_foliage_result>(
        acquire_scene_foliage(discovery, window.limits, std::span(window.chunks)));
    REQUIRE(foliage->status == scene_status::ready);
    const auto expanded = enumerate_effective_children(root, verified);
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(expanded));
    const auto context = build_effective_context(std::get<std::shared_ptr<const effective_enumeration>>(expanded));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_context>>(context));
    const auto baked = build_effective_product(std::get<std::shared_ptr<const effective_context>>(context));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_product>>(baked));
    const auto product = std::get<std::shared_ptr<const effective_product>>(baked);
    const auto install = [&] { return build_scene_foliage_kernel(window, product, foliage, {}); };
    const auto initial = install();
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_foliage_kernel>>(initial));
    const auto snapshot = std::get<std::shared_ptr<const scene_foliage_kernel>>(initial)->snapshot_id();

    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto before = counted::live_bytes();
                                      const auto failed = [&] {
                                          const auto draft = install();
                                          const auto* failure = std::get_if<scene_foliage_window_failure>(&draft);
                                          return failure && failure->status == scene_status::out_of_memory;
                                      }();
                                      clean &= counted::live_bytes() == before;
                                      return failed;
                                  });
    CHECK(clean);
    const auto repeated = install();
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_foliage_kernel>>(repeated));
    CHECK(std::get<std::shared_ptr<const scene_foliage_kernel>>(repeated)->snapshot_id() == snapshot);
}
