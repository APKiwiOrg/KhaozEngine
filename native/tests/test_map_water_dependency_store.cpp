#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/scene_dependency_store.hpp"
#include "worlddata/map/water_cell_schedule.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <string>
#include <vector>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;
constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

float coordinate(std::string_view text) { return std::stof(std::string(text)); }

scene_scope bounds(const std::array<std::string_view, 19>& row) {
    const auto min_x = coordinate(row[1]), min_z = coordinate(row[2]);
    const auto max_x = coordinate(row[3]), max_z = coordinate(row[4]);
    return {{{}, {min_x, min_z}, {max_x, max_z}, {}, {}, roles, {}, {}},
            {min_x, -100, min_z, max_x, 100, max_z},
            scene_channels::water};
}

std::string_view name(scoped_scene_status value) {
    constexpr std::array<std::string_view, 10> values{
        "CompleteForScope", "WholeWorldComplete", "Incomplete", "Missing",    "Corrupt", "Stale",
        "CapacityExceeded", "NotRepresentable",   "Invalid",    "OutOfMemory"};
    return values.at(static_cast<std::size_t>(value));
}

struct sequence_result {
    scoped_scene_status status = scoped_scene_status::complete_for_scope;
    std::optional<khaoz::worlddata::map::refusal> refusal;
    std::int64_t candidates = 0;
    std::size_t leaves = 0;
    std::int32_t scopes = 0;
    scene_dependency_work work{};
};

sequence_result observe(const open_map& map, const scoped_scene& captured, const scene_scope& scope,
                        water_cell_grid grid, const scene_acquisition_limits& allowance, bool reuse) {
    scene_acquisition_admission admission(allowance);
    std::optional<scene_dependency_store> dependencies;
    if (reuse)
        dependencies.emplace(captured.generation(), admission);
    const auto& water = captured.product().annotations().water;
    if (!water) {
        FAIL("the acquisition has no water");
        return {};
    }
    std::vector<const water_body*> ordered;
    for (const auto& body : water->bodies)
        ordered.push_back(&body);
    std::ranges::sort(ordered, ordinal_less{}, [](const auto* row) { return row->id; });
    const khaoz::fp::FpScope fp;
    const water_work_limits limits{};
    water_pair_budget pairs(limits.pair_checks, water_budget_mode::compile);
    sequence_result result;
    for (const auto* body : ordered) {
        auto work = admission.begin();
        const water_body_input input{*body, water->media};
        water_cell_schedule schedule(fp, input, pairs, limits, &work);
        select_water_cell_schedule(schedule, scope, grid, pairs, result.candidates, &work);
        const std::vector addresses(schedule.cells.begin(), schedule.cells.end());
        const auto output = [&](water_cell_address, water_cell_leaf leaf) {
            result.work.native_queries += leaf.dependency.work.native_queries;
            result.work.resolved_products += leaf.dependency.work.resolutions;
            if (!leaf.dependency.scene) {
                result.status = leaf.dependency.status;
                result.refusal = leaf.dependency.capacity;
                return false;
            }
            if (!leaf.compiled) {
                FAIL("the leaf did not compile");
                return false;
            }
            const auto* compiled = std::get_if<water_body_geometry>(&*leaf.compiled);
            REQUIRE(compiled);
            CHECK(compiled->status == water_body_status::complete);
            ++result.leaves;
            return true;
        };
        if (!run_water_cell_leaves(fp, map, captured, schedule, grid, addresses, limits, pairs, admission, output,
                                   dependencies ? &*dependencies : nullptr))
            break;
    }
    result.scopes = admission.counts().patch_scopes;
    if (dependencies)
        result.work = dependencies->work();
    return result;
}

} // namespace

TEST_CASE("water dependency admission shares verified queries across changed resolution keys" *
          doctest::test_suite("map_water_dependencies")) {
    for (const auto& line : map_session::lines_of("fixtures/map/water-dependency-scenarios.tsv")) {
        const auto row = columns<19>(line, '\t');
        CAPTURE(row[0]);
        const auto map = map_trace::opened(open_map::from_memory(row[7]));
        const auto assets =
            verify_assets(source(*map->lease().picture().root, row[0], "fixtures/map/water-dependency-files.json"));
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
        const auto pinned = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(pinned));
        const auto scope = bounds(row);
        const auto acquired = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(pinned), scope);
        REQUIRE(acquired.scene);
        scene_acquisition_limits allowance;
        allowance.patch_scopes = number_of<std::int32_t>(row[6]);
        const water_cell_grid grid{coordinate(row[5]),
                                   acquired.scene->generation().lease().picture().root->tile_size()};
        const auto reused = observe(*map, *acquired.scene, scope, grid, allowance, true);
        CHECK(name(reused.status) == row[8]);
        CHECK(reused.candidates == number_of<std::int64_t>(row[10]));
        CHECK(reused.scopes == number_of<std::int32_t>(row[12]));
        CHECK(reused.work.native_queries == number_of<std::size_t>(row[15]));
        CHECK(reused.work.resolved_products == number_of<std::size_t>(row[16]));
        const auto direct = observe(*map, *acquired.scene, scope, grid, allowance, false);
        CHECK(name(direct.status) == row[9]);
        CHECK(direct.work.native_queries == number_of<std::size_t>(row[17]));
        CHECK(direct.work.resolved_products == number_of<std::size_t>(row[18]));
    }
}

TEST_CASE("public water reuse fits ordinary windows and preserves the default scope refusal" *
          doctest::test_suite("map_water_dependency_seeds")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const auto assets = verify_assets(source(*map->lease().picture().root, "river"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto pinned = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(pinned));
    const scene_scope scope{{{}, {-3.75F, -3.75F}, {3.75F, 3.75F}, {}, {}, roles, {}, {}},
                            {-3.75, -128, -3.75, 3.75, 128, 3.75},
                            scene_channels::all};
    const auto acquired = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(pinned), scope);
    REQUIRE(acquired.scene);
    for (const auto& line : map_session::lines_of("fixtures/map/water-dependency-public.tsv")) {
        const auto row = columns<8>(line, '\t');
        const water_cell_grid grid{coordinate(row[0]), 16};
        CAPTURE(row[0]);
        const auto reused = observe(*map, *acquired.scene, scope, grid, {}, true);
        CHECK(name(reused.status) == row[1]);
        CHECK(reused.candidates == number_of<std::int64_t>(row[2]));
        CHECK(reused.scopes == number_of<std::int32_t>(row[4]));
        CHECK(reused.work.native_queries == number_of<std::size_t>(row[5]));
        CHECK(reused.work.resolved_products == number_of<std::size_t>(row[6]));
        if (reused.status == scoped_scene_status::complete_for_scope) {
            CHECK(reused.leaves == number_of<std::size_t>(row[3]));
            const auto direct = observe(*map, *acquired.scene, scope, grid, {}, false);
            REQUIRE(direct.refusal);
            CHECK(direct.refusal->budget().view() == "MaxPatchScopes");
            CHECK(direct.refusal->actual_count() == 257);
        } else {
            REQUIRE(reused.refusal);
            CHECK(reused.refusal->budget().view() == "MaxPatchScopes");
            CHECK(reused.refusal->actual_count() == number_of<std::int64_t>(row[7]));
        }
    }
}
