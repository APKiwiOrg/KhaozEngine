#include "common/fp_scope.hpp"
#include "map_allocation_sweep.hpp"
#include "map_grown_scene.hpp"
#include "map_plant_reviewed_case.hpp"
#include "map_prepared_roof_fixture.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/plant_clearance.hpp"
#include "worlddata/map/plant_instances.hpp"
#include "worlddata/map/plant_pose_geometry.hpp"
#include "worlddata/map/support_reach.hpp"
#include "worlddata/map/support_selection.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <memory>
#include <new>
#include <optional>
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

void open_scope(map::map_effective_view& view) {
    view.scope.minimum = {-1e6F, -1e6F};
    view.scope.maximum = {1e6F, 1e6F};
}

/// The surfaces of a view, one of them in a frame whose height datum is unknown.
std::vector<map::effective_surface> with_datum(const map::map_effective_view& view, std::string_view surface) {
    std::vector<map::effective_surface> surfaces(view.surfaces.begin(), view.surfaces.end());
    for (auto& row : surfaces)
        row.ground.frame.datum = row.ground.id == surface ? 1 : 0;
    return surfaces;
}

auto cold_view(const map::map_effective_view& view) {
    return [&view] { return std::make_unique<map::membership_cold_view>(view); };
}

map::exact_point raised(map::exact_xz at) {
    map::exact_value height;
    REQUIRE(map::exact_value::make(3, 2, height) == map::exact_status::ok);
    return {at.x, height, at.z};
}

swept_answer read_plant(map::plant_status status, const std::optional<map::refusal_reason>& refusal) {
    return {std::to_string(static_cast<int>(status)), refusal == std::optional{map::refusal_reason::out_of_memory},
            status == map::plant_status::capacity_exceeded};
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

TEST_SUITE("map_plant_allocations") {

    TEST_CASE("a sample and its clearance name missing memory and the same worker answers next") {
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("edge-of-fade");
        constexpr float x = 4.25F, z = 4.25F;
        struct prepared_edge {
            map::plant_ground ground;
            std::optional<map::plant_clearance> clearance;
            map::plant_worker worker;
        };
        sweep_allocations(
            [&] {
                // The ground keeps the cells it has decided, so every question starts from a new one.
                auto prepared = map::plant_ground::prepare(scope, fixture.view);
                REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
                auto made = std::make_unique<prepared_edge>(std::get<map::plant_ground>(std::move(prepared)));
                auto clearance = map::plant_clearance::prepare(scope, made->ground);
                REQUIRE(std::holds_alternative<map::plant_clearance>(clearance));
                made->clearance.emplace(std::get<map::plant_clearance>(std::move(clearance)));
                return made;
            },
            [&](prepared_edge& of) {
                const auto point = of.ground.sample(scope, x, z, of.worker);
                return map::filled(of.clearance).evaluate(scope, point, x, z, of.worker);
            },
            [](const map::plant_surface_point& answer) {
                auto read = read_plant(answer.status, answer.refusal);
                read.text.append(";").append(std::to_string(static_cast<int>(answer.reason)));
                read.text.append(";").append(std::to_string(answer.density));
                return read;
            });
    }

    TEST_CASE("a chunk that grows plants names missing memory up to its last instance") {
        const khaoz::fp::FpScope scope;
        for (const std::string_view name : {"plain", "edge-of-fade"})
            for (const bool cached : {false, true}) {
                INFO(name << " " << cached);
                const map_plant_tests::reviewed_case fixture(name);
                auto layer = *fixture.view.layer;
                layer.models = {{"tuft", 1.0F}, {"fern", 1.0F}};
                layer.scale_min = layer.scale_max = 1.0F;
                auto chunk = fixture.view;
                chunk.layer = &layer;
                map::plant_instance_options options;
                options.cache_cells = cached;
                const auto whole = map::plant_instances(scope, chunk, {}, options);
                REQUIRE(whole.models.size() == 2);
                REQUIRE(whole.instances.size() > 2);
                sweep_allocations(
                    [&] { return &chunk; },
                    [&](const map::plant_chunk_view& of) { return map::plant_instances(scope, of, {}, options); },
                    [](const map::plant_batch& batch) {
                        auto read = read_plant(batch.status, batch.refusal);
                        for (const auto& instance : batch.instances)
                            read.text.append(";").append(std::to_string(instance.position.x));
                        for (const auto& model : batch.models)
                            read.text.append(";").append(model);
                        return read;
                    },
                    cached ? map_space_tests::sweep_buffers::optional : map_space_tests::sweep_buffers::needed);
            }
    }

    TEST_CASE("a cell centre out of range is no centre, but missing memory is no answer") {
        const khaoz::fp::FpScope scope;
        const map_space_tests::prepared_fixture fixture(2);
        auto surface = *fixture.view.surface("floor");
        surface.pose = map::space_pose{0, 2e6, 0, 0, 1};
        const map::plant_grid_coordinates grid(scope, surface, 1.0F);
        sweep_allocations([&] { return &grid; },
                          [&](const map::plant_grid_coordinates& of) {
                              try {
                                  return read_plant(of.centre(scope, {0, 0}) ? map::plant_status::complete
                                                                             : map::plant_status::not_representable,
                                                    {});
                              } catch (const std::bad_alloc&) {
                                  const auto failure = map::plant_allocation_failure();
                                  return read_plant(failure.status, failure.refusal);
                              }
                          },
                          [](const swept_answer& answer) { return answer; });
    }

    TEST_CASE("a chunk on a frame without a range names the memory it did not find") {
        const khaoz::fp::FpScope scope;
        map_space_tests::prepared_fixture fixture(2);
        const auto surfaces = with_datum(fixture.view, "floor");
        fixture.view.surfaces = surfaces;
        map::foliage::layer layer{};
        layer.support = {map::foliage::support_kind::surface, "floor"};
        map::plant_chunk_view chunk{{.blockers = 0, .masks = 0}};
        chunk.effective = &fixture.view;
        chunk.layer = &layer;
        const auto at = fixture.portal_points.front();
        sweep_allocations(
            [&] { return &chunk; },
            [&](const map::plant_chunk_view& of) { return map::plant_space::prepare(scope, of, at, at, 4096); },
            [](const std::variant<map::plant_space, map::plant_failure>& made) {
                const auto* failure = std::get_if<map::plant_failure>(&made);
                return failure == nullptr ? swept_answer{"prepared", false, false}
                                          : read_plant(failure->status, failure->refusal);
            });
    }
}
