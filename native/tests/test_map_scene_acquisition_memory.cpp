#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_preparation_inventory.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
#include <cinttypes>
#include <cstdio>
#include <ostream>

namespace {

using namespace map_prefab_inventory_trace;
constexpr std::array acquisition_roles{surface_role::support_floor, surface_role::ceiling,
                                       surface_role::paint_override};

struct test_scene {
    explicit test_scene(bool tiled, std::string_view name = "river") {
        const auto folder = std::string("fixtures/map/maps/").append(name);
        auto opened = tiled ? open_map::from_folder(folder + "/tiled") : open_map::from_file(folder + "/whole.json");
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        map = std::move(std::get<std::unique_ptr<open_map>>(opened));
        const auto lease = map->lease();
        auto assets = verify_assets(source(*lease.picture().root, name));
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
        auto capture =
            scene_generation::capture(*map, std::move(std::get<std::shared_ptr<const verified_assets>>(assets)));
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
        generation = std::move(std::get<std::shared_ptr<const scene_generation>>(capture));
    }

    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
};

scene_scope query(float min_x, float min_z, float max_x, float max_z) {
    scene_scope scope{};
    scope.channels = scene_channels::all;
    scope.draw = {min_x, -128, min_z, max_x, 128, max_z};
    scope.surfaces.minimum = {min_x, min_z};
    scope.surfaces.maximum = {max_x, max_z};
    scope.surfaces.roles = acquisition_roles;
    return scope;
}

} // namespace

TEST_CASE("an interrupted scene leaves the same generation ready for a complete acquisition" *
          doctest::test_suite("map_scene_acquisition_allocations")) {
    const test_scene scene(false);
    const auto scope = query(-1, -1, 2, 2);
    const auto run = [&] { return acquire_scene(*scene.map, scene.generation, scope); };
    const auto expected = run();
    REQUIRE(expected.scene);
    const auto clean = [&] {
        const auto answer = run();
        REQUIRE(answer.scene);
        CHECK(answer.status == expected.status);
        CHECK(answer.witness.scope_digest == expected.witness.scope_digest);
        CHECK(answer.scene->product().context().source().digest == expected.scene->product().context().source().digest);
    };
    khaoz::test::fail_each_allocation(clean, [&] {
        const auto attempt = run();
        if (attempt.status == scoped_scene_status::out_of_memory) {
            CHECK_FALSE(attempt.scene);
            CHECK(attempt.work.retained_bytes == 0);
            return true;
        }
        REQUIRE(attempt.scene);
        return false;
    });
}

TEST_CASE("measure one public scene acquisition" * doctest::test_suite("map_scene_acquisition_probe")) {
    const bool whole = map_trace::environment("KE_MAP_SCENE_ACQUISITION_PROBE").value_or("") == "whole";
    const test_scene scene(true, "cave");
    const auto& bounds = scene.generation->lease().picture().root->bounds();
    if (!bounds) {
        FAIL("Public scene has no world bounds");
        return;
    }
    const auto extent = *bounds;
    const auto scope =
        whole ? query(extent.min_x - 1, extent.min_z - 1, extent.max_x + 1, extent.max_z + 1) : query(2, 2.5F, 6, 3.5F);
    const auto start = std::chrono::steady_clock::now();
    const auto answer = acquire_scene(*scene.map, scene.generation, scope);
    const auto elapsed =
        std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now() - start).count();
    REQUIRE(answer.scene);
    CHECK((answer.status == scoped_scene_status::whole_world_complete) == whole);
    std::printf("scope=%s us=%" PRId64 " metadata=%" PRIu64 " visits=%" PRIu64 " required=%zu patches=%zu\n",
                whole ? "whole" : "window", static_cast<std::int64_t>(elapsed), answer.work.metadata_rows,
                answer.work.index_nodes_visited, answer.witness.required.size(), answer.scene->patches().size());
}

TEST_CASE("resident scenes account for their owned storage over authored patches" *
          doctest::test_suite("map_scene_acquisition_allocations")) {
    for (const std::string_view name : {"cave", "river", "rooms", "shore", "stacked", "yard"}) {
        CAPTURE(name);
        const test_scene captured(false, name);
        const auto scope = query(-8, -8, 16, 12);
        scene_acquisition_admission admission({});
        auto scene = acquire_scene(*captured.map, captured.generation, scope, {}, {}, &admission).scene;
        REQUIRE(scene);
        const auto counts = admission.counts();
        const auto excluded = scene_publication_excluded_bytes(*scene);
        const auto live = khaoz::test::live_bytes();
        scene.reset();
        CHECK(live - khaoz::test::live_bytes() <= static_cast<std::ptrdiff_t>(counts.retained_bytes + excluded));
        CHECK(counts.transient_bytes == 0);
        CHECK(admission.counts().retained_bytes == 0);
    }
}

TEST_CASE("only a window-owned patch uses a payload debit" * doctest::test_suite("map_scene_acquisition_allocations")) {
    for (const bool tiled : {false, true}) {
        CAPTURE(tiled);
        test_scene captured(tiled, "cave");
        scene_acquisition_admission admission({});
        const auto scope = query(-8, -8, 16, 12);
        auto result = acquire_scene(*captured.map, captured.generation, scope, {}, {}, &admission);
        REQUIRE(result.scene);
        const auto& view = result.scene->acquisition();
        REQUIRE_FALSE(view.view().reads.empty());
        const std::weak_ptr<const surface_patch> patch = view.patch_owner(view.view().reads.front().key);
        REQUIRE_FALSE(patch.expired());
        const auto counted_rows = scene_publication_inventory(*result.scene, result.witness);
        const auto charged = admission.counts().retained_bytes;
        CHECK(charged == result.work.retained_bytes);
        if (tiled) {
            CHECK(charged == counted_rows + 4592);
            auto second_patch = patch.lock();
            REQUIRE(second_patch);
            auto shared = admission.retain_patch(*captured.generation->lease().picture().root, *second_patch);
            REQUIRE(shared.ownership);
            CHECK(shared.charged_bytes == 0);
            captured.map.reset();
            result.scene.reset();
            CHECK(admission.counts().retained_bytes > 0);
            shared.ownership.reset();
            second_patch.reset();
        } else {
            CHECK(charged == counted_rows);
            result.scene.reset();
        }
        CHECK(patch.expired() == tiled);
        CHECK(admission.counts().retained_bytes == 0);
        CHECK(admission.counts().transient_bytes == 0);
    }
}
