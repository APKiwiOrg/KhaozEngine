#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/water_body.hpp"
#include "worlddata/map/water_cell_plan.hpp"
#include "worlddata/map/water_cell_union.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <string>
#include <vector>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;

surface_triangle::value_type input_point(std::string_view row) {
    const auto words = columns<3>(row, ',');
    exact_point point;
    REQUIRE(exact_value::make(number_of<std::int64_t>(words[0]), 1, point.x) == exact_status::ok);
    REQUIRE(exact_value::make(number_of<std::int64_t>(words[1]), 1, point.y) == exact_status::ok);
    REQUIRE(exact_value::make(number_of<std::int64_t>(words[2]), 1, point.z) == exact_status::ok);
    return point;
}

std::vector<surface_triangle> input_geometry(std::string_view input) {
    std::vector<surface_triangle> triangles;
    while (!input.empty()) {
        const auto delimiter = input.find('|');
        const auto row = columns<3>(input.substr(0, delimiter), ';');
        triangles.push_back({input_point(row[0]), input_point(row[1]), input_point(row[2])});
        if (delimiter == std::string_view::npos)
            break;
        input.remove_prefix(delimiter + 1);
    }
    return triangles;
}

std::string geometry(std::span<const surface_triangle> triangles) {
    if (triangles.empty())
        return "-";
    std::string text;
    for (const auto& triangle : triangles) {
        if (!text.empty())
            text.push_back('|');
        for (std::size_t i = 0; i < triangle.size(); ++i) {
            if (i != 0)
                text.push_back(';');
            text.append(water_rational_text(triangle[i].x)).push_back(',');
            text.append(water_rational_text(triangle[i].y)).push_back(',');
            text.append(water_rational_text(triangle[i].z));
        }
    }
    return text;
}

std::string compare_union(const khaoz::fp::FpScope& fp, const std::array<std::string_view, 6>& row,
                          water_pair_budget& budget) {
    try {
        const auto input = input_geometry(row[3]);
        return geometry(union_water_cell(fp, input, 0.F, budget, number_of<std::int32_t>(row[1])));
    } catch (const water_cell_capacity& capacity) {
        REQUIRE(capacity.limit == water_cell_limit::vertices);
        return "water emitted vertices,-,-,-";
    } catch (const water_work_refusal& error) {
        const auto& finding = error.finding;
        REQUIRE(finding.reason == refusal_reason::work_capacity_exceeded);
        return "water pair checks," + std::string(finding.budget().view()) + "," +
               std::to_string(finding.actual_count()) + "," + std::to_string(finding.limit());
    }
}

} // namespace

TEST_CASE("water cell union matches tied intervals and both capacity boundaries" *
          doctest::test_suite("map_water_cell_union")) {
    const khaoz::fp::FpScope fp;
    auto compared = 0;
    for (const auto& text : map_session::lines_of("fixtures/map/water-cell-union.tsv")) {
        const auto row = columns<6>(text, '\t');
        CAPTURE(row[0]);
        water_pair_budget pairs(number_of<std::int64_t>(row[2]), water_budget_mode::compile);
        CHECK(compare_union(fp, row, pairs) == row[4]);
        CHECK(pairs.charged() == number_of<std::uint64_t>(row[5]));
        ++compared;
    }
    CHECK(compared == 19);
}
