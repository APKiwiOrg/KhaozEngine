#include "common/matrix_inverse.hpp"
#include "gltf_test_tables.hpp"
#include "render/gltf/coverage_source.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <vector>

namespace {

using namespace khaoz::test::gltf;
using khaoz::fp::runtime_math;
using khaoz::render::frame_vec3;
using khaoz::render::frame_vec4;

constexpr runtime_math math{true, false};

} // namespace

TEST_SUITE("RenderGltfCoverage") {
    TEST_CASE("RigidCoverageMapsKeptCornersToOccurrenceAndDisplayedVertex") {
        skinned_triangle source;
        const auto original = source.primitive();
        source.primitive().indices = source.of(component_type::u16, element_type::scalar,
                                               std::vector<std::uint16_t>{0, 0, 1, 1, 2, 0}, view_target::indices);
        source.tables.meshes[0].primitives.push_back(original);
        source.tables.nodes[1].translation = frame_vec3{5, 0, 0};
        source.tables.nodes.emplace_back().mesh = mesh_index::check(0, 1, {});
        source.tables.nodes.back().translation = frame_vec3{8, 0, 0};

        work_count work;
        coverage_source record;
        const auto parts = load_material_parts(source.load(), math, work, {}, &record);
        REQUIRE(parts.size() == 1);
        REQUIRE(record.uses.size() == 4);
        CHECK(record.rigid_corner_indices == std::vector<std::uint32_t>{1, 2, 0, 0, 1, 2, 1, 2, 0, 0, 1, 2});
        const auto& first = record.uses[0];
        const auto& second = record.uses[1];
        CHECK(first.node == 1);
        CHECK(first.primitive == 0);
        CHECK(first.first_triangle == 0);
        CHECK(first.triangle_count == 1);
        CHECK(second.node == 1);
        CHECK(second.primitive == 1);
        CHECK(second.first_element == 3);
        CHECK(second.first_triangle == 1);
        const auto& mesh = parts[0].mesh;
        CHECK(mesh.vertices.at(mesh.indices.at(first.first_element)).position == frame_vec3{6, 0, 0});
        CHECK(mesh.vertices.at(mesh.indices.at(second.first_element)).position == frame_vec3{5, 0, 0});
        REQUIRE(record.occurrences.size() == 2);
        CHECK(record.occurrences[0].world[12] == 5.0F);
        CHECK(record.occurrences[1].world[12] == 8.0F);
        CHECK(record.materials.at(0).opaque);
    }

    TEST_CASE("SkinnedCoverageKeepsRawWeightsAndSeparateIndexAndVertexRanges") {
        skinned_triangle source;
        source.put(source.weights, 0, 0.50000012F);
        source.tables.materials.emplace_back().alpha = alpha_mode::mask;
        source.primitive().material = material_index::check(0, 1, {});
        const auto triangle = source.primitive();
        source.primitive().indices = source.of(component_type::u16, element_type::scalar,
                                               std::vector<std::uint16_t>{0, 0, 2}, view_target::indices);
        source.tables.meshes[0].primitives.push_back(triangle);
        work_count work;
        coverage_source record;
        const auto result = load_skinned_part_geometry(source.load(), math, work, {}, &record);
        REQUIRE(record.uses.size() == 2);
        CHECK(record.uses[0].first_element == 0);
        CHECK(record.uses[0].element_count == 3);
        CHECK(record.uses[0].triangle_count == 0);
        CHECK(record.uses[1].first_element == 3);
        CHECK(record.uses[1].element_count == 3);
        CHECK(record.uses[1].first_triangle == 0);
        CHECK(record.uses[1].triangle_count == 1);
        CHECK(result.parts.at(0).indices == std::vector<std::uint32_t>{3, 4, 5});
        REQUIRE(record.skin_influences.size() == 6);
        CHECK(record.skin_influences[3].joints == frame_vec4{0, 1, 0, 0});
        CHECK(record.skin_influences[3].weights == frame_vec4{0.50000012F, 0.5F, 0, 0});
        CHECK(record.skin_influences[3].weights != result.parts.at(0).vertices.at(3).weights);
        REQUIRE(record.occurrences.size() == 1);
        CHECK(record.occurrences[0].node == -1);
        CHECK(record.occurrences[0].world == identity);
        CHECK_FALSE(record.materials.at(0).opaque);
    }

    TEST_CASE("SkinnedCoverageRefusesDistinctSkinReferencesOnEligibleMeshes") {
        skinned_triangle source;
        const auto skin = source.tables.skins.front();
        source.tables.skins.push_back(skin);
        auto& node = source.tables.nodes.emplace_back();
        node.skin = skin_index::check(1, 2, {});
        std::uint32_t mesh = 0;
        SUBCASE("The same mesh has two different skins") { node.mesh = mesh_index::check(0, 1, {}); }
        SUBCASE("Two different meshes have different skins") {
            const auto duplicate = source.tables.meshes.front();
            source.tables.meshes.push_back(duplicate);
            mesh = 1;
            node.mesh = mesh_index::check(1, 2, {});
        }
        const auto document = source.load();
        work_count work;
        CHECK(load_skinned_part_geometry(document, math, work).parts.size() == 1);
        coverage_source record;
        CHECK_REFUSAL(
            refusal_of([&] { static_cast<void>(load_skinned_part_geometry(document, math, work, {}, &record)); }),
            (refusal{refusal_reason::incompatible_skin, gltf_table::meshes, mesh, 0, 0}));
        CHECK(record.uses.empty());
    }
}
