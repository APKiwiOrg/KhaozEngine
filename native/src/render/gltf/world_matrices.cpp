#include "world_matrices.hpp"

#include "common/fp_scope.hpp"
#include "common/matrix_inverse.hpp"
#include "document.hpp"
#include "matrix_checks.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "tables.hpp"

#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::render::gltf {
namespace {

matrix_values rotation_matrix(frame_vec4 q) noexcept {
    const float length = std::sqrt((q[0] * q[0] + q[1] * q[1]) + (q[2] * q[2] + q[3] * q[3]));
    if (std::fabs(length - 1.0F) > 0.00769F)
        for (float& value : q)
            value /= length;

    const auto [x, y, z, w] = q;
    const float xx = x * x, yy = y * y, zz = z * z;
    const float xy = x * y, wz = z * w, xz = z * x, wy = y * w, yz = y * z, wx = x * w;
    return {1.0F - 2.0F * (yy + zz),
            2.0F * (xy + wz),
            2.0F * (xz - wy),
            0,
            2.0F * (xy - wz),
            1.0F - 2.0F * (zz + xx),
            2.0F * (yz + wx),
            0,
            2.0F * (xz + wy),
            2.0F * (yz - wx),
            1.0F - 2.0F * (yy + xx),
            0,
            0,
            0,
            0,
            1};
}

matrix_values local_matrix(const node_row& node, bool fused) noexcept {
    if (node.matrix) {
        auto result = *node.matrix;
        result[3] = result[7] = result[11] = 0.0F;
        result[15] = 1.0F;
        return result;
    }

    auto scale = identity_matrix;
    const auto stretch = node.scale.value_or(frame_vec3{1, 1, 1});
    scale[0] = stretch[0];
    scale[5] = stretch[1];
    scale[10] = stretch[2];
    auto local = frame_multiply(scale, rotation_matrix(node.rotation.value_or(frame_vec4{0, 0, 0, 1})), fused);
    const auto translation = node.translation.value_or(frame_vec3{});
    local[12] = translation[0];
    local[13] = translation[1];
    local[14] = translation[2];
    return local;
}

bool can_invert(const fp::FpScope& scope, const matrix_values& matrix, fp::runtime_math math) noexcept {
    return fp::invert_matrix(scope, std::bit_cast<fp::matrix_rows>(matrix), math).has_value();
}

struct pending_node {
    std::uint32_t index;
    std::uint32_t parent;
};

} // namespace

std::vector<matrix_values> world_matrices(const fp::FpScope& scope, const loaded_document& document,
                                          fp::runtime_math math) {
    const auto& nodes = document.tables.nodes;
    const auto& forest = document.content.forest;
    std::vector<matrix_values> result(nodes.size());
    std::vector<pending_node> pending;
    for (std::uint32_t index = 0; index < nodes.size(); ++index)
        if (!forest.child[index])
            pending.push_back({index, index});

    for (std::size_t next = 0; next < pending.size(); ++next) {
        const auto [index, parent] = pending[next];
        const auto& node = nodes[index];
        const subject at{gltf_table::nodes, index};
        const auto local = local_matrix(node, math.fused_steps);
        if (node.matrix || parent != index)
            if (!affine(local) || !can_invert(scope, local, math))
                refuse(refusal_reason::node_matrix_not_invertible, at);
        if (parent != index && !decomposable(local))
            refuse(refusal_reason::node_matrix_not_decomposable, at);

        result[index] = parent == index ? local : frame_multiply(local, result[parent], math.fused_steps);
        // SharpGLTF guards the world transform when it becomes the parent operand of LocalToWorld.
        if (!node.children.empty() && (!affine(result[index]) || !can_invert(scope, result[index], math)))
            refuse(refusal_reason::invalid_world_transform, at);
        for (const node_index child : node.children)
            pending.push_back({child.get(), index});
    }
    return result;
}

std::vector<named_node> load_named_nodes(const loaded_document& document, fp::runtime_math math) {
    const fp::FpScope scope;
    const auto worlds = world_matrices(scope, document, math);
    std::vector<named_node> result;
    for (std::size_t index = 0; index < worlds.size(); ++index) {
        const auto& name = document.tables.nodes[index].name;
        if (!name.empty())
            result.push_back({name, worlds[index]});
    }
    return result;
}

} // namespace khaoz::render::gltf
