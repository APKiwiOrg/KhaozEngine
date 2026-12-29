#include "common/matrix_inverse.hpp"
#include "gltf_test_tables.hpp"
#include "render/gltf/skeleton.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstdint>
#include <vector>

namespace {

using namespace khaoz::test::gltf;
using khaoz::fp::runtime_math;
using khaoz::render::frame_vec3;
using khaoz::render::frame_vec4;

constexpr runtime_math math{true, false};

struct bare_skin : built_document {
    explicit bare_skin(std::uint32_t count) {
        tables.nodes.resize(count);
        tables.skins.resize(1);
    }

    void joint(std::uint32_t index) { tables.skins[0].joints.push_back(node(*this, index)); }
    void parent(std::uint32_t child, std::uint32_t parent_node) {
        tables.nodes[parent_node].children.push_back(node(*this, child));
    }
};

} // namespace

TEST_SUITE("RenderGltfSkeleton") {
    TEST_CASE("EqualDepthNodesFollowTheManagedComparisonSort") {
        bare_skin source(17);
        source.joint(0);
        for (std::uint32_t index = 1; index < 17; ++index) {
            source.joint(index);
            source.parent(index, 0);
        }
        source.tables.nodes[15].name = "joint";
        work_count work;
        const auto skeleton = load_attachment_skeleton(source.load(), math, work);
        CHECK(skeleton.logical_nodes ==
              std::vector<std::uint32_t>{0, 14, 13, 12, 11, 10, 9, 15, 8, 6, 5, 4, 3, 2, 1, 7, 16});
        CHECK(skeleton.names.at(7) == "joint");
        CHECK(skeleton.parents.at(7) == 0);
        CHECK(skeleton.joint_to_node.at(15) == 7);
    }

    TEST_CASE("AncestorCollectionStopsAtThePreviouslyCollectedChain") {
        constexpr auto nodes = static_cast<std::uint32_t>(limits::node_depth.most);
        bare_skin source(nodes);
        for (std::uint32_t value = nodes; value > 0; --value) {
            const auto index = value - 1;
            source.joint(index);
            if (index > 0)
                source.parent(index, index - 1);
        }
        work_count work;
        const auto skeleton = load_attachment_skeleton(source.load(), math, work);
        REQUIRE(skeleton.parents.size() == nodes);
        CHECK(skeleton.parents.front() == -1);
        CHECK(skeleton.parents.back() == nodes - 2);
        CHECK(skeleton.joint_to_node.front() == nodes - 1);
        CHECK(skeleton.joint_to_node.back() == 0);
        CHECK(work.skeleton_ancestors() == 2 * nodes - 1);
    }

    TEST_CASE("AttachmentSkeletonCanUseAllNodesAsJoints") {
        constexpr std::uint32_t count = 65'536;
        bare_skin source(count);
        source.joint(0);
        for (std::uint32_t index = 1; index < count; ++index) {
            source.joint(index);
            source.parent(index, 0);
        }
        work_count work;
        const auto skeleton = load_attachment_skeleton(source.load(), math, work);
        REQUIRE(skeleton.joint_to_node.size() == count);
        REQUIRE(skeleton.logical_nodes.size() == count);
        for (std::uint32_t index = 0; index < count; ++index)
            REQUIRE(skeleton.logical_nodes.at(skeleton.joint_to_node[index]) == index);
    }

    TEST_CASE("AttachmentSkeletonUsesManagedLocalPoseAndItsTranslationFallback") {
        bare_skin source(1);
        source.joint(0);
        auto& joint = source.tables.nodes[0];
        joint.translation = frame_vec3{3, 4, 5};
        joint.scale = frame_vec3{1e20F, 2, 3};
        work_count work;
        const auto skeleton = load_attachment_skeleton(source.load(), math, work);
        const auto& pose = skeleton.rest_local.at(0);
        CHECK(pose.translation == frame_vec3{3, 4, 5});
        CHECK(pose.rotation == frame_vec4{0, 0, 0, 1});
        CHECK(pose.scale == frame_vec3{1, 1, 1});
    }

    TEST_CASE("SkinnedRigSharesMatricesAndSkeletonInJointOrder") {
        skinned_triangle source;
        source.tables.nodes[0].scale = frame_vec3{2, 3, 4};
        source.tables.nodes[2].scale = frame_vec3{-1, 2, 3};
        source.tables.nodes[2].translation = frame_vec3{3, 0, 0};
        SUBCASE("Without a bind accessor each joint gets identity") {
            source.tables.skins[0].inverse_binds.reset();
            work_count work;
            const auto rig = load_skinned(source.load(), math, work).rig;
            REQUIRE(rig.inverse_binds == std::vector<matrix_values>{identity, identity});
            const auto& pose = rig.hierarchy.rest_local.at(rig.hierarchy.joint_to_node.at(0));
            CHECK(pose.scale == frame_vec3{1, 2, -3});
            CHECK(pose.rotation == frame_vec4{0, 1, 0, 0});
            CHECK(rig.rest_world.at(0)[12] == 6.0F);
        }
        SUBCASE("Normalized inverse binds are decoded as stored") {
            std::vector<std::int8_t> binds{127, 0, 0, 0, 0, 127, 0, 0, 0, 0, 127, 0, 64, 0, 0, 127};
            const auto second = binds;
            binds.insert(binds.end(), second.begin(), second.end());
            source.tables.skins[0].inverse_binds =
                source.of(component_type::i8, element_type::mat4, binds, view_target::none, true);
            work_count work;
            const auto rig = load_skinned_part_geometry(source.load(), math, work).rig;
            CHECK(rig.inverse_binds.at(0)[12] == 64.0F / 127.0F);
            CHECK(rig.inverse_binds.at(0)[15] == 1.0F);
        }
        SUBCASE("An authored fourth-column negative zero is retained") {
            source.put(source.binds, 3, -0.0F);
            work_count work;
            const auto rig = load_skinned(source.load(), math, work).rig;
            CHECK(std::bit_cast<std::uint32_t>(rig.inverse_binds.at(0)[3]) == 0x80000000U);
        }
    }
}
