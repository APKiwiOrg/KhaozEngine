#include "worlddata/map/water_footprint_rows.hpp"
#include "worlddata/map/water_footprints.hpp"

#include <doctest/doctest.h>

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

struct test_row {
    std::string_view id;
    space_footprint value;
};

test_row footprint(std::string_view id, lattice_cell slot, std::span<const std::int32_t> numbers) {
    const patch_key_view patch{"floor", slot.x, slot.z};
    return {id,
            {{"sea", patch}, patch, numbers, {bound_kind::support_floor, "floor", {}}, {bound_kind::open_top, {}, {}}}};
}

std::string fraction(exact_value value) {
    auto answer = std::to_string(value.numerator());
    if (value.denominator() != 1)
        answer += "/" + std::to_string(value.denominator());
    return answer;
}

void add(std::ostream& rows, std::string_view name, const ground_frame& frame, std::span<const test_row> reading) {
    std::vector<const space_footprint*> inputs;
    for (const auto& row : reading)
        inputs.push_back(&row.value);
    const auto output = merge_water_footprint_rows(frame, inputs);
    rows << name << '\t';
    if (const auto* rectangles = std::get_if<std::vector<water_footprint_rect>>(&output)) {
        if (rectangles->empty())
            rows << '-';
        for (std::size_t i = 0; i < rectangles->size(); ++i) {
            if (i > 0)
                rows << '|';
            const auto& rectangle = (*rectangles)[i];
            const auto& cells = rectangle.cells;
            const auto& bounds = rectangle.world;
            for (const auto& row : reading) {
                if (&row.value == rectangle.first)
                    rows << row.id;
            }
            rows << ',' << cells.min_x << ',' << cells.min_z << ',' << cells.max_x << ',' << cells.max_z << ','
                 << fraction(bounds.minimum.x) << ',' << fraction(bounds.minimum.z) << ',' << fraction(bounds.maximum.x)
                 << ',' << fraction(bounds.maximum.z);
        }
    } else {
        CHECK(std::get<exact_status>(output) == exact_status::overflow);
        rows << "overflow";
    }
    rows << '\n';
}

struct scoped_footprint {
    std::string_view name;
    std::string_view space;
    bool missing_lattice;
    std::int32_t limit;
};

void add_scoped(std::ostream& trace, const scoped_footprint& test) {
    const auto& [name, space, missing_lattice, limit] = test;
    constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
    constexpr patch_key_view floor{"floor", 0, 0};
    constexpr patch_key_view other{"other-floor", 0, 0};
    constexpr record_ref sea{"sea", floor};
    constexpr record_ref alias{"alias", floor};
    constexpr bound_ref lower{bound_kind::support_floor, "floor", std::nullopt};
    constexpr bound_ref open{bound_kind::open_top, std::nullopt, std::nullopt};
    static constexpr std::array<std::int32_t, 2> sea_cells{0, 64};
    static constexpr std::array<std::int32_t, 4> alias_cells{0, 1, 64, 65};
    static constexpr std::array<std::int32_t, 1> unknown_cells{0};
    const std::array rows{
        topology_record{"a-alias", space_footprint{alias, floor, alias_cells, lower, open}},
        topology_record{"alias", space_record{space_kind::exterior, {}, sea, {}, {}, {}, {}}},
        topology_record{"sea", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
        topology_record{"unplaced", space_footprint{sea, other, unknown_cells, lower, open}},
        topology_record{"z-sea", space_footprint{sea, floor, sea_cells, lower, open}},
    };
    std::vector<space_indexed_record> indexed;
    std::vector<space_record_read> reads;
    for (const auto& record : rows) {
        if (record.id == "unplaced" && !missing_lattice)
            continue;
        indexed.push_back({floor, &record});
        reads.push_back({{record.id, floor}, {}});
    }

    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const std::array surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}}};
    map_effective_view view{};
    view.scope.maximum = {3.F, 2.F};
    view.scope.roles = roles;
    view.surfaces = surfaces;
    view.records = reads;
    view.record_index = indexed;
    view.witness.complete = true;
    view.lists_every_surface = true;
    exact_value two;
    REQUIRE(exact_value::make(2, 1, two) == exact_status::ok);
    water_work_meter meter({.footprint_cells = limit});
    trace << name << '\t';
    try {
        const auto result = water_footprints(view).of(space, {{}, {two, two}}, meter);
        const auto& output = std::get<water_footprint_result>(result);
        trace << output.complete << ',' << meter.work().footprint_cells << ',' << output.patches.size() << '\t';
        for (std::size_t i = 0; i < output.rectangles.size(); ++i) {
            if (i != 0)
                trace << '|';
            for (const auto& row : rows)
                if (std::get_if<space_footprint>(&row.value) == output.rectangles[i].first)
                    trace << row.id;
        }
    } catch (const water_work_refusal& error) {
        trace << error.finding.budget().view() << ',' << error.finding.actual_count() << ',' << error.finding.limit()
              << ',' << meter.work().footprint_cells;
    }
    trace << '\n';
}

std::string trace() {
    constexpr ground_frame positive{{{1, 1}, {1, 100}, row_direction::positive_z}};
    constexpr ground_frame negative{{{1, 1}, {1, 100}, row_direction::negative_z}};
    constexpr ground_frame scaled{{{3, 4}, {1, 100}, row_direction::positive_z}};
    constexpr std::array<std::int32_t, 11> a_cells{0, 1, 3, 64, 65, 67, 128, 131, 195, 256, 257};
    constexpr std::array<std::int32_t, 6> b_cells{0, 1, 2, 66, 130, 196};
    constexpr std::array<std::int32_t, 2> east_cells{0, 64};
    constexpr std::array<std::int32_t, 2> west_cells{63, 127};
    constexpr std::array<std::int32_t, 4> detached_cells{63, 127, 255, 447};
    std::array<std::int32_t, 4096> full{};
    for (std::size_t i = 0; i < full.size(); ++i)
        full[i] = static_cast<std::int32_t>(i);
    const auto a = footprint("a", {0, 0}, a_cells);
    const auto b = footprint("b", {0, 0}, b_cells);
    const auto lowest = footprint("lowest", {0, std::numeric_limits<std::int64_t>::min() / 64}, full);
    const std::array lowest_rows{lowest};
    std::ostringstream rows;
    add(rows, "first-source", positive, std::array{a, b});
    add(rows, "other-source-first", positive, std::array{b, a});
    add(rows, "full-fast", positive, std::array{footprint("full", {1, 2}, full)});
    add(rows, "lowest-rows", positive, lowest_rows);
    add(rows, "lowest-overflow", scaled, lowest_rows);
    add(rows, "negative-z-slot-edge", negative,
        std::array{footprint("east", {1, 0}, east_cells), footprint("west", {0, 0}, west_cells)});
    add(rows, "missing-next-row", positive, std::array{footprint("detached", {-1, -1}, detached_cells)});
    add(rows, "no-cells", positive, std::array{footprint("empty", {0, 0}, {})});
    add_scoped(rows, {"scoped-owner", "sea", false, 10});
    add_scoped(rows, {"scoped-alias", "alias", false, 10});
    add_scoped(rows, {"scoped-first-refusal", "sea", false, 2});
    add_scoped(rows, {"scoped-unplaced-lattice", "sea", true, 10});
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_footprints") {
    TEST_CASE("water row rectangles keep the first owner and lowest-row boundary") {
        std::ifstream fixture("fixtures/map/water-footprints.tsv");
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
