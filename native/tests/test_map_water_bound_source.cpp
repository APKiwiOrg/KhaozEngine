#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/water_bound_read.hpp"
#include "worlddata/map/water_bound_source.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <fstream>
#include <optional>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;

std::string fraction(exact_value value) {
    auto text = std::to_string(value.numerator());
    if (value.denominator() != 1)
        text += "/" + std::to_string(value.denominator());
    return text;
}

std::string point(exact_point value) { return fraction(value.x) + "," + fraction(value.y) + "," + fraction(value.z); }

std::string_view name(space_refinement_status status) {
    switch (status) {
    case space_refinement_status::complete:
        return "Complete";
    case space_refinement_status::capacity_exceeded:
        return "CapacityExceeded";
    case space_refinement_status::not_representable:
        return "NotRepresentable";
    case space_refinement_status::invalid:
        return "Invalid";
    case space_refinement_status::missing_geometry:
        return "MissingGeometry";
    }
    return "Invalid";
}

void add(std::ostream& rows, std::string_view label, bool opening, bool turned, const space_refinement_limits& limits,
         std::optional<water_work_limits> limit = std::nullopt) {
    static constexpr patch_key_view key{"floor", 0, 0};
    static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
    static constexpr std::array<std::int32_t, 9> heights{-100, -93, -86, -79, -72, -65, -58, -51, -44};
    static constexpr std::array<surface_cell, 4> cells{
        {{1, 0, 0, 0, 0, 0}, {1, 0, 0, 0, 0, 0}, {1, 0, 0, 0, 0, 0}, {1, 0, 0, 0, 0, 0}}};
    static constexpr std::array<std::uint64_t, 1> presence{13};
    static constexpr std::array<std::int32_t, 1> opening_cells{1};
    static constexpr std::array<std::int32_t, 4> slots{0, 1, 64, 65};
    static constexpr bound_ref ceiling{bound_kind::open_top, std::nullopt, std::nullopt};
    const auto lower = opening ? bound_ref{bound_kind::horizontal_opening, {}, record_ref{"opening", key}}
                               : bound_ref{bound_kind::support_floor, "floor", {}};
    const space_footprint footprint{{"space", key}, key, slots, lower, ceiling};
    const std::array records{
        topology_record{"footprint", footprint},
        topology_record{"opening", horizontal_opening{key, opening_cells}},
        topology_record{"space", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
    };
    const auto patch = patch_storage::retain_view({key, {0, 0, 2, 2}, heights, cells, presence, {}, {}, records});
    const std::array reads{space_patch_read{key, surface_patch_status::present, &patch, {}}};
    const std::array surfaces{effective_surface{
        ground_surface{"floor", frame}, {}, turned ? std::optional(space_pose{1, 2, 1, 0.25, 1.5}) : std::nullopt}};
    map_effective_view view{};
    view.surfaces = surfaces;
    view.reads = reads;
    view.has_effective_context = turned;
    view.lists_every_surface = true;
    const khaoz::fp::FpScope scope;
    exact_value end;
    REQUIRE(exact_value::make(turned ? 4 : 2, 1, end) == exact_status::ok);
    if (limit) {
        water_work_meter meter(*limit);
        rows << label << '\t';
        try {
            const auto result =
                read_water_bound(scope, view, {"footprint", footprint, lower, {{}, {end, end}}}, limits, meter, false);
            const auto& detail = result.gap;
            rows << name(result.status) << ',' << result.geometry.faces.size() << ',' << result.patches.size() << ','
                 << (detail && detail->finding.detail.has(refusal_field::budget)
                         ? detail->finding.detail.budget().view()
                         : "-")
                 << ','
                 << (detail && detail->finding.detail.has(refusal_field::actual_count)
                         ? std::to_string(detail->finding.detail.actual_count())
                         : "-");
        } catch (const water_work_refusal& error) {
            rows << "CapacityExceeded,0,0," << error.finding.budget().view() << ',' << error.finding.actual_count();
        }
        const auto work = meter.work();
        rows << '\t' << work.bound_slots << ',' << work.bound_cells << ',' << work.bound_reads << ','
             << work.lower_faces << '\n';
        return;
    }
    const auto result = read_water_bound_faces(scope, view, {"footprint", footprint, lower, {{}, {end, end}}}, limits);
    rows << label << '\t';
    if (const auto* failure = std::get_if<water_bound_gap>(&result)) {
        const auto& finding = failure->finding.detail;
        rows << name(failure->status) << '\t' << static_cast<unsigned>(finding.reason) << ','
             << (finding.has(refusal_field::budget) ? finding.budget().view() : "-") << ','
             << (finding.has(refusal_field::actual_count) ? std::to_string(finding.actual_count()) : "-") << ','
             << (finding.has(refusal_field::limit) ? std::to_string(finding.limit()) : "-");
    } else {
        const auto& data = std::get<water_bound_faces>(result);
        rows << "Complete\t" << data.faces.size() << ',' << data.compatibility.size();
        for (const auto& face : data.faces)
            rows << '|' << face.key.owner << ',' << face.key.cell << ',' << static_cast<unsigned>(face.key.parent)
                 << ',' << face.key.child << ':' << point(face.vertices[0]) << ';' << point(face.vertices[1]) << ';'
                 << point(face.vertices[2]);
    }
    rows << '\n';
}

std::string trace() {
    std::ostringstream rows;
    add(rows, "floor-faces", false, false, {});
    add(rows, "floor-context-patches", false, false, {.context_patches = 0});
    add(rows, "floor-context-faces", false, false, {.context_faces = 3});
    add(rows, "floor-cell-inventory", false, false, {.source_faces_per_bound = 3});
    add(rows, "floor-source-faces", false, false, {.source_faces_per_bound = 5});
    add(rows, "opening-plane", true, false, {});
    add(rows, "opening-context-faces", true, false, {.context_faces = 1});
    add(rows, "opening-turned", true, true, {});
    add(rows, "floor-turned", false, true, {});
    add(rows, "bound-chunked", false, false, {.source_faces_per_bound = 2}, water_work_limits{});
    add(rows, "bound-single-cell-refusal", false, false, {.source_faces_per_bound = 1}, water_work_limits{});
    add(rows, "opening-bound-chunks", true, false, {.source_faces_per_bound = 2}, water_work_limits{});
    add(rows, "bound-cell-preflight", false, false, {.source_faces_per_bound = 2}, water_work_limits{.bound_cells = 4});
    add(rows, "bound-face-preflight", false, false, {.source_faces_per_bound = 2}, water_work_limits{.bound_faces = 3});
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_bound_source") {
    TEST_CASE("water bounds keep native and posed face geometry and first context capacity") {
        std::ifstream fixture("fixtures/map/water-bound-source.tsv");
        REQUIRE(fixture.is_open());
        std::istringstream actual(trace());
        for (std::string expected; std::getline(fixture, expected);) {
            if (expected.ends_with('\r'))
                expected.pop_back();
            CAPTURE(expected.substr(0, expected.find('\t')));
            std::string row;
            REQUIRE(static_cast<bool>(std::getline(actual, row)));
            CHECK(row == expected);
        }
        CHECK(actual.peek() == std::char_traits<char>::eof());
    }
}
