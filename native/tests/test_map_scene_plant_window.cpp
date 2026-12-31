#include "map_plant_columns.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/window_plants.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <filesystem>
#include <fstream>
#include <initializer_list>
#include <iterator>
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

struct window_limits {
    scene_acquisition_limits scene;
    window_plant_limits plants;
};

window_limits limits_of(std::string_view text) {
    const auto cells = split(text, ',');
    REQUIRE(cells.size() == 10);
    const auto narrow = [&](std::size_t at) { return integer<std::int32_t>(cells[at]); };
    window_limits limits;
    limits.scene.demand.foliage =
        scene_foliage_limits{integer<std::int64_t>(cells[0]), narrow(1), narrow(2), narrow(3), narrow(4)};
    limits.scene.demand.selected_resources = narrow(5);
    limits.scene.demand.prepared_bytes = integer<std::int64_t>(cells[byte_column]);
    limits.scene.prepared_faces = narrow(7);
    limits.scene.patch_scopes = narrow(8);
    limits.plants.owner_candidates = narrow(9);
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

std::string chunk_name(const std::vector<std::string>& layers, const window_plant_key& key) {
    return layers[key.layer] + "/" + std::to_string(key.chunk.x) + "/" + std::to_string(key.chunk.z);
}

std::string chunk_keys(const window_plant_capture& capture) {
    std::string result;
    for (const auto& key : capture.chunks) {
        if (!result.empty())
            result.push_back(',');
        result.append(chunk_name(capture.layers, key));
    }
    return result.empty() ? "-" : result;
}

/// MapFoliageStatus, which has one answer for everything that the map does not hold.
std::string managed_status(window_status status) {
    switch (status) {
    case window_status::missing_support:
        return "1";
    case window_status::partial_residency:
        return "3";
    case window_status::ambiguous:
        return "4";
    case window_status::capacity_exceeded:
    case window_status::out_of_memory:
        return "5";
    case window_status::not_representable:
        return "6";
    case window_status::invalid:
        return "7";
    default:
        return "2";
    }
}

struct plant_run {
    plant_run(const scene_source& source, const scene_scope& scope, const window_limits& limits = {})
        : plants(limits.plants), window(*source.map, source.generation, scope, limits.scene, products) {}

    [[nodiscard]] std::uint64_t held() const {
        const auto counts = window.admitted();
        return counts.retained_bytes + counts.transient_bytes;
    }
    window_state finish() {
        while (window.advance() == window_state::working) {
        }
        return window.state();
    }

    window_plants plants;
    std::array<window_product*, 1> products{&plants};
    window_preparation window;
};

void compare_work(const scene_foliage_discovery_work& work, std::string_view expected) {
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

void compare_refusal(const plant_run& run, std::span<const std::string> row) {
    CHECK(row.size() == 9);
    REQUIRE(run.window.state() == window_state::refused);
    const auto& failed = filled(run.window.failure());
    CHECK(failed.step == window_step::plant_inputs);
    CHECK(managed_status(failed.status) == row[6]);
    compare_capacity(failed.capacity, row[7], split(row[5], ',')[byte_column] == "0");
    compare_work(run.plants.work(), row[8]);
}

using trace_rows = std::vector<std::vector<std::string>>;

/// Only a chunk off the raster prepares nothing. A managed window leaves it out, and its generation still answers.
bool off_raster(const std::vector<std::string>& row) {
    REQUIRE(row.size() == 9);
    return row[4] == "0" && split(row[8], ',')[2] == "0";
}

void compare_chunk(const plant_columns& columns, std::string_view digest, const plant_work& work,
                   const std::vector<std::string>& row) {
    CHECK(columns.xs.size() == integer<std::size_t>(row[5]));
    CHECK(map_plant_columns::column_digest(plant_status::complete, columns) == row[6]);
    CHECK(digest == row[7]);
    CHECK(map_plant_columns::work_text(work) == row[8]);
}

void compare_capture(const scene_source& source, const window_limits& limits, std::span<const std::string> row,
                     const trace_rows& chunks) {
    const window_scope scope(row);
    window_inputs inputs(*source.map, source.generation, scope.value, limits.scene);
    scene_foliage_discovery_work work;
    const auto capture = capture_window_plants(inputs, limits.plants.owner_candidates, work);
    CHECK(row[6] == "0");
    CHECK(row[7] == "-");
    compare_work(work, row[8]);
    REQUIRE(row.size() == 22);
    const auto& witness = capture.witness;
    CHECK(witness.scope_digest == row[9]);
    CHECK(witness.generation == row[10]);
    CHECK(witness.closure_hash == row[11]);
    CHECK(witness.complete_for_scope == (row[12] == "1"));
    CHECK(witness.whole_world_complete == (row[13] == "1"));
    CHECK(keys(witness.required) == row[14]);
    CHECK(keys(witness.present) == row[15]);
    CHECK(keys(witness.known_empty) == row[16]);
    CHECK(keys(witness.unavailable) == row[17]);
    CHECK(chunk_keys(capture) == row[18]);
    CHECK(capture.snapshot == row[19]);
    CHECK(inputs.held() <= integer<std::uint64_t>(row[20]));
    if (row[21] != "0")
        CHECK(inputs.admitted().peak_bytes <= integer<std::uint64_t>(row[21]));
    for (const auto& chunk : chunks)
        if (off_raster(chunk)) {
            const auto made = generate_scene_plant_chunk(
                *capture.kernel, chunk[1], {integer<std::int32_t>(chunk[2]), integer<std::int32_t>(chunk[3])});
            REQUIRE(made.status == plant_status::complete);
            compare_chunk(made.columns, made.digest, made.work, chunk);
        }
}

void compare_chunks(plant_run& run, std::span<const std::string> window, trace_rows chunks) {
    std::erase_if(chunks, off_raster);
    REQUIRE(run.window.state() == window_state::working);
    if (chunks.empty())
        run.window.advance();
    std::vector<std::uint64_t> added;
    for (const auto& row : chunks) {
        CAPTURE(row[1]);
        REQUIRE(row.size() == 9);
        const auto before = run.held();
        const auto state = run.window.advance();
        if (row[4] != "0") {
            REQUIRE(state == window_state::refused);
            const auto& failed = filled(run.window.failure());
            CHECK(failed.step == window_step::plant_rows);
            CHECK(managed_status(failed.status) == row[4]);
            CHECK(run.plants.rows() == nullptr);
            CHECK(run.held() == 0);
            return;
        }
        added.push_back(run.held() - before);
    }
    REQUIRE(run.window.state() == window_state::whole);
    REQUIRE(run.plants.rows() != nullptr);
    const auto& rows = *run.plants.rows();
    CHECK(rows.snapshot == window[19]);
    CHECK(keys(rows.witness.required) == window[14]);
    REQUIRE(rows.chunks.size() == chunks.size());
    for (std::size_t at = 0; at < chunks.size(); ++at) {
        const auto& row = chunks[at];
        const auto& chunk = *rows.chunks[at];
        CHECK(chunk_name(rows.layers, chunk.key) == row[1] + "/" + row[2] + "/" + row[3]);
        compare_chunk(chunk.columns, chunk.digest, chunk.work, row);
        // The last chunk gives the inputs back, so only the others can show what one chunk adds.
        if (at + 1 < chunks.size())
            CHECK(added[at] <= static_cast<std::uint64_t>(chunk.work.retained_bytes));
    }
}

void compare_window(const scene_source& source, std::span<const std::string> row, const trace_rows& chunks) {
    REQUIRE(row.size() >= 9);
    const auto limits = limits_of(row[5]);
    const window_scope scope(row);
    if (row[6] == "0")
        compare_capture(source, limits, row, chunks);
    if (row[6] == "0" && chunks.empty())
        return;
    plant_run run(source, scope.value, limits);
    run.window.advance();
    if (row[6] == "0")
        compare_chunks(run, row, chunks);
    else
        compare_refusal(run, row);
}

} // namespace

TEST_CASE("a plant window answers as the managed capture and its chunks" *
          doctest::test_suite("map_scene_plant_window_seeds")) {
    trace_rows rows;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-plant-window.tsv"))
        rows.push_back(split(line, '\t'));
    REQUIRE_FALSE(rows.empty());
    const auto files = map_session::files_of_map("shore");
    map_trace::scratch_folder folder;
    scene_source source;
    std::string damage;
    std::size_t windows = 0, compared = 0;
    for (auto at = rows.begin(); at != rows.end();) {
        const auto& row = *at++;
        CAPTURE(std::distance(rows.begin(), at));
        if (row[0] == "M") {
            source = open_scene({row[1], row[2], row.size() > 3 ? std::string_view(row[3]) : std::string_view{}});
            continue;
        }
        if (row[0] == "D") {
            damage = row[1];
            continue;
        }
        REQUIRE(row[0] == "W");
        if (!damage.empty()) {
            source = {};
            map_session::restore(folder.path, files);
            source = generation_of(map_trace::opened(open_map::from_folder(folder.path.string())), "shore");
            map_session::damage(folder.path, damage);
        }
        const auto next = std::find_if(at, rows.end(), [](const auto& other) { return other[0] != "C"; });
        const trace_rows chunks(at, next);
        at = next;
        compare_window(source, row, chunks);
        ++windows;
        compared += chunks.size();
    }
    CHECK(windows > 0);
    CHECK(compared > 0);
}

namespace {

scene_scope shore_scope() {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    return {{{}, {-2, -2}, {4, 4}, {}, {}, roles, {}, {}}, {-2, -64, -2, 4, 32, 4}, scene_channels::all};
}

} // namespace

TEST_CASE("a whole plant window holds its rows, each chunk on its own charge, and nothing of its inputs" *
          doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    plant_run run(source, shore_scope());
    REQUIRE(run.window.advance() == window_state::working);
    CHECK(run.window.admitted().retained_bytes > 0);
    CHECK(run.plants.rows() == nullptr);
    REQUIRE(run.finish() == window_state::whole);
    REQUIRE(run.plants.rows() != nullptr);
    const auto& rows = *run.plants.rows();
    REQUIRE(rows.chunks.size() > 1);
    auto charged = rows.charge.bytes();
    std::uint64_t plants = 0;
    for (const auto& chunk : rows.chunks) {
        CHECK(chunk->charge.bytes() >= 96 * chunk->columns.xs.size());
        charged += chunk->charge.bytes();
        plants += chunk->columns.xs.size();
    }
    REQUIRE(plants > 0);
    CHECK(run.held() == charged);
    CHECK(run.window.advance() == window_state::whole);
    CHECK(run.held() == charged);
}

TEST_CASE("a plant window makes and charges no chunk that its raster cannot reach" *
          doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    const auto around = [](float low, float high) {
        constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling,
                                          surface_role::paint_override};
        return scene_scope{{{}, {low, low}, {high, high}, {}, {}, roles, {}, {}},
                           {low, -64, low, high, 32, high},
                           scene_channels::all};
    };
    // A chunk is 8 m wide and the raster ends after a few, so nearly all of these lie beside it.
    window_limits limits;
    limits.scene.demand.prepared_bytes = 1'048'576;
    plant_run wide(source, around(-100, 100), limits);
    REQUIRE(wide.finish() == window_state::whole);
    REQUIRE_FALSE(wide.plants.rows()->chunks.empty());
    CHECK(std::ranges::all_of(wide.plants.rows()->chunks,
                              [](const auto& chunk) { return chunk->work.prepare_scopes != 0; }));

    plant_run beside(source, around(100, 110));
    REQUIRE(beside.finish() == window_state::whole);
    CHECK(beside.plants.work().chunks > 0);
    CHECK(beside.plants.rows()->chunks.empty());
}

TEST_CASE("a chunk short of samples, scopes or faces ends its plant window and later calls repeat the refusal" *
          doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    plant_run reference(source, shore_scope());
    REQUIRE(reference.finish() == window_state::whole);
    // All three count over the whole window, so one less refuses the last chunk with plants.
    std::size_t samples = 0, before = 0;
    const auto& chunks = reference.plants.rows()->chunks;
    for (std::size_t at = 0; at < chunks.size(); ++at)
        if (const auto count = chunks[at]->columns.xs.size(); count != 0) {
            samples += count;
            before = at;
        }
    REQUIRE(before > 0);
    const auto used = reference.window.admitted();
    const auto limited = [&](std::string_view counter, std::int32_t missing) {
        window_limits limits;
        if (counter == "samples")
            limits.plants.declared.emplace().chunk.query_samples = static_cast<std::int64_t>(samples) - missing;
        else if (counter == "scopes")
            limits.scene.patch_scopes = used.patch_scopes - missing;
        else
            limits.scene.prepared_faces = static_cast<std::int32_t>(used.prepared_faces) - missing;
        return limits;
    };
    for (const std::string_view counter : {"samples", "scopes", "faces"}) {
        CAPTURE(counter);
        plant_run exact(source, shore_scope(), limited(counter, 0));
        CHECK(exact.finish() == window_state::whole);
        plant_run run(source, shore_scope(), limited(counter, 1));
        for (std::size_t piece = 0; piece <= before; ++piece)
            REQUIRE(run.window.advance() == window_state::working);
        CHECK(run.held() > 0);
        REQUIRE(run.window.advance() == window_state::refused);
        const auto& failed = filled(run.window.failure());
        CHECK(failed.step == window_step::plant_rows);
        CHECK(failed.status == window_status::capacity_exceeded);
        CHECK(run.plants.rows() == nullptr);
        CHECK(run.held() == 0);
        CHECK(run.window.advance() == window_state::refused);
        CHECK(filled(run.window.failure()).status == window_status::capacity_exceeded);
    }
}

TEST_CASE("each face of a chunk takes 2560 of the bytes that are left" *
          doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    plant_run reference(source, shore_scope());
    REQUIRE(reference.window.advance() == window_state::working);
    std::size_t largest = 0;
    std::int64_t faces = 0, held = 0;
    for (std::size_t piece = 1; reference.window.state() == window_state::working; ++piece) {
        const auto before = reference.held(), prepared = reference.window.admitted().prepared_faces;
        reference.window.advance();
        const auto more = static_cast<std::int64_t>(reference.window.admitted().prepared_faces - prepared);
        if (more > faces) {
            largest = piece;
            faces = more;
            held = static_cast<std::int64_t>(before);
        }
    }
    REQUIRE(faces > 0);
    for (const std::int64_t missing : {0, 1}) {
        CAPTURE(missing);
        window_limits limits;
        limits.scene.demand.prepared_bytes = held + 2560 * faces - missing;
        plant_run run(source, shore_scope(), limits);
        for (std::size_t piece = 0; piece < largest; ++piece)
            REQUIRE(run.window.advance() == window_state::working);
        CHECK((run.window.advance() == window_state::refused) == (missing != 0));
    }
}

TEST_CASE("a declared limit of bytes holds for all chunks of a window together" *
          doctest::test_suite("map_scene_plant_window")) {
    // Without the plants of the first chunk, the last one needs the most.
    auto text = file("fixtures/map/maps/shore/whole.json");
    constexpr std::string_view end = "},\n";
    const auto chunk = text.find("          {\n            \"x\": 0,");
    REQUIRE(chunk != std::string::npos);
    text.erase(chunk, text.find(end, chunk) + end.size() - chunk);
    const auto source = open_scene({"shore", "memory", text});
    const auto scope = shore_scope();

    window_inputs inputs(*source.map, source.generation, scope, {});
    scene_foliage_discovery_work work;
    const auto capture = capture_window_plants(inputs, window_plant_limits{}.owner_candidates, work);
    const auto least_for = [&](const window_plant_key& key) {
        std::int64_t refused = -1, enough = 1'000'000;
        while (enough - refused > 1) {
            scene_plant_limits limits;
            limits.bytes = refused + (enough - refused) / 2;
            const auto made = generate_scene_plant_chunk(*capture.kernel, capture.layers[key.layer], key.chunk, limits);
            (made.status == plant_status::complete ? enough : refused) = limits.bytes;
        }
        return enough;
    };
    plant_run reference(source, scope);
    REQUIRE(reference.finish() == window_state::whole);
    const auto& chunks = reference.plants.rows()->chunks;
    REQUIRE(chunks.size() > 1);
    std::int64_t before = 0;
    const auto alone = least_for(chunks.back()->key);
    for (const auto& other : std::span(chunks).first(chunks.size() - 1)) {
        CHECK(least_for(other->key) <= alone);
        before += static_cast<std::int64_t>(other->charge.bytes());
    }
    for (const auto bytes : {alone, alone + before}) {
        CAPTURE(bytes);
        window_limits limits;
        limits.plants.declared.emplace().bytes = bytes;
        plant_run run(source, scope, limits);
        CHECK((run.finish() == window_state::whole) == (bytes > alone));
    }
}

TEST_CASE("a window reads map.json at its start and at its end, and a change before the end refuses it" *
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
    plant_run undisturbed(source, shore_scope());
    REQUIRE(undisturbed.finish() == window_state::whole);
    CHECK_FALSE(undisturbed.plants.rows()->chunks.empty());
    CHECK(manifest.reads == 2);

    manifest.reads = 0;
    manifest.change_at = 2;
    plant_run changed(source, shore_scope());
    REQUIRE(changed.finish() == window_state::refused);
    const auto& failed = filled(changed.window.failure());
    CHECK(failed.step == window_step::plant_inputs);
    CHECK(failed.status == window_status::stale);
    CHECK(filled(failed.detail).reason == refusal_reason::document_stale_window);
    CHECK(changed.held() == 0);
}

TEST_CASE("a negative ceiling refuses a window before it reads" * doctest::test_suite("map_scene_plant_window")) {
    const auto source = open_scene({"shore", "whole"});
    for (const auto ceiling : {&scene_acquisition_limits::patch_scopes, &scene_acquisition_limits::prepared_faces}) {
        window_limits limits;
        limits.scene.*ceiling = -1;
        const plant_run run(source, shore_scope(), limits);
        REQUIRE(run.window.state() == window_state::refused);
        CHECK(filled(run.window.failure()).status == window_status::invalid);
    }
}
