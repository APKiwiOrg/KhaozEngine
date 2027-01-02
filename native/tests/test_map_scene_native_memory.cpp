#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_leased_ground.hpp"
#include "map_loose_pieces.hpp"
#include "map_open_folder.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/scene_generation.hpp"
#include "worlddata/map/scene_native.hpp"
#include "worlddata/map/scene_reach.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <cinttypes>
#include <cstdint>
#include <cstdio>
#include <ctime>
#include <span>
#include <string>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
namespace fs = map_trace::fs;

} // namespace

TEST_CASE("scene native acquisition reports allocation failures" *
          doctest::test_suite("map_scene_native_allocations")) {
    const auto folder = fs::path("fixtures/map/maps/river/whole.json");
    const auto document = map_trace::bytes_of(folder);
    const auto map = map_trace::opened(open_map::from_memory(document));
    const auto lease = std::make_shared<const map_lease>(map->lease());
    const auto ground = std::make_shared<const leased_ground>(lease);
    const auto& root = *lease->picture().root;
    constexpr patch_key_view key{"floor", 0, 0};
    const auto acquire = [&] {
        scene_native_work work;
        const auto answer = acquire_scene_native(ground, root, std::span(&key, 1), {}, work);
        if (const auto* failure = std::get_if<refusal>(&answer))
            return failure->reason == refusal_reason::out_of_memory;
        const auto* result = std::get_if<scene_native_input>(&answer);
        REQUIRE(result);
        REQUIRE_FALSE(result->patches.empty());
        return false;
    };
    REQUIRE_FALSE(acquire());
    khaoz::test::fail_each_allocation([] {}, acquire);
    CHECK_FALSE(acquire());
}

TEST_CASE("a scene charges what it keeps about links that stand in other patches" *
          doctest::test_suite("map_scene_native_allocations")) {
    constexpr std::size_t links = 20, owners = 9;
    const auto map =
        map_trace::opened(open_map::from_memory(map_trace::bytes_of("fixtures/map/maps/river/whole.json")));
    std::vector<record_ref> lines;
    lines.reserve(owners);
    for (std::size_t i = 0; i < owners; ++i)
        lines.push_back({"line", {"floor", 100 + static_cast<std::int64_t>(i), 0}});
    const std::vector<topology_record> records(links, {"stairs", vertical_link{{}, {}, {}, {}, lines}});
    surface_patch_view patch{};
    patch.key = {"floor", 0, 0};
    patch.records = records;
    const auto captured = scene_generation::capture(*map, test_folder::models_of("river"));
    const auto& source = std::get<std::shared_ptr<const scene_generation>>(captured);
    scene_native_ground scene;
    scene.source = source.get();
    const scene_acquisition_admission admission{scene_acquisition_limits{}};
    auto workspace = admission.begin();
    const auto none = [](patch_key_view) -> const surface_patch_view* { return nullptr; };
    scene_reach reach(scene, *source->ground(), none, &workspace);

    const auto before = khaoz::test::live_bytes();
    REQUIRE_FALSE(reach.counts(patch));
    const auto held = static_cast<std::uint64_t>(khaoz::test::live_bytes() - before);
    CHECK(held >= links * owners * 24);
    CHECK(held <= workspace.bytes());
    // C# charges this much for the same links.
    CHECK(workspace.bytes() <= links * (64 + 24 * owners));
}

TEST_CASE("measure a thousand selected native keys" * doctest::test_suite("map_scene_native_probe")) {
    std::vector<patch_key_view> keys;
    keys.reserve(1000);
    for (std::int64_t i = 0; i < 1000; ++i)
        keys.push_back({"floor", 3 * (i % 25), 3 * (i / 25)});
    const auto folder = map_trace::environment("KE_MAP_SCENE_NATIVE_PROBE").value_or("");
    REQUIRE_FALSE(folder.empty());
    const auto map = map_trace::opened(open_map::from_folder(folder));
    scene_native_limits limits;
    limits.patch_scopes = 1000;
    const auto acquire = [&](const char* pass) {
        scene_native_work work;
        const auto baseline = khaoz::test::live_bytes();
        khaoz::test::reset_peak_bytes();
        const auto cpu = std::clock();
        const auto start = std::chrono::steady_clock::now();
        auto answer = map_leased_ground::native(map->lease(), keys, limits, work);
        const auto microseconds =
            std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now() - start).count();
        const auto elapsed_cpu = static_cast<double>(std::clock() - cpu) / CLOCKS_PER_SEC;
        const auto bytes = khaoz::test::peak_bytes() - baseline;
        const auto* acquired = std::get_if<scene_native_input>(&answer);
        REQUIRE(acquired);
        CHECK(work.patch_scopes == static_cast<std::int32_t>(keys.size()));
        CHECK(acquired->patches.size() == keys.size());
        std::printf("pass=%s keys=%zu scopes=%d patches=%zu microseconds=%" PRId64
                    " cpu_seconds=%.6f additional_peak_bytes=%td\n",
                    pass, keys.size(), work.patch_scopes, acquired->patches.size(),
                    static_cast<std::int64_t>(microseconds), elapsed_cpu, bytes);
        return answer;
    };
    const auto first = acquire("fresh");
    if (map_trace::environment("KE_MAP_SCENE_NATIVE_PROBE_REPEAT").value_or("") == "1")
        static_cast<void>(acquire("retained"));
}
