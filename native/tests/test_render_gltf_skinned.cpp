#include "common/matrix_inverse.hpp"
#include "gltf_test_tables.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <optional>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::test::gltf;
using khaoz::fp::runtime_math;
using khaoz::render::frame_vec3;
using khaoz::render::frame_vec4;

constexpr runtime_math math{true, false};

void set_joints(primitive_row& primitive, accessor_index joints) {
    std::ranges::find(primitive.attributes, attribute_semantic::joints_0, &attribute_row::semantic)->accessor = joints;
}

void append_joint_nodes(skinned_triangle& source, skin_row& skin, std::uint32_t added) {
    const auto first = static_cast<std::uint32_t>(source.tables.nodes.size());
    source.tables.nodes.resize(first + added);
    for (std::uint32_t index = first; index < first + added; ++index) {
        source.tables.nodes[0].children.push_back(node(source, index));
        skin.joints.push_back(node(source, index));
    }
    skin.inverse_binds.reset();
}

void add_second_skin(skinned_triangle& source) {
    auto& tables = source.tables;
    const auto primitive = source.primitive();
    tables.meshes.push_back({.primitives = {primitive}});
    tables.skins.push_back(tables.skins.front());
    auto& mesh_node = tables.nodes.emplace_back();
    mesh_node.mesh = mesh_index::check(1, tables.meshes.size(), {});
    mesh_node.skin = skin_index::check(1, tables.skins.size(), {});
}

} // namespace

TEST_SUITE("RenderGltfSkinned") {
    TEST_CASE("SkinnedPartsUseFirstEligibleMaterialAndRebaseWithoutWelding") {
        skinned_triangle source;
        auto& tables = source.tables;
        tables.materials.resize(3);
        source.primitive().material = material_index::check(1, 3, {});
        auto second = source.primitive();
        second.material = material_index::check(0, 3, {});
        const auto first = source.primitive();
        primitive_row positions_only;
        positions_only.attributes.emplace_back(attribute_semantic::position, source.position);
        positions_only.material = material_index::check(2, 3, {});
        tables.meshes.insert(tables.meshes.begin(), mesh_row{.primitives = {positions_only}});
        tables.meshes.push_back({.primitives = {second, first}});
        tables.nodes[1].mesh = mesh_index::check(1, 3, {});
        tables.nodes[1].translation = frame_vec3{20, 0, 0};

        const auto document = source.load();
        work_count work;
        const auto parts = load_skinned_part_geometry(document, math, work).parts;
        REQUIRE(parts.size() == 2);
        CHECK(parts[0].material == material_index::check(1, 3, {}));
        CHECK(parts[1].material == material_index::check(0, 3, {}));
        CHECK(parts[0].vertices.size() == 6);
        CHECK(parts[0].vertices[0].position == frame_vec3{});
        const auto indices = load_skinned_part_indices(document, work);
        REQUIRE(indices.size() == parts.size());
        CHECK(indices[0] == std::vector<std::uint32_t>{0, 1, 2, 3, 4, 5});
        CHECK(indices[0] == parts[0].indices);
        CHECK(indices[1] == parts[1].indices);
        const auto flat = load_skinned(document, math, work).geometry;
        CHECK(flat.vertices.size() == 9);
        CHECK(flat.indices == std::vector<std::uint32_t>{0, 1, 2, 3, 4, 5, 6, 7, 8});
    }

    TEST_CASE("AnIndexThatChangesAfterTheLoadIsRefusedByEveryBuild") {
        constexpr std::uint16_t past = 60000;
        skinned_triangle source;
        const auto last = source.view_of(source.indices).offset + 2 * sizeof(past);
        const auto document = source.load();
        std::memcpy(source.bytes.data() + last, &past, sizeof(past));
        const refusal expected{refusal_reason::index_past_vertices, gltf_table::primitives, 0, past, 3};
        const auto refused_by = [&](const auto& build) {
            work_count work;
            return refusal_of([&] { static_cast<void>(build(work)); });
        };
        CHECK_REFUSAL(refused_by([&](auto& work) { return load_skinned(document, math, work); }), expected);
        CHECK_REFUSAL(refused_by([&](auto& work) { return load_skinned_part_geometry(document, math, work); }),
                      expected);
        CHECK_REFUSAL(refused_by([&](auto& work) { return load_skinned_part_indices(document, work); }), expected);
        CHECK_REFUSAL(refused_by([&](auto& work) { return load_geometry(document, math, work); }), expected);
    }

    TEST_CASE("SkinnedTangentNormalDoesNotReplaceTheAuthoredNormal") {
        skinned_triangle source;
        source.put(source.normal, 2, 1.002F);
        const auto uv = source.floats(element_type::vec2, {0, 0, 1, 0, 0, 1}, view_target::vertices);
        source.primitive().attributes.emplace_back(attribute_semantic::texcoord_0, uv);
        SUBCASE("An authored tangent takes precedence over the UV directions") {
            source.put(source.tangent, 0, 0.0F);
            source.put(source.tangent, 1, 1.0F);
            source.put(source.tangent, 3, -1.0F);
            const auto document = source.load();
            work_count work;
            const auto mesh = load_skinned(document, math, work).geometry;
            const auto& vertex = mesh.vertices.at(0);
            CHECK(vertex.normal == frame_vec3{0, 0, 1.002F});
            CHECK(vertex.tangent == frame_vec4{0, 1, 0, -1});
        }
        SUBCASE("A missing normal is up, and a missing tangent uses the indexed UVs") {
            std::erase_if(source.primitive().attributes, [](const auto& attr) {
                return attr.semantic == attribute_semantic::normal || attr.semantic == attribute_semantic::tangent;
            });
            source.row(source.weights).view.reset();
            const auto document = source.load();
            work_count work;
            const auto mesh = load_skinned(document, math, work).geometry;
            const auto& vertex = mesh.vertices.at(0);
            CHECK(vertex.normal == frame_vec3{0, 1, 0});
            CHECK(vertex.tangent == frame_vec4{1, 0, 0, 1});
            CHECK(vertex.weights == frame_vec4{});
        }
    }

    TEST_CASE("SkinnedWeightsAreDividedByTheirFloatSum") {
        skinned_triangle source;
        source.put(source.weights, 0, 0.50000012F);
        const auto document = source.load();
        work_count work;
        const auto mesh = load_skinned(document, math, work).geometry;
        CHECK(mesh.vertices.at(0).weights == frame_vec4{0x1.000002p-1F, 0x1.fffffcp-2F, 0, 0});
    }

    TEST_CASE("JointChecksUseTheFirstMeshSkinAndReportTheFirstBadVertex") {
        skinned_triangle source;
        add_second_skin(source);
        auto& skin = source.tables.skins[0];
        skin.inverse_binds.reset();
        skin.joints.pop_back();
        const auto zeros = source.of(component_type::u8, element_type::vec4, std::vector<std::uint8_t>(12));
        set_joints(source.primitive(), zeros);
        source.tables.materials.resize(2);
        source.primitive().material = material_index::check(1, 2, {});
        source.tables.meshes[1].primitives[0].material = material_index::check(0, 2, {});

        const auto document = source.load();
        work_count work;
        try {
            static_cast<void>(load_skinned_part_geometry(document, math, work).parts);
            FAIL("The first skin cannot address the second mesh's joint");
        } catch (const refused& error) {
            CHECK_REFUSAL(std::optional{error.record()},
                          (refusal{refusal_reason::skin_joint_index, gltf_table::skins, 0, 0, 1}));
            REQUIRE(error.influence().has_value());
            const auto& location = *error.influence();
            CHECK(location.part == 1);
            CHECK(location.vertex == 0);
            CHECK(location.indices == frame_vec4{0, 1, 0, 0});
        }
    }

    TEST_CASE("SkinAdmissionRefusesMissingSkinAndJointLimitBeforeJointIndices") {
        skinned_triangle source;
        SUBCASE("Index-only import does not require a skin") {
            source.tables.skins.clear();
            source.tables.nodes[1].skin.reset();
            const auto document = source.load();
            work_count work;
            const auto indices = load_skinned_part_indices(document, work);
            REQUIRE(indices.size() == 1);
            CHECK(indices[0] == std::vector<std::uint32_t>{0, 1, 2});
            CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_skinned(document, math, work).geometry); }),
                          (refusal{refusal_reason::no_skinned_mesh, gltf_table::meshes, 0, 0, 0}));
        }
        SUBCASE("An oversized first skin wins over a bad index against that skin") {
            add_second_skin(source);
            append_joint_nodes(source, source.tables.skins[0], 127);
            append_joint_nodes(source, source.tables.skins[1], 128);
            const auto joints = source.of(component_type::u16, element_type::vec4,
                                          std::vector<std::uint16_t>{129, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0});
            set_joints(source.tables.meshes[1].primitives[0], joints);
            const auto document = source.load();
            work_count work;
            CHECK_REFUSAL(refusal_of([&] { static_cast<void>(load_skinned(document, math, work).geometry); }),
                          (refusal{refusal_reason::skin_joint_limit, gltf_table::skins, 0, 129, 128}));
        }
    }
}
