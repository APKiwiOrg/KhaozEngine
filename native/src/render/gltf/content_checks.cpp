#include "content_checks.hpp"

#include "accessor_scans.hpp"
#include "primitive_checks.hpp"
#include "rig_checks.hpp"
#include "skin_budget.hpp"

#include <algorithm>
#include <cstdint>

namespace khaoz::render::gltf {
namespace {

std::vector<std::optional<std::uint64_t>> count_mesh_uses(const document_tables& tables, checked_content& content) {
    std::vector<std::optional<std::uint64_t>> max_joints(tables.meshes.size());
    content.mesh_uses.resize(tables.meshes.size());
    for (const node_row& node : tables.nodes) {
        if (!node.mesh)
            continue;
        const std::uint32_t mesh = node.mesh->get();
        ++content.mesh_uses[mesh];
        if (node.skin) {
            const std::uint64_t joints = tables.skins[node.skin->get()].joints.size();
            max_joints[mesh] = std::max(max_joints[mesh].value_or(0), joints);
        }
    }
    return max_joints;
}

// min and max of every accessor that states them, and the keys of every sparse one, used or not.
void check_every_accessor(const document_tables& tables, accessor_scans& scans) {
    for (std::uint32_t index = 0; index < tables.accessors.size(); ++index) {
        const accessor_row& row = tables.accessors[index];
        if (row.min.empty() && !row.sparse)
            continue;
        const accessor_facts& facts = scans.facts(accessor_index::check(index, tables.accessors.size(), {}));
        if (facts.outside_declared)
            refuse(refusal_reason::accessor_value_outside_bounds, {gltf_table::accessors, index},
                   *facts.outside_declared);
    }
}

void check_meshes(const document_tables& tables, checked_content& content, accessor_scans& scans) {
    const primitive_context context{content.accessors, content.views, tables.quantized};
    const auto joints = count_mesh_uses(tables, content);
    std::uint32_t ordinal = 0;
    // Raised after the last primitive, so that a drawn index anywhere in the file is named instead.
    std::optional<refusal> undrawn;
    for (std::size_t mesh = 0; mesh < tables.meshes.size(); ++mesh) {
        for (const primitive_row& primitive : tables.meshes[mesh].primitives) {
            const subject at{gltf_table::primitives, ordinal};
            check_primitive(primitive, context, joints[mesh], scans, at, undrawn);
            ++ordinal;
        }
    }
    if (undrawn)
        throw refused(*undrawn);
}

void check_keys(const document_tables& tables, accessor_scans& scans) {
    for (const animation_row& animation : tables.animations) {
        for (const channel_row& channel : animation.channels) {
            if (!is_pose_channel(channel))
                continue;
            const auto& sampler = tables.animation_samplers[animation.first_sampler + channel.sampler];
            scans.require_finite(sampler.input);
            scans.require_finite(sampler.output);
        }
    }
}

} // namespace

checked_content check_content(const document_tables& tables, std::span<const byte_view> buffers, work_count& work) {
    checked_content content;
    content.views = check_views(tables.views, buffers);
    content.accessors = check_accessors(tables.accessors, content.views);
    accessor_scans scans{content.accessors, tables.accessors, work};
    check_every_accessor(tables, scans);
    content.forest = check_node_graph(tables.nodes);
    check_scene_roots(tables.scenes, content.forest);
    check_node_content(tables.nodes, tables.meshes);
    check_skins(tables.skins, content.accessors, content.views, content.forest, scans);
    check_meshes(tables, content, scans);
    check_samplers(tables.animation_samplers, content.accessors, content.views);
    check_keys(tables, scans);
    content.images.reserve(tables.images.size());
    for (std::uint32_t index = 0; index < tables.images.size(); ++index) {
        const image_row& image = tables.images[index];
        if (!image.view) {
            content.images.push_back(image_kind::unreadable);
            continue;
        }
        const checked_view& view = content.views[image.view->get()];
        if (view.target != view_target::none)
            refuse(refusal_reason::image_view_target, {gltf_table::images, index});
        content.images.push_back(sniff_image(view.bytes.bytes()));
    }
    return content;
}

} // namespace khaoz::render::gltf
