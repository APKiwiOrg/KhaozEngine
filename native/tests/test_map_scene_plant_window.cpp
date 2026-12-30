#include "map_plant_columns.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_plant_window.hpp"

#include <doctest/doctest.h>

#include <array>
#include <filesystem>
#include <fstream>
#include <initializer_list>
#include <limits>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {
using namespace map_prefab_inventory_trace;
using map_session::split;

template <typename T> T integer(std::string_view text) {
    T value{};
    REQUIRE(parse_integer(text, value));
    return value;
}

struct scene_source {
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
};

scene_source generation_of(std::unique_ptr<open_map> map, std::string_view name) {
    const auto lease = map->lease();
    const auto assets = verify_assets(source(*lease.picture().root, name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    return {std::move(map), std::get<std::shared_ptr<const scene_generation>>(captured)};
}

struct scene_choice {
    std::string_view name;
    std::string_view form;
    std::string_view json{};
};

scene_source open_scene(const scene_choice& choice) {
    const auto& [name, form, json] = choice;
    const auto folder = std::filesystem::path("fixtures/map/maps") / name;
    auto opened = form == "tiled"   ? open_map::from_folder((folder / "tiled").string())
                  : form == "whole" ? open_map::from_file((folder / "whole.json").string())
                                    : open_map::from_memory(json);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    return generation_of(std::get<std::unique_ptr<open_map>>(std::move(opened)), name);
}

// The order of a limit column: the five context ceilings, then resources, bytes, faces, scopes and owner candidates.
constexpr std::size_t byte_column = 6;

scene_plant_window_limits limits_of(std::string_view text) {
    const auto cells = split(text, ',');
    REQUIRE(cells.size() == 10);
    const auto narrow = [&](std::size_t at) { return integer<std::int32_t>(cells[at]); };
    scene_plant_window_limits limits;
    limits.scene.demand.foliage =
        scene_foliage_limits{integer<std::int64_t>(cells[0]), narrow(1), narrow(2), narrow(3), narrow(4)};
    limits.scene.demand.selected_resources = narrow(5);
    limits.scene.demand.prepared_bytes = integer<std::int64_t>(cells[byte_column]);
    limits.scene.prepared_faces = narrow(7);
    limits.scene.patch_scopes = narrow(8);
    limits.owner_candidates = narrow(9);
    return limits;
}

struct window_scope {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    scene_scope value;

    explicit window_scope(std::span<const std::string> row) {
        const auto x0 = std::stof(row[1]), z0 = std::stof(row[2]), x1 = std::stof(row[3]), z1 = std::stof(row[4]);
        value = {{{}, {x0, z0}, {x1, z1}, {}, {}, roles, {}, {}}, {x0, -64, z0, x1, 32, z1}, scene_channels::all};
    }
};

std::string keys(const std::vector<scene_resource_identity>& rows) {
    std::string result;
    for (const auto& row : rows) {
        if (!result.empty())
            result.push_back(',');
        result.append(row.kind).append(":").append(row.id);
    }
    return result.empty() ? "-" : result;
}

std::string chunk_keys(const scene_plant_window& window) {
    std::string result;
    for (const auto& chunk : window.chunks()) {
        if (!result.empty())
            result.push_back(',');
        result.append(window.layers()[chunk.layer])
            .append("/")
            .append(std::to_string(chunk.key.x))
            .append("/")
            .append(std::to_string(chunk.key.z));
    }
    return result.empty() ? "-" : result;
}

std::uint64_t held(const scene_plant_window& window) {
    const auto counts = window.admitted();
    return counts.retained_bytes + counts.transient_bytes;
}

void compare_work(const scene_plant_window_work& work, std::string_view expected) {
    const std::array counts{work.source_bytes, work.chunks, work.placements, work.patches, work.paint_targets};
    std::string actual;
    for (const auto count : counts) {
        if (!actual.empty())
            actual.push_back(',');
        actual.append(std::to_string(count));
    }
    CHECK(actual == expected);
}

/// A byte refusal keeps the status and the budget name. The number may differ.
void compare_capacity(const std::optional<refusal>& capacity, std::string_view expected, bool bytes) {
    REQUIRE(capacity.has_value() == (expected != "-"));
    if (!capacity)
        return;
    const auto values = split(expected, ',');
    REQUIRE(values.size() == 3);
    CHECK(capacity->budget().view() == values[0]);
    if (bytes)
        return;
    CHECK(std::to_string(capacity->actual_count()) == values[1]);
    CHECK(std::to_string(capacity->limit()) == values[2]);
}

std::unique_ptr<scene_plant_window> compare_window(const scene_source& source, std::span<const std::string> row) {
    REQUIRE(row.size() >= 9);
    const auto limits = limits_of(row[5]);
    const window_scope scope(row);
    auto result = scene_plant_window::capture(*source.map, source.generation, scope.value, limits);
    if (auto* failed = std::get_if<scene_plant_window_failure>(&result)) {
        CHECK(std::to_string(static_cast<unsigned>(failed->status)) == row[6]);
        compare_capacity(failed->capacity, row[7], split(row[5], ',')[byte_column] == "0");
        compare_work(failed->work, row[8]);
        CHECK(row.size() == 9);
        return nullptr;
    }
    auto window = std::get<std::unique_ptr<scene_plant_window>>(std::move(result));
    CHECK(row[6] == "0");
    CHECK(row[7] == "-");
    compare_work(window->work(), row[8]);
    REQUIRE(row.size() == 22);
    const auto& witness = window->witness();
    CHECK(witness.scope_digest == row[9]);
    CHECK(witness.generation == row[10]);
    CHECK(witness.closure_hash == row[11]);
    CHECK(witness.complete_for_scope == (row[12] == "1"));
    CHECK(witness.whole_world_complete == (row[13] == "1"));
    CHECK(keys(witness.required) == row[14]);
    CHECK(keys(witness.present) == row[15]);
    CHECK(keys(witness.known_empty) == row[16]);
    CHECK(keys(witness.unavailable) == row[17]);
    CHECK(chunk_keys(*window) == row[18]);
    CHECK(window->snapshot_id() == row[19]);
    CHECK(held(*window) <= integer<std::uint64_t>(row[20]));
    if (row[21] != "0")
        CHECK(window->admitted().peak_bytes <= integer<std::uint64_t>(row[21]));
    return window;
}

void compare_chunk(scene_plant_window& window, std::span<const std::string> row) {
    REQUIRE(row.size() == 9);
    const auto at = window.made();
    REQUIRE(at < window.chunks().size());
    const auto chunk = window.chunks()[at];
    CHECK(window.layers()[chunk.layer] == row[1]);
    CHECK(std::to_string(chunk.key.x) == row[2]);
    CHECK(std::to_string(chunk.key.z) == row[3]);
    const auto before = held(window);
    const auto* failed = window.generate_next();
    if (row[4] != "0") {
        REQUIRE(failed != nullptr);
        CHECK(std::to_string(static_cast<unsigned>(failed->status)) == row[4]);
        CHECK(window.made() == 0);
        return;
    }
    REQUIRE(failed == nullptr);
    REQUIRE(window.made() == at + 1);
    const auto& rows = window.rows(at);
    CHECK(rows.columns.xs.size() == integer<std::size_t>(row[5]));
    CHECK(map_plant_columns::column_digest(plant_status::complete, rows.columns) == row[6]);
    CHECK(rows.digest == row[7]);
    CHECK(map_plant_columns::work_text(rows.work) == row[8]);
    // The last chunk gives the inputs back, so only the others can show what one chunk adds.
    if (window.made() < window.chunks().size())
        CHECK(held(window) - before <= static_cast<std::uint64_t>(rows.work.retained_bytes));
}

} // namespace

TEST_CASE("a plant window answers as the managed capture and its chunks" *
          doctest::test_suite("map_scene_plant_window_seeds")) {
    std::ifstream input("fixtures/map/scene-plant-window.tsv");
    REQUIRE(input.good());
    const auto files = map_session::files_of_map("shore");
    map_trace::scratch_folder folder;
    scene_source source;
    std::unique_ptr<scene_plant_window> window;
    std::string damage;
    std::size_t windows = 0, chunks = 0;
    for (std::string line; std::getline(input, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        CAPTURE(line);
        const auto row = split(line, '\t');
        if (row[0] == "M") {
            source = open_scene({row[1], row[2], row.size() > 3 ? std::string_view(row[3]) : std::string_view{}});
        } else if (row[0] == "D") {
            damage = row[1];
        } else if (row[0] == "W") {
            if (!damage.empty()) {
                source = {};
                map_session::restore(folder.path, files);
                source = generation_of(map_trace::opened(open_map::from_folder(folder.path.string())), "shore");
                map_session::damage(folder.path, damage);
            }
            window = compare_window(source, row);
            ++windows;
        } else {
            REQUIRE(row[0] == "C");
            REQUIRE(window != nullptr);
            compare_chunk(*window, row);
            ++chunks;
        }
    }
    CHECK(windows > 0);
    CHECK(chunks > 0);
}

namespace {

scene_plant_window_result shore_capture(const scene_source& source) {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope scope{
        {{}, {-2, -2}, {4, 4}, {}, {}, roles, {}, {}}, {-2, -64, -2, 4, 32, 4}, scene_channels::all};
    return scene_plant_window::capture(*source.map, source.generation, scope, {});
}

std::unique_ptr<scene_plant_window> shore_window(const scene_source& source) {
    auto result = shore_capture(source);
    REQUIRE(std::holds_alternative<std::unique_ptr<scene_plant_window>>(result));
    return std::get<std::unique_ptr<scene_plant_window>>(std::move(result));
}

} // namespace

TEST_CASE("a plant window gives its inputs back with the last chunk and keeps the rows" *
          doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    const auto window = shore_window(source);
    REQUIRE(window->chunks().size() > 1);
    CHECK(window->admitted().retained_bytes > 0);
    std::uint64_t plants = 0;
    while (window->made() < window->chunks().size()) {
        REQUIRE(window->generate_next() == nullptr);
        plants += window->rows(window->made() - 1).columns.xs.size();
    }
    REQUIRE(plants > 0);
    CHECK(window->admitted().retained_bytes == 0);
    const auto kept = held(*window);
    CHECK(kept >= 96 * plants);
    CHECK(window->generate_next() == nullptr);
    CHECK(window->made() == window->chunks().size());
    CHECK(held(*window) == kept);
}

TEST_CASE("a refused chunk ends its plant window and every later call repeats the refusal" *
          doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    const auto reference = shore_window(source);
    // A chunk without plants takes no sample, so the starved one must have plants and follow a made one.
    std::size_t planted = 0;
    while (reference->made() < reference->chunks().size()) {
        REQUIRE(reference->generate_next() == nullptr);
        if (planted == 0 && reference->made() > 1 && !reference->rows(reference->made() - 1).columns.xs.empty())
            planted = reference->made() - 1;
    }
    REQUIRE(planted > 0);
    const auto window = shore_window(source);
    while (window->made() < planted)
        REQUIRE(window->generate_next() == nullptr);
    scene_plant_limits starved;
    starved.chunk.samples = 0;
    const auto* failed = window->generate_next(starved);
    REQUIRE(failed != nullptr);
    CHECK(failed->status == plant_status::capacity_exceeded);
    CHECK(window->made() == 0);
    CHECK(held(*window) == 0);
    CHECK(window->generate_next() == failed);
}

TEST_CASE("a plant window reads map.json at its start and at its end, and a change before the end refuses it" *
          doctest::test_suite("map_scene_plant_window")) {
    map_trace::scratch_folder folder;
    map_session::restore(folder.path, map_session::files_of_map("shore"));
    const auto source = generation_of(map_trace::opened(open_map::from_folder(folder.path.string())), "shore");
    struct watched_file {
        std::filesystem::path path;
        int reads = 0;
        int change_at = 0;
    } manifest{folder.path / "map.json"};
    source.map->observe_file({&manifest, [](void* context) {
                                  auto& file = *static_cast<watched_file*>(context);
                                  if (++file.reads == file.change_at)
                                      std::ofstream(file.path, std::ios::app | std::ios::binary) << '\n';
                              }});
    CHECK_FALSE(shore_window(source)->chunks().empty());
    CHECK(manifest.reads == 2);

    manifest.reads = 0;
    manifest.change_at = 2;
    const auto result = shore_capture(source);
    const auto* failed = std::get_if<scene_plant_window_failure>(&result);
    REQUIRE(failed != nullptr);
    CHECK(failed->status == plant_status::unavailable);
    REQUIRE(failed->detail.has_value());
    CHECK(filled(failed->detail).reason == refusal_reason::document_stale_window);
}

TEST_CASE("negative ceilings refuse a plant window before it reads" * doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    for (const auto ceiling : {&scene_acquisition_limits::patch_scopes, &scene_acquisition_limits::prepared_faces}) {
        scene_plant_window_limits limits;
        limits.scene.*ceiling = -1;
        const auto result = scene_plant_window::capture(*source.map, source.generation, {}, limits);
        const auto* failed = std::get_if<scene_plant_window_failure>(&result);
        REQUIRE(failed != nullptr);
        CHECK(failed->status == plant_status::invalid);
    }
}
