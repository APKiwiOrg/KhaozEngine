#include "skin_budget.hpp"

#include "checked.hpp"
#include "geometry_budget.hpp"
#include "limits.hpp"

#include <algorithm>
#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::render::gltf {

std::optional<skin_attributes> skin_attributes_of(const primitive_row& primitive) noexcept {
    std::optional<accessor_index> position, joints, weights;
    for (const auto& attribute : primitive.attributes) {
        switch (attribute.semantic) {
        case attribute_semantic::position:
            position = attribute.accessor;
            break;
        case attribute_semantic::joints_0:
            joints = attribute.accessor;
            break;
        case attribute_semantic::weights_0:
            weights = attribute.accessor;
            break;
        default:
            break;
        }
    }
    if (!position || !joints || !weights)
        return std::nullopt;
    return skin_attributes{*position, *joints, *weights};
}

bool is_pose_channel(const channel_row& channel) noexcept {
    return channel.node &&
           (channel.property == animated_property::translation || channel.property == animated_property::rotation ||
            channel.property == animated_property::scale);
}

skin_budget budget_skin(const document_tables& tables, std::span<const checked_accessor> accessors, work_count& work,
                        bool read_vertices) {
    checked vertices{0};
    checked corners{0};
    std::uint32_t ordinal = 0;
    for (const auto& mesh : tables.meshes) {
        for (const auto& primitive : mesh.primitives) {
            const subject at{gltf_table::primitives, ordinal++};
            const auto attributes = skin_attributes_of(primitive);
            if (!attributes)
                continue;
            if (read_vertices) {
                vertices = vertices + checked{accessors[attributes->position.get()].count};
                require_within(limits::skinned_vertices, vertices.value(at), at);
            }
            corners = corners + checked{primitive_corner_bound(primitive, accessors)};
            require_within(limits::geometry_corners, corners.value(at), at);
        }
    }
    work.visit((vertices + corners).value({}), {});
    return {narrow_u32(vertices.value({}), {}), narrow_u32(corners.value({}), {})};
}

std::uint32_t sampler_key_count(const animation_sampler_row& sampler,
                                std::span<const checked_accessor> accessors) noexcept {
    const auto output_stride = sampler.mode == interpolation::cubic_spline ? 3U : 1U;
    return std::min(accessors[sampler.input.get()].count, accessors[sampler.output.get()].count / output_stride);
}

void budget_animation_keys(const document_tables& tables, std::span<const checked_accessor> accessors, work_count& work,
                           std::span<clip_key_budget> clips) {
    checked keys{0};
    for (std::uint32_t index = 0; index < tables.animations.size(); ++index) {
        const auto& animation = tables.animations[index];
        const subject at{gltf_table::animations, index};
        clip_key_budget clip{};
        for (const auto& channel : animation.channels) {
            if (!is_pose_channel(channel))
                continue;
            const auto& sampler = tables.animation_samplers[animation.first_sampler + channel.sampler];
            const auto count = sampler_key_count(sampler, accessors);
            keys = keys + checked{count};
            require_within(limits::animation_keys, keys.value(at), at);
            auto& channel_keys =
                channel.property == animated_property::rotation ? clip.quaternion_keys : clip.vector_keys;
            channel_keys += count;
        }
        if (!clips.empty())
            clips[index] = clip;
    }
    work.visit(keys.value({}), {});
}

} // namespace khaoz::render::gltf
