#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/asset_manifest.hpp"
#include "worlddata/map/plant_compact_budget.hpp"
#include "worlddata/map/prefab_records.hpp"
#include "worlddata/map/scene_demand.hpp"
#include "worlddata/map/scene_foliage_kernel.hpp"
#include "worlddata/map/scene_owners.hpp"
#include "worlddata/map/scene_plant_chunk.hpp"
#include "worlddata/map/scene_roofs.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace {
using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;
} // namespace

TEST_CASE("a plant batch charges a shared text reference only once" *
          doctest::test_suite("map_scene_plant_chunk_allocations")) {
    const auto opened = open_map::from_file("fixtures/map/maps/shore/whole.json");
    const auto* map = std::get_if<std::unique_ptr<open_map>>(&opened);
    REQUIRE(map != nullptr);
    const auto layer_source = (*map)->lease().picture().root;
    const auto* authored = layer_source->foliage();
    REQUIRE(authored != nullptr);
    REQUIRE_FALSE(authored->layers.empty());
    const auto& layer = authored->layers.front();
    const std::string own_text(layer.id);
    asset_descriptor model;
    model.id = "tuft";
    const auto bytes = [&](std::string_view support) {
        plant_work work;
        const plant_limits limits;
        plant_compact_budget budget(layer, limits, work, scene_plant_limits{}.bytes);
        REQUIRE(budget.begin());
        REQUIRE(budget.sample(support, model));
        REQUIRE(budget.finish(1));
        return work.retained_bytes;
    };
    CHECK(bytes(layer.id) < bytes(own_text));
}

TEST_CASE("the index of the roof names keeps each text once and counts it" *
          doctest::test_suite("map_scene_generation_allocations")) {
    constexpr std::size_t length = 4096;
    std::array<std::string, 8> texts;
    std::vector<prefab_reference> names;
    for (std::size_t index = 0; index < texts.size(); ++index) {
        texts.at(index).assign(length, static_cast<char>('a' + index));
        names.push_back({"World", "Placement", texts.at(index)});
    }
    scene_owners owners;
    scene_scan scan({.metadata_bytes = 0});
    const auto before = counted::live_bytes();
    counted::reset_peak_bytes();
    scene_roof_names index;
    // Two buildings with the same names.
    index.add(names, owners, scan);
    index.add(names, owners, scan);
    prefab_set_records prefabs{};
    prefabs.transfers = {{"old", {{"Placement", "leaf"}, texts.front(), {}, false}, true},
                         {"old", {{"Placement", "leaf"}, texts.back(), {}, false}, false}};
    const auto made = index.finish(&prefabs, owners);
    // The object of a retired transfer is gone and no longer open.
    CHECK_FALSE(made.is_missing(texts.front()));
    CHECK(made.is_missing(texts.back()));
    const auto charged = scan.work(true);
    CHECK(charged.retained_bytes == 0);
    CHECK(charged.roof_name_bytes == static_cast<std::int64_t>(texts.size() * (64 + length)));
    // The rows of the sets around a text do not grow with it.
    constexpr std::size_t row = 256;
    CHECK(counted::peak_bytes() - before <=
          static_cast<std::ptrdiff_t>(charged.roof_name_bytes) + static_cast<std::ptrdiff_t>(texts.size() * row));
}

TEST_CASE("a map counts what it keeps of a room of a building that ends at its ground" *
          doctest::test_suite("map_scene_generation_allocations")) {
    std::ifstream file("fixtures/map/scene-windows-slots.tsv");
    std::string cellar;
    for (std::string line; cellar.empty() && std::getline(file, line);)
        if (constexpr std::string_view start = "M\tyard\t";
            line.starts_with(start) && line.find("cellar-cells") != std::string::npos)
            cellar = line.substr(start.size());
    constexpr std::string_view one_cell = "\"slotCells\":[0]";
    const auto place = cellar.find(one_cell);
    REQUIRE(place != std::string::npos);

    struct kept {
        std::int64_t counted;
        std::int64_t held;
    };
    const auto capture = [&](int cells) {
        std::string list = "\"slotCells\":[0";
        for (int cell = 1; cell < cells; ++cell)
            list += "," + std::to_string(cell);
        auto text = cellar;
        text.replace(place, one_cell.size(), list + "]");
        const auto map = map_trace::opened(open_map::from_memory(text));
        const auto verified = verify_assets(source(*map->lease().picture().root, "yard"));
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
        const auto assets = std::get<std::shared_ptr<const verified_assets>>(verified);
        const auto before = counted::live_bytes();
        const auto result = scene_generation::capture(*map, assets);
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(result));
        const auto held = static_cast<std::int64_t>(counted::live_bytes() - before);
        return kept{std::get<std::shared_ptr<const scene_generation>>(result)->work().footprint_bytes, held};
    };
    static_cast<void>(capture(1));
    const auto small = capture(1), large = capture(2000);
    CHECK(small.counted > 0);
    CHECK(large.held > small.held);
    CHECK(large.counted - small.counted >= large.held - small.held);
}

TEST_CASE("a refused capture drops its draft and the same map can be captured again" *
          doctest::test_suite("map_scene_generation_allocations")) {
    // The second map has a building that names a roof in a removed one.
    std::string path = "fixtures/map/maps/rooms/whole.json";
    float x = 0;
    SUBCASE("a map with rooms") {}
    SUBCASE("a map with a distant roof name") {
        path = "fixtures/map/placement-cell-roof-gone.json";
        x = 1010;
    }
    const auto opened = open_map::from_file(path);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto lease = map.lease();
    const auto verified =
        verify_assets(x == 0 ? source(*lease.picture().root, "rooms") : placement_union_graph(*lease.picture().root));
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
    scope.surfaces.minimum = {x - 2, -2};
    scope.surfaces.maximum = {x + 2, 2};
    scope.draw = {x - 2, -2, -2, x + 2, 2, 2};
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

TEST_CASE("a window chunk drops every interrupted draft and can retry on the same kernel" *
          doctest::test_suite("map_scene_plant_chunk_allocations")) {
    const auto opened = open_map::from_file("fixtures/map/maps/shore/whole.json");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto root = map.lease().picture().root;
    const auto assets = verify_assets(source(*root, "shore"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto verified = std::get<std::shared_ptr<const verified_assets>>(assets);
    const auto captured = scene_generation::capture(map, verified);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope scope{{{}, {-2, -2}, {4, 4}, {}, {}, roles, {}, {}}, {-2, -4, -2, 4, 4, 4}, scene_channels::all};
    const auto planned = plan_scene_foliage(map, std::get<std::shared_ptr<const scene_generation>>(captured), scope);
    REQUIRE(std::holds_alternative<scene_foliage_window>(planned));
    const auto& window = std::get<scene_foliage_window>(planned);
    const auto discovered = discover_scene(map, window.generation, window.dependency_scope, window.limits,
                                           window.demand(), scene_merge_mode::defer);
    REQUIRE(discovered.status == scene_status::ready);
    auto foliage = std::make_shared<scene_foliage_result>(
        acquire_scene_foliage(discovered, window.limits, std::span(window.chunks)));
    REQUIRE(foliage->status == scene_status::ready);
    const auto expanded = enumerate_effective_children(root, verified);
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(expanded));
    const auto context = build_effective_context(std::get<std::shared_ptr<const effective_enumeration>>(expanded));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_context>>(context));
    const auto baked = build_effective_product(std::get<std::shared_ptr<const effective_context>>(context));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_product>>(baked));
    const auto retained = build_scene_foliage_kernel(window, std::get<std::shared_ptr<const effective_product>>(baked),
                                                     std::move(foliage), {});
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_foliage_kernel>>(retained));
    const auto& kernel = *std::get<std::shared_ptr<const scene_foliage_kernel>>(retained);
    const auto generate = [&] { return generate_scene_plant_chunk(kernel, "deck", {}); };

    const auto begin = counted::scalar_allocations();
    const auto expected = generate();
    const auto allocations = counted::scalar_allocations() - begin;
    REQUIRE(expected.status == plant_status::complete);
    REQUIRE_FALSE(expected.columns.xs.empty());
    std::size_t refused = 0;
    for (std::size_t index = 0; index < allocations; ++index) {
        CAPTURE(index);
        const auto live = counted::live_bytes();
        counted::fail_allocation_after(index);
        {
            const auto batch = generate();
            const bool interrupted = !counted::allocation_failure_pending();
            counted::cancel_allocation_failure();
            REQUIRE(interrupted);
            if (batch.status == plant_status::complete) {
                CHECK(batch.digest == expected.digest);
                CHECK(batch.work == expected.work);
                CHECK(batch.columns.xs == expected.columns.xs);
            } else {
                ++refused;
                CHECK(batch.status == plant_status::capacity_exceeded);
                CHECK(batch.refusal == refusal_reason::out_of_memory);
                CHECK(batch.columns.xs.empty());
                CHECK(batch.digest.empty());
            }
        }
        CHECK(counted::live_bytes() == live);
    }
    CHECK(refused > 0);
    const auto retry = generate();
    CHECK(retry.status == expected.status);
    CHECK(retry.digest == expected.digest);
    CHECK(retry.work == expected.work);
    CHECK(retry.columns.xs == expected.columns.xs);
}
