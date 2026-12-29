#include "skeleton.hpp"

#include "common/fp_scope.hpp"
#include "common/matrix_inverse.hpp"
#include "document.hpp"
#include "finite.hpp"
#include "geometry_streams.hpp"
#include "matrix_checks.hpp"
#include "refusal.hpp"
#include "skeleton_sort.hpp"
#include "tables.hpp"
#include "work.hpp"
#include "world_matrices.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render::gltf {
namespace {

skeleton build_skeleton(const loaded_document& document, std::span<const node_index> joints, fp::runtime_math math,
                        work_count& work) {
    const auto& nodes = document.tables.nodes;
    const auto& forest = document.content.forest;
    const auto& parent = forest.parent;
    std::vector<std::int32_t> slots(nodes.size(), -1);
    skeleton result;
    auto& order = result.logical_nodes;
    for (const auto joint : joints) {
        for (auto node = static_cast<std::int32_t>(joint.get()); node >= 0;) {
            const auto index = static_cast<std::uint32_t>(node);
            work.visit_skeleton_ancestor();
            if (slots[index] >= 0)
                break;
            slots[index] = 0;
            order.push_back(index);
            node = parent[index];
        }
    }

    sort_skeleton_nodes(order, forest.depth);
    result.parents.reserve(order.size());
    result.rest_local.reserve(order.size());
    result.names.reserve(order.size());
    for (std::uint32_t i = 0; i < order.size(); ++i) {
        const auto index = order[i];
        const auto& node = nodes[index];
        slots[index] = static_cast<std::int32_t>(i);
        const auto ancestor = parent[index];
        result.parents.push_back(ancestor < 0 ? -1 : slots[static_cast<std::uint32_t>(ancestor)]);
        const auto pose = pose_from_matrix(local_matrix(node, math.fused_steps));
        if (!finite(pose.translation) || !finite(pose.rotation) || !finite(pose.scale))
            refuse(refusal_reason::invalid_world_transform, {gltf_table::nodes, index});
        result.rest_local.push_back(pose);
        result.names.push_back(node.name);
    }
    result.joint_to_node.reserve(joints.size());
    for (const auto joint : joints)
        result.joint_to_node.push_back(static_cast<std::uint32_t>(slots[joint.get()]));
    return result;
}

} // namespace

skeleton load_attachment_skeleton(const loaded_document& document, fp::runtime_math math, work_count& work) {
    if (document.tables.skins.empty())
        refuse(refusal_reason::no_skinned_mesh, {gltf_table::skins, 0});
    const fp::FpScope scope;
    return build_skeleton(document, document.tables.skins.front().joints, math, work);
}

skin_rig load_skin_rig(const fp::FpScope& scope, const loaded_document& document, skin_index skin,
                       fp::runtime_math math, work_count& work) {
    const auto& row = document.tables.skins[skin.get()];
    const auto worlds = world_matrices(scope, document, math);
    skin_rig result;
    result.inverse_binds.reserve(row.joints.size());
    result.rest_world.reserve(row.joints.size());
    // SharpGLTF's matrix accessor reads only the base view, including the fourth column as stored.
    const accessor_stream binds{row.inverse_binds ? &document.content.accessors[row.inverse_binds->get()] : nullptr,
                                {}};
    for (std::uint32_t i = 0; i < row.joints.size(); ++i) {
        result.inverse_binds.push_back(binds.shape ? binds.matrix_at(i) : identity_matrix);
        result.rest_world.push_back(worlds[row.joints[i].get()].get());
    }
    result.hierarchy = build_skeleton(document, row.joints, math, work);
    return result;
}

} // namespace khaoz::render::gltf
