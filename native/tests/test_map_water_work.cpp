#include "worlddata/map/surface_records.hpp"
#include "worlddata/map/water_work.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <fstream>
#include <limits>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;

constexpr std::array rects{water_rect{0, 0, 2, 3}};
constexpr std::array ring{lattice_address{2, 0, 1}, lattice_address{3, 0, 1}, lattice_address{2, 1, 1}};
constexpr std::array rings{water_ring(ring)};
constexpr water_domain domain{{{1, 1}, {1, 1}, row_direction::positive_z}, rects, rings};

std::string digits(uint128 value) {
    std::string text;
    do {
        const auto part = divide(value, uint128::from(10));
        text.push_back(static_cast<char>('0' + part.remainder.low));
        value = part.quotient;
    } while (value);
    std::ranges::reverse(text);
    return text;
}

template <typename Work> void observe(std::ostream& row, Work run) {
    try {
        run();
        row << "\t-";
    } catch (const water_work_refusal& error) {
        const auto& finding = error.finding;
        row << '\t' << static_cast<unsigned>(finding.reason) << '\t' << finding.budget().view();
        row << '\t' << (finding.has(refusal_field::actual_count) ? std::to_string(finding.actual_count()) : "-");
        row << '\t' << (finding.has(refusal_field::limit) ? std::to_string(finding.limit()) : "-");
        row << '\t' << (error.capacity_requested ? digits(*error.capacity_requested) : "-");
    }
}

template <typename Work>
void add(std::ostream& rows, std::string_view name, const water_work_limits& limits, Work run) {
    water_work_meter meter(limits);
    rows << name;
    observe(rows, [&] { run(meter); });
    const auto work = meter.work();
    rows << '\t' << work.pieces << '\t' << work.piece_vertices << '\t' << work.footprint_rects << '\t'
         << work.footprint_cells << '\t' << work.bound_reads << '\t' << work.upper_faces << '\t' << work.lower_faces
         << '\t' << work.pair_checks << '\t' << work.triangles << '\t' << work.bound_slots << '\t' << work.bound_cells
         << '\n';
}

void add_pair(std::ostream& rows, std::string_view name, std::int64_t parent_limit, water_budget_mode child_mode) {
    water_pair_budget parent(parent_limit, water_budget_mode::compile);
    water_pair_budget child(4, child_mode, &parent);
    rows << name;
    observe(rows, [&] { child.charge(5); });
    rows << '\t' << parent.charged() << '\t' << child.charged() << '\n';
}

void add_limits(std::ostream& rows, std::string_view name, const water_work_limits& limits) {
    const auto invalid = invalid_water_work_limit(limits);
    rows << name << '\t' << (invalid.empty() ? "-" : invalid) << '\n';
}

std::string trace() {
    std::ostringstream rows;
    add(rows, "complete", {}, [](water_work_meter& work) {
        work.charge_domain(domain);
        work.charge_footprint_cells(18);
        work.count_footprint_rects(2);
        work.charge_bound_traversal({uint128::from(2), uint128::from(18)});
        work.charge_read(9);
        work.count_upper_faces(4);
        work.count_lower_faces(5);
        work.pairs().charge(13);
        work.charge_triangles(7);
    });
    add(rows, "pieces-first", {.pieces = 1, .piece_vertices = 1}, [](auto& work) { work.charge_domain(domain); });
    add(rows, "vertices-after-pieces", {.pieces = 2, .piece_vertices = 6},
        [](auto& work) { work.charge_domain(domain); });
    add(rows, "footprint-prefix", {.footprint_cells = 4}, [](auto& work) {
        work.charge_footprint_cells(4);
        work.charge_footprint_cells(1);
    });
    add(rows, "read-prefix", {.bound_faces = 4}, [](auto& work) {
        work.charge_read(4);
        work.count_upper_faces(4);
        work.charge_read(1);
    });
    add(rows, "traversal-prefix", {.bound_cells = 4}, [](auto& work) {
        work.charge_bound_traversal({uint128::from(1), uint128::from(3)});
        work.charge_bound_traversal({uint128::from(1), uint128::from(1)});
    });
    add(rows, "pair-attempt", {.pair_checks = 4}, [](auto& work) {
        work.pairs().charge(4);
        work.pairs().charge(1);
    });
    add(rows, "triangle-prefix", {.triangles = 4}, [](auto& work) {
        work.charge_triangles(4);
        work.charge_triangles(1);
    });
    constexpr auto signed_max = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    constexpr auto word_max = std::numeric_limits<std::uint64_t>::max();
    constexpr uint128 decimal_max{std::numeric_limits<std::uint32_t>::max(), word_max};
    add(rows, "traversal-int64", {},
        [](auto& work) { work.charge_bound_traversal({uint128::from(1), uint128::from(signed_max - 1)}); });
    add(rows, "traversal-wider-than-int64", {},
        [](auto& work) { work.charge_bound_traversal({uint128::from(1), uint128::from(signed_max)}); });
    add(rows, "traversal-decimal", {},
        [&](auto& work) { work.charge_bound_traversal({uint128::from(1), decimal_max - uint128::from(1)}); });
    add(rows, "traversal-wider-than-decimal", {},
        [&](auto& work) { work.charge_bound_traversal({uint128::from(1), decimal_max}); });
    add(rows, "traversal-wider-than-128-bits", {},
        [](auto& work) { work.charge_bound_traversal({{word_max, word_max}, uint128::from(6)}); });
    add_pair(rows, "parent-first", 3, water_budget_mode::compile);
    add_pair(rows, "validation-child", 9, water_budget_mode::validation);
    add_limits(rows, "negative-body-first", {.pieces = -1, .reads = {.source_faces_per_bound = -1}});
    add_limits(rows, "negative-nested-first", {.reads = {.pair_checks = -1, .context_patches = -1}});
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_work") {
    TEST_CASE("the first water work refusal and retained counters match the managed trace") {
        std::ifstream fixture("fixtures/map/water-work.tsv");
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
