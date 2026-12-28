#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/scene_demand.hpp"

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
