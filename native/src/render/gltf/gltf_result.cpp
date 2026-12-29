#include "gltf_result.hpp"

#include "checked.hpp"
#include "finite.hpp"
#include "geometry.hpp"
#include "geometry_budget.hpp"
#include "gltf_abi.hpp"
#include "world_matrices.hpp"

#include <bit>
#include <cstddef>
#include <utility>

namespace khaoz::render::gltf::ffi {
namespace {

constexpr uint32_t rigid_kinds = uint32_t{KHAOZ_GLTF_SCENE} | KHAOZ_GLTF_GROUPS | KHAOZ_GLTF_RIGID_PARTS;

khaoz_gltf_range extend_range(uint32_t& length, std::size_t additional) {
    const auto first = length;
    length = narrow_u32(static_cast<uint64_t>(length) + additional, {});
    return {first, length - first};
}

uint32_t index_of(std::optional<material_index> material) noexcept {
    return material ? material->get() : KHAOZ_GLTF_NONE;
}

std::vector<frame_vec4> build_colors(const khaoz_gltf_build_desc& desc, const loaded_document& document) {
    check_range(desc.base_colors, desc.base_color_count);
    if (desc.base_color_count != 0 && desc.base_color_count != document.tables.materials.size())
        fail(KHAOZ_GLTF_REASON_ARGUMENT, desc.base_color_count, document.tables.materials.size());
    std::vector<frame_vec4> colors;
    colors.reserve(desc.base_color_count);
    for (const auto& color : std::span{desc.base_colors, desc.base_color_count}) {
        const auto lanes = std::bit_cast<frame_vec4>(color);
        if (!finite(lanes))
            fail(KHAOZ_GLTF_REASON_ARGUMENT, colors.size());
        colors.push_back(lanes);
    }
    return colors;
}

void add_rigid_geometry(build_result& result, const loaded_document& document, fp::runtime_math math, work_count& work,
                        std::span<const frame_vec4> colors, uint32_t kinds) {
    const auto copies = static_cast<uint32_t>(std::popcount(kinds & rigid_kinds));
    if (copies == 0)
        return;
    const auto corners = budget_geometry(document.tables, document.content, work, copies);
    if ((kinds & KHAOZ_GLTF_SCENE) != 0)
        result.add_rigid(KHAOZ_GLTF_SCENE, load_geometry(document, math, work, colors, corners));
    if ((kinds & KHAOZ_GLTF_GROUPS) != 0)
        for (auto& group : load_groups(document, math, work, colors, corners))
            result.add_rigid(KHAOZ_GLTF_GROUPS, std::move(group));
    if ((kinds & KHAOZ_GLTF_RIGID_PARTS) != 0) {
        coverage_source source;
        const bool coverage = (kinds & KHAOZ_GLTF_COVERAGE) != 0;
        for (auto& part : load_material_parts(document, math, work, colors, coverage ? &source : nullptr, corners))
            result.add_rigid(KHAOZ_GLTF_RIGID_PARTS, std::move(part.mesh), part.material);
        if (coverage)
            result.add_coverage(KHAOZ_GLTF_RIGID_PARTS, std::move(source));
    }
}

void add_skinned_geometry(build_result& result, const loaded_document& document, fp::runtime_math math,
                          work_count& work, std::span<const frame_vec4> colors, uint32_t kinds) {
    if ((kinds & KHAOZ_GLTF_SKINNED_FLAT) != 0) {
        auto mesh = load_skinned(document, math, work, colors);
        result.add_skin(KHAOZ_GLTF_SKINNED_FLAT, std::move(mesh.geometry));
        result.add_rig(KHAOZ_GLTF_SKINNED_FLAT, std::move(mesh.rig));
    }
    if ((kinds & KHAOZ_GLTF_SKINNED_PARTS) != 0) {
        coverage_source source;
        const bool coverage = (kinds & KHAOZ_GLTF_COVERAGE) != 0;
        auto mesh = load_skinned_part_geometry(document, math, work, colors, coverage ? &source : nullptr);
        for (auto& part : mesh.parts)
            result.add_skin(KHAOZ_GLTF_SKINNED_PARTS, std::move(part));
        result.add_rig(KHAOZ_GLTF_SKINNED_PARTS, std::move(mesh.rig));
        if (coverage)
            result.add_coverage(KHAOZ_GLTF_SKINNED_PARTS, std::move(source));
    }
    if ((kinds & KHAOZ_GLTF_PART_INDICES) != 0)
        for (auto& indices : load_skinned_part_indices(document, work))
            result.add_indices(std::move(indices));
}

} // namespace

khaoz_gltf_range build_result::add_text(std::string_view value) {
    const auto range = extend_range(counts.text_bytes, value.size());
    text.insert(text.end(), value.begin(), value.end());
    return range;
}

void build_result::add_rigid(uint32_t kind, rigid_mesh mesh, std::optional<material_index> material) {
    parts.push_back({kind, index_of(material), extend_range(counts.vertices, mesh.vertices.size()),
                     extend_range(counts.indices, mesh.indices.size())});
    rigid.push_back(std::move(mesh));
}

void build_result::add_skin(uint32_t kind, skinned_part mesh) {
    parts.push_back({kind, index_of(mesh.material), extend_range(counts.skinned_vertices, mesh.vertices.size()),
                     extend_range(counts.indices, mesh.indices.size())});
    skinned.push_back(std::move(mesh));
}

void build_result::add_indices(std::vector<uint32_t> indices) {
    parts.push_back({KHAOZ_GLTF_PART_INDICES, KHAOZ_GLTF_NONE, {}, extend_range(counts.indices, indices.size())});
    indices_only.push_back(std::move(indices));
}

void build_result::add_rig(uint32_t kind, skin_rig rig) {
    const auto& skeleton = rig.hierarchy;
    rigs.push_back({kind, extend_range(counts.parents, skeleton.parents.size()),
                    extend_range(counts.joint_to_node, skeleton.joint_to_node.size()),
                    extend_range(counts.inverse_binds, rig.inverse_binds.size())});
    for (const auto& name : skeleton.names)
        node_names.push_back(add_text(name));
    skin_rigs.push_back(std::move(rig));
}

void build_result::add_coverage(uint32_t kind, coverage_source source) {
    coverage.push_back({kind, extend_range(counts.coverage_uses, source.uses.size()),
                        extend_range(counts.rigid_corner_indices, source.rigid_corner_indices.size()),
                        extend_range(counts.skin_influences, source.skin_influences.size()),
                        extend_range(counts.coverage_occurrences, source.occurrences.size()),
                        extend_range(counts.coverage_materials, source.materials.size())});
    for (const auto& material : source.materials)
        coverage_materials.push_back({index_of(material.material), material.opaque ? 1U : 0U});
    coverage_sources.push_back(std::move(source));
}

void build_result::add_named_nodes(const loaded_document& document, fp::runtime_math math) {
    for (const auto& node : load_named_nodes(document, math))
        named_nodes.push_back({add_text(node.name), std::bit_cast<khaoz_gltf_matrix>(node.world)});
}

void build_result::add_clips(const loaded_document& document, work_count& work) {
    animations = read_animations(document, work);
    for (const auto& clip : animations)
        clips.push_back({add_text(clip.name), clip.duration, extend_range(counts.tracks, clip.tracks.size()),
                         extend_range(counts.times, clip.times.size()),
                         extend_range(counts.vectors, clip.vectors.size()),
                         extend_range(counts.quaternions, clip.quaternions.size())});
}

build_result build(const loaded_document& document, const khaoz_gltf_build_desc& desc) {
    constexpr uint32_t all_kinds = rigid_kinds | KHAOZ_GLTF_SKINNED_FLAT | KHAOZ_GLTF_SKINNED_PARTS |
                                   KHAOZ_GLTF_PART_INDICES | KHAOZ_GLTF_SKELETON | KHAOZ_GLTF_CLIPS |
                                   KHAOZ_GLTF_NAMED_NODES;
    if ((desc.kinds & all_kinds) == 0 || (desc.kinds & ~(all_kinds | KHAOZ_GLTF_COVERAGE)) != 0 ||
        ((desc.kinds & KHAOZ_GLTF_COVERAGE) != 0 &&
         (desc.kinds & (uint32_t{KHAOZ_GLTF_RIGID_PARTS} | KHAOZ_GLTF_SKINNED_PARTS)) == 0) ||
        desc.fused > 1 || desc.sse_inverse > 1)
        fail(KHAOZ_GLTF_REASON_ARGUMENT);

    const auto colors = build_colors(desc, document);
    const fp::runtime_math math{desc.fused != 0, desc.sse_inverse != 0};
    work_count work{work_count::output_scope::build};
    build_result result;
    add_rigid_geometry(result, document, math, work, colors, desc.kinds);
    add_skinned_geometry(result, document, math, work, colors, desc.kinds);
    if ((desc.kinds & KHAOZ_GLTF_SKELETON) != 0)
        result.add_rig(KHAOZ_GLTF_SKELETON, {{}, {}, load_attachment_skeleton(document, math, work)});
    if ((desc.kinds & KHAOZ_GLTF_CLIPS) != 0)
        result.add_clips(document, work);
    if ((desc.kinds & KHAOZ_GLTF_NAMED_NODES) != 0)
        result.add_named_nodes(document, math);
    result.counts.parts = narrow_u32(result.parts.size(), {});
    result.counts.rigs = narrow_u32(result.rigs.size(), {});
    result.counts.rest_poses = result.counts.parents;
    result.counts.logical_nodes = result.counts.parents;
    result.counts.node_names = result.counts.parents;
    result.counts.rest_worlds = result.counts.inverse_binds;
    result.counts.clips = narrow_u32(result.clips.size(), {});
    result.counts.named_nodes = narrow_u32(result.named_nodes.size(), {});
    result.counts.coverage = narrow_u32(result.coverage.size(), {});
    return result;
}

} // namespace khaoz::render::gltf::ffi
