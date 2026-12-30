#include "worlddata/common/sha256.hpp"
#include "worlddata/map/filled.hpp"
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
#include <utility>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

enum class body_fixture : std::uint8_t {
    ordinary,
    read_gap,
    ancestor,
    disjoint,
    unproven,
    contour_refusal,
    above_roof,
    below_floor,
    child_footprint,
    posed_opening
};

enum class room_fault : std::uint8_t {
    none,
    equal_heights,
    turned_reversed_heights,
    missing_storey,
    foreign_storey,
    wrong_kind,
    missing_parent,
    missing_space
};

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
    body_fixture variant = body_fixture::ordinary;
    bool long_cuts = false;
    room_fault fault = room_fault::none;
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

struct outline_shape {
    int radius;
    int bottom;
    int top;
};

std::vector<lattice_address> outline(outline_shape shape) {
    constexpr std::int64_t center = 3'145'728, stride = 512;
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

std::string answer(const body_case& row, std::string_view digests) {
    static constexpr patch_key_view floor{"floor", 0, 0};
    static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
    static constexpr patch_key_view roof{"roof", 0, 0};
    static constexpr patch_key_view high_floor{"high-floor", 0, 0}, high_roof{"high-roof", 0, 0};
    const bool stacked = row.variant == body_fixture::above_roof || row.variant == body_fixture::below_floor;
    const bool seeded = row.seed >= 0;
    const auto width = row.variant == body_fixture::contour_refusal ? 4 : row.connected || seeded ? 2 : 1;
    const bool has_roof =
        seeded || row.variant == body_fixture::read_gap || row.variant == body_fixture::contour_refusal;
    const bool stored_roof = has_roof && row.variant != body_fixture::read_gap;
    const auto depth = seeded ? 2 : 1;
    const auto columns = static_cast<std::size_t>(width);
    const auto rows_per_patch = static_cast<std::size_t>(depth);
    const auto corners = (columns + 1) * (rows_per_patch + 1);
    std::vector<std::int32_t> heights(corners);
    std::vector<std::int32_t> ceiling(corners);
    for (std::size_t i = 0; i < corners; ++i) {
        const auto rank = static_cast<std::int32_t>(i);
        heights[i] = -200 + (seeded ? (row.seed * 17 + rank * 11) % 31 : 0);
        ceiling[i] = row.variant == body_fixture::contour_refusal
                         ? (i < columns + 1 ? 0 : 100)
                         : 100 + (row.seed % 4 == 0 ? 0 : (row.seed * 13 + rank * 7) % 19);
        if (row.variant == body_fixture::above_roof)
            ceiling[i] = i % 3 == 0 ? 100 : 300;
    }
    const std::vector cells(columns * rows_per_patch, surface_cell{1, 0, 0, 0, 0, 0});
    const std::array<std::uint64_t, 1> presence{seeded || row.variant == body_fixture::contour_refusal ? 15U : 1U};
    static constexpr std::array<std::int32_t, 4> slots{0, 1, 64, 65};
    static constexpr std::array<std::int32_t, 3> spaced_slots{0, 2, 3};
    const auto footprint_slots = row.variant == body_fixture::contour_refusal
                                     ? std::span<const std::int32_t>(spaced_slots)
                                     : std::span(slots).first(seeded ? 4U : 1U);
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto body_width = row.variant == body_fixture::contour_refusal ? 4 : seeded ? 2 : 1;
    const std::array rects{row.variant == body_fixture::ancestor ? water_rect{12, 19, 13, 20}
                                                                 : water_rect{0, 0, body_width, depth}};
    const auto room_start = row.room_touches ? 0 : 12;
    const std::array primary_rect{water_rect{room_start, 0, room_start + 1, 1}};
    static constexpr std::array distant_rect{water_rect{16, 0, 17, 1}};
    static constexpr std::array extended_rects{water_rect{1, 1, 4, 3}, water_rect{1, 3, 4, 4}};
    static constexpr std::array nested_rect{water_rect{1, 2, 3, 3}};
    static constexpr std::array peer_rect{water_rect{0, 0, 1, 2}};
    static constexpr lattice_frame half{{1, 2}, {1, 100}, row_direction::positive_z};
    static constexpr record_ref room{"room", floor};
    static constexpr patch_key_view ghost_key{"floor", 1, 0};
    static constexpr std::array gap_covers{record_ref{"pond", floor}, record_ref{"ghost", ghost_key}};
    static constexpr std::array nested_cover{record_ref{"nested", floor}};
    static constexpr std::array covered{record_ref{"pond", floor}, room};
    const bool compare_connection = row.variant == body_fixture::disjoint || row.variant == body_fixture::unproven;
    const auto covers = std::span(covered).first(row.connected || compare_connection ? 2U : 1U);
    static constexpr std::array media{water_medium{"water", 0.75F}};
    const auto lattice = row.missing_lattice ? patch_key_view{"absent", 0, 0} : floor;
    const auto upper_surface =
        row.upper == bound_kind::open_top ? std::nullopt : std::optional<std::string_view>("floor");
    const bound_ref low{bound_kind::support_floor, "floor", {}};
    static constexpr record_ref lip{"lip", roof};
    const auto top = row.variant == body_fixture::posed_opening ? bound_ref{bound_kind::horizontal_opening, {}, lip}
                     : has_roof                                 ? bound_ref{bound_kind::ceiling, "roof", {}}
                                                                : bound_ref{row.upper, upper_surface, {}};
    std::vector<topology_record> rows;
    rows.push_back({"footprint", space_footprint{covers.front(), lattice, footprint_slots, low, top}});
    rows.push_back({"pond", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}});
    const auto add_room = [&](std::string_view volume, prism_domain room_shape) {
        rows.push_back({room_shape.space.id, space_record{space_kind::room, room_shape.parent, {}, {}, {}, {}, {}}});
        rows.push_back({volume, room_shape});
    };
    std::vector<std::string> far_rooms;
    std::vector<std::string> far_volumes;
    if (compare_connection)
        rows.push_back({"room", space_record{space_kind::room, {}, {}, {}, {}, {}, {}}});
    const auto outer = row.long_cuts ? outline({512, 262'144, 1'310'720}) : std::vector<lattice_address>{};
    const auto inner = row.long_cuts ? outline({504, 327'680, 1'245'184}) : std::vector<lattice_address>{};
    const std::array<water_ring, 1> outer_ring{outer}, inner_ring{inner};
    if (row.long_cuts) {
        static constexpr lattice_frame fine{{1, 4'194'304}, {1, 100}, row_direction::positive_z};
        static constexpr record_ref nested{"nested-room", floor};
        add_room("volume", {room, covers.front(), "", "storey", {fine, {}, outer_ring}, -1.F, 1.F});
        add_room("nested-volume", {nested, room, "", "storey", {fine, {}, inner_ring}, -0.5F, 0.5F});
    } else if (row.variant == body_fixture::child_footprint) {
        rows.push_back({"room", space_record{space_kind::room, covers.front(), {}, {}, {}, {}, {}}});
        rows.push_back({"early-footprint", space_footprint{room, floor, std::span(slots).first(1), low, top}});
    } else if (row.variant == body_fixture::above_roof || row.variant == body_fixture::below_floor) {
        const auto heights_of_room =
            row.variant == body_fixture::above_roof ? std::pair{2.25F, 2.75F} : std::pair{-1.5F, 0.5F};
        add_room("volume", {room,
                            covers.front(),
                            "",
                            "storey",
                            {frame.lattice, primary_rect, {}},
                            heights_of_room.first,
                            heights_of_room.second});
    } else if (row.cycle) {
        static constexpr record_ref peer{"peer", floor};
        const water_domain shape{frame.lattice, primary_rect, {}};
        add_room("volume", {room, peer, "", "storey", shape, -0.5F, 0.5F});
        add_room("peer-volume", {peer, room, "", "storey", shape, -0.5F, 0.5F});
    } else if (seeded && row.variant != body_fixture::posed_opening) {
        add_room("volume", {room, covers.front(), "", "storey", {half, extended_rects, {}}, -1.5F, 1.F});
        add_room("nested-volume", {{"nested", floor}, room, "", "storey", {half, nested_rect, {}}, -1.F, 0.5F});
        add_room("peer-volume", {{"peer", floor}, covers.front(), "", "storey", {half, peer_rect, {}}, -1.75F, 0.25F});
    } else if (row.fault != room_fault::none) {
        const auto parent = row.fault == room_fault::missing_parent || row.fault == room_fault::missing_space
                                ? record_ref{"absent-parent", floor}
                                : covers.front();
        const auto kind = row.fault == room_fault::wrong_kind ? space_kind::cave : space_kind::room;
        if (row.fault != room_fault::missing_space)
            rows.push_back({room.id, space_record{kind, parent, {}, {}, {}, {}, {}}});
        const auto lower = row.fault == room_fault::turned_reversed_heights ? 1.F : -0.5F;
        const auto upper = row.fault == room_fault::equal_heights ? lower : 0.5F;
        rows.push_back(
            {"volume", prism_domain{room, parent, "", "storey", {frame.lattice, primary_rect, {}}, lower, upper}});
    } else if (row.occupied && row.variant != body_fixture::posed_opening) {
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
    if (stacked)
        rows.push_back({"upper-band", space_footprint{covers.front(),
                                                      floor,
                                                      std::span(slots).first(1),
                                                      {bound_kind::support_floor, "high-floor", {}},
                                                      {bound_kind::ceiling, "high-roof", {}}}});
    std::ranges::sort(rows, ordinal_less{}, &topology_record::id);
    static constexpr std::array splits{edge_subdivision{2, 0, static_cast<std::uint8_t>(cell_edge::south), 2}};
    const auto subdivisions = std::span(splits).first(row.variant == body_fixture::contour_refusal ? 1U : 0U);
    const auto patch =
        patch_storage::retain_view({floor, {0, 0, width, depth}, heights, cells, presence, {}, subdivisions, rows});
    std::array<std::string_view, 4> stamps{};
    auto pending_stamps = digests;
    for (auto& stamp : stamps) {
        const auto split = pending_stamps.find(',');
        stamp = pending_stamps.substr(0, split);
        if (split == std::string_view::npos)
            break;
        pending_stamps.remove_prefix(split + 1);
    }
    std::vector<space_patch_read> reads{{floor, surface_patch_status::present, &patch, stamps[0]}};
    std::optional<surface_patch> roof_patch;
    const std::array<std::uint64_t, 1> roof_presence{row.variant == body_fixture::posed_opening ? 14
                                                                                                : presence.front()};
    static constexpr std::array roof_records{
        topology_record{lip.id, horizontal_opening{roof, std::span(slots).first(1)}}};
    if (row.variant == body_fixture::read_gap)
        reads.push_back({ghost_key, surface_patch_status::unloaded, nullptr, {}});
    if (stored_roof) {
        REQUIRE(!stamps[1].empty());
        const auto openings = std::span(roof_records).first(row.variant == body_fixture::posed_opening ? 1U : 0U);
        roof_patch.emplace(
            patch_storage::retain_view({roof, {0, 0, width, depth}, ceiling, cells, roof_presence, {}, {}, openings}));
        reads.push_back({roof, surface_patch_status::present, &*roof_patch, stamps[1]});
    }
    std::array<std::int32_t, 9> high_floor_heights;
    std::array<std::int32_t, 9> high_roof_heights;
    std::optional<surface_patch> upper_floor, upper_roof;
    if (stacked) {
        high_floor_heights.fill(200);
        if (row.variant == body_fixture::below_floor)
            for (std::size_t index = 0; index < high_floor_heights.size(); ++index)
                high_floor_heights[index] = index % 3 == 0 ? -50 : 150;
        high_roof_heights.fill(300);
        upper_floor.emplace(
            patch_storage::retain_view({high_floor, {0, 0, 2, 2}, high_floor_heights, cells, presence, {}, {}, {}}));
        upper_roof.emplace(
            patch_storage::retain_view({high_roof, {0, 0, 2, 2}, high_roof_heights, cells, presence, {}, {}, {}}));
        reads.insert(reads.begin() + 1, {high_floor, surface_patch_status::present, &*upper_floor, stamps[2]});
        reads.insert(reads.begin() + 2, {high_roof, surface_patch_status::present, &*upper_roof, stamps[3]});
    }
    std::vector<space_record_read> witness;
    witness.reserve(rows.size());
    for (const auto& record : rows) {
        std::optional<space_pose> pose;
        if (seeded && record.id == "nested-volume")
            pose.emplace(0.0625, 0.0625, 0.0625, row.seed % 2 == 0 ? 0.03125 : 0., 1.);
        if (row.fault == room_fault::turned_reversed_heights && record.id == "volume")
            pose.emplace(0.0625, 0.25, 0.0625, 0.03125, 1.);
        witness.push_back({{record.id, floor}, pose});
    }
    if (row.variant == body_fixture::posed_opening)
        witness.push_back({lip, {}});
    const std::string semantic(64, 'a');
    const std::string roof_semantic(64, 'b'), high_floor_semantic(64, 'd'), high_roof_semantic(64, 'e');
    std::vector surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}, {}, semantic}};
    if (has_roof) {
        ground_surface upper{"roof", frame};
        upper.role = static_cast<std::uint8_t>(surface_role::ceiling);
        auto& surface = surfaces.emplace_back(effective_surface{upper, {}, {}, {}, roof_semantic});
        if (row.variant == body_fixture::posed_opening)
            surface.pose.emplace(0.25, 0., 0., 0., 1.);
    }
    if (stacked) {
        ground_surface upper{"high-roof", frame};
        upper.role = static_cast<std::uint8_t>(surface_role::ceiling);
        surfaces.insert(surfaces.begin() + 1, {ground_surface{"high-floor", frame}, {}, {}, {}, high_floor_semantic});
        surfaces.insert(surfaces.begin() + 2, {upper, {}, {}, {}, high_roof_semantic});
    }
    static constexpr std::array storeys{space_storey{"storey", std::nullopt, 1}};
    static constexpr std::array foreign_storeys{space_storey{"storey", "foreign", 1}};
    map_effective_view view{};
    view.scope.roles = roles;
    view.scope.maximum = row.variant == body_fixture::contour_refusal ? float_xz{4.F, 1.F}
                         : seeded                                     ? float_xz{2.F, 2.F}
                                                                      : float_xz{1.F, 1.F};
    view.scope.limits.record_depth = row.seed % 4 == 3 ? 0 : 8;
    view.lists_every_surface = row.variant != body_fixture::unproven && row.variant != body_fixture::read_gap;
    view.surfaces = surfaces;
    view.reads = reads;
    view.records = witness;
    view.has_effective_context = row.occupied;
    if (row.occupied && row.fault != room_fault::missing_storey)
        view.building.storeys = row.fault == room_fault::foreign_storey ? foreign_storeys : storeys;
    view.witness.complete = true;

    const auto extent = row.empty ? std::span<const water_rect>{} : std::span<const water_rect>(rects);
    auto body_lattice = frame.lattice;
    if (row.variant == body_fixture::ancestor)
        body_lattice.cell_unit_metres = {1, 16};
    const auto body_covers = row.variant == body_fixture::ancestor   ? std::span<const record_ref>(nested_cover)
                             : row.variant == body_fixture::read_gap ? std::span<const record_ref>(gap_covers)
                                                                     : covers;
    const water_body body{"pool", 0.F, row.medium, "water-mat", {body_lattice, extent, {}}, body_covers, {}};
    const khaoz::fp::FpScope scope;
    const resource_pose identity(effective_transform{0, 0, 0, 0, 1});
    const bool posed_fault = row.fault == room_fault::missing_storey || row.fault == room_fault::foreign_storey ||
                             row.fault == room_fault::wrong_kind || row.fault == room_fault::missing_parent;
    const auto* pose = row.cycle || row.variant == body_fixture::child_footprint || posed_fault ? &identity : nullptr;
    const auto result = compile_water_body(scope, view, {body, media, pose}, row.limits);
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
    if (row.variant == body_fixture::contour_refusal)
        out << '\t' << compiled.regions.closed_contours.size();
    if (seeded && row.variant != body_fixture::ancestor && row.variant != body_fixture::posed_opening &&
        compiled.status == water_body_status::complete) {
        REQUIRE(compiled.occupied != nullptr);
        std::string fragments;
        for (const auto& part : compiled.occupied->parts) {
            if (!fragments.empty())
                fragments.push_back('|');
            fragments.append(water_fragment_identity(part));
        }
        out << '\t' << hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(fragments))));
    }
    if (row.fault == room_fault::equal_heights || row.fault == room_fault::turned_reversed_heights) {
        REQUIRE(compiled.finding);
        const auto& finding = filled(compiled.finding).detail;
        out << '\t' << finding.record_id().view() << ',' << finding.space_id().view() << ','
            << finding.field_path().view() << ',';
        if (finding.has(refusal_field::resolution_status))
            out << static_cast<unsigned>(finding.resolution_status());
        out << ',';
        if (finding.has(refusal_field::actual_number))
            out << finding.actual_number();
        out << ',';
        if (finding.has(refusal_field::minimum_number))
            out << finding.minimum_number();
        out << ',';
        if (finding.has(refusal_field::maximum_number))
            out << finding.maximum_number();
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
        const std::array additional{
            body_case{.name = "unavailable-patch-before-bound-gap", .variant = body_fixture::read_gap},
            body_case{.name = "nested-cover-ancestor-boundaries",
                      .occupied = true,
                      .seed = 0,
                      .variant = body_fixture::ancestor},
            body_case{.name = "disconnected-covers", .variant = body_fixture::disjoint},
            body_case{.name = "unproven-covers", .variant = body_fixture::unproven},
            body_case{.name = "contours-before-refused-bound",
                      .limits = {.reads = {.source_faces_per_bound = 2}},
                      .variant = body_fixture::contour_refusal},
            body_case{.name = "room-above-roof", .occupied = true, .seed = 0, .variant = body_fixture::above_roof},
            body_case{.name = "room-below-floor", .occupied = true, .seed = 0, .variant = body_fixture::below_floor},
            body_case{
                .name = "child-footprint-first", .occupied = true, .seed = 0, .variant = body_fixture::child_footprint},
            body_case{.name = "posed-opening-crosses-cell",
                      .occupied = true,
                      .seed = 0,
                      .variant = body_fixture::posed_opening},
            body_case{.name = "room-equal-heights",
                      .limits = {.footprint_cells = 0},
                      .occupied = true,
                      .fault = room_fault::equal_heights},
            body_case{
                .name = "room-turned-reversed-heights", .occupied = true, .fault = room_fault::turned_reversed_heights},
            body_case{.name = "room-missing-storey", .occupied = true, .fault = room_fault::missing_storey},
            body_case{.name = "room-foreign-storey", .occupied = true, .fault = room_fault::foreign_storey},
            body_case{.name = "room-wrong-kind", .occupied = true, .fault = room_fault::wrong_kind},
            body_case{.name = "room-missing-parent", .occupied = true, .fault = room_fault::missing_parent},
            body_case{.name = "room-missing-space", .occupied = true, .fault = room_fault::missing_space},
        };
        for (const auto& row : additional)
            compare(row);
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
