#include "worlddata/map/water_refinement.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <fstream>
#include <memory_resource>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;

exact_value exact(std::int64_t value) {
    exact_value result;
    REQUIRE(exact_value::make(value, 1, result) == exact_status::ok);
    return result;
}

exact_point point(std::int64_t x, std::int64_t y, std::int64_t z) { return {exact(x), exact(y), exact(z)}; }

std::string fraction(const wide_rational& value) {
    exact_value bounded;
    REQUIRE(value.try_narrow(bounded) == exact_status::ok);
    auto result = std::to_string(bounded.numerator());
    if (bounded.denominator() != 1)
        result += "/" + std::to_string(bounded.denominator());
    return result;
}

std::string optional_fraction(const std::optional<wide_rational>& value) { return value ? fraction(*value) : "-"; }

water_bound_face source(std::string_view id, std::uint16_t index, surface_triangle points) {
    return {{id, {id, 0, 0}, index, 0, 0}, points};
}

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

std::string trace() {
    const auto a = point(0, -2, 0), b = point(2, -2, 0), c = point(2, -2, 2), d = point(0, -2, 2);
    const auto p = point(0, -1, 0), q = point(2, 1, 0), r = point(2, 0, 2), s = point(0, 2, 2);
    const std::array bottom{source("floor", 1, {a, c, d}), source("floor", 0, {a, b, c})};
    const std::array top{source("roof", 1, {q, r, s}), source("roof", 0, {p, q, s})};
    const std::array degenerate{source("floor", 0, {a, b, a})};
    const auto xz = [](exact_point vertex) { return wide_point::from(vertex).xz(); };
    const std::array boundary{xz(a), xz(d), xz(c), xz(b)};
    std::ostringstream rows;
    const auto add = [&](std::string_view label, std::span<const water_bound_face> lower,
                         std::optional<std::span<const water_bound_face>> upper, const space_refinement_limits& limits,
                         std::int64_t maximum_pairs = 65'536) {
        water_exact_storage storage(*std::pmr::new_delete_resource());
        water_pair_budget pairs(maximum_pairs);
        const auto answer = refine_water_cell(storage, {lower, upper, boundary}, limits, pairs);
        rows << label << '\t';
        if (const auto* failure = std::get_if<water_refinement_failure>(&answer)) {
            rows << name(failure->status()) << '\t' << pairs.charged() << '\t';
            const auto& cause = failure->reason();
            REQUIRE(cause.has_value());
            const auto& detail = cause->detail;
            rows << static_cast<unsigned>(detail.reason) << ','
                 << (detail.has(refusal_field::budget) ? detail.budget().view() : "-") << ','
                 << (detail.has(refusal_field::actual_count) ? std::to_string(detail.actual_count()) : "-") << ','
                 << (detail.has(refusal_field::limit) ? std::to_string(detail.limit()) : "-") << ','
                 << (detail.has(refusal_field::field_path) ? detail.field_path().view() : "-");
        } else {
            const auto& result = std::get<water_refined_area>(answer);
            rows << "Complete\t" << pairs.charged() << '\t' << fraction(result.cell_area) << ','
                 << fraction(result.lower_area) << ',' << optional_fraction(result.upper_area) << ','
                 << optional_fraction(result.separation);
            for (const auto& face : result.faces) {
                rows << '|' << face.lower->key.cell << ','
                     << (face.upper == nullptr ? "-" : std::to_string(face.upper->key.cell)) << ':';
                for (std::size_t i = 0; i < face.polygon.size(); ++i) {
                    if (i != 0)
                        rows << ';';
                    rows << fraction(face.polygon[i].x) << ',' << fraction(face.polygon[i].z);
                }
            }
        }
        rows << '\n';
    };
    add("diagonal-cross", bottom, top, {});
    add("open-top", bottom, std::nullopt, {});
    add("partial-top", bottom, std::span(top).subspan(1), {});
    add("source-faces", bottom, top, {.source_faces_per_bound = 1});
    add("pair-preflight", bottom, top, {.pair_checks = 3});
    add("faces", bottom, top, {.faces = 2});
    add("vertices", bottom, top, {.vertices = 3});
    add("validation-pairs", bottom, top, {}, 3);
    add("degenerate", degenerate, top, {});
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_refinement") {
    TEST_CASE("water cell refinement keeps coverage and the first face or vertex limit") {
        std::ifstream fixture("fixtures/map/water-refinement.tsv");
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
