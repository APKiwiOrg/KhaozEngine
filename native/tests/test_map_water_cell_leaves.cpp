#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/water_cell_schedule.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <chrono>
#include <string>
#include <vector>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;
constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

struct observed_leaf {
    water_cell_address address;
    std::string scope;
    std::string digest;
    std::int32_t pairs;
    std::int32_t reads;
    std::int32_t triangles;
    std::size_t regions;
    bool operator==(const observed_leaf&) const = default;
};

std::shared_ptr<const scene_generation> capture_river(const open_map& map) {
    const auto assets = verify_assets(source(*map.lease().picture().root, "river"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    return std::get<std::shared_ptr<const scene_generation>>(captured);
}

struct observed_schedule {
    std::int64_t candidates = 0;
    std::uint64_t pair_checks = 0;
    std::size_t peak_limb_bytes = 0;
    std::int32_t scopes = 0;
    std::uint64_t faces = 0;
    std::size_t resources = 0;
    std::size_t native_queries = 0;
    std::size_t resolutions = 0;
    std::vector<observed_leaf> leaves;
};

enum class cache_pressure : std::uint8_t { none, between_slices, change_stamps };

struct schedule_slice {
    double padding;
    std::size_t cut;
};

observed_schedule observe(std::string_view form, schedule_slice slice,
                          std::int32_t pair_limit = water_work_limits{}.pair_checks,
                          khaoz::worlddata::map::refusal* refused = nullptr,
                          cache_pressure pressure = cache_pressure::none) {
    std::optional<map_trace::scratch_folder> touched;
    if (pressure == cache_pressure::change_stamps) {
        REQUIRE(form == "tiled");
        touched.emplace();
        map_session::restore(touched->path, map_session::files_of_map("river"));
    }
    const auto tiled_path = touched ? touched->path.string() : "fixtures/map/maps/river/tiled";
    const auto map = map_trace::opened(form == "tiled" ? open_map::from_folder(tiled_path)
                                                       : open_map::from_file("fixtures/map/maps/river/whole.json"));
    const scene_scope scope{{{}, {-1.75F, -1.75F}, {1.75F, 1.75F}, {}, {}, roles, {}, {}},
                            {-1.75, -128, -1.75, 1.75, 128, 1.75},
                            scene_channels::all,
                            slice.padding};
    const auto parent = acquire_scene(*map, capture_river(*map), scope);
    REQUIRE(parent.scene);
    const auto& water = parent.scene->product().annotations().water;
    if (!water) {
        FAIL("the river acquisition has no water");
        return {};
    }
    REQUIRE(water->bodies.size() == 1);
    const auto& body = water->bodies.front();
    const water_body_input input{body, water->media};
    const khaoz::fp::FpScope fp;
    water_work_limits limits{};
    limits.pair_checks = pair_limit;
    const water_cell_grid grid{2, 16};
    water_pair_budget pairs(limits.pair_checks, water_budget_mode::compile);
    scene_acquisition_admission admission(parent.scene->limits());
    scene_dependency_store dependencies(parent.scene->generation(), admission);
    auto plan_work = admission.begin();
    water_cell_schedule schedule(fp, input, pairs, limits, &plan_work);
    observed_schedule result;
    try {
        select_water_cell_schedule(schedule, scope, grid, pairs, result.candidates, &plan_work);
    } catch (const water_work_refusal& failure) {
        if (!refused)
            throw;
        *refused = failure.finding;
        result.pair_checks = pairs.charged();
        return result;
    }

    const std::vector addresses(schedule.cells.begin(), schedule.cells.end());
    const std::span ordered(addresses);
    const auto visit = [&](water_cell_address address, water_cell_leaf leaf) {
        REQUIRE(leaf.dependency.scene);
        if (!leaf.compiled) {
            FAIL("the leaf did not compile");
            return false;
        }
        result.peak_limb_bytes = std::max(result.peak_limb_bytes, leaf.limbs->peak());
        const auto* cell = std::get_if<water_body_geometry>(&*leaf.compiled);
        REQUIRE(cell);
        CHECK(cell->status == water_body_status::complete);
        result.leaves.push_back({address, leaf.dependency.witness.scope_digest, cell->digest, cell->work.pair_checks,
                                 cell->work.bound_reads, cell->work.triangles, cell->regions.regions.size()});
        return true;
    };
    REQUIRE(run_water_cell_leaves(fp, *map, *parent.scene, schedule, grid, ordered.first(slice.cut), limits, pairs,
                                  admission, visit, &dependencies));
    if (pressure == cache_pressure::between_slices) {
        const auto counts = admission.counts();
        auto required = admission.begin();
        required.reserve(static_cast<std::uint64_t>(parent.scene->limits().demand.prepared_bytes) -
                         counts.retained_bytes - counts.transient_bytes);
    }
    if (touched) {
        using namespace std::chrono_literals;
        for (const auto& entry : map_trace::fs::recursive_directory_iterator(touched->path / "tiles" / "surfaces"))
            if (entry.is_regular_file())
                map_trace::fs::last_write_time(entry.path(), entry.last_write_time() - 24h);
    }
    REQUIRE(run_water_cell_leaves(fp, *map, *parent.scene, schedule, grid, ordered.subspan(slice.cut), limits, pairs,
                                  admission, visit, &dependencies));
    result.pair_checks = pairs.charged();
    const auto counts = admission.counts();
    result.scopes = counts.patch_scopes;
    result.faces = counts.prepared_faces;
    result.resources = counts.selected_resources;
    CHECK(dependencies.cached_inventory_bytes() <= dependencies.cached_preparation_bytes());
    result.native_queries = dependencies.work().native_queries;
    result.resolutions = dependencies.work().resolved_products;
    return result;
}

} // namespace

TEST_CASE("canonical water leaves agree across each ordered split and managed dependency" *
          doctest::test_suite("map_water_cell_leaves")) {
    const auto rows = map_session::lines_of("fixtures/map/water-cell-leaves.tsv");
    std::size_t next = 0;
    std::size_t plans = 0;
    while (next < rows.size()) {
        if (rows[next].starts_with("refusal\t")) {
            const auto row = columns<7>(rows[next++], '\t');
            khaoz::worlddata::map::refusal refused(refusal_reason::value_outside_range);
            const auto capped = observe(row[1], {0, 0}, number_of<std::int32_t>(row[4]), &refused);
            CHECK(refused.reason == refusal_reason::work_capacity_exceeded);
            CHECK(refused.budget().view() == row[2]);
            CHECK(refused.actual_count() == number_of<std::int64_t>(row[3]));
            CHECK(refused.limit() == number_of<std::int64_t>(row[4]));
            CHECK(capped.candidates == number_of<std::int64_t>(row[5]));
            CHECK(capped.pair_checks == number_of<std::uint64_t>(row[6]));
            CHECK(capped.leaves.empty());
            continue;
        }
        const auto plan = columns<5>(rows[next++], '\t');
        REQUIRE(plan[0] == "plan");
        const double padding = plan[2] == "0" ? 0.0 : 0.5;
        const auto serial = observe(plan[1], {padding, 0});
        const auto count = number_of<std::size_t>(plan[4]);
        CAPTURE(plan[1]);
        CAPTURE(padding);
        CHECK(serial.candidates == number_of<std::int64_t>(plan[3]));
        REQUIRE(serial.leaves.size() == count);
        for (std::size_t n = 0; n < count; ++n) {
            REQUIRE(next < rows.size());
            const auto row = columns<11>(rows[next++], '\t');
            REQUIRE(row[0] == "leaf");
            const observed_leaf managed{{number_of<std::int32_t>(row[1]), number_of<std::int32_t>(row[2]),
                                         number_of<std::int64_t>(row[3]), number_of<std::int64_t>(row[4])},
                                        std::string(row[5]),
                                        std::string(row[6]),
                                        number_of<std::int32_t>(row[7]),
                                        number_of<std::int32_t>(row[8]),
                                        number_of<std::int32_t>(row[9]),
                                        number_of<std::size_t>(row[10])};
            CAPTURE(n);
            CHECK(serial.leaves[n] == managed);
        }
        REQUIRE(next < rows.size());
        const auto admission = columns<6>(rows[next++], '\t');
        REQUIRE(admission[0] == "admission");
        CHECK(serial.scopes == number_of<std::int32_t>(admission[1]));
        CHECK(serial.faces == number_of<std::uint64_t>(admission[2]));
        CHECK(serial.resources == number_of<std::size_t>(admission[3]));
        CHECK(serial.native_queries == number_of<std::size_t>(admission[4]));
        CHECK(serial.resolutions == number_of<std::size_t>(admission[5]));
        if (plans == 0)
            for (std::size_t n = 1; n < serial.leaves.size(); ++n) {
                CAPTURE(n);
                const auto split = observe(plan[1], {padding, n});
                CHECK(split.candidates == serial.candidates);
                CHECK(split.pair_checks == serial.pair_checks);
                CHECK(split.peak_limb_bytes == serial.peak_limb_bytes);
                CHECK(split.scopes == serial.scopes);
                CHECK(split.faces == serial.faces);
                CHECK(split.resources == serial.resources);
                CHECK(split.native_queries == serial.native_queries);
                CHECK(split.resolutions == serial.resolutions);
                CHECK(split.leaves == serial.leaves);
            }
        if (plans == 0) {
            constexpr std::size_t cut = 1;
            const auto pressured = observe(plan[1], {padding, cut}, water_work_limits{}.pair_checks, nullptr,
                                           cache_pressure::between_slices);
            const auto uncached_leaves = count - cut;
            CHECK(pressured.leaves == serial.leaves);
            CHECK(pressured.scopes == serial.scopes + static_cast<std::int32_t>(uncached_leaves));
            CHECK(pressured.faces == serial.faces);
            CHECK(pressured.resources == serial.resources);
            CHECK(pressured.native_queries == serial.native_queries + uncached_leaves);
            CHECK(pressured.resolutions == serial.resolutions + uncached_leaves);
        }
        if (plan[1] == "tiled" && padding == 0) {
            const auto changed =
                observe(plan[1], {padding, 1}, water_work_limits{}.pair_checks, nullptr, cache_pressure::change_stamps);
            CHECK(changed.leaves == serial.leaves);
            CHECK(changed.scopes == serial.scopes + 1);
            CHECK(changed.faces == serial.faces);
            CHECK(changed.resources == serial.resources);
            CHECK(changed.native_queries == serial.native_queries + 1);
            CHECK(changed.resolutions == serial.resolutions + 1);
        }
        ++plans;
    }
    CHECK(plans == 4);
}
