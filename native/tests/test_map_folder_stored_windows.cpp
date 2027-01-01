#include "map_both_formats.hpp"
#include "map_loose_pieces.hpp"
#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_scene_window_trace.hpp"
#include "map_session_folder.hpp"
#include "map_test_folder.hpp"
#include "map_window_comparison.hpp"

#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_manifest.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <optional>
#include <set>
#include <string>
#include <string_view>

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;
using map_prefab_inventory_trace::columns;

namespace {

struct stored_windows {
    std::string_view file;
    std::size_t equal;
    std::size_t refused;
    std::size_t too_deep = 0;
};

/// Every house here has a floor that the map moves. A map folder reads their neighbours where they stand, and a search
/// counts each of them as one step deeper. Format 9 refuses the same houses on floors that stand still.
constexpr std::array waits_for_the_depth{std::string_view("Houses50First"),   std::string_view("Houses50Middle"),
                                         std::string_view("Houses50Last"),    std::string_view("Houses200First"),
                                         std::string_view("Houses200Middle"), std::string_view("Houses200Last"),
                                         std::string_view("Block8"),          std::string_view("Block12")};
constexpr std::string_view depth_issue = "https://github.com/APKiwiOrg/KhaozEngine/issues/2610";

std::string limit_of(const scene_acquisition_result& answer) {
    if (!answer.capacity)
        return "none";
    return std::string(answer.capacity->budget().view()) + " " + std::to_string(answer.capacity->actual_count()) + "/" +
           std::to_string(answer.capacity->limit());
}

std::string told(const scene_acquisition_result& answer) {
    return std::to_string(static_cast<int>(answer.status)) + (answer.detail ? " " + whole_text(*answer.detail) : "");
}

/// Floors so far out that a map folder has no square for them, so the converter refuses their maps.
bool beyond_the_world(std::string_view label) {
    constexpr std::array far{std::string_view("FloorFarOut"), std::string_view("FineFloorFarOut"),
                             std::string_view("TurnedFloorFarOut"), std::string_view("CaveFarOut"),
                             std::string_view("CaveFarOutByItsFloors")};
    return std::ranges::find(far, label) != far.end();
}

/// Opens every window of a file in both formats, each in the map that stands in front of it.
void compare_stored_windows(const stored_windows& wanted, tally& counts) {
    std::size_t equal = 0, refused = 0, too_deep = 0;
    std::string map_row;
    std::optional<map_trace::scratch_folder> place;
    std::optional<both_formats> map;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-windows-" + std::string(wanted.file) + ".tsv")) {
        if (line.starts_with("M\t")) {
            map_row = line;
            map.reset();
            continue;
        }
        if (!line.starts_with("W\t"))
            continue;
        const auto row = columns<51>(line, '\t');
        CAPTURE(row[2]);
        if (beyond_the_world(row[2]))
            continue;
        if (!map) {
            const auto stored = columns<3>(map_row, '\t');
            place.emplace();
            map.emplace(canonical_line(stored[2]), place->path, models_of(stored[1]));
        }
        const map_scene_trace::window_scope window(row);
        const auto& draw = window.value.draw;
        const ground_box box{draw.min_x, draw.min_z, draw.max_x, draw.max_z};
        const auto scope = scope_of(box, scene_channels::all);
        const auto nine = acquire_scene(*map->map, map->nine, scope, {});
        if (std::ranges::find(waits_for_the_depth, row[2]) != waits_for_the_depth.end()) {
            CAPTURE(depth_issue);
            CHECK(limit_of(nine) == (row[2] == "Block12" ? "MaxPageReads 129/128" : "none"));
            CHECK(limit_of(acquire_scene(scene_manifest{}, map->ten(), scope, {})) == "MaxRecordDepth 9/8");
            ++too_deep;
            continue;
        }
        if (!nine.scene) {
            CHECK(told(acquire_scene(scene_manifest{}, map->ten(), scope, {})) == told(nine));
            ++refused;
            continue;
        }
        window_comparison(*map, counts).product(box);
        ++equal;
    }
    CHECK(equal == wanted.equal);
    CHECK(refused == wanted.refused);
    CHECK(too_deep == wanted.too_deep);
}

} // namespace

TEST_CASE("the windows that the tests of format 9 store are equal in a map folder" *
          doctest::test_suite("map_folder_stored_windows")) {
    tally counts;
    for (const auto& file : std::array<stored_windows, 7>{{{"border", 20, 0},
                                                           {"far-record", 21, 0},
                                                           {"parted", 0, 4},
                                                           {"porch", 16, 0},
                                                           {"rows", 10, 2, 8},
                                                           {"seats", 2, 0},
                                                           {"tower", 6, 0}}}) {
        CAPTURE(file.file);
        compare_stored_windows(file, counts);
    }
    MESSAGE(counts.products << " products, " << counts.by_place << " with a patch more because of a moved floor, "
                            << counts.unseen_walls << " missed walls, " << counts.passed_walls
                            << " that only a search passes, " << counts.for_lines << " patches for the line of a wall, "
                            << counts.held_text());
    counts.require_every_kind();
    CHECK(counts.by_place > 0);
    CHECK(counts.for_lines > 0);
}
