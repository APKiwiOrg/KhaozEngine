#include "world_matrices.hpp"

#include "common/fp_scope.hpp"
#include "common/matrix_inverse.hpp"
#include "document.hpp"
#include "finite.hpp"
#include "matrix_checks.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "tables.hpp"

#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <optional>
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

} // namespace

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

namespace {

bool can_invert(const fp::FpScope& scope, const matrix_values& matrix, fp::runtime_math math) noexcept {
    return fp::invert_matrix(scope, std::bit_cast<fp::matrix_rows>(matrix), math).has_value();
}

struct pending_node {
    std::uint32_t index;
    std::uint32_t parent;
};

} // namespace

const matrix_values& node_world::get() const {
    if (failure)
        throw refused(*failure);
    return matrix;
}

std::vector<node_world> world_matrices(const fp::FpScope& scope, const loaded_document& document,
                                       fp::runtime_math math) {
    const auto& nodes = document.tables.nodes;
    const auto& forest = document.content.forest;
    std::vector<node_world> result(nodes.size());
    std::vector<pending_node> pending;
    for (std::uint32_t index = 0; index < nodes.size(); ++index)
        if (forest.parent[index] < 0)
            pending.push_back({index, index});

    for (std::size_t next = 0; next < pending.size(); ++next) {
        const auto [index, parent] = pending[next];
        const auto& node = nodes[index];
        auto& resolved = result[index];
        const auto failure = [index](refusal_reason reason) { return refusal{reason, gltf_table::nodes, index, 0, 0}; };

        if (!resolved.failure) {
            const auto local = local_matrix(node, math.fused_steps);
            if ((node.matrix || parent != index) && (!affine(local) || !can_invert(scope, local, math)))
                resolved.failure = failure(refusal_reason::node_matrix_not_invertible);
            else if (parent != index && !decomposable(local))
                resolved.failure = failure(refusal_reason::node_matrix_not_decomposable);
            else
                resolved.matrix =
                    parent == index ? local : frame_multiply(local, result[parent].matrix, math.fused_steps);
            if (!resolved.failure && !finite(resolved.matrix))
                resolved.failure = failure(refusal_reason::invalid_world_transform);
        }

        // SharpGLTF guards a world matrix only when it becomes a parent operand of LocalToWorld.
        std::optional<refusal> child_failure = resolved.failure;
        if (!child_failure && !node.children.empty() &&
            (!affine(resolved.matrix) || !can_invert(scope, resolved.matrix, math)))
            child_failure = failure(refusal_reason::invalid_world_transform);
        for (const node_index child : node.children) {
            result[child.get()].failure = child_failure;
            pending.push_back({child.get(), index});
        }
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
            result.push_back({name, worlds[index].get()});
    }
    return result;
}

} // namespace khaoz::render::gltf
