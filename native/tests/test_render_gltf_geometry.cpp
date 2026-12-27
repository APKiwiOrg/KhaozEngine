#include "common/fp_scope.hpp"
#include "common/matrix_inverse.hpp"
#include "gltf_test_tables.hpp"
#include "render/gltf/document.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/geometry_streams.hpp"
#include "render/gltf/geometry_vertex.hpp"
#include "render/gltf/weld_key.hpp"
#include "render/gltf/weld_mesh.hpp"
#include "render/gltf/weld_slots.hpp"
#include "render/gltf/world_matrices.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::test::gltf;
using khaoz::fp::runtime_math;
using khaoz::render::frame_vec4;

constexpr runtime_math math{true, false};

struct rigid_fixture : built_document {
    accessor_index position = floats(element_type::vec3, {-0.0F, 0, 0, 1, 0, 0, 0, 1, 0});

    rigid_fixture() {
        primitive_row primitive;
        primitive.attributes.push_back({attribute_semantic::position, position});
        tables.meshes.push_back({.primitives = {primitive}});
    }

    loaded_document load(work_count& work) {
        loaded_document document;
        document.content = check(work);
        document.tables = std::move(tables);
        return document;
    }
};

std::array<mesh_corner, 3> face() {
    std::array<mesh_corner, 3> triangle{};
    triangle[1].value.position[0] = 1;
    triangle[2].value.position[1] = 1;
    return triangle;
}

} // namespace

TEST_SUITE("RenderGltfGeometry") {
    TEST_CASE("ComposedParentMustStillInvert") {
        rigid_fixture source;
        source.tables.nodes.resize(3);
        source.tables.nodes[0].children = {node(source, 1)};
        source.tables.nodes[1].children = {node(source, 2)};
        source.tables.nodes[0].scale = std::array{1e-10F, 1e-10F, 1e-10F};
        source.tables.nodes[1].scale = source.tables.nodes[0].scale;
        source.tables.nodes[2].name = "socket";
        work_count work;
        const auto document = source.load(work);
        CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_named_nodes(document, math)); }),
                      (refusal{refusal_reason::invalid_world_transform, gltf_table::nodes, 1, 0, 0}));
    }

    TEST_CASE("OnlyRequestedWorldMatricesCarryAnAncestorRefusal") {
        rigid_fixture source;
        source.tables.nodes.resize(3);
        source.tables.nodes[0].scale = std::array{0.0F, 0.0F, 0.0F};
        source.tables.nodes[0].children = {node(source, 1)};
        source.tables.nodes[2].mesh = mesh_index::check(0, 1, {});
        source.tables.nodes[2].name = "mesh";
        constexpr refusal blocked{refusal_reason::invalid_world_transform, gltf_table::nodes, 0, 0, 0};

        const auto check_geometry_refusal = [&](const loaded_document& document, work_count& work) {
            CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_geometry(document, math, work)); }), blocked);
            CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_groups(document, math, work)); }), blocked);
            CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_material_parts(document, math, work)); }), blocked);
        };

        SUBCASE("An unused collapsed family does not interfere with any entry") {
            work_count work;
            const auto document = source.load(work);
            CHECK(load_geometry(document, math, work).indices.size() == 3);
            CHECK(load_groups(document, math, work).size() == 1);
            CHECK(load_material_parts(document, math, work).size() == 1);
            const auto names = load_named_nodes(document, math);
            REQUIRE(names.size() == 1);
            CHECK(names.front().name == "mesh");
        }

        SUBCASE("Geometry uses a mesh node with a collapsed parent") {
            source.tables.nodes[1].mesh = mesh_index::check(0, 1, {});
            work_count work;
            const auto document = source.load(work);
            check_geometry_refusal(document, work);
            CHECK(load_named_nodes(document, math).size() == 1);
        }

        SUBCASE("Geometry asks for the child matrix even when the call has zero potential corners") {
            source.tables.meshes.front().primitives.front().mode = 0;
            source.tables.nodes[1].mesh = mesh_index::check(0, 1, {});
            work_count work;
            const auto document = source.load(work);
            check_geometry_refusal(document, work);
            CHECK(work.primitive_uses() == 0);
        }

        SUBCASE("A name uses the child matrix but geometry does not") {
            source.tables.nodes[1].name = "socket";
            work_count work;
            const auto document = source.load(work);
            CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_named_nodes(document, math)); }), blocked);
            CHECK(load_geometry(document, math, work).indices.size() == 3);
        }

        SUBCASE("A collapsed root can be named without using its child matrix") {
            source.tables.nodes[0].name = "root";
            work_count work;
            const auto names = load_named_nodes(source.load(work), math);
            REQUIRE(names.size() == 2);
            CHECK(names.front().name == "root");
            CHECK(names.front().world[0] == 0.0F);
        }
    }

    TEST_CASE("FusedPositionStepsRoundOnlyAfterTheAdd") {
        constexpr float up = 0x1.000002p0F;
        rigid_fixture source;
        const auto vertices = source.floats(element_type::vec3, {1.0F, up, 0.0F, 0, 0, 0, 0, 0, 1});
        source.tables.meshes[0].primitives[0].attributes[0].accessor = vertices;
        work_count work;
        const auto document = source.load(work);
        geometry_streams streams(document.content.accessors, work);
        const auto stream = bind_primitive(document.tables.meshes[0].primitives[0], streams, {}, {});
        auto matrix = identity_matrix;
        matrix[0] = -0x1.000004p0F;
        matrix[4] = up;
        const corner_transform transform{matrix, identity_matrix, false};
        const khaoz::fp::FpScope scope;
        CHECK(stream.corner(0, transform, true).value.position[0] == 0x1p-46F);
        CHECK(stream.corner(0, transform, false).value.position[0] == 0.0F);
    }

    TEST_CASE("NormalMatrixUsesTheSelectedInverseForm") {
        const khaoz::fp::FpScope scope;
        const matrix_values world{1.2F, 0.4F,  -0.3F, 0, 0.2F,  0.9F,  0.6F,   0,
                                  0.5F, -0.1F, 0.8F,  0, 0.03F, 0.77F, -0.12F, 1};
        const auto source = std::bit_cast<khaoz::fp::matrix_rows>(world);
        auto scalar = khaoz::fp::invert_matrix(scope, source, {true, false});
        auto sse = khaoz::fp::invert_matrix(scope, source, {true, true});
        const auto& scalar_rows = present(scalar);
        const auto& sse_rows = present(sse);
        const auto normal_scalar = transform_for(scope, world, {true, false}).normal;
        const auto normal_sse = transform_for(scope, world, {true, true}).normal;
        for (std::size_t row = 0; row < 3; ++row)
            for (std::size_t column = 0; column < 3; ++column) {
                CHECK(normal_scalar[4 * row + column] == scalar_rows[column][row]);
                CHECK(normal_sse[4 * row + column] == sse_rows[column][row]);
            }
    }

    TEST_CASE("AnIdentityNodePreservesNegativeZero") {
        rigid_fixture source;
        source.tables.nodes.resize(1);
        source.tables.nodes[0].mesh = mesh_index::check(0, 1, {});
        work_count work;
        const auto geometry = load_geometry(source.load(work), math, work);
        REQUIRE(!geometry.vertices.empty());
        CHECK(std::signbit(geometry.vertices.front().position[0]));
    }

    TEST_CASE("DegenerateStripWindowsStillAdvanceWinding") {
        rigid_fixture source;
        source.position = source.floats(element_type::vec3, {0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0});
        auto& primitive = source.tables.meshes.front().primitives.front();
        primitive.attributes.front().accessor = source.position;
        primitive.mode = 5;
        primitive.indices =
            source.of(component_type::u16, element_type::scalar, std::vector<std::uint16_t>{0, 0, 1, 2, 3});
        work_count work;
        const auto geometry = load_geometry(source.load(work), math, work);
        CHECK(geometry.indices == std::vector<std::uint32_t>{0, 1, 2, 0, 2, 3});
        REQUIRE(geometry.vertices.size() == 4);
        CHECK(geometry.vertices[0].position == std::array{1.0F, 0.0F, 0.0F});
        CHECK(geometry.vertices[1].position == std::array{0.0F, 0.0F, 0.0F});
    }

    TEST_CASE("WeldKeepsTheFirstCornerWithinARoundingCell") {
        auto first = face();
        auto second = first;
        second[0].value.position[0] = 0.000025F;
        first[0].value.tangent = {1, 0, 0, -1};
        second[0].value.tangent = {0, 1, 0, 1};
        first[0].has_tangent = second[0].has_tangent = true;
        work_count work;
        weld_mesh weld(work);
        weld.add(first);
        weld.add(second);
        const auto result = weld.finish();
        CHECK(result.indices == std::vector<std::uint32_t>{0, 1, 2, 0, 1, 2});
        REQUIRE(result.vertices.size() == 3);
        CHECK(result.vertices[0].position == first[0].value.position);
        CHECK(result.vertices[0].tangent == first[0].value.tangent);
    }

    TEST_CASE("WeldKeepsPaintAndFlatMaterialSeparate") {
        auto flat = face();
        auto painted = flat;
        painted[0].has_color = true;
        work_count work;
        weld_mesh weld(work);
        weld.add(flat);
        weld.add(painted);
        CHECK(weld.finish().indices == std::vector<std::uint32_t>{0, 1, 2, 3, 1, 2});
    }

    TEST_CASE("WeldRoundingSaturatesAndChoosesEvenHalves") {
        constexpr auto infinity = std::numeric_limits<float>::infinity();
        constexpr auto max = std::numeric_limits<std::int64_t>::max();
        constexpr auto min = std::numeric_limits<std::int64_t>::min();
        const std::array<std::pair<float, std::int64_t>, 13> samples{{
            {std::numeric_limits<float>::quiet_NaN(), 0},
            {infinity, max},
            {-infinity, min},
            {0x1p63F, max},
            {-0x1p63F, min},
            {std::nextafter(0x1p63F, 0.0F), 0x7fffff8000000000LL},
            {std::nextafter(-0x1p63F, 0.0F), -0x7fffff8000000000LL},
            {0.5F, 0},
            {1.5F, 2},
            {2.5F, 2},
            {-0.5F, 0},
            {-1.5F, -2},
            {-2.5F, -2},
        }};
        for (const auto& [value, expected] : samples) {
            INFO(value);
            CHECK(quantize_weld_lane(value, 1.0F) == expected);
        }
    }

    TEST_CASE("AnAdversarialBucketStopsAtItsProbeLimit") {
        constexpr auto count = static_cast<std::uint32_t>(limits::weld_probes.most);
        work_count work;
        weld_slots slots(work);
        const auto never_equal = [](std::uint32_t) { return false; };
        for (std::uint32_t i = 0; i < count; ++i)
            REQUIRE(slots.resolve(0, i, never_equal) == i);
        CHECK_REFUSAL(refusal_of([&] { static_cast<void>(slots.resolve(0, count, never_equal)); }),
                      (refusal{refusal_reason::weld_probes_over_budget, gltf_table::file, 0, count + 1, count}));
    }

    TEST_CASE("ThousandsOfNodesDoNotRevisitPrimitivesWithoutCorners") {
        rigid_fixture source;
        const auto active = source.tables.meshes.front().primitives.front();
        auto point = active;
        point.mode = 0;
        source.tables.meshes.front().primitives.assign(65535, point);
        source.tables.meshes.push_back({.primitives = {active}});
        source.tables.nodes.resize(65536);
        for (auto& row : source.tables.nodes)
            row.mesh = mesh_index::check(0, 2, {});
        work_count work;
        const auto document = source.load(work);
        const auto geometry = load_geometry(document, math, work);
        CHECK(geometry.indices.size() == 3);
        CHECK(work.primitive_uses() == 1);
        const auto groups = load_groups(document, math, work);
        REQUIRE(groups.size() == 1);
        CHECK(work.primitive_uses() == 2);
        const auto parts = load_material_parts(document, math, work);
        REQUIRE(parts.size() == 1);
        CHECK(work.primitive_uses() == 3);
    }

    TEST_CASE("InstancingAndDegenerateIndexTriplesConsumeTheCornerBudget") {
        rigid_fixture source;
        auto& primitive = source.tables.meshes.front().primitives.front();
        primitive.indices = source.of(component_type::u16, element_type::scalar, std::vector<std::uint16_t>{0, 1, 1});
        source.tables.nodes.resize(65536);
        for (auto& row : source.tables.nodes)
            row.mesh = mesh_index::check(0, 1, {});
        work_count work;
        const auto document = source.load(work);
        const auto before = work.elements();
        CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_geometry(document, math, work)); }),
                      (refusal{refusal_reason::no_triangles, gltf_table::file, 0, 0, 0}));
        CHECK(work.elements() - before == 3 * std::uint64_t{65536});
        CHECK(work.primitive_uses() == 65536);
        CHECK(work.triangles() == 65536);
        CHECK(work.weld_probes() == 0);
    }

    TEST_CASE("MaterialPartsVisitEachPrimitiveOnceAndUseSuppliedColors") {
        constexpr std::uint32_t count = 65536;
        rigid_fixture source;
        auto& primitives = source.tables.meshes.front().primitives;
        const auto primitive = primitives.front();
        primitives.assign(count, primitive);
        source.tables.materials.resize(count);
        for (std::uint32_t i = 0; i < count; ++i)
            primitives[i].material = material_index::check(count - 1 - i, count, {});
        std::vector<frame_vec4> colors(count, frame_vec4{0.42F, 0.09F, 0.1F, 0.8F});
        work_count work;
        const auto parts = load_material_parts(source.load(work), math, work, colors);
        REQUIRE(parts.size() == count);
        CHECK(parts.front().material == material_index::check(count - 1, count, {}));
        CHECK(parts.back().material == material_index::check(0, count, {}));
        REQUIRE(!parts.back().mesh.vertices.empty());
        CHECK(parts.back().mesh.vertices.front().color == colors.front());
        CHECK(work.primitive_uses() == count);
    }

    TEST_CASE("AConstantPaintAndUVDoNotFloodThePositionBuckets") {
        constexpr std::uint32_t count = 1'000'000;
        work_count work;
        weld_slots slots(work);
        mesh_corner corner{};
        const auto never_equal = [](std::uint32_t) { return false; };
        for (std::uint32_t index = 0; index < count; ++index) {
            corner.value.position[0] = static_cast<float>(index) * 0.125F;
            const auto hash = weld_key{corner}.hash(0x5cb58ccd61d1dc4fULL);
            static_cast<void>(slots.resolve(hash, index, never_equal));
        }
        CHECK(work.weld_probes() < 16 * std::uint64_t{count});
    }

    TEST_CASE("WeldingAGridSharesTheVerticesAcrossFaces") {
        constexpr std::uint32_t size = 128;
        work_count work;
        weld_mesh weld(work);
        const auto vertex = [](std::uint32_t x, std::uint32_t y) {
            mesh_corner corner;
            corner.value.position = {static_cast<float>(x), static_cast<float>(y), 0};
            return corner;
        };
        for (std::uint32_t y = 0; y < size; ++y)
            for (std::uint32_t x = 0; x < size; ++x) {
                weld.add({vertex(x, y), vertex(x + 1, y), vertex(x, y + 1)});
                weld.add({vertex(x + 1, y), vertex(x + 1, y + 1), vertex(x, y + 1)});
            }
        const auto mesh = weld.finish();
        CHECK(mesh.vertices.size() == (size + 1) * (size + 1));
        CHECK(mesh.indices.size() == 6 * size * size);
    }
}
