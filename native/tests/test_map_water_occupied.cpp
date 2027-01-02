#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/water_occupied.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <fstream>
#include <limits>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

std::string fraction(const wide_rational& wide) {
    exact_value value;
    REQUIRE(wide.try_narrow(value) == exact_status::ok);
    auto text = std::to_string(value.numerator());
    if (value.denominator() != 1)
        text += "/" + std::to_string(value.denominator());
    return text;
}

/// The water of a square of this size at the origin.
void write(std::ostream& rows, std::string_view name, const map_effective_view& view, std::int64_t metres,
           const water_work_limits& limits) {
    const khaoz::fp::FpScope scope;
    exact_value edge;
    REQUIRE(exact_value::make(metres, 1, edge) == exact_status::ok);
    water_work_meter meter(limits);
    rows << name << '\t';
    try {
        auto response = prepare_water_occupied(scope, view, {{{}, {edge, edge}}, {}}, {}, meter);
        if (const auto* failure = std::get_if<water_bound_gap>(&response)) {
            INFO(failure->detail);
            CHECK(false);
        }
        const auto& held = *std::get<std::unique_ptr<const water_occupied_storage>>(response);
        rows << held.parts.size();
        for (const auto& part : held.parts) {
            membership_occupied_part id{part.space,          {},        {},          {},   part.lower.identity,
                                        part.upper.identity, part.path, part.parent, false};
            rows << '|' << part.space << ',' << occupied_fragment(id) << ',' << part.lower.identity.owner << ','
                 << part.lower.identity.role << ',' << part.upper.identity.owner << ',' << part.upper.identity.role
                 << ':';
            water_exact_storage storage(*std::pmr::new_delete_resource());
            const auto height = [&](const water_part_boundary& boundary, const wide_xz& point) {
                if (const auto& bound = boundary.height; bound) {
                    if (const auto* plane = std::get_if<exact_value>(&*bound))
                        return fraction(wide_rational::from(*plane));
                    return fraction(water_wide_height(storage, std::get<surface_triangle>(*bound), point));
                }
                return std::string("-");
            };
            for (std::size_t i = 0; i < part.polygon.size(); ++i) {
                if (i != 0)
                    rows << ';';
                const auto& point = part.polygon[i];
                rows << fraction(point.x) << ',' << fraction(point.z) << ',' << height(part.lower, point) << ','
                     << height(part.upper, point);
            }
        }
    } catch (const water_work_refusal& failure) {
        const auto& detail = failure.finding;
        rows << static_cast<unsigned>(detail.reason) << ',' << detail.budget().view() << ',' << detail.actual_count()
             << ',' << detail.limit();
    }
    const auto work = meter.work();
    rows << '\t' << work.footprint_cells << ',' << work.bound_slots << ',' << work.bound_cells << ','
         << work.bound_reads << ',' << work.lower_faces << ',' << work.upper_faces << ',' << work.pair_checks << '\n';
}

struct sample {
    bool room = false;
    bool tie = false;
    bool partial = false;
    std::int32_t footprint_allowance = 20;
};

void add(std::ostream& rows, std::string_view name, sample input) {
    static constexpr patch_key_view floor{"floor", 0, 0};
    static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
    static constexpr std::array<std::int32_t, 9> heights{-100, -100, -100, -100, -100, -100, -100, -100, -100};
    static constexpr std::array<surface_cell, 4> cells{
        {{1, 0, 0, 0, 0, 0}, {1, 0, 0, 0, 0, 0}, {1, 0, 0, 0, 0, 0}, {1, 0, 0, 0, 0, 0}}};
    static constexpr std::array<std::uint64_t, 1> presence{15};
    static constexpr std::array<std::int32_t, 4> slots{0, 1, 64, 65};
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    static constexpr std::array footprint_rects{water_rect{0, 0, 1, 1}};
    static constexpr std::array storeys{space_storey{"level-0", std::nullopt, 1}};
    static constexpr record_ref sea{"sea", floor};
    static constexpr record_ref room{"room", floor};
    const space_footprint footprint{
        sea, floor, slots, {bound_kind::support_floor, "floor", {}}, {bound_kind::open_top, {}, {}}};
    std::vector records{
        topology_record{"footprint", footprint},
        topology_record{"sea", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
    };
    if (input.room) {
        records.push_back({"room", space_record{space_kind::room, sea, {}, {}, {}, {}, {}}});
        records.push_back(
            {"room-shape",
             prism_domain{
                 room, sea, "", "level-0", {frame.lattice, footprint_rects, {}}, input.tie ? -1.F : -0.5F, 0.5F}});
    }
    std::ranges::sort(records, std::less{}, &topology_record::id);
    const auto patch = patch_storage::retain_view({floor, {0, 0, 2, 2}, heights, cells, presence, {}, {}, records});
    const std::array reads{space_patch_read{floor, surface_patch_status::present, &patch, "fixture-patch"}};
    const std::array surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}, {}, "fixture-surface"}};
    std::vector<space_record_read> witness;
    witness.reserve(records.size());
    for (const auto& row : records)
        witness.push_back({{row.id, floor}, {}});
    map_effective_view view{};
    view.scope.roles = roles;
    view.scope.maximum = {2.F, 2.F};
    view.surfaces = surfaces;
    view.reads = reads;
    view.records = witness;
    view.witness.complete = true;
    view.has_effective_context = true;
    view.lists_every_surface = true;
    view.building.storeys = storeys;

    write(rows, name, view, input.partial ? 1 : 2, {.footprint_cells = input.footprint_allowance});
}

/// One room under the sixth cell of a ceiling, over a floor of its own.
void add_room_apart(std::ostream& rows, std::string_view name, lattice_unit ceiling_cell, lattice_unit floor_cell) {
    static constexpr patch_key_view ceiling{"ceiling", 0, 0};
    static constexpr patch_key_view floor{"floor", 0, 0};
    static constexpr std::array<std::int32_t, 1> slots{5};
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    static constexpr record_ref room{"room", ceiling};
    static constexpr std::array<std::uint64_t, 1> ceiling_presence{0xFF};
    static constexpr std::array<std::uint64_t, 1> floor_presence{0xFFFF};
    static constexpr std::array<std::int32_t, 27> floor_heights{};
    std::array<std::int32_t, 18> ceiling_heights{};
    ceiling_heights.fill(300);
    std::array<surface_cell, 16> cells{};
    cells.fill({1, 0, 0, 0, 0, 0});
    const std::array records{
        topology_record{
            "footprint",
            space_footprint{
                room, ceiling, slots, {bound_kind::support_floor, "floor", {}}, {bound_kind::ceiling, "ceiling", {}}}},
        topology_record{"room", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
    };
    const auto over = patch_storage::retain_view(
        {ceiling, {0, 0, 8, 1}, ceiling_heights, std::span(cells).first(8), ceiling_presence, {}, {}, records});
    const auto under =
        patch_storage::retain_view({floor, {0, 0, 8, 2}, floor_heights, cells, floor_presence, {}, {}, {}});
    const std::array reads{space_patch_read{ceiling, surface_patch_status::present, &over, "fixture-patch"},
                           space_patch_read{floor, surface_patch_status::present, &under, "fixture-patch"}};
    const auto ground = [](std::string_view id, lattice_unit cell, surface_role role) {
        const ground_frame frame{{cell, {1, 100}, row_direction::positive_z}};
        return effective_surface{{id, frame, static_cast<std::uint8_t>(role)}, {}, {}, {}, "fixture-surface"};
    };
    const std::array surfaces{ground("ceiling", ceiling_cell, surface_role::ceiling),
                              ground("floor", floor_cell, surface_role::support_floor)};
    const std::array witness{space_record_read{{"footprint", ceiling}, {}}, space_record_read{{"room", ceiling}, {}}};
    map_effective_view view{};
    view.scope.roles = roles;
    view.scope.maximum = {8.F, 2.F};
    view.surfaces = surfaces;
    view.reads = reads;
    view.records = witness;
    view.witness.complete = true;
    view.has_effective_context = true;
    view.lists_every_surface = true;
    write(rows, name, view, 1, {});
}

std::string trace() {
    std::ostringstream rows;
    add(rows, "open-floor", {});
    add(rows, "scope-clips-floor", {.partial = true});
    add(rows, "prism-carves-floor", {.room = true});
    add(rows, "prism-ties-floor", {.room = true, .tie = true});
    add(rows, "footprint-budget-first", {.room = true, .footprint_allowance = 3});
    static constexpr auto largest = std::numeric_limits<std::int32_t>::max();
    add_room_apart(rows, "beside-a-room-over-the-smallest-cells", {largest, largest - 1}, {1, largest});
    add_room_apart(rows, "beside-a-room-over-uneven-cells", {2147483647, 2147483629}, {2147483587, 2147483579});
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_occupied") {
    TEST_CASE("water occupied parts retain carved boundaries and their reference budget") {
        std::ifstream fixture("fixtures/map/water-occupied.tsv");
        REQUIRE(fixture.is_open());
        std::istringstream actual(trace());
        for (std::string expected; std::getline(fixture, expected);) {
            if (expected.ends_with('\r'))
                expected.pop_back();
            CAPTURE(expected.substr(0, expected.find('\t')));
            std::string row;
            REQUIRE(static_cast<bool>(std::getline(actual, row)));
            CAPTURE(row.size());
            CAPTURE(expected.size());
            CHECK(row == expected);
        }
        CHECK(actual.peek() == std::char_traits<char>::eof());
    }
}
