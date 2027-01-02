#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_scene_window_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/patch_ways.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/support_selection.hpp"
#include "worlddata/map/terrain_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <iterator>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace map_scene_trace;
using map_prefab_inventory_trace::columns;

constexpr std::array floors_alone{surface_role::support_floor};

/// The map of an F row, which has the path and the text of each file. A line end and a backslash stand behind a
/// backslash there.
std::unique_ptr<open_map> tiled_map(std::string_view line, const map_session::fs::path& folder) {
    const auto row = map_session::split(line, '\t');
    map_session::folder_files files;
    for (std::size_t at = 2; at + 1 < row.size(); at += 2) {
        std::string text;
        for (std::size_t next = 0; next < row[at + 1].size(); ++next) {
            const auto letter = row[at + 1][next];
            text += letter != '\\' ? letter : row[at + 1][++next] == 'n' ? '\n' : '\\';
        }
        files.emplace(row[at], std::move(text));
    }
    map_session::restore(folder, std::move(files));
    return map_trace::opened(open_map::from_folder(map_trace::text_of(folder)));
}

/// With the managed ceiling, a window that opens may count no more bytes than C# counted for it.
enum class byte_ceiling : std::uint8_t { usual, managed };

/// Runs the windows of a file whose maps stand in front of them, each with the seats of its S row, the roles of its R
/// row and the page reads of its P row.
void compare_stored_scenes(const char* file, std::size_t count, byte_ceiling bytes = byte_ceiling::usual) {
    std::optional<map_trace::scratch_folder> folder;
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
    std::vector<space_scope> seats;
    bool floors = false;
    std::optional<space_query_limits> limits;
    std::size_t cases = 0;
    for (const auto& line : map_session::lines_of(file)) {
        if (line.starts_with("S\t")) {
            seats = point_seats(columns<2>(line, '\t')[1]);
            continue;
        }
        if (line.starts_with("R\t")) {
            REQUIRE(columns<2>(line, '\t')[1] == "0");
            floors = true;
            continue;
        }
        if (line.starts_with("P\t")) {
            const auto row = columns<3>(line, '\t');
            limits.emplace();
            limits->page_reads = map_session::number_of<std::int32_t>(row[1]);
            limits->candidate_patches = map_session::number_of<std::int32_t>(row[2]);
            continue;
        }
        if (line.starts_with("M\t")) {
            const auto row = columns<3>(line, '\t');
            map = map_trace::opened(open_map::from_memory(row[2]));
            generation = capture(*map, row[1]);
            continue;
        }
        if (line.starts_with("F\t")) {
            if (!folder)
                folder.emplace();
            map = tiled_map(line, folder->path / std::to_string(cases));
            generation = capture(*map, columns<3>(line, '\t')[1]);
            continue;
        }
        const auto row = columns<51>(line, '\t');
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        window_scope scope(row);
        if (floors)
            scope.value.surfaces.roles = floors_alone;
        if (limits)
            scope.value.surfaces.limits = *limits;
        // Only an admission counts what a window holds on its way.
        std::optional<scene_acquisition_admission> admission;
        if (bytes == byte_ceiling::managed && row[13] == "-") {
            scene_acquisition_limits ceilings{};
            ceilings.demand.prepared_bytes = map_session::number_of<std::int64_t>(row[15]);
            admission.emplace(ceilings);
        }
        std::optional<scene_acquisition_foliage> foliage;
        if (!seats.empty())
            foliage.emplace(scene_acquisition_foliage{{{}, seats}, {}});
        const auto acquired =
            acquire_scene(*map, generation, scope.value, {}, foliage, admission ? &*admission : nullptr);
        compare_witness(acquired, row);
        REQUIRE((acquired.scene != nullptr) == acquired.witness.complete_for_scope);
        if (acquired.scene)
            compare_product(*acquired.scene, row);
        seats.clear();
        floors = false;
        limits.reset();
        ++cases;
    }
    CHECK(cases == count);
}

/// The last map that stands in front of a window.
const std::string& stored_map(const std::vector<std::string>& lines, std::vector<std::string>::const_iterator window) {
    while (!window->starts_with("M\t")) {
        REQUIRE(window != lines.begin());
        --window;
    }
    return *window;
}

/// The scene of one window of a file, with the scope that it has there.
template <typename Use> void with_scene(const char* file, std::string_view label, const Use& use) {
    CAPTURE(label);
    const auto lines = map_session::lines_of(file);
    const auto at = std::ranges::find_if(
        lines, [&](const std::string& line) { return line.starts_with("W\t") && columns<51>(line, '\t')[2] == label; });
    REQUIRE(at != lines.end());
    const auto stored = columns<3>(stored_map(lines, at), '\t');
    const auto map = map_trace::opened(open_map::from_memory(stored[2]));
    const window_scope scope(columns<51>(*at, '\t'));
    const auto scene = acquire_scene(*map, capture(*map, stored[1]), scope.value).scene;
    REQUIRE(scene);
    use(*scene, scope.value);
}

/// What one window of a file costs with so many page reads at most. A window that is refused names the limit, what it
/// asked for and what it had.
struct window_cost {
    scoped_scene_status status;
    std::uint64_t patches;
    std::string refused;
};

window_cost cost_of(const std::vector<std::string>& lines, std::string_view label, std::int32_t pages) {
    const auto at = std::ranges::find_if(
        lines, [&](const std::string& line) { return line.starts_with("W\t") && columns<51>(line, '\t')[2] == label; });
    REQUIRE(at != lines.end());
    const auto stored = columns<3>(stored_map(lines, at), '\t');
    const auto map = map_trace::opened(open_map::from_memory(stored[2]));
    window_scope scope(columns<51>(*at, '\t'));
    scope.value.surfaces.limits.page_reads = pages;
    const auto answer = acquire_scene(*map, capture(*map, stored[1]), scope.value);
    const auto& limit = answer.capacity;
    return {answer.status, answer.work.payload_reads,
            limit ? std::string(limit->budget().view()) + " " + std::to_string(limit->actual_count()) + " " +
                        std::to_string(limit->limit())
                  : ""};
}

/// Opens a view of a stored scene that ends two metres further to the east, and looks for the patch that its scene did
/// not read whole.
void check_view_beyond(const scoped_scene& scene, const scene_scope& scope, patch_key_view missed) {
    auto wide = scope.surfaces;
    wide.maximum.x += 2;
    const std::array assets{scene.product().context().source().digest};
    const auto answer = std::visit(
        [&](const auto& source) { return acquire_effective(source, {.scope = wide, .asset_sha256 = assets}); },
        scene.product().source());
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(answer));
    const auto& view = std::get<std::shared_ptr<const scoped_acquisition>>(answer)->view();
    CHECK(view.status == space_acquire_status::incomplete);
    CHECK(std::ranges::any_of(view.unavailable, [&](const auto& patch) {
        return patch.key == missed && patch.status == surface_patch_status::unloaded;
    }));
    CHECK(std::ranges::none_of(view.records, [&](const auto& record) { return record.reference.anchor == missed; }));
}

} // namespace

TEST_CASE("a far patch that is read for one record refuses no scene" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-far-record.tsv", 21);
}

TEST_CASE("a scene that ends beside a patch shows all of it or nothing" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-border.tsv", 29);
}

TEST_CASE("a scene has read what its window asks for by the slots of moved ground" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-slots.tsv", 15);
}

TEST_CASE("a window opens over cells whose size has many digits" * doctest::test_suite("map_scene_acquisition_seeds")) {
    constexpr auto file = "fixtures/map/scene-windows-uneven-cells.tsv";
    compare_stored_scenes(file, 17);
    with_scene(file, "Cave", [](const auto& scene, const auto&) {
        const auto view = scene.surface_view();
        const membership_cold_view cold(view);
        const membership_frame_point beside_a_metre{{}, 1e-7F, 1, -0.5F};
        const auto stand = select_support(cold, {beside_a_metre, {}, {}, {}, 2, 2, {}}).result;
        CHECK(stand.status() == support_status::supported);
        CHECK(stand.space == "cave");
        const auto room = query_cold_membership(cold, beside_a_metre).observation;
        CHECK(room.status() == membership_status::resolved);
        CHECK(room.space == "cave");
    });
}

TEST_CASE("a window costs the same however many rooms follow in the row" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-rows.tsv", 20);
}

TEST_CASE("a window counts shared ground once and takes the shortest way to a far patch" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-ways.tsv", 6, byte_ceiling::managed);
}

TEST_CASE("the shortest way to each patch takes each way once" * doctest::test_suite("map_scene_acquisition_seeds")) {
    constexpr std::int64_t patches = 1000;
    const auto patch = [](std::int64_t slot) { return patch_key_view{"ground", slot, 0}; };
    patch_ways ways;
    ways.reach(patch(0), 0);
    for (std::int64_t at = 1; at < patches; ++at)
        ways.lead(patch(at - 1), patch(at), 1);
    ways.lead(patch(0), patch(patches), 1);
    for (std::int64_t at = 2; at <= patches; ++at)
        ways.lead(patch(at), patch(at - 1), 0);
    CHECK(ways.at(patch(patches / 2)) == patches / 2);
    CHECK(ways.shorten() == 2 * patches - 1);
    for (std::int64_t at = 1; at <= patches; ++at)
        CHECK(ways.at(patch(at)) == 1);
}

TEST_CASE("a row of moved houses costs the same however far it goes on" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto lines = map_session::lines_of("fixtures/map/scene-windows-rows.tsv");
    for (const std::string place : {"First", "Middle", "Last"}) {
        CAPTURE(place);
        const auto shorter = cost_of(lines, "Houses50" + place, 96);
        const auto longer = cost_of(lines, "Houses200" + place, 96);
        CHECK(shorter.status == scoped_scene_status::complete_for_scope);
        CHECK(longer.status == scoped_scene_status::complete_for_scope);
        CHECK(shorter.patches == longer.patches);
    }
}

// The exception from the quarter of the default page reads that stays free.
TEST_CASE("a block of moved houses opens or names its page reads" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto lines = map_session::lines_of("fixtures/map/scene-windows-rows.tsv");
    for (const auto& [block, pages] : {std::pair{"Block8", 122}, std::pair{"Block12", 225}}) {
        CAPTURE(block);
        CHECK(cost_of(lines, block, space_query_limits{}.page_reads).refused ==
              (pages == 122 ? "" : "MaxPageReads 129 128"));
        CHECK(cost_of(lines, block, pages).status == scoped_scene_status::complete_for_scope);
        CHECK(cost_of(lines, block, pages - 1).refused ==
              "MaxPageReads " + std::to_string(pages) + " " + std::to_string(pages - 1));
    }
}

TEST_CASE("a wall and stairs come although both of their ends lie outside" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-tower.tsv", 6);
}

TEST_CASE("what stands beyond all floors of a building comes with the window over it" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-porch.tsv", 16);
}

TEST_CASE("a window that reads a room without its ring or the ring alone is refused" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    constexpr auto file = "fixtures/map/scene-windows-parted.tsv";
    compare_stored_scenes(file, 4);
    std::string stored;
    for (const auto& line : map_session::lines_of(file)) {
        if (line.starts_with("M\t")) {
            stored = line;
            continue;
        }
        const auto map_row = columns<3>(stored, '\t');
        const auto row = columns<51>(line, '\t');
        CAPTURE(row[2]);
        const auto map = map_trace::opened(open_map::from_memory(map_row[2]));
        const window_scope scope(row);
        const auto refused = acquire_scene(*map, capture(*map, map_row[1]), scope.value);
        const auto detail = refused.detail.value_or(refusal(refusal_reason::schema_malformed));
        CHECK(detail.reason == refusal_reason::space_prism_patch_mismatch);
        CHECK(detail.space_id().view() == "shore-room");
        CHECK(detail.record_id().view() == (row[2].ends_with("OverTheRing") ? "shore-room-domain" : ""));
    }
}

TEST_CASE("seats and the window that they belong to hold the ground that each of them alone finds" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-seats.tsv", 2);
}

TEST_CASE("a view beyond its scene names the patch that the scene did not read whole" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    constexpr auto file = "fixtures/map/scene-windows-border.tsv";
    SUBCASE("read for one record") {
        with_scene(file, "WallFarBefore",
                   [](const auto& scene, const auto& scope) { check_view_beyond(scene, scope, {"far", 20, 0}); });
    }
    SUBCASE("never read") {
        with_scene(file, "RowFarBefore",
                   [](const auto& scene, const auto& scope) { check_view_beyond(scene, scope, {"far", 2, 0}); });
    }
}

TEST_CASE("a leaning wall is refused by the window between its chains" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    for (const auto label : {"Middle", "MiddleUnpacked"})
        with_scene("fixtures/map/scene-windows-tower.tsv", label, [](const auto& scene, const auto&) {
            const auto ground = prepare_terrain_window(scene.surface_view(), {});
            REQUIRE(std::holds_alternative<refusal>(ground));
            CHECK(std::get<refusal>(ground).reason == refusal_reason::geometry_vertex_sequence_invalid);
            CHECK(std::get<refusal>(ground).record_id().view() == "prefab/tower/Record/slope");
        });
}
