#include "skinned_geometry_pass.hpp"

#include "ambient_occlusion_pass.hpp"
#include "renderer_state.hpp"
#include "rest_vertex_layout.hpp"
#include "skin_motion_upload.hpp"
#include "skinned_upload.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

constexpr std::string_view skinned_program = "model.skinned";
constexpr std::array still_programs{skinned_program, std::string_view{"model.skinned-dissolve"}};
constexpr std::array motion_programs{std::string_view{"model.skinned-motion"},
                                     std::string_view{"model.skinned-dissolve-motion"}};
constexpr std::array dynamic_slots{dynamic_uniform{0, 3}, dynamic_uniform{2, 0}, dynamic_uniform{3, 1}};

const frame_pipeline& skinned_pipeline(pass_context& context, bool dissolving) {
    const auto layout = opaque_layout(context);
    const auto& output = layout.key().output;
    const frame_outputs outputs{layout, layout.opaque_colors(), true};
    gfx::pipeline_desc desc{.streams = rest_streams, .attributes = rest_attributes};
    outputs.apply(desc);
    enable_depth(desc, gfx::compare::less_equal, true);
    const auto& programs = output.motion ? motion_programs : still_programs;
    return context.pipeline({programs.at(dissolving ? 1 : 0), output.model_variant(),
                             std::span{dynamic_slots}.first(output.motion ? 3U : 2U)},
                            desc);
}

} // namespace

void reserve_skinned_pipelines(pass_context& context) {
    if (context.targets.layout().key().output.motion)
        return; // A frame that writes motion refuses skins.
    for (const bool dissolving : {false, true})
        static_cast<void>(skinned_pipeline(context, dissolving));
    // The opaque pass already holds the other rigid pipeline.
    static_cast<void>(rigid_pipeline(context, "model.rigid-dissolve"));
}

const frame_pipeline& skinned_geometry_pass::create_pipeline(pass_context& context, bool dissolving) const {
    return skinned_pipeline(context, dissolving);
}

void skinned_geometry_pass::bind_shared_rows(pass_context& context) {
    const auto& shared = context.renderer.rigid.bindings();
    const auto row = [&](uint32_t slot) { return shared.shared(slot); };
    const auto& pipeline = any_pipeline();
    frame_set_ = context.targets.resource_set(
        skinned_program, pipeline.layout(0),
        std::array{row(0), row(1), row(2), uploads_.header(), row(11), row(12), row(13), row(15), row(16), row(17)});
    palette_set_ = uploads_.palette_set(context, pipeline.layout(2));
    motion_set_ = context.frame.images.has_motion ? motion_.posed_set(context, pipeline.layout(3)) : gfx::set_handle{};
}

void skinned_geometry_pass::draw(const gfx::recorder& commands, uint32_t index, const packed_skin&,
                                 const skinned_mesh_view& mesh) const {
    commands.set_resource_set(0, frame_set_, index * static_cast<uint32_t>(sizeof(skin_header_slot)));
    commands.set_resource_set(1, mesh.skinned_set);
    commands.set_resource_set(2, palette_set_, index * skin_palette_bytes);
    if (motion_set_.id() != 0)
        commands.set_resource_set(3, motion_set_, index * previous_skin_bytes);
    draw_rest(commands, mesh);
}

} // namespace khaoz::render
