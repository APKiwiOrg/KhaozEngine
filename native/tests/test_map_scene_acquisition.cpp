#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_capture_checks.hpp"
#include "worlddata/map/scene_foliage_window.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;
constexpr std::array scene_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

template <typename Float, typename UInt> Float float_bits(std::string_view text) {
    UInt bits{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), bits, 16);
    REQUIRE(error == std::errc{});
    REQUIRE(end == text.data() + text.size());
    return std::bit_cast<Float>(bits);
}

float float_value(std::string_view text) { return float_bits<float, std::uint32_t>(text); }
double double_value(std::string_view text) { return float_bits<double, std::uint64_t>(text); }

std::string json_string(std::string_view json) { return json_value::document(json).string().decoded().value_or(""); }

float_xz point(std::string_view json) {
    const auto value = json_value::document(json);
    return {float_value(member_text(value, "X")), float_value(member_text(value, "Y"))};
}

scene_box box(std::string_view json) {
    const auto value = json_value::document(json);
    return {double_value(member_text(value, "MinX")), double_value(member_text(value, "MinY")),
            double_value(member_text(value, "MinZ")), double_value(member_text(value, "MaxX")),
            double_value(member_text(value, "MaxY")), double_value(member_text(value, "MaxZ"))};
}

struct window_scope {
    explicit window_scope(std::span<const std::string_view> row) {
        value.channels = static_cast<scene_channels>(number_of<unsigned>(row[3]));
        value.draw = box(row[4]);
        value.motion_padding = double_value(json_string(row[5]));
        value.surfaces.minimum = point(row[6]);
        value.surfaces.maximum = point(row[7]);
        if (row[8] != "null")
            value.surfaces.min_y = float_value(json_string(row[8]));
        if (row[9] != "null")
            value.surfaces.max_y = float_value(json_string(row[9]));
        if (row[10] != "null") {
            json_value::document(row[10]).for_each_element(
                [&](std::size_t, const json_value& id) { spaces.push_back(id.string().decoded().value_or("")); });
            names.reserve(spaces.size());
            for (const auto& space : spaces)
                names.push_back(space);
            value.surfaces.space_ids = names;
        }
        value.surfaces.roles = scene_roles;
    }

    scene_scope value{};
    std::vector<std::string> spaces;
    std::vector<std::string_view> names;
};

std::string_view status_name(scoped_scene_status value) {
    constexpr std::array<std::string_view, 10> labels{
        "CompleteForScope", "WholeWorldComplete", "Incomplete", "Missing",    "Corrupt", "Stale",
        "CapacityExceeded", "NotRepresentable",   "Invalid",    "OutOfMemory"};
    return labels.at(static_cast<std::size_t>(value));
}

template <typename Row, typename Write> std::string trace_column(std::span<const Row> rows, Write write) {
    const khaoz::fp::FpScope scope;
    std::string text;
    auto hash = digest_stream("");
    form_writer writer(scope, text, member_order::written);
    for (const auto& row : rows) {
        write(writer, row);
        text.push_back('\n');
        hash.append(std::as_bytes(std::span(text)));
        text.clear();
    }
    return std::to_string(rows.size()) + ":" + hex_text(hash.digest());
}

std::string witness_keys(std::span<const scene_resource_identity> keys) {
    return trace_column(keys, [](form_writer& out, const scene_resource_identity& key) {
        out.array([&] {
            out.text(key.kind);
            out.text(key.id);
        });
    });
}

std::string patch_coverage(std::span<const effective_patch_input> patches) {
    return trace_column(patches, [](form_writer& out, const effective_patch_input& row) {
        const auto key = row.patch->data().key;
        out.object({{"Key",
                     [&] {
                         out.object({{"SurfaceId", [&] { out.text(key.surface_id); }},
                                     {"SlotX", [&] { out.integer(key.slot_x); }},
                                     {"SlotZ", [&] { out.integer(key.slot_z); }}});
                     }},
                    {"Digest", [&] { out.text(row.digest); }}});
    });
}

std::string density_coverage(const scene_foliage_result& acquired) {
    struct density_fact {
        std::string_view layer;
        const foliage::density_pack_row* chunk;
    };
    std::vector<density_fact> rows;
    for (const auto& layer : acquired.layers)
        for (const auto& density : layer.densities)
            if (const auto& chunk = density.chunk)
                rows.push_back({layer.description->id, &*chunk});
    return trace_column(std::span<const density_fact>(rows), [](form_writer& out, const density_fact& row) {
        out.object({{"Layer", [&] { out.text(row.layer); }},
                    {"Key",
                     [&] {
                         out.object({{"X", [&] { out.integer(row.chunk->key.x); }},
                                     {"Z", [&] { out.integer(row.chunk->key.z); }}});
                     }},
                    {"Sha256", [&] { out.text(hex_text(row.chunk->sha256)); }}});
    });
}

std::string_view column_hash(std::string_view expected) {
    const auto end = expected.find(':');
    return expected.substr(0, end == std::string_view::npos ? end : end + 65);
}

void compare_witness(const scene_acquisition_result& result, std::span<const std::string_view> row) {
    CHECK(status_name(result.status) == row[11]);
    CHECK(result.capacity.has_value() == (row[13] != "-"));
    if (result.capacity && row[13] != "-") {
        const auto& denial = *result.capacity;
        const auto values = columns<3>(row[13], ',');
        CHECK(denial.budget().view() == values[0]);
        CHECK(std::to_string(denial.actual_count()) == values[1]);
        CHECK(std::to_string(denial.limit()) == values[2]);
    }
    const auto& witness = result.witness;
    CHECK(witness.closure_hash == row[17]);
    CHECK(witness.generation == row[18]);
    CHECK(witness.scope_digest == row[19]);
    CHECK(witness.complete_for_scope == (row[20] == "1"));
    CHECK(witness.whole_world_complete == (row[21] == "1"));
    CHECK(witness_keys(witness.required) == column_hash(row[22]));
    CHECK(witness_keys(witness.present) == column_hash(row[23]));
    CHECK(witness_keys(witness.known_empty) == column_hash(row[24]));
    CHECK(witness_keys(witness.unavailable) == column_hash(row[25]));
}

void compare_product(const scoped_scene& value, std::span<const std::string_view> row) {
    CHECK(value.product().context().source().digest == row[26]);
    CHECK(value.product().annotation_digest() == row[27]);
    CHECK(value.surfaces().size() == number_of<std::size_t>(row[45].substr(0, row[45].find(':'))));
    CHECK(patch_coverage(value.patches()) == column_hash(row[46]));
    if (const auto* foliage = value.foliage())
        CHECK(density_coverage(*foliage) == column_hash(row[49]));
    else
        CHECK(row[49] == "-");
    const auto view = value.surface_view();
    CHECK(view.status == space_acquire_status::complete);
    CHECK(view.witness.query_policy_version == 2);
    constexpr std::size_t counted_digest_size = 66;
    if (const auto colon = row[50].find(':');
        colon != std::string_view::npos && row[50].size() > colon + counted_digest_size) {
        const auto full = json_value::document(row[50].substr(colon + counted_digest_size));
        full.for_each_element([&](std::size_t at, const json_value& text) {
            if (at != 0)
                return;
            const auto contents = text.string().decoded().value_or("");
            const auto summary = json_value::document(contents);
            const auto witness = member_named(summary, "ReadWitness");
            if (!witness) {
                FAIL("Full surface trace has no read witness");
                return;
            }
            CHECK(view.scope_digest == member_text(summary, "Digest"));
            CHECK(view.witness.scoped_digest == member_text(*witness, "ScopedDigest"));
            CHECK(view.witness.snapshot_id == member_text(*witness, "SnapshotId"));
        });
    }
}

std::shared_ptr<const scene_generation> capture(const open_map& map, std::string_view scene) {
    const auto lease = map.lease();
    const auto assets = verify_assets(source(*lease.picture().root, scene));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    return std::get<std::shared_ptr<const scene_generation>>(captured);
}

/// The shore map in a folder of its own, counting the reads of map.json and changing it before one of them.
class watched_map {
  public:
    explicit watched_map(std::size_t added_storeys = 0) {
        auto files = map_session::files_of_map("shore");
        auto& manifest = files.at("map.json");
        constexpr std::string_view list = "\"storeys\": [";
        const auto start = manifest.find(list);
        REQUIRE(start != std::string::npos);
        std::string rows;
        for (std::size_t row = 0; row < added_storeys; ++row)
            rows.append(R"({"payloadVersion":1,"id":"added-)")
                .append(std::to_string(row))
                .append(R"(","name":"Added","instanceId":null},)");
        manifest.insert(start + list.size(), rows);
        original = manifest;
        map_session::restore(folder.path, files);
        map = map_trace::opened(open_map::from_folder(folder.path.string()));
        generation = capture(*map, "shore");
        map->observe_file({this, [](void* context) {
                               auto& self = *static_cast<watched_map*>(context);
                               if (++self.reads == self.change_at)
                                   self.change();
                           }});
    }

    void change() const { std::ofstream(folder.path / "map.json", std::ios::app | std::ios::binary) << '\n'; }

    void restore() {
        map_trace::write_bytes(folder.path / "map.json", original);
        reads = 0;
        change_at = 0;
    }

    map_trace::scratch_folder folder;
    std::string original;
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
    int reads = 0;
    int change_at = 0;
};

scene_scope shore_scope() {
    return {{{}, {-2, -2}, {4, 4}, {}, {}, scene_roles, {}, {}}, {-2, -4, -2, 4, 4, 4}, scene_channels::all};
}

scene_foliage_window planned(const watched_map& watched, scene_manifest manifest) {
    auto plan = plan_scene_foliage(manifest, watched.generation, shore_scope());
    REQUIRE(std::holds_alternative<scene_foliage_window>(plan));
    return std::get<scene_foliage_window>(std::move(plan));
}

scene_acquisition_result acquired(const scene_foliage_window& window, scene_manifest manifest) {
    return acquire_scene(manifest, window.generation, window.dependency_scope, {.demand = window.limits},
                         scene_acquisition_foliage{window.demand(), window.chunks});
}

void check_stale(const scene_acquisition_result& result) {
    CHECK(result.status == scoped_scene_status::stale);
    CHECK_FALSE(result.scene);
    REQUIRE(result.detail.has_value());
    CHECK(filled(result.detail).reason == refusal_reason::document_stale_window);
}

void compare_public_windows(std::string_view scene, std::size_t expected = 22) {
    const auto path = std::filesystem::path("fixtures/map/maps") / scene;
    const auto whole = map_trace::opened(open_map::from_file((path / "whole.json").string()));
    const auto tiled = map_trace::opened(open_map::from_folder((path / "tiled").string()));
    const auto resident_generation = capture(*whole, scene);
    const auto pinned_generation = capture(*tiled, scene);
    std::size_t cases = 0;
    for (const auto& line :
         map_session::lines_of(std::string("fixtures/map/scene-windows-").append(scene).append(".tsv"))) {
        if (!line.starts_with("W\t"))
            continue;
        const auto row = columns<51>(line, '\t');
        CAPTURE(scene);
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        const bool stored = row[1] == "tiled";
        const window_scope scope(row);
        const auto acquired =
            acquire_scene(stored ? *tiled : *whole, stored ? pinned_generation : resident_generation, scope.value);
        compare_witness(acquired, row);
        CHECK(bool(acquired.scene) == (row[26] != "-"));
        if (acquired.scene && row[26] != "-") {
            compare_product(*acquired.scene, row);
        } else if (!acquired.scene) {
            CHECK(acquired.work.retained_bytes == 0);
        }
        ++cases;
    }
    CHECK(cases == expected);
}

space_scope point_seat(float x, float z) {
    space_scope seat{};
    seat.minimum = seat.maximum = {x, z};
    seat.roles = scene_roles;
    return seat;
}

} // namespace

TEST_CASE("public scene acquisitions reproduce managed window witnesses" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    SUBCASE("cave") { compare_public_windows("cave"); }
    SUBCASE("ledge") { compare_public_windows("ledge", 24); }
    SUBCASE("river") { compare_public_windows("river"); }
    SUBCASE("rooms") { compare_public_windows("rooms"); }
    SUBCASE("shore") { compare_public_windows("shore"); }
    SUBCASE("stacked") { compare_public_windows("stacked"); }
    SUBCASE("yard") { compare_public_windows("yard", 26); }
}

TEST_CASE("a far patch that is read for one record refuses no scene" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
    std::size_t cases = 0;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-windows-far-record.tsv")) {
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
        const auto acquired = acquire_scene(*map, generation, scope.value);
        compare_witness(acquired, row);
        REQUIRE(acquired.scene);
        compare_product(*acquired.scene, row);
        ++cases;
    }
    CHECK(cases == 9);
}

TEST_CASE("explicit foliage seats contribute facts without widening the main view" *
          doctest::test_suite("map_scene_acquisition")) {
    const auto map = map_trace::opened(open_map::from_folder("fixtures/map/maps/shore/tiled"));
    const auto generation = capture(*map, "shore");
    const auto* layer = generation->foliage_source()->find_layer("bank");
    REQUIRE(layer);
    REQUIRE_FALSE(layer->chunks.empty());
    const std::array seats{point_seat(1, 0), point_seat(2, 1)};
    const std::array chunks{scene_foliage_chunk_request{layer->id, layer->chunks.front().key}};
    scene_scope scope{};
    scope.surfaces.minimum = {-1, -1};
    scope.surfaces.maximum = {2, 2};
    scope.surfaces.roles = scene_roles;
    scope.draw = {-1, -128, -1, 2, 128, 2};
    std::size_t cases = 0;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-windows-foliage.tsv")) {
        const auto row = columns<43>(line, '\t');
        std::array<std::string_view, 51> aligned{};
        std::copy(row.begin() + 3, row.end(), aligned.begin() + 11);
        const auto requested = row[1] == "True" ? std::span<const scene_foliage_chunk_request>(chunks)
                                                : std::span<const scene_foliage_chunk_request>{};
        const auto answer =
            acquire_scene(*map, generation, scope, {}, scene_acquisition_foliage{{{}, seats}, requested});
        compare_witness(answer, aligned);
        REQUIRE(answer.scene);
        compare_product(*answer.scene, aligned);
        CHECK(answer.scene->surface_view().scope.minimum.x == scope.surfaces.minimum.x);
        CHECK(answer.scene->surface_view().scope.maximum.z == scope.surfaces.maximum.z);
        ++cases;
    }
    CHECK(cases == 2);
}

TEST_CASE("a later seat capacity refusal keeps the first seat's patch facts" *
          doctest::test_suite("map_scene_acquisition")) {
    const auto map = map_trace::opened(open_map::from_folder("fixtures/map/maps/shore/tiled"));
    const auto generation = capture(*map, "shore");
    const std::array seats{point_seat(1, 0), point_seat(2, 1)};
    const scene_acquisition_foliage request{{{}, seats}, {}};
    scene_scope scope{};
    scope.draw = {100, -128, 100, 101, 128, 101};
    scope.surfaces.minimum = {100, 100};
    scope.surfaces.maximum = {101, 101};
    scope.surfaces.roles = scene_roles;
    const auto control = acquire_scene(*map, generation, scope, {}, request);
    REQUIRE(control.scene);
    REQUIRE(control.work.patch_scopes > 0);
    CHECK(std::ranges::none_of(control.scene->surface_view().reads,
                               [](const auto& read) { return read.status == surface_patch_status::present; }));

    scene_acquisition_limits limits;
    limits.patch_scopes = control.work.patch_scopes - 1;
    const auto stopped = acquire_scene(*map, generation, scope, limits, request);
    CHECK(stopped.status == scoped_scene_status::capacity_exceeded);
    if (const auto& capacity = stopped.capacity) {
        CHECK(capacity->budget().view() == "MaxPatchScopes");
        CHECK(capacity->actual_count() == control.work.patch_scopes);
        CHECK(capacity->limit() == limits.patch_scopes);
    } else {
        FAIL("The last seat must name its exhausted scope allowance");
    }
    CHECK_FALSE(stopped.scene);
    CHECK(stopped.witness.known_empty.empty());
    CHECK(std::ranges::any_of(stopped.witness.present, [](const auto& key) { return key.kind == "Patch"; }));
}

TEST_CASE("a missing or damaged native dependency retains only the known scene witness" *
          doctest::test_suite("map_scene_acquisition")) {
    const auto files = map_session::files_of_map("shore");
    map_trace::scratch_folder folder;
    std::size_t cases = 0;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-windows-damage.tsv")) {
        const auto row = columns<51>(line, '\t');
        if (row[2] == "manifest-before-publish")
            continue;
        CAPTURE(row[2]);
        map_session::restore(folder.path, files);
        const auto map = map_trace::opened(open_map::from_folder(folder.path.string()));
        const auto generation = capture(*map, "shore");
        map_session::damage(folder.path, row[2]);
        const window_scope scope(row);
        const auto result = acquire_scene(*map, generation, scope.value);
        compare_witness(result, row);
        CHECK_FALSE(result.scene);
        CHECK(result.work.retained_bytes == 0);
        ++cases;
    }
    CHECK(cases == 3);
}

TEST_CASE("dependency scopes cannot widen any captured query allowance" *
          doctest::test_suite("map_scene_acquisition")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const auto source = capture(*map, "river");
    scene_scope scope{};
    scope.surfaces = point_seat(1, 1);
    scope.draw = {1, 0, 1, 1, 1, 1};
    scope.channels = scene_channels::all;
    const auto captured = acquire_scene(*map, source, scope);
    REQUIRE(captured.scene);
    CHECK(acquire_scene_dependencies(*map, *captured.scene, scope).scene);
    constexpr std::array query_fields{&space_query_limits::candidate_patches,     &space_query_limits::inspected_faces,
                                      &space_query_limits::support_intersections, &space_query_limits::page_reads,
                                      &space_query_limits::record_reads,          &space_query_limits::record_depth};
    constexpr std::array refinement_fields{&space_refinement_limits::source_faces_per_bound,
                                           &space_refinement_limits::pair_checks,
                                           &space_refinement_limits::faces,
                                           &space_refinement_limits::vertices,
                                           &space_refinement_limits::context_patches,
                                           &space_refinement_limits::context_faces};
    const auto denied = [&](const scene_scope& requested) {
        const auto result = acquire_scene_dependencies(*map, *captured.scene, requested);
        CHECK(result.status == scoped_scene_status::invalid);
        CHECK_FALSE(result.scene);
        CHECK(result.work.metadata_rows == 0);
        CHECK(result.witness.required.empty());
        CHECK(result.witness.present.empty());
        CHECK(result.witness.known_empty.empty());
        CHECK(result.witness.unavailable.empty());
        CHECK(result.witness.scope_digest == std::get<std::string>(hash_scene_scope(requested)));
    };
    for (const auto field : query_fields) {
        auto requested = scope;
        ++(requested.surfaces.limits.*field);
        denied(requested);
    }
    for (const auto field : refinement_fields) {
        auto requested = scope;
        ++(requested.surfaces.limits.refinement.emplace().*field);
        denied(requested);
    }
}

TEST_CASE("scene resource and native patch scope ceilings keep the managed first refusal" *
          doctest::test_suite("map_scene_acquisition")) {
    const auto map = map_trace::opened(open_map::from_folder("fixtures/map/maps/shore/tiled"));
    const auto source = capture(*map, "shore");
    std::int32_t allowance = 0;
    std::size_t cases = 0;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-windows-limits.tsv")) {
        if (line.starts_with("L\tshore\t")) {
            const auto header = columns<9>(line, '\t');
            allowance = number_of<std::int32_t>(header[3]);
            continue;
        }
        if (!line.starts_with("W\tshore\t"))
            continue;
        const auto row = columns<51>(line, '\t');
        scene_acquisition_limits limits;
        if (row[2] == "MaxSelectedResources")
            limits.demand.selected_resources = allowance;
        else if (row[2] == "MaxPatchScopes")
            limits.patch_scopes = allowance;
        else
            continue;
        CAPTURE(row[2]);
        CAPTURE(allowance);
        const window_scope scope(row);
        const auto result = acquire_scene(*map, source, scope.value, limits);
        compare_witness(result, row);
        CHECK(bool(result.scene) == (row[26] != "-"));
        ++cases;
    }
    CHECK(cases == 6);
}

namespace {

struct managed_ceiling {
    std::int64_t peak;
    std::string result;
};

void check_public_byte_ceilings(std::string_view scene) {
    using key = std::pair<std::string, std::string>;
    std::map<key, managed_ceiling> ceilings;
    for (const auto& line :
         map_session::lines_of(std::string("fixtures/map/scene-shared-bytes-").append(scene).append(".tsv"))) {
        const auto row = columns<5>(line, '\t');
        ceilings.emplace(key{std::string(row[0]), std::string(row[1])},
                         managed_ceiling{number_of<std::int64_t>(row[3]), std::string(row[2])});
    }
    REQUIRE_FALSE(ceilings.empty());
    const auto path = std::filesystem::path("fixtures/map/maps") / scene;
    const auto whole = map_trace::opened(open_map::from_file((path / "whole.json").string()));
    const auto tiled = map_trace::opened(open_map::from_folder((path / "tiled").string()));
    const auto resident_generation = capture(*whole, scene);
    const auto pinned_generation = capture(*tiled, scene);
    std::size_t compared = 0;
    for (const auto& line :
         map_session::lines_of(std::string("fixtures/map/scene-windows-").append(scene).append(".tsv"))) {
        if (!line.starts_with("W\t"))
            continue;
        const auto row = columns<51>(line, '\t');
        const auto managed = ceilings.find({std::string(row[1]), std::string(row[2])});
        if (managed == ceilings.end())
            continue;
        CAPTURE(scene);
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        CAPTURE(managed->second.peak);
        const bool stored = row[1] == "tiled";
        const window_scope scope(row);
        scene_acquisition_limits limit;
        limit.demand.prepared_bytes = managed->second.peak;
        scene_acquisition_admission shared(limit);
        auto result = acquire_scene(stored ? *tiled : *whole, stored ? pinned_generation : resident_generation,
                                    scope.value, {}, {}, &shared);
        CHECK(status_name(result.status) == managed->second.result);
        if (result.capacity) {
            CAPTURE(result.capacity->budget().view());
            CAPTURE(result.capacity->has(refusal_field::actual_count) ? result.capacity->actual_count() : 0);
            CHECK_FALSE(result.capacity.has_value());
        }
        if (result.scene) {
            CHECK(shared.counts().peak_bytes <= static_cast<std::uint64_t>(managed->second.peak));
            CHECK(shared.counts().retained_bytes == result.work.retained_bytes);
            result.scene.reset();
            CHECK(shared.counts().retained_bytes == 0);
        }
        CHECK(shared.counts().transient_bytes == 0);
        ++compared;
    }
    CHECK(compared == ceilings.size());
}

} // namespace

TEST_CASE("native scene windows fit their managed preparation peaks" *
          doctest::test_suite("map_scene_shared_byte_ceilings")) {
    SUBCASE("cave") { check_public_byte_ceilings("cave"); }
    SUBCASE("river") { check_public_byte_ceilings("river"); }
    SUBCASE("rooms") { check_public_byte_ceilings("rooms"); }
    SUBCASE("shore") { check_public_byte_ceilings("shore"); }
    SUBCASE("stacked") { check_public_byte_ceilings("stacked"); }
    SUBCASE("yard") { check_public_byte_ceilings("yard"); }
}

TEST_CASE("whole-world coverage needs both the draw and physical rectangles" *
          doctest::test_suite("map_scene_acquisition")) {
    using namespace map_prefab_inventory_trace;
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const auto verified = verify_assets(source(*map->lease().picture().root, "river"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto capture = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(verified));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
    const auto generation = std::get<std::shared_ptr<const scene_generation>>(capture);
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope full{{{}, {-32129, -32129}, {32129, 32129}, {}, {}, roles, {}, {}},
                           {-32129, -128, -32129, 32129, 128, 32129},
                           scene_channels::all};
    REQUIRE(acquire_scene(*map, generation, full).status == scoped_scene_status::whole_world_complete);
    auto cropped = full;
    cropped.draw.max_x = 32127;
    CHECK(acquire_scene(*map, generation, cropped).status == scoped_scene_status::complete_for_scope);
    cropped = full;
    cropped.surfaces.maximum.x = 32127;
    CHECK(acquire_scene(*map, generation, cropped).status == scoped_scene_status::complete_for_scope);
}

TEST_CASE("a world stays partial when its authored patches or owners are outside the requested bounds" *
          doctest::test_suite("map_scene_acquisition")) {
    using namespace map_prefab_inventory_trace;
    for (const auto label : {"native-surfaces-8", "markers-8"}) {
        CAPTURE(label);
        const auto folder = std::filesystem::path("fixtures/map/scene-growth") / label;
        auto text = file(folder / "whole.json");
        for (const auto key : {std::string_view("bounds"), std::string_view("playableBounds")}) {
            auto field = std::string(1, '"');
            field.append(key).push_back('"');
            const auto member = text.find(field);
            REQUIRE(member != std::string::npos);
            const auto begin = text.find('{', member);
            const auto end = text.find('}', begin);
            REQUIRE(begin != std::string::npos);
            REQUIRE(end != std::string::npos);
            text.replace(begin, end - begin + 1, R"({"minX":96,"minZ":-2,"maxX":104,"maxZ":2})");
        }
        const auto map = map_trace::opened(open_map::from_memory(text));
        const auto graph = document_graph(*map->lease().picture().root,
                                          [&](const asset_reference& row) { return file(folder / row.path); });
        const auto verified = verify_assets(graph);
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
        const auto capture =
            scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(verified));
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
        const auto generation = std::get<std::shared_ptr<const scene_generation>>(capture);
        constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
        const scene_scope full{
            {{}, {96, -2}, {104, 2}, {}, {}, roles, {}, {}}, {96, -128, -2, 104, 128, 2}, scene_channels::all};
        const auto result = acquire_scene(*map, generation, full);
        CHECK(result.status == scoped_scene_status::complete_for_scope);
        REQUIRE(result.scene);
        CHECK(result.scene->patches().empty());
    }
}

TEST_CASE("a selected placement carries the anchor of an attached record outside its physical window" *
          doctest::test_suite("map_scene_acquisition")) {
    using namespace map_prefab_inventory_trace;
    for (const auto& line : map_session::lines_of("fixtures/map/effective-children.tsv")) {
        if (!line.starts_with("reuse-captured-record\t"))
            continue;
        const auto row = columns<6>(line, '\t');
        auto document = std::string(row[3]);
        constexpr std::string_view empty_transfers = R"("transfers":[])";
        const auto transfers = document.find(empty_transfers);
        REQUIRE(transfers != std::string::npos);
        document.replace(
            transfers, empty_transfers.size(),
            R"("transfers":[{"instanceId":"unpacked","binding":{"child":{"kind":"Record","key":"back-wall"},"worldId":"back-wall","numericId":null,"removed":false}}])");
        const auto map = map_trace::opened(open_map::from_memory(document));
        const auto& root = map->lease().picture().root;
        const auto* set = root->prefabs();
        REQUIRE(set);
        REQUIRE_FALSE(set->data().attachments.empty());
        const auto& attachment = set->data().attachments.front();
        REQUIRE_FALSE(attachment.children.empty());
        const auto anchor = attachment.children.front().anchor;
        REQUIRE(anchor);
        const auto verified = verify_assets(source(*root, row[1]));
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
        const auto capture =
            scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(verified));
        const auto* failure = std::get_if<scene_capture_failure>(&capture);
        CAPTURE(failure ? static_cast<unsigned>(failure->status) : 0U);
        CAPTURE(failure && failure->detail ? static_cast<unsigned>(filled(failure->detail).reason) : 0U);
        CAPTURE(failure && failure->detail ? filled(failure->detail).field_path().view() : std::string_view{});
        CAPTURE(failure && failure->detail ? filled(failure->detail).entity_id().view() : std::string_view{});
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
        const auto generation = std::get<std::shared_ptr<const scene_generation>>(capture);
        const scene_scope scope{{{}, {100, 100}, {101, 101}, {}, {}, scene_roles, {}, {}},
                                {-16, -128, -16, 16, 128, 16},
                                scene_channels::placements};
        const auto result = discover_scene(*map, generation, scope);
        REQUIRE(result.status == scene_status::ready);
        CHECK(std::ranges::find(result.native_patches, filled(anchor)) != result.native_patches.end());
        return;
    }
    FAIL("The managed captured-record fixture is required");
}

TEST_CASE("a window reads map.json once at its start and once at its end at any map size and acquisition count" *
          doctest::test_suite("map_scene_acquisition")) {
    watched_map small;
    watched_map large(500);
    REQUIRE(large.original.size() > 2 * small.original.size());
    for (auto* watched : {&small, &large}) {
        window_manifest manifest(*watched->map);
        const auto window = planned(*watched, manifest);
        REQUIRE(acquired(window, manifest).scene);
        REQUIRE(acquired(window, manifest).scene);
        CHECK(watched->reads == 1);
        manifest.after_last_read(watched->generation->lease());
        CHECK(watched->reads == 2);
    }
    watched_map alone;
    REQUIRE(acquire_scene(*alone.map, alone.generation, shore_scope()).scene);
    CHECK(alone.reads == 2);
}

TEST_CASE("a map.json that changes at any time of a window or an acquisition is stale" *
          doctest::test_suite("map_scene_acquisition")) {
    watched_map watched;
    const auto held = watched.map->lease().generation();

    watched.change();
    const auto refused = plan_scene_foliage(*watched.map, watched.generation, shore_scope());
    const auto* failure = std::get_if<scene_foliage_window_failure>(&refused);
    REQUIRE(failure != nullptr);
    CHECK(failure->status == scene_status::stale);
    watched.restore();

    window_manifest manifest(*watched.map);
    const auto window = planned(watched, manifest);
    watched.change();
    CHECK(acquired(window, manifest).scene);
    auto end = scene_status::ready;
    try {
        manifest.after_last_read(watched.generation->lease());
    } catch (const scene_refused& stale) {
        end = stale.status;
    }
    CHECK(end == scene_status::stale);
    check_stale(acquired(window, *watched.map));
    watched.restore();

    watched.change();
    check_stale(acquire_scene(*watched.map, watched.generation, shore_scope()));
    watched.restore();

    watched.change_at = 2;
    check_stale(acquire_scene(*watched.map, watched.generation, shore_scope()));
    watched.restore();

    const auto after = acquired(planned(watched, *watched.map), *watched.map);
    REQUIRE(after.scene);
    CHECK(after.witness.generation == watched.generation->digest());
    CHECK(watched.map->lease().generation() == held);
}
