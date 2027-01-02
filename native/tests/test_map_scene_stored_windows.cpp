#include "map_ground_trace.hpp"
#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_scene_window_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/membership_coordinates.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_acquisition_admission.hpp"
#include "worlddata/map/scene_native.hpp"
#include "worlddata/map/scene_paint.hpp"
#include "worlddata/map/scene_surface_admission.hpp"
#include "worlddata/map/support_selection.hpp"
#include "worlddata/map/terrain_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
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

scene_scope paint_scope(float_xz minimum, float_xz maximum) {
    scene_scope window{};
    window.surfaces.minimum = minimum;
    window.surfaces.maximum = maximum;
    window.surfaces.roles = scene_roles;
    window.surfaces.limits.page_reads = 128;
    window.draw = {minimum.x, -10, minimum.z, maximum.x, 10, maximum.z};
    window.channels = scene_channels::terrain;
    return window;
}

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

/// Runs the windows of a file whose maps stand in front of them, each with the seats of its S row, the roles of its R
/// row and the page reads of its P row.
void compare_stored_scenes(const char* file, std::size_t count, std::string_view storage = {}) {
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
        if (!storage.empty() && row[1] != storage)
            continue;
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        window_scope scope(row);
        if (floors)
            scope.value.surfaces.roles = floors_alone;
        if (limits)
            scope.value.surfaces.limits = *limits;
        const auto acquired = seats.empty() ? acquire_scene(*map, generation, scope.value)
                                            : acquire_scene(*map, generation, scope.value, {},
                                                            scene_acquisition_foliage{{{}, seats}, {}});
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

TEST_CASE("village windows reproduce managed scenes" * doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-village.tsv", 65, "village");
}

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

TEST_CASE("a tiled slot search counts bytes in slot order" * doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto rows = map_session::lines_of("fixtures/map/scene-windows-slot-bytes.tsv");
    REQUIRE(rows.size() == 2);
    map_trace::scratch_folder folder;
    const auto map = tiled_map(rows[0], folder.path);
    const auto generation = capture(*map, "yard");
    const auto row = columns<4>(rows[1], '\t');
    const auto limit = map_session::number_of<std::int64_t>(row[0]);
    const auto requested = map_session::number_of<std::int64_t>(row[1]);
    const auto x = static_cast<float>(map_session::number_of<int>(row[2]));
    const auto z = static_cast<float>(map_session::number_of<int>(row[3]));
    const scene_scope scope{{{}, {x - .25F, z - .25F}, {x + .25F, z + .25F}, {}, {}, scene_roles, {}, {}},
                            {x - .25, -64, z - .25, x + .25, 32, z + .25},
                            scene_channels::all};
    scene_acquisition_limits limits;
    limits.demand.foliage = scene_foliage_limits{.source_bytes = limit};
    scene_acquisition_admission admission(limits);
    const auto result = acquire_scene(*map, generation, scope, limits, {}, &admission);
    CHECK(result.status == scoped_scene_status::capacity_exceeded);
    REQUIRE(result.capacity);
    const auto& capacity = filled(result.capacity);
    CHECK(capacity.budget().view() == "MaxSourceUtf8Bytes");
    CHECK(capacity.actual_count() == requested);
    CHECK(capacity.limit() == limit);
}

TEST_CASE("a scene opens at its exact selected resource limit" * doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto rows = map_session::lines_of("fixtures/map/scene-windows-slot-selected-resources.tsv");
    REQUIRE(rows.size() == 2);
    map_trace::scratch_folder folder;
    const auto map = tiled_map(rows[0], folder.path);
    const auto generation = capture(*map, "yard");
    const auto row = columns<5>(rows[1], '\t');
    const auto count = map_session::number_of<std::int32_t>(row[0]);
    const auto x0 = static_cast<float>(map_session::number_of<int>(row[1]));
    const auto z0 = static_cast<float>(map_session::number_of<int>(row[2]));
    const auto x1 = static_cast<float>(map_session::number_of<int>(row[3]));
    const auto z1 = static_cast<float>(map_session::number_of<int>(row[4]));
    scene_scope scope{
        {{}, {x0, z0}, {x1, z1}, {}, {}, scene_roles, {}, {}}, {x0, -64, z0, x1, 32, z1}, scene_channels::all};
    scope.surfaces.limits.candidate_patches = 4096;
    scope.surfaces.limits.page_reads = 4096;
    for (const auto limit : {count, count - 1}) {
        CAPTURE(limit);
        scene_acquisition_limits limits;
        limits.demand.selected_resources = limit;
        scene_acquisition_admission admission(limits);
        const auto result = acquire_scene(*map, generation, scope, limits, {}, &admission);
        if (limit == count) {
            CHECK(result.status == scoped_scene_status::complete_for_scope);
            REQUIRE(result.scene);
        } else {
            CHECK(result.status == scoped_scene_status::capacity_exceeded);
            REQUIRE(result.capacity);
            const auto& capacity = filled(result.capacity);
            CHECK(capacity.budget().view() == "MaxSelectedResources");
            CHECK(capacity.actual_count() == count);
            CHECK(capacity.limit() == limit);
        }
    }
}

TEST_CASE("empty slots requested under moved floors count toward scene admission" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto receipts = map_session::lines_of("fixtures/map/scene-windows-localized-admission.tsv");
    REQUIRE(receipts.size() == 3);
    for (const auto& receipt : receipts) {
        const auto row = columns<4>(receipt, '\t');
        CAPTURE(row[1]);
        REQUIRE((row[0] == "border" || row[0] == "rows"));
        const auto lines = map_session::lines_of(row[0] == "border" ? "fixtures/map/scene-windows-border.tsv"
                                                                    : "fixtures/map/scene-windows-rows.tsv");
        const auto at = std::ranges::find_if(lines, [&](const std::string& line) {
            return line.starts_with("W\t") && columns<51>(line, '\t')[2] == row[1];
        });
        REQUIRE(at != lines.end());
        const auto stored = columns<3>(stored_map(lines, at), '\t');
        const auto map = map_trace::opened(open_map::from_memory(stored[2]));
        const auto generation = capture(*map, stored[1]);
        window_scope scope(columns<51>(*at, '\t'));
        scope.value.surfaces.roles = floors_alone;
        const auto count = map_session::number_of<std::int32_t>(row[2]);
        for (const auto limit : {count - 1, count}) {
            scene_acquisition_limits limits;
            limits.demand.selected_resources = limit;
            scene_acquisition_admission admission(limits);
            const auto result = acquire_scene(*map, generation, scope.value, limits, {}, &admission);
            if (limit < count) {
                CHECK(result.status == scoped_scene_status::capacity_exceeded);
                REQUIRE(result.capacity);
                const auto& capacity = filled(result.capacity);
                CHECK(capacity.budget().view() == "MaxSelectedResources");
                CHECK(capacity.actual_count() == count);
                CHECK(capacity.limit() == limit);
                continue;
            }

            CHECK(result.status == scoped_scene_status::complete_for_scope);
            REQUIRE(result.scene);
            CHECK(admission.counts().selected_resources == static_cast<std::uint64_t>(count));
            const auto view = result.scene->surface_view();
            for (const auto& address : map_session::split(row[3], ',')) {
                const auto slot = columns<3>(address, '/');
                const patch_key_view key{slot[0], map_session::number_of<std::int64_t>(slot[1]),
                                         map_session::number_of<std::int64_t>(slot[2])};
                const auto* read = view.read(key);
                REQUIRE(read);
                CHECK(read->status == surface_patch_status::known_empty);
                CHECK(read->payload == nullptr);
            }
        }
    }
}

TEST_CASE("a window costs the same however many rooms follow in the row" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    compare_stored_scenes("fixtures/map/scene-windows-rows.tsv", 23);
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
    compare_stored_scenes("fixtures/map/scene-windows-seats.tsv", 4);
}

TEST_CASE("a contained paint seat uses the same ground reads" * doctest::test_suite("map_scene_acquisition_seeds")) {
    using namespace map_scene_trace;
    std::string_view document;
    std::string_view assets;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-windows-seats.tsv")) {
        if (line.starts_with("M\t")) {
            const auto row = columns<3>(line, '\t');
            assets = row[1];
            document = row[2];
        }
        if (!line.starts_with("W\tyard\tPaintedFoliageSeat\t"))
            continue;
        REQUIRE(!document.empty());
        const auto map = map_trace::opened(open_map::from_memory(document));
        const auto generation = capture(*map, assets);
        window_scope window(columns<51>(line, '\t'));
        window.value.surfaces.roles = floors_alone;
        window.value.channels = scene_channels::terrain;
        constexpr float x = 138.375F, z = 10.625F;
        const std::array seats{point_seat(x, z)};
        const auto before = acquire_scene(*map, generation, window.value, {}, scene_acquisition_foliage{{{}, {}}, {}});
        const auto after =
            acquire_scene(*map, generation, window.value, {}, scene_acquisition_foliage{{{}, seats}, {}});
        REQUIRE(before.status == scoped_scene_status::complete_for_scope);
        REQUIRE(after.status == scoped_scene_status::complete_for_scope);
        const auto control = discover_scene(*map, generation, window.value, {}, scene_foliage_demand{{}, {}});
        const auto demand = discover_scene(*map, generation, window.value, {}, scene_foliage_demand{{}, seats});
        const auto read_ground = [&](const scene_demand_result& discovered) {
            const scene_native_ground ground{discovered.windows, true, &generation->native(),
                                             discovered.native_surfaces, discovered.footprints};
            scene_native_work work;
            const auto result =
                acquire_scene_native(map_lease::of(generation->lease_owner()), discovered.native_patches,
                                     {window.value.surfaces.limits}, work, nullptr, nullptr, nullptr, ground);
            REQUIRE(std::holds_alternative<scene_native_input>(result));
            return work;
        };
        const auto control_ground = read_ground(control);
        const auto ground = read_ground(demand);
        REQUIRE(control_ground.patch_scopes > 0);
        CHECK(ground.patch_scopes == control_ground.patch_scopes);
        CHECK(ground.queries_opened == control_ground.queries_opened);
        CHECK(demand.windows.size() == 1);
        CHECK(demand.paint_only_windows.size() == 1);
        return;
    }
    FAIL("Missing painted foliage seat fixture");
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

TEST_CASE("fine ground has the same paint feather in a scene window and the whole map" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    using namespace map_scene_trace;
    const auto file = map_prefab_inventory_trace::file("fixtures/map/paint-search/fine-paint-fade.json");
    const auto map = map_trace::opened(open_map::from_memory(file));
    const auto source = capture(*map, "river");
    const auto narrow = acquire_scene(*map, source, paint_scope({.75F, -.75F}, {1, -.25F})).scene;
    const auto whole = acquire_scene(*map, source, paint_scope({-2, -3}, {18, 2})).scene;
    REQUIRE(narrow);
    REQUIRE(whole);
    CHECK(std::ranges::any_of(narrow->patches(),
                              [](const auto& p) { return p.patch->data().key.surface_id == "painter"; }));
    CHECK_FALSE(std::ranges::any_of(narrow->patches(),
                                    [](const auto& p) { return p.patch->data().key.surface_id == "coarse-painter"; }));
    const auto smaller_scope = paint_scope({.875F, -.6875F}, {1, -.3125F}).surfaces;
    const std::array assets{narrow->product().context().source().digest};
    const auto smaller = std::visit(
        [&](const auto& owned) { return acquire_effective(owned, {.scope = smaller_scope, .asset_sha256 = assets}); },
        narrow->product().source());
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(smaller));
    const auto& smaller_view = std::get<std::shared_ptr<const scoped_acquisition>>(smaller)->view();
    CHECK(smaller_view.status == space_acquire_status::complete);
    const auto* painter = smaller_view.read({"painter", 0, 0});
    REQUIRE(painter);
    CHECK(painter->status == surface_patch_status::present);

    const auto inside = [](const scoped_scene& scene) {
        const auto prepared = prepare_terrain_window(scene.surface_view(), scene.product().paint_regions());
        REQUIRE(std::holds_alternative<terrain_window_input>(prepared));
        const auto meshed = mesh_terrain_window(std::get<terrain_window_input>(prepared));
        REQUIRE(std::holds_alternative<terrain_window_mesh>(meshed));
        const auto& window = std::get<terrain_window_mesh>(meshed);
        std::vector<std::array<std::uint32_t, 23>> output;
        bool feathers = false;
        const auto bits = [](float value) { return std::bit_cast<std::uint32_t>(value); };
        for (const auto& part : window.parts) {
            for (std::size_t face = part.face_first; face < part.face_first + part.face_count; ++face) {
                const auto& triangle = window.mesh.triangles[face];
                std::array<std::uint32_t, 23> row{triangle.underlay, triangle.overlay};
                bool in_scope = true;
                bool blends = false;
                for (std::size_t vertex = 0; vertex < 3; ++vertex) {
                    const auto& point =
                        window.mesh.vertices[part.vertex_first + window.mesh.indices[3 * face + vertex]];
                    const auto x = point.position.x + static_cast<float>(part.anchor.x);
                    const auto y = point.position.y + static_cast<float>(part.anchor.y);
                    const auto z = point.position.z + static_cast<float>(part.anchor.z);
                    in_scope &= x >= .75F && x <= 1 && z >= -.75F && z <= -.25F;
                    blends |= point.blend > 0 && point.blend < 1;
                    const std::array values{x, y, z, point.normal.x, point.normal.y, point.normal.z, point.blend};
                    std::ranges::transform(values, row.begin() + static_cast<std::ptrdiff_t>(2 + 7 * vertex), bits);
                }
                if (in_scope) {
                    feathers |= blends;
                    output.push_back(row);
                }
            }
        }
        CHECK(feathers);
        return output;
    };
    CHECK(inside(*narrow) == inside(*whole));
}

TEST_CASE("translated turned and fine paint keep the material in the mesh of the moved floor" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto file = map_prefab_inventory_trace::file("fixtures/map/paint-search/paint-on-moved-floor.json");
    const auto map = map_trace::opened(open_map::from_memory(file));
    const auto source = capture(*map, "river");
    const auto mesh = [&](const scene_scope& window) {
        auto scene = acquire_scene(*map, source, window).scene;
        REQUIRE(scene);
        const auto input = prepare_terrain_window(scene->surface_view(), scene->product().paint_regions());
        REQUIRE(std::holds_alternative<terrain_window_input>(input));
        auto product = mesh_terrain_window(std::get<terrain_window_input>(input));
        REQUIRE(std::holds_alternative<terrain_window_mesh>(product));
        return std::pair{std::move(scene), std::get<terrain_window_mesh>(std::move(product))};
    };
    const auto whole = mesh(paint_scope({-32, -32}, {768, 64}));
    for (const auto& line : map_session::lines_of("fixtures/map/paint-search/moved-paint-windows.tsv")) {
        const auto row = columns<3>(line, '\t');
        CAPTURE(row[0]);
        const auto x = std::stof(std::string(row[1]));
        const auto z = std::stof(std::string(row[2]));
        const auto narrow = mesh(paint_scope({x - .125F, z - .125F}, {x + .125F, z + .125F}));
        if (row[0].ends_with("-old")) {
            CHECK(narrow.second.mesh.triangles.empty());
            continue;
        }
        const auto floor = std::string(row[0].substr(0, row[0].find('-'))) + "-floor";
        const auto expected =
            std::ranges::find_if(whole.second.parts, [&](const auto& part) { return part.sheet.owner == floor; });
        REQUIRE(expected != whole.second.parts.end());
        REQUIRE(narrow.second.parts.size() == 1);
        CHECK(narrow.second.parts.front().content_stamp == expected->content_stamp);
        CHECK(std::ranges::any_of(narrow.second.mesh.triangles, [](const auto& triangle) {
            return triangle.underlay == 3 && triangle.overlay == 0;
        }));
    }
}

TEST_CASE("a supplemental painter admits its patch before its paint target" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto file = map_prefab_inventory_trace::file("fixtures/map/paint-search/fine-paint-fade.json");
    const auto map = map_trace::opened(open_map::from_memory(file));
    const auto source = capture(*map, "river");
    const auto scene = acquire_scene(*map, source, paint_scope({-2, -3}, {18, 2})).scene;
    REQUIRE(scene);
    const auto patches = scene->patches();
    const auto ground = std::ranges::find_if(
        patches, [](const auto& row) { return row.patch->data().key == patch_key_view{"ground", 0, 0}; });
    REQUIRE(ground != patches.end());
    scene_native_input native;
    native.patches.push_back({{}, {scene, ground->patch}, {}});
    const auto window = paint_scope({.75F, -.75F}, {1, -.25F});
    membership_rect rectangle{};
    REQUIRE(scope_rectangle(window.surfaces, rectangle) == exact_status::ok);
    scene_demand_result demand;
    demand.windows.push_back(rectangle);
    demand.main_paint = true;
    scene_acquisition_limits limits;
    limits.demand.selected_resources = 0;
    limits.paint_targets = 0;
    scene_acquisition_admission shared(limits);
    std::int32_t scopes = 0;
    scene_surface_admission admission(scopes, limits.patch_scopes, limits.paint_targets, &shared);
    std::optional<refusal> failure;
    try {
        static_cast<void>(find_scene_paint(source, demand, window, native, admission, nullptr));
    } catch (const refusal_error& error) {
        failure = error.detail;
    }
    const auto& detail = map_prefab_inventory_trace::filled(failure);
    CHECK(detail.budget().view() == "MaxSelectedResources");
    CHECK(detail.actual_count() == 1);
    CHECK(detail.limit() == 0);
}

TEST_CASE("the paint index matches an exhaustive search of varied lattices and poses" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    struct geometry {
        surface_slot_rect cells;
        paint_search_frame painter;
        paint_search_frame target;
        paint_search_box bounds;
    };
    constexpr std::array<lattice_unit, 6> units{{{1, 8}, {1, 4}, {1, 2}, {1, 1}, {2, 1}, {4, 1}}};
    for (const bool turned : {false, true}) {
        CAPTURE(turned);
        map_ground_tests::random_source random(2601, 0);
        const auto number = [&](int begin, int end) { return begin + random.below(end - begin + 1); };
        const auto frame = [&](std::size_t i) {
            return ground_frame{{units[i % units.size()], {1, 100}, row_direction::negative_z}, 0};
        };
        const auto pose = [&]() -> space_pose {
            return {number(-32, 31) + .125, 0, number(-32, 31) + .25, turned ? number(-4, 4) * .2375 : 0,
                    std::ldexp(1.0, number(-2, 2))};
        };
        std::vector<geometry> patches;
        const auto add = [&](surface_slot_rect cells, paint_search_frame paint, paint_search_frame target) {
            patches.push_back({cells, paint, target, painted_patch_box(cells, paint, target)});
        };
        add({0, 0, 8, 8}, {frame(0), space_pose{1.15, 0, 0, 0, 1}}, {frame(0), {}});
        for (std::size_t i = 0; i < 48; ++i) {
            const auto x = number(-6, 5), z = number(-6, 5);
            add({x, z, x + number(1, 4), z + number(1, 4)},
                {frame(i), i % 3 == 0 ? std::nullopt : std::optional(pose())},
                {frame(i + 3), i % 4 == 0 ? std::nullopt : std::optional(pose())});
        }
        std::vector<std::string> names;
        std::vector<scene_resource> rows;
        std::vector<const scene_resource*> indexed;
        names.reserve(patches.size());
        rows.reserve(patches.size());
        indexed.reserve(patches.size());
        for (std::size_t i = 0; i < patches.size(); ++i) {
            names.push_back(std::to_string(i));
            rows.push_back({{"Patch", names.back()}, {}, patches[i].bounds.extent(), {}, {}, {}});
            indexed.push_back(&rows.back());
        }
        const auto shape = [](const void* context, const scene_resource& row) -> std::optional<scene_box> {
            return static_cast<const std::vector<geometry>*>(context)
                ->at(std::stoul(std::string(row.key.id)))
                .bounds.extent();
        };
        const scene_row_bounds envelopes{&patches, shape};
        scene_spatial_index index;
        index.build(indexed, envelopes);
        const auto compare = [&](float_xz low, float_xz high) {
            membership_rect window{};
            REQUIRE(scope_rectangle(paint_scope(low, high).surfaces, window) == exact_status::ok);
            const auto matches = [&](scene_dependency_key key) {
                const auto& patch = patches.at(std::stoul(std::string(key.id)));
                return patch.cells.overlaps(paint_search_cells(window, patch.painter, patch.target));
            };
            std::vector<std::string_view> expected;
            for (const auto& row : rows)
                if (matches(row.key))
                    expected.push_back(row.key.id);
            std::ranges::sort(expected, ordinal_less{});
            std::uint64_t visits = 0;
            const auto candidates = index.query(paint_index_window(window, turned),
                                                {nullptr, [](const void*, const scene_resource&) { return true; }},
                                                rows.size(), visits, envelopes);
            std::vector<std::string_view> actual;
            for (const auto key : candidates)
                if (matches(key))
                    actual.push_back(key.id);
            CHECK(actual == expected);
            return expected.size();
        };
        auto hits = compare({.75F, -.75F}, {1, -.25F});
        REQUIRE(hits > 0);
        for (int i = 0; i < 24; ++i) {
            const auto x = static_cast<float>(number(-30, 29)) + .25F;
            const auto z = static_cast<float>(number(-30, 29)) + .125F;
            hits += compare({x, z}, {x + static_cast<float>(number(1, 34)), z + static_cast<float>(number(1, 34))});
        }
        CHECK(hits > 5);
    }
}
