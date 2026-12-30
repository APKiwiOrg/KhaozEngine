#include "common/fp_scope.hpp"
#include "counted_allocations.hpp"
#include "map_allocation_sweep.hpp"
#include "map_grown_scene.hpp"
#include "map_prepared_roof_fixture.hpp"
#include "map_roof_byte_fixture.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_byte_sizes.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/support_reach.hpp"
#include "worlddata/map/support_selection.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <new>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
using map_space_tests::sweep_allocations;
using map_space_tests::swept;
using map_space_tests::swept_answer;
using map_space_tests::with_datum;

void open_scope(map::map_effective_view& view) {
    view.scope.minimum = {-1e6F, -1e6F};
    view.scope.maximum = {1e6F, 1e6F};
}

auto cold_view(const map::map_effective_view& view) {
    return [&view] { return std::make_unique<map::membership_cold_view>(view); };
}

map::exact_point raised(map::exact_xz at) {
    map::exact_value height;
    REQUIRE(map::exact_value::make(3, 2, height) == map::exact_status::ok);
    return {at.x, height, at.z};
}

swept_answer read_preparation(const std::variant<map::membership_prepared_view, map::membership_prepare_failure>& of) {
    const auto* failure = std::get_if<map::membership_prepare_failure>(&of);
    return failure == nullptr ? swept_answer{"prepared", false, false} : swept(*failure, "");
}

} // namespace

TEST_SUITE("map_space_allocations") {

    TEST_CASE("a support question ends at its interrupted room query, not at a full list of hits") {
        const khaoz::fp::FpScope fp;
        map::space_query_limits limits;
        limits.support_intersections = 0;
        map_space_tests::prepared_fixture fixture(2, {}, limits);
        open_scope(fixture.view);
        const auto point = raised(fixture.centres[0]);
        const map::support_request request{map::cold_presentation(fp, fixture.view.scope, point), {}, {}, {}, 2, 2, {}};
        sweep_allocations(
            cold_view(fixture.view),
            [&](const map::membership_cold_view& view) { return map::select_support(view, request, false, point); },
            [](const map::support_outcome& answer) { return swept(answer.result, ""); });
    }

    TEST_CASE("a pending source patch that finds no memory wins over a later band") {
        const khaoz::fp::FpScope fp;
        map::space_query_limits limits;
        limits.refinement.emplace().context_patches = 0;
        map_space_tests::prepared_fixture fixture(2, {}, limits);
        open_scope(fixture.view);
        auto& top = map_space_tests::edit_record<map::boundary_chain>(fixture.view, "top");
        const std::array ends{top.vertices[0], top.vertices[0]};
        top.vertices = ends;
        const auto point = raised(fixture.portal_points[4]);
        const auto frame = map::cold_presentation(fp, fixture.view.scope, point);
        sweep_allocations(
            cold_view(fixture.view),
            [&](const map::membership_cold_view& view) { return map::query_cold_membership(view, frame, point); },
            [](const map::membership_cold_result& answer) { return swept(answer.observation, ""); });
    }

    TEST_CASE("a footprint owner that finds no memory ends the reach even where its refusal never counts") {
        const khaoz::fp::FpScope fp;
        const map_space_tests::grown_scene scene(2, [](auto& records, auto& of) {
            using map_space_tests::grown_scene;
            const auto footprint = grown_scene::find(records, "footprint");
            auto& portal = std::get<map::cave_portal>(grown_scene::find(records, "portal").value);
            portal.from_space = portal.to_space = of.at("c-outside");
            for (const std::string_view id : {"d-low", "e-high"})
                records.push_back({id, map::space_record{map::space_kind::cave, {}, {}, {}, {}, {}, {}}});
            auto& openings = of.references.emplace_back();
            openings.push_back(of.at("hatch"));
            auto& portals = of.references.emplace_back();
            portals.push_back(of.at("portal"));
            records.push_back({"link", map::vertical_link{of.at("e-high"), of.at("d-low"), openings, portals, {}}});
            static constexpr std::array<std::int32_t, 1> cells{0};
            records.push_back(
                {"hatch", map::horizontal_opening{{"ceiling", of.anchor.slot_x, of.anchor.slot_z}, cells}});
            auto known = footprint, unknown = footprint;
            known.id = "g-known";
            unknown.id = "h-unknown";
            std::get<map::space_footprint>(known.value).space = of.at("a-cave");
            std::get<map::space_footprint>(known.value).upper.opening = of.at("hatch");
            std::get<map::space_footprint>(unknown.value).space = of.at("missing");
            std::erase_if(records, [](const auto& row) { return row.id == "footprint"; });
            records.push_back(known);
            records.push_back(unknown);
        });
        const auto point = scene.fixture.portal_points[1];
        using answer = std::variant<map::reachable_support, map::membership_cold_failure>;
        sweep_allocations(
            cold_view(scene.view),
            [&](const map::membership_cold_view& view) -> answer {
                try {
                    return map::support_reachable(fp, view, "a-cave", view.footprints(), point);
                } catch (const map::membership_cold_failure& failure) {
                    return failure;
                } catch (const std::bad_alloc&) {
                    return map::membership_allocation_failure();
                }
            },
            [](const answer& of) {
                if (const auto* failure = std::get_if<map::membership_cold_failure>(&of))
                    return swept(*failure, "");
                CHECK(std::get<map::reachable_support>(of).contains("d-low"));
                return swept_answer{std::to_string(std::get<map::reachable_support>(of).size()), false, false};
            });
    }

    TEST_CASE("the first face over the limit ends preparation before the next cell diagnostic") {
        namespace counted = khaoz::test;
        using status = map::membership_prepare_status;
        const map_space_tests::prepared_fixture prefix(2, "face-limit-plus-one");
        const auto start = counted::scalar_allocations();
        const auto full = map::membership_prepared_view::build(prefix.view);
        const auto before_diagnostic = counted::scalar_allocations() - start;
        REQUIRE(std::holds_alternative<map::membership_prepare_failure>(full));
        REQUIRE(std::get<map::membership_prepare_failure>(full).status() == status::capacity_exceeded);
        for (const std::string_view fault :
             {"face-limit-plus-one-then-bad", "face-limit-then-bad", "bad-then-crowded"}) {
            CAPTURE(fault);
            const map_space_tests::prepared_fixture fixture(2, fault);
            counted::fail_allocation_after(before_diagnostic);
            const auto answer = map::membership_prepared_view::build(fixture.view);
            const bool untouched = counted::allocation_failure_pending();
            counted::cancel_allocation_failure();
            const auto* failure = std::get_if<map::membership_prepare_failure>(&answer);
            REQUIRE(failure != nullptr);
            CHECK(failure->status() == status::capacity_exceeded);
            const bool over = fault == "face-limit-plus-one-then-bad";
            CHECK(untouched == over);
            CHECK(failure->reason().has_value() == !over);
            CHECK(failure->out_of_memory() == !over);
        }
    }

    TEST_CASE("a preparation ends where a dropped refusal finds no memory") {
        const auto build = [](const map::map_effective_view& of) { return map::membership_prepared_view::build(of); };
        for (const auto& [seed, fault] : {std::pair{0, std::string_view{"alias-chain"}},
                                          {2, "portal-over-face-miss"},
                                          {2, "ceiling-datum"},
                                          {2, "unknown-floor"}}) {
            INFO("seed " << seed << " " << fault);
            map_space_tests::prepared_fixture fixture(seed, fault);
            const auto surfaces = with_datum(fixture.view, fault == "ceiling-datum" ? "ceiling" : "");
            fixture.view.surfaces = surfaces;
            if (fault == "unknown-floor")
                map_space_tests::edit_record<map::space_footprint>(fixture.view, "footprint").lower.surface_id = fault;
            sweep_allocations([&] { return &fixture.view; }, build, read_preparation);
        }
    }
}

TEST_SUITE("map_roof_allocations") {

    TEST_CASE("building the cells returns the patch masks and their allowance exactly once") {
        namespace charge = map::membership_byte_sizes;
        namespace counted = khaoz::test;
        const khaoz::fp::FpScope fp;
        const map_space_tests::roof_byte_fixture fixture(1, "open-top", 384);
        const auto scene = fixture.scene();
        const auto& view = scene.view;
        const auto measured = map::membership_preparation::measure(view, {}, true);
        const auto& prep = std::get<map::membership_preparation>(measured);
        constexpr std::size_t allowance = 1U << 20U;
        map::membership_byte_refusal refused;
        auto planned = map::plan_membership_demands(view, prep.records(), allowance, nullptr, &refused);
        auto& demands = std::get<map::membership_demands>(planned);
        const auto bounds = charge::bound_demand + demands.associations * charge::cell_demand;
        const auto masks = map::membership_patch_demands::table_bytes + map::membership_patch_demands::row_bytes;
        CHECK(demands.retained_bytes() == bounds + masks);
        const auto live = counted::live_bytes();
        std::size_t remaining = 0, retained = 0;
        {
            const map::membership_prepare_limits limits{262144, allowance - bounds - masks, &refused};
            const auto made = map::membership_cells::build(fp, view, prep.inventory(), demands, limits);
            const auto& cells = std::get<map::membership_cells>(made);
            remaining = cells.remaining().bytes;
            retained = bounds + charge::rank + charge::patch_product + cells.rows().size() * charge::cell_product +
                       map::filled(cells.patch(0).physical).storage_bytes();
        }
        const auto returned = live - counted::live_bytes();
        CHECK(returned >= static_cast<std::ptrdiff_t>(sizeof(map::membership_patch_demand)));
        CHECK(demands.patches.size() == 0);
        CHECK(remaining + retained == allowance);
    }

    TEST_CASE("every byte budget of a scene names a failed allocation before its own refusal") {
        const map_space_tests::prepared_roof_fixture fixture(2);
        map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
        const auto whole = map::roof_evaluation_buffer::prepare(scene);
        REQUIRE(whole.buffer);
        const auto header = map::filled(whole.counts).header.bytes;
        scene.limits.prepared_bytes = header;
        std::size_t budgets = 0;
        for (bool prepared = false; !prepared; scene.limits.prepared_bytes += header / 4) {
            CAPTURE(scene.limits.prepared_bytes);
            REQUIRE(++budgets < 200);
            prepared = map::roof_evaluation_buffer::prepare(scene).buffer.has_value();
            sweep_allocations([&] { return &scene; },
                              [](const map::roof_scene& of) { return map::roof_evaluation_buffer::prepare(of); },
                              [](const map::roof_prepare_result& result) { return swept(result, ""); });
        }
        CHECK(budgets > 2);
    }
}
