#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/membership_cold_query.hpp"
#include "worlddata/map/membership_prism.hpp"
#include "worlddata/map/prism_coverage_domain.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scene_bound_preparation.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <limits>
#include <map>
#include <memory_resource>
#include <optional>
#include <ostream>
#include <ranges>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
using ring_corners = std::vector<map::lattice_address>;

/// The rows of the managed driver by case.
std::map<std::string, std::string> managed_rows(const char* file) {
    std::ifstream from(file, std::ios::binary);
    REQUIRE(from.is_open());
    std::map<std::string, std::string> rows;
    std::string line;
    REQUIRE(std::getline(from, line));
    while (std::getline(from, line)) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto tab = line.find('\t');
        REQUIRE(tab != std::string::npos);
        rows.emplace(line.substr(0, tab), line.substr(tab + 1));
    }
    return rows;
}

template <typename Answer> std::string row_of(const Answer& answer) {
    const auto* failure = std::get_if<map::membership_cold_failure>(&answer);
    return failure == nullptr || !failure->reason() ? "-" : map_space_tests::refusal_row(*failure->reason());
}

std::string domain_row(std::string_view name, std::span<const map::water_rect> rects,
                       const std::vector<ring_corners>& corners) {
    const khaoz::fp::FpScope scope;
    const map::lattice_frame frame{{name.starts_with("far-") ? 3 : 1, 1}, {1, 1}, map::row_direction::positive_z};
    const std::vector<map::water_ring> rings(corners.begin(), corners.end());
    const auto made = map::prepare_prism_rings(scope, {frame, rects, rings}, std::size_t{64} << 20U, true);
    const auto* failure = std::get_if<map::membership_prepare_failure>(&made);
    return failure == nullptr || !failure->reason() ? "-" : map_space_tests::refusal_row(*failure->reason());
}

/// Teeth beside each other whose boxes all overlap although no two edges meet, so only the pair limit ends the sweep.
ring_corners leaning_teeth() {
    constexpr std::int64_t teeth = 3000, lean = 4 * teeth;
    ring_corners ring;
    for (std::int64_t i = 0; i < teeth; ++i) {
        ring.push_back({i, 0, 1});
        ring.push_back({i + lean, lean, 1});
    }
    ring.push_back({3 * lean, -1, 1});
    return ring;
}

void open_scope(map_space_tests::prepared_fixture& fixture) {
    fixture.view.scope.minimum = {-1e6F, -1e6F};
    fixture.view.scope.maximum = {1e6F, 1e6F};
}

std::string point_row(const map::map_effective_view& view, map::exact_xz at,
                      const map::membership_bound_context* shared = nullptr, bool column = false) {
    const khaoz::fp::FpScope fp;
    map::exact_value height;
    map::exact_value::make(3, 2, height);
    const map::exact_point point{at.x, height, at.z};
    const map::membership_cold_view cold(view);
    const auto answer = map::query_cold_membership(cold, map::cold_presentation(fp, view.scope, point),
                                                   column ? std::nullopt : std::optional{point}, {}, shared, column);
    const auto& reason = answer.observation.reason();
    const auto status = answer.observation.status();
    return (status == map::membership_status::context_unprepared ? "unprepared"
                                                                 : std::to_string(static_cast<int>(status))) +
           "|" + (reason ? map_space_tests::refusal_row(*reason) : "-");
}

/// A cell of the first patch of a surface, counted from the corner of its rectangle.
map::membership_bound_request cell_of(const map::map_effective_view& view, std::string_view surface, int column) {
    const auto found = std::ranges::find(view.reads, surface, [](const auto& read) { return read.key.surface_id; });
    REQUIRE(found != view.reads.end());
    const auto& rect = found->payload->data().rectangle;
    return {{static_cast<std::size_t>(found - view.reads.begin()), rect.min_z * 64 + rect.min_x + column}, {}};
}

map::membership_bound_context context_of(const map::map_effective_view& view,
                                         std::span<const map::membership_bound_request> cells,
                                         map::membership_patch_validation validated = {}) {
    auto made = map::membership_bound_context::prepare(view, cells, {64, 4096}, std::move(validated));
    REQUIRE(std::holds_alternative<map::membership_bound_context>(made));
    return std::get<map::membership_bound_context>(std::move(made));
}

std::string span_row(const map_space_tests::prepared_fixture& fixture, const map::membership_bound_context& context) {
    const khaoz::fp::FpScope fp;
    try {
        const auto cell = cell_of(fixture.view, "floor", 1).cell;
        return map::cold_span_height(fp, context, cell, fixture.centres[1], 3) ? "height" : "-";
    } catch (const map::membership_cold_failure& failure) {
        CHECK(failure.status() == map::membership_status::context_unprepared);
        return "unprepared|" + map_space_tests::refusal_row(*failure.reason());
    }
}

} // namespace

TEST_SUITE("map_spaces") {

    TEST_CASE("the refusals of domains and opening demands carry the fields of the managed ones") {
        const auto expected = managed_rows("fixtures/map/space-refusal-fields.tsv");
        std::map<std::string, std::string> rows;
        const ring_corners triangle{{0, 0, 1}, {4, 0, 1}, {0, 4, 1}};
        const map::water_rect square{0, 0, 4, 4};
        constexpr auto far = std::numeric_limits<std::int64_t>::max() / 2;
        const auto domain = [&](std::string name, const std::vector<map::water_rect>& rects,
                                const std::vector<ring_corners>& rings) {
            auto row = domain_row(name, rects, rings);
            rows.emplace(std::move(name), std::move(row));
        };
        domain("empty", {}, {});
        domain("short-ring", {square}, {{{0, 0, 1}, {4, 0, 1}}});
        domain("short-later-ring", {}, {triangle, {{0, 0, 1}}});
        domain("flat-rect", {square, {3, 0, 3, 4}}, {});
        domain("flat-ring", {square}, {triangle, {{0, 0, 1}, {1, 1, 1}, {2, 2, 1}}});
        domain("crossing-ring", {}, {triangle, {{0, 0, 1}, {4, 4, 1}, {4, 0, 1}, {0, 4, 1}}});
        domain("many-pieces", std::vector(map::max_prism_pieces + 1, square), {});
        domain("many-vertices", {}, {ring_corners(map::max_prism_vertices + 1, {0, 0, 1})});
        domain("far-rect", {square, {far, 0, far + 1, 1}}, {});
        domain("far-ring", {square}, {triangle, {{0, 0, 1}, {far, 0, 1}, {0, 4, 1}}});
        domain("many-pairs", {}, {leaning_teeth()});

        const khaoz::fp::FpScope fp;
        constexpr auto endless = std::numeric_limits<float>::infinity();
        for (const auto& [name, lower, upper] :
             {std::tuple{"prism-lower", -endless, 1.0F}, {"prism-upper", 1.0F, endless}, {"prism-flat", 2.0F, 2.0F}}) {
            map_space_tests::prepared_fixture room(6);
            open_scope(room);
            auto& prism = map_space_tests::edit_record<map::prism_domain>(room.view, "room-prism");
            prism.lower_y = lower;
            prism.upper_y = upper;
            const map::exact_point point{room.centres[0].x, {}, room.centres[0].z};
            const map::membership_cold_view cold(room.view);
            const auto answer =
                map::query_cold_membership(cold, map::cold_presentation(fp, room.view.scope, point), point);
            const auto& reason = answer.observation.reason();
            rows.emplace(name, reason ? map_space_tests::refusal_row(*reason) : "-");
        }

        map_space_tests::prepared_fixture invalid_coverage(6, "self-cross-room");
        auto& invalid_prism = map_space_tests::edit_record<map::prism_domain>(invalid_coverage.view, "room-prism");
        invalid_prism.upper_y = invalid_prism.lower_y;
        const auto* witness = invalid_coverage.view.record_witness("room-prism");
        REQUIRE(witness != nullptr);
        const auto* prism_record = invalid_coverage.view.record(witness->reference).record;
        REQUIRE(prism_record != nullptr);
        map::prism_coverage::room_domain strict{prism_record, &invalid_prism, 0, 0, 0, {}, {}};
        std::pmr::monotonic_buffer_resource scratch;
        map::prism_coverage::arithmetic math(scratch);
        std::optional<map::refusal> coverage;
        try {
            map::prism_coverage::compile_domain(fp, invalid_coverage.view, strict, math, scratch);
        } catch (const map::refusal_error& failure) {
            coverage = failure.detail;
        }
        REQUIRE(coverage);
        const auto fields = map_ground_tests::refused(map::filled(coverage));
        std::vector<std::string_view> sorted_fields;
        for (const auto field : std::string_view(fields) | std::views::split('|'))
            sorted_fields.emplace_back(field.begin(), field.end());
        std::ranges::sort(sorted_fields);
        std::string strict_row;
        for (const auto field : sorted_fields) {
            if (!strict_row.empty())
                strict_row.push_back('|');
            strict_row.append(field);
        }
        rows.emplace("coverage-invalid-payload", std::move(strict_row));

        const auto read_of = [](const map::map_effective_view& view, std::string_view surface) {
            auto read = view.reads.size();
            while (read != 0 && view.reads[read - 1].key.surface_id != surface)
                --read;
            REQUIRE(read != 0);
            return read - 1;
        };
        const auto demand = [&](std::string name, const map::map_effective_view& view,
                                std::span<const map::membership_bound_request> of,
                                map::membership_context_limits limits = {64, 4096}) {
            rows.emplace(std::move(name), row_of(map::membership_bound_context::prepare(view, of, limits)));
        };
        const map_space_tests::prepared_fixture fixture(1);
        const auto& view = fixture.view;
        const auto ceiling = read_of(view, "ceiling"), floor = read_of(view, "floor");
        const map::record_ref opening{"opening", view.reads[ceiling].key}, cave{"a-cave", view.reads[floor].key};
        const auto slot = std::get<map::horizontal_opening>(view.record(opening).record->value).slot_cells[0];
        using request = map::membership_bound_request;
        const request good{{ceiling, slot}, opening}, other_patch{{floor, slot}, opening},
            other_cell{{ceiling, slot - 1}, opening}, plain{{floor, slot}, {}};
        demand("later-other-patch", view, std::array{good, other_patch});
        demand("first-other-patch", view, std::array{other_patch});
        demand("later-other-cell", view, std::array{good, other_cell});
        demand("first-other-cell", view, std::array{other_cell});
        demand("no-opening", view, std::array{request{{ceiling, slot}, map::record_ref{"nowhere", opening.anchor}}});
        demand("no-opening-kind", view, std::array{request{{floor, slot}, cave}});
        demand("context-patches", view, std::array{good, plain}, {1, 4096});
        demand("context-faces", view, std::array{good, plain}, {64, 2});
        map::scene_acquisition_limits scene_limits;
        scene_limits.prepared_faces = 3;
        map::scene_acquisition_admission admission(scene_limits);
        auto workspace = admission.begin();
        try {
            demand("scene-faces", view,
                   std::array{plain, request{{floor, slot - 1}, {}}, request{{ceiling, slot - 1}, {}}},
                   {64, 4096, nullptr, false, map::scene_bound_preparation(&workspace)});
        } catch (const map::refusal_error& failure) {
            const auto& refused = failure.detail;
            rows.emplace("scene-faces", std::string(refused.budget().view()) + "|" +
                                            std::to_string(refused.actual_count()) + "|" +
                                            std::to_string(refused.limit()));
        }
        const auto& patch = view.reads[ceiling].payload->data();
        rows.emplace("present-cell", row_of(map::find_opening_cell(patch, slot - 1)));
        rows.emplace("outside-cell", row_of(map::find_opening_cell(patch, 0)));
        const map_space_tests::prepared_fixture present(1, "present-opening");
        demand("present-opening", present.view, std::array{good});

        const map_space_tests::prepared_fixture crowded(2, "face-limit-plus-one");
        const auto crowd = read_of(crowded.view, "floor");
        std::vector<request> all;
        for (std::int32_t i = 0; i < 1024; ++i)
            if (i % 64 < 40)
                all.push_back({{crowd, i}, {}});
        demand("patch-faces", crowded.view, all, {64, 1'000'000});
        const map_space_tests::prepared_fixture unread(2, "far-unloaded");
        demand("unread-patch", unread.view, std::array{request{{read_of(unread.view, "floor"), 0}, {}}});

        CHECK(rows.size() == expected.size());
        for (const auto& [name, row] : expected) {
            CAPTURE(name);
            CHECK(rows[name] == row);
        }
    }

    TEST_CASE("a point gives the refusal that the managed one gives first") {
        const auto expected = managed_rows("fixtures/map/space-point-refusals.tsv");
        std::map<std::string, std::string> rows;
        enum class top_chain : std::uint8_t { whole, brief, sourced };
        for (const auto& [name, top, patches] : {std::tuple{"source-bad-top", top_chain::brief, 0},
                                                 {"source-good-top", top_chain::whole, 0},
                                                 {"source-second", top_chain::sourced, 1},
                                                 {"source-first-of-two", top_chain::sourced, 0}}) {
            map::space_query_limits limits;
            limits.refinement.emplace().context_patches = patches;
            map_space_tests::prepared_fixture fixture(2, {}, limits);
            open_scope(fixture);
            const auto& bottom = map_space_tests::edit_record<map::boundary_chain>(fixture.view, "bottom");
            auto& chain = map_space_tests::edit_record<map::boundary_chain>(fixture.view, "top");
            const std::array ends{chain.vertices[0], map::chain_vertex{bottom.vertices[1].vertex, 215}};
            if (top == top_chain::brief)
                chain.vertices = ends;
            if (top == top_chain::sourced)
                chain.source_patch = fixture.view.reads[0].key;
            rows.emplace(name, point_row(fixture.view, fixture.portal_points[4]));
        }

        map_space_tests::prepared_fixture halls(2, "child-cave");
        open_scope(halls);
        std::vector<map::effective_surface> surfaces(halls.view.surfaces.begin(), halls.view.surfaces.end());
        const auto wrong_patch = cell_of(halls.view, "ceiling", 0).cell.read;
        for (const auto& [id, parent] : {std::pair{"hall-a", "a-cave"}, {"hall-b", "e-child"}}) {
            auto hall = *halls.view.surface("floor");
            hall.ground.id = id;
            hall.indoor = map::space_indoor_span{id, {parent, halls.view.reads[wrong_patch].key}, 0, 1, {}};
            surfaces.push_back(hall);
        }
        halls.view.surfaces = surfaces;
        rows.emplace("column-first-span", point_row(halls.view, halls.centres[0], nullptr, true));

        const std::array<map::space_storey, 1> newer{{{"storey", {}, 2}}}, owned{{{"storey", "other", 1}}};
        for (const std::string_view fault : {"missing-storey", "storey-version", "storey-owner", "null-instance",
                                             "wrong-parent", "pose-prism-frozen"}) {
            map_space_tests::prepared_fixture fixture(6, fault);
            open_scope(fixture);
            if (fault == "storey-version")
                fixture.view.building.storeys = newer;
            if (fault == "storey-owner")
                fixture.view.building.storeys = owned;
            std::vector<map::space_record_read> records(fixture.view.records.begin(), fixture.view.records.end());
            for (auto& row : records)
                if (fault == "pose-prism-frozen" && row.reference.id == "room-prism")
                    row.pose = map::space_pose{1'001'000, 0, 0, 0, 1};
            fixture.view.records = records;
            rows.emplace(fault, point_row(fixture.view, fixture.centres[0]));
        }

        map_space_tests::prepared_fixture plain(2), wide(2, "wide-border"), opened(1), posed(2, {}, {}, true);
        for (auto* fixture : {&plain, &wide, &opened, &posed})
            open_scope(*fixture);
        const auto floor = cell_of(plain.view, "floor", 0), ceiling = cell_of(plain.view, "ceiling", 0);
        const auto shared = [&](std::string name, const map_space_tests::prepared_fixture& fixture,
                                const map::membership_bound_context& context, map::exact_xz at) {
            rows.emplace(std::move(name), point_row(fixture.view, at, &context));
        };
        shared("unbound-patch", wide, context_of(wide.view, std::array{cell_of(wide.view, "floor", 0)}),
               wide.centres[1]);
        shared("unbound-cell", plain, context_of(plain.view, std::array{floor, ceiling}), plain.centres[1]);
        shared(
            "unbound-opening", opened,
            context_of(opened.view, std::array{cell_of(opened.view, "floor", 1), cell_of(opened.view, "ceiling", 1)}),
            opened.centres[1]);
        shared("unbound-source", plain, context_of(plain.view, std::array{ceiling}), plain.portal_points[4]);
        shared("unbound-source-cell", plain, context_of(plain.view, std::array{floor}), plain.portal_points[4]);
        rows.emplace("span-patch", span_row(plain, context_of(plain.view, std::array{ceiling})));
        rows.emplace("span-cell", span_row(plain, context_of(plain.view, std::array{floor})));
        map::membership_patch_validation validated;
        validated.reset(posed.view.reads.size());
        const auto known = map::validate_membership_patch(posed.view, posed.view.reads[floor.cell.read].key, validated,
                                                          64, "ValidatedPatch");
        REQUIRE(std::holds_alternative<std::size_t>(known));
        rows.emplace("span-posed-patch",
                     span_row(posed, context_of(posed.view, std::array{ceiling}, std::move(validated))));
        rows.emplace("span-posed-cell", span_row(posed, context_of(posed.view, std::array{floor})));

        CHECK(rows.size() == expected.size());
        for (const auto& [name, row] : expected) {
            CAPTURE(name);
            CHECK(rows[name] == row);
        }
    }
}
