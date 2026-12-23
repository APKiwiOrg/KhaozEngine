#include "worlddata/tiles/clearance_probe.hpp"

#include "common/fp_scope.hpp"
#include "tiles_clearance_fixture.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <limits>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

struct named_math {
    std::string_view name;
    runtime_math math;
};

constexpr std::array<named_math, 4> every_math{{{"cofactor", {false, false}},
                                                {"fusedCofactor", {true, false}},
                                                {"sse", {false, true}},
                                                {"fusedSse", {true, true}}}};

mat4 read_matrix(row_reader& input) {
    mat4 matrix{};
    for (auto& row : matrix.rows)
        for (float& value : row)
            value = single(input);
    return matrix;
}

/// Any NaN becomes the one that the managed rows hold.
void add_real(manifest_frame& rows, std::uint32_t id, float value) {
    rows.number(id, field_type::f32,
                std::optional(std::isnan(value) ? std::numeric_limits<float>::quiet_NaN() : value));
}

void add_bounds(manifest_frame& rows, const fp::FpScope& scope, row_reader& input, runtime_math math) {
    const auto mesh = test::accept(scope, read_mesh(input));
    for (auto matrices = input.word(); matrices != 0; --matrices) {
        const auto [lowest, highest] = clearance_world_bounds(scope, mesh, read_matrix(input), math);
        add_real(rows, 1, lowest.x);
        add_real(rows, 2, lowest.z);
        add_real(rows, 3, highest.x);
        add_real(rows, 4, highest.z);
    }
}

void add_inverse(manifest_frame& rows, const fp::FpScope& scope, row_reader& input, runtime_math math) {
    const auto inverse = invert(scope, read_matrix(input), math);
    rows.present_row(1, inverse.has_value());
    if (!inverse)
        return;
    std::uint32_t id = 2;
    for (const auto& row : inverse->rows)
        for (const float value : row)
            add_real(rows, id++, value);
}

void add_pair(manifest_frame& rows, const fp::FpScope& scope, row_reader& input, runtime_math math) {
    const auto subject = test::accept(scope, read_mesh(input));
    const auto samples = test::taken(sample_mesh(scope, subject, single(input)).samples);
    const auto subject_to_world = read_matrix(input);
    const auto obstacle = test::accept(scope, read_mesh(input));
    const auto solid = test::taken(build_solid(scope, obstacle, single(input)).solid);
    const auto obstacle_to_world = read_matrix(input);
    for (auto tolerances = input.word(); tolerances != 0; --tolerances) {
        const auto [outcome, depth, point] =
            clearance_depth(scope, samples, subject_to_world, solid, obstacle_to_world, single(input), math);
        const bool singular = outcome == probe_outcome::singular_obstacle;
        rows.present_row(1, !singular);
        rows.text(2, singular ? std::optional<std::string_view>("obstacleToWorld") : std::nullopt);
        if (singular)
            continue;
        rows.present_row(3, outcome == probe_outcome::penetration);
        if (outcome != probe_outcome::penetration)
            continue;
        add_real(rows, 4, depth);
        add_real(rows, 5, point.x);
        add_real(rows, 6, point.y);
        add_real(rows, 7, point.z);
    }
}

/// What the kernel answers to the payload of a probe step in one form of the arithmetic.
std::string answer(const fp::FpScope& scope, std::uint32_t step, byte_span payload, runtime_math math) {
    row_reader input(payload);
    const auto operation = input.word();
    REQUIRE((operation >= 4 && operation <= 6));
    const auto add = operation == 4 ? add_bounds : operation == 5 ? add_inverse : add_pair;
    manifest_frame rows;
    for (auto asked = input.word(); asked != 0; --asked)
        add(rows, scope, input, math);
    input.end();
    return rows.encode(step);
}

} // namespace

void replay_probe(const tile_command& step, row_sink& sink) {
    constexpr std::array<std::string_view, 3> operations{"world-bounds", "invert-obstacle", "probe-depth"};
    row_reader input(step.input.payload);
    REQUIRE(inventory_member(step.entry, "operation").string() == operations.at(input.word() - 4));
    // The runtime of either side may take any of the forms, so a row has to hold in all of them.
    for (const auto& [name, math] : every_math) {
        CAPTURE(name);
        compare_frame(step.expected, answer(step.scope, step.input.step, step.input.payload, math));
    }
    sink.append(step, answer(step.scope, step.input.step, step.input.payload, every_math.front().math));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

using namespace khaoz::worlddata::tiles;
using namespace khaoz::test;
using khaoz::fp::FpScope;
namespace trace = khaoz::worlddata::tiles::trace;
namespace json = khaoz::worlddata::json;

mat4 moved(float x, float y, float z) {
    return {{{{1.0F, 0.0F, 0.0F, 0.0F}, {0.0F, 1.0F, 0.0F, 0.0F}, {0.0F, 0.0F, 1.0F, 0.0F}, {x, y, z, 1.0F}}}};
}

/// Four by four cells of 0.5 from minus one to one on every axis, filled to the top.
clearance_solid block(const FpScope& scope) {
    const mesh_input shape{
        {{-1.0F, 1.0F, -1.0F}, {1.0F, 1.0F, -1.0F}, {-1.0F, 1.0F, 1.0F}, {1.0F, 1.0F, 1.0F}, {0.0F, -1.0F, 0.0F}},
        {0, 1, 2, 1, 3, 2}};
    return taken(build_solid(scope, accept(scope, shape), 0.5F).solid);
}

TEST_SUITE("tiles_probe") {
    TEST_CASE("EqualityIsClearAndSingularIsAnError") {
        const FpScope scope;
        const auto solid = block(scope);
        const clearance_samples subject{{{0.0F, 0.75F, 0.0F}, {0.0F, 0.5F, 0.0F}}};
        const auto here = moved(3.0F, 2.0F, 1.0F);
        auto flat = here;
        flat.rows[1][1] = 0.0F;
        for (const auto& [name, math] : trace::every_math) {
            CAPTURE(name);
            const auto probe = [&](const clearance_samples& samples, const mat4& obstacle, float tolerance) {
                return clearance_depth(scope, samples, here, solid, obstacle, tolerance, math);
            };
            const auto found = probe(subject, here, 0.25F);
            CHECK(found.outcome == probe_outcome::penetration);
            CHECK(found.depth == 0.5F);
            CHECK((bits(found.world_point) == bits(vec3{3.0F, 2.5F, 1.0F})));

            const auto equal = probe(subject, here, 0.5F);
            CHECK(equal.outcome == probe_outcome::clear);
            CHECK(equal.depth == 0.0F);

            CHECK(probe(subject, flat, 0.25F).outcome == probe_outcome::singular_obstacle);
            CHECK(probe({}, flat, 0.25F).outcome == probe_outcome::singular_obstacle);
            CHECK(probe({}, here, -1.0F).outcome == probe_outcome::clear);
        }
    }

    TEST_CASE("EveryFormAnswersAsTheRuntimeThatTakesIt") {
        std::ifstream file("fixtures/tiles/clearance-forms.json", std::ios::binary);
        REQUIRE(file.is_open());
        const std::string forms{std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
        const bool parsed = json::reader::read(forms, [&](const FpScope& scope, json::node root) {
            REQUIRE(root.size() == 3);
            root.for_each_element([&](std::size_t, json::node asked) {
                CAPTURE(trace::inventory_member(asked, "name").string());
                const auto payload = trace::unhex(trace::inventory_member(asked, "input").string());
                std::set<std::string> distinct;
                std::uint32_t operation = 0;
                for (const auto& [name, math] : trace::every_math) {
                    CAPTURE(name);
                    const auto captured = trace::unhex(trace::inventory_member(asked, name).string());
                    trace::row_reader reader(std::as_bytes(std::span(captured)));
                    const auto expected = trace::read_frame(reader);
                    operation = expected.step;
                    const auto actual = trace::answer(scope, operation, std::as_bytes(std::span(payload)), math);
                    trace::compare_frame(expected, actual);
                    distinct.insert(captured);
                }
                // Bounds depend on the fused steps alone, and a cofactor inverse never has any. The two depth answers
                // without fused steps differ only in which of two almost singular obstacles fails.
                const std::size_t answers = operation == 4 ? 2 : operation == 5 ? 3 : 4;
                CHECK(distinct.size() == answers);
            });
        });
        REQUIRE(parsed);
    }
}

} // namespace
