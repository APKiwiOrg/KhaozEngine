#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/water_scoped.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <filesystem>
#include <limits>
#include <ostream>

namespace {

using namespace map_prefab_inventory_trace;
constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr scene_scope window{{{}, {0.25F, 0.25F}, {0.5F, 0.5F}, {}, {}, roles, {}, {}},
                             {0.25, -128, 0.25, 0.5, 128, 0.5},
                             scene_channels::water};

struct fixture_assets {
    std::string_view label;
    const char* file;
};

scene_acquisition_result acquire_fixture(const open_map& map, const scene_scope& scope,
                                         fixture_assets fixture = {"river",
                                                                   "fixtures/map/prefab-inventory-files.json"}) {
    const auto assets = verify_assets(source(*map.lease().picture().root, fixture.label, fixture.file));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    auto result = acquire_scene(map, std::get<std::shared_ptr<const scene_generation>>(captured), scope);
    REQUIRE(result.scene);
    return result;
}

struct refusal_row {
    scoped_scene_status status;
    std::string_view capacity;
    std::string_view detail;
    bool complete;
    bool after_cells = false;
};

void empty_answer(const open_map& map, const scene_acquisition_result& scene, water_scoped_request request,
                  const scene_acquisition_limits& limits, const refusal_row& expected) {
    scene_acquisition_admission admission(limits);
    request.admission = &admission;
    std::optional<scene_acquisition_admission::optional_workspace> occupied_cache;
    if (expected.after_cells)
        occupied_cache.emplace(admission, nullptr, [](void*) noexcept {});
    {
        REQUIRE(scene.scene);
        const auto result =
            compile_water_scoped(map, *scene.scene, std::make_shared<const scene_witness>(scene.witness), request);
        CHECK(result.status == expected.status);
        CHECK(result.witness.acquired().complete_for_scope == expected.complete);
        CHECK(result.witness.requested().complete_for_scope == expected.complete);
        CHECK(result.acquired.empty());
        CHECK(result.visible.empty());
        CHECK(admission.counts().transient_bytes == 0);
        if (expected.detail.empty()) {
            CHECK(result.detail.empty());
        } else {
            CHECK(result.detail == expected.detail);
        }
        if (expected.capacity.empty()) {
            CHECK_FALSE(result.capacity);
        } else if (const auto& capacity = result.capacity; capacity) {
            CHECK(capacity->budget().view() == expected.capacity);
        } else {
            FAIL("the scoped refusal has no capacity finding");
        }
        if (expected.after_cells) {
            auto published = false;
            result.witness.acquired().rows[0].visit(
                [&](std::string_view kind, std::string_view) { published |= kind == "WaterCell"; });
            CHECK(published);
        }
        if (!expected.complete)
            CHECK(admission.counts().retained_bytes == 0);
    }
    CHECK(admission.counts().transient_bytes == 0);
    CHECK(admission.counts().retained_bytes == 0);
}

} // namespace

TEST_CASE("scoped water preserves its first refusal and releases empty results" *
          doctest::test_suite("map_water_scoped_refusals")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const scene_acquisition_limits limits;
    SUBCASE("candidate cells") {
        const auto acquired = acquire_fixture(*map, window);
        empty_answer(*map, acquired, {window, 1.F / 4096}, limits,
                     {scoped_scene_status::capacity_exceeded, {}, "water candidate cells", false});
    }
    SUBCASE("storage owners") {
        auto text = file("fixtures/map/maps/river/whole.json");
        constexpr std::string_view original = "\"tileSize\": 16,";
        const auto at = text.find(original);
        REQUIRE(at != std::string::npos);
        text.replace(
            at, original.size(),
            "\"tileSize\": 0.001953125, \"terrainOverrides\": {\"cellSize\": 0.00000095367431640625, \"tiles\": []},");
        const auto small_tiles = map_trace::opened(open_map::from_memory(text));
        auto narrow = window;
        narrow.surfaces.maximum = {0.2501F, 0.2501F};
        narrow.draw.max_x = narrow.draw.max_z = 0.2501;
        const auto acquired = acquire_fixture(*small_tiles, narrow);
        empty_answer(*small_tiles, acquired, {narrow}, limits,
                     {scoped_scene_status::capacity_exceeded, {}, "water storage cells", false});
    }
    SUBCASE("dependency missing outside the captured window") {
        map_trace::scratch_folder folder;
        constexpr auto fixture = "fixtures/map/water-scoped-missing-dependency.json";
        const auto text = file(fixture);
        const auto bundle = member_named(json_value::document(text), "files");
        if (!bundle) {
            FAIL("the stored water fixture has no files");
            return;
        }
        map_session::folder_files files;
        bundle->for_each_member([&](const raw_text& name, const json_value& content) {
            const auto path = name.decoded();
            const auto bytes = content.string().decoded();
            if (!path || !bytes) {
                FAIL("the stored fixture must use a path and a hexadecimal value");
                return;
            }
            files.emplace(*path, unhex(*bytes));
        });
        map_session::restore(folder.path, std::move(files));
        const auto tiled = map_trace::opened(open_map::from_folder(folder.path.string()));
        const scene_scope coast{{{}, {40.25F, 0.25F}, {42.25F, 0.75F}, {}, {}, roles, {}, {}},
                                {40.25, -100, 0.25, 42.25, 100, 0.75},
                                scene_channels::water};
        const auto acquired = acquire_fixture(*tiled, coast, {"packed-missing-dependency", fixture});
        REQUIRE(acquired.scene);
        constexpr auto vertical = std::numeric_limits<float>::max();
        const scene_scope leaf{{{}, {42.F, 0.F}, {44.F, 2.F}, {}, {}, roles, {}, {}},
                               {42, -vertical, 0, 44, vertical, 2},
                               scene_channels::water};
        const auto dependency = acquire_scene_dependencies(*tiled, *acquired.scene, leaf);
        CHECK(dependency.status == scoped_scene_status::missing);
        auto request = coast;
        request.surfaces.minimum.x = 42.05F;
        request.draw.min_x = 42.05;
        empty_answer(*tiled, acquired, {request}, limits, {scoped_scene_status::incomplete, {}, {}, false});
    }
    SUBCASE("occupied refinement has a capacity status without a scene capacity receipt") {
        const auto rows = map_session::lines_of("fixtures/map/water-scoped-generated.tsv");
        const auto packed = std::ranges::find_if(
            rows, [](std::string_view row) { return row.starts_with("scope\tpacked-turned-cave\t"); });
        REQUIRE(packed != rows.end());
        const auto cave = map_trace::opened(open_map::from_memory(columns<21>(*packed, '\t')[20]));
        const scene_scope narrow{{{}, {11.F, -7.F}, {13.F, -5.F}, {}, {}, roles, {}, {}},
                                 {11., -100., -7., 13., 100., -5.},
                                 scene_channels::water};
        const auto acquired =
            acquire_fixture(*cave, narrow, {"packed-turned-cave", "fixtures/map/water-scoped-files.json"});
        water_scoped_request request{narrow};
        request.limits.reads.pair_checks = 3;
        const auto result = compile_water_scoped(*cave, *acquired.scene,
                                                 std::make_shared<const scene_witness>(acquired.witness), request);
        CHECK(result.status == scoped_scene_status::capacity_exceeded);
        CHECK_FALSE(result.capacity);
        if (const auto& finding = result.finding; finding)
            CHECK(finding->budget().view() == "WaterDomainPairChecks");
        else
            FAIL("the occupied refinement lost its finding");
        CHECK(result.candidates == 4);
        CHECK(result.pair_checks == 15);
        CHECK(result.acquired.empty());
    }
    SUBCASE("incomplete parent") {
        auto acquired = acquire_fixture(*map, window);
        acquired.witness.complete_for_scope = false;
        empty_answer(*map, acquired, {window}, limits, {scoped_scene_status::incomplete, {}, {}, false});
    }
    SUBCASE("water channel disabled") {
        auto dry = window;
        dry.channels = scene_channels::terrain;
        const auto acquired = acquire_fixture(*map, dry);
        empty_answer(*map, acquired, {dry}, limits, {scoped_scene_status::complete_for_scope, {}, {}, true});
    }
    SUBCASE("prepared bytes during publication") {
        const scene_scope covering{{{}, {-1.75F, -1.75F}, {1.75F, 1.75F}, {}, {}, roles, {}, {}},
                                   {-1.75, -128, -1.75, 1.75, 128, 1.75},
                                   scene_channels::water};
        const auto acquired = acquire_fixture(*map, covering);
        const auto witness = std::make_shared<const scene_witness>(acquired.witness);
        scene_acquisition_admission unlimited(limits);
        scene_acquisition_admission::optional_workspace occupied_cache(unlimited, nullptr, [](void*) noexcept {});
        water_scoped_request request{covering, 0.5F};
        request.admission = &unlimited;
        const auto complete = compile_water_scoped(*map, *acquired.scene, witness, request);
        REQUIRE(complete.status == scoped_scene_status::complete_for_scope);
        REQUIRE_FALSE(complete.acquired.empty());
        const auto peak = unlimited.counts().peak_bytes;
        REQUIRE(peak > 0);
        auto reduced = limits;
        reduced.demand.prepared_bytes = static_cast<std::int64_t>(peak - 1);
        empty_answer(*map, acquired, request, reduced,
                     {scoped_scene_status::capacity_exceeded, "MaxPreparedBytes", {}, false, true});
    }
}
