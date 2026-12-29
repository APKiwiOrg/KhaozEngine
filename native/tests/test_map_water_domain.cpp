#include "worlddata/map/ground_lattice.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/water_domain.hpp"
#include "worlddata/map/water_footprint_overlap.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <memory_resource>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;

constexpr lattice_frame frame{{1, 1}, {1, 1}, row_direction::positive_z};
constexpr std::array square{water_rect{0, 0, 4, 4}};
constexpr std::array bad_rects{water_rect{2, 0, 2, 1}, square.front()};
constexpr std::array touch{water_rect{4, 1, 6, 2}};
constexpr std::array crossing{water_rect{2, 1, 6, 2}};
constexpr std::array notch{water_rect{2, 2, 3, 3}};
constexpr std::array repeated{square.front(), square.front(), square.front()};

constexpr lattice_address address(std::int64_t x, std::int64_t z) { return {x, z, 1}; }
constexpr std::array elbow_vertices{address(0, 4), address(2, 4), address(2, 2),
                                    address(4, 2), address(4, 0), address(0, 0)};
constexpr std::array bow_vertices{address(0, 0), address(4, 4), address(4, 0), address(0, 4)};
constexpr std::array short_vertices{address(1, 2), address(3, 4)};
constexpr std::array flat_vertices{address(0, 0), address(2, 3), address(4, 6)};
constexpr std::array fold_vertices{address(0, 0), address(2, 0), address(1, 0), address(2, 2), address(0, 2)};
constexpr std::array elbow{water_ring(elbow_vertices)};
constexpr std::array bow{water_ring(bow_vertices)};
constexpr std::array bad_rings{water_ring(short_vertices), water_ring(flat_vertices), water_ring(fold_vertices)};
constexpr std::array probes{address(0, 0), address(2, 2), address(3, 3), address(1, -1), address(5, -6)};

constexpr water_domain domain(std::span<const water_rect> rectangles, std::span<const water_ring> rings) {
    return {frame, rectangles, rings};
}

std::string ratio(exact_value coordinate) {
    auto text = std::to_string(coordinate.numerator());
    if (coordinate.denominator() != 1)
        text += "/" + std::to_string(coordinate.denominator());
    return text;
}

std::string xy(exact_xz point) { return ratio(point.x) + "," + ratio(point.z); }

std::string xy(const wide_xz& point) {
    exact_xz value;
    REQUIRE(point.try_narrow(value) == exact_status::ok);
    return xy(value);
}

template <typename Point> void ring(std::ostream& out, std::span<const Point> vertices) {
    for (std::size_t i = 0; i < vertices.size(); ++i) {
        if (i != 0)
            out << '|';
        out << xy(vertices[i]);
    }
}

void finding(std::ostream& out, const refusal& value) {
    const auto text = [&](refusal_field field, const refusal_text& name) -> std::string_view {
        return value.has(field) ? name.view() : "-";
    };
    const auto number = [&](refusal_field field, std::int64_t count) {
        return value.has(field) ? std::to_string(count) : "-";
    };
    out << static_cast<unsigned>(value.reason) << ',' << text(refusal_field::field_path, value.field_path()) << ','
        << text(refusal_field::budget, value.budget()) << ',' << number(refusal_field::index, value.index()) << ','
        << text(refusal_field::subject_kind, value.subject_kind()) << ','
        << number(refusal_field::actual_count, value.actual_count()) << ','
        << number(refusal_field::limit, value.limit()) << ',' << text(refusal_field::operation, value.operation());
}

void shape_row(std::ostream& row, const khaoz::fp::FpScope& scope, water_domain_shape& shape,
               water_pair_budget& pairs) {
    for (std::size_t i = 0; i < shape.pieces.size(); ++i) {
        if (i != 0)
            row << ':';
        ring(row, shape.pieces[i].ring());
    }
    row << '\t';
    for (const auto& probe : probes) {
        exact_xz point;
        REQUIRE(frame_world({frame}, probe, point) == exact_status::ok);
        row << shape.contains(point);
    }
    row << '\t';
    std::ostringstream parts;
    try {
        for (std::size_t i = 0; i < shape.pieces.size(); ++i) {
            if (i != 0)
                parts << '!';
            const auto convex = shape.pieces[i].convex_parts(scope, pairs);
            for (std::size_t part = 0; part < convex.size(); ++part) {
                if (part != 0)
                    parts << ':';
                ring(parts, convex[part].ring);
            }
        }
        row << parts.str();
    } catch (const water_work_refusal& capacity) {
        finding(row, capacity.finding);
    } catch (const refusal_error& error) {
        finding(row, error.detail);
    }
}

std::string trace() {
    const khaoz::fp::FpScope scope;
    auto& memory = *std::pmr::new_delete_resource();
    std::ostringstream rows;
    const auto add = [&](std::string_view name, const water_domain& input, const resource_pose* pose = nullptr,
                         std::int64_t limit = 16'777'216) {
        water_pair_budget pairs(limit);
        auto result = compile_water_domain(scope, input, pose, pairs, memory);
        rows << name << '\t';
        if (auto* shape = std::get_if<water_domain_shape>(&result)) {
            shape_row(rows, scope, *shape, pairs);
        } else {
            const auto& failures = std::get<water_domain_failure>(result).findings;
            for (std::size_t i = 0; i < failures.size(); ++i) {
                if (i != 0)
                    rows << '|';
                finding(rows, failures[i]);
            }
        }
        rows << '\t' << pairs.charged() << '\n';
    };
    const auto overlap = [&](std::string_view name, const water_domain& first, const water_domain& second,
                             std::int64_t limit) {
        water_pair_budget build;
        auto a = compile_water_domain(scope, first, nullptr, build, memory);
        auto b = compile_water_domain(scope, second, nullptr, build, memory);
        auto& first_shape = std::get<water_domain_shape>(a);
        auto& second_shape = std::get<water_domain_shape>(b);
        water_pair_budget pairs(limit);
        rows << name << '\t';
        try {
            rows << water_domains_overlap(scope, {first_shape, second_shape}, pairs, memory);
        } catch (const water_work_refusal& capacity) {
            finding(rows, capacity.finding);
        }
        rows << '\t' << pairs.charged() << '\n';
    };

    add("rect-negative-z", {{{1, 1}, {1, 1}, row_direction::negative_z}, square, {}});
    add("domain-empty", domain({}, {}));
    add("ordered-findings", domain(bad_rects, bad_rings));
    add("bow-tie", domain({}, bow));
    add("bow-tie-first-charge", domain({}, bow), nullptr, 0);
    add("clockwise-elbow", domain({}, elbow));
    add("elbow-ear-allowance", domain({}, elbow), nullptr, 20);
    const resource_pose placed({5.25, 1.5, -6, 0.75, 1.25});
    add("placed-domain", domain(square, elbow), &placed);
    const resource_pose collapsed({5, 0, 5, 0, std::ldexp(1., -30)});
    add("placed-collapse", domain(square, {}), &collapsed);
    const resource_pose outside({2'000'000, 0, 0, 0, 1});
    add("placed-overflow", domain(square, {}), &outside);
    const resource_pose invalid({0, 0, 0, 0, 0});
    add("invalid-placement", domain(square, {}), &invalid);

    overlap("extents-touch", domain(square, {}), domain(touch, {}), 0);
    overlap("partly-overlapping", domain(square, {}), domain(crossing, {}), 100);
    overlap("pair-refusal", domain(square, {}), domain(crossing, {}), 3);
    overlap("inside-notch", domain({}, elbow), domain(notch, {}), 1000);
    overlap("same-side-before-cross", domain(repeated, {}), domain(crossing, {}), 4);
    std::uint32_t seed = 0x6d617077U;
    const auto next = [&](std::uint32_t maximum) {
        seed = seed * 1664525U + 1013904223U;
        return static_cast<std::int32_t>((seed >> 16U) % maximum);
    };
    for (std::int32_t i = 0; i < 32; ++i) {
        const auto x = next(9) - 4;
        const auto z = next(11) - 5;
        const auto width = next(5) + 2;
        const auto height = next(7) + 2;
        const std::array rectangles{water_rect{x, z, x + width, z + height}};
        std::array vertices{address(x, z), address(x + width + 1, z), address(x + width, z + 1),
                            address(x + 1, z + height), address(x, z + height)};
        if (next(2) == 0)
            std::ranges::reverse(vertices);
        const std::array rings{water_ring(vertices)};
        const auto rects = i % 3 == 0 ? std::span<const water_rect>{} : std::span<const water_rect>(rectangles);
        const auto shapes =
            i % 5 == 0 && i % 3 != 0 ? std::span<const water_ring>{} : std::span<const water_ring>(rings);
        add("seed-domain-" + std::to_string(i), domain(rects, shapes));
    }
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_domain") {
    TEST_CASE("water domain and overlap faults match the reference traversal") {
        std::ifstream fixture("fixtures/map/water-domains.tsv");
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

TEST_CASE("footprint lookups keep the managed visit order and shared pair allowance" *
          doctest::test_suite("map_water_domain")) {
    const khaoz::fp::FpScope fp;
    auto& memory = *std::pmr::get_default_resource();
    const auto compile = [&](std::span<const water_rect> rectangles) {
        water_pair_budget limit;
        auto result = compile_water_domain(fp, domain(rectangles, {}), nullptr, limit, memory);
        REQUIRE(std::holds_alternative<water_domain_shape>(result));
        return std::get<water_domain_shape>(std::move(result));
    };
    std::array<water_rect, 16> rectangles;
    for (std::int64_t i = 0; i < static_cast<std::int64_t>(rectangles.size()); ++i)
        rectangles[static_cast<std::size_t>(i)] = {2 * i, 0, 2 * i + 1, 1};
    auto body = compile(rectangles);
    auto outside = compile(std::array{water_rect{64, 0, 65, 1}});
    auto gap = compile(std::array{water_rect{1, 0, 2, 1}});
    auto hit = compile(std::array{water_rect{0, 0, 1, 1}});
    std::ostringstream actual;
    auto compare = [&](water_footprint_overlap& overlap, std::string_view label, water_domain_shape& footprint,
                       water_pair_budget& pairs) {
        const auto overlaps = overlap.meets(fp, footprint, pairs, memory);
        actual << label << '\t' << overlaps << '\t' << pairs.charged() << '\n';
    };
    const scene_acquisition_admission scene(scene_acquisition_limits{});
    auto work = scene.begin();
    {
        water_footprint_overlap overlap(body, &work);
        water_pair_budget limited(3, water_budget_mode::compile);
        compare(overlap, "outside", outside, limited);
        compare(overlap, "gap-at-limit", gap, limited);
        CHECK(scene.counts().transient_bytes == 16 * 8 + 3 * 64);
        try {
            static_cast<void>(overlap.meets(fp, gap, limited, memory));
            FAIL("the next indexed rectangle exceeds the shared pair allowance");
        } catch (const water_work_refusal& refusal) {
            const auto& finding = refusal.finding;
            actual << "gap-over-limit\t" << static_cast<unsigned>(finding.reason) << '\t' << finding.budget().view()
                   << '\t' << finding.actual_count() << '\t' << finding.limit() << '\n';
        }
        water_pair_budget standard;
        compare(overlap, "hit", hit, standard);
    }
    CHECK(scene.counts().transient_bytes == 0);
    std::ifstream fixture("fixtures/map/water-footprint-work.tsv");
    REQUIRE(fixture.good());
    std::ostringstream reference;
    for (std::string line; std::getline(fixture, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        reference << line << '\n';
    }
    CHECK(actual.str() == reference.str());
}
