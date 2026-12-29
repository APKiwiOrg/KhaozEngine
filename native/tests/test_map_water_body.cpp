#include "worlddata/map/filled.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/water_body.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

struct body_case {
    std::string_view name;
    std::string_view medium = "water";
    bool empty = false;
    water_work_limits limits{};
    bool occupied = false;
    bound_kind upper = bound_kind::open_top;
    bool missing_lattice = false;
    bool connected = false;
    bool long_cuts = false;
};

static constexpr std::array<body_case, 12> cases{{
    {"flat-open"},
    {"empty-domain", "water", true},
    {"unknown-medium", "lost"},
    {"pieces-before-medium", "lost", false, {.pieces = 0}},
    {"footprint-before-bounds", "water", false, {.footprint_cells = 0}},
    {"faces-before-emission", "water", false, {.bound_faces = 1}},
    {"triangle-cap", "water", false, {.triangles = 1}},
    {"prism-volume", "water", false, {}, true},
    {"occupied-bound-refusal", "water", false, {}, true, bound_kind::legacy_exterior_v1, false, true},
    {"occupied-retry-bound-limit", "water", false, {.bound_faces = 5, .reads = {.pair_checks = 1}}, true},
    {"occupied-refinement-pair-limit", "water", false, {.reads = {.pair_checks = 1}}, true},
    {"occupied-missing-lattice", "water", false, {}, true, bound_kind::open_top, true},
}};

struct outline_shape {
    int radius;
    int bottom;
    int top;
};

std::vector<lattice_address> outline(outline_shape shape) {
    constexpr std::int64_t center = 786'432, stride = 256;
    std::vector<lattice_address> points;
    points.reserve(2 * static_cast<std::size_t>(shape.radius) + 3);
    for (std::int64_t step = -shape.radius; step <= shape.radius; ++step)
        points.push_back({center + step * stride, shape.bottom + step * step, 1});
    points.push_back({center + shape.radius * stride, shape.top, 1});
    points.push_back({center - shape.radius * stride, shape.top, 1});
    return points;
}

std::string point(exact_point value) {
    return water_rational_text(value.x) + "," + water_rational_text(value.y) + "," + water_rational_text(value.z);
}

std::string answer(const body_case& row, std::string_view patch_digest) {
    static constexpr patch_key_view floor{"floor", 0, 0};
    static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
    static constexpr std::array<std::int32_t, 6> heights{-200, -200, -200, -200, -200, -200};
    static constexpr surface_cell cell{1, 0, 0, 0, 0, 0};
    static constexpr std::array cells{cell, cell};
    static constexpr std::array<std::uint64_t, 1> presence{1};
    static constexpr std::array<std::int32_t, 1> footprint_slots{0};
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    static constexpr std::array rects{water_rect{0, 0, 1, 1}};
    static constexpr record_ref room{"room", floor};
    static constexpr std::array covered{record_ref{"pond", floor}, room};
    const auto covers = std::span(covered).first(row.connected ? 2U : 1U);
    static constexpr std::array media{water_medium{"water", 0.75F}};
    const auto lattice = row.missing_lattice ? patch_key_view{"absent", 0, 0} : floor;
    const auto upper_surface =
        row.upper == bound_kind::open_top ? std::nullopt : std::optional<std::string_view>("floor");
    std::vector rows{
        topology_record{"footprint", space_footprint{covers.front(),
                                                     lattice,
                                                     footprint_slots,
                                                     {bound_kind::support_floor, "floor", {}},
                                                     {row.upper, upper_surface, {}}}},
        topology_record{"pond", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
    };
    const auto outer = row.long_cuts ? outline({256, 65'536, 327'680}) : std::vector<lattice_address>{};
    const auto inner = row.long_cuts ? outline({252, 81'920, 311'296}) : std::vector<lattice_address>{};
    const std::array<water_ring, 1> outer_ring{outer}, inner_ring{inner};
    if (row.occupied) {
        rows.push_back({"room", space_record{space_kind::room, covers.front(), {}, {}, {}, {}, {}}});
        if (row.long_cuts) {
            constexpr ground_frame fine{{{1, 1'048'576}, {1, 100}, row_direction::positive_z}};
            constexpr record_ref nested{"nested-room", floor};
            rows.push_back(
                {"volume",
                 prism_domain{room, covers.front(), "", "storey", {fine.lattice, {}, outer_ring}, -1.F, 1.F}});
            rows.push_back({nested.id, space_record{space_kind::room, room, {}, {}, {}, {}, {}}});
            rows.push_back({"nested-volume",
                            prism_domain{nested, room, "", "storey", {fine.lattice, {}, inner_ring}, -0.5F, 0.5F}});
            std::ranges::sort(rows, ordinal_less{}, &topology_record::id);
        } else {
            rows.push_back(
                {"volume", prism_domain{room, covers.front(), "", "storey", {frame.lattice, rects, {}}, -0.5F, 0.5F}});
        }
    }
    if (row.connected) {
        static constexpr std::array<std::int32_t, 1> open_slots{1};
        static constexpr std::array openings{record_ref{"opening", floor}};
        rows.push_back({"opening", horizontal_opening{floor, open_slots}});
        rows.push_back({"link", vertical_link{covers.front(), room, openings, {}, {}}});
        std::ranges::sort(rows, ordinal_less{}, &topology_record::id);
    }
    const auto width = row.connected ? 2 : 1;
    const auto patch = patch_storage::retain_view({floor,
                                                   {0, 0, width, 1},
                                                   std::span(heights).first(row.connected ? 6U : 4U),
                                                   std::span(cells).first(row.connected ? 2U : 1U),
                                                   presence,
                                                   {},
                                                   {},
                                                   rows});
    const std::array reads{space_patch_read{floor, surface_patch_status::present, &patch, patch_digest}};
    std::vector<space_record_read> witness;
    witness.reserve(rows.size());
    for (const auto& record : rows)
        witness.push_back({{record.id, floor}, {}});
    const std::string semantic(64, 'a');
    const std::array surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}, {}, semantic}};
    static constexpr std::array storeys{space_storey{"storey", std::nullopt, 1}};
    map_effective_view view{};
    view.scope.roles = roles;
    view.scope.maximum = {1.F, 1.F};
    view.lists_every_surface = true;
    view.surfaces = surfaces;
    view.reads = reads;
    view.records = witness;
    view.has_effective_context = row.occupied;
    if (row.occupied)
        view.building.storeys = storeys;
    view.witness.complete = true;

    const auto extent = row.empty ? std::span<const water_rect>{} : std::span<const water_rect>(rects);
    const water_body body{"pool", 0.F, row.medium, "water-mat", {frame.lattice, extent, {}}, covers, {}};
    const khaoz::fp::FpScope scope;
    const auto result = compile_water_body(scope, view, {body, media}, row.limits);
    const auto& compiled = std::get<water_body_geometry>(result);
    std::ostringstream out;
    out << row.name << '\t' << patch_digest << '\t' << water_body_status_name(compiled.status) << '\t'
        << (compiled.detail.empty() ? "-" : compiled.detail) << '\t' << compiled.digest << '\t';
    if (const auto& bed = compiled.deepest; bed)
        out << std::hex << std::setw(8) << std::setfill('0') << std::bit_cast<std::uint32_t>(*bed) << std::dec;
    else
        out << '-';
    out << '\t';
    if (const auto& failure = compiled.finding; failure) {
        const auto& finding = failure->detail;
        out << static_cast<unsigned>(finding.reason) << ','
            << (finding.has(refusal_field::owner_id) ? finding.owner_id().view() : "-") << ','
            << (finding.has(refusal_field::budget) ? finding.budget().view() : "-") << ','
            << (finding.has(refusal_field::actual_count) ? std::to_string(finding.actual_count()) : "-") << ','
            << (finding.has(refusal_field::limit) ? std::to_string(finding.limit()) : "-") << ','
            << (finding.has(refusal_field::surface_id) ? finding.surface_id().view() : "-");
    } else {
        out << "-,-,-,-,-,-";
    }
    const auto& work = compiled.work;
    out << '\t' << work.pieces << ',' << work.piece_vertices << ',' << work.footprint_rects << ','
        << work.footprint_cells << ',' << work.bound_reads << ',' << work.upper_faces << ',' << work.lower_faces << ','
        << work.pair_checks << ',' << work.triangles << ',' << work.bound_slots << ',' << work.bound_cells;
    for (const auto& region : compiled.regions.regions) {
        out << '|' << region.space << ',' << water_region_kind_name(region.kind);
        for (const auto& triangle : region.triangles)
            out << ':' << point(triangle[0]) << ';' << point(triangle[1]) << ';' << point(triangle[2]);
    }
    if (row.long_cuts) {
        REQUIRE(compiled.requested_capacity);
        REQUIRE(compiled.finding);
        const auto& capacity = filled(compiled.requested_capacity);
        const auto& finding = filled(compiled.finding).detail;
        REQUIRE(capacity.high == 0);
        out << '\t' << finding.budget().view() << ',' << capacity.low << ',' << finding.limit();
    }
    return out.str();
}

} // namespace

TEST_SUITE("map_water_body") {
    TEST_CASE("water body region geometry and digest match the managed preparation") {
        std::ifstream fixture("fixtures/map/water-body-compile.tsv");
        REQUIRE(fixture.is_open());
        for (const auto& row : cases) {
            std::string expected;
            REQUIRE(static_cast<bool>(std::getline(fixture, expected)));
            if (expected.ends_with('\r'))
                expected.pop_back();
            CAPTURE(row.name);
            const auto first = expected.find('\t');
            const auto second = expected.find('\t', first + 1);
            REQUIRE(first != std::string::npos);
            REQUIRE(second != std::string::npos);
            const auto patch = std::string_view(expected).substr(first + 1, second - first - 1);
            CHECK(answer(row, patch) == expected);
        }
        CHECK(fixture.peek() == std::char_traits<char>::eof());
    }
}

TEST_CASE("occupied water hashes its exact long-cut refusal" * doctest::test_suite("map_water_body_clip_seeds")) {
    std::ifstream fixture("fixtures/map/water-body-clip-work.tsv");
    std::string expected;
    REQUIRE(static_cast<bool>(std::getline(fixture, expected)));
    const auto first = expected.find('\t');
    const auto second = expected.find('\t', first + 1);
    REQUIRE(first != std::string::npos);
    REQUIRE(second != std::string::npos);
    const auto patch = std::string_view(expected).substr(first + 1, second - first - 1);
    const body_case row{.name = "occupied-long-cuts", .occupied = true, .long_cuts = true};
    CHECK(answer(row, patch) == expected);
}
