#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_scene_window_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <memory>
#include <ostream>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace map_scene_trace;
using map_prefab_inventory_trace::columns;

/// Runs the windows of a file whose maps stand in front of them, each with the seats that its S row names.
void compare_stored_scenes(const char* file, std::size_t count) {
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
    std::vector<space_scope> seats;
    std::size_t cases = 0;
    for (const auto& line : map_session::lines_of(file)) {
        if (line.starts_with("S\t")) {
            seats = point_seats(columns<2>(line, '\t')[1]);
            continue;
        }
        if (line.starts_with("M\t")) {
            const auto row = columns<3>(line, '\t');
            map = map_trace::opened(open_map::from_memory(row[2]));
            generation = capture(*map, row[1]);
            continue;
        }
        const auto row = columns<51>(line, '\t');
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        const window_scope scope(row);
        const auto acquired = seats.empty() ? acquire_scene(*map, generation, scope.value)
                                            : acquire_scene(*map, generation, scope.value, {},
                                                            scene_acquisition_foliage{{{}, seats}, {}});
        compare_witness(acquired, row);
        REQUIRE(acquired.scene);
        compare_product(*acquired.scene, row);
        ++cases;
    }
    CHECK(cases == count);
}

} // namespace

TEST_CASE("a far patch that is read for one record refuses no scene" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-far-record.tsv", 12);
}

TEST_CASE("a scene that ends beside a patch shows all of it or nothing" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-border.tsv", 18);
}

TEST_CASE("seats and the window that they belong to hold the ground that each of them alone finds" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-seats.tsv", 2);
}

TEST_CASE("a view beyond its scene names the patch that the scene did not read whole" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto lines = map_session::lines_of("fixtures/map/scene-windows-border.tsv");
    const auto stored = columns<3>(lines.at(0), '\t');
    const auto row = columns<51>(lines.at(1), '\t');
    REQUIRE(row[2] == "WallFarBefore");
    const auto map = map_trace::opened(open_map::from_memory(stored[2]));
    const window_scope scope(row);
    const auto scene = acquire_scene(*map, capture(*map, stored[1]), scope.value).scene;
    REQUIRE(scene);
    auto wide = scope.value.surfaces;
    wide.maximum.x += 2;
    const std::array assets{scene->product().context().source().digest};
    const auto answer = std::visit(
        [&](const auto& source) { return acquire_effective(source, {.scope = wide, .asset_sha256 = assets}); },
        scene->product().source());
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(answer));
    const auto& view = std::get<std::shared_ptr<const scoped_acquisition>>(answer)->view();
    CHECK(view.status == space_acquire_status::incomplete);
    CHECK(std::ranges::any_of(view.unavailable, [](const auto& missing) {
        return missing.key == patch_key_view{"far", 20, 0} && missing.status == surface_patch_status::unloaded;
    }));
}
