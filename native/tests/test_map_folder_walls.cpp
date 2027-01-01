#include "map_both_formats.hpp"
#include "map_loose_pieces.hpp"
#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "map_test_folder.hpp"

#include "worlddata/map/folder_names.hpp"
#include "worlddata/map/folder_read_files.hpp"
#include "worlddata/map/folder_scene_source.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <string>
#include <string_view>
#include <vector>

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

namespace {

/// The map in front of a window that a test of format 9 stores.
std::string map_of_window(const std::vector<std::string>& lines, std::string_view label) {
    std::string stored;
    for (const auto& line : lines) {
        if (line.starts_with("M\t"))
            stored = line;
        else if (line.starts_with("W\t") && map_prefab_inventory_trace::columns<51>(line, '\t')[2] == label)
            return canonical_line(map_prefab_inventory_trace::columns<3>(stored, '\t')[2]);
    }
    FAIL("no window " << label);
    return {};
}

} // namespace

TEST_SUITE_BEGIN("map_folder_walls");

TEST_CASE("a window over a row of houses on moved floors reads no more of a longer row") {
    // The houses stand 8 m apart, and each shares a wall with the next one.
    const auto lines = map_session::lines_of("fixtures/map/scene-windows-rows.tsv");
    const auto squares_read = [&](std::string_view label, int house) {
        const map_trace::scratch_folder place;
        const both_formats map(map_of_window(lines, label), place.path, models_of("shore"));
        const auto source = map.ten();
        const auto x = 512.0 + 8 * house;
        auto scope = scope_of({x + 0.5, -1.5, x + 1.5, -0.5}, scene_channels::all);
        scope.surfaces.limits.record_depth = 64;
        const auto answer = acquire_scene(scene_manifest{}, source, scope, {});
        REQUIRE(answer.scene);
        const auto wall = "house-" + std::to_string(house) + "-0-to-house-" + std::to_string(house + 1) + "-0";
        CHECK(answer.scene->surface_view().record_witness(wall) != nullptr);
        const auto files = source->files();
        return std::ranges::count(files.files, folder_kind::ground, [](const auto& row) { return row.file.kind; });
    };
    const auto few = squares_read("Houses50Middle", 24);
    CHECK(few < 50);
    CHECK(squares_read("Houses200Middle", 104) == few);
}

TEST_SUITE_END();
