#include "rig_checks.hpp"

#include <cstddef>
#include <cstdint>

namespace khaoz::render::gltf {
namespace {

bool bind_format(const checked_accessor& accessor) noexcept {
    if (accessor.element != element_type::mat4)
        return false;
    if (accessor.component == component_type::f32)
        return true;
    return accessor.normalized &&
           (accessor.component == component_type::i8 || accessor.component == component_type::i16);
}

void check_inverse_binds(accessor_index index, std::size_t joints, std::span<const checked_accessor> accessors,
                         std::span<const checked_view> views, accessor_scans& scans, subject at) {
    const checked_accessor& accessor = accessors[index.get()];
    if (accessor.count != joints)
        refuse(refusal_reason::inverse_binds_count, at, accessor.count, joints);
    if (!bind_format(accessor))
        refuse(refusal_reason::inverse_binds_format, at, static_cast<std::uint64_t>(accessor.component));
    if (accessor.view && views[*accessor.view].target != view_target::none)
        refuse(refusal_reason::inverse_binds_view_target, at, *accessor.view);
    if (const auto bad = scans.facts(index).bad_matrix)
        refuse(refusal_reason::inverse_bind_matrix, at, *bad);
}

// Keys and values of a sampler are plain data, so their view has neither a stride nor a target.
void check_plain_view(const checked_accessor& accessor, std::span<const checked_view> views, subject at) {
    if (!accessor.view)
        return;
    const checked_view& view = views[*accessor.view];
    if (view.stride != 0 || view.target != view_target::none)
        refuse(refusal_reason::animation_view, at, *accessor.view);
}

} // namespace

void check_skins(std::span<const skin_row> skins, std::span<const checked_accessor> accessors,
                 std::span<const checked_view> views, const node_forest& forest, accessor_scans& scans) {
    for (std::uint32_t index = 0; index < skins.size(); ++index) {
        const skin_row& skin = skins[index];
        const subject at{gltf_table::skins, index};
        if (skin.joints.empty())
            refuse(refusal_reason::skin_without_joints, at);
        const std::uint32_t root = forest.root[skin.joints.front().get()];
        for (const node_index joint : skin.joints) {
            if (forest.root[joint.get()] != root)
                refuse(refusal_reason::skin_joints_in_two_trees, at, joint.get());
        }
        if (skin.inverse_binds)
            check_inverse_binds(*skin.inverse_binds, skin.joints.size(), accessors, views, scans, at);
    }
}

void check_samplers(std::span<const animation_sampler_row> samplers, std::span<const checked_accessor> accessors,
                    std::span<const checked_view> views) {
    for (std::uint32_t index = 0; index < samplers.size(); ++index) {
        const animation_sampler_row& sampler = samplers[index];
        const subject at{gltf_table::animation_samplers, index};
        const checked_accessor& input = accessors[sampler.input.get()];
        const checked_accessor& output = accessors[sampler.output.get()];
        if (input.element != element_type::scalar)
            refuse(refusal_reason::animation_input_format, at, static_cast<std::uint64_t>(input.element));
        check_plain_view(input, views, at);
        if (output.element > element_type::vec4)
            refuse(refusal_reason::animation_output_format, at, static_cast<std::uint64_t>(output.element));
        check_plain_view(output, views, at);
        // A scalar output is morph weights, whose count the targets decide.
        const std::uint64_t keys = std::uint64_t{input.count} * (sampler.mode == interpolation::cubic_spline ? 3U : 1U);
        if (output.element != element_type::scalar && output.count != keys)
            refuse(refusal_reason::animation_output_count, at, output.count, keys);
    }
}

} // namespace khaoz::render::gltf
