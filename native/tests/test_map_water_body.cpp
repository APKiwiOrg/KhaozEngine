#include "worlddata/common/sha256.hpp"
#include "worlddata/map/membership_work_limit.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/water_body.hpp"
#include "worlddata/map/water_occupied.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <optional>
#include <ostream>
#include <span>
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
    bool over_room_limit = false;
    bool room_touches = true;
    std::int32_t seed = -1;
    bool cycle = false;
};

static constexpr std::array<body_case, 15> cases{{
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
    {.name = "room-limit-disjoint", .occupied = true, .over_room_limit = true, .room_touches = false},
    {.name = "room-limit-touches", .occupied = true, .over_room_limit = true},
    {.name = "room-cycle", .occupied = true, .cycle = true},
}};

std::string point(exact_point value) {
    return water_rational_text(value.x) + "," + water_rational_text(value.y) + "," + water_rational_text(value.z);
}

std::string answer(const body_case& row, std::string_view digests) {
    static constexpr patch_key_view floor{"floor", 0, 0};
    static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
    static constexpr patch_key_view roof{"roof", 0, 0};
    const bool seeded = row.seed >= 0;
    const auto width = row.connected || seeded ? 2 : 1;
    const auto depth = seeded ? 2 : 1;
    const auto columns = static_cast<std::size_t>(width);
    const auto rows_per_patch = static_cast<std::size_t>(depth);
    const auto corners = (columns + 1) * (rows_per_patch + 1);
    std::vector<std::int32_t> heights(corners);
    std::vector<std::int32_t> ceiling(corners);
    for (std::size_t i = 0; i < corners; ++i) {
        const auto rank = static_cast<std::int32_t>(i);
        heights[i] = -200 + (seeded ? (row.seed * 17 + rank * 11) % 31 : 0);
        ceiling[i] = 100 + (row.seed % 4 == 0 ? 0 : (row.seed * 13 + rank * 7) % 19);
    }
    const std::vector cells(columns * rows_per_patch, surface_cell{1, 0, 0, 0, 0, 0});
    const std::array<std::uint64_t, 1> presence{seeded ? 15U : 1U};
    static constexpr std::array<std::int32_t, 4> slots{0, 1, 64, 65};
    const auto footprint_slots = std::span(slots).first(seeded ? 4U : 1U);
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const std::array rects{water_rect{0, 0, seeded ? 2 : 1, seeded ? 2 : 1}};
    const auto room_start = row.room_touches ? 0 : 12;
    const std::array primary_rect{water_rect{room_start, 0, room_start + 1, 1}};
    static constexpr std::array distant_rect{water_rect{16, 0, 17, 1}};
    static constexpr std::array extended_rects{water_rect{1, 1, 4, 3}, water_rect{1, 3, 4, 4}};
    static constexpr std::array nested_rect{water_rect{1, 2, 3, 3}};
    static constexpr std::array peer_rect{water_rect{0, 0, 1, 2}};
    static constexpr lattice_frame half{{1, 2}, {1, 100}, row_direction::positive_z};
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
                                                     seeded ? bound_ref{bound_kind::ceiling, "roof", {}}
                                                            : bound_ref{row.upper, upper_surface, {}}}},
        topology_record{"pond", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
    };
    const auto add_room = [&](std::string_view volume, prism_domain room_shape) {
        rows.push_back({room_shape.space.id, space_record{space_kind::room, room_shape.parent, {}, {}, {}, {}, {}}});
        rows.push_back({volume, room_shape});
    };
    std::vector<std::string> far_rooms;
    std::vector<std::string> far_volumes;
    if (row.cycle) {
        static constexpr record_ref peer{"peer", floor};
        const water_domain shape{frame.lattice, primary_rect, {}};
        add_room("volume", {room, peer, "", "storey", shape, -0.5F, 0.5F});
        add_room("peer-volume", {peer, room, "", "storey", shape, -0.5F, 0.5F});
    } else if (seeded) {
        add_room("volume", {room, covers.front(), "", "storey", {half, extended_rects, {}}, -1.5F, 1.F});
        add_room("nested-volume", {{"nested", floor}, room, "", "storey", {half, nested_rect, {}}, -1.F, 0.5F});
        add_room("peer-volume", {{"peer", floor}, covers.front(), "", "storey", {half, peer_rect, {}}, -1.75F, 0.25F});
    } else if (row.occupied) {
        add_room("volume", {room, covers.front(), "", "storey", {frame.lattice, primary_rect, {}}, -0.5F, 0.5F});
        if (row.over_room_limit) {
            far_rooms.reserve(max_membership_rooms);
            far_volumes.reserve(max_membership_rooms);
            for (std::int64_t i = 0; i < max_membership_rooms; ++i) {
                const auto label = std::to_string(i);
                far_rooms.push_back("room-far-" + label);
                far_volumes.push_back("volume-far-" + label);
                add_room(far_volumes.back(), {{far_rooms.back(), floor},
                                              covers.front(),
                                              "",
                                              "storey",
                                              {frame.lattice, distant_rect, {}},
                                              -0.5F,
                                              0.5F});
            }
        }
    }
    if (row.connected) {
        static constexpr std::array<std::int32_t, 1> open_slots{1};
        static constexpr std::array openings{record_ref{"opening", floor}};
        rows.push_back({"opening", horizontal_opening{floor, open_slots}});
        rows.push_back({"link", vertical_link{covers.front(), room, openings, {}, {}}});
    }
    std::ranges::sort(rows, ordinal_less{}, &topology_record::id);
    const auto patch =
        patch_storage::retain_view({floor, {0, 0, width, depth}, heights, cells, presence, {}, {}, rows});
    const auto split = digests.find(',');
    std::vector<space_patch_read> reads{{floor, surface_patch_status::present, &patch, digests.substr(0, split)}};
    std::optional<surface_patch> roof_patch;
    if (seeded) {
        REQUIRE(split != std::string_view::npos);
        roof_patch.emplace(
            patch_storage::retain_view({roof, {0, 0, width, depth}, ceiling, cells, presence, {}, {}, {}}));
        reads.push_back({roof, surface_patch_status::present, &*roof_patch, digests.substr(split + 1)});
    }
    std::vector<space_record_read> witness;
    witness.reserve(rows.size());
    for (const auto& record : rows) {
        std::optional<space_pose> pose;
        if (record.id == "nested-volume")
            pose.emplace(0.0625, 0.0625, 0.0625, row.seed % 2 == 0 ? 0.03125 : 0., 1.);
        witness.push_back({{record.id, floor}, pose});
    }
    const std::string semantic(64, 'a');
    const std::string roof_semantic(64, 'b');
    std::vector surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}, {}, semantic}};
    if (seeded) {
        ground_surface upper{"roof", frame};
        upper.role = static_cast<std::uint8_t>(surface_role::ceiling);
        surfaces.push_back({upper, {}, {}, {}, roof_semantic});
    }
    static constexpr std::array storeys{space_storey{"storey", std::nullopt, 1}};
    map_effective_view view{};
    view.scope.roles = roles;
    view.scope.maximum = seeded ? float_xz{2.F, 2.F} : float_xz{1.F, 1.F};
    view.scope.limits.record_depth = row.seed % 4 == 3 ? 0 : 8;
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
    const resource_pose identity(effective_transform{0, 0, 0, 0, 1});
    const auto result = compile_water_body(scope, view, {body, media, row.cycle ? &identity : nullptr}, row.limits);
    const auto& compiled = std::get<water_body_geometry>(result);
    std::ostringstream out;
    out << row.name << '\t' << digests << '\t' << water_body_status_name(compiled.status) << '\t'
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
    if (seeded && compiled.status == water_body_status::complete) {
        REQUIRE(compiled.occupied != nullptr);
        std::string fragments;
        for (const auto& part : compiled.occupied->parts) {
            if (!fragments.empty())
                fragments.push_back('|');
            fragments.append(water_fragment_identity(part));
        }
        out << '\t' << hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(fragments))));
    }
    return out.str();
}

} // namespace

TEST_SUITE("map_water_body") {
    TEST_CASE("water body region geometry and digest match the managed preparation") {
        std::ifstream fixture("fixtures/map/water-body-compile.tsv");
        REQUIRE(fixture.is_open());
        const auto compare = [&](const body_case& row) {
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
        };
        for (const auto& row : cases)
            compare(row);
        for (std::int32_t seed = 0; seed < 16; ++seed) {
            const auto label = "room-seed-" + std::to_string(seed);
            water_work_limits limits;
            if (seed % 4 == 1)
                limits.reads.pair_checks = 3;
            if (seed % 4 == 2)
                limits.reads.vertices = 9;
            compare({.name = label, .limits = limits, .occupied = true, .seed = seed});
        }
        CHECK(fixture.peek() == std::char_traits<char>::eof());
    }
}
