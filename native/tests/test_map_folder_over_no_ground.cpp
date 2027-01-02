#include "map_both_formats.hpp"
#include "map_folder_copy.hpp"
#include "map_loose_pieces.hpp"
#include "map_moved_ground.hpp"
#include "map_test_folder.hpp"
#include "map_wide_ground.hpp"
#include "map_window_comparison.hpp"

#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/folder_page_set.hpp"
#include "worlddata/map/resource_pose.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_dependency_store.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scene_native.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <functional>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

namespace {

using names = std::set<std::string>;

/// The records that a window of the folder holds. It reads everything anew, or has the source of an earlier window.
names records_in(const both_formats& map, const ground_box& box, std::shared_ptr<const scene_source> earlier = {}) {
    const auto answer = acquire_scene(scene_manifest{}, earlier ? std::move(earlier) : map.ten(),
                                      scope_of(box, scene_channels::all), {});
    CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::complete_for_scope));
    REQUIRE(answer.scene);
    names found;
    for (const auto& row : answer.scene->surface_view().records)
        found.emplace(row.reference.id);
    return found;
}

std::string named(std::string_view id, const std::string& key) {
    return R"({"id":")" + std::string(id) + R"(","anchor":)" + key + "}";
}

std::string space(std::string_view id, const std::string& kind_and_parent) {
    return R"({"type":"space","id":")" + std::string(id) + R"(","kind":)" + kind_and_parent +
           R"(,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]})";
}

/// A line at a height of its own, because no ground lies under it.
std::string line_at(const std::string& id, const std::string& key,
                    const std::vector<std::pair<std::int32_t, std::int32_t>>& points, int height = 0) {
    const auto line =
        changed(chain(id, key, points), {R"("kind":0,"sourcePatch":)" + key, R"("kind":1,"sourcePatch":null)"});
    return changed_everywhere(line, {R"("heightUnits":null)", R"("heightUnits":)" + std::to_string(height)});
}

using renaming = std::pair<std::string, std::string>;

/// Puts other names into a text, in the order in which they stand there.
std::string renamed(std::string_view text, const std::vector<renaming>& names) {
    std::string made;
    for (const auto& [from, to] : names) {
        const auto at = text.find(from);
        REQUIRE(at != text.npos);
        made.append(text.substr(0, at)).append(to);
        text.remove_prefix(at + from.size());
    }
    return made.append(text);
}

/// How a window ends, and what its rooms and its ground say about it.
std::string ending(const scene_manifest& manifest, const std::shared_ptr<const scene_source>& source,
                   const ground_box& box) {
    const auto scope = scope_of(box, scene_channels::all);
    const auto answer = acquire_scene(manifest, source, scope, {});
    auto text = "status " + std::to_string(static_cast<int>(answer.status));
    for (const auto* error : {&answer.detail, &answer.capacity})
        if (*error)
            text.append(", ").append(whole_text(**error));
    if (answer.scene)
        for (const auto& line : product_of(manifest, source, scope, answer).lines)
            if (line.starts_with("rooms ") || line.starts_with("no triangles "))
                text.append(", ").append(line);
    return text;
}

struct room_ring {
    std::string_view room;
    std::string_view home;
    std::string_view parent;
    /// The members rects and rings.
    std::string_view outline;
};

std::string ring(const room_ring& of) {
    return R"({"type":"prism","id":")" + std::string(of.room) + R"(-domain","payloadVersion":1,"space":)" +
           named(of.room, std::string(of.home)) + R"(,"parent":)" + std::string(of.parent) +
           R"(,"instanceId":"","storeyId":"one","footprint":{"frame":{"cellUnitMetres":{"numerator":1,)"
           R"("denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ",)"
           R"("datum":"WorldY0"},)" +
           std::string(of.outline) + R"(},"lowerY":1,"upperY":3.5})";
}

/// The ground lies 28 to 36 m south in the squares 0 and 1, with a hole in square 0. Everything else stands over no
/// ground or is stored in a patch far away that no window meets.
std::vector<ground_strip> records_over_no_ground() {
    const auto far = patch_key("floor", 6, -1), lone = patch_key("floor", 8, -1), near = patch_key("floor", 0, -1),
               next = patch_key("floor", 1, -1);
    const auto outside = named("outside", far), hall = named("hall", far);
    const auto inner = [](const std::string& parent) { return R"(2,"parent":)" + parent; };
    const auto point = [](int x) {
        return R"({"surfaceId":"floor","address":{"x":")" + std::to_string(x) + R"(","z":"-12","d":1}})";
    };
    const auto cell = [](int x, int z) { return "[" + std::to_string((63 - z) * 64 + x) + "]"; };
    // The first ring that names the storey has to stand where the storey does.
    ground_strip first{"floor", 0};
    first.records = {
        space("den", inner(outside)),
        ring({"den", near, outside, R"("rects":[{"minX":"0","minZ":"-63","maxX":"1","maxZ":"-62"}],"rings":[])"})};
    first.cells.hole = 5 * 64 + 20;
    ground_strip holder{"floor", 6};
    holder.records = {
        line_at("door-sill", far, {{40, -12}, {41, -12}}), line_at("stair-line", far, {{30, -12}, {34, -12}}),
        line_at("wall-foot", far, {{10, -12}, {14, -12}}), line_at("wall-head", far, {{10, -12}, {14, -12}}, 300),
        space("hall", inner(outside)),
        // The ring has a notch to the south and the east.
        ring(
            {"hall", far, outside,
             R"("rects":[],"rings":[{"vertices":[{"x":"60","z":"-20","d":1},{"x":"70","z":"-20","d":1},{"x":"70","z":"-18","d":1},)"
             R"({"x":"62","z":"-18","d":1},{"x":"62","z":"-10","d":1},{"x":"60","z":"-10","d":1}]}])"}),
        R"({"type":"opening","id":"hole","patch":)" + near + ",\"slotCells\":" + cell(20, 30) + "}",
        R"({"type":"portal","id":"door","fromSpace":)" + outside + R"(,"toSpace":)" + hall + R"(,"interval":[)" +
            point(40) + "," + point(41) + R"(],"bandBottom":)" + named("door-sill", far) + R"(,"bandTop":null})",
        R"({"type":"link","id":"stairs","upperSpace":)" + outside + R"(,"lowerSpace":)" + outside +
            R"(,"openings":[],"portals":[],"geometryOwners":[)" + named("stair-line", far) + "]}",
        R"({"type":"strip","id":"wall","lowerChain":)" + named("wall-foot", far) + R"(,"upperChain":)" +
            named("wall-head", far) + R"(,"facing":2,"materialId":1})",
        space("outside", R"(1,"parent":null)"),
        R"({"type":"footprint","id":"yard-cells","space":)" + outside + ",\"lattice\":" + next +
            ",\"slotCells\":" + cell(20, 30) +
            R"(,"lower":{"kind":0,"surfaceId":"floor","opening":null},)"
            R"("upper":{"kind":3,"surfaceId":null,"opening":null}})"};
    // Two rooms in a patch that nothing else names. One lies over the ground of square 0, the other one is turned.
    ground_strip alone{"floor", 8};
    alone.records = {
        space("loft", inner(outside)),
        ring({"loft", lone, outside, R"("rects":[{"minX":"5","minZ":"-34","maxX":"9","maxZ":"-30"}],"rings":[])"}),
        space("tent", inner(outside)),
        ring({"tent", lone, outside, R"("rects":[{"minX":"0","minZ":"-4","maxX":"4","maxZ":"0"}],"rings":[])"})};
    alone.transforms = {transform_row("Record", "tent-domain", {100, 0, 10, 0.78539816339744828, 1})};
    return {first, {"floor", 1}, holder, alone, {"moved", 0}};
}

/// The box of half a metre around the place to which the turned room takes a point of its own.
ground_box in_the_tent(double x, double z) {
    const khaoz::fp::FpScope scope;
    const auto placed = place_point(scope, effective_transform{100, 0, 10, 0.78539816339744828, 1}, {x, 0, z});
    REQUIRE(std::holds_alternative<posed_point>(placed));
    const auto& at = std::get<posed_point>(placed);
    return {at.x - 0.25, at.z - 0.25, at.x + 0.25, at.z + 0.25};
}

} // namespace

TEST_SUITE_BEGIN("map_folder_over_no_ground");

TEST_CASE("a window of a map folder holds every record that touches it, whatever ground lies there") {
    const moved_ground made({512, 0, 0, 0, 1}, records_over_no_ground(), {}, "one");
    const both_formats map(made);
    const names hall{"hall", "hall-domain", "outside"};
    // A window on the ground of a patch has all records of that patch.
    const names own{"den", "den-domain", "hole", "outside"};
    struct sight {
        std::string_view what;
        ground_box box;
        names held;
        /// Format 9 finds such a record by the patch that it names.
        bool missed = true;
    };
    const auto with = [](names all, const names& more) {
        all.insert(more.begin(), more.end());
        return all;
    };
    const sight sights[]{
        {"a wall", {11, 11.5, 12, 12.5}, {"wall", "wall-foot", "wall-head"}},
        {"the end of a wall on the border", {14, 11.5, 15, 12.5}, {"wall", "wall-foot", "wall-head"}},
        {"a wall that ends a centimetre before", {14.01, 11.5, 15, 12.5}, {}},
        {"stairs", {31, 11.5, 32, 12.5}, {"stairs", "stair-line", "outside"}},
        {"a door", {40.25, 11.5, 40.75, 12.5}, with(hall, {"door", "door-sill"})},
        {"an opening", {20.25, 30.25, 20.75, 30.75}, own, false},
        {"cells of a room", {84.25, 30.25, 84.75, 30.75}, {"yard-cells", "outside"}, false},
        {"a room", {60.5, 12, 61.5, 13}, hall},
        {"the notch of a room", {64, 11, 68, 15}, {}},
        {"the border of a room", {56, 12, 60, 13}, {}},
        {"a point in a room", {61, 12, 61, 12}, hall},
        {"a turned room", in_the_tent(2, 2), {"tent", "tent-domain", "outside"}},
        {"the corner of the box of a turned room", in_the_tent(-1.5, 2), {}},
        {"a room over the ground of another patch", {6, 31, 7, 32}, with(own, {"loft", "loft-domain"})},
        {"that ground beside the room", {22, 31, 23, 32}, own, false},
        {"nothing", {25, 2, 26, 3}, {}}};
    for (const auto& [what, box, held, missed] : sights) {
        CAPTURE(what);
        CHECK(records_in(map, box) == held);
        tally counts;
        window_comparison(map, counts).product(box);
        CHECK((counts.over_no_ground > 0) == (missed && !held.empty()));
        CHECK(counts.unseen_walls + counts.passed_walls == 0);
    }
}

TEST_CASE("a window holds a wall and stairs on a moved floor whose own ground lies elsewhere") {
    // The strip, its lines and the ground below belong to three floors. The lines of the wall are a metre long.
    const auto seed = canonical_line(read_bytes("fixtures/map/window-oracle/solid/seed-unread-moved-wall.json"));
    const auto f2 = R"({"surfaceId":"f2","slotX":"26","slotZ":"1"})";
    const auto stairs = space("outside", R"(1,"parent":null)") + R"(,{"type":"link","id":"stairs","upperSpace":)" +
                        named("outside", f2) + R"(,"lowerSpace":)" + named("outside", f2) +
                        R"(,"openings":[],"portals":[],"geometryOwners":[)" + named("wall-2-0", f2) + "]},";
    auto whole = changed(seed, {R"({"type":"strip","id":"wall-2-0")", stairs + R"({"type":"strip","id":"wall-2-0")"});
    const auto f0 = std::string(canonical_items(value_of(whole, "surfaces")).front());
    whole = changed(whole, {f0, f0 + "," + changed(f0, {R"("id":"f0")", R"("id":"ground")"})});
    double wall_at = 0, moved_by = 0;
    SUBCASE("it stands over nothing and touches the ground of another floor in one point") {
        wall_at = 511;
        moved_by = -139;
    }
    SUBCASE("it stands over the ground of another floor") {
        wall_at = 512;
        moved_by = -138;
    }
    CAPTURE(wall_at);
    whole = changed(whole, {R"("transform":{"x":-130,)", R"("transform":{"x":)" + json_number(moved_by) + ","});
    // The ground begins at x 512 and lies from 0 to 4 m south.
    const auto last = std::string(canonical_items(value_of(whole, "surfacePatches")).back());
    whole = changed(whole, {last, last + "," + patch_text(patch_key("ground", 8, -1), {60, 4}, {})});
    const map_trace::scratch_folder place;
    const both_formats map(whole, place.path, models_named_by(whole, "shore"));
    for (const auto& [from, to] : {std::pair{0.25, 0.75}, {-0.5, 0.25}, {0.75, 1.5}, {-0.5, 1.5}}) {
        CAPTURE(from);
        const ground_box box{wall_at + from, 1.75, wall_at + to, 2.25};
        const auto held = records_in(map, box);
        for (const auto* id : {"stairs", "wall-2-0", "high-0-1", "low-0-1", "outside"})
            CHECK(held.contains(id));
        tally counts;
        window_comparison(map, counts).product(box);
        // The window looks a cell further and meets the ground, so the wall and the stairs count as walls. The two
        // lines of the wall come on top.
        CHECK(counts.unseen_walls + counts.passed_walls == 2);
        CHECK(counts.over_no_ground == 2);
    }
}

TEST_CASE("a wall and stairs over no ground are found when their lines lie in other patches and on a moved floor") {
    const auto holder = patch_key("floor", 6, -1), lines = patch_key("floor", 10, -1),
               beyond = patch_key("floor", 12, -1);
    const auto on_moved = [](const std::string& line) {
        return changed_everywhere(line, {R"("vertex":{"surfaceId":"floor")", R"("vertex":{"surfaceId":"moved")"});
    };
    const auto wall = [](const std::string& id, const std::string& lower, const std::string& upper) {
        return R"({"type":"strip","id":")" + id + R"(","lowerChain":)" + lower + R"(,"upperChain":)" + upper +
               R"(,"facing":2,"materialId":1})";
    };
    ground_strip stores_things{"floor", 6}, stores_lines{"floor", 10}, stores_landing{"floor", 12};
    stores_things.records = {
        wall("fence", named("foot", lines), named("head", lines)), space("outside", R"(1,"parent":null)"),
        R"({"type":"link","id":"steps","upperSpace":)" + named("outside", holder) + R"(,"lowerSpace":)" +
            named("outside", holder) + R"(,"openings":[],"portals":[],"geometryOwners":[)" + named("foot", lines) +
            "," + named("landing", beyond) + "]}"};
    stores_lines.records = {on_moved(line_at("foot", lines, {{-272, -12}, {-268, -12}})),
                            on_moved(line_at("head", lines, {{-272, -12}, {-268, -12}}, 300))};
    stores_landing.records = {line_at("landing", beyond, {{30, -12}, {31, -12}})};
    std::vector<ground_strip> strips{stores_things, stores_lines, stores_landing};
    bool near_by = true, named_by_ground = false;
    SUBCASE("the moved floor has no patch near them") { near_by = false; }
    SUBCASE("the moved floor has a patch in the square of the window") {}
    SUBCASE("the ground under the window names the moved floor too") {
        named_by_ground = true;
        // It lies 0 to 11 m south and ends one metre beside the wall. The window has to follow two names to the floor.
        const auto elsewhere = patch_key("floor", 14, -1);
        ground_strip under{"floor", 3}, names_floor{"floor", 14};
        under.cells = {53, 11};
        under.records = {wall("quay", named("seam", elsewhere), named("brow", elsewhere))};
        names_floor.records = {on_moved(line_at("brow", elsewhere, {{-300, -5}, {-299, -5}}, 300)),
                               on_moved(line_at("seam", elsewhere, {{-300, -5}, {-299, -5}}))};
        strips.insert(strips.begin(), under);
        strips.push_back(names_floor);
    }
    CAPTURE(near_by);
    CAPTURE(named_by_ground);
    if (near_by)
        for (const auto slot : {-5, -4})
            strips.push_back({"moved", slot});
    strips.push_back({"moved", 0});
    const moved_ground made({512, 0, 0, 0, 1}, strips);
    const both_formats map(made);
    const ground_box box{241, 10.5, 242, 12.5};
    // The stairs stand in both windows, and the second one knows from the first one where.
    const auto source = map.ten();
    const names steps{"steps", "foot", "landing", "outside"};
    auto both = steps;
    both.insert({"fence", "head"});
    if (named_by_ground)
        both.insert({"quay", "seam", "brow"});
    CHECK(records_in(map, box, source) == both);
    CHECK(records_in(map, {30.25, 11.5, 30.75, 12.5}, source) == steps);
    tally counts;
    window_comparison(map, counts).product(box);
    CHECK(counts.over_no_ground == 4);

    // Only a floor that the window knows from its own ground is asked for patches near it, as in format 9.
    const auto scope = scope_of(box, scene_channels::all);
    const auto nine = searches_of(*map.map, map.nine, scope), ten = searches_of(scene_manifest{}, map.ten(), scope);
    const patch_place beside{"moved", -5, -1};
    CHECK(nine.seen.contains(beside) == named_by_ground);
    CHECK(ten.seen.contains(beside) == named_by_ground);
    CHECK(ten.required.contains("Patch moved/-5/-1") == named_by_ground);
    const auto free_nine = acquire_scene(*map.map, map.nine, scope, {}),
               free_ten = acquire_scene(scene_manifest{}, map.ten(), scope, {});
    // The wall and its lines lie in three patches, and nothing else comes on top of format 9.
    scene_acquisition_limits exact{
        {.selected_resources = static_cast<std::int32_t>(free_nine.witness.required.size()) + 3},
        free_nine.work.patch_scopes,
        static_cast<std::int32_t>(free_ten.work.prepared_faces)};
    CHECK(acquire_scene(scene_manifest{}, map.ten(), scope, exact).scene != nullptr);
    --exact.demand.selected_resources;
    CHECK(acquire_scene(scene_manifest{}, map.ten(), scope, exact).capacity.has_value());
}

TEST_CASE("a patch that is read for a record over no ground is searched by nobody and brings nothing else") {
    const moved_ground made({512, 0, 0, 0, 1}, records_over_no_ground(), {}, "one");
    const both_formats map(made);
    for (const auto& box : {ground_box{11, 11.5, 12, 12.5}, {60.5, 12, 61.5, 13}, in_the_tent(2, 2)}) {
        CAPTURE(box.min_x);
        const auto searches = searches_of(scene_manifest{}, map.ten(), scope_of(box, scene_channels::all));
        CHECK(searches.around.empty());
        CHECK(searches.whole.empty());
        CHECK(searches.seen.size() == (box.min_x > 90 ? 2 : 1));
    }
}

TEST_CASE("a patch that is read for one record does not give a window the transform of another") {
    const moved_ground made({512, 0, 0, 0, 1}, records_over_no_ground(), {}, "one");
    const both_formats map(made);
    const auto transforms_in = [&](const ground_box& box) {
        const auto scope = scope_of(box, scene_channels::all);
        const auto source = map.ten();
        names found;
        for (const auto& line : product_of({}, source, scope, acquire_scene({}, source, scope, {})).lines)
            if (const auto end = line.find(" Record pose "); end != line.npos)
                found.insert(line.substr(0, end));
        return found;
    };
    // Both rooms stand in the same patch, and only one of them is turned.
    CHECK(transforms_in({6, 31, 7, 32}).empty());
    CHECK(transforms_in(in_the_tent(2, 2)) == names{"tent-domain"});
}

TEST_CASE("a window holds what touches a patch that only the search around a moved floor reads") {
    // The ground of the early floor meets that of the patch beside it at z 4. The wall and the room touch that patch
    // alone, and are stored in a third one.
    const auto seed = canonical_line(read_bytes("fixtures/map/window-oracle/solid/seed-unread-moved-wall.json"));
    const auto f0 = std::string(canonical_items(value_of(seed, "surfaces")).front());
    const auto floor_named = [&](const std::string& id) {
        return changed(f0, {R"("id":"f0")", R"("id":")" + id + "\""});
    };
    bool moved = true;
    SUBCASE("the early floor has a transform, and format 9 looks for it elsewhere") {}
    SUBCASE("the early floor stands still") { moved = false; }
    CAPTURE(moved);
    const auto early = patch_key("early", moved ? 0 : 8, -1), beside = patch_key("ground", 8, -1),
               far = patch_key("ground", 12, -1);
    const auto outside = named("outside", far);
    const auto wall = R"({"type":"strip","id":"wall","lowerChain":)" + named("foot", far) + R"(,"upperChain":)" +
                      named("head", far) + R"(,"facing":2,"materialId":1})";
    const auto cells = R"({"type":"footprint","id":"cells","space":)" + named("yard", beside) +
                       ",\"lattice\":" + beside +
                       R"(,"slotCells":[3840,3841],"lower":{"kind":0,"surfaceId":"ground","opening":null},)"
                       R"("upper":{"kind":3,"surfaceId":null,"opening":null}})";
    auto whole =
        changed(seed, {value_of(seed, "surfaces"), "[" + floor_named("early") + "," + floor_named("ground") + "]"});
    whole = changed(whole, {value_of(whole, "nativeResourceTransforms"),
                            moved ? "[" + transform_row("Surface", "early", {480, 0, 0, 0, 1}) + "]" : "[]"});
    whole = changed(
        whole, {value_of(whole, "surfacePatches"),
                "[" + patch_text(early, {56, 4}, {}) + "," +
                    patch_text(beside, {60, 4}, {cells, space("yard", R"(1,"parent":null)")}) + "," +
                    patch_text(far, {60, 4},
                               {line_at("foot", far, {{540, -2}, {542, -2}}),
                                line_at("head", far, {{540, -2}, {542, -2}}, 300),
                                space("outside", R"(1,"parent":null)"), space("room", "2,\"parent\":" + outside),
                                ring({"room", far, outside,
                                      R"("rects":[{"minX":"546","minZ":"-3","maxX":"548","maxZ":"-1"}],"rings":[])"}),
                                wall}) +
                    "]"});
    whole = changed(whole, {R"("supportRecipe":)",
                            R"("buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],)"
                            R"("markers":[],"storeys":[{"payloadVersion":1,"id":"one","name":"Ground floor",)"
                            R"("instanceId":null}]},"supportRecipe":)"});
    const map_trace::scratch_folder place;
    const both_formats map(whole, place.path, models_named_by(whole, "shore"));
    const patch_place left_out{"ground", 8, -1};
    const auto world = scene_with_whole_boxes(map).world();
    for (const auto* id : {"wall", "room", "room-domain"})
        CHECK(world->surface_view().record_witness(id) != nullptr);
    struct window {
        ground_box box;
        names things;
        bool near_early;
    };
    // The wall and the room lie over the first window, the wall over the second one and neither over the third one. The
    // last one lies beside the squares of the moved floor.
    for (const auto& [box, things, near_early] :
         {window{{511, -1, 550, 9}, {"wall", "room", "room-domain"}, true}, window{{513, 1, 541, 4.5}, {"wall"}, true},
          window{{511, -1, 530, 9}, {"wall"}, true},
          window{{546, 1, 570, 3}, {"wall", "room", "room-domain"}, false}}) {
        CAPTURE(box.min_x);
        CAPTURE(box.max_x);
        const auto scope = scope_of(box, scene_channels::all);
        const auto nine = searches_of(*map.map, map.nine, scope), ten = searches_of(scene_manifest{}, map.ten(), scope);
        CHECK(nine.around.contains(left_out) == (moved || !near_early));
        CHECK(ten.around.contains(left_out) == !near_early);
        const auto held = records_in(map, box);
        for (const auto& id : things)
            CHECK(held.contains(id));
        tally counts;
        window_comparison(map, counts).product(box);
        CHECK(counts.met_there == (moved && near_early ? 1 : 0));
    }
}

/// A map in whose ground names lead back or nowhere. The writer makes no such map, so the finished files change.
struct damaged_ground {
    /// The records of each patch of the floor, from its square on, and the other names that are put into them.
    std::vector<std::vector<std::string>> records;
    std::vector<std::vector<renaming>> names;

    [[nodiscard]] std::vector<ground_strip> strips() const {
        std::vector<ground_strip> strips;
        for (std::size_t n = 0; n < records.size(); ++n) {
            auto& strip = strips.emplace_back(ground_strip{"floor", 6 + static_cast<std::int32_t>(n)});
            strip.records = records[n];
        }
        strips.push_back({"moved", 0});
        return strips;
    }
    void damage(const moved_ground& map) const {
        for (std::size_t n = 0; n < names.size(); ++n)
            map.damage({6 + static_cast<std::int32_t>(n), 0},
                       [&](const std::string& text) { return renamed(text, names[n]); });
    }
};

constexpr ground_box damaged_ground_box{400, 30, 401, 31};

/// Both formats end a window beside such records, in the next square and on the ground of their patch in the same way.
void ends_alike(const both_formats& map) {
    for (const auto& box : {ground_box{40, 40, 41, 41}, {70, 11.5, 71, 12.5}, damaged_ground_box}) {
        CAPTURE(box.min_x);
        CHECK(ending(scene_manifest{}, map.ten(), box) == ending(*map.map, map.nine, box));
    }
}

/// Ten thousand records that each name the next one. One patch has no room for all of them.
template <typename Row, typename Name>
damaged_ground ten_thousand(std::vector<std::string> first, const Row& row, const Name& name) {
    constexpr int patches = 10, in_one = 1000;
    damaged_ground made{std::vector<std::vector<std::string>>(patches), std::vector<std::vector<renaming>>(patches)};
    made.records.front() = std::move(first);
    for (int n = 0; n < patches * in_one; ++n) {
        const auto patch = static_cast<std::size_t>(n / in_one);
        row(made.records[patch], n, patch_key("floor", 6 + n / in_one, -1));
        if (n + 1 < patches * in_one)
            name(made.names[patch], n + 1, patch_key("floor", 6 + (n + 1) / in_one, -1));
    }
    return made;
}

TEST_CASE("walls and stairs of a damaged map whose names lead back or nowhere end every question as in format 9") {
    const auto key = patch_key("floor", 6, -1);
    const auto wall_named = [](int n) { return "wall-" + std::to_string(10'000 + n); };
    const auto add_wall = [&](std::vector<std::string>& rows, int n, const std::string&) {
        rows.push_back(R"({"type":"strip","id":")" + wall_named(n) + R"(","lowerChain":)" + named("line-00000", key) +
                       R"(,"upperChain":)" + named("upper-line", key) + R"(,"facing":2,"materialId":1})");
    };
    const auto stairs = [&](const std::string& id) {
        return R"({"type":"link","id":")" + id + R"(","upperSpace":)" + named("outside", key) + R"(,"lowerSpace":)" +
               named("outside", key) + R"(,"openings":[],"portals":[],"geometryOwners":[)" + named("line-00000", key) +
               "]}";
    };
    const std::string lower = R"("lowerChain":{"id":")", carrier = R"("geometryOwners":[{"id":")";
    const auto line = [&](const std::string& id) { return renaming{lower + "line-00000", lower + id}; };
    const auto carried_by = [&](const std::string& id) { return renaming{carrier + "line-00000", carrier + id}; };
    std::vector<std::string> others{line_at("line-00000", key, {{10, -12}, {14, -12}}),
                                    line_at("upper-line", key, {{10, -12}, {14, -12}}, 300),
                                    space("outside", R"(1,"parent":null)"), stairs("stairs-a"), stairs("stairs-b")};
    damaged_ground made{{others}, {}};
    for (const int n : {0, 1})
        add_wall(made.records.front(), n, key);
    std::string held = wall_named(0);
    bool asked_above = true, all_stand_somewhere = true;
    SUBCASE("a wall is a line of its own") { made.names = {{line(wall_named(0))}}; }
    SUBCASE("two walls are a line of each other") {
        made.names = {{line(wall_named(1)), line(wall_named(0))}};
        asked_above = false;
    }
    SUBCASE("a line of a wall is a room") { made.names = {{line("outside")}}; }
    SUBCASE("a line of a wall is missing") {
        made.names = {{line("gone")}};
        held.clear();
    }
    SUBCASE("each of ten thousand walls is a line of the one before it") {
        made = ten_thousand(others, add_wall, [&](std::vector<renaming>& names, int n, const std::string& patch) {
            names.emplace_back(R"("lowerChain":)" + named("line-00000", key),
                               R"("lowerChain":)" + named(wall_named(n), patch));
        });
        asked_above = false;
    }
    SUBCASE("stairs stand on themselves") {
        made.names = {{carried_by("stairs-a")}};
        held = "stairs-b";
    }
    SUBCASE("two stairs stand on each other") {
        made.names = {{carried_by("stairs-b"), carried_by("stairs-a")}};
        held = "line-00000";
    }
    SUBCASE("what carries stairs is missing") {
        made.names = {{carried_by("gone")}};
        held = "stairs-b";
        all_stand_somewhere = false;
    }
    const moved_ground ground({512, 0, 0, 0, 1}, made.strips(), {}, "one");
    made.damage(ground);
    const both_formats map(ground);
    ends_alike(map);
    if (!asked_above)
        return;
    // Format 9 finds them by their patch alone, and there it says what is wrong with them. Nobody can say where stairs
    // stand that nothing carries.
    const ground_box above{11, 11.5, 12, 12.5};
    CHECK(ending(scene_manifest{}, map.ten(), above) ==
          ending(*map.map, map.nine, all_stand_somewhere ? damaged_ground_box : above));
    if (!held.empty())
        CHECK(records_in(map, above).contains(held));
}

TEST_CASE("rooms of a damaged map whose parents lead back or nowhere end every question as in format 9") {
    const auto key = patch_key("floor", 6, -1), outside = named("outside", key);
    const auto room_named = [](int n) { return "room-" + std::to_string(10'000 + n); };
    // A hundred rooms in a row, each a quarter of a metre wide.
    const auto add_room = [&](std::vector<std::string>& rows, int n, const std::string& home) {
        const auto id = room_named(n);
        const int x = n % 100, z = -(n / 100);
        const auto outline = R"("rects":[{"minX":")" + std::to_string(x) + R"(","minZ":")" + std::to_string(z - 1) +
                             R"(","maxX":")" + std::to_string(x + 1) + R"(","maxZ":")" + std::to_string(z) +
                             R"("}],"rings":[])";
        rows.push_back(space(id, R"(2,"parent":)" + outside));
        rows.push_back(changed(ring({id, home, outside, outline}),
                               {R"("denominator":1},"heightUnitMetres")", R"("denominator":4},"heightUnitMetres")"}));
    };
    // The room and its ring both name the parent.
    const auto add_child = [&](std::vector<renaming>& names, const std::string& parent) {
        names.insert(names.end(), 2, {R"("parent":)" + outside, R"("parent":)" + parent});
    };
    const std::vector<std::string> others{space("outside", R"(1,"parent":null)")};
    damaged_ground made{{others}, {{}}};
    for (const int n : {0, 1})
        add_room(made.records.front(), n, key);
    bool whole = false;
    SUBCASE("nothing is wrong") { whole = true; }
    SUBCASE("a room is its own parent") { add_child(made.names.front(), named(room_named(0), key)); }
    SUBCASE("two rooms are parents of each other") {
        add_child(made.names.front(), named(room_named(1), key));
        add_child(made.names.front(), named(room_named(0), key));
    }
    SUBCASE("the parent of a room is a ring") { add_child(made.names.front(), named(room_named(0) + "-domain", key)); }
    SUBCASE("the parent of a room is missing") { add_child(made.names.front(), named("gone", key)); }
    SUBCASE("each of ten thousand rooms is the parent of the one before it") {
        made = ten_thousand(others, add_room, [&](std::vector<renaming>& names, int n, const std::string& patch) {
            add_child(names, named(room_named(n), patch));
        });
    }
    const moved_ground ground({512, 0, 0, 0, 1}, made.strips(), {}, "one");
    made.damage(ground);
    const both_formats map(ground);
    ends_alike(map);
    const auto above = ending(scene_manifest{}, map.ten(), {0.125, 0.0625, 0.375, 0.1875}),
               on_ground = ending(*map.map, map.nine, damaged_ground_box);
    // Each window meets the limit of the depth at a room of its own.
    const auto until_depth = [](const std::string& text) { return text.substr(0, text.find("MaxRecordDepth ")); };
    CHECK(until_depth(above) == until_depth(on_ground));
    CHECK((above == ending(scene_manifest{}, map.ten(), {40, 40, 41, 41})) == whole);
}

TEST_CASE("every window asks for the records over it, and only a search around one patch does not") {
    const moved_ground made({512, 0, 0, 0, 1}, records_over_no_ground(), {}, "one");
    const both_formats map(made);
    const auto scope = scope_of({11, 11.5, 12, 12.5}).surfaces;
    membership_rect window;
    REQUIRE(scope_rectangle(scope, window) == exact_status::ok);
    const auto over = [&](const scene_source& source, std::string_view floor, bool around_patch) {
        const auto* under = source.ground()->surface(floor);
        REQUIRE(under != nullptr);
        ground_options options{.floors = {&under, 1}};
        if (around_patch)
            options.around_patch = true;
        auto opened = source.ground()->open(scope, options);
        REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
        const auto& session = std::get<std::unique_ptr<acquisition_source>>(opened);
        const auto answer = session->stored_over(window);
        const auto* records = std::get_if<std::span<const record_ref>>(&answer);
        return records != nullptr ? std::optional(records->size()) : std::nullopt;
    };
    const auto ten = map.ten();
    CHECK(over(*ten, "floor", false) == 3);
    CHECK(over(*ten, "floor", true) == 0);
    CHECK(over(*map.nine, "floor", false) == 0);
    // The metres of a moved floor are not those of the world, so such a session cannot answer.
    CHECK(over(*ten, "moved", false) == std::nullopt);
}

TEST_CASE("each window of a scene asks for the records over it, and a scene that reads no ground asks for none") {
    const moved_ground made({512, 0, 0, 0, 1}, records_over_no_ground(), {}, "one");
    const both_formats map(made);
    const auto ten = map.ten();
    std::array<membership_rect, 2> windows;
    REQUIRE(scope_rectangle(scope_of({25, 2, 26, 3}).surfaces, windows[0]) == exact_status::ok);
    REQUIRE(scope_rectangle(scope_of({11, 11.5, 12, 12.5}).surfaces, windows[1]) == exact_status::ok);
    for (const bool searched : {true, false}) {
        scene_native_work work;
        const auto answer =
            acquire_scene_native(ten->ground(), *ten->root(), {}, {scope_of({}).surfaces.limits, 1000}, work, nullptr,
                                 nullptr, nullptr, {.windows = windows, .source = ten.get(), .searched = searched});
        REQUIRE(std::holds_alternative<scene_native_input>(answer));
        CHECK(std::get<scene_native_input>(answer).patches.size() == (searched ? 1 : 0));
    }
    // Plants that read no ground ask for a window only to say where they stand. Here they look for a seat elsewhere.
    const std::array seats{scope_of({20, 31, 21, 32}).surfaces};
    const auto scope = scope_of({11, 11.5, 12, 12.5}, scene_channels::none);
    const auto answer =
        acquire_scene(scene_manifest{}, map.ten(), scope, {},
                      scene_acquisition_foliage{.demand = {.owners = {}, .seats = seats}, .chunks = {}});
    CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::complete_for_scope));
    REQUIRE(answer.scene);
    CHECK(answer.scene->surface_view().records.empty());
}

TEST_CASE("a window of water never gets a product that another window made with other records") {
    const moved_ground made({512, 0, 0, 0, 1}, records_over_no_ground(), {}, "one");
    const both_formats map(made);
    const auto scope = [](const ground_box& box) { return scope_of(box, scene_channels::all); };
    const auto first = acquire_scene(scene_manifest{}, map.ten(), scope({10, 2, 45, 20}), {});
    REQUIRE(first.scene);
    scene_acquisition_admission admission(first.scene->limits());
    scene_dependency_store store(first.scene->generation(), admission);
    // None of these windows searches around a patch, so their searches are all the same.
    for (const auto& [box, held] : {std::pair<ground_box, std::string>{{11, 11.5, 12, 12.5}, "wall"},
                                    {{25, 2, 26, 3}, ""},
                                    {{31, 11.5, 32, 12.5}, "stairs"},
                                    {{11, 11.5, 12, 12.5}, "wall"}}) {
        CAPTURE(box.min_x);
        const auto answer = acquire_scene_dependencies(scene_manifest{}, *first.scene, scope(box), store);
        REQUIRE(answer.scene);
        const auto view = answer.scene->surface_view();
        CHECK(view.status == space_acquire_status::complete);
        CHECK(view.records.empty() == held.empty());
        if (!held.empty())
            CHECK(view.record_witness(held) != nullptr);
    }
}

TEST_CASE("a view that is wider than its scene says what it lacks") {
    const moved_ground made({512, 0, 0, 0, 1}, records_over_no_ground(), {}, "one");
    const both_formats map(made);
    const auto scope = scope_of({11, 2, 12, 3}, scene_channels::all);
    const auto scene = acquire_scene(scene_manifest{}, map.ten(), scope, {}).scene;
    REQUIRE(scene);
    const std::array assets{scene->product().context().source().digest};
    const auto view = [&](const ground_box& box) {
        const auto answer = std::visit(
            [&](const auto& source) {
                return acquire_effective(source, {.scope = scope_of(box).surfaces, .asset_sha256 = assets});
            },
            scene->product().source());
        REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(answer));
        return std::get<std::shared_ptr<const scoped_acquisition>>(answer);
    };
    CHECK(view({11, 2, 12, 3})->view().status == space_acquire_status::complete);
    const auto wide = view({11, 2, 12, 12.5});
    CHECK(wide->view().status == space_acquire_status::incomplete);
    CHECK(wide->view().records.empty());
    names lacking;
    for (const auto& row : wide->view().unavailable) {
        CHECK(row.status == surface_patch_status::unloaded);
        lacking.emplace(row.what);
    }
    CHECK(lacking == names{"wall", "wall-foot", "wall-head"});
}

TEST_CASE("a record on a turned floor is found by a corner that lies just across the border of a square") {
    // Half a millimetre of each shape lies in the window, and no other square than that of the window leads to it.
    constexpr double across = 0.001, turned = 0.3;
    const auto place = [&](const effective_transform& pose, double x, double z) {
        const khaoz::fp::FpScope scope;
        const auto placed = place_point(scope, pose, {x, 0, z});
        REQUIRE(std::holds_alternative<posed_point>(placed));
        return std::get<posed_point>(placed);
    };
    // The line runs from 40, 0 to 30, 5 and the cell lies from 20, 20 to 21, 21 in the metres of the floor.
    const std::array<posed_point, 2> line{{{40, 0, 0}, {30, 0, 5}}};
    const std::array<posed_point, 4> cell{{{20, 0, 20}, {21, 0, 20}, {21, 0, 21}, {20, 0, 21}}};
    const auto compare = [&](std::string_view id, std::span<const posed_point> corners) {
        CAPTURE(id);
        for (const auto side : {&posed_point::x, &posed_point::z})
            for (const bool low : {false, true}) {
                CAPTURE((side == &posed_point::x));
                CAPTURE(low);
                effective_transform pose{0, 0, 0, turned, 1};
                const auto by_side = [&](const posed_point& at) { return place(pose, at.x, at.z).*side; };
                const auto ends = std::ranges::minmax(corners, std::less{}, by_side);
                const auto corner = low ? ends.min : ends.max;
                // The corner stands just behind the border at 1024 m, seen from the rest of the shape.
                auto& moves = side == &posed_point::x ? pose.x : pose.z;
                moves = 1024 + (low ? -across : across) - by_side(corner);
                const auto at = place(pose, corner.x, corner.z);
                const double near = 1024 + (low ? -across : across) / 2, far = 1024 + (low ? -1 : 1);
                const double from = std::min(near, far), to = std::max(near, far);
                const auto box = side == &posed_point::x ? ground_box{from, at.z - 0.5, to, at.z + 0.5}
                                                         : ground_box{at.x - 0.5, from, at.x + 0.5, to};
                const auto home = patch_key("moved", 0, -1);
                ground_strip moved{"moved", 0, {}, {{"line", {40, 0}, {30, -5}}}};
                moved.records = {R"({"type":"opening","id":"hole","patch":)" + home + ",\"slotCells\":[" +
                                 std::to_string(43 * 64 + 20) + "]}"};
                const moved_ground made(pose, {{"floor", 0}, moved});
                const both_formats map(made);
                CHECK(records_in(map, box) == names{std::string(id)});
            }
    };
    compare("line", line);
    compare("hole", cell);
}

TEST_CASE("whoever saves a map hears of a record over more than 256 squares") {
    // The line covers 16 by 16 squares, or 17 by 16.
    for (const bool wide : {false, true}) {
        CAPTURE(wide);
        ground_strip strip{"floor", 0, {}, {{"line", {1, -1}, {wide ? 1025 : 1023, -1023}}}};
        const moved_ground made({2048, 0, 0, 0, 1}, {strip, {"moved", 0}});
        folder_budget budget;
        const loose_pieces pieces(made.ten());
        const auto answer = write_pages_with_report(pieces.pieces(), models_of("river"), budget);
        REQUIRE(std::holds_alternative<written_pages>(answer));
        const auto& records = std::get<written_pages>(answer).wide_records;
        REQUIRE(records.size() == (wide ? 1 : 0));
        if (!wide)
            continue;
        CHECK(records.front().id == "line");
        CHECK(records.front().squares == 272);
        CHECK(records.front().first == square_place{0, 0});
        CHECK(records.front().last == square_place{16, 15});
        for (const auto* part : {"line", "272", "0, 0", "16, 15"})
            CHECK(describe(records.front()).find(part) != std::string::npos);
    }
}

TEST_SUITE_END();
