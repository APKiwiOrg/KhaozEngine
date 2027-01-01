#include "map_both_formats.hpp"
#include "map_folder_copy.hpp"
#include "map_loose_pieces.hpp"
#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "map_test_folder.hpp"
#include "map_window_comparison.hpp"

#include "worlddata/map/folder_names.hpp"
#include "worlddata/map/folder_read_files.hpp"
#include "worlddata/map/folder_scene_source.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <memory>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

namespace {

/// The models that a map names, out of the folder of a public map.
std::shared_ptr<const verified_assets> models_named_by(const std::string& whole, std::string_view folder) {
    const auto map = map_trace::opened(open_map::from_memory(whole));
    auto verified = verify_assets(map_prefab_inventory_trace::source(*map->lease().picture().root, folder));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    return std::get<std::shared_ptr<const verified_assets>>(std::move(verified));
}

/// What a window takes of its map and what it costs, by the names of things, which do not change with their place.
struct taken {
    std::set<std::string> required;
    std::vector<std::string> ground;
    std::uint64_t searches = 0;
    std::int32_t patch_scopes = 0;

    friend bool operator==(const taken&, const taken&) = default;
    [[nodiscard]] bool holds(const std::string& name) const { return std::ranges::find(ground, name) != ground.end(); }
};

taken taken_from(const scene_acquisition_result& answer) {
    REQUIRE(answer.scene);
    taken found{{}, {}, answer.work.native_queries, answer.work.patch_scopes};
    for (const auto& row : answer.witness.required)
        found.required.insert(row.kind + " " + row.id);
    const auto view = answer.scene->surface_view();
    for (const auto& read : view.reads)
        found.ground.push_back(scene_patch_id(read.key) + (read.aside ? " for records" : ""));
    for (const auto& row : view.records)
        found.ground.emplace_back(row.reference.id);
    return found;
}

/// The map with its wall `far-wall` stored beside a third floor, which is moved too and which nothing near it names.
std::string with_wall_on_third_floor(std::string map) {
    const std::string_view start = R"({"type":"strip","id":"far-wall")", end = R"("materialId":1})";
    const auto from = map.find(start);
    REQUIRE(from != map.npos);
    const auto wall = map.substr(from, map.find(end, from) + end.size() - from);
    map = changed(std::move(map), {"," + wall, ""});
    map = changed(std::move(map), {R"({"type":"space","id":"moored")", wall + R"(,{"type":"space","id":"moored")"});
    const auto pose =
        R"(,{"kind":"Surface","ownerId":"mast","transform":{"x":2048,"y":0,"z":0,"yawRadians":0,"scale":1},)"
        R"("sourceDigest":")" +
        std::string(64, 'a') + R"("})";
    return changed(std::move(map), {R"(],"supportRecipe")", pose + R"(],"supportRecipe")"});
}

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

TEST_CASE("a window of a map folder takes a wall on moved floors as format 9 takes one on floors that stand still") {
    auto moved = canonical_line(read_bytes("fixtures/map/window-oracle/solid/seed-neither.json"));
    bool third_floor = false;
    SUBCASE("the wall is stored beside its upper line") {}
    SUBCASE("the wall is stored beside a third floor") { third_floor = true; }
    CAPTURE(third_floor);
    if (third_floor)
        moved = with_wall_on_third_floor(std::move(moved));
    // The lower line of the wall is moved 512 m and the upper one 640 m. Without that they stand at the same place.
    auto still = changed(moved, {R"("transform":{"x":-512,)", R"("transform":{"x":0,)"});
    still = changed(still, {R"("transform":{"x":-640,)", R"("transform":{"x":0,)"});
    if (third_floor)
        still = changed(still, {R"("transform":{"x":2048,)", R"("transform":{"x":0,)"});
    still = changed(changed(still, {R"("x":"513")", R"("x":"1")"}), {R"("x":"515")", R"("x":"3")"});
    still = changed(changed(still, {R"("x":"641")", R"("x":"1")"}), {R"("x":"643")", R"("x":"3")"});
    const map_trace::scratch_folder place, other;
    const both_formats map(moved, place.path, models_of("ledge")), twin(still, other.path, models_of("ledge"));
    struct sight {
        ground_box box;
        bool seen;
    };
    // Over the wall, twice beside it over the same patch, over the next patch and over no ground.
    for (const auto& [box, seen] : std::array<sight, 5>{{{{1.75, -1.25, 2.25, -0.75}, true},
                                                         {{3.5, -1.25, 4, -0.75}, true},
                                                         {{1.75, -4.25, 2.25, -3.75}, true},
                                                         {{1.75, 2.25, 2.25, 2.75}, false},
                                                         {{20, -20, 21, -19}, false}}}) {
        CAPTURE(box.min_x);
        CAPTURE(box.min_z);
        tally counts, still_counts;
        window_comparison(map, counts).product(box);
        window_comparison(twin, still_counts).product(box);
        // A search reads the third floor for the room that stands on it.
        CHECK(counts.unseen_walls == (seen && !third_floor ? 1 : 0));
        CHECK(counts.passed_walls == (seen && third_floor ? 1 : 0));
        CHECK(still_counts.unseen_walls + still_counts.passed_walls == 0);
        const auto scope = scope_of(box, scene_channels::all);
        const auto wanted = taken_from(acquire_scene(*twin.map, twin.nine, scope, {}));
        CHECK(wanted.holds("far-wall") == seen);
        CHECK(taken_from(acquire_scene(scene_manifest{}, map.ten(), scope, {})) == wanted);
        CHECK(taken_from(acquire_scene(scene_manifest{}, twin.ten(), scope, {})) == wanted);
    }
}

TEST_CASE("the comparison takes a wall for missed only over the ground of its window and only without its patch") {
    const map_trace::scratch_folder place;
    const auto whole = canonical_line(read_bytes("fixtures/map/scene-through-line-wall-beside.json"));
    const both_formats map(whole, place.path, models_named_by(whole, "rooms"));
    const scene_with_whole_boxes corrected(map);
    const map_walls walls(corrected.world(), map.nine);
    const auto over = scope_of({0.25, 0.75, 0.75, 1.25}, scene_channels::all);
    const auto away = scope_of({0.25, 40, 0.75, 40.5}, scene_channels::all);
    // The patch with the wall stores none of its lines.
    const patch_place holder{"patch-q", -2, 0};
    const auto found = walls.missed(over, {});
    CHECK(found.unseen == 1);
    CHECK(found.patches == std::set<patch_place>{holder, {"patch-r", -4, 0}});
    CHECK(walls.missed(over, {{}, {}, {holder}}).passed == 1);
    CHECK(walls.missed(over, {{}, {holder}, {holder}}).patches.empty());
    CHECK(walls.missed(away, {}).patches.empty());
}

TEST_CASE("only format 9 searches around a patch for the line of a wall alone") {
    const map_trace::scratch_folder place;
    const auto whole = canonical_line(read_bytes("fixtures/map/scene-through-line-wall-beside.json"));
    const both_formats map(whole, place.path, models_named_by(whole, "rooms"));
    tally counts;
    window_comparison(map, counts).product({0.25, 0.75, 0.75, 1.25});
    CHECK(counts.for_lines > 0);
    CHECK(counts.unseen_walls + counts.passed_walls == 0);
}

TEST_SUITE_END();
