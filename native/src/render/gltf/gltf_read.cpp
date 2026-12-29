#include "gltf_result.hpp"

#include "gltf_abi.hpp"

#include <cstddef>
#include <cstring>
#include <type_traits>
#include <vector>

namespace khaoz::render::gltf::ffi {
namespace {

template <class T> void validate(T* output, uint32_t capacity, uint32_t count) {
    check_range(output, capacity);
    check_capacity(capacity, count);
}

void validate_all(const khaoz_gltf_buffers& buffers, const khaoz_gltf_counts& count) {
    const auto& capacity = buffers.capacity;
    validate(buffers.vertices, capacity.vertices, count.vertices);
    validate(buffers.skinned_vertices, capacity.skinned_vertices, count.skinned_vertices);
    validate(buffers.indices, capacity.indices, count.indices);
    validate(buffers.parts, capacity.parts, count.parts);
    validate(buffers.rigs, capacity.rigs, count.rigs);
    validate(buffers.parents, capacity.parents, count.parents);
    validate(buffers.rest_poses, capacity.rest_poses, count.rest_poses);
    validate(buffers.logical_nodes, capacity.logical_nodes, count.logical_nodes);
    validate(buffers.joint_to_node, capacity.joint_to_node, count.joint_to_node);
    validate(buffers.node_names, capacity.node_names, count.node_names);
    validate(buffers.inverse_binds, capacity.inverse_binds, count.inverse_binds);
    validate(buffers.rest_worlds, capacity.rest_worlds, count.rest_worlds);
    validate(buffers.clips, capacity.clips, count.clips);
    validate(buffers.tracks, capacity.tracks, count.tracks);
    validate(buffers.times, capacity.times, count.times);
    validate(buffers.vectors, capacity.vectors, count.vectors);
    validate(buffers.quaternions, capacity.quaternions, count.quaternions);
    validate(buffers.named_nodes, capacity.named_nodes, count.named_nodes);
    validate(buffers.coverage, capacity.coverage, count.coverage);
    validate(buffers.coverage_uses, capacity.coverage_uses, count.coverage_uses);
    validate(buffers.rigid_corner_indices, capacity.rigid_corner_indices, count.rigid_corner_indices);
    validate(buffers.skin_influences, capacity.skin_influences, count.skin_influences);
    validate(buffers.coverage_occurrences, capacity.coverage_occurrences, count.coverage_occurrences);
    validate(buffers.coverage_materials, capacity.coverage_materials, count.coverage_materials);
    validate(buffers.text_bytes, capacity.text_bytes, count.text_bytes);
}

template <class T, class U> void copy(T* target, const std::vector<U>& values, uint32_t start = 0) noexcept {
    static_assert(sizeof(T) == sizeof(U) && alignof(T) == alignof(U));
    static_assert(std::is_trivially_copyable_v<T> && std::is_trivially_copyable_v<U>);
    if (!values.empty())
        std::memcpy(target + start, values.data(), values.size() * sizeof(T));
}

void copy_meshes(const build_result& result, const khaoz_gltf_buffers& buffers) noexcept {
    std::size_t part = 0;
    for (const auto& mesh : result.rigid) {
        const auto& row = result.parts[part++];
        copy(buffers.vertices, mesh.vertices, row.vertices.first);
        copy(buffers.indices, mesh.indices, row.indices.first);
    }
    for (const auto& mesh : result.skinned) {
        const auto& row = result.parts[part++];
        copy(buffers.skinned_vertices, mesh.vertices, row.vertices.first);
        copy(buffers.indices, mesh.indices, row.indices.first);
    }
    for (const auto& indices : result.indices_only)
        copy(buffers.indices, indices, result.parts[part++].indices.first);
}

void copy_rigs(const build_result& result, const khaoz_gltf_buffers& buffers) noexcept {
    for (std::size_t i = 0; i < result.rigs.size(); ++i) {
        const auto& row = result.rigs[i];
        const auto& rig = result.skin_rigs[i];
        copy(buffers.parents, rig.hierarchy.parents, row.nodes.first);
        copy(buffers.rest_poses, rig.hierarchy.rest_local, row.nodes.first);
        copy(buffers.logical_nodes, rig.hierarchy.logical_nodes, row.nodes.first);
        copy(buffers.joint_to_node, rig.hierarchy.joint_to_node, row.joint_to_node.first);
        copy(buffers.inverse_binds, rig.inverse_binds, row.matrices.first);
        copy(buffers.rest_worlds, rig.rest_world, row.matrices.first);
    }
}

void copy_clips(const build_result& result, const khaoz_gltf_buffers& buffers) noexcept {
    for (std::size_t i = 0; i < result.clips.size(); ++i) {
        const auto& row = result.clips[i];
        const auto& clip = result.animations[i];
        copy(buffers.tracks, clip.tracks, row.tracks.first);
        copy(buffers.times, clip.times, row.times.first);
        copy(buffers.vectors, clip.vectors, row.vectors.first);
        copy(buffers.quaternions, clip.quaternions, row.quaternions.first);
    }
}

void copy_coverage(const build_result& result, const khaoz_gltf_buffers& buffers) noexcept {
    for (std::size_t i = 0; i < result.coverage.size(); ++i) {
        const auto& row = result.coverage[i];
        const auto& source = result.coverage_sources[i];
        copy(buffers.coverage_uses, source.uses, row.uses.first);
        copy(buffers.rigid_corner_indices, source.rigid_corner_indices, row.rigid_corner_indices.first);
        copy(buffers.skin_influences, source.skin_influences, row.skin_influences.first);
        copy(buffers.coverage_occurrences, source.occurrences, row.occurrences.first);
    }
}

} // namespace

void build_result::read(const khaoz_gltf_buffers& buffers) const {
    validate_all(buffers, counts);
    copy_meshes(*this, buffers);
    copy_rigs(*this, buffers);
    copy_clips(*this, buffers);
    copy_coverage(*this, buffers);
    copy(buffers.parts, parts);
    copy(buffers.rigs, rigs);
    copy(buffers.node_names, node_names);
    copy(buffers.clips, clips);
    copy(buffers.named_nodes, named_nodes);
    copy(buffers.coverage, coverage);
    copy(buffers.coverage_materials, coverage_materials);
    copy(buffers.text_bytes, text);
}

} // namespace khaoz::render::gltf::ffi
