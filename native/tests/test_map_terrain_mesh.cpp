#include "map_prefab_inventory_trace.hpp"
#include "map_terrain_admission.hpp"
#include "map_terrain_mesh_trace.hpp"
#include "worlddata/map/terrain_mesh.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <memory_resource>
#include <ostream>
#include <span>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;

template <typename T> T integer(std::string_view text) {
    T value{};
    REQUIRE(parse_integer(text, value));
    return value;
}

exact_value number(std::int64_t n, std::int64_t d = 1) {
    exact_value value;
    REQUIRE(exact_value::make(n, d, value) == exact_status::ok);
    return value;
}

struct mesh_configuration {
    std::int64_t size;
    int shape;
};

class mesh_case {
  public:
    explicit mesh_case(mesh_configuration config) {
        const auto [size, shape] = config;
        const bool wall = shape == 2;
        const terrain_face_key key{"mesh",
                                   wall ? std::nullopt : std::optional<patch_key_view>(patch_key_view{"mesh", -1, 2}),
                                   static_cast<std::int32_t>(-3 + size),
                                   1,
                                   2,
                                   boundary_side::front};
        const submission_anchor anchor{size == 2 ? static_cast<std::int64_t>(std::uint64_t{1} << 41U) : 0, 1, 0};
        const auto extent = 2 + size;
        const auto at = [&](std::int64_t x, std::int64_t z) -> exact_point {
            return {number(anchor.x * 4 + x, 4), number(4 + x + z, 4), number(z, 4)};
        };
        auto a = at(0, 0), b = at(extent, 0), c = at(0, extent);
        if (wall) {
            c = b;
            c.y = number(3);
        }
        if (shape == 5)
            c = a;
        if (shape == 6) {
            constexpr std::int64_t n = static_cast<std::int64_t>(std::uint64_t{1} << 42U);
            a = {number(1), number(1), {}};
            b = {number(n + 1, n), a.y, a.z};
            c = {a.x, a.y, number(1)};
        }
        polygon_ = shape == 3   ? std::array{c, b, a, a, a}
                   : shape == 7 ? std::array{a, b, at(extent + 1, 1), at(extent, extent), c}
                                : std::array{a, b, c, c, c};
        const bool overlay = shape == 1 || shape == 3 || shape == 7;
        const paint_coverage paint{static_cast<std::uint16_t>(shape == 4 ? 0 : 10),
                                   static_cast<std::uint16_t>(overlay ? 11 : 0), overlay, shape == 1 || shape == 7};
        const auto role = wall ? terrain_face_role::wall : terrain_face_role::floor;
        const float3 normal = wall ? float3{0, 0, 1} : shape == 3 ? float3{-0.0F, -1, -0.0F} : float3{0, 1, 0};
        face_ = {key, role, 0, 1, 2, normal, {a, b, c}, paint, anchor};
        partition_ = {key, paint, std::span{polygon_}.first(shape == 7 ? 5 : 3)};
    }

    [[nodiscard]] terrain_mesh_input input() const noexcept { return {&face_, partition_}; }

  private:
    terrain_canonical_face face_{};
    std::array<exact_point, 5> polygon_;
    terrain_coverage_view partition_{};
};

void compare(std::span<const std::string_view, 10> row) {
    const mesh_case fixture({.size = integer<std::int64_t>(row[0]), .shape = integer<int>(row[1])});
    const auto input = fixture.input();
    const terrain_mesh_view inputs(std::span{&input, 1});
    const auto& partition = input.partition;
    const khaoz::fp::FpScope scope;
    const auto limit = integer<std::uint64_t>(row[row[4] == "OK" ? 8 : 2]);
    const auto scene = map_terrain_trace::admission({.bytes = limit, .faces = integer<std::uint64_t>(row[3])});
    auto admission = scene.begin();
    auto& memory = *std::pmr::get_default_resource();
    try {
        const auto count = admit_terrain_mesh(scope, inputs, admission);
        const auto outlines = build_terrain_outlines(scope, {}, {&partition, 1}, admission, memory);
        const auto workspace = terrain_mesh_workspace(count);
        admission.reserve(workspace);
        const auto result =
            build_terrain_mesh(scope, inputs, input.face->anchor, outlines, {}, count, memory, &admission);
        REQUIRE(row[4] == "OK");
        CHECK(result.triangles.size() == integer<std::size_t>(row[5]));
        CHECK(scene.counts().prepared_faces == integer<std::uint64_t>(row[6]));
        CHECK(scene.counts().peak_bytes <= limit);
        CHECK(map_terrain_mesh_trace::mesh_digest(result.vertices, result.indices, result.triangles) == row[9]);
        if (integer<int>(row[1]) == 7 && integer<int>(row[0]) < 2) {
            REQUIRE(outlines.edges.size() == 1);
            const std::array indices{
                terrain_feather_index::create(scope, outlines.edges.front(), 64ULL * 1024, memory)};
            REQUIRE(indices.front().has_value());
            const auto indexed =
                build_terrain_mesh(scope, inputs, input.face->anchor, outlines, indices, count, memory);
            CHECK(map_terrain_mesh_trace::mesh_digest(indexed.vertices, indexed.indices, indexed.triangles) == row[9]);
        }
    } catch (const refusal_error& error) {
        if (row[4] == "Limit") {
            CHECK(error.detail.reason == refusal_reason::work_capacity_exceeded);
            CHECK(error.detail.budget().view() == row[5]);
            if (row[5] == "MaxPreparedFaces") {
                CHECK(error.detail.actual_count() == integer<std::int64_t>(row[6]));
                CHECK(error.detail.limit() == integer<std::int64_t>(row[7]));
            } else {
                CHECK(error.detail.limit() == integer<std::int64_t>(row[7]));
                CHECK(error.detail.actual_count() > error.detail.limit());
                if (integer<int>(row[1]) != 1)
                    CHECK(error.detail.actual_count() == integer<std::int64_t>(row[6]));
            }
        } else {
            REQUIRE(row[4] == "Invalid");
            CHECK(static_cast<unsigned>(error.detail.reason) == integer<unsigned>(row[5]));
            CHECK(error.detail.operation().view() == row[6]);
            CHECK(error.detail.field_path().view() == row[7]);
            if (row[8] != "-") {
                REQUIRE(error.detail.has(refusal_field::actual_number));
                CHECK(std::bit_cast<std::uint64_t>(error.detail.actual_number()) == integer<std::uint64_t>(row[8]));
            } else {
                CHECK_FALSE(error.detail.has(refusal_field::actual_number));
            }
        }
    } catch (const not_exact&) {
        CHECK(row[4] == "Arithmetic");
    }
}
} // namespace

TEST_CASE("terrain mesh rows match managed bits, winding and first capacity refusal" *
          doctest::test_suite("map_terrain_mesh")) {
    std::ifstream fixture("fixtures/map/terrain-mesh-rows.tsv");
    REQUIRE(fixture.good());
    std::size_t count = 0;
    for (std::string line; std::getline(fixture, line); ++count) {
        if (line.ends_with('\r'))
            line.pop_back();
        CAPTURE(line);
        compare(columns<10>(line, '\t'));
    }
    CHECK(count == 42);
}

TEST_CASE("terrain mesh preserves a NaN feather distance" * doctest::test_suite("map_terrain_mesh")) {
    const mesh_case fixture({.size = 0, .shape = 1});
    const auto input = fixture.input();
    const terrain_mesh_view inputs(std::span{&input, 1});
    auto& memory = *std::pmr::get_default_resource();
    terrain_outlines outlines{std::pmr::vector<terrain_outline>(&memory),
                              std::pmr::vector<terrain_outline_binding>(&memory)};
    auto& edges = outlines.edges.emplace_back();
    const exact_xz start{number(0), number(0)}, end{number(0), number(1)};
    edges.push_back({start, end});
    edges.push_back({start, start});
    edges.push_back({end, start});
    outlines.bindings.push_back({terrain_feather_key(input.partition), 0});
    const khaoz::fp::FpScope scope;
    const auto scene = map_terrain_trace::admission();
    auto workspace = scene.begin();
    const auto count = admit_terrain_mesh(scope, inputs, workspace);
    const auto mesh = build_terrain_mesh(scope, inputs, input.face->anchor, outlines, {}, count, memory);
    REQUIRE_FALSE(mesh.vertices.empty());
    CHECK(std::ranges::all_of(mesh.vertices, [](const auto& vertex) { return std::isnan(vertex.blend); }));
}
