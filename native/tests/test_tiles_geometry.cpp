#include "worlddata/tiles/clearance_geometry.hpp"

#include "common/fp_scope.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
using khaoz::fp::FpScope;

/// Storage for one input, which the kernel only borrows.
struct mesh_input {
    std::vector<vec3> positions;
    std::vector<std::int32_t> indices;
    [[nodiscard]] mesh_view view() const { return {positions, indices}; }
};

/// Ends the test when the kernel refused what it should accept.
template <typename Value> Value taken(std::optional<Value> held) {
    if (!held)
        throw std::runtime_error("The kernel refused this input");
    return std::move(*held);
}

} // namespace

namespace khaoz::worlddata::tiles::trace {
namespace {

mesh_input read_mesh(row_reader& input) {
    mesh_input mesh;
    for (auto count = input.word(); count != 0; --count) {
        const auto x = single(input), y = single(input);
        mesh.positions.push_back({x, y, single(input)});
    }
    for (auto count = input.word(); count != 0; --count)
        mesh.indices.push_back(integer(input));
    return mesh;
}

void add_vector(manifest_frame& rows, std::uint32_t first, const vec3& value) {
    rows.number(first, field_type::f32, std::optional(value.x));
    rows.number(first + 1, field_type::f32, std::optional(value.y));
    rows.number(first + 2, field_type::f32, std::optional(value.z));
}

void add_count(manifest_frame& rows, std::uint32_t id, std::size_t count) {
    rows.number(id, field_type::u32, std::optional(static_cast<std::uint32_t>(count)));
}

std::optional<std::string_view> parameter_of(mesh_fault fault) {
    switch (fault) {
    case mesh_fault::none:
        break;
    case mesh_fault::position_not_finite:
        return "positions";
    case mesh_fault::partial_triangle:
    case mesh_fault::no_triangles:
    case mesh_fault::index_out_of_range:
        return "indices";
    }
    return std::nullopt;
}

void add_mesh(manifest_frame& rows, const mesh_result& result) {
    const auto& [mesh, fault, element] = result;
    REQUIRE(mesh.has_value() == (fault == mesh_fault::none));
    const bool single_element = fault == mesh_fault::position_not_finite || fault == mesh_fault::index_out_of_range;
    rows.present_row(1, mesh.has_value());
    rows.text(2, parameter_of(fault));
    rows.number(3, field_type::u32, single_element ? std::optional(static_cast<std::uint32_t>(element)) : std::nullopt);
    if (!mesh)
        return;
    add_vector(rows, 4, mesh->lowest());
    add_vector(rows, 7, mesh->highest());
    add_count(rows, 10, mesh->positions().size());
    for (const auto& position : mesh->positions())
        add_vector(rows, 11, position);
    add_count(rows, 14, mesh->indices().size());
    for (const auto index : mesh->indices())
        rows.signed_word(15, index);
}

void add_samples(manifest_frame& rows, const samples_result& result) {
    const auto& [samples, fault] = result;
    REQUIRE(fault != sample_fault::too_many_points);
    REQUIRE(samples.has_value() == (fault == sample_fault::none));
    rows.present_row(1, samples.has_value());
    rows.text(2, samples ? std::nullopt : std::optional<std::string_view>("pitch"));
    if (!samples)
        return;
    add_count(rows, 3, samples->points.size());
    for (const auto& point : samples->points)
        add_vector(rows, 4, point);
}

} // namespace

void replay_geometry(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE((operation == 1 || operation == 2));
    REQUIRE(inventory_member(step.entry, "operation").string() == (operation == 1 ? "validate-mesh" : "sample-mesh"));

    manifest_frame rows;
    for (auto meshes = input.word(); meshes != 0; --meshes) {
        auto result = validate_mesh(step.scope, read_mesh(input).view());
        if (operation == 1) {
            add_mesh(rows, result);
            continue;
        }
        const auto mesh = taken(std::move(result.mesh));
        for (auto pitches = input.word(); pitches != 0; --pitches)
            add_samples(rows, sample_mesh(step.scope, mesh, single(input)));
    }
    input.end();
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

using point_bits = std::array<std::uint32_t, 3>;

constexpr float infinite = std::numeric_limits<float>::infinity(),
                not_a_number = std::numeric_limits<float>::quiet_NaN(), largest = std::numeric_limits<float>::max();

point_bits bits(const vec3& point) {
    return {std::bit_cast<std::uint32_t>(point.x), std::bit_cast<std::uint32_t>(point.y),
            std::bit_cast<std::uint32_t>(point.z)};
}

std::vector<point_bits> bits(std::span<const vec3> points) {
    std::vector<point_bits> values;
    values.reserve(points.size());
    for (const auto& point : points)
        values.push_back(bits(point));
    return values;
}

clearance_mesh accept(const FpScope& scope, const mesh_input& input) {
    auto result = validate_mesh(scope, input.view());
    REQUIRE(result.fault == mesh_fault::none);
    return taken(std::move(result.mesh));
}

std::vector<point_bits> sampled(const FpScope& scope, const mesh_input& input, float pitch) {
    const auto mesh = accept(scope, input);
    auto result = sample_mesh(scope, mesh, pitch);
    REQUIRE(result.fault == sample_fault::none);
    const auto points = taken(std::move(result.samples)).points;
    CHECK(count_samples(scope, mesh, pitch) == points.size());
    return bits(points);
}

/// One triangle flat along x, so it has one row. Its third corner is the first one again.
mesh_input folded_edge(float length) { return {{{0.0F, 0.0F, 0.0F}, {length, 0.0F, 0.0F}}, {0, 1, 0}}; }

TEST_SUITE("tiles_geometry") {
    TEST_CASE("LongestEdgeTieKeepsSampleOrder") {
        const FpScope scope;
        constexpr vec3 a{0.0F, 0.0F, 0.0F}, b{1.0F, 2.0F, 0.0F}, c{2.0F, 0.0F, 0.0F};
        // AB and BC measure the same. Two rows run along AB, then come C and the middles of AC and BC.
        const std::vector<vec3> along_ab{a,
                                         {0.5F, 1.0F, 0.0F},
                                         b,
                                         {1.0F, 0.0F, 0.0F},
                                         {1.5F, 1.0F, 0.0F},
                                         c,
                                         {1.0F, 0.0F, 0.0F},
                                         {1.5F, 1.0F, 0.0F}};
        CHECK((sampled(scope, {{a, b, c}, {0, 1, 2}}, 1.25F) == bits(along_ab)));

        // A triangle that is one point has one sample, whichever edge wins.
        CHECK((sampled(scope, {{b}, {0, 0, 0}}, 1.25F) == bits(std::array{b})));

        const auto refused = validate_mesh(scope, mesh_input{{a, b, c}, {0, 3, 2}}.view());
        CHECK(refused.fault == mesh_fault::index_out_of_range);
        CHECK(refused.element == 1);
        CHECK_FALSE(refused.mesh.has_value());
    }

    TEST_CASE("RefusalNamesTheFirstFaultInCheckOrder") {
        const FpScope scope;
        constexpr vec3 origin{0.0F, 0.0F, 0.0F}, broken{0.0F, not_a_number, 0.0F}, endless{0.0F, 0.0F, -infinite};
        constexpr auto lowest = std::numeric_limits<std::int32_t>::min();
        struct refusal {
            std::string_view name;
            mesh_input input;
            mesh_fault fault;
            std::size_t element;
        };
        const std::vector<refusal> refusals{
            {"partial before position and index", {{broken}, {9, 9, 9, 9}}, mesh_fault::partial_triangle, 0},
            {"empty before position", {{broken}, {}}, mesh_fault::no_triangles, 0},
            {"position before index", {{origin, broken}, {9, 0, 0}}, mesh_fault::position_not_finite, 1},
            {"first of two positions", {{origin, endless, broken}, {0, 0, 0}}, mesh_fault::position_not_finite, 1},
            {"first of two indices", {{origin}, {0, 0, 0, 0, -1, 1}}, mesh_fault::index_out_of_range, 4},
            {"least index", {{origin}, {lowest, 0, 0}}, mesh_fault::index_out_of_range, 0},
            {"index without positions", {{}, {0, 0, 0}}, mesh_fault::index_out_of_range, 0},
        };
        for (const auto& [name, input, fault, element] : refusals) {
            CAPTURE(name);
            const auto result = validate_mesh(scope, input.view());
            CHECK(result.fault == fault);
            CHECK(result.element == element);
            CHECK_FALSE(result.mesh.has_value());
        }
    }

    TEST_CASE("AcceptedMeshOwnsItsCopyAndOrdersZerosInItsBounds") {
        const FpScope scope;
        // The last position belongs to no triangle.
        const std::vector<vec3> corners{
            {-0.0F, 0.0F, 2.0F}, {0.0F, -0.0F, 1.0F}, {0.0F, 0.0F, 3.0F}, {0.0F, 0.0F, 9.0F}};
        const std::vector<std::int32_t> order{2, 0, 1, 0, 0, 0};
        mesh_input input{corners, order};
        const auto mesh = accept(scope, input);
        input.positions.assign(corners.size(), {7.0F, 7.0F, 7.0F});
        input.indices.assign(order.size(), 3);

        CHECK((bits(mesh.positions()) == bits(corners)));
        CHECK((std::vector(mesh.indices().begin(), mesh.indices().end()) == order));
        CHECK(mesh.triangle_count() == 2);
        CHECK((bits(mesh.triangle(0)) == bits(std::array{corners[2], corners[0], corners[1]})));
        CHECK((bits(mesh.lowest()) == bits(vec3{-0.0F, -0.0F, 1.0F})));
        CHECK((bits(mesh.highest()) == bits(vec3{0.0F, 0.0F, 9.0F})));
    }

    TEST_CASE("StepsDivideInDoubleAndThePitchHasAFloor") {
        const FpScope scope;
        const auto points = [&](float length, float pitch) {
            const auto mesh = accept(scope, folded_edge(length));
            const auto count = count_samples(scope, mesh, pitch);
            std::uint32_t visited = 0;
            for_each_sample(scope, mesh, pitch, [&](const vec3&) { ++visited; });
            CHECK(count == visited);
            CHECK(sampled(scope, folded_edge(length), pitch).size() == visited);
            return visited;
        };
        // A folded edge of n steps has 2n + 1 points. As a float 0.3 / 0.1 is 3, and as a double it is just above 3.
        CHECK(points(std::bit_cast<float>(0x3e999999U), 0.1F) == 7);
        CHECK(points(0.3F, 0.1F) == 9);
        CHECK(points(1.0F, 0.25F) == 9);
        CHECK(points(0.25F, largest) == 3);
        CHECK(points(0.0F, 0.25F) == 1);

        const auto mesh = accept(scope, folded_edge(0.05F));
        CHECK(sample_mesh(scope, mesh, min_sample_pitch).fault == sample_fault::none);
        for (const float pitch : {std::bit_cast<float>(0x3c23d709U), 0.0F, -1.0F, infinite, not_a_number}) {
            CAPTURE(pitch);
            const auto result = sample_mesh(scope, mesh, pitch);
            CHECK(result.fault == sample_fault::pitch);
            CHECK_FALSE(result.samples.has_value());
        }
    }

    TEST_CASE("PointsPastTheLongestArrayAreCountedAndRefused") {
        const FpScope scope;
        const auto refused = [&](const mesh_input& input, float pitch) {
            const auto mesh = accept(scope, input);
            // Fatal, because a limit that lets this through would store 25 GB.
            REQUIRE_FALSE(count_samples(scope, mesh, pitch).has_value());
            const auto result = sample_mesh(scope, mesh, pitch);
            CHECK(result.fault == sample_fault::too_many_points);
            CHECK_FALSE(result.samples.has_value());
        };
        // Two folded edges of 1073741760 and 34 steps and a single point fill the array. Another point is too many.
        mesh_input full{{{0.0F, 0.0F, 0.0F}, {1073741760.0F, 0.0F, 0.0F}, {34.0F, 0.0F, 0.0F}},
                        {0, 1, 0, 0, 2, 0, 0, 0, 0}};
        CHECK(count_samples(scope, accept(scope, full), 1.0F) == max_sample_count);
        full.indices.insert(full.indices.end(), {0, 0, 0});
        refused(full, 1.0F);

        // The length overflows, so the steps saturate.
        refused(folded_edge(0x1p64F), 1.0F);
        refused({{{-largest, 0.0F, 0.0F}, {largest, 0.0F, 0.0F}, {0.0F, largest, 0.0F}}, {0, 1, 2}}, largest);
        // Only the height overflows, which leaves two billion rows of two points each.
        refused({{{0.0F, 0.0F, 0.0F}, {0x1p50F, 0.0F, 0.0F}, {0.0F, 0x1p50F, 0.0F}}, {0, 1, 2}}, 0x1p60F);
    }
}

} // namespace
