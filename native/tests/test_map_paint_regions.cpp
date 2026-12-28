#include "map_paint_region_fixture.hpp"
#include "worlddata/map/paint_target_cells.hpp"

#include <algorithm>
#include <limits>
#include <ostream>
#include <sstream>

namespace {

using namespace khaoz::test::paint_fixture;

std::string coordinates(const exact_point& point) {
    std::ostringstream output;
    output << point.x.numerator() << '/' << point.x.denominator() << ',' << point.y.numerator() << '/'
           << point.y.denominator() << ',' << point.z.numerator() << '/' << point.z.denominator();
    return output.str();
}

std::string trace(const paint_region_set& result) {
    std::ostringstream output;
    output << "D\t" << result.digest << '\n';
    for (const auto& region : result.regions) {
        output << "R\t" << result.target << '\t' << result.target << '\t' << region.slot_x << '\t' << region.slot_z
               << '\t' << region.primitive << '\t' << +region.parent << '\t' << region.child << "\t0\t"
               << region.paint_id << '\t' << region.priority << '\t' << region.material.underlay << '\t'
               << region.material.overlay << '\t' << region.material.overlay_covers << '\t' << region.material.feather
               << '\t';
        bool first = true;
        for (const auto& point : region.polygon) {
            if (!std::exchange(first, false))
                output << ' ';
            output << coordinates(point);
        }
        output << '\n';
    }
    return output.str();
}

std::string trace(const refusal& error) {
    std::ostringstream output;
    output << "E\t" << static_cast<unsigned>(error.reason);
    const auto text = [&](refusal_field field, const refusal_text& value) {
        output << '\t' << (error.has(field) ? value.view() : "-");
    };
    const auto integer_field = [&](refusal_field field, std::int64_t value) {
        output << '\t' << (error.has(field) ? std::to_string(value) : "-");
    };
    text(refusal_field::surface_id, error.surface_id());
    text(refusal_field::other_surface_id, error.other_surface_id());
    text(refusal_field::field_path, error.field_path());
    text(refusal_field::budget, error.budget());
    integer_field(refusal_field::actual_count, error.actual_count());
    integer_field(refusal_field::limit, error.limit());
    integer_field(refusal_field::actual_integer, error.actual_integer());
    integer_field(refusal_field::acquire_status, error.acquire_status());
    text(refusal_field::operation, error.operation());
    output << '\n';
    return output.str();
}

std::string trace(const paint_capacity_refusal& error) {
    std::ostringstream output;
    output << trace(error.first) << "U\t" << error.capacity.budget().view() << '\t' << error.capacity.actual_count()
           << '\t' << error.capacity.limit() << '\n';
    return output.str();
}

void compare_lines(std::string_view expected, std::string_view measured) {
    if (expected.starts_with("D\t") && measured.starts_with("D\t")) {
        const auto expected_break = expected.find('\n');
        const auto measured_break = measured.find('\n');
        const auto expected_digest = expected.substr(0, expected_break);
        const auto measured_digest = measured.substr(0, measured_break);
        expected.remove_prefix(expected_break + 1);
        measured.remove_prefix(measured_break + 1);
        if (expected == measured) {
            CHECK(expected_digest == measured_digest);
            return;
        }
    }
    const auto first = std::mismatch(expected.begin(), expected.end(), measured.begin(), measured.end());
    if (first.first == expected.end() && first.second == measured.end())
        return;
    const auto at = static_cast<std::size_t>(first.first - expected.begin());
    const auto start = at == 0 ? 0 : expected.rfind('\n', at - 1) + 1;
    CHECK(expected.substr(start, expected.find('\n', start) - start) ==
          measured.substr(start, measured.find('\n', start) - start));
}

void compare(std::string_view group) {
    std::ifstream file("fixtures/map/paint-regions.tsv");
    REQUIRE(file.good());
    std::optional<scene> current;
    std::string expected;
    std::size_t count = 0;
    for (std::string line; std::getline(file, line);) {
        const auto row = fields(line);
        if (row[0] == "C") {
            if (row[1] == group)
                current.emplace(row);
            expected.clear();
        } else if (current) {
            if (row[0] == "X") {
                CAPTURE(current->name);
                const auto view = current->view();
                const auto result = compile_paint_regions(view, current->target, current->limits, current->allowance());
                compare_lines(expected, std::visit([](const auto& value) { return trace(value); }, result));
                current.reset();
                ++count;
            } else if (row[0] == "R" || row[0] == "D" || row[0] == "E" || row[0] == "U") {
                expected.append(line).push_back('\n');
            } else {
                current->add(row);
            }
        }
    }
    CHECK(count > 0);
}

} // namespace

TEST_CASE("managed paint matches native exact regions and ordered refusals" *
          doctest::test_suite("map_paint_regions")) {
    compare("directed");
}

TEST_CASE("seeded paint matches native exact regions and ordered refusals" *
          doctest::test_suite("map_paint_regions_seeds")) {
    compare("seeds");
}

TEST_CASE("fallback rounding admits the last whole metre inside the signed range" *
          doctest::test_suite("map_paint_regions")) {
    paint::arithmetic math(*std::pmr::get_default_resource());
    constexpr auto lowest = std::numeric_limits<std::int64_t>::min();
    constexpr auto highest = std::numeric_limits<std::int64_t>::max();
    const auto half = math.divide(wide_rational::from(1), wide_rational::from(2));
    const auto above = math.add(wide_rational::from(highest), half);
    const auto below = math.subtract(wide_rational::from(lowest), half);
    CHECK(paint::enclosing_bound(math, above, false).numerator() == highest);
    CHECK(paint::enclosing_bound(math, below, true).numerator() == lowest);
    CHECK_THROWS_AS(paint::enclosing_bound(math, above, true), paint::precision_error);
    CHECK_THROWS_AS(paint::enclosing_bound(math, below, false), paint::precision_error);
}

TEST_CASE("paint preparation keeps the managed peak, retained inventory and first byte refusal" *
          doctest::test_suite("map_paint_regions")) {
    std::ifstream ledger("fixtures/map/paint-prepared-bytes.tsv");
    REQUIRE(ledger.good());
    std::ifstream inputs("fixtures/map/paint-regions.tsv");
    REQUIRE(inputs.good());
    std::vector<scene> selected;
    for (std::string line; std::getline(inputs, line);) {
        const auto row = fields(line);
        if (row[0] == "C" && (row[2] == "single" || row[2] == "scaled-quarter-turn" || row[2] == "priority")) {
            auto& fixture = selected.emplace_back(row);
            while (std::getline(inputs, line)) {
                const auto part = fields(line);
                if (part[0] == "X")
                    break;
                fixture.add(part);
            }
        }
    }
    REQUIRE(selected.size() == 3);
    std::size_t comparisons = 0;
    for (std::string line; std::getline(ledger, line); ++comparisons) {
        const auto row = fields(line);
        CAPTURE(row[1]);
        const auto fixture = std::ranges::find(selected, row[1], &scene::name);
        REQUIRE(fixture != selected.end());
        const auto view = fixture->view();
        if (row[0] == "P") {
            const auto peak = integer<std::size_t>(row[2]);
            const auto result = compile_paint_regions(view, fixture->target, fixture->limits, {.prepared_bytes = peak});
            REQUIRE(std::holds_alternative<paint_region_set>(result));
            CHECK(std::get<paint_region_set>(result).peak_bytes == peak);
            CHECK(std::get<paint_region_set>(result).retained_bytes == integer<std::size_t>(row[3]));
        } else {
            const auto limit = integer<std::size_t>(row[4]);
            CAPTURE(limit);
            const auto result =
                compile_paint_regions(view, fixture->target, fixture->limits, {.prepared_bytes = limit});
            const auto* error = std::get_if<refusal>(&result);
            REQUIRE(error != nullptr);
            CHECK(error->reason == refusal_reason::work_capacity_exceeded);
            CHECK(error->budget().view() == row[2]);
            CHECK(error->actual_count() == integer<std::int64_t>(row[3]));
            CHECK(error->limit() == integer<std::int64_t>(row[4]));
        }
    }
    CHECK(comparisons == 9);
}
