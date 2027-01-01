#include "map_leased_ground.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_capture_checks.hpp"
#include "worlddata/map/scene_dependency_store.hpp"
#include "worlddata/map/scene_effective_input.hpp"
#include "worlddata/map/scene_native.hpp"
#include "worlddata/map/scene_preparation_inventory.hpp"
#include "worlddata/map/scene_surface_admission.hpp"

#include <doctest/doctest.h>

#include <array>
#include <filesystem>
#include <optional>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;
constexpr std::array scene_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

std::shared_ptr<const scene_generation> capture(const open_map& map, std::string_view name = "cave") {
    const auto assets = verify_assets(map_prefab_inventory_trace::source(*map.lease().picture().root, name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    return std::get<std::shared_ptr<const scene_generation>>(captured);
}

std::string_view status_name(scoped_scene_status value) {
    constexpr std::array<std::string_view, 10> labels{
        "CompleteForScope", "WholeWorldComplete", "Incomplete", "Missing",    "Corrupt", "Stale",
        "CapacityExceeded", "NotRepresentable",   "Invalid",    "OutOfMemory"};
    return labels.at(static_cast<std::size_t>(value));
}

scene_scope admission_window(float low, float high) {
    return {{{}, {low, low}, {high, high}, {}, {}, scene_roles, {}, {}},
            {low, -128, low, high, 128, high},
            scene_channels::all};
}

void set_scene_admission_limit(scene_acquisition_limits& limits, std::string_view field, std::int64_t amount) {
    if (field == "MaxPatchScopes")
        limits.patch_scopes = static_cast<std::int32_t>(amount);
    else if (field == "MaxPreparedFaces")
        limits.prepared_faces = static_cast<std::int32_t>(amount);
    else if (field == "MaxSelectedResources")
        limits.demand.selected_resources = static_cast<std::int32_t>(amount);
    else
        limits.demand.prepared_bytes = amount;
}

void check_admission_row(const scene_acquisition_result& result, const scene_acquisition_admission& admission,
                         std::span<const std::string_view, 13> row) {
    const auto count = admission.counts();
    CHECK(status_name(result.status) == row[3]);
    CHECK(count.patch_scopes == number_of<std::int32_t>(row[7]));
    CHECK(count.prepared_faces == number_of<std::uint64_t>(row[8]));
    CHECK(count.selected_resources == number_of<std::size_t>(row[9]));
    CHECK(count.peak_bytes <= number_of<std::uint64_t>(row[10]));
    CHECK(count.retained_bytes <= number_of<std::uint64_t>(row[11]));
    CHECK(count.transient_bytes == 0);
    CHECK(bool(result.capacity) == (row[4] != "-"));
    if (result.capacity && row[4] != "-") {
        CHECK(result.capacity->budget().view() == row[4]);
        CHECK(result.capacity->actual_count() == number_of<std::int64_t>(row[5]));
        CHECK(result.capacity->limit() == number_of<std::int64_t>(row[6]));
    }
}

} // namespace

TEST_CASE("scene admission preserves cumulative work and replacement inventory" *
          doctest::test_suite("map_scene_shared_admission")) {
    std::optional<std::string> root;
    for (const auto& line : map_session::lines_of("fixtures/map/effective-products.tsv"))
        if (line.starts_with("partial-paint-product\t"))
            root.emplace(columns<4>(line, '\t')[2]);
    REQUIRE(root.has_value());
    const auto map = map_trace::opened(open_map::from_memory(filled(root)));
    const auto source = capture(*map);
    const auto first = admission_window(40, 41);
    const auto second = admission_window(-1, 7);
    std::optional<scene_acquisition_admission> admission;
    std::shared_ptr<const scoped_scene> current;
    std::uint64_t replacement_peak = 0;
    std::uint64_t first_peak = 0;
    std::uint64_t current_bytes = 0;
    std::optional<std::int64_t> managed_byte_limit;
    auto tested = 0;
    for (const auto& line : map_session::lines_of("fixtures/map/scene-shared-admission.tsv")) {
        if (line.starts_with("baseline-prefix\t"))
            continue;
        const auto row = columns<13>(line, '\t');
        const auto amount = number_of<std::int64_t>(row[1]);
        if (row[0] == "MaxPreparedBytes") {
            if (!managed_byte_limit)
                managed_byte_limit = amount;
            if (amount != filled(managed_byte_limit))
                continue;
        }
        CAPTURE(row[0]);
        CAPTURE(amount);
        CAPTURE(row[2]);
        if (row[2] == "1") {
            current.reset();
            scene_acquisition_limits limits;
            set_scene_admission_limit(limits, row[0], amount);
            admission.emplace(limits);
        }
        auto* shared = admission ? &*admission : nullptr;
        REQUIRE(shared != nullptr);
        const auto result = row[2] == "2" ? acquire_scene_dependencies(*map, *current, second, shared)
                                          : acquire_scene(*map, source, first, {}, {}, shared);
        check_admission_row(result, *shared, row);
        if (row[2] == "1")
            REQUIRE(result.scene);
        if (row[2] == "2" && result.scene) {
            CHECK(shared->counts().retained_bytes == current_bytes + result.work.retained_bytes);
            current = result.scene;
        } else if (row[2] == "1") {
            current = result.scene;
            current_bytes = result.work.retained_bytes;
        }
        if (row[0] == "MaxPreparedBytes") {
            if (row[2] == "1")
                first_peak = shared->counts().peak_bytes;
            if (row[2] == "2")
                replacement_peak = shared->counts().peak_bytes;
        }
        ++tested;
    }
    CHECK(tested == 21);
    CHECK(current_bytes > 0);
    scene_acquisition_limits limits;
    scene_acquisition_admission isolated(limits);
    const auto only_second = acquire_scene(*map, source, second, {}, {}, &isolated);
    REQUIRE(only_second.scene);
    const auto peak = current_bytes + isolated.counts().peak_bytes;
    REQUIRE(peak > first_peak);
    CHECK(replacement_peak == peak);
    limits.demand.prepared_bytes = static_cast<std::int64_t>(peak - 1);
    scene_acquisition_admission capped(limits);
    const auto initial = acquire_scene(*map, source, first, {}, {}, &capped);
    REQUIRE(initial.scene);
    const auto refused = acquire_scene_dependencies(*map, *initial.scene, second, &capped);
    CHECK(refused.status == scoped_scene_status::capacity_exceeded);
    REQUIRE(refused.capacity);
    const auto& capacity = filled(refused.capacity);
    CHECK(capacity.budget().view() == "MaxPreparedBytes");
    CHECK(capacity.actual_count() == static_cast<std::int64_t>(peak));
    CHECK(capacity.limit() == limits.demand.prepared_bytes);
    CHECK(capped.counts().retained_bytes == initial.work.retained_bytes);
    CHECK(capped.counts().transient_bytes == 0);
}

TEST_CASE("a revoked native query pays its patch scope again" * doctest::test_suite("map_scene_shared_admission")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/cave/whole.json"));
    const auto source = capture(*map);
    const auto& entries = source->native().patches;
    REQUIRE_FALSE(entries.empty());
    const std::array keys{entries.begin()->second->key.view()};
    scene_acquisition_limits ceilings;
    ceilings.patch_scopes = 1;
    scene_acquisition_admission admission(ceilings);
    scene_dependency_store dependencies(*source, admission);
    scene_native_limits limits;
    limits.patch_scopes = 1;
    const auto acquire = [&] {
        scene_native_work work{.patch_scopes = admission.counts().patch_scopes};
        auto scratch = admission.begin();
        return map_leased_ground::native(map->lease(), keys, limits, work, &admission, &scratch, &dependencies);
    };
    REQUIRE(std::holds_alternative<scene_native_input>(acquire()));
    CHECK(admission.counts().patch_scopes == 1);
    REQUIRE(std::holds_alternative<scene_native_input>(acquire()));
    CHECK(admission.counts().patch_scopes == 1);
    {
        auto pressure = admission.begin();
        pressure.reserve(static_cast<std::uint64_t>(ceilings.demand.prepared_bytes));
    }
    const auto result = acquire();
    REQUIRE(std::holds_alternative<scene_native_failure>(result));
    const auto& failed = std::get<scene_native_failure>(result);
    CHECK(failed.status == scene_native_status::capacity_exceeded);
    REQUIRE(failed.capacity);
    const auto& capacity = filled(failed.capacity);
    CHECK(capacity.budget().view() == "MaxPatchScopes");
    CHECK(capacity.actual_count() == 2);
    CHECK(capacity.limit() == 1);
}

TEST_CASE("the names of a patch that was read for a record are paid as long as somebody keeps them" *
          doctest::test_suite("map_scene_shared_admission")) {
    const auto lines = map_session::lines_of("fixtures/map/scene-windows-border.tsv");
    const auto stored = columns<3>(lines.front(), '\t');
    const auto map = map_trace::opened(open_map::from_memory(stored[2]));
    const auto source = capture(*map, stored[1]);
    const auto near = source->native().records.find("outside")->second;
    const auto far = source->native().patches.find("far/20/0")->second->key.view();
    scene_acquisition_admission admission({});
    const auto acquire = [&](std::span<const patch_key_view> keys) {
        scene_native_work work;
        auto scratch = admission.begin();
        auto answer = acquire_scene_native(source->ground(), *source->root(), keys, {}, work, &admission, &scratch);
        REQUIRE(std::holds_alternative<scene_native_input>(answer));
        return std::pair(std::get<scene_native_input>(std::move(answer)), scratch.bytes());
    };
    const auto names = [](const scene_native_input& input) {
        std::uint64_t bytes = 0;
        for (const auto& patch : input.patches)
            bytes += held_bytes(patch.held ? &*patch.held : nullptr);
        return bytes;
    };
    const auto [listed, listed_bytes] = acquire(std::array{near});
    const auto [whole, whole_bytes] = acquire(std::array{near, far});
    REQUIRE(listed.patches.size() == whole.patches.size());
    REQUIRE(names(listed) > names(whole));
    CHECK(listed_bytes - whole_bytes == names(listed) - names(whole));

    const space_query_limits limits;
    const auto inventory = [&](scene_native_input native) {
        const auto input = make_scene_effective_input(source, scene_value(merge_scene_owners(source, {})),
                                                      std::move(native), {}, false);
        auto children = scene_value(
            enumerate_effective_children(source->lease().picture().root, source->assets_owner(), input.enumeration));
        const auto product = build_effective_product(scene_value(build_effective_context(std::move(children))),
                                                     {.native = {}, .limits = limits, .prepared_bytes = 67'108'864});
        REQUIRE(std::holds_alternative<std::shared_ptr<const effective_product>>(product));
        return scene_product_inventory(*std::get<std::shared_ptr<const effective_product>>(product));
    };
    auto unlisted = listed;
    for (auto& patch : unlisted.patches)
        patch.held.reset();
    CHECK(inventory(listed) - inventory(unlisted) == names(listed));
}

TEST_CASE("discovery charges the resource before acquiring an owner" *
          doctest::test_suite("map_scene_shared_admission")) {
    const std::filesystem::path folder("fixtures/map/scene-growth/native-surfaces-8");
    const auto map = map_trace::opened(open_map::from_file((folder / "whole.json").generic_string()));
    const auto graph = document_graph(*map->lease().picture().root,
                                      [&](const asset_reference& row) { return file(folder / row.path); });
    const auto verified = verify_assets(graph);
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto pinned = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(verified));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(pinned));
    const auto source = std::get<std::shared_ptr<const scene_generation>>(pinned);
    scene_acquisition_limits limits;
    limits.demand.prepared_bytes = 511;
    scene_acquisition_admission admission(limits);
    auto scratch = admission.begin();
    const auto result = discover_scene(*map, source, admission_window(-1, 3), limits.demand, {},
                                       scene_merge_mode::defer, &admission, &scratch);
    CHECK(result.status == scene_status::capacity_exceeded);
    REQUIRE(result.detail);
    const auto& detail = filled(result.detail);
    CHECK(detail.budget().view() == "MaxPreparedBytes");
    CHECK(detail.actual_count() > detail.limit());
    CHECK(detail.limit() == 511);
}

TEST_CASE("one ledger counts a paint target once over all its acquisitions" *
          doctest::test_suite("map_scene_shared_admission")) {
    scene_acquisition_limits limits;
    limits.paint_targets = 2;
    scene_acquisition_admission shared(limits);
    std::int32_t scopes = 0;
    scene_surface_admission first(scopes, limits.patch_scopes, limits.paint_targets, &shared);
    scene_surface_admission second(scopes, limits.patch_scopes, limits.paint_targets, &shared);
    first.before_paint_target("floor");
    second.before_paint_target("floor");
    second.before_paint_target("deck");
    CHECK(shared.counts().foliage.paint_targets == 2);
    std::optional<refusal> refused;
    try {
        first.before_paint_target("roof");
    } catch (const refusal_error& error) {
        refused = error.detail;
    }
    CHECK(filled(refused).budget().view() == "MaxPaintTargets");
    CHECK(filled(refused).actual_count() == 3);
    CHECK(filled(refused).limit() == 2);
}
